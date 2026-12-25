using System;
using System.Collections.Generic;

namespace ZeroEngine.GameFeel
{
    public readonly struct FeedbackFlashFatiguePolicy
    {
        public static readonly FeedbackFlashFatiguePolicy Default = new(0.52f, 0.55f, 1.60f, 128);

        public float MinGain { get; }
        public float FatigueStep { get; }
        public float RecoveryRate { get; }
        public int Capacity { get; }

        public FeedbackFlashFatiguePolicy(float minGain, float fatigueStep, float recoveryRate, int capacity = 128)
        {
            Validate(minGain, fatigueStep, recoveryRate, capacity);
            MinGain = minGain;
            FatigueStep = fatigueStep;
            RecoveryRate = recoveryRate;
            Capacity = capacity;
        }

        internal static void Validate(FeedbackFlashFatiguePolicy policy) =>
            Validate(policy.MinGain, policy.FatigueStep, policy.RecoveryRate, policy.Capacity);

        private static void Validate(float minGain, float fatigueStep, float recoveryRate, int capacity)
        {
            if (!float.IsFinite(minGain) || minGain < 0f || minGain > 1f)
                throw new ArgumentOutOfRangeException(nameof(minGain));
            if (!float.IsFinite(fatigueStep) || fatigueStep < 0f || fatigueStep > 1f)
                throw new ArgumentOutOfRangeException(nameof(fatigueStep));
            if (!float.IsFinite(recoveryRate) || !(recoveryRate > 0f))
                throw new ArgumentOutOfRangeException(nameof(recoveryRate));
            if (capacity < 1)
                throw new ArgumentOutOfRangeException(nameof(capacity));
        }
    }

    public readonly struct FeedbackFlashFatigueTicket
    {
        internal readonly double HitTime;
        internal readonly float NextFatigue;
        internal readonly int MaxRecentPriority;
        internal readonly bool Valid;

        internal FeedbackFlashFatigueTicket(double hitTime, float nextFatigue, int maxRecentPriority)
        {
            HitTime = hitTime;
            NextFatigue = nextFatigue;
            MaxRecentPriority = maxRecentPriority;
            Valid = true;
        }
    }

    /// <summary>
    /// Bounded, per-target anti-strobe fatigue policy for repeated hit flashes.
    /// Preserves the first hit and first strict priority upgrade at full 1.0 gain,
    /// smoothly attenuates sustained high-frequency bursts even after individual
    /// flashes expire, prevents alternating low/high priority strobe bypass, and
    /// recovers strictly along the caller-owned monotonic clock.
    /// </summary>
    public sealed class FeedbackFlashFatigue<TKey> where TKey : notnull
    {
        private struct Entry
        {
            public double LastHitTime;
            public float Fatigue;
            public int MaxRecentPriority;
        }

        private readonly FeedbackFlashFatiguePolicy policy;
        private readonly Dictionary<TKey, Entry> entries;
        private readonly List<TKey> scratchPrune = new();
        private readonly Func<TKey, bool> isAlive;
        private readonly double maxLifetimeSeconds;

        public FeedbackFlashFatiguePolicy Policy => policy;
        public int TrackedCount => entries.Count;

        public FeedbackFlashFatigue(
            FeedbackFlashFatiguePolicy? policy = null,
            IEqualityComparer<TKey> comparer = null,
            Func<TKey, bool> isAlive = null)
        {
            var resolved = policy ?? FeedbackFlashFatiguePolicy.Default;
            FeedbackFlashFatiguePolicy.Validate(resolved);
            this.policy = resolved;
            entries = new Dictionary<TKey, Entry>(Math.Min(this.policy.Capacity, 32), comparer);
            this.isAlive = isAlive;
            maxLifetimeSeconds = (1.0d / this.policy.RecoveryRate) + 0.05d;
        }

        /// <summary>
        /// Evaluates the gain in [MinGain, 1] without mutating state. Call <see cref="Commit"/>
        /// only after the flash is actually accepted and rendered.
        /// </summary>
        public float Evaluate(TKey key, int priority, double nowSeconds, out FeedbackFlashFatigueTicket ticket)
        {
            double now = double.IsFinite(nowSeconds) && nowSeconds >= 0d ? nowSeconds : 0d;
            if (entries.TryGetValue(key, out var prev))
            {
                double elapsed = now - prev.LastHitTime;
                if (elapsed < 0d) elapsed = 0d;
                float decayed = Math.Max(0f, prev.Fatigue - (float)(elapsed * policy.RecoveryRate));
                if (decayed > 0f)
                {
                    bool strictUpgrade = priority > prev.MaxRecentPriority;
                    float gain = strictUpgrade ? 1f : 1f + (policy.MinGain - 1f) * decayed;
                    ticket = new FeedbackFlashFatigueTicket(
                        now,
                        Math.Min(1f, decayed + policy.FatigueStep),
                        strictUpgrade ? priority : prev.MaxRecentPriority);
                    return gain;
                }
            }

            ticket = new FeedbackFlashFatigueTicket(now, policy.FatigueStep, priority);
            return 1f;
        }

        public void Commit(TKey key, in FeedbackFlashFatigueTicket ticket)
        {
            if (!ticket.Valid) return;

            if (entries.Count >= policy.Capacity && !entries.ContainsKey(key))
            {
                scratchPrune.Clear();
                foreach (var kv in entries)
                {
                    if ((isAlive != null && !isAlive(kv.Key)) ||
                        ComputeDecayedFatigue(kv.Value, ticket.HitTime) <= 0f ||
                        ticket.HitTime - kv.Value.LastHitTime >= maxLifetimeSeconds)
                    {
                        scratchPrune.Add(kv.Key);
                    }
                }
                for (int i = 0; i < scratchPrune.Count; i++)
                    entries.Remove(scratchPrune[i]);
                scratchPrune.Clear();

                if (entries.Count >= policy.Capacity)
                {
                    bool hasVictim = false;
                    TKey victimKey = default;
                    float lowestFatigue = float.PositiveInfinity;
                    double oldestHitTime = double.PositiveInfinity;
                    foreach (var kv in entries)
                    {
                        float decayed = ComputeDecayedFatigue(kv.Value, ticket.HitTime);
                        if (!hasVictim ||
                            decayed < lowestFatigue - 1e-6f ||
                            (Math.Abs(decayed - lowestFatigue) <= 1e-6f && kv.Value.LastHitTime < oldestHitTime))
                        {
                            hasVictim = true;
                            victimKey = kv.Key;
                            lowestFatigue = decayed;
                            oldestHitTime = kv.Value.LastHitTime;
                        }
                    }
                    if (hasVictim)
                        entries.Remove(victimKey);
                }
            }

            entries[key] = new Entry
            {
                LastHitTime = ticket.HitTime,
                Fatigue = ticket.NextFatigue,
                MaxRecentPriority = ticket.MaxRecentPriority,
            };
        }

        public void Clear(TKey key)
        {
            entries.Remove(key);
        }

        public void Reset()
        {
            entries.Clear();
            scratchPrune.Clear();
        }

        private float ComputeDecayedFatigue(in Entry entry, double nowSeconds)
        {
            double elapsed = nowSeconds - entry.LastHitTime;
            if (elapsed < 0d) elapsed = 0d;
            return Math.Max(0f, entry.Fatigue - (float)(elapsed * policy.RecoveryRate));
        }
    }
}
