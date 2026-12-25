using System;
using System.Collections.Generic;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// Bounded, non-sliding window for cosmetic repeats only. Probe before creating a
    /// voice or effect and record only a successful output. Distinct keys never block
    /// each other. Overflow forgets the oldest key, not the incoming effect.
    /// </summary>
    public sealed class FeedbackRepeatWindow<TKey> where TKey : struct, IEquatable<TKey>
    {
        private readonly Dictionary<TKey, double> deadlines;
        private readonly TKey[] order;
        private readonly double interval;
        private int head;
        private double lastTime = double.NegativeInfinity;

        public FeedbackRepeatWindow(int capacity, double intervalSeconds)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (!(intervalSeconds > 0) || double.IsInfinity(intervalSeconds))
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            deadlines = new Dictionary<TKey, double>(capacity);
            order = new TKey[capacity];
            interval = intervalSeconds;
        }

        public bool Contains(TKey key, double now)
        {
            if (!(now >= 0) || double.IsInfinity(now)) return false;
            if (now < lastTime) Reset();
            lastTime = now;
            while (deadlines.Count > 0 && deadlines[order[head]] <= now) RemoveOldest();
            return deadlines.ContainsKey(key);
        }

        public void Record(TKey key, double now)
        {
            if (!(now >= 0) || double.IsInfinity(now) || Contains(key, now)) return;
            if (deadlines.Count == order.Length) RemoveOldest();
            order[(head + deadlines.Count) % order.Length] = key;
            deadlines[key] = now + interval;
        }

        private void RemoveOldest()
        {
            deadlines.Remove(order[head]);
            order[head] = default;
            head = (head + 1) % order.Length;
        }

        public void Reset()
        {
            deadlines.Clear();
            Array.Clear(order, 0, order.Length);
            head = 0;
            lastTime = double.NegativeInfinity;
        }
    }
}
