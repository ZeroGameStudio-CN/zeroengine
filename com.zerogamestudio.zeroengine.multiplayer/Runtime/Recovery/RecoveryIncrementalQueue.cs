using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace ZeroEngine.Multiplayer.Recovery
{
    public sealed class RecoveryIncrementalFrame
    {
        private readonly byte[] payload;

        public RecoveryIncrementalFrame(ulong sequence, byte[] payload)
        {
            if (sequence == 0ul)
                throw new ArgumentOutOfRangeException(nameof(sequence));
            if (payload == null || payload.Length == 0 || payload.Length > 64 * 1024)
                throw new ArgumentException("Recovery incremental payload is invalid.", nameof(payload));

            Sequence = sequence;
            this.payload = new byte[payload.Length];
            Buffer.BlockCopy(payload, 0, this.payload, 0, payload.Length);
        }

        public ulong Sequence { get; }
        public int Length => payload.Length;

        internal bool HasSamePayload(RecoveryIncrementalFrame other) =>
            CryptographicOperations.FixedTimeEquals(payload, other.payload);

        public byte[] CopyPayload()
        {
            var copy = new byte[payload.Length];
            Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);
            return copy;
        }
    }

    public enum RecoveryIncrementalError
    {
        None = 0,
        Stale = 1,
        ConflictingDuplicate = 2,
        CapacityExceeded = 3,
        Gap = 4,
        InvalidFinalSequence = 5,
        AlreadyDrained = 6
    }

    /// <summary>Buffers ordered, bounded frames for a single recovery barrier.</summary>
    public sealed class RecoveryIncrementalQueue
    {
        private const int MaximumFrames = 2048;
        private const int MaximumPayloadBytes = 4 * 1024 * 1024;
        private readonly SortedDictionary<ulong, RecoveryIncrementalFrame> frames = new();
        private int totalPayloadBytes;
        private bool drained;

        public RecoveryIncrementalQueue(ulong barrierSequence)
        {
            BarrierSequence = barrierSequence;
        }

        public ulong BarrierSequence { get; }
        public int Count => frames.Count;

        public bool TryQueue(
            RecoveryIncrementalFrame frame,
            out RecoveryIncrementalError error)
        {
            if (drained)
            {
                error = RecoveryIncrementalError.AlreadyDrained;
                return false;
            }
            if (frame == null || frame.Sequence <= BarrierSequence)
            {
                error = RecoveryIncrementalError.Stale;
                return false;
            }
            if (frames.TryGetValue(frame.Sequence, out RecoveryIncrementalFrame existing))
            {
                if (existing.HasSamePayload(frame))
                {
                    error = RecoveryIncrementalError.None;
                    return true;
                }
                error = RecoveryIncrementalError.ConflictingDuplicate;
                return false;
            }
            if (frames.Count >= MaximumFrames ||
                totalPayloadBytes + frame.Length > MaximumPayloadBytes)
            {
                error = RecoveryIncrementalError.CapacityExceeded;
                return false;
            }

            frames.Add(frame.Sequence, frame);
            totalPayloadBytes += frame.Length;
            error = RecoveryIncrementalError.None;
            return true;
        }

        public bool TryDrain(
            ulong finalSequence,
            out IReadOnlyList<RecoveryIncrementalFrame> orderedFrames,
            out RecoveryIncrementalError error)
        {
            orderedFrames = Array.Empty<RecoveryIncrementalFrame>();
            if (drained)
            {
                error = RecoveryIncrementalError.AlreadyDrained;
                return false;
            }
            if (finalSequence < BarrierSequence)
            {
                error = RecoveryIncrementalError.InvalidFinalSequence;
                return false;
            }
            if (finalSequence == BarrierSequence)
            {
                if (frames.Count != 0)
                {
                    error = RecoveryIncrementalError.InvalidFinalSequence;
                    return false;
                }
                drained = true;
                error = RecoveryIncrementalError.None;
                return true;
            }
            if (finalSequence - BarrierSequence > MaximumFrames ||
                frames.Count != (int)(finalSequence - BarrierSequence))
            {
                error = RecoveryIncrementalError.Gap;
                return false;
            }

            var result = new RecoveryIncrementalFrame[frames.Count];
            int index = 0;
            foreach (KeyValuePair<ulong, RecoveryIncrementalFrame> pair in frames)
            {
                if (pair.Key != BarrierSequence + (ulong)index + 1ul)
                {
                    error = RecoveryIncrementalError.Gap;
                    return false;
                }
                result[index++] = pair.Value;
            }

            drained = true;
            orderedFrames = Array.AsReadOnly(result);
            error = RecoveryIncrementalError.None;
            return true;
        }
    }
}
