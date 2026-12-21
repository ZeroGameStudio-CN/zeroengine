#if ZE_MULTIPLAYER_HAS_TCE_PRESENTATION
using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.TCE.Presentation;

namespace ZeroEngine.Multiplayer.TcePresentation
{
    /// <summary>
    /// Multi-instance concurrent TCE visual frame manager keyed by lease instance ID.
    /// Prevents concurrent auras, beams, or dynamic TCE effects on the same actor from overwriting
    /// each other's single-stream <see cref="ReplicatedTceVisualChannel"/> state while providing
    /// per-lease delta deduplication and epoch-scoped recovery.
    /// </summary>
    public sealed class ReplicatedTceVisualLeaseRegistry
    {
        private sealed class EncodedCacheEntry
        {
            public TceVisualFrame LastFrame;
            public byte[] LastEncoded;
        }

        private readonly Dictionary<uint, ReplicatedTceVisualChannel> _channels =
            new Dictionary<uint, ReplicatedTceVisualChannel>();
        private readonly Dictionary<uint, EncodedCacheEntry> _encodeCache =
            new Dictionary<uint, EncodedCacheEntry>();
        private readonly int _maxConcurrentLeases;
        private readonly int _maxPayloadBytes;
        private readonly MirrorInstancePolicy _policy;
        private uint _epoch;

        public ReplicatedTceVisualLeaseRegistry(
            int maxConcurrentLeases = 128,
            MirrorInstancePolicy policy = MirrorInstancePolicy.ReplaceFromSnapshot,
            int maxPayloadBytes = TceVisualFrame.MaximumBytes)
        {
            if (maxConcurrentLeases <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxConcurrentLeases));
            }

            if (maxPayloadBytes <= 0 || maxPayloadBytes > TceVisualFrame.MaximumBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));
            }

            _maxConcurrentLeases = maxConcurrentLeases;
            _policy = policy;
            _maxPayloadBytes = maxPayloadBytes;
        }

        public uint Epoch => _epoch;
        public int ActiveLeaseCount => _channels.Count;
        public int MaxConcurrentLeases => _maxConcurrentLeases;
        public int MaxPayloadBytes => _maxPayloadBytes;

        /// <summary>
        /// Authority-side helper: encodes <paramref name="frame"/> only when its visual controls differ
        /// from the last encoded frame for <paramref name="leaseInstanceId"/>, reusing cached bytes otherwise.
        /// </summary>
        public bool TryEncodeIfChanged(
            uint leaseInstanceId,
            TceVisualFrame frame,
            out byte[] payload,
            out bool changed)
        {
            payload = null;
            changed = false;
            if (leaseInstanceId == 0u || frame == null)
            {
                return false;
            }

            if (!_encodeCache.TryGetValue(leaseInstanceId, out EncodedCacheEntry cache))
            {
                if (_encodeCache.Count >= _maxConcurrentLeases)
                {
                    return false;
                }

                cache = new EncodedCacheEntry();
                _encodeCache[leaseInstanceId] = cache;
            }

            if (cache.LastFrame != null && cache.LastFrame.ControlsEqual(frame))
            {
                payload = cache.LastEncoded;
                changed = false;
                return payload != null;
            }

            if (!ReplicatedTceVisualChannel.TryEncodeFrame(frame, out byte[] encoded, _maxPayloadBytes))
            {
                return false;
            }

            cache.LastFrame = frame;
            cache.LastEncoded = encoded;
            payload = encoded;
            changed = true;
            return true;
        }

        public bool TryAcceptEncoded(
            uint leaseInstanceId,
            NetworkEntityKey entity,
            uint epoch,
            uint eventId,
            uint revision,
            byte[] encodedFrame,
            MirrorStateChange change,
            out TceVisualFrame decodedFrame,
            out ReplicatedTceFrameRejectReason rejection)
        {
            decodedFrame = null;
            if (leaseInstanceId == 0u)
            {
                rejection = ReplicatedTceFrameRejectReason.InvalidEntity;
                return false;
            }

            if (_epoch != 0u && epoch != _epoch && !MessageSequenceGate.IsNewer(epoch, _epoch))
            {
                rejection = ReplicatedTceFrameRejectReason.StaleEpoch;
                return false;
            }

            if (epoch != 0u && (_epoch == 0u || MessageSequenceGate.IsNewer(epoch, _epoch)))
            {
                Reset(epoch);
            }

            if (!_channels.TryGetValue(leaseInstanceId, out ReplicatedTceVisualChannel channel))
            {
                if (_channels.Count >= _maxConcurrentLeases)
                {
                    rejection = ReplicatedTceFrameRejectReason.PayloadTooLarge;
                    return false;
                }

                channel = new ReplicatedTceVisualChannel(_policy, _maxPayloadBytes);
                _channels[leaseInstanceId] = channel;
            }

            if (!channel.TryAcceptEncoded(entity, epoch, eventId, revision, encodedFrame, change, out decodedFrame, out rejection))
            {
                return false;
            }

            if (change == MirrorStateChange.Close)
            {
                _channels.Remove(leaseInstanceId);
                _encodeCache.Remove(leaseInstanceId);
            }

            return true;
        }

        public bool TryGetActive(uint leaseInstanceId, out ReplicatedTceVisualSample sample)
        {
            if (_channels.TryGetValue(leaseInstanceId, out ReplicatedTceVisualChannel channel) && channel.HasActiveVisual)
            {
                sample = channel.Current;
                return true;
            }

            sample = default;
            return false;
        }

        public bool EndLease(uint leaseInstanceId)
        {
            bool removedChannel = _channels.Remove(leaseInstanceId);
            bool removedCache = _encodeCache.Remove(leaseInstanceId);
            return removedChannel || removedCache;
        }

        public void Reset(uint nextEpoch = 0u)
        {
            _epoch = nextEpoch;
            _channels.Clear();
            _encodeCache.Clear();
        }
    }
}
#endif
