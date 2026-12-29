using System;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Combat
{
    public enum ArenaMatchMode : byte
    {
        Duel1v1 = 1,
        TeamDeathmatch = 2,
        FreeForAll = 3
    }

    public enum ArenaMatchPhase : byte
    {
        Waiting = 0,
        Preparation = 1,
        Countdown = 2,
        Active = 3,
        ReconnectGrace = 4,
        RoundEnded = 5,
        MatchEnded = 6
    }

    /// <summary>
    /// Authoritative per-seat loadout selection chosen during Preparation and carried across rounds.
    /// </summary>
    public readonly struct ArenaSeatLoadoutSelection : IEquatable<ArenaSeatLoadoutSelection>
    {
        public string PrimaryWeaponId { get; }
        public string SecondaryWeaponId { get; }
        public string ClassId { get; }
        public uint Revision { get; }

        public ArenaSeatLoadoutSelection(
            string primaryWeaponId,
            string secondaryWeaponId,
            string classId = "",
            uint revision = 1u)
        {
            PrimaryWeaponId = primaryWeaponId ?? string.Empty;
            SecondaryWeaponId = secondaryWeaponId ?? string.Empty;
            ClassId = classId ?? string.Empty;
            Revision = revision;
        }

        public bool Equals(ArenaSeatLoadoutSelection other) =>
            Revision == other.Revision &&
            string.Equals(PrimaryWeaponId, other.PrimaryWeaponId, StringComparison.Ordinal) &&
            string.Equals(SecondaryWeaponId, other.SecondaryWeaponId, StringComparison.Ordinal) &&
            string.Equals(ClassId, other.ClassId, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is ArenaSeatLoadoutSelection other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(PrimaryWeaponId, SecondaryWeaponId, ClassId, Revision);
        public static bool operator ==(ArenaSeatLoadoutSelection a, ArenaSeatLoadoutSelection b) => a.Equals(b);
        public static bool operator !=(ArenaSeatLoadoutSelection a, ArenaSeatLoadoutSelection b) => !a.Equals(b);
    }

    /// <summary>
    /// Immutable read view of one seat inside <see cref="ArenaMatchRuleset"/>.
    /// </summary>
    public readonly struct ArenaSeatSnapshot
    {
        public byte SeatIndex { get; }
        public byte TeamId { get; }
        public int Health { get; }
        public int MaxHealth { get; }
        public bool Connected { get; }
        public bool Eliminated { get; }
        public bool LoadoutLocked { get; }
        public bool RematchVoted { get; }
        public ushort Kills { get; }
        public ushort Deaths { get; }
        public byte RoundWins { get; }
        public ArenaSeatLoadoutSelection Loadout { get; }

        public ArenaSeatSnapshot(
            byte seatIndex,
            byte teamId,
            int health,
            int maxHealth,
            bool connected,
            bool eliminated,
            bool loadoutLocked,
            bool rematchVoted,
            ushort kills,
            ushort deaths,
            byte roundWins,
            ArenaSeatLoadoutSelection loadout)
        {
            SeatIndex = seatIndex;
            TeamId = teamId;
            Health = health;
            MaxHealth = maxHealth;
            Connected = connected;
            Eliminated = eliminated;
            LoadoutLocked = loadoutLocked;
            RematchVoted = rematchVoted;
            Kills = kills;
            Deaths = deaths;
            RoundWins = roundWins;
            Loadout = loadout;
        }
    }

    /// <summary>
    /// Pure-C#, zero-allocation-per-tick authoritative multi-seat arena match state machine.
    /// Supports 2–8 seats across 1v1 Duel, TeamDeathmatch (e.g. 2v2 / 3v3 / 4v4), and FreeForAll (3–8P),
    /// with an optional Preparation phase (weapon &amp; class loadout locking), BO1/BO3/BO5 rounds,
    /// simultaneous multi-KO draw resolution, non-blocking disconnect handling for 3+ player arenas,
    /// and mutual rematch returning cleanly to Preparation.
    /// </summary>
    public sealed class ArenaMatchRuleset
    {
        public const int MinimumSeats = 2;
        public const int MaximumSeats = 8;
        public const byte NoWinner = byte.MaxValue;
        public const double DefaultPreparationSeconds = 20.0;
        public const double DefaultCountdownSeconds = 3.0;

        private readonly SessionTimingProfile _timing;
        private readonly ArenaMatchMode _mode;
        private readonly DuelMatchFormat _format;
        private readonly int _seatCount;
        private readonly int _maxHealth;
        private readonly double _preparationDurationSeconds;
        private readonly double _countdownDurationSeconds;
        private readonly double _roundDurationSeconds;
        private readonly double _interRoundDelaySeconds;

        private readonly byte[] _seatTeam = new byte[MaximumSeats];
        private readonly int[] _seatHealth = new int[MaximumSeats];
        private readonly bool[] _seatConnected = new bool[MaximumSeats];
        private readonly bool[] _seatEliminated = new bool[MaximumSeats];
        private readonly bool[] _seatLoadoutLocked = new bool[MaximumSeats];
        private readonly bool[] _seatRematchVoted = new bool[MaximumSeats];
        private readonly ushort[] _seatKills = new ushort[MaximumSeats];
        private readonly ushort[] _seatDeaths = new ushort[MaximumSeats];
        private readonly byte[] _seatRoundWins = new byte[MaximumSeats];
        private readonly byte[] _teamRoundWins = new byte[MaximumSeats];
        private readonly ArenaSeatLoadoutSelection[] _seatLoadouts = new ArenaSeatLoadoutSelection[MaximumSeats];
        private readonly DuelSeatReconnectSnapshot[] _reconnectSnapshots = new DuelSeatReconnectSnapshot[MaximumSeats];

        private uint _phaseStartTick;
        private uint _roundActiveStartTick;
        private uint _activeElapsedTicksBeforePause;
        private uint _reconnectDeadlineTick;
        private byte _disconnectedSeat = NoWinner;
        private bool _pendingKnockoutEvaluation;

        public ArenaMatchRuleset(
            SessionTimingProfile timing,
            int seatCount = 2,
            ArenaMatchMode mode = ArenaMatchMode.Duel1v1,
            DuelMatchFormat format = DuelMatchFormat.BestOf3,
            int maxHealth = 100,
            double preparationDurationSeconds = DefaultPreparationSeconds,
            double roundDurationSeconds = 90.0,
            double interRoundDelaySeconds = 2.5,
            double countdownDurationSeconds = DefaultCountdownSeconds,
            ArenaSeatLoadoutSelection defaultLoadout = default)
        {
            if (seatCount < MinimumSeats || seatCount > MaximumSeats)
                throw new ArgumentOutOfRangeException(nameof(seatCount), "Arena match supports 2 to 8 seats.");
            if (mode == ArenaMatchMode.Duel1v1 && seatCount != 2)
                throw new ArgumentOutOfRangeException(nameof(seatCount), "Duel1v1 requires exactly 2 seats.");
            if (maxHealth <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxHealth));
            if (!double.IsFinite(preparationDurationSeconds) || preparationDurationSeconds < 0.0 || preparationDurationSeconds > 120.0)
                throw new ArgumentOutOfRangeException(nameof(preparationDurationSeconds));
            if (!double.IsFinite(countdownDurationSeconds) || countdownDurationSeconds < 0.0 || countdownDurationSeconds > 30.0)
                throw new ArgumentOutOfRangeException(nameof(countdownDurationSeconds));
            if (!double.IsFinite(roundDurationSeconds) || roundDurationSeconds < 5.0 || roundDurationSeconds > 600.0)
                throw new ArgumentOutOfRangeException(nameof(roundDurationSeconds));
            if (!double.IsFinite(interRoundDelaySeconds) || interRoundDelaySeconds < 0.0 || interRoundDelaySeconds > 30.0)
                throw new ArgumentOutOfRangeException(nameof(interRoundDelaySeconds));

            _timing = timing;
            _seatCount = seatCount;
            _mode = mode;
            _format = format;
            _maxHealth = maxHealth;
            _preparationDurationSeconds = preparationDurationSeconds;
            _countdownDurationSeconds = countdownDurationSeconds;
            _roundDurationSeconds = roundDurationSeconds;
            _interRoundDelaySeconds = interRoundDelaySeconds;

            for (int i = 0; i < MaximumSeats; i++)
            {
                _seatTeam[i] = ResolveDefaultTeam(mode, i);
                _seatHealth[i] = i < seatCount ? maxHealth : 0;
                _seatConnected[i] = i < seatCount;
                _seatEliminated[i] = i >= seatCount;
                _seatLoadouts[i] = defaultLoadout;
            }
        }

        public SessionTimingProfile Timing => _timing;
        public ArenaMatchMode Mode => _mode;
        public DuelMatchFormat Format => _format;
        public int SeatCount => _seatCount;
        public int MaxHealth => _maxHealth;
        public byte WinsRequired => (byte)_format;
        public double PreparationDurationSeconds => _preparationDurationSeconds;
        public double CountdownDurationSeconds => _countdownDurationSeconds;
        public double RoundDurationSeconds => _roundDurationSeconds;
        public double InterRoundDelaySeconds => _interRoundDelaySeconds;

        public ArenaMatchPhase Phase { get; private set; } = ArenaMatchPhase.Waiting;
        public uint MatchEpoch { get; private set; } = 1u;
        public uint RoundEpoch { get; private set; } = 1u;
        public byte RoundNumber { get; private set; } = 1;
        public byte LastRoundWinnerSeat { get; private set; } = NoWinner;
        public byte LastRoundWinnerTeam { get; private set; } = NoWinner;
        public byte MatchWinnerSeat { get; private set; } = NoWinner;
        public byte MatchWinnerTeam { get; private set; } = NoWinner;
        public DuelRoundOutcomeReason LastOutcomeReason { get; private set; } = DuelRoundOutcomeReason.None;
        public byte DisconnectedSeat => _disconnectedSeat;
        public bool PauseOnDisconnect => _seatCount <= 2;

        public uint PreparationTicks => _preparationDurationSeconds <= 0.0
            ? 0u
            : Math.Max(1u, _timing.SecondsToTicks(_preparationDurationSeconds));
        public uint CountdownTicks => _countdownDurationSeconds <= 0.0
            ? 0u
            : Math.Max(1u, _timing.SecondsToTicks(_countdownDurationSeconds));
        public uint RoundDurationTicks => Math.Max(1u, _timing.SecondsToTicks(_roundDurationSeconds));
        public uint InterRoundDelayTicks => _interRoundDelaySeconds <= 0.0
            ? 0u
            : Math.Max(1u, _timing.SecondsToTicks(_interRoundDelaySeconds));

        public bool IsPreparation => Phase == ArenaMatchPhase.Preparation;
        public bool IsActive => Phase == ArenaMatchPhase.Active;
        public bool IsMatchEnded => Phase == ArenaMatchPhase.MatchEnded;

        public byte GetTeamId(byte seat) => seat < _seatCount ? _seatTeam[seat] : NoWinner;
        public int GetSeatHealth(byte seat) => seat < _seatCount ? _seatHealth[seat] : 0;
        public bool IsSeatConnected(byte seat) => seat < _seatCount && _seatConnected[seat];
        public bool IsSeatEliminated(byte seat) => seat >= _seatCount || _seatEliminated[seat];
        public bool IsSeatLoadoutLocked(byte seat) => seat < _seatCount && _seatLoadoutLocked[seat];
        public bool HasRematchVote(byte seat) => seat < _seatCount && _seatRematchVoted[seat];
        public ushort GetSeatKills(byte seat) => seat < _seatCount ? _seatKills[seat] : (ushort)0;
        public ushort GetSeatDeaths(byte seat) => seat < _seatCount ? _seatDeaths[seat] : (ushort)0;
        public byte GetSeatRoundWins(byte seat) => seat < _seatCount ? _seatRoundWins[seat] : (byte)0;
        public byte GetTeamRoundWins(byte teamId) => teamId < MaximumSeats ? _teamRoundWins[teamId] : (byte)0;
        public ArenaSeatLoadoutSelection GetSeatLoadout(byte seat) => seat < _seatCount ? _seatLoadouts[seat] : default;

        public byte GetLoadoutLockedMask()
        {
            byte mask = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (_seatLoadoutLocked[i])
                    mask |= (byte)(1 << i);
            }
            return mask;
        }

        public byte GetRematchVoteMask()
        {
            byte mask = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (_seatRematchVoted[i])
                    mask |= (byte)(1 << i);
            }
            return mask;
        }

        public byte GetConnectedSeatMask()
        {
            byte mask = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (_seatConnected[i])
                    mask |= (byte)(1 << i);
            }
            return mask;
        }

        public byte GetEliminatedSeatMask()
        {
            byte mask = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (_seatEliminated[i])
                    mask |= (byte)(1 << i);
            }
            return mask;
        }

        public ArenaSeatSnapshot GetSeatSnapshot(byte seat)
        {
            if (seat >= _seatCount)
                throw new ArgumentOutOfRangeException(nameof(seat));
            return new ArenaSeatSnapshot(
                seat,
                _seatTeam[seat],
                _seatHealth[seat],
                _maxHealth,
                _seatConnected[seat],
                _seatEliminated[seat],
                _seatLoadoutLocked[seat],
                _seatRematchVoted[seat],
                _seatKills[seat],
                _seatDeaths[seat],
                _seatRoundWins[seat],
                _seatLoadouts[seat]);
        }

        public bool TrySetSeatTeam(byte seat, byte teamId)
        {
            if (seat >= _seatCount || teamId >= MaximumSeats)
                return false;
            if (Phase != ArenaMatchPhase.Waiting && Phase != ArenaMatchPhase.Preparation)
                return false;
            if (_mode == ArenaMatchMode.Duel1v1 && teamId != seat)
                return false;
            if (_mode == ArenaMatchMode.FreeForAll && teamId != seat)
                return false;
            _seatTeam[seat] = teamId;
            return true;
        }

        public void StartMatch(uint authorityTick)
        {
            MatchEpoch = NextNonZero(MatchEpoch);
            RoundEpoch = NextNonZero(RoundEpoch);
            RoundNumber = 1;
            LastRoundWinnerSeat = NoWinner;
            LastRoundWinnerTeam = NoWinner;
            MatchWinnerSeat = NoWinner;
            MatchWinnerTeam = NoWinner;
            LastOutcomeReason = DuelRoundOutcomeReason.None;
            _pendingKnockoutEvaluation = false;

            for (int i = 0; i < MaximumSeats; i++)
            {
                _seatKills[i] = 0;
                _seatDeaths[i] = 0;
                _seatRoundWins[i] = 0;
                _teamRoundWins[i] = 0;
                _seatLoadoutLocked[i] = false;
                _seatRematchVoted[i] = false;
                _reconnectSnapshots[i] = default;
                _seatHealth[i] = i < _seatCount && _seatConnected[i] ? _maxHealth : 0;
                _seatEliminated[i] = i >= _seatCount || !_seatConnected[i];
            }
            _disconnectedSeat = NoWinner;

            if (PreparationTicks > 0u)
                StartPreparation(authorityTick);
            else
                StartCountdown(authorityTick, resetHealth: true);
        }

        public bool TrySetSeatLoadout(
            byte seat,
            ArenaSeatLoadoutSelection selection,
            bool lockReady,
            uint authorityTick)
        {
            if (seat >= _seatCount || !_seatConnected[seat])
                return false;
            if (Phase != ArenaMatchPhase.Preparation && Phase != ArenaMatchPhase.Waiting)
                return false;

            uint nextRevision = Math.Max(_seatLoadouts[seat].Revision + 1u, Math.Max(1u, selection.Revision));
            _seatLoadouts[seat] = new ArenaSeatLoadoutSelection(
                selection.PrimaryWeaponId,
                selection.SecondaryWeaponId,
                selection.ClassId,
                nextRevision);
            _seatLoadoutLocked[seat] = lockReady;

            if (Phase == ArenaMatchPhase.Preparation && AreAllConnectedSeatsLocked())
                StartCountdown(authorityTick, resetHealth: true);

            return true;
        }

        public bool TrySetSeatLoadoutLocked(byte seat, bool lockReady, uint authorityTick)
        {
            if (seat >= _seatCount || !_seatConnected[seat] || Phase != ArenaMatchPhase.Preparation)
                return false;
            _seatLoadoutLocked[seat] = lockReady;
            if (AreAllConnectedSeatsLocked())
                StartCountdown(authorityTick, resetHealth: true);
            return true;
        }

        public double GetRemainingPreparationSeconds(uint authorityTick)
        {
            if (Phase != ArenaMatchPhase.Preparation || PreparationTicks == 0u)
                return 0.0;
            uint elapsed = authorityTick >= _phaseStartTick ? authorityTick - _phaseStartTick : 0u;
            uint remaining = elapsed >= PreparationTicks ? 0u : PreparationTicks - elapsed;
            return remaining * _timing.TickDeltaSeconds;
        }

        public double GetRemainingCountdownSeconds(uint authorityTick)
        {
            if (Phase != ArenaMatchPhase.Countdown || CountdownTicks == 0u)
                return 0.0;
            uint elapsed = authorityTick >= _phaseStartTick ? authorityTick - _phaseStartTick : 0u;
            uint remaining = elapsed >= CountdownTicks ? 0u : CountdownTicks - elapsed;
            return remaining * _timing.TickDeltaSeconds;
        }

        public double GetRemainingRoundSeconds(uint authorityTick)
        {
            uint elapsed;
            if (Phase == ArenaMatchPhase.Active)
            {
                uint delta = authorityTick >= _roundActiveStartTick ? authorityTick - _roundActiveStartTick : 0u;
                elapsed = _activeElapsedTicksBeforePause + delta;
            }
            else if (Phase == ArenaMatchPhase.ReconnectGrace)
            {
                elapsed = _activeElapsedTicksBeforePause;
            }
            else if (Phase == ArenaMatchPhase.Countdown || Phase == ArenaMatchPhase.Preparation)
            {
                elapsed = _activeElapsedTicksBeforePause;
            }
            else
            {
                return 0.0;
            }

            uint remaining = elapsed >= RoundDurationTicks ? 0u : RoundDurationTicks - elapsed;
            return remaining * _timing.TickDeltaSeconds;
        }

        public double GetRemainingReconnectGraceSeconds(uint authorityTick)
        {
            if (Phase != ArenaMatchPhase.ReconnectGrace)
                return 0.0;
            uint remaining = authorityTick >= _reconnectDeadlineTick ? 0u : _reconnectDeadlineTick - authorityTick;
            return remaining * _timing.TickDeltaSeconds;
        }

        /// <summary>
        /// Advances phase timers and resolves any deferred simultaneous knockouts from the current tick.
        /// Allocates zero heap memory.
        /// </summary>
        public bool Tick(uint authorityTick)
        {
            if (_pendingKnockoutEvaluation && Phase == ArenaMatchPhase.Active)
            {
                _pendingKnockoutEvaluation = false;
                if (EvaluateKnockoutState(authorityTick))
                    return true;
            }

            switch (Phase)
            {
                case ArenaMatchPhase.Preparation:
                    if (AreAllConnectedSeatsLocked() ||
                        (authorityTick >= _phaseStartTick && authorityTick - _phaseStartTick >= PreparationTicks))
                    {
                        for (int i = 0; i < _seatCount; i++)
                        {
                            if (_seatConnected[i])
                                _seatLoadoutLocked[i] = true;
                        }
                        StartCountdown(authorityTick, resetHealth: true);
                        return true;
                    }
                    return false;

                case ArenaMatchPhase.Countdown:
                    if (authorityTick >= _phaseStartTick && authorityTick - _phaseStartTick >= CountdownTicks)
                    {
                        Phase = ArenaMatchPhase.Active;
                        _phaseStartTick = authorityTick;
                        _roundActiveStartTick = authorityTick;
                        return true;
                    }
                    return false;

                case ArenaMatchPhase.Active:
                {
                    uint delta = authorityTick >= _roundActiveStartTick ? authorityTick - _roundActiveStartTick : 0u;
                    if (_activeElapsedTicksBeforePause + delta >= RoundDurationTicks)
                    {
                        ResolveTimeout(authorityTick);
                        return true;
                    }
                    return false;
                }

                case ArenaMatchPhase.RoundEnded:
                    if (authorityTick >= _phaseStartTick && authorityTick - _phaseStartTick >= InterRoundDelayTicks)
                    {
                        RoundNumber++;
                        RoundEpoch = NextNonZero(RoundEpoch);
                        StartCountdown(authorityTick, resetHealth: true);
                        return true;
                    }
                    return false;

                case ArenaMatchPhase.ReconnectGrace:
                    if (authorityTick >= _reconnectDeadlineTick && _disconnectedSeat < _seatCount)
                    {
                        byte winner = FindOtherConnectedSeat(_disconnectedSeat);
                        byte winnerTeam = winner < _seatCount ? _seatTeam[winner] : NoWinner;
                        ConcludeMatchDirectly(winner, winnerTeam, DuelRoundOutcomeReason.DisconnectForfeit, authorityTick);
                        return true;
                    }
                    return false;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Records authoritative health for a seat during Active play.
        /// Defers knockout conclusion to <see cref="EvaluatePendingKnockouts"/> or <see cref="Tick"/>
        /// so simultaneous lethal hits in the same simulation tick resolve fairly as a DoubleKnockout.
        /// </summary>
        public bool TryReportSeatHealth(
            byte seat,
            int health,
            uint authorityTick,
            byte attackerSeat = NoWinner,
            bool evaluateImmediately = false)
        {
            if (seat >= _seatCount || Phase != ArenaMatchPhase.Active || _seatEliminated[seat])
                return false;

            int clamped = Math.Max(0, Math.Min(_maxHealth, health));
            _seatHealth[seat] = clamped;
            if (clamped == 0)
            {
                _seatEliminated[seat] = true;
                _seatDeaths[seat]++;
                if (attackerSeat < _seatCount && attackerSeat != seat &&
                    (_mode == ArenaMatchMode.FreeForAll || _seatTeam[attackerSeat] != _seatTeam[seat]))
                {
                    _seatKills[attackerSeat]++;
                }

                if (evaluateImmediately)
                    return EvaluateKnockoutState(authorityTick);

                _pendingKnockoutEvaluation = true;
                return true;
            }

            return false;
        }

        public bool EvaluatePendingKnockouts(uint authorityTick)
        {
            if (!_pendingKnockoutEvaluation || Phase != ArenaMatchPhase.Active)
                return false;
            _pendingKnockoutEvaluation = false;
            return EvaluateKnockoutState(authorityTick);
        }

        public bool TryRecordDisconnect(
            byte seat,
            in DuelSeatReconnectSnapshot snapshot,
            double graceSeconds,
            uint authorityTick)
        {
            if (seat >= _seatCount || !_seatConnected[seat])
                return false;

            _seatConnected[seat] = false;
            _seatRematchVoted[seat] = false;
            _reconnectSnapshots[seat] = snapshot;

            if (Phase == ArenaMatchPhase.Active || Phase == ArenaMatchPhase.Countdown)
            {
                if (PauseOnDisconnect)
                {
                    if (Phase == ArenaMatchPhase.Active)
                    {
                        uint delta = authorityTick >= _roundActiveStartTick ? authorityTick - _roundActiveStartTick : 0u;
                        _activeElapsedTicksBeforePause += delta;
                    }
                    _disconnectedSeat = seat;
                    Phase = ArenaMatchPhase.ReconnectGrace;
                    _phaseStartTick = authorityTick;
                    uint graceTicks = Math.Max(1u, _timing.SecondsToTicks(Math.Max(1.0, graceSeconds)));
                    _reconnectDeadlineTick = authorityTick + graceTicks;
                    return true;
                }

                // 3–8P arenas keep playing without freezing the match; mark seat eliminated for current round.
                _seatHealth[seat] = 0;
                _seatEliminated[seat] = true;
                if (Phase == ArenaMatchPhase.Active)
                    EvaluateKnockoutState(authorityTick);
                return true;
            }

            if (Phase == ArenaMatchPhase.Preparation && AreAllConnectedSeatsLocked() && CountConnectedTeams() >= 2)
            {
                StartCountdown(authorityTick, resetHealth: true);
                return true;
            }

            return true;
        }

        public bool TryGetReconnectSnapshot(byte seat, out DuelSeatReconnectSnapshot snapshot)
        {
            snapshot = default;
            if (seat >= _seatCount)
                return false;
            DuelSeatReconnectSnapshot retained = _reconnectSnapshots[seat];
            if (!retained.HasSnapshot || retained.MatchEpoch != MatchEpoch || retained.RoundEpoch != RoundEpoch)
                return false;
            snapshot = retained;
            return true;
        }

        public bool TryCompleteReconnect(byte seat, uint authorityTick)
        {
            if (seat >= _seatCount)
                return false;
            _seatConnected[seat] = true;
            if (Phase == ArenaMatchPhase.ReconnectGrace && _disconnectedSeat == seat)
            {
                if (TryGetReconnectSnapshot(seat, out DuelSeatReconnectSnapshot snap))
                {
                    _seatHealth[seat] = Math.Max(0, Math.Min(_maxHealth, (int)Math.Ceiling(snap.CurrentHealth)));
                    _seatEliminated[seat] = _seatHealth[seat] <= 0;
                }
                _reconnectSnapshots[seat] = default;
                _disconnectedSeat = NoWinner;
                StartCountdown(authorityTick, resetHealth: false);
                return true;
            }

            _reconnectSnapshots[seat] = default;
            return true;
        }

        public bool TrySurrender(byte seat, uint authorityTick)
        {
            if (seat >= _seatCount || !_seatConnected[seat])
                return false;
            if (Phase != ArenaMatchPhase.Preparation &&
                Phase != ArenaMatchPhase.Countdown &&
                Phase != ArenaMatchPhase.Active &&
                Phase != ArenaMatchPhase.RoundEnded)
            {
                return false;
            }

            if (_seatCount <= 2)
            {
                byte winner = FindOtherConnectedSeat(seat);
                byte winnerTeam = winner < _seatCount ? _seatTeam[winner] : NoWinner;
                ConcludeMatchDirectly(winner, winnerTeam, DuelRoundOutcomeReason.Surrender, authorityTick);
                return true;
            }

            _seatHealth[seat] = 0;
            _seatEliminated[seat] = true;
            if (Phase == ArenaMatchPhase.Active)
                EvaluateKnockoutState(authorityTick);
            return true;
        }

        public bool TrySetRematchVote(byte seat, uint matchEpoch, bool vote)
        {
            if (seat >= _seatCount || Phase != ArenaMatchPhase.MatchEnded || matchEpoch != MatchEpoch || !_seatConnected[seat])
                return false;
            _seatRematchVoted[seat] = vote;
            return true;
        }

        public bool AreAllConnectedRematchVoted()
        {
            int connected = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (!_seatConnected[i])
                    continue;
                connected++;
                if (!_seatRematchVoted[i])
                    return false;
            }
            return connected >= MinimumSeats;
        }

        public bool TryCommitRematch(uint authorityTick)
        {
            if (Phase != ArenaMatchPhase.MatchEnded || !AreAllConnectedRematchVoted())
                return false;
            StartMatch(authorityTick);
            return true;
        }

        private void StartPreparation(uint authorityTick)
        {
            Phase = ArenaMatchPhase.Preparation;
            _phaseStartTick = authorityTick;
            _activeElapsedTicksBeforePause = 0u;
            for (int i = 0; i < _seatCount; i++)
            {
                _seatLoadoutLocked[i] = false;
                _seatHealth[i] = _seatConnected[i] ? _maxHealth : 0;
                _seatEliminated[i] = !_seatConnected[i];
            }
        }

        private void StartCountdown(uint authorityTick, bool resetHealth)
        {
            Phase = ArenaMatchPhase.Countdown;
            _phaseStartTick = authorityTick;
            _pendingKnockoutEvaluation = false;
            if (resetHealth)
            {
                _activeElapsedTicksBeforePause = 0u;
                for (int i = 0; i < _seatCount; i++)
                {
                    _seatHealth[i] = _seatConnected[i] ? _maxHealth : 0;
                    _seatEliminated[i] = !_seatConnected[i];
                }
            }
        }

        private bool EvaluateKnockoutState(uint authorityTick)
        {
            if (_mode == ArenaMatchMode.FreeForAll)
            {
                int livingSeats = 0;
                byte survivingSeat = NoWinner;
                for (int i = 0; i < _seatCount; i++)
                {
                    if (!_seatEliminated[i] && _seatHealth[i] > 0)
                    {
                        livingSeats++;
                        survivingSeat = (byte)i;
                    }
                }

                if (livingSeats > 1)
                    return false;

                if (livingSeats == 1)
                    ConcludeRound(survivingSeat, _seatTeam[survivingSeat], DuelRoundOutcomeReason.Knockout, authorityTick);
                else
                    ConcludeRound(NoWinner, NoWinner, DuelRoundOutcomeReason.DoubleKnockout, authorityTick);
                return true;
            }

            // Duel1v1 or TeamDeathmatch: count distinct teams with at least one living member.
            byte survivingTeam = NoWinner;
            byte survivingSeatRepresentative = NoWinner;
            int livingTeamMask = 0;
            int livingTeams = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (_seatEliminated[i] || _seatHealth[i] <= 0)
                    continue;
                byte team = _seatTeam[i];
                int bit = 1 << team;
                if ((livingTeamMask & bit) == 0)
                {
                    livingTeamMask |= bit;
                    livingTeams++;
                    survivingTeam = team;
                    survivingSeatRepresentative = (byte)i;
                }
            }

            if (livingTeams > 1)
                return false;

            if (livingTeams == 1)
                ConcludeRound(survivingSeatRepresentative, survivingTeam, DuelRoundOutcomeReason.Knockout, authorityTick);
            else
                ConcludeRound(NoWinner, NoWinner, DuelRoundOutcomeReason.DoubleKnockout, authorityTick);
            return true;
        }

        private void ResolveTimeout(uint authorityTick)
        {
            if (_mode == ArenaMatchMode.FreeForAll)
            {
                int bestHp = -1;
                byte bestSeat = NoWinner;
                bool tie = false;
                for (int i = 0; i < _seatCount; i++)
                {
                    int hp = _seatEliminated[i] ? 0 : _seatHealth[i];
                    if (hp > bestHp)
                    {
                        bestHp = hp;
                        bestSeat = (byte)i;
                        tie = false;
                    }
                    else if (hp == bestHp)
                    {
                        tie = true;
                    }
                }

                if (tie || bestSeat == NoWinner || bestHp <= 0)
                    ConcludeRound(NoWinner, NoWinner, DuelRoundOutcomeReason.TimeoutDraw, authorityTick);
                else
                    ConcludeRound(bestSeat, _seatTeam[bestSeat], DuelRoundOutcomeReason.TimeoutHealthAdvantage, authorityTick);
                return;
            }

            // Sum remaining HP per team without allocating.
            int bestTeamHp = -1;
            byte bestTeam = NoWinner;
            byte bestSeatRep = NoWinner;
            bool teamTie = false;
            for (byte t = 0; t < MaximumSeats; t++)
            {
                int sum = 0;
                bool hasMember = false;
                byte rep = NoWinner;
                for (int s = 0; s < _seatCount; s++)
                {
                    if (_seatTeam[s] != t)
                        continue;
                    hasMember = true;
                    if (rep == NoWinner)
                        rep = (byte)s;
                    if (!_seatEliminated[s])
                        sum += _seatHealth[s];
                }

                if (!hasMember)
                    continue;

                if (sum > bestTeamHp)
                {
                    bestTeamHp = sum;
                    bestTeam = t;
                    bestSeatRep = rep;
                    teamTie = false;
                }
                else if (sum == bestTeamHp)
                {
                    teamTie = true;
                }
            }

            if (teamTie || bestTeam == NoWinner || bestTeamHp <= 0)
                ConcludeRound(NoWinner, NoWinner, DuelRoundOutcomeReason.TimeoutDraw, authorityTick);
            else
                ConcludeRound(bestSeatRep, bestTeam, DuelRoundOutcomeReason.TimeoutHealthAdvantage, authorityTick);
        }

        private void ConcludeRound(byte winnerSeat, byte winnerTeam, DuelRoundOutcomeReason reason, uint authorityTick)
        {
            LastRoundWinnerSeat = winnerSeat;
            LastRoundWinnerTeam = winnerTeam;
            LastOutcomeReason = reason;
            _phaseStartTick = authorityTick;
            _pendingKnockoutEvaluation = false;

            if (_mode == ArenaMatchMode.FreeForAll)
            {
                if (winnerSeat < _seatCount)
                {
                    _seatRoundWins[winnerSeat]++;
                    if (_seatRoundWins[winnerSeat] >= WinsRequired)
                    {
                        MatchWinnerSeat = winnerSeat;
                        MatchWinnerTeam = _seatTeam[winnerSeat];
                        Phase = ArenaMatchPhase.MatchEnded;
                        return;
                    }
                }
            }
            else if (winnerTeam < MaximumSeats)
            {
                _teamRoundWins[winnerTeam]++;
                for (int i = 0; i < _seatCount; i++)
                {
                    if (_seatTeam[i] == winnerTeam)
                        _seatRoundWins[i] = _teamRoundWins[winnerTeam];
                }

                if (_teamRoundWins[winnerTeam] >= WinsRequired)
                {
                    MatchWinnerSeat = winnerSeat;
                    MatchWinnerTeam = winnerTeam;
                    Phase = ArenaMatchPhase.MatchEnded;
                    return;
                }
            }

            Phase = ArenaMatchPhase.RoundEnded;
        }

        private void ConcludeMatchDirectly(byte winnerSeat, byte winnerTeam, DuelRoundOutcomeReason reason, uint authorityTick)
        {
            LastRoundWinnerSeat = winnerSeat;
            LastRoundWinnerTeam = winnerTeam;
            MatchWinnerSeat = winnerSeat;
            MatchWinnerTeam = winnerTeam;
            LastOutcomeReason = reason;
            _phaseStartTick = authorityTick;
            _pendingKnockoutEvaluation = false;
            Phase = ArenaMatchPhase.MatchEnded;
            for (int i = 0; i < MaximumSeats; i++)
                _seatRematchVoted[i] = false;
        }

        private bool AreAllConnectedSeatsLocked()
        {
            int connected = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (!_seatConnected[i])
                    continue;
                connected++;
                if (!_seatLoadoutLocked[i])
                    return false;
            }
            return connected >= MinimumSeats;
        }

        private int CountConnectedTeams()
        {
            int mask = 0;
            int count = 0;
            for (int i = 0; i < _seatCount; i++)
            {
                if (!_seatConnected[i])
                    continue;
                int bit = 1 << _seatTeam[i];
                if ((mask & bit) == 0)
                {
                    mask |= bit;
                    count++;
                }
            }
            return count;
        }

        private byte FindOtherConnectedSeat(byte excludedSeat)
        {
            for (int i = 0; i < _seatCount; i++)
            {
                if (i != excludedSeat && _seatConnected[i])
                    return (byte)i;
            }
            return NoWinner;
        }

        private static byte ResolveDefaultTeam(ArenaMatchMode mode, int seatIndex) => mode switch
        {
            ArenaMatchMode.TeamDeathmatch => (byte)(seatIndex % 2),
            _ => (byte)seatIndex
        };

        private static uint NextNonZero(uint value) => value == uint.MaxValue ? 1u : value + 1u;
    }
}
