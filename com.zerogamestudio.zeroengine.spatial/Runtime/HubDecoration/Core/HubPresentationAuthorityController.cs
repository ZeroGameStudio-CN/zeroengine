using System;

namespace ZeroEngine.HubDecoration
{
    public enum HubSnapshotApplyOutcome : byte
    {
        Applied = 0,
        DuplicateIgnored = 1,
        RejectedInvalid = 2,
        RejectedStaleEpoch = 3,
        RejectedStaleRevision = 4
    }

    /// <summary>
    /// Owns the local-vs-remote authority mode for hub presentation.
    /// In <see cref="HubAuthorityMode.LocalOwned"/>, local layouts and local festivals govern the hub.
    /// In <see cref="HubAuthorityMode.RemoteReadOnly"/>, the guest displays only the host's admitted
    /// <see cref="HubPresentationSnapshot"/> without touching guest saves or guest preferences,
    /// and cleanly restores <see cref="HubAuthorityMode.LocalOwned"/> upon <see cref="ExitRemoteSession"/>.
    /// </summary>
    public sealed class HubPresentationAuthorityController
    {
        private HubAuthorityMode _mode = HubAuthorityMode.LocalOwned;
        private uint _remoteEpoch;
        private uint _remoteRevision;
        private HubPresentationSnapshot _remoteSnapshot;

        public HubAuthorityMode Mode => _mode;
        public bool IsReadOnly => _mode != HubAuthorityMode.LocalOwned;
        public bool IsGuestPending => _mode == HubAuthorityMode.GuestPending;
        public bool IsRemoteReadOnly => _mode == HubAuthorityMode.RemoteReadOnly;
        public uint RemoteEpoch => _remoteEpoch;
        public uint RemoteRevision => _remoteRevision;
        public HubPresentationSnapshot RemoteSnapshot => _remoteSnapshot;

        public event Action<HubAuthorityMode, HubPresentationSnapshot> OnStateChanged;

        /// <summary>
        /// Immediately locks editing &amp; local persistence when joining a remote host's session,
        /// before the first <see cref="HubPresentationSnapshot"/> arrives over the network.
        /// </summary>
        public bool EnterGuestPending(uint sessionEpoch)
        {
            if (sessionEpoch == 0u)
                return false;
            if (_mode != HubAuthorityMode.LocalOwned)
            {
                if (sessionEpoch < _remoteEpoch)
                    return false;
                // Idempotent re-entry for the same active epoch: preserve existing RemoteReadOnly snapshot & revision fence!
                if (sessionEpoch == _remoteEpoch)
                    return true;
            }

            _mode = HubAuthorityMode.GuestPending;
            _remoteEpoch = sessionEpoch;
            _remoteRevision = 0u;
            _remoteSnapshot = null;
            OnStateChanged?.Invoke(_mode, null);
            return true;
        }

        public HubSnapshotApplyOutcome ApplyRemoteSnapshot(uint sessionEpoch, HubPresentationSnapshot snapshot)
        {
            if (sessionEpoch == 0u || snapshot == null || snapshot.Revision == 0u)
                return HubSnapshotApplyOutcome.RejectedInvalid;

            if (!HubPresentationSnapshotCodec.ValidateSnapshotSemantics(snapshot, out _))
                return HubSnapshotApplyOutcome.RejectedInvalid;

            if (_mode == HubAuthorityMode.GuestPending)
            {
                // In GuestPending, strictly require exact match to the authorized session epoch!
                if (sessionEpoch != _remoteEpoch)
                    return HubSnapshotApplyOutcome.RejectedStaleEpoch;
            }
            else if (_mode == HubAuthorityMode.RemoteReadOnly)
            {
                if (sessionEpoch < _remoteEpoch)
                    return HubSnapshotApplyOutcome.RejectedStaleEpoch;

                if (sessionEpoch == _remoteEpoch)
                {
                    if (snapshot.Revision < _remoteRevision)
                        return HubSnapshotApplyOutcome.RejectedStaleRevision;

                    if (snapshot.Revision == _remoteRevision && _remoteSnapshot != null)
                    {
                        return _remoteSnapshot.ContentHash == snapshot.ContentHash
                            ? HubSnapshotApplyOutcome.DuplicateIgnored
                            : HubSnapshotApplyOutcome.RejectedInvalid;
                    }
                }
            }

            bool sameVisualContent = _mode == HubAuthorityMode.RemoteReadOnly &&
                                     sessionEpoch == _remoteEpoch &&
                                     _remoteSnapshot != null &&
                                     _remoteSnapshot.ContentHash == snapshot.ContentHash;

            _mode = HubAuthorityMode.RemoteReadOnly;
            _remoteEpoch = sessionEpoch;
            _remoteRevision = snapshot.Revision;
            _remoteSnapshot = snapshot;

            if (sameVisualContent)
                return HubSnapshotApplyOutcome.DuplicateIgnored;

            OnStateChanged?.Invoke(_mode, _remoteSnapshot);
            return HubSnapshotApplyOutcome.Applied;
        }

        public bool ExitRemoteSession()
        {
            if (_mode == HubAuthorityMode.LocalOwned && _remoteSnapshot == null)
                return false;

            _mode = HubAuthorityMode.LocalOwned;
            _remoteEpoch = 0u;
            _remoteRevision = 0u;
            _remoteSnapshot = null;
            OnStateChanged?.Invoke(_mode, null);
            return true;
        }

        public ResolvedHubComposition ResolveRoomComposition(
            HubRoomDescriptor room,
            HubRoomLayout localPersonalLayout,
            HubFestivalLayerInput localFestivalLayer,
            HubFestivalOverlayMode localOverlayMode,
            HubDecorationCatalog catalog = null)
        {
            if (room == null)
                throw new ArgumentNullException(nameof(room));

            if (_mode == HubAuthorityMode.RemoteReadOnly && _remoteSnapshot != null)
                return _remoteSnapshot.ToResolvedComposition(room.RoomBindingId);

            if (_mode == HubAuthorityMode.GuestPending)
            {
                return new ResolvedHubComposition(
                    room.RoomBindingId,
                    room.DefaultBaseThemeId,
                    string.Empty,
                    false,
                    HubFestivalOverlayMode.Off,
                    Array.Empty<ResolvedDecorationEntry>(),
                    Array.Empty<SuspendedPersonalEntry>());
            }

            return HubLayerComposer.Compose(room, localPersonalLayout, localFestivalLayer, localOverlayMode, catalog);
        }
    }
}
