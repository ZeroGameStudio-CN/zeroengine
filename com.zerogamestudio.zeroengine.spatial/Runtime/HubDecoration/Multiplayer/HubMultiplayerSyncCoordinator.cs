using System;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.HubDecoration.Multiplayer
{
    /// <summary>
    /// Minimal transport port implemented by a game's FishNet/Steam/local multiplayer bridge.
    /// Keeps <see cref="HubMultiplayerSyncCoordinator"/> completely decoupled from networking SDKs.
    /// </summary>
    public interface IHubSnapshotTransport
    {
        void SendToPeer(string peerId, uint stateEpoch, uint revision, byte[] payload);
        void BroadcastToPeers(uint stateEpoch, uint revision, byte[] payload);
    }

    public readonly struct HubRemoteSnapshotReceipt
    {
        public bool Accepted { get; }
        public HubSnapshotApplyOutcome AuthorityOutcome { get; }
        public EpochMirrorRejection MirrorRejection { get; }
        public string Error { get; }

        public HubRemoteSnapshotReceipt(
            bool accepted,
            HubSnapshotApplyOutcome authorityOutcome,
            EpochMirrorRejection mirrorRejection,
            string error)
        {
            Accepted = accepted;
            AuthorityOutcome = authorityOutcome;
            MirrorRejection = mirrorRejection;
            Error = error ?? string.Empty;
        }
    }

    /// <summary>
    /// Host-to-guest hub presentation synchronization coordinator built on
    /// <see cref="ZeroEngine.Multiplayer.Replication.EpochVersionedMirror{TState}"/> and
    /// <see cref="HubPresentationAuthorityController"/>.
    ///
    /// - Host: encodes and sends the authoritative <see cref="HubPresentationSnapshot"/> on peer join/reconnect
    ///   and live revision updates when the host edits decorations or festival preferences in the hub.
    /// - Guest: validates wire payload, enforces epoch/revision monotonicity, enters <see cref="HubAuthorityMode.RemoteReadOnly"/>
    ///   without touching guest saves, and reverts cleanly to <see cref="HubAuthorityMode.LocalOwned"/> on session end.
    /// </summary>
    public sealed class HubMultiplayerSyncCoordinator
    {
        private readonly HubPresentationAuthorityController _authority;
        private readonly IHubSnapshotTransport _transport;
        private readonly EpochVersionedMirror<HubPresentationSnapshot> _guestMirror;

        private bool _isHostSessionActive;
        private bool _isGuestSessionActive;
        private bool _explicitGuestLifecycleUsed;
        private readonly bool _requireExplicitGuestSession;
        private uint _hostSessionEpoch;
        private uint _guestSessionEpoch;
        private uint _lastEndedEpoch;
        private uint _hostPublishedRevision;
        private ulong _hostPublishedHash;
        private byte[] _cachedHostWirePayload;
        private uint _guestEventCounter;

        public HubPresentationAuthorityController Authority => _authority;
        public bool IsHostSessionActive => _isHostSessionActive;
        public bool IsGuestSessionActive => _isGuestSessionActive;
        public uint HostSessionEpoch => _hostSessionEpoch;
        public uint GuestSessionEpoch => _guestSessionEpoch;
        public uint HostPublishedRevision => _hostPublishedRevision;
        public bool IsGuestViewingHost => _authority.IsRemoteReadOnly;
        public bool IsGuestLocked => _isGuestSessionActive || _authority.IsReadOnly;

        public HubMultiplayerSyncCoordinator(
            HubPresentationAuthorityController authority,
            IHubSnapshotTransport transport = null,
            bool requireExplicitGuestSession = false)
        {
            _authority = authority ?? throw new ArgumentNullException(nameof(authority));
            _transport = transport;
            _requireExplicitGuestSession = requireExplicitGuestSession;
            _guestMirror = new EpochVersionedMirror<HubPresentationSnapshot>(
                sameInstance: static (a, b) => a != null && b != null && string.Equals(a.OwnerId, b.OwnerId, StringComparison.OrdinalIgnoreCase),
                policy: MirrorInstancePolicy.ReplaceFromSnapshot);
        }

        public void BeginHostSession(uint stateEpoch, HubPresentationSnapshot initialSnapshot)
        {
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (initialSnapshot == null)
                throw new ArgumentNullException(nameof(initialSnapshot));
            if (!TryBeginHostSession(stateEpoch, initialSnapshot, out string error))
                throw new InvalidOperationException(error ?? "Failed to initialize host session snapshot.");
        }

        /// <summary>
        /// Atomically validates &amp; encodes <paramref name="initialSnapshot"/> BEFORE mutating any host state,
        /// preserving previous valid state on failure.
        /// </summary>
        public string LastHostPublishError { get; private set; } = string.Empty;
        public bool LastHostPublishFailed { get; private set; }

        public bool TryBeginHostSession(uint stateEpoch, HubPresentationSnapshot initialSnapshot, out string error) =>
            TryBeginHostSessionInternal(stateEpoch, initialSnapshot, allowEndPriorGuestOnNewEpoch: false, out error);

        /// <summary>
        /// Transitions directly from a prior Guest session on an older epoch to a Host session on a strictly newer
        /// <paramref name="stateEpoch"/> without leaving authority deadlocked in ReadOnly mode.
        /// Validates and encodes <paramref name="initialSnapshot"/> BEFORE mutating any guest or host state.
        /// </summary>
        public bool TryTransitionToHostSession(uint stateEpoch, HubPresentationSnapshot initialSnapshot, out string error) =>
            TryBeginHostSessionInternal(stateEpoch, initialSnapshot, allowEndPriorGuestOnNewEpoch: true, out error);

        private bool TryBeginHostSessionInternal(
            uint stateEpoch,
            HubPresentationSnapshot initialSnapshot,
            bool allowEndPriorGuestOnNewEpoch,
            out string error)
        {
            error = null;
            if (stateEpoch == 0u)
            {
                error = "StateEpoch must be non-zero.";
                return false;
            }
            if (_isGuestSessionActive || _authority.IsReadOnly)
            {
                uint activeGuestEpoch = Math.Max(_guestSessionEpoch, _authority.RemoteEpoch);
                if (!allowEndPriorGuestOnNewEpoch || stateEpoch <= activeGuestEpoch)
                {
                    error = "Cannot begin Host session while an active Guest read-only session is in progress; call EndSession first.";
                    return false;
                }
            }
            if (initialSnapshot == null)
            {
                error = "Initial snapshot is null.";
                return false;
            }
            if (!HubPresentationSnapshotCodec.TryEncode(initialSnapshot, out byte[] wire, out error))
                return false;

            if (_isGuestSessionActive || _authority.IsReadOnly)
            {
                uint endedGuest = Math.Max(_guestSessionEpoch, _authority.RemoteEpoch);
                if (endedGuest > _lastEndedEpoch)
                    _lastEndedEpoch = endedGuest;
                _authority.ExitRemoteSession();
            }

            _isGuestSessionActive = false;
            _guestSessionEpoch = 0u;
            _guestMirror.Reset();
            _guestEventCounter = 0u;

            _isHostSessionActive = true;
            _hostSessionEpoch = stateEpoch;
            _hostPublishedRevision = initialSnapshot.Revision;
            _hostPublishedHash = initialSnapshot.ContentHash;
            _cachedHostWirePayload = wire;
            LastHostPublishError = string.Empty;
            LastHostPublishFailed = false;
            return true;
        }

        /// <summary>
        /// Immediately locks the guest into <see cref="HubAuthorityMode.GuestPending"/> (read-only, zero local writes)
        /// upon joining a host session, even before the initial snapshot packet arrives.
        /// Idempotent on duplicate calls for the same active epoch (never resets revision fence),
        /// and rejects older epochs atomically without mutating coordinator or mirror state.
        /// </summary>
        public bool BeginGuestSession(uint stateEpoch)
        {
            if (stateEpoch == 0u)
                return false;

            // Idempotent re-entry for the same active guest epoch: keep mirror & revision fence intact!
            if (_isGuestSessionActive && _guestSessionEpoch == stateEpoch)
                return _authority.EnterGuestPending(stateEpoch);

            // Reject stale/lower epochs BEFORE mutating ANY coordinator or mirror state!
            if (_isGuestSessionActive && stateEpoch < _guestSessionEpoch)
                return false;
            if (!_authority.EnterGuestPending(stateEpoch))
                return false;

            _isHostSessionActive = false;
            _hostSessionEpoch = 0u;
            _hostPublishedRevision = 0u;
            _hostPublishedHash = 0UL;
            _cachedHostWirePayload = null;
            LastHostPublishError = string.Empty;
            LastHostPublishFailed = false;

            _explicitGuestLifecycleUsed = true;
            _isGuestSessionActive = true;
            _guestSessionEpoch = stateEpoch;
            _guestEventCounter = 0u;
            _guestMirror.Reset();
            return true;
        }

        /// <summary>
        /// Returns the single canonical host revision &amp; encoded wire payload shared across
        /// peer join/reconnect pulls and live broadcasts.
        /// </summary>
        public bool TryGetCachedHostWire(out uint revision, out byte[] payload)
        {
            if (!_isHostSessionActive || _cachedHostWirePayload == null || _cachedHostWirePayload.Length == 0)
            {
                revision = 0u;
                payload = null;
                return false;
            }

            revision = _hostPublishedRevision;
            payload = (byte[])_cachedHostWirePayload.Clone();
            return true;
        }

        public bool SynchronizePeer(string peerId)
        {
            if (!_isHostSessionActive || _transport == null || _cachedHostWirePayload == null || string.IsNullOrWhiteSpace(peerId))
                return false;

            _transport.SendToPeer(peerId.Trim(), _hostSessionEpoch, _hostPublishedRevision, _cachedHostWirePayload);
            return true;
        }

        /// <summary>
        /// Publishes a live update from Host while peers are connected (deduplicates identical content hashes).
        /// </summary>
        public bool TryPublishHostUpdate(HubPresentationSnapshot nextSnapshot) =>
            TryPublishHostUpdate(nextSnapshot, out _);

        public bool TryPublishHostUpdate(HubPresentationSnapshot nextSnapshot, out string error)
        {
            error = string.Empty;
            LastHostPublishError = string.Empty;
            LastHostPublishFailed = false;

            if (!_isHostSessionActive || nextSnapshot == null)
            {
                error = "Host session is not active or snapshot is null.";
                LastHostPublishError = error;
                LastHostPublishFailed = true;
                return false;
            }

            if (nextSnapshot.ContentHash == _hostPublishedHash && _cachedHostWirePayload != null)
                return false;

            uint nextRev = nextSnapshot.Revision > _hostPublishedRevision
                ? nextSnapshot.Revision
                : unchecked(_hostPublishedRevision + 1u);
            if (nextRev == 0u) nextRev = 1u;

            HubPresentationSnapshot normalized = nextRev == nextSnapshot.Revision
                ? nextSnapshot
                : new HubPresentationSnapshot(
                    nextRev,
                    nextSnapshot.OwnerId,
                    nextSnapshot.ActiveFestivalId,
                    nextSnapshot.IsFestivalPeakDay,
                    nextSnapshot.Rooms,
                    nextSnapshot.SchemaVersion);

            if (!HubPresentationSnapshotCodec.TryEncode(normalized, out byte[] wire, out string encodeErr))
            {
                error = encodeErr ?? "Failed to encode host snapshot.";
                LastHostPublishError = error;
                LastHostPublishFailed = true;
                return false;
            }

            _hostPublishedRevision = normalized.Revision;
            _hostPublishedHash = normalized.ContentHash;
            _cachedHostWirePayload = wire;

            _transport?.BroadcastToPeers(_hostSessionEpoch, _hostPublishedRevision, wire);
            return true;
        }

        public HubRemoteSnapshotReceipt ReceiveRemoteSnapshot(uint stateEpoch, uint wireRevision, byte[] payload)
        {
            if (stateEpoch == 0u)
                return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedInvalid, EpochMirrorRejection.InvalidState, "StateEpoch must be non-zero.");

            if (_isHostSessionActive)
                return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedInvalid, EpochMirrorRejection.InvalidTransition, "Host ignores remote hub snapshots.");

            if (_requireExplicitGuestSession || _explicitGuestLifecycleUsed)
            {
                if (!_isGuestSessionActive)
                    return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedStaleEpoch, EpochMirrorRejection.StaleEpoch, "No active guest session; rejecting late/unsolicited remote hub snapshot.");
                if (stateEpoch != _guestSessionEpoch)
                    return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedStaleEpoch, EpochMirrorRejection.StaleEpoch, $"Snapshot epoch {stateEpoch} does not match active guest session epoch {_guestSessionEpoch}.");
            }
            else if (_lastEndedEpoch != 0u && stateEpoch <= _lastEndedEpoch)
            {
                return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedStaleEpoch, EpochMirrorRejection.StaleEpoch, $"Rejecting stale snapshot from ended epoch {stateEpoch} (ended={_lastEndedEpoch}).");
            }

            if (!HubPresentationSnapshotCodec.TryDecode(payload, out HubPresentationSnapshot snapshot, out string decodeError))
                return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedInvalid, EpochMirrorRejection.InvalidState, decodeError);

            if (wireRevision != 0u && wireRevision != snapshot.Revision)
                return new HubRemoteSnapshotReceipt(false, HubSnapshotApplyOutcome.RejectedInvalid, EpochMirrorRejection.InvalidState, "Wire revision mismatches decoded snapshot revision.");

            uint eventId = unchecked(++_guestEventCounter);
            if (eventId == 0u) eventId = _guestEventCounter = 1u;

            if (!_guestMirror.TryApply(snapshot, stateEpoch, eventId, snapshot.Revision, MirrorStateChange.Update, out EpochMirrorRejection mirrorReject))
            {
                var mapped = mirrorReject == EpochMirrorRejection.StaleEpoch
                    ? HubSnapshotApplyOutcome.RejectedStaleEpoch
                    : (mirrorReject == EpochMirrorRejection.StaleRevision
                        ? HubSnapshotApplyOutcome.RejectedStaleRevision
                        : HubSnapshotApplyOutcome.RejectedInvalid);
                return new HubRemoteSnapshotReceipt(false, mapped, mirrorReject, mirrorReject.ToString());
            }

            HubSnapshotApplyOutcome outcome = _authority.ApplyRemoteSnapshot(stateEpoch, snapshot);
            bool ok = outcome == HubSnapshotApplyOutcome.Applied || outcome == HubSnapshotApplyOutcome.DuplicateIgnored;
            return new HubRemoteSnapshotReceipt(ok, outcome, EpochMirrorRejection.None, string.Empty);
        }

        public void EndSession()
        {
            uint ended = Math.Max(_hostSessionEpoch, Math.Max(_guestSessionEpoch, _authority.RemoteEpoch));
            if (ended > _lastEndedEpoch)
                _lastEndedEpoch = ended;

            _isHostSessionActive = false;
            _isGuestSessionActive = false;
            _hostSessionEpoch = 0u;
            _guestSessionEpoch = 0u;
            _hostPublishedRevision = 0u;
            _hostPublishedHash = 0UL;
            _cachedHostWirePayload = null;
            _guestEventCounter = 0u;
            _guestMirror.Reset();
            _authority.ExitRemoteSession();
        }
    }
}
