using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Motion
{
    /// <summary>
    /// Bounded sequence-indexed ring buffer storing unacknowledged owner inputs for deterministic prediction replay.
    /// </summary>
    public sealed class InputRingBuffer<TInput>
    {
        private struct Entry
        {
            public bool Occupied;
            public uint Sequence;
            public TInput Payload;
        }

        private readonly Entry[] slots;
        private uint latestSequence;
        private bool hasLatest;
        private int count;

        public InputRingBuffer(int capacity = 128)
        {
            if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be >= 2.");
            slots = new Entry[capacity];
        }

        public int Capacity => slots.Length;
        public int Count => count;
        public uint LatestSequence => latestSequence;

        private static bool IsNewer(uint a, uint b) => unchecked((int)(a - b)) > 0;

        public void Clear()
        {
            Array.Clear(slots, 0, slots.Length);
            latestSequence = 0u;
            hasLatest = false;
            count = 0;
        }

        public void Record(uint sequence, in TInput input)
        {
            if (sequence == 0u) throw new ArgumentOutOfRangeException(nameof(sequence), "Input sequence must be >= 1.");
            int index = (int)(sequence % (uint)slots.Length);
            if (slots[index].Occupied && IsNewer(slots[index].Sequence, sequence))
                return; // Reject stale write that would overwrite a newer unacked input.
            if (!slots[index].Occupied) count++;
            slots[index] = new Entry { Occupied = true, Sequence = sequence, Payload = input };
            if (!hasLatest || IsNewer(sequence, latestSequence))
            {
                latestSequence = sequence;
                hasLatest = true;
            }
        }

        public bool TryGet(uint sequence, out TInput input)
        {
            if (sequence == 0u)
            {
                input = default;
                return false;
            }
            ref readonly var slot = ref slots[(int)(sequence % (uint)slots.Length)];
            if (slot.Occupied && slot.Sequence == sequence)
            {
                input = slot.Payload;
                return true;
            }
            input = default;
            return false;
        }

        public int PruneUpTo(uint acknowledgedSequence)
        {
            int removed = 0;
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].Occupied && !IsNewer(slots[i].Sequence, acknowledgedSequence))
                {
                    slots[i] = default;
                    count--;
                    removed++;
                }
            }
            if (count == 0) hasLatest = false;
            return removed;
        }

        /// <summary>
        /// Copies all stored inputs with sequence strictly newer than <paramref name="afterSequence"/> in ascending sequence order.
        /// </summary>
        public int CopyAfter(uint afterSequence, List<TInput> destination)
        {
            TryCopyAfter(afterSequence, destination, out _);
            return destination.Count;
        }

        /// <summary>
        /// Copies all stored inputs with sequence strictly newer than <paramref name="afterSequence"/> in ascending sequence order.
        /// Returns false with <paramref name="overflowRequiresHardReset"/> = true when unacknowledged span exceeds ring capacity,
        /// signaling callers to perform a deterministic hard reset rather than replaying a truncated history window.
        /// </summary>
        public bool TryCopyAfter(uint afterSequence, List<TInput> destination, out bool overflowRequiresHardReset)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            overflowRequiresHardReset = false;
            if (count == 0 || !hasLatest || !IsNewer(latestSequence, afterSequence)) return true;

            uint span = unchecked(latestSequence - afterSequence);
            uint window = (uint)slots.Length;
            if (span > window)
            {
                overflowRequiresHardReset = true;
                return false;
            }

            uint start = unchecked(latestSequence - span + 1u);
            for (uint offset = 0u; offset < span; offset++)
            {
                uint seq = unchecked(start + offset);
                if (seq == 0u) continue;
                if (TryGet(seq, out var payload))
                    destination.Add(payload);
            }
            return true;
        }
    }

    public struct StateProjectionSample
    {
        public double ServerTime;
        public uint Epoch;
        public MotionVector3 Position;
        public MotionVector3 Velocity;
        public MotionVector3 Forward;
    }

    /// <summary>
    /// Remote observer interpolation buffer with adaptive delay window and bounded velocity extrapolation.
    /// Automatically discards stale history when entity epoch advances.
    /// </summary>
    public sealed class StateProjectionBuffer
    {
        private readonly List<StateProjectionSample> samples;
        private readonly int maxSamples;
        private uint currentEpoch;

        public StateProjectionBuffer(int maxSamples = 32, float interpolationDelaySeconds = 0.08f, float maxExtrapolationSeconds = 0.15f)
        {
            if (maxSamples < 2) throw new ArgumentOutOfRangeException(nameof(maxSamples));
            this.maxSamples = maxSamples;
            samples = new List<StateProjectionSample>(maxSamples);
            InterpolationDelaySeconds = interpolationDelaySeconds >= 0f ? interpolationDelaySeconds : 0.08f;
            MaxExtrapolationSeconds = maxExtrapolationSeconds >= 0f ? maxExtrapolationSeconds : 0.15f;
        }

        public float InterpolationDelaySeconds { get; set; }
        public float MaxExtrapolationSeconds { get; set; }
        public int Count => samples.Count;
        public uint CurrentEpoch => currentEpoch;

        public void Clear()
        {
            samples.Clear();
            currentEpoch = 0u;
        }

        public void Push(in StateProjectionSample sample)
        {
            if (!double.IsFinite(sample.ServerTime) || !sample.Position.IsFinite || !sample.Velocity.IsFinite)
                return;

            if (currentEpoch != 0u && sample.Epoch < currentEpoch)
                return;

            if (sample.Epoch > currentEpoch)
            {
                samples.Clear();
                currentEpoch = sample.Epoch;
            }

            int insertAt = samples.Count;
            while (insertAt > 0 && samples[insertAt - 1].ServerTime > sample.ServerTime)
                insertAt--;

            if (insertAt > 0 && Math.Abs(samples[insertAt - 1].ServerTime - sample.ServerTime) <= 1e-6d)
            {
                samples[insertAt - 1] = sample;
            }
            else
            {
                samples.Insert(insertAt, sample);
            }

            if (samples.Count > maxSamples)
                samples.RemoveRange(0, samples.Count - maxSamples);
        }

        public bool TrySample(double renderServerTime, out StateProjectionSample sampled, out bool extrapolated)
        {
            sampled = default;
            extrapolated = false;
            if (samples.Count == 0 || !double.IsFinite(renderServerTime)) return false;

            double targetTime = renderServerTime - InterpolationDelaySeconds;
            if (samples.Count == 1 || targetTime <= samples[0].ServerTime)
            {
                sampled = samples[0];
                return true;
            }

            var latest = samples[samples.Count - 1];
            if (targetTime >= latest.ServerTime)
            {
                float dt = (float)Math.Min(MaxExtrapolationSeconds, Math.Max(0d, targetTime - latest.ServerTime));
                extrapolated = dt > 1e-6f;
                sampled = new StateProjectionSample
                {
                    ServerTime = latest.ServerTime + dt,
                    Epoch = latest.Epoch,
                    Position = latest.Position + latest.Velocity * dt,
                    Velocity = latest.Velocity,
                    Forward = latest.Forward
                };
                return true;
            }

            for (int i = 0; i < samples.Count - 1; i++)
            {
                var a = samples[i];
                var b = samples[i + 1];
                if (targetTime >= a.ServerTime && targetTime <= b.ServerTime)
                {
                    double span = b.ServerTime - a.ServerTime;
                    float t = span > 1e-6d ? (float)((targetTime - a.ServerTime) / span) : 1f;
                    MotionVector3 fwd = MotionVector3.Lerp(a.Forward, b.Forward, t);
                    sampled = new StateProjectionSample
                    {
                        ServerTime = targetTime,
                        Epoch = b.Epoch,
                        Position = MotionVector3.Lerp(a.Position, b.Position, t),
                        Velocity = MotionVector3.Lerp(a.Velocity, b.Velocity, t),
                        Forward = fwd.LengthSquared > 1e-8f ? fwd.Normalized : b.Forward
                    };
                    return true;
                }
            }

            sampled = latest;
            return true;
        }
    }
}
