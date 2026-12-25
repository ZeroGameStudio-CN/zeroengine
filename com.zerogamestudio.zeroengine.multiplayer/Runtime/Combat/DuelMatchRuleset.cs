using System;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Combat
{
    public enum DuelMatchFormat : byte
    {
        BestOf1 = 1,
        BestOf3 = 2,
        BestOf5 = 3
    }

    public enum DuelMatchPhase : byte
    {
        Waiting = 0,
        Countdown = 1,
        Active = 2,
        ReconnectGrace = 3,
        RoundEnded = 4,
        MatchEnded = 5
    }

    public enum DuelRoundOutcomeReason : byte
    {
        None = 0,
        Knockout = 1,
        DoubleKnockout = 2,
        TimeoutHealthAdvantage = 3,
        TimeoutDraw = 4,
        DisconnectForfeit = 5,
        Surrender = 6,
        HostEnded = 7
    }

    /// <summary>
    /// Session-owned reconnect snapshot decoupled from player NetworkObject pooling/lifetime.
    /// Separates NewRound initialization from same-round ReconnectRestore so a reconnecting
    /// fighter never restores to full HP or reloads empty magazines.
    /// </summary>
    public readonly struct DuelSeatReconnectSnapshot
    {
        public readonly bool HasSnapshot;
        public readonly uint MatchEpoch;
        public readonly uint RoundEpoch;
        public readonly float CurrentHealth;
        public readonly float CurrentShield;
        public readonly float CurrentPoise;
        public readonly bool IsPoiseBroken;
        public readonly float PositionX;
        public readonly float PositionY;
        public readonly int PrimaryAmmo;
        public readonly int SecondaryAmmo;

        public DuelSeatReconnectSnapshot(
            uint matchEpoch,
            uint roundEpoch,
            float currentHealth,
            float currentShield,
            float currentPoise,
            bool isPoiseBroken,
            float positionX,
            float positionY,
            int primaryAmmo = -1,
            int secondaryAmmo = -1)
        {
            HasSnapshot = true;
            MatchEpoch = matchEpoch;
            RoundEpoch = roundEpoch;
            CurrentHealth = currentHealth;
            CurrentShield = currentShield;
            CurrentPoise = currentPoise;
            IsPoiseBroken = isPoiseBroken;
            PositionX = positionX;
            PositionY = positionY;
            PrimaryAmmo = primaryAmmo;
            SecondaryAmmo = secondaryAmmo;
        }
    }

    /// <summary>
    /// Pure-C# authoritative 1v1 duel match state machine supporting BO1/BO3/BO5,
    /// timing-profile-driven countdown &amp; round timer, simultaneous double-KO,
    /// disconnect grace &amp; forfeit, surrender, mutual rematch voting, and session-owned
    /// reconnect snapshots.
    /// </summary>
    public sealed class DuelMatchRuleset
    {
        public const byte NoWinner = byte.MaxValue;

        private readonly SessionTimingProfile _timing;
        private readonly DuelMatchFormat _format;
        private readonly double _roundDurationSeconds;
        private readonly double _interRoundDelaySeconds;
        private readonly int _maxHealth;
        private readonly DuelSeatReconnectSnapshot[] _reconnectSnapshots = new DuelSeatReconnectSnapshot[2];
        private readonly int[] _seatHealth = new int[2];
        private readonly bool[] _seatConnected = new bool[2];
        private readonly bool[] _rematchVotes = new bool[2];

        private uint _phaseStartTick;
        private uint _roundActiveStartTick;
        private uint _activeElapsedTicksBeforePause;
        private uint _reconnectDeadlineTick;
        private byte _disconnectedSeat = NoWinner;

        public DuelMatchRuleset(
            SessionTimingProfile timing,
            DuelMatchFormat format = DuelMatchFormat.BestOf3,
            int maxHealth = 100,
            double roundDurationSeconds = 90.0,
            double interRoundDelaySeconds = 2.5)
        {
            if (maxHealth <= 0) throw new ArgumentOutOfRangeException(nameof(maxHealth));
            if (!double.IsFinite(roundDurationSeconds) || roundDurationSeconds < 5.0 || roundDurationSeconds > 600.0)
                throw new ArgumentOutOfRangeException(nameof(roundDurationSeconds));
            if (!double.IsFinite(interRoundDelaySeconds) || interRoundDelaySeconds < 0.0 || interRoundDelaySeconds > 30.0)
                throw new ArgumentOutOfRangeException(nameof(interRoundDelaySeconds));

            _timing = timing;
            _format = format;
            _maxHealth = maxHealth;
            _roundDurationSeconds = roundDurationSeconds;
            _interRoundDelaySeconds = interRoundDelaySeconds;
            _seatHealth[0] = maxHealth;
            _seatHealth[1] = maxHealth;
            _seatConnected[0] = true;
            _seatConnected[1] = true;
        }

        public SessionTimingProfile Timing => _timing;
        public DuelMatchFormat Format => _format;
        public byte WinsRequired => (byte)_format;
        public int MaxHealth => _maxHealth;
        public DuelMatchPhase Phase { get; private set; } = DuelMatchPhase.Waiting;
        public uint MatchEpoch { get; private set; } = 1u;
        public uint RoundEpoch { get; private set; } = 1u;
        public byte RoundNumber { get; private set; }
        public byte Seat0Wins { get; private set; }
        public byte Seat1Wins { get; private set; }
        public byte LastRoundWinner { get; private set; } = NoWinner;
        public byte MatchWinner { get; private set; } = NoWinner;
        public DuelRoundOutcomeReason LastOutcomeReason { get; private set; } = DuelRoundOutcomeReason.None;
        public bool IsMovementAllowed => Phase == DuelMatchPhase.Active;
        public byte DisconnectedSeat => _disconnectedSeat;
        public bool Seat0RematchVoted => _rematchVotes[0];
        public bool Seat1RematchVoted => _rematchVotes[1];
        public bool BothVotedRematch => _rematchVotes[0] && _rematchVotes[1];
        public int GetHealth(byte seat) => seat < 2 ? _seatHealth[seat] : 0;

        public double GetRemainingCountdownSeconds(uint authorityTick)
        {
            if (Phase != DuelMatchPhase.Countdown) return 0d;
            uint elapsed = unchecked(authorityTick - _phaseStartTick);
            uint total = _timing.CountdownTicks;
            return elapsed >= total ? 0d : (total - elapsed) * _timing.TickDeltaSeconds;
        }

        public double GetRemainingRoundSeconds(uint authorityTick)
        {
            uint total = _timing.SecondsToTicks(_roundDurationSeconds);
            uint elapsed = _activeElapsedTicksBeforePause;
            if (Phase == DuelMatchPhase.Active)
                elapsed = unchecked(elapsed + (authorityTick - _roundActiveStartTick));
            return elapsed >= total ? 0d : (total - elapsed) * _timing.TickDeltaSeconds;
        }

        public double GetRemainingReconnectGraceSeconds(uint authorityTick)
        {
            if (Phase != DuelMatchPhase.ReconnectGrace) return 0d;
            if (unchecked((int)(authorityTick - _reconnectDeadlineTick)) >= 0) return 0d;
            return unchecked(_reconnectDeadlineTick - authorityTick) * _timing.TickDeltaSeconds;
        }

        public bool TryStartMatch(uint authorityTick)
        {
            if (Phase != DuelMatchPhase.Waiting || !_seatConnected[0] || !_seatConnected[1])
                return false;

            Seat0Wins = 0;
            Seat1Wins = 0;
            RoundNumber = 1;
            MatchWinner = NoWinner;
            LastRoundWinner = NoWinner;
            LastOutcomeReason = DuelRoundOutcomeReason.None;
            ClearVotesAndSnapshots();
            StartCountdown(authorityTick, resetHealth: true);
            return true;
        }

        public void SetSeatHealth(byte seat, int health)
        {
            if (seat > 1) return;
            _seatHealth[seat] = Math.Max(0, Math.Min(_maxHealth, health));
        }

        /// <summary>
        /// Evaluates simultaneous health/KO, countdown expiry, round timer expiry, and reconnect grace
        /// expiry deterministically on a single authoritative tick.
        /// </summary>
        public void Tick(uint authorityTick)
        {
            if (Phase == DuelMatchPhase.Countdown)
            {
                if (unchecked(authorityTick - _phaseStartTick) >= _timing.CountdownTicks)
                {
                    Phase = DuelMatchPhase.Active;
                    _roundActiveStartTick = authorityTick;
                }
                return;
            }

            if (Phase == DuelMatchPhase.Active)
            {
                bool dead0 = _seatHealth[0] <= 0;
                bool dead1 = _seatHealth[1] <= 0;
                if (dead0 && dead1)
                {
                    ConcludeRound(NoWinner, DuelRoundOutcomeReason.DoubleKnockout, authorityTick);
                    return;
                }
                if (dead0)
                {
                    ConcludeRound(1, DuelRoundOutcomeReason.Knockout, authorityTick);
                    return;
                }
                if (dead1)
                {
                    ConcludeRound(0, DuelRoundOutcomeReason.Knockout, authorityTick);
                    return;
                }

                uint totalRoundTicks = _timing.SecondsToTicks(_roundDurationSeconds);
                uint elapsed = unchecked(_activeElapsedTicksBeforePause + (authorityTick - _roundActiveStartTick));
                if (elapsed >= totalRoundTicks)
                {
                    if (_seatHealth[0] > _seatHealth[1])
                        ConcludeRound(0, DuelRoundOutcomeReason.TimeoutHealthAdvantage, authorityTick);
                    else if (_seatHealth[1] > _seatHealth[0])
                        ConcludeRound(1, DuelRoundOutcomeReason.TimeoutHealthAdvantage, authorityTick);
                    else
                        ConcludeRound(NoWinner, DuelRoundOutcomeReason.TimeoutDraw, authorityTick);
                }
                return;
            }

            if (Phase == DuelMatchPhase.ReconnectGrace)
            {
                if (unchecked((int)(authorityTick - _reconnectDeadlineTick)) >= 0)
                {
                    byte winner = _disconnectedSeat == 0 ? (byte)1 : _disconnectedSeat == 1 ? (byte)0 : NoWinner;
                    ConcludeMatchDirectly(winner, DuelRoundOutcomeReason.DisconnectForfeit, authorityTick);
                }
                return;
            }

            if (Phase == DuelMatchPhase.RoundEnded)
            {
                uint interRoundTicks = _timing.SecondsToTicks(_interRoundDelaySeconds);
                if (unchecked(authorityTick - _phaseStartTick) >= interRoundTicks
                    && _seatConnected[0] && _seatConnected[1])
                {
                    // Ready for next round (host must invoke TryBeginNextRound after transactional seat reset).
                }
            }
        }

        public bool IsReadyForNextRound(uint authorityTick)
        {
            if (Phase != DuelMatchPhase.RoundEnded || !_seatConnected[0] || !_seatConnected[1])
                return false;
            return unchecked(authorityTick - _phaseStartTick) >= _timing.SecondsToTicks(_interRoundDelaySeconds);
        }

        public bool TryBeginNextRound(uint authorityTick)
        {
            if (Phase != DuelMatchPhase.RoundEnded || !_seatConnected[0] || !_seatConnected[1])
                return false;
            RoundNumber++;
            RoundEpoch = NextNonZero(RoundEpoch);
            ClearSnapshots();
            StartCountdown(authorityTick, resetHealth: true);
            return true;
        }

        public bool TryHandleDisconnect(byte seat, uint authorityTick, in DuelSeatReconnectSnapshot snapshot)
        {
            if (seat > 1) return false;
            _seatConnected[seat] = false;
            _rematchVotes[seat] = false;

            // Host disconnect terminates match immediately (Steam P2P listen server).
            if (seat == 0 && Phase != DuelMatchPhase.Waiting && Phase != DuelMatchPhase.MatchEnded)
            {
                ConcludeMatchDirectly(1, DuelRoundOutcomeReason.HostEnded, authorityTick);
                return true;
            }

            if (Phase == DuelMatchPhase.Active || Phase == DuelMatchPhase.Countdown)
            {
                if (Phase == DuelMatchPhase.Active)
                    _activeElapsedTicksBeforePause = unchecked(_activeElapsedTicksBeforePause + (authorityTick - _roundActiveStartTick));
                _reconnectSnapshots[seat] = snapshot;
                _disconnectedSeat = seat;
                _reconnectDeadlineTick = unchecked(authorityTick + _timing.ReconnectGraceTicks);
                Phase = DuelMatchPhase.ReconnectGrace;
                _phaseStartTick = authorityTick;
                return true;
            }

            return false;
        }

        public bool TryGetReconnectSnapshot(byte seat, out DuelSeatReconnectSnapshot snapshot)
        {
            snapshot = default;
            if (seat > 1) return false;
            DuelSeatReconnectSnapshot retained = _reconnectSnapshots[seat];
            if (!retained.HasSnapshot || retained.MatchEpoch != MatchEpoch || retained.RoundEpoch != RoundEpoch)
                return false;
            snapshot = retained;
            return true;
        }

        public bool TryCompleteReconnect(byte seat, uint authorityTick)
        {
            if (seat > 1) return false;
            _seatConnected[seat] = true;
            if (Phase != DuelMatchPhase.ReconnectGrace || _disconnectedSeat != seat)
                return false;

            if (TryGetReconnectSnapshot(seat, out DuelSeatReconnectSnapshot snap))
                _seatHealth[seat] = Math.Max(0, Math.Min(_maxHealth, (int)Math.Ceiling(snap.CurrentHealth)));
            _reconnectSnapshots[seat] = default;
            _disconnectedSeat = NoWinner;
            // Re-enter brief countdown preserving current HP, round clock, and scores.
            StartCountdown(authorityTick, resetHealth: false);
            return true;
        }

        public bool TrySurrender(byte seat, uint authorityTick)
        {
            if (seat > 1 || (Phase != DuelMatchPhase.Active && Phase != DuelMatchPhase.Countdown && Phase != DuelMatchPhase.RoundEnded))
                return false;
            byte winner = seat == 0 ? (byte)1 : (byte)0;
            ConcludeMatchDirectly(winner, DuelRoundOutcomeReason.Surrender, authorityTick);
            return true;
        }

        public bool TrySetRematchVote(byte seat, uint matchEpoch, bool vote)
        {
            if (seat > 1 || Phase != DuelMatchPhase.MatchEnded || matchEpoch != MatchEpoch || !_seatConnected[seat])
                return false;
            _rematchVotes[seat] = vote;
            return true;
        }

        /// <summary>
        /// Commits a new match only after both seats voted rematch and external seat reset succeeded.
        /// </summary>
        public bool TryCommitMutualRematch(uint authorityTick)
        {
            if (Phase != DuelMatchPhase.MatchEnded || !_rematchVotes[0] || !_rematchVotes[1]
                || !_seatConnected[0] || !_seatConnected[1])
            {
                return false;
            }

            MatchEpoch = NextNonZero(MatchEpoch);
            RoundEpoch = NextNonZero(RoundEpoch);
            Seat0Wins = 0;
            Seat1Wins = 0;
            RoundNumber = 1;
            MatchWinner = NoWinner;
            LastRoundWinner = NoWinner;
            LastOutcomeReason = DuelRoundOutcomeReason.None;
            ClearVotesAndSnapshots();
            StartCountdown(authorityTick, resetHealth: true);
            return true;
        }

        private void StartCountdown(uint authorityTick, bool resetHealth)
        {
            Phase = DuelMatchPhase.Countdown;
            _phaseStartTick = authorityTick;
            if (resetHealth)
            {
                _seatHealth[0] = _maxHealth;
                _seatHealth[1] = _maxHealth;
                _activeElapsedTicksBeforePause = 0u;
            }
        }

        private void ConcludeRound(byte winnerSeat, DuelRoundOutcomeReason reason, uint authorityTick)
        {
            LastRoundWinner = winnerSeat;
            LastOutcomeReason = reason;
            _phaseStartTick = authorityTick;
            if (winnerSeat == 0) Seat0Wins++;
            else if (winnerSeat == 1) Seat1Wins++;

            if (Seat0Wins >= WinsRequired)
            {
                MatchWinner = 0;
                Phase = DuelMatchPhase.MatchEnded;
            }
            else if (Seat1Wins >= WinsRequired)
            {
                MatchWinner = 1;
                Phase = DuelMatchPhase.MatchEnded;
            }
            else
            {
                Phase = DuelMatchPhase.RoundEnded;
            }
        }

        private void ConcludeMatchDirectly(byte winnerSeat, DuelRoundOutcomeReason reason, uint authorityTick)
        {
            LastRoundWinner = winnerSeat;
            MatchWinner = winnerSeat;
            LastOutcomeReason = reason;
            _phaseStartTick = authorityTick;
            Phase = DuelMatchPhase.MatchEnded;
            _rematchVotes[0] = false;
            _rematchVotes[1] = false;
        }

        private void ClearVotesAndSnapshots()
        {
            _rematchVotes[0] = false;
            _rematchVotes[1] = false;
            ClearSnapshots();
        }

        private void ClearSnapshots()
        {
            _reconnectSnapshots[0] = default;
            _reconnectSnapshots[1] = default;
            _disconnectedSeat = NoWinner;
        }

        private static uint NextNonZero(uint value) => value == uint.MaxValue ? 1u : value + 1u;
    }
}
