using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// Optional attack/impact balance for a single listener. A rolling count of distinct
    /// contacts engages a short hold. Only new outputs are scaled, so stale pooled voices
    /// cannot be retuned. Use the same monotonic clock as the mixer.
    /// </summary>
    public sealed class FeedbackAudioFocus
    {
        private readonly double[] contacts;
        private readonly double window, hold;
        private int index, count;
        private double denseUntil, lastTime, cue;
        private float direction;

        public FeedbackAudioFocus(int threshold = 16, double windowSeconds = .20, double holdSeconds = .45)
        {
            if (threshold < 2) throw new ArgumentOutOfRangeException(nameof(threshold));
            if (!(windowSeconds > 0) || double.IsInfinity(windowSeconds))
                throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            if (!(holdSeconds > 0) || double.IsInfinity(holdSeconds))
                throw new ArgumentOutOfRangeException(nameof(holdSeconds));
            contacts = new double[threshold];
            window = windowSeconds;
            hold = holdSeconds;
            Reset();
        }

        public void Reset()
        {
            count = index = 0;
            lastTime = cue = denseUntil = double.NegativeInfinity;
            direction = 0;
        }

        public bool Dense(double now)
        {
            if (!(now >= 0) || double.IsInfinity(now)) return false;
            if (now < lastTime) Reset();
            lastTime = now;
            return now < denseUntil;
        }

        public void Observe(double now)
        {
            if (!(now >= 0) || double.IsInfinity(now)) return;
            Dense(now);
            contacts[index] = now;
            index = (index + 1) % contacts.Length;
            if (count < contacts.Length) count++;
            if (count == contacts.Length && now - contacts[index] <= window)
                denseUntil = now + hold;
        }

        /// <summary>Notify only after a protected cue actually starts. Direction is listener-relative.</summary>
        public void Protect(double now, float horizontal)
        {
            if (!(now >= 0) || double.IsInfinity(now)) return;
            Dense(now);
            cue = now;
            direction = FeedbackAudioSettings.Finite(horizontal) ? Math.Max(-1, Math.Min(1, horizontal)) : 0;
        }

        private float Envelope(double now) =>
            (float)Math.Max(0, Math.Min(1, (.22 - (now - cue)) / .12));

        public float SecondaryGain(double now) => Dense(now) ? .52f - .33f * Envelope(now) : 1;

        public float ImpactGain(FeedbackAudioPart part, double now)
        {
            if (!Dense(now)) return 1;
            float focus = Envelope(now);
            if (part == FeedbackAudioPart.Weight) return .94f - .24f * focus;
            if (part == FeedbackAudioPart.Detail) return .88f - .36f * focus;
            return .78f - .37f * focus;
        }

        public float Direction(double now) => Dense(now) ?
            direction * (float)Math.Max(0, Math.Min(1, (.38 - (now - cue)) / .18)) : 0;

        internal double AccentInterval(FeedbackAudioPart part, double now)
        {
            if (!Dense(now)) return 0;
            return part == FeedbackAudioPart.Weight ? .195 : .135;
        }
    }
}
