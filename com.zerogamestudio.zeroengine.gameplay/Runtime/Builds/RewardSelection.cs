using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Builds
{
    public delegate bool TrySelectReward<T>(IReadOnlyList<T> candidates, out T selected);

    /// <summary>Validated logarithmic luck curve over ordered zero-based tier ranks.</summary>
    public readonly struct TierLuckCurve
    {
        public double Scale { get; }
        public double Strength { get; }

        public TierLuckCurve(double scale, double strength)
        {
            Scale = scale;
            Strength = strength;
        }

        public bool IsValid => WeightedSelection.IsFinite(Scale) && Scale > 0
            && WeightedSelection.IsFinite(Strength) && Strength >= 0;

        /// <summary>Returns NaN for invalid inputs so callers fail closed; keeps zero base weights disabled.</summary>
        public double Apply(double baseWeight, int rank, int rankCount, double luck)
        {
            if (!IsValid || !WeightedSelection.IsFinite(baseWeight) || baseWeight < 0
                || !WeightedSelection.IsFinite(luck) || rankCount < 1 || rank < 0 || rank >= rankCount)
                return double.NaN;
            if (baseWeight == 0) return 0;
            double scaled = baseWeight * WeightedSelection.LuckMultiplier(rank, rankCount, luck, Scale, Strength);
            return WeightedSelection.IsFinite(scaled) ? scaled : double.NaN;
        }
    }

    /// <summary>
    /// Validated single-parameter exponential-family Softmax tier progression with joint progress+luck
    /// hyperbolic-tangent saturation:
    ///   l(L)  = sign(L) * ln(1 + |L| / LuckScale)
    ///   theta = SaturationLimit * tanh((ProgressionStrength * clamp(progress01, 0, 1) + LuckSlope * l(L)) / SaturationLimit)
    ///   w_r   = baseWeight_r * exp((r - centerRank) * theta)
    /// Guarantees monotonic expected tier rank, prevents unbounded progress*luck compounding,
    /// and preserves strict descending tier hierarchy whenever SaturationLimit &lt;= min_r ln(a_r / a_{r+1}).
    /// </summary>
    public readonly struct TierProgressionCurve
    {
        public double ProgressionStrength { get; }
        public double LuckSlope { get; }
        public double SaturationLimit { get; }
        public double LuckScale { get; }

        public TierProgressionCurve(
            double progressionStrength,
            double luckSlope,
            double saturationLimit,
            double luckScale)
        {
            ProgressionStrength = progressionStrength;
            LuckSlope = luckSlope;
            SaturationLimit = saturationLimit;
            LuckScale = luckScale;
        }

        public bool IsValid =>
            WeightedSelection.IsFinite(ProgressionStrength) && ProgressionStrength >= 0d
            && WeightedSelection.IsFinite(LuckSlope) && LuckSlope >= 0d
            && WeightedSelection.IsFinite(SaturationLimit) && SaturationLimit > 0d
            && WeightedSelection.IsFinite(LuckScale) && LuckScale > 0d;

        /// <summary>Evaluates the bounded joint tilt parameter theta in (-SaturationLimit, +SaturationLimit). Returns NaN on invalid input.</summary>
        public double EvaluateTilt(double progress01, double luck)
        {
            if (!IsValid || !WeightedSelection.IsFinite(progress01) || !WeightedSelection.IsFinite(luck))
                return double.NaN;

            double x = progress01 <= 0d ? 0d : (progress01 >= 1d ? 1d : progress01);
            double luckTerm = luck == 0d
                ? 0d
                : Math.Sign(luck) * Math.Log(1d + Math.Abs(luck) / LuckScale);
            double drive = (ProgressionStrength * x + LuckSlope * luckTerm) / SaturationLimit;
            double theta = SaturationLimit * Math.Tanh(drive);
            return WeightedSelection.IsFinite(theta) ? theta : double.NaN;
        }

        /// <summary>Applies the joint exponential-family tilt to a single tier weight; keeps zero weights disabled and fails closed on invalid input.</summary>
        public double ApplyWeight(double baseWeight, int rank, int rankCount, double progress01, double luck)
        {
            if (!WeightedSelection.IsFinite(baseWeight) || baseWeight < 0d
                || rankCount < 1 || rank < 0 || rank >= rankCount)
                return double.NaN;

            double theta = EvaluateTilt(progress01, luck);
            if (!WeightedSelection.IsFinite(theta))
                return double.NaN;

            if (baseWeight == 0d)
                return 0d;

            if (rankCount == 1)
                return baseWeight;

            double center = (rankCount - 1) * 0.5d;
            double scaled = baseWeight * Math.Exp((rank - center) * theta);
            return WeightedSelection.IsFinite(scaled) ? scaled : double.NaN;
        }

        /// <summary>Evaluates normalized tier probabilities over all positive base weights. Returns empty array on invalid input or zero total.</summary>
        public double[] EvaluateProbabilities(IReadOnlyList<double> baseWeights, double progress01, double luck)
        {
            if (baseWeights == null || baseWeights.Count == 0)
                return Array.Empty<double>();

            double theta = EvaluateTilt(progress01, luck);
            if (!WeightedSelection.IsFinite(theta))
                return Array.Empty<double>();

            int count = baseWeights.Count;
            double center = (count - 1) * 0.5d;
            var weights = new double[count];
            double total = 0d;

            for (int r = 0; r < count; r++)
            {
                double bw = baseWeights[r];
                if (!WeightedSelection.IsFinite(bw) || bw < 0d)
                    return Array.Empty<double>();
                if (bw == 0d)
                {
                    weights[r] = 0d;
                    continue;
                }

                double w = count == 1 ? bw : bw * Math.Exp((r - center) * theta);
                if (!WeightedSelection.IsFinite(w) || w < 0d)
                    return Array.Empty<double>();
                weights[r] = w;
                total += w;
            }

            if (!WeightedSelection.IsFinite(total) || total <= 0d)
                return Array.Empty<double>();

            for (int r = 0; r < count; r++)
                weights[r] /= total;

            return weights;
        }

        /// <summary>
        /// Computes the maximum SaturationLimit that strictly preserves descending tier order
        /// P(0) &gt;= P(1) &gt;= ... &gt;= P(n-1) for all finite positive drives, i.e. min_r ln(a_r / a_{r+1}).
        /// Returns NaN if baseWeights has fewer than 2 positive entries.
        /// </summary>
        public static double ComputeStrictOrderCeiling(IReadOnlyList<double> baseWeights)
        {
            if (baseWeights == null || baseWeights.Count < 2)
                return double.NaN;

            double minLogRatio = double.PositiveInfinity;
            for (int r = 0; r < baseWeights.Count - 1; r++)
            {
                double cur = baseWeights[r];
                double next = baseWeights[r + 1];
                if (!WeightedSelection.IsFinite(cur) || !WeightedSelection.IsFinite(next) || cur <= 0d || next <= 0d)
                    return double.NaN;
                double ratio = Math.Log(cur / next);
                if (ratio < minLogRatio)
                    minLogRatio = ratio;
            }
            return WeightedSelection.IsFinite(minLogRatio) ? minLogRatio : double.NaN;
        }
    }

    /// <summary>Interpolation mode between start and late anchor tier weights.</summary>
    public enum TierAnchorInterpolationMode
    {
        /// <summary>
        /// Log-space (geometric) interpolation w_start^(1-p) * w_late^p for positive anchors,
        /// falling back to a linear ramp when exactly one anchor is zero so tiers can cleanly unlock.
        /// </summary>
        Geometric = 0,

        /// <summary>Direct linear interpolation (1-p) * w_start + p * w_late.</summary>
        Linear = 1
    }

    /// <summary>
    /// Decoupled anchor tier progression with rank-count-invariant Michaelis-Menten Softmax luck tilt:
    ///   u_r      = 2 * r / (R - 1) - 1   in [-1, +1]   (0 when R == 1)
    ///   w_base,r = interpolate(w_start,r, w_late,r, clamp(progress01, 0, 1))
    ///   theta(L) = MaxLuckTilt * L / (|L| + HalfLuck)
    ///   w_r      = w_base,r * exp(u_r * theta(L))
    /// Keeps run progression and luck orthogonal (progression never steals luck headroom), reproduces exact
    /// designer-authored start/late distributions at luck = 0, scales consistently across any tier count R,
    /// supports negative luck symmetrically, preserves zero-weight disabled tiers, and asymptotically caps
    /// extreme luck without extinguishing lower/middle synergy tiers.
    /// </summary>
    public readonly struct AnchorTierLuckCurve
    {
        public double HalfLuck { get; }
        public double MaxLuckTilt { get; }
        public TierAnchorInterpolationMode InterpolationMode { get; }

        public AnchorTierLuckCurve(
            double halfLuck,
            double maxLuckTilt,
            TierAnchorInterpolationMode interpolationMode = TierAnchorInterpolationMode.Geometric)
        {
            HalfLuck = halfLuck;
            MaxLuckTilt = maxLuckTilt;
            InterpolationMode = interpolationMode;
        }

        public bool IsValid =>
            WeightedSelection.IsFinite(HalfLuck) && HalfLuck > 0d
            && WeightedSelection.IsFinite(MaxLuckTilt) && MaxLuckTilt >= 0d
            && (InterpolationMode == TierAnchorInterpolationMode.Geometric
                || InterpolationMode == TierAnchorInterpolationMode.Linear);

        /// <summary>Maps zero-based rank in [0, rankCount - 1] onto rank-count-invariant [-1, +1] (0 when rankCount == 1).</summary>
        public static double NormalizeRank(int rank, int rankCount)
        {
            if (rankCount < 1 || rank < 0 || rank >= rankCount)
                return double.NaN;
            return rankCount == 1 ? 0d : (2d * rank) / (rankCount - 1) - 1d;
        }

        /// <summary>Evaluates the bounded, odd-symmetric hyperbolic luck tilt in (-MaxLuckTilt, +MaxLuckTilt). Returns NaN on invalid input.</summary>
        public double EvaluateLuckTilt(double luck)
        {
            if (!IsValid || !WeightedSelection.IsFinite(luck))
                return double.NaN;
            if (luck == 0d || MaxLuckTilt == 0d)
                return 0d;

            double absLuck = Math.Abs(luck);
            // Overflow-safe ratio absLuck / (absLuck + HalfLuck) even near double.MaxValue.
            double ratio = absLuck > HalfLuck
                ? 1d / (1d + HalfLuck / absLuck)
                : absLuck / (absLuck + HalfLuck);
            double theta = Math.Sign(luck) * MaxLuckTilt * ratio;
            return WeightedSelection.IsFinite(theta) ? theta : double.NaN;
        }

        /// <summary>Evaluates the zero-luck base weight between startWeight and lateWeight at clamped progress01.</summary>
        public double EvaluateBaseWeight(double startWeight, double lateWeight, double progress01)
        {
            if (!IsValid || !WeightedSelection.IsFinite(startWeight) || startWeight < 0d
                || !WeightedSelection.IsFinite(lateWeight) || lateWeight < 0d
                || !WeightedSelection.IsFinite(progress01))
                return double.NaN;

            double p = progress01 <= 0d ? 0d : (progress01 >= 1d ? 1d : progress01);
            if (p == 0d) return startWeight;
            if (p == 1d) return lateWeight;
            if (startWeight == 0d && lateWeight == 0d) return 0d;

            if (InterpolationMode == TierAnchorInterpolationMode.Linear || startWeight == 0d || lateWeight == 0d)
            {
                double linear = startWeight + (lateWeight - startWeight) * p;
                return WeightedSelection.IsFinite(linear) && linear >= 0d ? linear : double.NaN;
            }

            double logWeight = (1d - p) * Math.Log(startWeight) + p * Math.Log(lateWeight);
            double geometric = Math.Exp(logWeight);
            return WeightedSelection.IsFinite(geometric) && geometric >= 0d ? geometric : double.NaN;
        }

        /// <summary>Applies decoupled anchor interpolation and bounded luck tilt for a single tier; keeps zero weights disabled.</summary>
        public double ApplyWeight(
            double startWeight,
            double lateWeight,
            int rank,
            int rankCount,
            double progress01,
            double luck)
        {
            double baseWeight = EvaluateBaseWeight(startWeight, lateWeight, progress01);
            if (!WeightedSelection.IsFinite(baseWeight))
                return double.NaN;
            return ApplyWeight(baseWeight, rank, rankCount, luck);
        }

        /// <summary>Applies the normalized bounded luck tilt to a precomputed base weight; keeps zero weights disabled.</summary>
        public double ApplyWeight(double baseWeight, int rank, int rankCount, double luck)
        {
            if (!WeightedSelection.IsFinite(baseWeight) || baseWeight < 0d)
                return double.NaN;

            double u = NormalizeRank(rank, rankCount);
            double theta = EvaluateLuckTilt(luck);
            if (!WeightedSelection.IsFinite(u) || !WeightedSelection.IsFinite(theta))
                return double.NaN;

            if (baseWeight == 0d)
                return 0d;
            if (rankCount == 1 || theta == 0d || u == 0d)
                return baseWeight;

            double scaled = baseWeight * Math.Exp(u * theta);
            return WeightedSelection.IsFinite(scaled) && scaled >= 0d ? scaled : double.NaN;
        }

        /// <summary>
        /// Evaluates normalized tier probabilities across all ranks using log-sum-exp stabilization.
        /// Returns an empty array on invalid input or zero total weight.
        /// </summary>
        public double[] EvaluateProbabilities(
            IReadOnlyList<double> startWeights,
            IReadOnlyList<double> lateWeights,
            double progress01,
            double luck)
        {
            if (!IsValid || startWeights == null || lateWeights == null
                || startWeights.Count == 0 || startWeights.Count != lateWeights.Count)
                return Array.Empty<double>();

            double theta = EvaluateLuckTilt(luck);
            if (!WeightedSelection.IsFinite(theta))
                return Array.Empty<double>();

            int count = startWeights.Count;
            var baseWeights = new double[count];
            var exponents = new double[count];
            double maxExponent = double.NegativeInfinity;

            for (int r = 0; r < count; r++)
            {
                double bw = EvaluateBaseWeight(startWeights[r], lateWeights[r], progress01);
                if (!WeightedSelection.IsFinite(bw) || bw < 0d)
                    return Array.Empty<double>();
                baseWeights[r] = bw;
                if (bw == 0d)
                    continue;

                double expArg = count == 1 ? 0d : NormalizeRank(r, count) * theta;
                exponents[r] = expArg;
                if (expArg > maxExponent)
                    maxExponent = expArg;
            }

            if (double.IsNegativeInfinity(maxExponent))
                return Array.Empty<double>();

            var probs = new double[count];
            double total = 0d;
            for (int r = 0; r < count; r++)
            {
                double bw = baseWeights[r];
                if (bw == 0d)
                    continue;

                double w = bw * Math.Exp(exponents[r] - maxExponent);
                if (!WeightedSelection.IsFinite(w) || w < 0d)
                    return Array.Empty<double>();
                probs[r] = w;
                total += w;
            }

            if (!WeightedSelection.IsFinite(total) || total <= 0d)
                return Array.Empty<double>();

            for (int r = 0; r < count; r++)
                probs[r] /= total;

            return probs;
        }

        /// <summary>Evaluates expected zero-based tier rank E[r] at (progress01, luck). Returns NaN on invalid input.</summary>
        public double EvaluateExpectedRank(
            IReadOnlyList<double> startWeights,
            IReadOnlyList<double> lateWeights,
            double progress01,
            double luck)
        {
            double[] probs = EvaluateProbabilities(startWeights, lateWeights, progress01, luck);
            if (probs.Length == 0)
                return double.NaN;

            double mean = 0d;
            for (int r = 0; r < probs.Length; r++)
                mean += r * probs[r];
            return mean;
        }

        /// <summary>
        /// Solves for the exact MaxLuckTilt U_max &gt;= 0 such that the asymptotic combined probability of ranks
        /// [minTopRank .. anchorWeights.Count - 1] equals targetTopShare in (baseShare, 1).
        /// Fails closed with NaN when inputs are invalid or the target share cannot be reached by positive luck.
        /// </summary>
        public static double SolveMaxTiltForTopTierCap(
            IReadOnlyList<double> anchorWeights,
            int minTopRank,
            double targetTopShare)
        {
            if (anchorWeights == null || anchorWeights.Count < 2
                || minTopRank < 1 || minTopRank >= anchorWeights.Count
                || !WeightedSelection.IsFinite(targetTopShare)
                || targetTopShare <= 0d || targetTopShare >= 1d)
                return double.NaN;

            int count = anchorWeights.Count;
            double lowSum = 0d;
            double topSum = 0d;
            for (int r = 0; r < count; r++)
            {
                double w = anchorWeights[r];
                if (!WeightedSelection.IsFinite(w) || w < 0d)
                    return double.NaN;
                if (r < minTopRank) lowSum += w;
                else topSum += w;
            }

            if (lowSum <= 0d || topSum <= 0d)
                return double.NaN;

            double baseShare = topSum / (lowSum + topSum);
            if (targetTopShare < baseShare - 1e-12)
                return double.NaN;
            if (targetTopShare <= baseShare + 1e-12)
                return 0d;

            double EvalTopShare(double tilt)
            {
                double maxExp = double.NegativeInfinity;
                for (int r = 0; r < count; r++)
                {
                    if (anchorWeights[r] <= 0d) continue;
                    double e = NormalizeRank(r, count) * tilt;
                    if (e > maxExp) maxExp = e;
                }

                double weightedLow = 0d;
                double weightedTop = 0d;
                for (int r = 0; r < count; r++)
                {
                    double bw = anchorWeights[r];
                    if (bw <= 0d) continue;
                    double w = bw * Math.Exp(NormalizeRank(r, count) * tilt - maxExp);
                    if (r < minTopRank) weightedLow += w;
                    else weightedTop += w;
                }

                double total = weightedLow + weightedTop;
                return total > 0d ? weightedTop / total : double.NaN;
            }

            double lo = 0d;
            double hi = 1d;
            while (EvalTopShare(hi) < targetTopShare)
            {
                hi *= 2d;
                if (hi > 1e6)
                    return double.NaN;
            }

            for (int iter = 0; iter < 64; iter++)
            {
                double mid = 0.5d * (lo + hi);
                double share = EvalTopShare(mid);
                if (!WeightedSelection.IsFinite(share))
                    return double.NaN;
                if (share < targetTopShare)
                    lo = mid;
                else
                    hi = mid;
            }

            return 0.5d * (lo + hi);
        }

        /// <summary>
        /// Solves for the exact HalfLuck K &gt; 0 such that at luck = referenceLuck (&gt; 0) with the given
        /// maxLuckTilt, the combined probability of ranks [minTopRank .. Count - 1] equals targetShareAtReferenceLuck.
        /// </summary>
        public static double SolveHalfLuckForTargetShare(
            IReadOnlyList<double> anchorWeights,
            int minTopRank,
            double maxLuckTilt,
            double referenceLuck,
            double targetShareAtReferenceLuck)
        {
            if (!WeightedSelection.IsFinite(maxLuckTilt) || maxLuckTilt <= 0d
                || !WeightedSelection.IsFinite(referenceLuck) || referenceLuck <= 0d)
                return double.NaN;

            double thetaRef = SolveMaxTiltForTopTierCap(anchorWeights, minTopRank, targetShareAtReferenceLuck);
            if (!WeightedSelection.IsFinite(thetaRef) || thetaRef <= 0d || thetaRef >= maxLuckTilt)
                return double.NaN;

            double halfLuck = referenceLuck * (maxLuckTilt / thetaRef - 1d);
            return WeightedSelection.IsFinite(halfLuck) && halfLuck > 0d ? halfLuck : double.NaN;
        }
    }

    /// <summary>Optional multi-slot constraints for two-stage tiered offer selection.</summary>
    public sealed class TieredOfferOptions<T, TTier>
    {
        /// <summary>Soft per-slot eligibility (e.g. group cap); relaxed globally only if no eligible candidate satisfies it.</summary>
        public Func<T, IReadOnlyList<T>, bool> CanSelectWithSoftLimit { get; set; }

        /// <summary>Hard exclusion after a candidate is chosen (in addition to removing the chosen entry itself).</summary>
        public Func<T, T, bool> AreMutuallyExclusive { get; set; }

        /// <summary>When set, slot 0 restricts eligible tiers to those matching this predicate; falls back if none exist.</summary>
        public Func<TTier, bool> FirstSlotGuaranteedTier { get; set; }

        /// <summary>When true and slot 0 fulfilled FirstSlotGuaranteedTier, shuffles the final multi-slot display order.</summary>
        public bool ShuffleWhenGuaranteedFulfilled { get; set; }

        /// <summary>When true, if all eligible tiers in a slot pool have weight 0, falls back to uniform weights within those tiers.</summary>
        public bool AllowZeroTierWeightFallback { get; set; }

        /// <summary>When true, if all candidates in a chosen tier have weight 0, falls back to uniform weights within that tier.</summary>
        public bool AllowZeroCandidateWeightFallback { get; set; }
    }

    public readonly struct TieredOfferResult<T>
    {
        public static TieredOfferResult<T> Empty => new(Array.Empty<T>(), false, false);

        public IReadOnlyList<T> Items { get; }
        public bool GuaranteeFulfilled { get; }
        public bool GuaranteeFellBack { get; }

        public TieredOfferResult(IReadOnlyList<T> items, bool guaranteeFulfilled, bool guaranteeFellBack)
        {
            Items = items ?? Array.Empty<T>();
            GuaranteeFulfilled = guaranteeFulfilled;
            GuaranteeFellBack = guaranteeFellBack;
        }
    }

    /// <summary>Configuration for deterministic Monte Carlo simulation of multi-step tiered offers.</summary>
    public sealed class TieredOfferSimulationConfig<T, TTier>
    {
        public int Runs { get; set; } = 200;
        public int Steps { get; set; } = 15;
        public int SlotsPerStep { get; set; } = 3;
        public int TierCount { get; set; } = 5;
        public int BaseSeed { get; set; } = 77;
        public bool RemovePickedFromPool { get; set; } = true;

        public Func<int, Random, IReadOnlyList<T>> CreatePool { get; set; }
        public Func<T, TTier> GetTier { get; set; }
        public Func<TTier, int> GetTierRank { get; set; }

        /// <summary>Returns tier weight for (step1Based, runIndex, ownedSoFar, tier). Required unless CustomDrawOffers is set.</summary>
        public Func<int, int, IReadOnlyList<T>, TTier, double> GetTierWeight { get; set; }

        /// <summary>Returns candidate weight for (step1Based, ownedSoFar, candidate, selectedInScreen). Required unless CustomDrawOffers is set.</summary>
        public Func<int, IReadOnlyList<T>, T, IReadOnlyList<T>, double> GetCandidateWeight { get; set; }

        /// <summary>Optional per-step options builder receiving (step1Based, ownedSoFar, consecutiveTargetMisses).</summary>
        public Func<int, IReadOnlyList<T>, int, TieredOfferOptions<T, TTier>> BuildStepOptions { get; set; }

        /// <summary>Optional custom offer drawer for A/B baselines or external directors: (remainingPool, slots, step1Based, ownedSoFar, consecutiveMisses, rng).</summary>
        public Func<IReadOnlyList<T>, int, int, IReadOnlyList<T>, int, Random, TieredOfferResult<T>> CustomDrawOffers { get; set; }

        /// <summary>Optional player pick policy returning an index in [0, offers.Count). Defaults to highest tier rank with random tiebreak.</summary>
        public Func<IReadOnlyList<T>, IReadOnlyList<T>, Random, int> ChooseOfferIndex { get; set; }

        /// <summary>Optional predicate marking target high tiers (tracks consecutive misses for pity and target pick totals).</summary>
        public Func<TTier, bool> IsTargetTier { get; set; }

        /// <summary>Optional scalar metric computed over owned items at each step (e.g. peak synergy).</summary>
        public Func<IReadOnlyList<T>, double> ComputeExtraMetric { get; set; }

        /// <summary>Threshold used to compute ExtraMetricThresholdRate when ComputeExtraMetric is set.</summary>
        public double ExtraMetricThreshold { get; set; }
    }

    public sealed class TieredOfferStepReport
    {
        public int Step { get; }
        public double AveragePickedRank { get; }
        public IReadOnlyList<double> OfferedTierRates { get; }
        public IReadOnlyList<double> CumulativePickedTierCounts { get; }
        public IReadOnlyList<double> OwnedAtLeastOneRates { get; }
        public double AverageExtraMetric { get; }
        public double ExtraMetricThresholdRate { get; }
        public double GuaranteeTriggerRate { get; }
        public double GuaranteeFulfilledRate { get; }
        public double GuaranteeAverageTargetSlots { get; }

        public TieredOfferStepReport(
            int step,
            double averagePickedRank,
            double[] offeredTierRates,
            double[] cumulativePickedTierCounts,
            double[] ownedAtLeastOneRates,
            double averageExtraMetric,
            double extraMetricThresholdRate,
            double guaranteeTriggerRate,
            double guaranteeFulfilledRate,
            double guaranteeAverageTargetSlots)
        {
            Step = step;
            AveragePickedRank = averagePickedRank;
            OfferedTierRates = offeredTierRates ?? Array.Empty<double>();
            CumulativePickedTierCounts = cumulativePickedTierCounts ?? Array.Empty<double>();
            OwnedAtLeastOneRates = ownedAtLeastOneRates ?? Array.Empty<double>();
            AverageExtraMetric = averageExtraMetric;
            ExtraMetricThresholdRate = extraMetricThresholdRate;
            GuaranteeTriggerRate = guaranteeTriggerRate;
            GuaranteeFulfilledRate = guaranteeFulfilledRate;
            GuaranteeAverageTargetSlots = guaranteeAverageTargetSlots;
        }
    }

    public sealed class TieredOfferSimulationReport
    {
        public static TieredOfferSimulationReport Empty =>
            new(0, 0, 0, Array.Empty<TieredOfferStepReport>(), 0d, 0d, 0d);

        public int Runs { get; }
        public int Steps { get; }
        public int TierCount { get; }
        public IReadOnlyList<TieredOfferStepReport> StepsReport { get; }
        public double AverageTotalPicks { get; }
        public double AverageGuaranteeTriggersPerRun { get; }
        public double AverageTargetPicksPerRun { get; }

        public TieredOfferSimulationReport(
            int runs,
            int steps,
            int tierCount,
            IReadOnlyList<TieredOfferStepReport> stepsReport,
            double averageTotalPicks,
            double averageGuaranteeTriggersPerRun,
            double averageTargetPicksPerRun)
        {
            Runs = runs;
            Steps = steps;
            TierCount = tierCount;
            StepsReport = stepsReport ?? Array.Empty<TieredOfferStepReport>();
            AverageTotalPicks = averageTotalPicks;
            AverageGuaranteeTriggersPerRun = averageGuaranteeTriggersPerRun;
            AverageTargetPicksPerRun = averageTargetPicksPerRun;
        }
    }

    /// <summary>Composes tier and candidate draws using only the weights and random source of the caller.</summary>
    public static class RewardSelection
    {
        /// <summary>Normalizes integer progress into [0, 1]; returns 0 when target &lt;= 0 or current &lt;= 0.</summary>
        public static double NormalizeProgress(int current, int target)
        {
            if (target <= 0 || current <= 0) return 0d;
            if (current >= target) return 1d;
            return (double)current / target;
        }

        /// <summary>Linearly interpolates two non-negative finite tier weights over clamped progress [0, 1]. Returns NaN on invalid input.</summary>
        public static double InterpolateTierWeight(double startWeight, double endWeight, double progress01)
        {
            if (!WeightedSelection.IsFinite(startWeight) || startWeight < 0
                || !WeightedSelection.IsFinite(endWeight) || endWeight < 0
                || !WeightedSelection.IsFinite(progress01))
                return double.NaN;

            if (progress01 <= 0d) return startWeight;
            if (progress01 >= 1d) return endWeight;
            double blended = startWeight + (endWeight - startWeight) * progress01;
            return WeightedSelection.IsFinite(blended) && blended >= 0d ? blended : double.NaN;
        }

        /// <summary>Linearly interpolates paired tier weight lists over clamped progress [0, 1]. Returns empty array on invalid input.</summary>
        public static double[] InterpolateTierWeights(
            IReadOnlyList<double> startWeights,
            IReadOnlyList<double> endWeights,
            double progress01)
        {
            if (startWeights == null || endWeights == null || startWeights.Count == 0
                || startWeights.Count != endWeights.Count || !WeightedSelection.IsFinite(progress01))
                return Array.Empty<double>();

            var result = new double[startWeights.Count];
            for (int i = 0; i < startWeights.Count; i++)
            {
                double value = InterpolateTierWeight(startWeights[i], endWeights[i], progress01);
                if (!WeightedSelection.IsFinite(value)) return Array.Empty<double>();
                result[i] = value;
            }
            return result;
        }

        /// <summary>
        /// Runs a deterministic multi-step Monte Carlo simulation over <see cref="SelectTieredOffers{T,TTier}"/>
        /// (or an optional custom drawer for A/B baseline or director comparisons).
        /// </summary>
        public static TieredOfferSimulationReport SimulateTieredOffers<T, TTier>(
            TieredOfferSimulationConfig<T, TTier> config)
        {
            if (config == null || config.Runs <= 0 || config.Steps <= 0 || config.SlotsPerStep <= 0
                || config.TierCount <= 0 || config.CreatePool == null || config.GetTier == null || config.GetTierRank == null)
                return TieredOfferSimulationReport.Empty;

            if (config.CustomDrawOffers == null && (config.GetTierWeight == null || config.GetCandidateWeight == null))
                return TieredOfferSimulationReport.Empty;

            int runs = config.Runs;
            int steps = config.Steps;
            int tierCount = config.TierCount;

            var avgRankSum = new double[steps];
            var offeredTierSum = new double[steps][];
            var offeredSlotTotal = new double[steps];
            var cumTierSum = new double[steps][];
            var ownedAnyTierSum = new double[steps][];
            var extraSum = new double[steps];
            var extraHitSum = new double[steps];
            var guaranteeReqSum = new double[steps];
            var guaranteeFulSum = new double[steps];
            var guaranteeTargetSlotsSum = new double[steps];
            var stepSamples = new int[steps];

            for (int s = 0; s < steps; s++)
            {
                offeredTierSum[s] = new double[tierCount];
                cumTierSum[s] = new double[tierCount];
                ownedAnyTierSum[s] = new double[tierCount];
            }

            double totalPicksAcrossRuns = 0d;
            double totalGuaranteeTriggers = 0d;
            double totalTargetPicks = 0d;

            var ownedByRank = new int[tierCount];

            for (int run = 0; run < runs; run++)
            {
                var rng = new Random(unchecked(config.BaseSeed + run * 7919));
                var initialPool = config.CreatePool(run, rng);
                if (initialPool == null || initialPool.Count == 0) continue;

                var pool = new List<T>(initialPool);
                var owned = new List<T>(steps);
                Array.Clear(ownedByRank, 0, tierCount);
                int consecutiveMisses = 0;
                int runPickedRankSum = 0;

                for (int stepIndex = 0; stepIndex < steps; stepIndex++)
                {
                    if (pool.Count == 0) break;
                    int step1 = stepIndex + 1;

                    var stepOptions = config.BuildStepOptions?.Invoke(step1, owned, consecutiveMisses);
                    bool guaranteeRequested = stepOptions?.FirstSlotGuaranteedTier != null;

                    TieredOfferResult<T> result = config.CustomDrawOffers != null
                        ? config.CustomDrawOffers(pool, config.SlotsPerStep, step1, owned, consecutiveMisses, rng)
                        : SelectTieredOffers(
                            pool,
                            config.SlotsPerStep,
                            config.GetTier,
                            tier => config.GetTierWeight(step1, run, owned, tier),
                            (cand, chosen) => config.GetCandidateWeight(step1, owned, cand, chosen),
                            rng,
                            stepOptions);

                    if (result.Items == null || result.Items.Count == 0) break;

                    stepSamples[stepIndex]++;
                    int targetSlotsThisScreen = 0;
                    for (int k = 0; k < result.Items.Count; k++)
                    {
                        TTier tier = config.GetTier(result.Items[k]);
                        int rank = config.GetTierRank(tier);
                        if (rank >= 0 && rank < tierCount)
                            offeredTierSum[stepIndex][rank]++;
                        offeredSlotTotal[stepIndex]++;

                        if (guaranteeRequested && stepOptions.FirstSlotGuaranteedTier(tier))
                            targetSlotsThisScreen++;
                        else if (!guaranteeRequested && config.IsTargetTier != null && config.IsTargetTier(tier))
                            targetSlotsThisScreen++;
                    }

                    if (guaranteeRequested)
                    {
                        guaranteeReqSum[stepIndex]++;
                        totalGuaranteeTriggers++;
                        if (result.GuaranteeFulfilled)
                            guaranteeFulSum[stepIndex]++;
                        guaranteeTargetSlotsSum[stepIndex] += targetSlotsThisScreen;
                    }

                    int pickIndex;
                    if (config.ChooseOfferIndex != null)
                    {
                        pickIndex = config.ChooseOfferIndex(result.Items, owned, rng);
                        if (pickIndex < 0 || pickIndex >= result.Items.Count) pickIndex = 0;
                    }
                    else
                    {
                        pickIndex = 0;
                        int bestRank = int.MinValue;
                        int ties = 0;
                        for (int k = 0; k < result.Items.Count; k++)
                        {
                            int rank = config.GetTierRank(config.GetTier(result.Items[k]));
                            if (rank > bestRank)
                            {
                                bestRank = rank;
                                pickIndex = k;
                                ties = 1;
                            }
                            else if (rank == bestRank)
                            {
                                ties++;
                                if (rng.Next(ties) == 0)
                                    pickIndex = k;
                            }
                        }
                    }

                    T picked = result.Items[pickIndex];
                    owned.Add(picked);
                    totalPicksAcrossRuns++;
                    if (config.RemovePickedFromPool)
                        pool.Remove(picked);

                    TTier pickedTier = config.GetTier(picked);
                    int pickedRank = config.GetTierRank(pickedTier);
                    if (pickedRank >= 0 && pickedRank < tierCount)
                    {
                        ownedByRank[pickedRank]++;
                        runPickedRankSum += pickedRank + 1;
                    }

                    if (config.IsTargetTier != null)
                    {
                        if (config.IsTargetTier(pickedTier))
                        {
                            consecutiveMisses = 0;
                            totalTargetPicks++;
                        }
                        else
                        {
                            consecutiveMisses++;
                        }
                    }

                    avgRankSum[stepIndex] += (double)runPickedRankSum / owned.Count;
                    for (int r = 0; r < tierCount; r++)
                    {
                        cumTierSum[stepIndex][r] += ownedByRank[r];
                        if (ownedByRank[r] > 0)
                            ownedAnyTierSum[stepIndex][r]++;
                    }

                    if (config.ComputeExtraMetric != null)
                    {
                        double metric = config.ComputeExtraMetric(owned);
                        if (WeightedSelection.IsFinite(metric))
                        {
                            extraSum[stepIndex] += metric;
                            if (metric >= config.ExtraMetricThreshold)
                                extraHitSum[stepIndex]++;
                        }
                    }
                }
            }

            var reports = new TieredOfferStepReport[steps];
            for (int s = 0; s < steps; s++)
            {
                int n = stepSamples[s];
                var offeredRates = new double[tierCount];
                var cumCounts = new double[tierCount];
                var ownedAny = new double[tierCount];
                if (n > 0)
                {
                    double slotDenom = offeredSlotTotal[s] > 0 ? offeredSlotTotal[s] : 1d;
                    for (int r = 0; r < tierCount; r++)
                    {
                        offeredRates[r] = offeredTierSum[s][r] / slotDenom;
                        cumCounts[r] = cumTierSum[s][r] / n;
                        ownedAny[r] = ownedAnyTierSum[s][r] / n;
                    }
                }

                double gReq = guaranteeReqSum[s];
                reports[s] = new TieredOfferStepReport(
                    s + 1,
                    n > 0 ? avgRankSum[s] / n : 0d,
                    offeredRates,
                    cumCounts,
                    ownedAny,
                    n > 0 ? extraSum[s] / n : 0d,
                    n > 0 ? extraHitSum[s] / n : 0d,
                    n > 0 ? gReq / n : 0d,
                    gReq > 0 ? guaranteeFulSum[s] / gReq : 0d,
                    gReq > 0 ? guaranteeTargetSlotsSum[s] / gReq : 0d);
            }

            return new TieredOfferSimulationReport(
                runs,
                steps,
                tierCount,
                reports,
                totalPicksAcrossRuns / runs,
                totalGuaranteeTriggers / runs,
                totalTargetPicks / runs);
        }
        /// <summary>
        /// Draws up to <paramref name="count"/> distinct offers using strict two-stage tier-then-candidate selection.
        /// Evaluates eligible tiers per slot before drawing a tier, supports optional soft limits, hard mutual exclusion,
        /// guaranteed-first-slot tier filtering, and post-draw display shuffling using only the caller's RNG.
        /// </summary>
        public static TieredOfferResult<T> SelectTieredOffers<T, TTier>(
            IReadOnlyList<T> candidates,
            int count,
            Func<T, TTier> getTier,
            Func<TTier, double> getTierWeight,
            Func<T, IReadOnlyList<T>, double> getCandidateWeight,
            Random random,
            TieredOfferOptions<T, TTier> options = null)
        {
            if (candidates == null || candidates.Count == 0 || count <= 0
                || getTier == null || getTierWeight == null || getCandidateWeight == null || random == null)
                return TieredOfferResult<T>.Empty;

            var remaining = new List<T>(candidates.Count);
            bool isValueType = typeof(T).IsValueType;
            for (int i = 0; i < candidates.Count; i++)
            {
                T item = candidates[i];
                if (!isValueType && item == null) continue;
                remaining.Add(item);
            }
            if (remaining.Count == 0) return TieredOfferResult<T>.Empty;

            var selected = new List<T>(Math.Min(count, remaining.Count));
            bool hasSoftLimit = options?.CanSelectWithSoftLimit != null;
            var guaranteedTier = options?.FirstSlotGuaranteedTier;
            bool allowZeroTierFallback = options?.AllowZeroTierWeightFallback == true;
            bool allowZeroCandFallback = options?.AllowZeroCandidateWeightFallback == true;
            bool guaranteeFulfilled = false;
            bool guaranteeFellBack = false;

            while (selected.Count < count && remaining.Count > 0)
            {
                bool requireGuaranteed = selected.Count == 0 && guaranteedTier != null;
                List<TTier> tiers = null;
                List<double> tierWeights = null;
                Dictionary<TTier, List<(int RemainingIndex, T Item, double Weight)>> groups = null;
                bool built = false;

                if (requireGuaranteed)
                {
                    if (!TryBuildSlotPool(remaining, selected, getTier, getTierWeight, getCandidateWeight,
                            hasSoftLimit ? options.CanSelectWithSoftLimit : null, guaranteedTier,
                            allowZeroTierFallback, allowZeroCandFallback,
                            out tiers, out tierWeights, out groups, out bool invalid))
                    {
                        if (invalid) return TieredOfferResult<T>.Empty;
                        if (hasSoftLimit && !TryBuildSlotPool(remaining, selected, getTier, getTierWeight, getCandidateWeight,
                                null, guaranteedTier, allowZeroTierFallback, allowZeroCandFallback,
                                out tiers, out tierWeights, out groups, out invalid))
                        {
                            if (invalid) return TieredOfferResult<T>.Empty;
                        }
                        else if (hasSoftLimit)
                        {
                            built = true;
                        }
                    }
                    else
                    {
                        built = true;
                    }

                    if (!built)
                        guaranteeFellBack = true;
                }

                if (!built)
                {
                    if (!TryBuildSlotPool(remaining, selected, getTier, getTierWeight, getCandidateWeight,
                            hasSoftLimit ? options.CanSelectWithSoftLimit : null, null,
                            allowZeroTierFallback, allowZeroCandFallback,
                            out tiers, out tierWeights, out groups, out bool invalid))
                    {
                        if (invalid) return TieredOfferResult<T>.Empty;
                        if (!hasSoftLimit || !TryBuildSlotPool(remaining, selected, getTier, getTierWeight, getCandidateWeight,
                                null, null, allowZeroTierFallback, allowZeroCandFallback,
                                out tiers, out tierWeights, out groups, out invalid))
                        {
                            if (invalid) return TieredOfferResult<T>.Empty;
                            break;
                        }
                    }
                }

                if (!TrySelectWeightedIndex(tierWeights, random, out int tierIndex))
                    break;

                TTier chosenTier = tiers[tierIndex];
                var tierEntries = groups[chosenTier];
                var candidateWeights = new double[tierEntries.Count];
                for (int i = 0; i < tierEntries.Count; i++)
                    candidateWeights[i] = tierEntries[i].Weight;

                if (!TrySelectWeightedIndex(candidateWeights, random, out int candidateIndex))
                    break;

                var chosen = tierEntries[candidateIndex];
                if (requireGuaranteed && !guaranteeFellBack && guaranteedTier(chosenTier))
                    guaranteeFulfilled = true;

                selected.Add(chosen.Item);
                remaining.RemoveAt(chosen.RemainingIndex);

                var exclude = options?.AreMutuallyExclusive;
                if (exclude != null)
                {
                    for (int i = remaining.Count - 1; i >= 0; i--)
                    {
                        if (exclude(chosen.Item, remaining[i]))
                            remaining.RemoveAt(i);
                    }
                }
            }

            if (options?.ShuffleWhenGuaranteedFulfilled == true && guaranteeFulfilled && selected.Count > 1)
            {
                for (int i = selected.Count - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (selected[i], selected[j]) = (selected[j], selected[i]);
                }
            }

            return new TieredOfferResult<T>(selected, guaranteeFulfilled, guaranteeFellBack);
        }

        private static bool TryBuildSlotPool<T, TTier>(
            IReadOnlyList<T> remaining,
            IReadOnlyList<T> selected,
            Func<T, TTier> getTier,
            Func<TTier, double> getTierWeight,
            Func<T, IReadOnlyList<T>, double> getCandidateWeight,
            Func<T, IReadOnlyList<T>, bool> softLimit,
            Func<TTier, bool> tierFilter,
            bool allowZeroTierFallback,
            bool allowZeroCandidateFallback,
            out List<TTier> tiers,
            out List<double> tierWeights,
            out Dictionary<TTier, List<(int RemainingIndex, T Item, double Weight)>> groups,
            out bool invalidWeight)
        {
            tiers = null;
            tierWeights = null;
            groups = null;
            invalidWeight = false;

            var candidateTiers = new List<TTier>();
            var positiveGroups = new Dictionary<TTier, List<(int RemainingIndex, T Item, double Weight)>>();
            Dictionary<TTier, List<(int RemainingIndex, T Item, double Weight)>> allGroups =
                allowZeroCandidateFallback ? new Dictionary<TTier, List<(int RemainingIndex, T Item, double Weight)>>() : null;

            for (int i = 0; i < remaining.Count; i++)
            {
                T item = remaining[i];
                TTier tier = getTier(item);
                if (tierFilter != null && !tierFilter(tier)) continue;
                if (softLimit != null && !softLimit(item, selected)) continue;

                double cw = getCandidateWeight(item, selected);
                if (!WeightedSelection.IsFinite(cw) || cw < 0)
                {
                    invalidWeight = true;
                    return false;
                }

                if (allowZeroCandidateFallback)
                {
                    if (!allGroups.TryGetValue(tier, out var allList))
                    {
                        allGroups.Add(tier, allList = new List<(int, T, double)>());
                        candidateTiers.Add(tier);
                    }
                    allList.Add((i, item, cw));
                }

                if (cw > 0)
                {
                    if (!positiveGroups.TryGetValue(tier, out var posList))
                    {
                        positiveGroups.Add(tier, posList = new List<(int, T, double)>());
                        if (!allowZeroCandidateFallback) candidateTiers.Add(tier);
                    }
                    posList.Add((i, item, cw));
                }
            }

            if (candidateTiers.Count == 0) return false;

            var usableGroups = new Dictionary<TTier, List<(int RemainingIndex, T Item, double Weight)>>(candidateTiers.Count);
            var positiveTiers = new List<TTier>(candidateTiers.Count);
            var positiveTierWeights = new List<double>(candidateTiers.Count);
            var allUsableTiers = allowZeroTierFallback ? new List<TTier>(candidateTiers.Count) : null;

            for (int i = 0; i < candidateTiers.Count; i++)
            {
                TTier tier = candidateTiers[i];
                List<(int RemainingIndex, T Item, double Weight)> entries;
                if (positiveGroups.TryGetValue(tier, out var posEntries) && posEntries.Count > 0)
                {
                    entries = posEntries;
                }
                else if (allowZeroCandidateFallback && allGroups.TryGetValue(tier, out var zeroEntries) && zeroEntries.Count > 0)
                {
                    entries = new List<(int, T, double)>(zeroEntries.Count);
                    for (int j = 0; j < zeroEntries.Count; j++)
                        entries.Add((zeroEntries[j].RemainingIndex, zeroEntries[j].Item, 1d));
                }
                else
                {
                    continue;
                }

                double tw = getTierWeight(tier);
                if (!WeightedSelection.IsFinite(tw) || tw < 0)
                {
                    invalidWeight = true;
                    return false;
                }

                usableGroups[tier] = entries;
                if (tw > 0)
                {
                    positiveTiers.Add(tier);
                    positiveTierWeights.Add(tw);
                }
                if (allowZeroTierFallback)
                    allUsableTiers.Add(tier);
            }

            if (positiveTiers.Count > 0)
            {
                tiers = positiveTiers;
                tierWeights = positiveTierWeights;
                groups = usableGroups;
                return true;
            }

            if (allowZeroTierFallback && allUsableTiers.Count > 0)
            {
                tiers = allUsableTiers;
                tierWeights = new List<double>(allUsableTiers.Count);
                for (int i = 0; i < allUsableTiers.Count; i++)
                    tierWeights.Add(1d);
                groups = usableGroups;
                return true;
            }

            return false;
        }

        private static bool TrySelectWeightedIndex(IReadOnlyList<double> weights, Random random, out int index)
        {
            index = -1;
            if (weights == null || weights.Count == 0) return false;
            if (weights.Count == 1)
            {
                index = 0;
                return weights[0] > 0 && WeightedSelection.IsFinite(weights[0]);
            }

            double first = weights[0];
            bool allEqual = true;
            for (int i = 1; i < weights.Count; i++)
            {
                if (weights[i] != first)
                {
                    allEqual = false;
                    break;
                }
            }

            if (allEqual)
            {
                if (!WeightedSelection.IsFinite(first) || first <= 0) return false;
                index = random.Next(weights.Count);
                return true;
            }

            return WeightedSelection.TrySelectIndex(weights, static w => w, random.NextDouble(), out index);
        }

        public static bool TrySelectTiered<T, TTier>(IReadOnlyList<T> candidates, Func<T, TTier> getTier,
            TrySelectReward<TTier> selectTier, TrySelectReward<T> selectCandidate, out T selected)
        {
            selected = default;
            if (candidates == null || candidates.Count == 0) return false;

            var tiers = new List<TTier>();
            var groups = new Dictionary<TTier, List<T>>();
            foreach (T candidate in candidates)
            {
                TTier tier = getTier(candidate);
                if (!groups.TryGetValue(tier, out var group))
                {
                    groups.Add(tier, group = new List<T>());
                    tiers.Add(tier);
                }

                group.Add(candidate);
            }

            return selectTier(tiers, out TTier tierSelected) &&
                   groups.TryGetValue(tierSelected, out var eligible) &&
                   selectCandidate(eligible, out selected);
        }

        /// <summary>Draws without replacement. Uniform pools consume the caller's integer draws.</summary>
        public static List<T> SelectDistinct<T>(IReadOnlyList<(T Item, double Weight)> candidates,
            int count, Random random)
        {
            var result = new List<T>();
            if (candidates == null || count <= 0 || random == null) return result;

            var remaining = new List<(T Item, double Weight)>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (candidate.Weight < 0 || !WeightedSelection.IsFinite(candidate.Weight)) return result;
                if (candidate.Weight > 0) remaining.Add(candidate);
            }

            while (result.Count < count && remaining.Count > 0)
            {
                double firstWeight = remaining[0].Weight;
                int index;
                if (remaining.All(candidate => candidate.Weight == firstWeight))
                    index = random.Next(remaining.Count);
                else if (!WeightedSelection.TrySelectIndex(remaining, candidate => candidate.Weight,
                             random.NextDouble(), out index))
                    break;

                result.Add(remaining[index].Item);
                remaining.RemoveAt(index);
            }

            return result;
        }

        /// <summary>Reweights candidates while preserving each tier's original total weight for this draw.</summary>
        public static bool TryRedistributeTierWeights<TTier>(IReadOnlyList<TTier> tiers, float[] weights,
            IReadOnlyList<float> multipliers)
        {
            if (tiers == null || weights == null || multipliers == null ||
                weights.Length != tiers.Count || weights.Length != multipliers.Count)
                return false;

            var totals = new Dictionary<TTier, (double Base, double Adjusted)>();
            for (int i = 0; i < weights.Length; i++)
            {
                float weight = weights[i];
                float multiplier = multipliers[i];
                if (!WeightedSelection.IsFinite(weight) || weight < 0 ||
                    !WeightedSelection.IsFinite(multiplier) || multiplier <= 0)
                    return false;

                var tier = tiers[i];
                totals.TryGetValue(tier, out var total);
                totals[tier] = (total.Base + weight, total.Adjusted + (double)weight * multiplier);
            }

            var adjusted = new float[weights.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                if (weights[i] == 0) continue;
                var total = totals[tiers[i]];
                if (total.Base == total.Adjusted && multipliers[i] == 1)
                {
                    adjusted[i] = weights[i];
                    continue;
                }

                double weight = (double)weights[i] * multipliers[i] / total.Adjusted * total.Base;
                if (weight > float.MaxValue) return false;
                adjusted[i] = (float)weight;
            }

            Array.Copy(adjusted, weights, weights.Length);
            return true;
        }
    }
}
