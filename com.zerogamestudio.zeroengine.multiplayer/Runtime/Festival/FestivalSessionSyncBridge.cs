#if ZE_MULTIPLAYER_HAS_FESTIVAL
using System;
using ZeroEngine.Festival;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Festival
{
    public enum FestivalSyncRole : byte
    {
        None = 0,
        Host = 1,
        Client = 2
    }

    /// <summary>
    /// Transport-agnostic coordinator that synchronizes a host's <see cref="FestivalService"/> snapshot
    /// to remote clients with monotonic epoch/sequence gating, late-join state capture, and automatic
    /// local restoration on session teardown.
    /// </summary>
    public sealed class FestivalSessionSyncBridge : IDisposable
    {
        private readonly FestivalService _service;
        private readonly bool _respectLocalOffPreference;
        private readonly bool _trustRemoteClock;
        private readonly MessageSequenceGate _clientSequenceGate = new MessageSequenceGate();

        private Action<uint, uint, string> _hostPublishCallback;
        private FestivalSyncRole _role = FestivalSyncRole.None;
        private uint _epoch;
        private uint _lastPublishedSequence;
        private ReplicatedFestivalState _lastPublishedState;
        private string _lastPublishedPayload;
        private uint _appliedClientEpoch;
        private bool _hasAppliedRemoteState;
        private bool _disposed;

        public FestivalSessionSyncBridge(
            FestivalService service,
            bool respectLocalOffPreference = true,
            bool trustRemoteClock = false)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _respectLocalOffPreference = respectLocalOffPreference;
            _trustRemoteClock = trustRemoteClock;
        }

        public FestivalSyncRole Role => _role;
        public uint Epoch => _role == FestivalSyncRole.Client ? _appliedClientEpoch : _epoch;
        public uint LastPublishedSequence => _lastPublishedSequence;
        public uint LastAppliedSequence => _clientSequenceGate.HasAcceptedSequence ? _clientSequenceGate.LastAcceptedSequence : 0u;
        public string LastPublishedPayload => _lastPublishedPayload;
        public bool HasRemoteStateApplied => _hasAppliedRemoteState;

        /// <summary>
        /// Begins host publication for the given session <paramref name="epoch"/>.
        /// Immediately publishes the current snapshot and subscribes to live <see cref="FestivalService.OnChanged"/> updates.
        /// </summary>
        public void StartHost(uint epoch, Action<uint, uint, string> publishEncodedState)
        {
            ThrowIfDisposed();
            if (publishEncodedState == null)
                throw new ArgumentNullException(nameof(publishEncodedState));

            Stop();

            _role = FestivalSyncRole.Host;
            _epoch = epoch == 0u ? 1u : epoch;
            _hostPublishCallback = publishEncodedState;
            _lastPublishedSequence = 0u;
            _lastPublishedState = null;
            _lastPublishedPayload = null;

            _service.OnChanged += HandleHostServiceChanged;
            PublishHostSnapshot(_service.Current, force: true);
        }

        /// <summary>
        /// Captures the host's latest authoritative state for a newly connected or resyncing peer
        /// without rebroadcasting unchanged state to existing peers.
        /// </summary>
        public bool TryBuildCurrentStateForPeer(out uint epoch, out uint sequence, out string encodedPayload)
        {
            epoch = 0u;
            sequence = 0u;
            encodedPayload = null;

            if (_disposed || _role != FestivalSyncRole.Host)
                return false;

            ReplicatedFestivalState current = ReplicatedFestivalState.FromSnapshot(_service.Current);
            if (_lastPublishedState == null || !current.ContentEquals(_lastPublishedState))
            {
                _lastPublishedState = current;
                _lastPublishedPayload = current.Encode();
                _lastPublishedSequence = NextSequence(_lastPublishedSequence);
            }

            epoch = _epoch;
            sequence = _lastPublishedSequence;
            encodedPayload = _lastPublishedPayload;
            return !string.IsNullOrEmpty(encodedPayload);
        }

        /// <summary>
        /// Forces a host broadcast of the current festival snapshot (for example, after a manual refresh).
        /// </summary>
        public bool ForceRepublishHostState()
        {
            if (_disposed || _role != FestivalSyncRole.Host)
                return false;

            return PublishHostSnapshot(_service.Current, force: true);
        }

        /// <summary>
        /// Begins client synchronization mode. Stale epochs and out-of-order sequences are rejected.
        /// </summary>
        public void StartClient(uint initialEpoch = 0u)
        {
            ThrowIfDisposed();
            Stop();

            _role = FestivalSyncRole.Client;
            _appliedClientEpoch = initialEpoch;
            _clientSequenceGate.Reset();
            _hasAppliedRemoteState = false;
        }

        /// <summary>
        /// Validates and applies a host-encoded festival payload on a client.
        /// Returns false for stale epochs, duplicate/out-of-order sequences, or malformed payloads.
        /// </summary>
        public bool TryApplyEncodedRemoteState(uint epoch, uint sequence, string encodedPayload)
        {
            if (_disposed || _role != FestivalSyncRole.Client)
                return false;

            if (epoch == 0u || sequence == 0u)
                return false;

            if (!ReplicatedFestivalState.TryDecode(encodedPayload, out ReplicatedFestivalState state))
                return false;

            if (epoch != _appliedClientEpoch)
            {
                if (_appliedClientEpoch != 0u && !MessageSequenceGate.IsNewer(epoch, _appliedClientEpoch))
                    return false;

                _appliedClientEpoch = epoch;
                _clientSequenceGate.Reset();
            }

            if (!_clientSequenceGate.TryAccept(sequence))
                return false;

            _hasAppliedRemoteState = true;
            _service.SetRemoteAuthoritySnapshot(state.ToSnapshot(_trustRemoteClock), _respectLocalOffPreference);
            return true;
        }

        /// <summary>
        /// Stops synchronization, unsubscribes host callbacks, and clears any remote authority override
        /// applied by this bridge so local festival evaluation resumes cleanly.
        /// </summary>
        public void Stop()
        {
            if (_role == FestivalSyncRole.Host)
                _service.OnChanged -= HandleHostServiceChanged;

            bool clearRemote = _hasAppliedRemoteState || _role == FestivalSyncRole.Client;
            _role = FestivalSyncRole.None;
            _hostPublishCallback = null;
            _epoch = 0u;
            _lastPublishedSequence = 0u;
            _lastPublishedState = null;
            _lastPublishedPayload = null;
            _appliedClientEpoch = 0u;
            _clientSequenceGate.Reset();
            _hasAppliedRemoteState = false;

            if (clearRemote)
                _service.ClearRemoteAuthoritySnapshot();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            Stop();
            _disposed = true;
        }

        private void HandleHostServiceChanged(FestivalSnapshot snapshot)
        {
            if (_disposed || _role != FestivalSyncRole.Host)
                return;

            PublishHostSnapshot(snapshot, force: false);
        }

        private bool PublishHostSnapshot(FestivalSnapshot snapshot, bool force)
        {
            ReplicatedFestivalState next = ReplicatedFestivalState.FromSnapshot(snapshot);
            if (!force && _lastPublishedState != null && next.ContentEquals(_lastPublishedState))
                return false;

            string encoded = next.Encode();
            uint seq = NextSequence(_lastPublishedSequence);
            _lastPublishedState = next;
            _lastPublishedPayload = encoded;
            _lastPublishedSequence = seq;

            _hostPublishCallback?.Invoke(_epoch, seq, encoded);
            return true;
        }

        private static uint NextSequence(uint current)
        {
            uint next = unchecked(current + 1u);
            return next == 0u ? 1u : next;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(FestivalSessionSyncBridge));
        }
    }
}
#endif
