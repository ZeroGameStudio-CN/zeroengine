using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Playtest.Numerics
{
    public sealed class PairedSummary
    {
        public MetricSpec Metric { get; set; }
        public int PlannedPairCount { get; set; }
        public int ObservedPairCount { get; set; }
        public int TotalPairs { get; set; }
        public int ValidPairCount { get; set; }
        public int ExcludedPairCount { get; set; }
        public int UniqueSeedClusterCount { get; set; }
        public bool InsufficientClusters { get; set; }
        public int ArmAFailureCount { get; set; }
        public int ArmBFailureCount { get; set; }
        public int ArmADiedCount { get; set; }
        public int ArmBDiedCount { get; set; }
        public int ArmATimedOutCount { get; set; }
        public int ArmBTimedOutCount { get; set; }
        public int ArmAMissingCount { get; set; }
        public int ArmBMissingCount { get; set; }
        public int ArmADuplicateCount { get; set; }
        public int ArmBDuplicateCount { get; set; }
        public int ArmAContaminatedCount { get; set; }
        public int ArmBContaminatedCount { get; set; }
        public double ArmAFailureRate { get; set; }
        public double ArmBFailureRate { get; set; }
        public double ArmADeathRate { get; set; }
        public double ArmBDeathRate { get; set; }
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
        public bool IsInconclusive { get; set; }
        public bool DriftWithinThreshold { get; set; }
        public double MedianRelativeDriftPct { get; set; }
        public double? RelativeDriftPct { get; set; }
        public double AbsoluteMedianDrift { get; set; }
        public double ThresholdPct { get; set; }
        public double? AbsoluteThreshold { get; set; }
        public bool CiCrossesZero { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    public sealed class InteractionDeltaResult
    {
        public int MatchedSeedCount { get; set; }
        public int ExcludedSeedCount { get; set; }
        public bool InsufficientClusters { get; set; }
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
            PairPlan plan,
            PairCollector collector,
            MetricSpec metricSpec,
            ulong resamplingSeed,
            int bootstrapIterations = 2000,
            int worstCount = 5)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (collector == null) throw new ArgumentNullException(nameof(collector));
            if (metricSpec == null) throw new ArgumentNullException(nameof(metricSpec));
            return SummarizeInternal(
                collector.BuildObservations(plan, metricSpec.MetricId),
                metricSpec,
                resamplingSeed,
                bootstrapIterations,
                worstCount,
                plannedPairCount: plan.Entries.Count);
        }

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
            int worstCount = 5) =>
            SummarizeInternal(observations, metricSpec, resamplingSeed, bootstrapIterations, worstCount, plannedPairCount: null);

        private static PairedSummary SummarizeInternal(
            IReadOnlyList<PairedObservation> observations,
            MetricSpec metricSpec,
            ulong resamplingSeed,
            int bootstrapIterations,
            int worstCount,
            int? plannedPairCount)
        {
            if (observations == null) throw new ArgumentNullException(nameof(observations));
            if (metricSpec == null) throw new ArgumentNullException(nameof(metricSpec));

            var summary = new PairedSummary
            {
                Metric = metricSpec,
                PlannedPairCount = plannedPairCount ?? observations.Count,
                TotalPairs = observations.Count,
                ResamplingSeed = resamplingSeed,
                BootstrapIterations = Math.Max(100, bootstrapIterations)
            };

            var valid = new List<PairedObservation>();
            int armAObserved = 0;
            int armBObserved = 0;
            int observedPairs = 0;

            for (int i = 0; i < observations.Count; i++)
            {
                var obs = observations[i];
                if (obs.ArmA != null || obs.ArmB != null)
                    observedPairs++;

                if (obs.ArmA != null)
                {
                    armAObserved++;
                    if (obs.ArmA.Status != SampleStatus.Valid)
                    {
                        if (obs.ArmA.Status == SampleStatus.MissingArm)
                        {
                            summary.ArmAMissingCount++;
                        }
                        else
                        {
                            summary.ArmAFailureCount++;
                            if (obs.ArmA.Status == SampleStatus.Died) summary.ArmADiedCount++;
                            else if (obs.ArmA.Status == SampleStatus.TimedOut) summary.ArmATimedOutCount++;
                            else if (obs.ArmA.Status == SampleStatus.DuplicateArm) summary.ArmADuplicateCount++;
                            else if (obs.ArmA.Status == SampleStatus.Contaminated) summary.ArmAContaminatedCount++;
                        }
                    }
                }
                else
                {
                    summary.ArmAMissingCount++;
                }

                if (obs.ArmB != null)
                {
                    armBObserved++;
                    if (obs.ArmB.Status != SampleStatus.Valid)
                    {
                        if (obs.ArmB.Status == SampleStatus.MissingArm)
                        {
                            summary.ArmBMissingCount++;
                        }
                        else
                        {
                            summary.ArmBFailureCount++;
                            if (obs.ArmB.Status == SampleStatus.Died) summary.ArmBDiedCount++;
                            else if (obs.ArmB.Status == SampleStatus.TimedOut) summary.ArmBTimedOutCount++;
                            else if (obs.ArmB.Status == SampleStatus.DuplicateArm) summary.ArmBDuplicateCount++;
                            else if (obs.ArmB.Status == SampleStatus.Contaminated) summary.ArmBContaminatedCount++;
                        }
                    }
                }
                else
                {
                    summary.ArmBMissingCount++;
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

            summary.ObservedPairCount = observedPairs;
            summary.ValidPairCount = valid.Count;
            // R3-M03: Denominator MUST match numerator population (all observations/planned pairs when missing arms
            // are included in FailureRate) so failure rates stay strictly within [0, 1] and treat null vs explicit MissingArm identically.
            int denom = plannedPairCount ?? observations.Count;
            summary.ArmAFailureRate = denom > 0 ? (double)(summary.ArmAFailureCount + summary.ArmAMissingCount) / denom : 0d;
            summary.ArmBFailureRate = denom > 0 ? (double)(summary.ArmBFailureCount + summary.ArmBMissingCount) / denom : 0d;
            summary.ArmADeathRate = denom > 0 ? (double)summary.ArmADiedCount / denom : 0d;
            summary.ArmBDeathRate = denom > 0 ? (double)summary.ArmBDiedCount / denom : 0d;

            if (valid.Count == 0)
            {
                summary.IsRelativePercentSuppressed = true;
                summary.InsufficientClusters = true;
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
            var (ciLow, ciHigh, clusterCount) = BootstrapClusteredMedianCi95(valid, resamplingSeed, summary.BootstrapIterations);
            summary.UniqueSeedClusterCount = clusterCount;
            summary.InsufficientClusters = clusterCount < 2;
            summary.Ci95Low = ciLow;
            summary.Ci95High = ciHigh;
            summary.CiExcludesZero = !summary.InsufficientClusters && (ciLow > 0d || ciHigh < 0d);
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

        /// <summary>
        /// Evaluates an A/A sanity run to confirm residual noise stays below threshold (default 5%)
        /// and shows no systematic bias (CI95 crosses 0). Original 2-parameter binary-compatible overload.
        /// </summary>
        public static NoiseCheckResult EvaluateNoiseCheck(
            PairedSummary aaSummary,
            double? maxRelativeDriftPct = null) =>
            EvaluateNoiseCheck(aaSummary, maxRelativeDriftPct, maxAbsoluteDrift: null, requireCiCrossesZero: true);

        /// <summary>
        /// Evaluates an A/A sanity run with explicit absolute-drift fallback and CI-crosses-zero control.
        /// Never substitutes absolute units for percent.
        /// </summary>
        public static NoiseCheckResult EvaluateNoiseCheck(
            PairedSummary aaSummary,
            double? maxRelativeDriftPct,
            double? maxAbsoluteDrift,
            bool requireCiCrossesZero)
        {
            if (aaSummary == null) throw new ArgumentNullException(nameof(aaSummary));
            double threshold = maxRelativeDriftPct ?? (aaSummary.Metric != null ? aaSummary.Metric.DefaultNoiseDriftThresholdPct : 5.0);

            if (aaSummary.ValidPairCount == 0 || aaSummary.InsufficientClusters)
            {
                return new NoiseCheckResult
                {
                    Passed = false,
                    IsInconclusive = true,
                    MedianRelativeDriftPct = double.NaN,
                    ThresholdPct = threshold,
                    AbsoluteThreshold = maxAbsoluteDrift,
                    Summary = aaSummary.ValidPairCount == 0
                        ? "A/A noise check INCONCLUSIVE: 0 valid pairs."
                        : $"A/A noise check INCONCLUSIVE: only {aaSummary.UniqueSeedClusterCount} unique seed cluster(s) (< 2)."
                };
            }

            double absDrift = Math.Abs(aaSummary.MedianDelta);
            bool ciCrossesZero = aaSummary.Ci95Low <= 0d && aaSummary.Ci95High >= 0d;

            if (aaSummary.RelativeMedianDeltaPct.HasValue)
            {
                double relDrift = Math.Abs(aaSummary.RelativeMedianDeltaPct.Value);
                bool withinTol = relDrift <= threshold;
                bool passed = withinTol && (!requireCiCrossesZero || ciCrossesZero);
                string ciNote = ciCrossesZero ? "CI95 crosses 0" : "CI95 EXCLUDES 0 (systematic bias detected)";
                return new NoiseCheckResult
                {
                    Passed = passed,
                    IsInconclusive = false,
                    DriftWithinThreshold = withinTol,
                    MedianRelativeDriftPct = relDrift,
                    RelativeDriftPct = relDrift,
                    AbsoluteMedianDrift = absDrift,
                    ThresholdPct = threshold,
                    AbsoluteThreshold = maxAbsoluteDrift,
                    CiCrossesZero = ciCrossesZero,
                    Summary = passed
                        ? $"A/A noise check PASSED: |drift|={relDrift:F2}% <= {threshold:F1}%, CI95=[{aaSummary.Ci95Low:F3}, {aaSummary.Ci95High:F3}] ({ciNote})."
                        : $"A/A noise check FAILED: |drift|={relDrift:F2}% (tol {threshold:F1}%), CI95=[{aaSummary.Ci95Low:F3}, {aaSummary.Ci95High:F3}] ({ciNote})."
                };
            }

            if (maxAbsoluteDrift.HasValue)
            {
                bool withinTol = absDrift <= maxAbsoluteDrift.Value;
                bool passed = withinTol && (!requireCiCrossesZero || ciCrossesZero);
                string ciNote = ciCrossesZero ? "CI95 crosses 0" : "CI95 EXCLUDES 0 (systematic bias detected)";
                return new NoiseCheckResult
                {
                    Passed = passed,
                    IsInconclusive = false,
                    DriftWithinThreshold = withinTol,
                    MedianRelativeDriftPct = double.NaN,
                    RelativeDriftPct = null,
                    AbsoluteMedianDrift = absDrift,
                    ThresholdPct = threshold,
                    AbsoluteThreshold = maxAbsoluteDrift,
                    CiCrossesZero = ciCrossesZero,
                    Summary = passed
                        ? $"A/A noise check PASSED (absolute): |delta|={absDrift:F3} <= {maxAbsoluteDrift.Value:F3}, CI95=[{aaSummary.Ci95Low:F3}, {aaSummary.Ci95High:F3}] ({ciNote})."
                        : $"A/A noise check FAILED (absolute): |delta|={absDrift:F3} (tol {maxAbsoluteDrift.Value:F3}), CI95=[{aaSummary.Ci95Low:F3}, {aaSummary.Ci95High:F3}] ({ciNote})."
                };
            }

            return new NoiseCheckResult
            {
                Passed = false,
                IsInconclusive = true,
                DriftWithinThreshold = false,
                MedianRelativeDriftPct = double.NaN,
                RelativeDriftPct = null,
                AbsoluteMedianDrift = absDrift,
                ThresholdPct = threshold,
                AbsoluteThreshold = null,
                CiCrossesZero = ciCrossesZero,
                Summary = $"A/A noise check INCONCLUSIVE: relative % suppressed near zero baseline (|delta|={absDrift:F3}) and no maxAbsoluteDrift configured."
            };
        }

        /// <summary>
        /// Computes 4-arm interaction delta Y(AB) - Y(A) - Y(B) + Y(Base) across matched seeds.
        /// Requires at least 2 distinct matched seeds to declare statistically significant synergy.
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
            var unionSeeds = new HashSet<ulong>();
            if (baseBySeed != null) foreach (ulong k in baseBySeed.Keys) unionSeeds.Add(k);
            if (armABySeed != null) foreach (ulong k in armABySeed.Keys) unionSeeds.Add(k);
            if (armBBySeed != null) foreach (ulong k in armBBySeed.Keys) unionSeeds.Add(k);
            if (armABBySeed != null) foreach (ulong k in armABBySeed.Keys) unionSeeds.Add(k);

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

            int excludedSeeds = Math.Max(0, unionSeeds.Count - matchedSeeds.Count);
            if (matchedSeeds.Count == 0)
            {
                return new InteractionDeltaResult
                {
                    MatchedSeedCount = 0,
                    ExcludedSeedCount = excludedSeeds,
                    InsufficientClusters = true,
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
            bool insufficient = matchedSeeds.Count < 2;
            var (low, high) = BootstrapScalarMedianCi95(interactions, resamplingSeed, Math.Max(100, bootstrapIterations));
            bool significantPositive = !insufficient && low > 0d;

            return new InteractionDeltaResult
            {
                MatchedSeedCount = matchedSeeds.Count,
                ExcludedSeedCount = excludedSeeds,
                InsufficientClusters = insufficient,
                MedianInteractionDelta = median,
                MeanInteractionDelta = mean,
                Ci95Low = low,
                Ci95High = high,
                IsSignificantPositiveSynergy = significantPositive,
                Summary = insufficient
                    ? $"Interaction Y(AB)-Y(A)-Y(B)+Y(0): median={median:+0.###;-0.###;0} across {matchedSeeds.Count} seed (insufficient clusters for significance; excluded={excludedSeeds})."
                    : $"Interaction Y(AB)-Y(A)-Y(B)+Y(0): median={median:+0.###;-0.###;0}, CI95=[{low:+0.###;-0.###;0}, {high:+0.###;-0.###;0}] across {matchedSeeds.Count} seeds (excluded={excludedSeeds})."
            };
        }

        private static (double Low, double High, int ClusterCount) BootstrapClusteredMedianCi95(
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
                return (m, m, 1);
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

            return (Quantile(bootMedians, 0.025), Quantile(bootMedians, 0.975), clusters.Length);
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
