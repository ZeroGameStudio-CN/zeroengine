using System;

namespace ZeroEngine.Multiplayer.Replication
{
    /// <summary>Tracks process-local client lifetimes separately from wire identities.</summary>
    public sealed class SessionEpochTracker
    {
        public uint Current { get; private set; }

        public uint BeginClientSession()
        {
            Current = unchecked(Current + 1u);
            if (Current == 0u) Current = 1u;
            return Current;
        }

        public void Reset() => Current = 0u;
    }

    public enum MirrorInstancePolicy : byte
    {
        /// <summary>Only a creation can replace a closed instance. A closed identity cannot reopen.</summary>
        ExplicitLifetime,
        /// <summary>An inactive projection can accept state snapshots without a preceding creation.</summary>
        ReplaceFromSnapshot
    }

    public enum MirrorStateChange : byte
    {
        Update,
        Create,
        Close,
        /// <summary>The active value is final until an explicit close arrives.</summary>
        FinalUpdate
    }

    public enum EpochMirrorRejection : byte
    {
        None,
        InvalidState,
        StaleEpoch,
        DuplicateEvent,
        StaleEvent,
        StaleRevision,
        InstanceMismatch,
        InvalidTransition,
        TerminalAlreadyAccepted
    }

    /// <summary>Projects one versioned instance; validate domain payloads before applying them.</summary>
    public sealed class EpochVersionedMirror<TState>
    {
        private readonly SlidingWindowEventLedger _events = new();
        private readonly AuthorityRevisionGate _revisions = new();
        private readonly Func<TState, TState, bool> _sameInstance;
        private readonly MirrorInstancePolicy _policy;
        private MirrorStateChange _lastChange;
        private bool _hasState;

        public EpochVersionedMirror(Func<TState, TState, bool> sameInstance,
            MirrorInstancePolicy policy = MirrorInstancePolicy.ExplicitLifetime)
        {
            _sameInstance = sameInstance ?? throw new ArgumentNullException(nameof(sameInstance));
            if (policy != MirrorInstancePolicy.ExplicitLifetime && policy != MirrorInstancePolicy.ReplaceFromSnapshot)
                throw new ArgumentOutOfRangeException(nameof(policy));
            _policy = policy;
        }

        public TState Current { get; private set; }
        public uint StateEpoch { get; private set; }
        public uint LastEventId => _events.NewestAcceptedEventId;
        public bool HasActiveState => _hasState && _lastChange != MirrorStateChange.Close;

        public bool TryApply(TState state, uint epoch, uint eventId, uint revision, MirrorStateChange change,
            out EpochMirrorRejection rejection)
        {
            rejection = Validate(state, epoch, eventId, revision, change);
            if (rejection != EpochMirrorRejection.None) return false;

            _events.TryAccept(eventId, out _);
            _revisions.TryAccept(revision);
            _hasState = true;
            _lastChange = change;
            Current = state;
            return true;
        }

        private EpochMirrorRejection Validate(TState state, uint epoch, uint eventId, uint revision, MirrorStateChange change)
        {
            if (epoch == 0u || eventId == 0u || revision == 0u || change > MirrorStateChange.FinalUpdate)
                return EpochMirrorRejection.InvalidState;

            if (epoch != StateEpoch)
            {
                if (StateEpoch != 0u && !MessageSequenceGate.IsNewer(epoch, StateEpoch))
                    return EpochMirrorRejection.StaleEpoch;
                ResetForEpoch(epoch);
            }

            if (!_events.CanAccept(eventId, out EventLedgerRejection eventRejection))
                return eventRejection == EventLedgerRejection.Duplicate
                    ? EpochMirrorRejection.DuplicateEvent
                    : EpochMirrorRejection.StaleEvent;
            if (!_revisions.CanAccept(revision)) return EpochMirrorRejection.StaleRevision;
            if (!_hasState) return EpochMirrorRejection.None;

            bool sameInstance = _sameInstance(Current, state);
            return _policy == MirrorInstancePolicy.ExplicitLifetime
                ? ValidateLifetime(sameInstance, change)
                : ValidateSnapshot(sameInstance, change);
        }

        private EpochMirrorRejection ValidateLifetime(bool sameInstance, MirrorStateChange change)
        {
            if (!sameInstance)
            {
                return _lastChange == MirrorStateChange.Close && change == MirrorStateChange.Create
                    ? EpochMirrorRejection.None
                    : EpochMirrorRejection.InstanceMismatch;
            }
            if (_lastChange == MirrorStateChange.Close) return EpochMirrorRejection.TerminalAlreadyAccepted;
            if (change == MirrorStateChange.Create
                || (_lastChange == MirrorStateChange.FinalUpdate && change != MirrorStateChange.Close))
                return EpochMirrorRejection.InvalidTransition;
            return EpochMirrorRejection.None;
        }

        private EpochMirrorRejection ValidateSnapshot(bool sameInstance, MirrorStateChange change)
        {
            if (change == MirrorStateChange.Create)
                return HasActiveState || sameInstance ? EpochMirrorRejection.InvalidTransition : EpochMirrorRejection.None;
            if (HasActiveState && !sameInstance) return EpochMirrorRejection.InstanceMismatch;
            if (sameInstance && _lastChange == MirrorStateChange.FinalUpdate && change != MirrorStateChange.Close)
                return EpochMirrorRejection.InvalidTransition;
            return EpochMirrorRejection.None;
        }

        public void Reset() => ResetForEpoch(0u);

        private void ResetForEpoch(uint epoch)
        {
            StateEpoch = epoch;
            _events.Reset();
            _revisions.Reset();
            _hasState = false;
            _lastChange = default;
            Current = default;
        }
    }
}
