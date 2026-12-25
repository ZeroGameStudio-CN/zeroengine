using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Playtest.Numerics
{
    public sealed class PairedSummary
    {
        public MetricSpec Metric { get; set; }
        public int TotalPairs { get; set; }
        public int ValidPairCount { get; set; }
        public int ExcludedPairCount { get; set; }
        public int ArmAFailureCount { get; set; }
        public int ArmBFailureCount { get; set; }
        public double ArmAFailureRate { get; set; }
        public double ArmBFailureRate { get; set; }
        public Dictionary<SampleStatus, int> ExclusionCounts { get; } = new();
        public double MedianArmA { get; set; }
        public double MedianArmB { get; set; }
        public double MedianDelta { get; set; }
        public double MeanDelta { get; set; }
        public double P10Delta { get; set; }
        public double P90Delta { get; set; }
        public double Ci95Low { get; set; }
        public double Ci95High { get; set; }
        public double? RelativeMedianDeltaPct { get; set; }
        public bool IsRelativePercentSuppressed { get; set; }
        public bool DirectionAlignedImprovement { get; set; }
        public bool CiExcludesZero { get; set; }
        public List<PairKey> WorstPairKeys { get; } = new();
        public List<PairKey> BestPairKeys { get; } = new();
        public ulong ResamplingSeed { get; set; }
        public int BootstrapIterations { get; set; }
    }

    public sealed class NoiseCheckResult
    {
        public bool Passed { get; set; }
        public double MedianRelativeDriftPct { get; set; }
        public double ThresholdPct { get; set; }
        public bool CiCrossesZero { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    public sealed class InteractionDeltaResult
    {
        public int MatchedSeedCount { get; set; }
        public double MedianInteractionDelta { get; set; }
        public double MeanInteractionDelta { get; set; }
        public double Ci95Low { get; set; }
        public double Ci95High { get; set; }
        public bool IsSignificantPositiveSynergy { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    /// <summary>
    /// Paired nonparametric statistics (median B-A delta, P10/P90, seed-clustered bootstrap 95% CI,
    /// A/A noise verification, and 4-arm interaction synergy delta Y(AB) - Y(A) - Y(B) + Y(Base)).
    /// </summary>
    public static class PairedStats
    {
        public static PairedSummary Summarize(
            PairCollector collector,
            MetricSpec metricSpec,
            ulong resamplingSeed,
            int bootstrapIterations = 2000,
            int worstCount = 5)
        {
            if (collector == null) throw new ArgumentNullException(nameof(collector));
            if (metricSpec == null) throw new ArgumentNullException(nameof(metricSpec));
            return Summarize(collector.BuildObservations(metricSpec.MetricId), metricSpec, resamplingSeed, bootstrapIterations, worstCount);
        }

        public static PairedSummary Summarize(
            IReadOnlyList<PairedObservation> observations,
            MetricSpec metricSpec,
            ulong resamplingSeed,
            int bootstrapIterations = 2000,
            int worstCount = 5)
        {
            if (observations == null) throw new ArgumentNullException(nameof(observations));
            if (metricSpec == null) throw new ArgumentNullException(nameof(metricSpec));

            var summary = new PairedSummary
            {
                Metric = metricSpec,
                TotalPairs = observations.Count,
                ResamplingSeed = resamplingSeed,
                BootstrapIterations = Math.Max(100, bootstrapIterations)
            };

            var valid = new List<PairedObservation>();
            int armATotal = 0;
            int armBTotal = 0;

            for (int i = 0; i < observations.Count; i++)
            {
                var obs = observations[i];
                if (obs.ArmA != null)
                {
                    armATotal++;
                    if (obs.ArmA.Status != SampleStatus.Valid)
                        summary.ArmAFailureCount++;
                }
                if (obs.ArmB != null)
                {
                    armBTotal++;
                    if (obs.ArmB.Status != SampleStatus.Valid)
                        summary.ArmBFailureCount++;
                }

                if (obs.IsValidPair)
                {
                    valid.Add(obs);
                }
                else
                {
                    summary.ExcludedPairCount++;
                    summary.ExclusionCounts.TryGetValue(obs.ExclusionReason, out int prev);
                    summary.ExclusionCounts[obs.ExclusionReason] = prev + 1;
                }
            }

            summary.ValidPairCount = valid.Count;
            summary.ArmAFailureRate = armATotal > 0 ? (double)summary.ArmAFailureCount / armATotal : 0d;
            summary.ArmBFailureRate = armBTotal > 0 ? (double)summary.ArmBFailureCount / armBTotal : 0d;

            if (valid.Count == 0)
            {
                summary.IsRelativePercentSuppressed = true;
                return summary;
            }

            var armAValues = new double[valid.Count];
            var armBValues = new double[valid.Count];
            var deltas = new double[valid.Count];
            double deltaSum = 0d;

            for (int i = 0; i < valid.Count; i++)
            {
                armAValues[i] = valid[i].ArmA.Value;
                armBValues[i] = valid[i].ArmB.Value;
                deltas[i] = valid[i].DeltaBMinusA;
                deltaSum += deltas[i];
            }

            summary.MedianArmA = Quantile(armAValues, 0.50);
            summary.MedianArmB = Quantile(armBValues, 0.50);
            summary.MedianDelta = Quantile(deltas, 0.50);
            summary.MeanDelta = deltaSum / valid.Count;
            summary.P10Delta = Quantile(deltas, 0.10);
            summary.P90Delta = Quantile(deltas, 0.90);

            // Relative percentage only when baseline magnitude is sufficiently large.
            if (Math.Abs(summary.MedianArmA) >= Math.Max(1e-9, metricSpec.MinBaselineForRelativePercent))
            {
                summary.RelativeMedianDeltaPct = (summary.MedianDelta / Math.Abs(summary.MedianArmA)) * 100.0;
                summary.IsRelativePercentSuppressed = false;
            }
            else
            {
                summary.RelativeMedianDeltaPct = null;
                summary.IsRelativePercentSuppressed = true;
            }

            // Seed-clustered bootstrap 95% CI for median(B - A).
            var (ciLow, ciHigh) = BootstrapClusteredMedianCi95(valid, resamplingSeed, summary.BootstrapIterations);
            summary.Ci95Low = ciLow;
            summary.Ci95High = ciHigh;
            summary.CiExcludesZero = ciLow > 0d || ciHigh < 0d;
            summary.DirectionAlignedImprovement = metricSpec.Direction == MetricDirection.HigherIsBetter
                ? summary.MedianDelta > 0d
                : summary.MedianDelta < 0d;

            // Worst/best pairs ordered strictly according to MetricDirection.
            // HigherIsBetter: worst = most negative B-A; LowerIsBetter: worst = most positive B-A.
            int cap = Math.Max(0, Math.Min(worstCount, valid.Count));
            if (cap > 0)
            {
                var orderedWorstFirst = metricSpec.Direction == MetricDirection.HigherIsBetter
                    ? valid.OrderBy(o => o.DeltaBMinusA).ThenBy(o => o.Key).ToList()
                    : valid.OrderByDescending(o => o.DeltaBMinusA).ThenBy(o => o.Key).ToList();

                for (int i = 0; i < cap; i++)
                    summary.WorstPairKeys.Add(orderedWorstFirst[i].Key);
                for (int i = orderedWorstFirst.Count - 1; i >= orderedWorstFirst.Count - cap; i--)
                    summary.BestPairKeys.Add(orderedWorstFirst[i].Key);
            }

            return summary;
        }

        /// <summary>Evaluates an A/A sanity run to confirm residual noise stays below threshold (default 5%).</summary>
        public static NoiseCheckResult EvaluateNoiseCheck(PairedSummary aaSummary, double? maxRelativeDriftPct = null)
        {
            if (aaSummary == null) throw new ArgumentNullException(nameof(aaSummary));
            double threshold = maxRelativeDriftPct ?? (aaSummary.Metric != null ? aaSummary.Metric.DefaultNoiseDriftThresholdPct : 5.0);

            if (aaSummary.ValidPairCount == 0)
            {
                return new NoiseCheckResult
                {
                    Passed = false,
                    ThresholdPct = threshold,
                    Summary = "A/A noise check failed: 0 valid pairs."
                };
            }

            double relDrift = aaSummary.RelativeMedianDeltaPct.HasValue
                ? Math.Abs(aaSummary.RelativeMedianDeltaPct.Value)
                : Math.Abs(aaSummary.MedianDelta);
            bool ciCrossesZero = aaSummary.Ci95Low <= 0d && aaSummary.Ci95High >= 0d;
            bool passed = relDrift <= threshold;

            return new NoiseCheckResult
            {
                Passed = passed,
                MedianRelativeDriftPct = relDrift,
                ThresholdPct = threshold,
                CiCrossesZero = ciCrossesZero,
                Summary = passed
                    ? $"A/A noise check PASSED: |drift|={relDrift:F2}% <= {threshold:F1}%, CI95=[{aaSummary.Ci95Low:F3}, {aaSummary.Ci95High:F3}]."
                    : $"A/A noise check FAILED: |drift|={relDrift:F2}% > {threshold:F1}%; inspect state bleed or RNG drift before A/B."
            };
        }

        /// <summary>
        /// Computes 4-arm interaction delta Y(AB) - Y(A) - Y(B) + Y(Base) across matched seeds.
        /// Detects genuine mechanic synergy (e.g., Bow11 + Bow12 charge loop) beyond additive main effects.
        /// </summary>
        public static InteractionDeltaResult ComputeInteractionDelta(
            IReadOnlyDictionary<ulong, double> baseBySeed,
            IReadOnlyDictionary<ulong, double> armABySeed,
            IReadOnlyDictionary<ulong, double> armBBySeed,
            IReadOnlyDictionary<ulong, double> armABBySeed,
            ulong resamplingSeed,
            int bootstrapIterations = 2000)
        {
            var matchedSeeds = new List<ulong>();
            if (baseBySeed != null && armABySeed != null && armBBySeed != null && armABBySeed != null)
            {
                foreach (ulong seed in baseBySeed.Keys.OrderBy(k => k))
                {
                    if (armABySeed.ContainsKey(seed) && armBBySeed.ContainsKey(seed) && armABBySeed.ContainsKey(seed))
                    {
                        double b0 = baseBySeed[seed];
                        double a1 = armABySeed[seed];
                        double b1 = armBBySeed[seed];
                        double ab = armABBySeed[seed];
                        if (IsFinite(b0) && IsFinite(a1) && IsFinite(b1) && IsFinite(ab))
                            matchedSeeds.Add(seed);
                    }
                }
            }

            if (matchedSeeds.Count == 0)
            {
                return new InteractionDeltaResult
                {
                    MatchedSeedCount = 0,
                    Summary = "No complete 4-arm matched seeds available for interaction analysis."
                };
            }

            var interactions = new double[matchedSeeds.Count];
            double sum = 0d;
            for (int i = 0; i < matchedSeeds.Count; i++)
            {
                ulong seed = matchedSeeds[i];
                double val = armABBySeed[seed] - armABySeed[seed] - armBBySeed[seed] + baseBySeed[seed];
                interactions[i] = val;
                sum += val;
            }

            double median = Quantile(interactions, 0.50);
            double mean = sum / interactions.Length;
            var (low, high) = BootstrapScalarMedianCi95(interactions, resamplingSeed, Math.Max(100, bootstrapIterations));
            bool significantPositive = low > 0d;

            return new InteractionDeltaResult
            {
                MatchedSeedCount = matchedSeeds.Count,
                MedianInteractionDelta = median,
                MeanInteractionDelta = mean,
                Ci95Low = low,
                Ci95High = high,
                IsSignificantPositiveSynergy = significantPositive,
                Summary = $"Interaction Y(AB)-Y(A)-Y(B)+Y(0): median={median:+0.###;-0.###;0}, CI95=[{low:+0.###;-0.###;0}, {high:+0.###;-0.###;0}] across {matchedSeeds.Count} seeds."
            };
        }

        private static (double Low, double High) BootstrapClusteredMedianCi95(
            List<PairedObservation> valid,
            ulong resamplingSeed,
            int iterations)
        {
            // Group observations by Seed so multiple hits/repeats on the same seed are resampled as one cluster.
            var clusters = valid
                .GroupBy(o => o.Key.Seed)
                .OrderBy(g => g.Key)
                .Select(g => g.Select(o => o.DeltaBMinusA).ToArray())
                .ToArray();

            if (clusters.Length == 1)
            {
                double m = Quantile(clusters[0], 0.50);
                return (m, m);
            }

            var rng = new DeterministicRng64(resamplingSeed);
            var bootMedians = new double[iterations];
            var scratch = new List<double>(valid.Count);

            for (int it = 0; it < iterations; it++)
            {
                scratch.Clear();
                for (int c = 0; c < clusters.Length; c++)
                {
                    var picked = clusters[rng.NextInt(clusters.Length)];
                    for (int k = 0; k < picked.Length; k++)
                        scratch.Add(picked[k]);
                }
                bootMedians[it] = Quantile(scratch.ToArray(), 0.50);
            }

            return (Quantile(bootMedians, 0.025), Quantile(bootMedians, 0.975));
        }

        private static (double Low, double High) BootstrapScalarMedianCi95(double[] values, ulong resamplingSeed, int iterations)
        {
            if (values.Length == 1)
                return (values[0], values[0]);

            var rng = new DeterministicRng64(resamplingSeed);
            var bootMedians = new double[iterations];
            var sample = new double[values.Length];

            for (int it = 0; it < iterations; it++)
            {
                for (int i = 0; i < values.Length; i++)
                    sample[i] = values[rng.NextInt(values.Length)];
                bootMedians[it] = Quantile(sample, 0.50);
            }

            return (Quantile(bootMedians, 0.025), Quantile(bootMedians, 0.975));
        }

        public static double Quantile(double[] values, double p)
        {
            if (values == null || values.Length == 0)
                return 0d;
            var sorted = new double[values.Length];
            Array.Copy(values, sorted, values.Length);
            Array.Sort(sorted);

            if (p <= 0d) return sorted[0];
            if (p >= 1d) return sorted[sorted.Length - 1];

            double idx = p * (sorted.Length - 1);
            int lo = (int)Math.Floor(idx);
            int hi = (int)Math.Ceiling(idx);
            if (lo == hi) return sorted[lo];
            double frac = idx - lo;
            return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
