using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Session
{
    public enum EncounterPhase : byte
    {
        Idle = 0,
        Gated = 1,
        Active = 2,
        Settled = 3
    }

    public enum EncounterSettlementOutcome : byte
    {
        None = 0,
        Cleared = 1,
        FailedTimeout = 2,
        FailedObjective = 3,
        Aborted = 4,
        Skipped = 5
    }

    public enum EncounterScopeKind : byte
    {
        RoomPrimary = 0,
        NestedSubEncounter = 1
    }

    public readonly struct EncounterIdentity : IEquatable<EncounterIdentity>
    {
        public EncounterIdentity(uint roomEpoch, string encounterId, EncounterScopeKind scopeKind)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (string.IsNullOrWhiteSpace(encounterId))
                throw new ArgumentException("Encounter id is required.", nameof(encounterId));

            RoomEpoch = roomEpoch;
            EncounterId = encounterId.Trim();
            ScopeKind = scopeKind;
        }

        public uint RoomEpoch { get; }
        public string EncounterId { get; }
        public EncounterScopeKind ScopeKind { get; }
        public bool IsValid => RoomEpoch != 0u && !string.IsNullOrEmpty(EncounterId);

        public bool Equals(EncounterIdentity other) =>
            RoomEpoch == other.RoomEpoch &&
            ScopeKind == other.ScopeKind &&
            string.Equals(EncounterId, other.EncounterId, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is EncounterIdentity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)RoomEpoch;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(EncounterId ?? string.Empty);
                hash = (hash * 397) ^ (int)ScopeKind;
                return hash;
            }
        }

        public override string ToString() => $"{RoomEpoch}:{ScopeKind}:{EncounterId}";
        public static bool operator ==(EncounterIdentity left, EncounterIdentity right) => left.Equals(right);
        public static bool operator !=(EncounterIdentity left, EncounterIdentity right) => !left.Equals(right);
    }

    public sealed class EncounterStateSnapshot
    {
        public EncounterStateSnapshot(
            EncounterIdentity identity,
            EncounterPhase phase,
            EncounterSettlementOutcome outcome,
            ulong eventId,
            int subPhase = 0,
            bool opensRoomExits = false,
            bool grantsClearRewards = false,
            string reasonCode = "")
        {
            if (!identity.IsValid)
                throw new ArgumentException("Encounter identity is invalid.", nameof(identity));
            if (eventId == 0ul)
                throw new ArgumentOutOfRangeException(nameof(eventId));

            Identity = identity;
            Phase = phase;
            Outcome = outcome;
            EventId = eventId;
            SubPhase = subPhase;
            OpensRoomExits = opensRoomExits;
            GrantsClearRewards = grantsClearRewards;
            ReasonCode = reasonCode == null ? string.Empty : reasonCode.Trim();
        }

        public EncounterIdentity Identity { get; }
        public EncounterPhase Phase { get; }
        public EncounterSettlementOutcome Outcome { get; }
        public ulong EventId { get; }
        public int SubPhase { get; }
        public bool OpensRoomExits { get; }
        public bool GrantsClearRewards { get; }
        public string ReasonCode { get; }
        public bool IsSettled => Phase == EncounterPhase.Settled;
    }

    /// <summary>
    /// Host-authoritative lifecycle and client mirror for primary room encounters and
    /// nested sub-encounters (e.g. hidden boss arenas or arena fights inside traversal rooms).
    /// Supports both victory and challenge-failure settlements cleanly without softlocking exits.
    /// </summary>
    public sealed class EncounterAuthorityController
    {
        private readonly Dictionary<string, EncounterStateSnapshot> _encounters =
            new Dictionary<string, EncounterStateSnapshot>(StringComparer.Ordinal);
        private ulong _eventCounter;

        public EncounterAuthorityController(uint initialRoomEpoch = 1u)
        {
            if (initialRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(initialRoomEpoch));

            RoomEpoch = initialRoomEpoch;
        }

        public uint RoomEpoch { get; private set; }
        public ulong LastEventId => _eventCounter;
        public int EncounterCount => _encounters.Count;

        public event Action<EncounterStateSnapshot> EncounterStateChanged;

        public bool HasActiveEncounter
        {
            get
            {
                foreach (EncounterStateSnapshot snap in _encounters.Values)
                {
                    if (snap.Phase == EncounterPhase.Active)
                        return true;
                }
                return false;
            }
        }

        public bool IsCombatSpawnPermitted(uint roomEpoch)
        {
            return roomEpoch == RoomEpoch && HasActiveEncounter;
        }

        public void BeginRoom(uint nextRoomEpoch)
        {
            if (nextRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(nextRoomEpoch));

            RoomEpoch = nextRoomEpoch;
            _encounters.Clear();
            _eventCounter = 0ul;
        }

        public bool TryRegisterEncounter(
            string encounterId,
            EncounterScopeKind scopeKind,
            out EncounterStateSnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrWhiteSpace(encounterId))
                return false;

            string key = encounterId.Trim();
            if (_encounters.ContainsKey(key))
                return false;

            var identity = new EncounterIdentity(RoomEpoch, key, scopeKind);
            snapshot = new EncounterStateSnapshot(
                identity,
                EncounterPhase.Idle,
                EncounterSettlementOutcome.None,
                NextEventId());
            _encounters[key] = snapshot;
            EncounterStateChanged?.Invoke(snapshot);
            return true;
        }

        public bool TryOpenGate(string encounterId, out EncounterStateSnapshot snapshot)
        {
            snapshot = null;
            if (!TryGetMutable(encounterId, out EncounterStateSnapshot current))
                return false;
            if (current.Phase != EncounterPhase.Idle)
                return false;

            snapshot = new EncounterStateSnapshot(
                current.Identity,
                EncounterPhase.Gated,
                EncounterSettlementOutcome.None,
                NextEventId(),
                current.SubPhase);
            _encounters[current.Identity.EncounterId] = snapshot;
            EncounterStateChanged?.Invoke(snapshot);
            return true;
        }

        public bool TryStartEncounter(string encounterId, out EncounterStateSnapshot snapshot, int initialSubPhase = 0)
        {
            snapshot = null;
            if (!TryGetMutable(encounterId, out EncounterStateSnapshot current))
                return false;
            if (current.Phase != EncounterPhase.Idle && current.Phase != EncounterPhase.Gated)
                return false;

            snapshot = new EncounterStateSnapshot(
                current.Identity,
                EncounterPhase.Active,
                EncounterSettlementOutcome.None,
                NextEventId(),
                initialSubPhase);
            _encounters[current.Identity.EncounterId] = snapshot;
            EncounterStateChanged?.Invoke(snapshot);
            return true;
        }

        public bool TrySetSubPhase(string encounterId, int subPhase, out EncounterStateSnapshot snapshot, string reasonCode = "")
        {
            snapshot = null;
            if (!TryGetMutable(encounterId, out EncounterStateSnapshot current))
                return false;
            if (current.Phase != EncounterPhase.Active || current.SubPhase == subPhase)
                return false;

            snapshot = new EncounterStateSnapshot(
                current.Identity,
                EncounterPhase.Active,
                EncounterSettlementOutcome.None,
                NextEventId(),
                subPhase,
                opensRoomExits: false,
                grantsClearRewards: false,
                reasonCode: reasonCode);
            _encounters[current.Identity.EncounterId] = snapshot;
            EncounterStateChanged?.Invoke(snapshot);
            return true;
        }

        public bool TrySettle(
            string encounterId,
            EncounterSettlementOutcome outcome,
            out EncounterStateSnapshot snapshot,
            bool? opensRoomExits = null,
            bool? grantsClearRewards = null,
            string reasonCode = "")
        {
            snapshot = null;
            if (outcome == EncounterSettlementOutcome.None)
                return false;
            if (!TryGetMutable(encounterId, out EncounterStateSnapshot current))
                return false;
            if (current.Phase == EncounterPhase.Settled)
                return false;

            bool defaultOpensExits = outcome != EncounterSettlementOutcome.Aborted;
            bool defaultGrantsRewards = outcome == EncounterSettlementOutcome.Cleared;

            snapshot = new EncounterStateSnapshot(
                current.Identity,
                EncounterPhase.Settled,
                outcome,
                NextEventId(),
                current.SubPhase,
                opensRoomExits ?? defaultOpensExits,
                grantsClearRewards ?? defaultGrantsRewards,
                reasonCode);
            _encounters[current.Identity.EncounterId] = snapshot;
            EncounterStateChanged?.Invoke(snapshot);
            return true;
        }

        public bool TryApplyRemoteSnapshot(EncounterStateSnapshot incoming)
        {
            if (incoming == null || incoming.Identity.RoomEpoch != RoomEpoch)
                return false;
            if (!IsOutcomeConsistentWithPhase(incoming.Phase, incoming.Outcome))
                return false;

            if (_encounters.TryGetValue(incoming.Identity.EncounterId, out EncounterStateSnapshot existing))
            {
                if (incoming.EventId <= existing.EventId)
                    return false;
                if (existing.Phase == EncounterPhase.Settled)
                    return false;
                if (incoming.Identity.ScopeKind != existing.Identity.ScopeKind)
                    return false;
                if (incoming.Phase < existing.Phase)
                    return false;
            }

            if (incoming.EventId > _eventCounter)
                _eventCounter = incoming.EventId;

            _encounters[incoming.Identity.EncounterId] = incoming;
            EncounterStateChanged?.Invoke(incoming);
            return true;
        }

        public bool TryApplyBaseline(uint roomEpoch, IReadOnlyList<EncounterStateSnapshot> snapshots)
        {
            if (roomEpoch == 0u || roomEpoch < RoomEpoch)
                return false;

            BeginRoom(roomEpoch);
            if (snapshots != null)
            {
                for (int i = 0; i < snapshots.Count; i++)
                {
                    EncounterStateSnapshot snap = snapshots[i];
                    if (snap == null || snap.Identity.RoomEpoch != roomEpoch || !IsOutcomeConsistentWithPhase(snap.Phase, snap.Outcome))
                        continue;

                    _encounters[snap.Identity.EncounterId] = snap;
                    if (snap.EventId > _eventCounter)
                        _eventCounter = snap.EventId;
                    EncounterStateChanged?.Invoke(snap);
                }
            }

            return true;
        }

        private static bool IsOutcomeConsistentWithPhase(EncounterPhase phase, EncounterSettlementOutcome outcome)
        {
            if (phase > EncounterPhase.Settled || outcome > EncounterSettlementOutcome.Skipped)
                return false;
            return phase == EncounterPhase.Settled
                ? outcome != EncounterSettlementOutcome.None
                : outcome == EncounterSettlementOutcome.None;
        }

        public bool TryGetEncounter(string encounterId, out EncounterStateSnapshot snapshot)
        {
            snapshot = null;
            if (string.IsNullOrWhiteSpace(encounterId))
                return false;
            return _encounters.TryGetValue(encounterId.Trim(), out snapshot);
        }

        public EncounterStateSnapshot[] CopySnapshots()
        {
            if (_encounters.Count == 0)
                return Array.Empty<EncounterStateSnapshot>();

            var result = new EncounterStateSnapshot[_encounters.Count];
            int idx = 0;
            foreach (EncounterStateSnapshot snap in _encounters.Values)
                result[idx++] = snap;
            Array.Sort(result, (a, b) => StringComparer.Ordinal.Compare(a.Identity.EncounterId, b.Identity.EncounterId));
            return result;
        }

        private bool TryGetMutable(string encounterId, out EncounterStateSnapshot current)
        {
            current = null;
            if (string.IsNullOrWhiteSpace(encounterId))
                return false;
            return _encounters.TryGetValue(encounterId.Trim(), out current);
        }

        private ulong NextEventId()
        {
            _eventCounter = _eventCounter == ulong.MaxValue ? 1ul : _eventCounter + 1ul;
            return _eventCounter;
        }
    }
}
