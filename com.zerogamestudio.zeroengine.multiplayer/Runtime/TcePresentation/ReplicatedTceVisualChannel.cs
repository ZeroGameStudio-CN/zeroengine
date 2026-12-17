#if ZE_MULTIPLAYER_HAS_TCE_PRESENTATION
using System;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.TCE.Presentation;

namespace ZeroEngine.Multiplayer.TcePresentation
{
    public enum ReplicatedTceFrameRejectReason : byte
    {
        None = 0,
        InvalidEntity = 1,
        EmptyPayload = 2,
        PayloadTooLarge = 3,
        DecodeFailed = 4,
        StaleEpoch = 5,
        DuplicateEvent = 6,
        StaleEvent = 7,
        StaleRevision = 8,
        InstanceMismatch = 9,
        InvalidTransition = 10,
        TerminalAlreadyAccepted = 11
    }

    public readonly struct ReplicatedTceVisualSample
    {
        public ReplicatedTceVisualSample(NetworkEntityKey entity, TceVisualFrame frame)
        {
            Entity = entity;
            Frame = frame;
        }

        public NetworkEntityKey Entity { get; }
        public TceVisualFrame Frame { get; }
    }

    /// <summary>
    /// Transport-neutral bridge connecting <see cref="EpochVersionedMirror{TState}"/> and
    /// <see cref="NetworkEntityKey"/> with <see cref="TceVisualFrame"/> binary wire frames.
    /// Rejects oversized, corrupt, duplicate, or out-of-epoch visual updates before playback.
    /// </summary>
    public sealed class ReplicatedTceVisualChannel
    {
        private readonly EpochVersionedMirror<ReplicatedTceVisualSample> _mirror;
        private readonly int _maxPayloadBytes;

        public ReplicatedTceVisualChannel(
            MirrorInstancePolicy policy = MirrorInstancePolicy.ReplaceFromSnapshot,
            int maxPayloadBytes = TceVisualFrame.MaximumBytes)
        {
            if (maxPayloadBytes <= 0 || maxPayloadBytes > TceVisualFrame.MaximumBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(maxPayloadBytes));
            }

            _maxPayloadBytes = maxPayloadBytes;
            _mirror = new EpochVersionedMirror<ReplicatedTceVisualSample>(
                (left, right) => left.Entity == right.Entity,
                policy);
        }

        public uint StateEpoch => _mirror.StateEpoch;
        public uint LastEventId => _mirror.LastEventId;
        public bool HasActiveVisual => _mirror.HasActiveState;
        public ReplicatedTceVisualSample Current => _mirror.Current;
        public int MaxPayloadBytes => _maxPayloadBytes;

        public static bool TryEncodeFrame(TceVisualFrame frame, out byte[] payload, int maxPayloadBytes = TceVisualFrame.MaximumBytes)
        {
            payload = null;
            if (frame == null || maxPayloadBytes <= 0 || maxPayloadBytes > TceVisualFrame.MaximumBytes)
            {
                return false;
            }

            try
            {
                byte[] encoded = frame.Encode();
                if (encoded == null || encoded.Length == 0 || encoded.Length > maxPayloadBytes)
                {
                    return false;
                }

                payload = encoded;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool TryAcceptEncoded(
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
            if (!entity.IsValid)
            {
                rejection = ReplicatedTceFrameRejectReason.InvalidEntity;
                return false;
            }

            if (encodedFrame == null || encodedFrame.Length == 0)
            {
                rejection = ReplicatedTceFrameRejectReason.EmptyPayload;
                return false;
            }

            if (encodedFrame.Length > _maxPayloadBytes)
            {
                rejection = ReplicatedTceFrameRejectReason.PayloadTooLarge;
                return false;
            }

            if (!TceVisualFrame.TryDecode(encodedFrame, out TceVisualFrame frame) || frame == null)
            {
                rejection = ReplicatedTceFrameRejectReason.DecodeFailed;
                return false;
            }

            if (!TryAcceptFrame(entity, epoch, eventId, revision, frame, change, out rejection))
            {
                return false;
            }

            decodedFrame = frame;
            return true;
        }

        public bool TryAcceptFrame(
            NetworkEntityKey entity,
            uint epoch,
            uint eventId,
            uint revision,
            TceVisualFrame frame,
            MirrorStateChange change,
            out ReplicatedTceFrameRejectReason rejection)
        {
            if (!entity.IsValid)
            {
                rejection = ReplicatedTceFrameRejectReason.InvalidEntity;
                return false;
            }

            if (frame == null)
            {
                rejection = ReplicatedTceFrameRejectReason.DecodeFailed;
                return false;
            }

            var sample = new ReplicatedTceVisualSample(entity, frame);
            if (!_mirror.TryApply(sample, epoch, eventId, revision, change, out EpochMirrorRejection mirrorReject))
            {
                rejection = MapRejection(mirrorReject);
                return false;
            }

            rejection = ReplicatedTceFrameRejectReason.None;
            return true;
        }

        public void Reset() => _mirror.Reset();

        private static ReplicatedTceFrameRejectReason MapRejection(EpochMirrorRejection reason)
        {
            switch (reason)
            {
                case EpochMirrorRejection.StaleEpoch: return ReplicatedTceFrameRejectReason.StaleEpoch;
                case EpochMirrorRejection.DuplicateEvent: return ReplicatedTceFrameRejectReason.DuplicateEvent;
                case EpochMirrorRejection.StaleEvent: return ReplicatedTceFrameRejectReason.StaleEvent;
                case EpochMirrorRejection.StaleRevision: return ReplicatedTceFrameRejectReason.StaleRevision;
                case EpochMirrorRejection.InstanceMismatch: return ReplicatedTceFrameRejectReason.InstanceMismatch;
                case EpochMirrorRejection.InvalidTransition: return ReplicatedTceFrameRejectReason.InvalidTransition;
                case EpochMirrorRejection.TerminalAlreadyAccepted: return ReplicatedTceFrameRejectReason.TerminalAlreadyAccepted;
                default: return ReplicatedTceFrameRejectReason.InvalidTransition;
            }
        }
    }
}
#endif
