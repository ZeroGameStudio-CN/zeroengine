using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Session
{
    public enum PartyPresencePolicy : byte
    {
        AllActiveSeats = 0,
        Quorum = 1,
        AnySeatWithCountdown = 2
    }

    public enum PartyPresenceSeatState : byte
    {
        Active = 0,
        Downed = 1,
        Dormant = 2,
        Disconnected = 3
    }

    public readonly struct PartyPresenceGateStatus : IEquatable<PartyPresenceGateStatus>
    {
        public PartyPresenceGateStatus(
            uint roomEpoch,
            string gateId,
            PartyPresencePolicy policy,
            bool isSatisfied,
            int eligibleSeatCount,
            int presentSeatCount,
            int requiredCount,
            double countdownRemainingSeconds,
            uint revision)
        {
            RoomEpoch = roomEpoch;
            GateId = gateId ?? string.Empty;
            Policy = policy;
            IsSatisfied = isSatisfied;
            EligibleSeatCount = eligibleSeatCount;
            PresentSeatCount = presentSeatCount;
            RequiredCount = requiredCount;
            CountdownRemainingSeconds = countdownRemainingSeconds;
            Revision = revision;
        }

        public uint RoomEpoch { get; }
        public string GateId { get; }
        public PartyPresencePolicy Policy { get; }
        public bool IsSatisfied { get; }
        public int EligibleSeatCount { get; }
        public int PresentSeatCount { get; }
        public int RequiredCount { get; }
        public double CountdownRemainingSeconds { get; }
        public uint Revision { get; }

        public bool Equals(PartyPresenceGateStatus other) =>
            RoomEpoch == other.RoomEpoch &&
            string.Equals(GateId, other.GateId, StringComparison.Ordinal) &&
            Policy == other.Policy &&
            IsSatisfied == other.IsSatisfied &&
            EligibleSeatCount == other.EligibleSeatCount &&
            PresentSeatCount == other.PresentSeatCount &&
            RequiredCount == other.RequiredCount &&
            CountdownRemainingSeconds.Equals(other.CountdownRemainingSeconds) &&
            Revision == other.Revision;

        public override bool Equals(object obj) => obj is PartyPresenceGateStatus other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)RoomEpoch;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(GateId ?? string.Empty);
                hash = (hash * 397) ^ (int)Revision;
                return hash;
            }
        }

        public static bool operator ==(PartyPresenceGateStatus left, PartyPresenceGateStatus right) => left.Equals(right);
        public static bool operator !=(PartyPresenceGateStatus left, PartyPresenceGateStatus right) => !left.Equals(right);
    }

    /// <summary>
    /// Pure-logic region presence gate ensuring teammates are never locked outside encounter
    /// barriers or hidden arena doors, while automatically re-evaluating when a seat disconnects,
    /// goes dormant, or is downed.
    /// </summary>
    public sealed class PartyPresenceGate
    {
        private readonly Dictionary<int, PartyPresenceSeatState> _seatStates = new Dictionary<int, PartyPresenceSeatState>();
        private readonly HashSet<int> _presentSeats = new HashSet<int>();
        private readonly Func<bool> _isSessionPaused;
        private double _countdownSeconds;
        private double _countdownRemaining;
        private double _quorumRatio;
        private bool _latchedSatisfied;

        public PartyPresenceGate(
            uint roomEpoch,
            string gateId,
            PartyPresencePolicy policy = PartyPresencePolicy.AllActiveSeats,
            double countdownSeconds = 5.0,
            double quorumRatio = 0.5,
            Func<bool> isSessionPaused = null)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (string.IsNullOrWhiteSpace(gateId))
                throw new ArgumentException("Gate id is required.", nameof(gateId));

            RoomEpoch = roomEpoch;
            GateId = gateId.Trim();
            Policy = policy;
            _countdownSeconds = IsFinitePositive(countdownSeconds) ? countdownSeconds : 5.0;
            _countdownRemaining = _countdownSeconds;
            _quorumRatio = !double.IsNaN(quorumRatio) && !double.IsInfinity(quorumRatio) && quorumRatio > 0d && quorumRatio <= 1d
                ? quorumRatio
                : 0.5;
            _isSessionPaused = isSessionPaused;
        }

        private static bool IsFinitePositive(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v > 0d;

        public uint RoomEpoch { get; private set; }
        public string GateId { get; }
        public PartyPresencePolicy Policy { get; private set; }
        public uint Revision { get; private set; }
        public bool IsLatched => _latchedSatisfied;

        public event Action<PartyPresenceGateStatus> StatusChanged;

        public void ResetForRoom(
            uint nextRoomEpoch,
            PartyPresencePolicy? policy = null,
            double? countdownSeconds = null)
        {
            if (nextRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(nextRoomEpoch));

            RoomEpoch = nextRoomEpoch;
            if (policy.HasValue)
                Policy = policy.Value;
            if (countdownSeconds.HasValue && IsFinitePositive(countdownSeconds.Value))
                _countdownSeconds = countdownSeconds.Value;

            _seatStates.Clear();
            _presentSeats.Clear();
            _countdownRemaining = _countdownSeconds;
            _latchedSatisfied = false;
            Revision = 0u;
        }

        public PartyPresenceGateStatus SetSeatState(int seatIndex, PartyPresenceSeatState state)
        {
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));

            bool changed = !_seatStates.TryGetValue(seatIndex, out PartyPresenceSeatState prior) || prior != state;
            _seatStates[seatIndex] = state;
            if (state != PartyPresenceSeatState.Active)
                _presentSeats.Remove(seatIndex);

            return Reevaluate(forcePublish: changed);
        }

        public PartyPresenceGateStatus RemoveSeat(int seatIndex)
        {
            bool changed = _seatStates.Remove(seatIndex);
            changed |= _presentSeats.Remove(seatIndex);
            return Reevaluate(forcePublish: changed);
        }

        public PartyPresenceGateStatus SetSeatInside(int seatIndex, bool inside)
        {
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));

            if (!_seatStates.TryGetValue(seatIndex, out PartyPresenceSeatState state))
            {
                if (!inside)
                    return GetStatus();
                _seatStates[seatIndex] = PartyPresenceSeatState.Active;
                _presentSeats.Add(seatIndex);
                return Reevaluate(forcePublish: true);
            }

            bool changed;
            if (inside && state == PartyPresenceSeatState.Active)
                changed = _presentSeats.Add(seatIndex);
            else
                changed = _presentSeats.Remove(seatIndex);

            return Reevaluate(forcePublish: changed);
        }

        public PartyPresenceGateStatus Tick(double deltaSeconds)
        {
            if (_latchedSatisfied || Policy != PartyPresencePolicy.AnySeatWithCountdown)
                return GetStatus();

            if (_isSessionPaused != null && _isSessionPaused())
                return GetStatus();

            if (deltaSeconds < 0d || double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds))
                return GetStatus();

            ComputeCounts(out int eligible, out int present, out int required);
            if (eligible <= 0 || present <= 0)
            {
                if (Math.Abs(_countdownRemaining - _countdownSeconds) > 1e-6)
                {
                    _countdownRemaining = _countdownSeconds;
                    return BumpAndPublish(eligible, present, required);
                }
                return GetStatus();
            }

            if (present >= eligible)
            {
                _countdownRemaining = 0d;
                _latchedSatisfied = true;
                return BumpAndPublish(eligible, present, required);
            }

            _countdownRemaining = Math.Max(0d, _countdownRemaining - deltaSeconds);
            if (_countdownRemaining <= 0d)
            {
                _latchedSatisfied = true;
                return BumpAndPublish(eligible, present, required);
            }

            return GetStatus();
        }

        public PartyPresenceGateStatus GetStatus()
        {
            ComputeCounts(out int eligible, out int present, out int required);
            bool satisfied = EvaluateSatisfied(eligible, present, required);
            return new PartyPresenceGateStatus(
                RoomEpoch,
                GateId,
                Policy,
                satisfied,
                eligible,
                present,
                required,
                Policy == PartyPresencePolicy.AnySeatWithCountdown ? _countdownRemaining : 0d,
                Revision);
        }

        private PartyPresenceGateStatus Reevaluate(bool forcePublish)
        {
            ComputeCounts(out int eligible, out int present, out int required);
            if (Policy == PartyPresencePolicy.AnySeatWithCountdown && present <= 0 && !_latchedSatisfied)
                _countdownRemaining = _countdownSeconds;

            bool satisfied = EvaluateSatisfied(eligible, present, required);
            if (satisfied && !_latchedSatisfied)
            {
                _latchedSatisfied = true;
                _countdownRemaining = 0d;
                forcePublish = true;
            }

            return forcePublish ? BumpAndPublish(eligible, present, required) : GetStatus();
        }

        private PartyPresenceGateStatus BumpAndPublish(int eligible, int present, int required)
        {
            Revision = Revision == uint.MaxValue ? 1u : Revision + 1u;
            var status = new PartyPresenceGateStatus(
                RoomEpoch,
                GateId,
                Policy,
                EvaluateSatisfied(eligible, present, required),
                eligible,
                present,
                required,
                Policy == PartyPresencePolicy.AnySeatWithCountdown ? _countdownRemaining : 0d,
                Revision);
            StatusChanged?.Invoke(status);
            return status;
        }

        private void ComputeCounts(out int eligible, out int present, out int required)
        {
            eligible = 0;
            present = 0;
            foreach (KeyValuePair<int, PartyPresenceSeatState> kv in _seatStates)
            {
                if (kv.Value != PartyPresenceSeatState.Active)
                    continue;

                eligible++;
                if (_presentSeats.Contains(kv.Key))
                    present++;
            }

            if (eligible <= 0)
            {
                required = 0;
                return;
            }

            switch (Policy)
            {
                case PartyPresencePolicy.Quorum:
                    required = Math.Max(1, (int)Math.Ceiling(eligible * _quorumRatio));
                    break;
                case PartyPresencePolicy.AnySeatWithCountdown:
                    required = 1;
                    break;
                default:
                    required = eligible;
                    break;
            }
        }

        private bool EvaluateSatisfied(int eligible, int present, int required)
        {
            if (_latchedSatisfied)
                return true;
            if (eligible <= 0)
                return false;

            switch (Policy)
            {
                case PartyPresencePolicy.AllActiveSeats:
                    return present >= eligible;
                case PartyPresencePolicy.Quorum:
                    return present >= required;
                case PartyPresencePolicy.AnySeatWithCountdown:
                    return present >= eligible || (present >= 1 && _countdownRemaining <= 0d);
                default:
                    return false;
            }
        }
    }
}
