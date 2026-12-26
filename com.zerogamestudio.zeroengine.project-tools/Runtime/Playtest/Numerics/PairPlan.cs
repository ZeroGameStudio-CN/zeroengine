using System;
using System.Collections.Generic;
using System.Text;

namespace ZeroEngine.Playtest.Numerics
{
    public enum PairOrderPolicy
    {
        AlternatingAbBa = 0,
        FixedAb = 1,
        SeededBalanced = 2
    }

    public enum ExperimentArm
    {
        ArmA = 0,
        ArmB = 1
    }

    public enum MetricDirection
    {
        HigherIsBetter = 0,
        LowerIsBetter = 1
    }

    public sealed class MetricSpec
    {
        public string MetricId { get; }
        public string DisplayName { get; }
        public string Unit { get; }
        public MetricDirection Direction { get; }
        public double MinBaselineForRelativePercent { get; }
        public double DefaultNoiseDriftThresholdPct { get; }

        public MetricSpec(
            string metricId,
            MetricDirection direction,
            string displayName = null,
            string unit = "",
            double minBaselineForRelativePercent = 1e-3,
            double defaultNoiseDriftThresholdPct = 5.0)
        {
            if (string.IsNullOrWhiteSpace(metricId))
                throw new ArgumentException("MetricId is required.", nameof(metricId));
            MetricId = metricId;
            Direction = direction;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? metricId : displayName;
            Unit = unit ?? string.Empty;
            MinBaselineForRelativePercent = Math.Max(0d, minBaselineForRelativePercent);
            DefaultNoiseDriftThresholdPct = Math.Max(0d, defaultNoiseDriftThresholdPct);
        }
    }

    /// <summary>
    /// Fixed, platform-independent SplitMix64 + Xoshiro256** PRNG (algorithm version: xoshiro256ss.v1).
    /// Completely isolated from UnityEngine.Random and System.Random.
    /// </summary>
    public sealed class DeterministicRng64
    {
        public const string AlgorithmVersion = "xoshiro256ss.v1";

        private ulong _s0;
        private ulong _s1;
        private ulong _s2;
        private ulong _s3;

        public DeterministicRng64(ulong seed)
        {
            ulong z = seed;
            _s0 = SplitMix64(ref z);
            _s1 = SplitMix64(ref z);
            _s2 = SplitMix64(ref z);
            _s3 = SplitMix64(ref z);
        }

        public ulong NextUInt64()
        {
            ulong result = RotateLeft(_s1 * 5UL, 7) * 9UL;
            ulong t = _s1 << 17;

            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;
            _s2 ^= t;
            _s3 = RotateLeft(_s3, 45);
            return result;
        }

        public int NextInt(int exclusiveMax)
        {
            if (exclusiveMax <= 0)
                throw new ArgumentOutOfRangeException(nameof(exclusiveMax), "exclusiveMax must be positive.");
            ulong range = (ulong)exclusiveMax;
            ulong threshold = (0UL - range) % range;
            while (true)
            {
                ulong r = NextUInt64();
                if (r >= threshold)
                    return (int)(r % range);
            }
        }

        public double NextUnitDouble()
        {
            // 53-bit precision uniform double in [0, 1).
            return (NextUInt64() >> 11) * (1.0 / (1UL << 53));
        }

        public static ulong SplitMix64(ref ulong state)
        {
            ulong z = (state += 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        private static ulong RotateLeft(ulong x, int k) => (x << k) | (x >> (64 - k));
    }

    /// <summary>
    /// Immutable identity for a matched A/B trial pair.
    /// Intentionally excludes the varied CandidateId so Arm A and Arm B share the exact same key.
    /// </summary>
    public readonly struct PairKey : IEquatable<PairKey>, IComparable<PairKey>
    {
        public string ExperimentId { get; }
        public string ExperimentVersion { get; }
        public string ScenarioId { get; }
        public string ScenarioVersion { get; }
        public string BaselineDigest { get; }
        public string StrategyId { get; }
        public ulong Seed { get; }
        public int RepeatIndex { get; }

        public PairKey(
            string experimentId,
            string experimentVersion,
            string scenarioId,
            string scenarioVersion,
            string baselineDigest,
            string strategyId,
            ulong seed,
            int repeatIndex)
        {
            ExperimentId = experimentId ?? string.Empty;
            ExperimentVersion = experimentVersion ?? string.Empty;
            ScenarioId = scenarioId ?? string.Empty;
            ScenarioVersion = scenarioVersion ?? string.Empty;
            BaselineDigest = baselineDigest ?? string.Empty;
            StrategyId = strategyId ?? string.Empty;
            Seed = seed;
            RepeatIndex = repeatIndex;
        }

        public string ToCanonicalString() =>
            $"{ExperimentId}@{ExperimentVersion}|{ScenarioId}@{ScenarioVersion}|{BaselineDigest}|{StrategyId}|seed={Seed}|rep={RepeatIndex}";

        public bool Equals(PairKey other) =>
            Seed == other.Seed
            && RepeatIndex == other.RepeatIndex
            && string.Equals(ExperimentId, other.ExperimentId, StringComparison.Ordinal)
            && string.Equals(ExperimentVersion, other.ExperimentVersion, StringComparison.Ordinal)
            && string.Equals(ScenarioId, other.ScenarioId, StringComparison.Ordinal)
            && string.Equals(ScenarioVersion, other.ScenarioVersion, StringComparison.Ordinal)
            && string.Equals(BaselineDigest, other.BaselineDigest, StringComparison.Ordinal)
            && string.Equals(StrategyId, other.StrategyId, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is PairKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + StringComparer.Ordinal.GetHashCode(ExperimentId ?? string.Empty);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(ExperimentVersion ?? string.Empty);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(ScenarioId ?? string.Empty);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(ScenarioVersion ?? string.Empty);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(BaselineDigest ?? string.Empty);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(StrategyId ?? string.Empty);
                h = h * 31 + Seed.GetHashCode();
                h = h * 31 + RepeatIndex;
                return h;
            }
        }

        public int CompareTo(PairKey other)
        {
            int c = string.CompareOrdinal(ExperimentId, other.ExperimentId);
            if (c != 0) return c;
            c = string.CompareOrdinal(ExperimentVersion, other.ExperimentVersion);
            if (c != 0) return c;
            c = string.CompareOrdinal(ScenarioId, other.ScenarioId);
            if (c != 0) return c;
            c = string.CompareOrdinal(ScenarioVersion, other.ScenarioVersion);
            if (c != 0) return c;
            c = string.CompareOrdinal(BaselineDigest, other.BaselineDigest);
            if (c != 0) return c;
            c = string.CompareOrdinal(StrategyId, other.StrategyId);
            if (c != 0) return c;
            c = RepeatIndex.CompareTo(other.RepeatIndex);
            if (c != 0) return c;
            return Seed.CompareTo(other.Seed);
        }

        public override string ToString() => ToCanonicalString();
    }

    public sealed class PairPlanEntry
    {
        public int PairIndex { get; }
        public PairKey Key { get; }
        public ExperimentArm FirstArm { get; }
        public ExperimentArm SecondArm { get; }

        public PairPlanEntry(int pairIndex, PairKey key, ExperimentArm firstArm, ExperimentArm secondArm)
        {
            PairIndex = pairIndex;
            Key = key;
            FirstArm = firstArm;
            SecondArm = secondArm;
        }
    }

    public sealed class PairPlan
    {
        public string ExperimentId { get; }
        public string ExperimentVersion { get; }
        public string ScenarioId { get; }
        public string ScenarioVersion { get; }
        public string BaselineDigest { get; }
        public string StrategyId { get; }
        public ulong MasterSeed { get; }
        public PairOrderPolicy OrderPolicy { get; }
        public string RngAlgorithmVersion => DeterministicRng64.AlgorithmVersion;
        public string PlanDigest { get; }
        public IReadOnlyList<PairPlanEntry> Entries { get; }

        private PairPlan(
            string experimentId,
            string experimentVersion,
            string scenarioId,
            string scenarioVersion,
            string baselineDigest,
            string strategyId,
            ulong masterSeed,
            PairOrderPolicy orderPolicy,
            List<PairPlanEntry> entries,
            string planDigest)
        {
            ExperimentId = experimentId;
            ExperimentVersion = experimentVersion;
            ScenarioId = scenarioId;
            ScenarioVersion = scenarioVersion;
            BaselineDigest = baselineDigest;
            StrategyId = strategyId;
            MasterSeed = masterSeed;
            OrderPolicy = orderPolicy;
            Entries = entries;
            PlanDigest = planDigest;
        }

        public static PairPlan Create(
            string experimentId,
            string scenarioId,
            ulong masterSeed,
            int pairCount,
            PairOrderPolicy orderPolicy = PairOrderPolicy.AlternatingAbBa,
            string experimentVersion = "1",
            string scenarioVersion = "1",
            string baselineDigest = "baseline.v1",
            string strategyId = "default")
        {
            if (string.IsNullOrWhiteSpace(experimentId))
                throw new ArgumentException("ExperimentId is required.", nameof(experimentId));
            if (string.IsNullOrWhiteSpace(scenarioId))
                throw new ArgumentException("ScenarioId is required.", nameof(scenarioId));
            if (pairCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(pairCount), "pairCount must be positive.");

            ulong seedMix = ComputeFnv1a64(
                experimentId, experimentVersion ?? "1",
                scenarioId, scenarioVersion ?? "1",
                baselineDigest ?? "baseline.v1", strategyId ?? "default",
                masterSeed.ToString());
            var rng = new DeterministicRng64(seedMix);

            var orders = new ExperimentArm[pairCount];
            if (orderPolicy == PairOrderPolicy.FixedAb)
            {
                for (int i = 0; i < pairCount; i++) orders[i] = ExperimentArm.ArmA;
            }
            else if (orderPolicy == PairOrderPolicy.AlternatingAbBa)
            {
                for (int i = 0; i < pairCount; i++) orders[i] = (i & 1) == 0 ? ExperimentArm.ArmA : ExperimentArm.ArmB;
            }
            else
            {
                // SeededBalanced: exact half AB and half BA shuffled deterministically.
                int half = pairCount / 2;
                for (int i = 0; i < pairCount; i++) orders[i] = i < half ? ExperimentArm.ArmA : ExperimentArm.ArmB;
                for (int i = pairCount - 1; i > 0; i--)
                {
                    int swapIdx = rng.NextInt(i + 1);
                    (orders[i], orders[swapIdx]) = (orders[swapIdx], orders[i]);
                }
            }

            var entries = new List<PairPlanEntry>(pairCount);
            var digestParts = new List<string>(pairCount + 6)
            {
                experimentId,
                experimentVersion ?? "1",
                scenarioId,
                scenarioVersion ?? "1",
                baselineDigest ?? "baseline.v1",
                ((int)orderPolicy).ToString()
            };

            for (int i = 0; i < pairCount; i++)
            {
                ulong trialSeed = rng.NextUInt64();
                var key = new PairKey(
                    experimentId,
                    experimentVersion ?? "1",
                    scenarioId,
                    scenarioVersion ?? "1",
                    baselineDigest ?? "baseline.v1",
                    strategyId ?? "default",
                    trialSeed,
                    i);
                var first = orders[i];
                var second = first == ExperimentArm.ArmA ? ExperimentArm.ArmB : ExperimentArm.ArmA;
                entries.Add(new PairPlanEntry(i, key, first, second));
                digestParts.Add($"{key.ToCanonicalString()}:{(int)first}");
            }

            string planDigest = ComputeFnv1a64(digestParts.ToArray()).ToString("x16");
            return new PairPlan(
                experimentId,
                experimentVersion ?? "1",
                scenarioId,
                scenarioVersion ?? "1",
                baselineDigest ?? "baseline.v1",
                strategyId ?? "default",
                masterSeed,
                orderPolicy,
                entries,
                planDigest);
        }

        internal static ulong ComputeFnv1a64(params string[] parts)
        {
            ulong hash = 14695981039346656037UL;
            if (parts != null)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(parts[i] ?? string.Empty);
                    for (int b = 0; b < bytes.Length; b++)
                    {
                        hash ^= bytes[b];
                        hash *= 1099511628211UL;
                    }
                    hash ^= 0x1F;
                    hash *= 1099511628211UL;
                }
            }
            return hash;
        }
    }
}
