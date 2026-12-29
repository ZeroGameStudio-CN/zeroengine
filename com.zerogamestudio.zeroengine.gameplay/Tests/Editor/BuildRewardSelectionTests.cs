using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using ZeroEngine.Builds;

namespace ZeroEngine.Gameplay.Tests.Editor
{
    public class BuildRewardSelectionTests
    {
        [Test]
        public void CatalogReturnsStableIdForLegacySpelling()
        {
            var catalog = new BuildTagCatalog(new[] { "shield", " Shield ", " " });
            Assert.That(catalog.Ids, Is.EquivalentTo(new[] { "shield" }));
            Assert.That(catalog.TryResolve(" SHIELD ", out var id), Is.True);
            Assert.That(id, Is.EqualTo("shield"));
            Assert.That(catalog.TryResolve("burn", out _), Is.False);
        }

        [Test]
        public void ResolvesGroupTagsAndReportsDistinctOrigins()
        {
            var catalog = new BuildTagCatalog(new[] { "bleed", "vital" });
            var resolver = new BuildTagResolver(catalog, new[]
            {
                ("card-series/bleed", " BLEED "),
                ("card-series/bleed", "bleed"),
                ("card-series/bleed", "unknown"),
                ("weapon-series/bleed", "vital")
            });
            var origins = new List<(string Tag, string Group)>();

            var tags = resolver.Resolve(new[] { " BLEED ", "bleed", "legacy", "" },
                new[] { "card-series/bleed", "card-series/bleed", "weapon-series/bleed", "missing" },
                (tag, group) => origins.Add((tag, group)));

            Assert.That(tags, Is.EqualTo(new[] { "bleed", "legacy", "vital" }));
            Assert.That(origins, Is.EqualTo(new (string, string)[]
            {
                ("bleed", null), ("legacy", null), ("bleed", "card-series/bleed"),
                ("vital", "weapon-series/bleed")
            }));
        }

        [Test]
        public void GroupInheritanceAffectsMatchingRewardsWithoutAddingAnotherSource()
        {
            var catalog = new BuildTagCatalog(new[] { "bleed" });
            var resolver = new BuildTagResolver(catalog, new[] { ("card-series/bleed", "bleed") });
            var groups = new[] { "card-series/bleed" };
            var card = new BuildTagSource("card:1", resolver.Resolve(new[] { "bleed" }, groups));
            Assert.That(new BuildTagSnapshot(new[] { card }).GetMultiplier(new[] { "bleed" }), Is.EqualTo(1.5f));

            var empty = new BuildTagResolver(catalog, null);
            Assert.That(empty.HasBindings, Is.False);
            Assert.That(empty.Resolve(new[] { "existing-tag" }, groups), Is.EqualTo(new[] { "existing-tag" }));
            Assert.That(empty.Resolve(null, groups), Is.Empty);
        }

        [Test]
        public void CountsMatchingSourcesOnceAndCapsBonus()
        {
            var build = new BuildTagSnapshot(new[]
            {
                new BuildTagSource("relic:a", new[] { " Shield ", "charged" }),
                new BuildTagSource("relic:a", new[] { "shield" }),
                new BuildTagSource("forge:b", new[] { "charged" }),
                new BuildTagSource("weapon:c", new[] { "charged" })
            });

            Assert.That(build.GetMultiplier(new[] { "shield", "SHIELD" }), Is.EqualTo(1.5f));
            Assert.That(build.GetMultiplier(new[] { "shield", "charged" }), Is.EqualTo(2f));
            Assert.That(build.GetMultiplier(new[] { "unrelated" }), Is.EqualTo(1f));
            Assert.That(build.GetMultiplier(new[] { "charged" }, 0.25f, 1.4f), Is.EqualTo(1.4f));
        }

        [Test]
        public void TierDrawOnlyOffersCandidatesFromTheChosenTier()
        {
            var candidates = new[] { (Tier: 1, Id: "low"), (Tier: 2, Id: "high"), (Tier: 2, Id: "high-match") };

            bool found = RewardSelection.TrySelectTiered(candidates, item => item.Tier,
                (IReadOnlyList<int> tiers, out int chosen) =>
                {
                    Assert.That(tiers, Is.EqualTo(new[] { 1, 2 }));
                    chosen = 2;
                    return true;
                },
                (IReadOnlyList<(int Tier, string Id)> eligible, out (int Tier, string Id) chosen) =>
                {
                    Assert.That(eligible, Is.EqualTo(new[] { candidates[1], candidates[2] }));
                    chosen = eligible[1];
                    return true;
                }, out var result);

            Assert.That(found, Is.True);
            Assert.That(result.Id, Is.EqualTo("high-match"));
        }

        [Test]
        public void DifferentTiersKeepTheirTotalWeight()
        {
            float[] weights = { 3, 3, 2, 2 };
            Assert.That(RewardSelection.TryRedistributeTierWeights(new[] { 1, 1, 2, 2 }, weights,
                new[] { 1f, 2f, 1f, 1f }), Is.True);
            Assert.That(weights, Is.EqualTo(new[] { 2f, 4f, 2f, 2f }).Within(0.0001f));
        }

        [Test]
        public void OverflowingTierWeightsLeaveInputIntact()
        {
            float[] weights = { float.MaxValue, float.MaxValue };
            Assert.That(RewardSelection.TryRedistributeTierWeights(new[] { 1, 1 }, weights,
                new[] { 2f, 1f }), Is.False);
            Assert.That(weights, Is.EqualTo(new[] { float.MaxValue, float.MaxValue }));
        }

        [Test]
        public void DistinctDrawKeepsUniformRandomWhenOnlyEqualWeightsRemain()
        {
            var random = new FixedRandom();
            var selected = RewardSelection.SelectDistinct(new[] { ("off", 1d), ("match", 1.5d) }, 2, random);

            Assert.That(selected, Is.EqualTo(new[] { "match", "off" }));
            Assert.That(random.WeightedDraws, Is.EqualTo(1));
            Assert.That(random.UniformDraws, Is.EqualTo(1));
        }

        [Test]
        public void TierLuckCurve_AppliesCenteredCurveAndKeepsZeroDisabled()
        {
            var curve = new TierLuckCurve(40d, 2.5d);
            Assert.That(curve.IsValid, Is.True);
            Assert.That(curve.Apply(0d, 4, 5, 100d), Is.EqualTo(0d));
            Assert.That(curve.Apply(10d, 2, 5, 100d), Is.EqualTo(10d).Within(1e-9));
            Assert.That(curve.Apply(10d, 4, 5, 50d), Is.GreaterThan(27d));
            Assert.That(curve.Apply(10d, 0, 5, 50d), Is.LessThan(4d));
            Assert.That(double.IsNaN(curve.Apply(-1d, 0, 5, 0d)), Is.True);
            Assert.That(double.IsNaN(new TierLuckCurve(0d, 1d).Apply(10d, 0, 5, 0d)), Is.True);
            Assert.That(double.IsNaN(curve.Apply(10d, 5, 5, 0d)), Is.True);
            Assert.That(double.IsNaN(curve.Apply(10d, 0, 5, double.NaN)), Is.True);
        }

        [Test]
        public void SelectTieredOffers_DecouplesTierProbabilityFromCandidateCountsAndRespectsZeroTierWeight()
        {
            var smallPool = new List<(int Tier, string Id)> { (0, "L0"), (1, "H0") };
            var skewedPool = new List<(int Tier, string Id)> { (1, "H0") };
            for (int i = 0; i < 50; i++)
                skewedPool.Add((0, $"L{i}"));

            int smallHigh = 0;
            int skewedHigh = 0;
            const int trials = 4000;
            var smallRng = new Random(12345);
            var skewedRng = new Random(12345);
            for (int i = 0; i < trials; i++)
            {
                if (RewardSelection.SelectTieredOffers(smallPool, 1, x => x.Tier, t => t == 0 ? 75d : 25d, (_, _) => 1d, smallRng).Items[0].Tier == 1)
                    smallHigh++;
                if (RewardSelection.SelectTieredOffers(skewedPool, 1, x => x.Tier, t => t == 0 ? 75d : 25d, (_, _) => 1d, skewedRng).Items[0].Tier == 1)
                    skewedHigh++;
            }

            Assert.That(smallHigh / (double)trials, Is.EqualTo(0.25d).Within(0.025d));
            Assert.That(skewedHigh / (double)trials, Is.EqualTo(0.25d).Within(0.025d));

            // Zero tier weight must remain disabled when AllowZeroTierWeightFallback is false.
            var disabledHigh = RewardSelection.SelectTieredOffers(
                smallPool, 2, x => x.Tier, t => t == 0 ? 10d : 0d, (_, _) => 1d, new Random(7));
            Assert.That(disabledHigh.Items, Has.Count.EqualTo(1));
            Assert.That(disabledHigh.Items[0].Id, Is.EqualTo("L0"));
        }

        [Test]
        public void SelectTieredOffers_SoftLimitExcludesSaturatedTierBeforeTierRollAndRelaxesOnlyWhenExhausted()
        {
            var candidates = new[]
            {
                (Tier: 0, Group: "A", Id: "A0"),
                (Tier: 0, Group: "A", Id: "A1"),
                (Tier: 1, Group: "A", Id: "A_High"),
                (Tier: 0, Group: "B", Id: "B0"),
            };

            var options = new TieredOfferOptions<(int Tier, string Group, string Id), int>
            {
                CanSelectWithSoftLimit = (cand, chosen) =>
                {
                    int seen = 0;
                    for (int i = 0; i < chosen.Count; i++)
                        if (chosen[i].Group == cand.Group) seen++;
                    return seen < 1;
                }
            };

            // Give tier 1 massive weight so slot 0 picks A_High; slot 1 MUST drop A0/A1 (soft limit 1) and pick B0;
            // slot 2 has no soft-limit candidates left so relaxes and picks one of A0/A1.
            var result = RewardSelection.SelectTieredOffers(
                candidates, 3, c => c.Tier, t => t == 1 ? 10000d : 1d, (_, _) => 1d, new Random(19), options);

            Assert.That(result.Items, Has.Count.EqualTo(3));
            Assert.That(result.Items[0].Id, Is.EqualTo("A_High"));
            Assert.That(result.Items[1].Id, Is.EqualTo("B0"));
            Assert.That(result.Items[2].Group, Is.EqualTo("A"));
        }

        [Test]
        public void SelectTieredOffers_FirstSlotGuarantee_GuaranteesOneHighRollsRestNormallyAndShuffles()
        {
            var candidates = new[]
            {
                (Tier: 0, Attr: "ATK", Id: "atk_low"),
                (Tier: 2, Attr: "ATK", Id: "atk_high"),
                (Tier: 0, Attr: "HP", Id: "hp_low"),
                (Tier: 2, Attr: "HP", Id: "hp_high"),
                (Tier: 0, Attr: "DEF", Id: "def_low"),
                (Tier: 2, Attr: "DEF", Id: "def_high"),
            };

            var options = new TieredOfferOptions<(int Tier, string Attr, string Id), int>
            {
                AreMutuallyExclusive = (a, b) => a.Attr == b.Attr,
                FirstSlotGuaranteedTier = t => t >= 2,
                ShuffleWhenGuaranteedFulfilled = true,
                AllowZeroTierWeightFallback = true,
            };

            // Tier 2 weight = 0, Tier 0 weight = 1 -> slot 0 uses zero-weight fallback within [Tier 2],
            // slots 1 & 2 roll normally from Tier 0, yielding EXACTLY 1 high + 2 low with distinct Attrs across all seeds.
            var highPositions = new HashSet<int>();
            for (int seed = 1; seed <= 40; seed++)
            {
                var result = RewardSelection.SelectTieredOffers(
                    candidates, 3, c => c.Tier, t => t == 0 ? 1d : 0d, (_, _) => 1d, new Random(seed), options);

                Assert.That(result.GuaranteeFulfilled, Is.True);
                Assert.That(result.GuaranteeFellBack, Is.False);
                Assert.That(result.Items, Has.Count.EqualTo(3));
                Assert.That(result.Items.Select(x => x.Attr).Distinct().Count(), Is.EqualTo(3));

                int highIndex = -1;
                int highCount = 0;
                for (int i = 0; i < result.Items.Count; i++)
                {
                    if (result.Items[i].Tier >= 2)
                    {
                        highCount++;
                        highIndex = i;
                    }
                }
                Assert.That(highCount, Is.EqualTo(1));
                highPositions.Add(highIndex);
            }

            Assert.That(highPositions, Is.EquivalentTo(new[] { 0, 1, 2 }));
        }

        [Test]
        public void SelectTieredOffers_FirstSlotGuarantee_HandlesSingleHighAttributeAndFallbackAndInvalidWeights()
        {
            // Only ATK has a high tier; slot 0 picks atk_high first so hp_low/def_low cannot starve ATK before guarantee.
            var scarceHigh = new[]
            {
                (Tier: 0, Attr: "ATK", Id: "atk_low"),
                (Tier: 2, Attr: "ATK", Id: "atk_high"),
                (Tier: 0, Attr: "HP", Id: "hp_low"),
                (Tier: 0, Attr: "DEF", Id: "def_low"),
            };
            var opts = new TieredOfferOptions<(int Tier, string Attr, string Id), int>
            {
                AreMutuallyExclusive = (a, b) => a.Attr == b.Attr,
                FirstSlotGuaranteedTier = t => t >= 2,
                ShuffleWhenGuaranteedFulfilled = true,
            };
            var scarceResult = RewardSelection.SelectTieredOffers(
                scarceHigh, 3, c => c.Tier, t => t == 0 ? 100d : 1d, (_, _) => 1d, new Random(5), opts);
            Assert.That(scarceResult.GuaranteeFulfilled, Is.True);
            Assert.That(scarceResult.GuaranteeFellBack, Is.False);
            Assert.That(scarceResult.Items.Any(x => x.Id == "atk_high"), Is.True);
            Assert.That(scarceResult.Items.Select(x => x.Attr).Distinct().Count(), Is.EqualTo(3));

            // No threshold candidate -> falls back gracefully, reports GuaranteeFellBack = true, no shuffle needed.
            var lowOnly = new[] { (Tier: 0, Attr: "ATK", Id: "atk_low"), (Tier: 0, Attr: "HP", Id: "hp_low") };
            var fallbackResult = RewardSelection.SelectTieredOffers(
                lowOnly, 2, c => c.Tier, _ => 1d, (_, _) => 1d, new Random(5), opts);
            Assert.That(fallbackResult.GuaranteeFulfilled, Is.False);
            Assert.That(fallbackResult.GuaranteeFellBack, Is.True);
            Assert.That(fallbackResult.Items, Has.Count.EqualTo(2));

            // Invalid negative / NaN tier or candidate weight fails closed.
            Assert.That(RewardSelection.SelectTieredOffers(
                lowOnly, 2, c => c.Tier, _ => double.NaN, (_, _) => 1d, new Random(5)).Items, Is.Empty);
            Assert.That(RewardSelection.SelectTieredOffers(
                lowOnly, 2, c => c.Tier, _ => 1d, (_, _) => -1d, new Random(5)).Items, Is.Empty);
        }

        [Test]
        public void InterpolateTierWeights_BlendsClampsAndFailsClosedOnInvalidInput()
        {
            Assert.That(RewardSelection.NormalizeProgress(0, 10), Is.EqualTo(0d));
            Assert.That(RewardSelection.NormalizeProgress(5, 10), Is.EqualTo(0.5d).Within(1e-9));
            Assert.That(RewardSelection.NormalizeProgress(15, 10), Is.EqualTo(1d));
            Assert.That(RewardSelection.NormalizeProgress(3, 0), Is.EqualTo(0d));

            double[] start = { 73d, 20d, 5.5d, 1.1d, 0.4d };
            double[] end = { 50d, 27d, 15d, 5.5d, 2.5d };

            Assert.That(RewardSelection.InterpolateTierWeights(start, end, -0.5d), Is.EqualTo(start));
            Assert.That(RewardSelection.InterpolateTierWeights(start, end, 1.5d), Is.EqualTo(end));

            double[] mid = RewardSelection.InterpolateTierWeights(start, end, 0.5d);
            Assert.That(mid, Is.EqualTo(new[] { 61.5d, 23.5d, 10.25d, 3.3d, 1.45d }).Within(1e-9));

            Assert.That(double.IsNaN(RewardSelection.InterpolateTierWeight(-1d, 10d, 0.5d)), Is.True);
            Assert.That(double.IsNaN(RewardSelection.InterpolateTierWeight(10d, 20d, double.NaN)), Is.True);
            Assert.That(RewardSelection.InterpolateTierWeights(start, new[] { 1d }, 0.5d), Is.Empty);
        }

        [Test]
        public void SimulateTieredOffers_ComputesDeterministicCurvePityAndCustomDrawerComparison()
        {
            var basePool = new List<(int Tier, int Id)>();
            for (int r = 0; r < 3; r++)
            for (int i = 0; i < 20; i++)
                basePool.Add((r, r * 100 + i));

            double[] startW = { 80d, 15d, 5d };
            double[] endW = { 20d, 40d, 40d };

            var cfg = new TieredOfferSimulationConfig<(int Tier, int Id), int>
            {
                Runs = 60,
                Steps = 6,
                SlotsPerStep = 3,
                TierCount = 3,
                BaseSeed = 123,
                RemovePickedFromPool = true,
                CreatePool = (_, _) => basePool,
                GetTier = x => x.Tier,
                GetTierRank = t => t,
                GetTierWeight = (step, _, owned, tier) =>
                    RewardSelection.InterpolateTierWeight(startW[tier], endW[tier], RewardSelection.NormalizeProgress(owned.Count, 5)),
                GetCandidateWeight = (_, _, _, _) => 1d,
                IsTargetTier = t => t >= 2,
                ComputeExtraMetric = owned => owned.Sum(x => (x.Tier + 1) * 10d),
                ExtraMetricThreshold = 100d,
            };

            var r1 = RewardSelection.SimulateTieredOffers(cfg);
            var r2 = RewardSelection.SimulateTieredOffers(cfg);

            Assert.That(r1.Runs, Is.EqualTo(60));
            Assert.That(r1.StepsReport.Count, Is.EqualTo(6));
            Assert.That(r1.StepsReport[5].AveragePickedRank, Is.EqualTo(r2.StepsReport[5].AveragePickedRank).Within(1e-9));
            Assert.That(r1.StepsReport[5].OfferedTierRates[2], Is.GreaterThan(r1.StepsReport[0].OfferedTierRates[2]));
            Assert.That(r1.StepsReport[5].AverageExtraMetric, Is.GreaterThan(60d));
            Assert.That(r1.AverageTotalPicks, Is.EqualTo(6d).Within(1e-9));

            // Pity + CustomDrawOffers comparison test
            var pityCfg = new TieredOfferSimulationConfig<(int Tier, int Id), int>
            {
                Runs = 50,
                Steps = 5,
                SlotsPerStep = 3,
                TierCount = 3,
                BaseSeed = 99,
                RemovePickedFromPool = false,
                CreatePool = (_, _) => basePool,
                GetTier = x => x.Tier,
                GetTierRank = t => t,
                GetTierWeight = (_, _, _, tier) => tier == 0 ? 100d : 0d,
                GetCandidateWeight = (_, _, _, _) => 1d,
                IsTargetTier = t => t >= 2,
                BuildStepOptions = (_, _, misses) => misses >= 2
                    ? new TieredOfferOptions<(int Tier, int Id), int>
                    {
                        FirstSlotGuaranteedTier = t => t >= 2,
                        AllowZeroTierWeightFallback = true,
                    }
                    : null,
            };

            var pityReport = RewardSelection.SimulateTieredOffers(pityCfg);
            Assert.That(pityReport.StepsReport[2].GuaranteeTriggerRate, Is.EqualTo(1d).Within(1e-9));
            Assert.That(pityReport.StepsReport[2].GuaranteeFulfilledRate, Is.EqualTo(1d).Within(1e-9));
            Assert.That(pityReport.StepsReport[2].GuaranteeAverageTargetSlots, Is.EqualTo(1d).Within(1e-9));
            Assert.That(pityReport.AverageTargetPicksPerRun, Is.EqualTo(1d).Within(1e-9));

            // Custom drawer override works without GetTierWeight/GetCandidateWeight.
            var customCfg = new TieredOfferSimulationConfig<(int Tier, int Id), int>
            {
                Runs = 10,
                Steps = 2,
                SlotsPerStep = 2,
                TierCount = 3,
                CreatePool = (_, _) => basePool,
                GetTier = x => x.Tier,
                GetTierRank = t => t,
                CustomDrawOffers = (pool, slots, _, _, _, _) =>
                    new TieredOfferResult<(int Tier, int Id)>(pool.Take(slots).ToArray(), false, false),
            };
            var customReport = RewardSelection.SimulateTieredOffers(customCfg);
            Assert.That(customReport.StepsReport.Count, Is.EqualTo(2));
            Assert.That(customReport.StepsReport[0].OfferedTierRates[0], Is.EqualTo(1d).Within(1e-9));
        }

        [Test]
        public void TierProgressionCurve_MatchesClosedFormPreservesOrderAndIsMonotonic()
        {
            double[] start = { 73d, 20d, 5.5d, 1.1d, 0.4d };
            double strictCeiling = TierProgressionCurve.ComputeStrictOrderCeiling(start);
            Assert.That(strictCeiling, Is.EqualTo(Math.Log(1.1d / 0.4d)).Within(1e-9));

            var curve = new TierProgressionCurve(progressionStrength: 1.0d, luckSlope: 1.25d, saturationLimit: 1.0d, luckScale: 40d);
            Assert.That(curve.IsValid, Is.True);

            // (progress=0, luck=0) reproduces exact Start distribution.
            double[] p0 = curve.EvaluateProbabilities(start, 0d, 0d);
            Assert.That(p0, Is.EqualTo(new[] { 0.73d, 0.20d, 0.055d, 0.011d, 0.004d }).Within(1e-9));

            // (progress=1, luck=0): V rises to ~5.25%, I drops to ~45.54%.
            double[] pLate0 = curve.EvaluateProbabilities(start, 1d, 0d);
            Assert.That(pLate0[0], Is.EqualTo(0.4554d).Within(0.001d));
            Assert.That(pLate0[4], Is.EqualTo(0.0525d).Within(0.001d));

            // Extreme luck (+1e6): saturates below C=1.0 and preserves strict descending order P(0) > P(1) > P(2) > P(3) > P(4).
            double[] pInf = curve.EvaluateProbabilities(start, 1d, 1_000_000d);
            Assert.That(pInf.Sum(), Is.EqualTo(1d).Within(1e-9));
            for (int r = 0; r < 4; r++)
                Assert.That(pInf[r], Is.GreaterThan(pInf[r + 1]));
            Assert.That(pInf[4], Is.EqualTo(0.1030d).Within(0.001d));

            // Expected tier rank increases monotonically across luck and progress.
            double prevMean = double.NegativeInfinity;
            foreach (double luck in new[] { -80d, -20d, 0d, 30d, 60d, 120d })
            {
                double[] probs = curve.EvaluateProbabilities(start, 0.5d, luck);
                double mean = 0d;
                for (int r = 0; r < probs.Length; r++) mean += r * probs[r];
                Assert.That(mean, Is.GreaterThan(prevMean));
                prevMean = mean;
            }

            // ApplyWeight keeps zero disabled and fails closed on invalid parameters.
            Assert.That(curve.ApplyWeight(0d, 4, 5, 1d, 60d), Is.EqualTo(0d));
            Assert.That(double.IsNaN(curve.ApplyWeight(-1d, 0, 5, 0d, 0d)), Is.True);
            Assert.That(double.IsNaN(new TierProgressionCurve(1d, 1.25d, 0d, 40d).EvaluateTilt(0.5d, 0d)), Is.True);
            Assert.That(curve.EvaluateProbabilities(new[] { 10d, -1d }, 0.5d, 0d), Is.Empty);
        }

        [Test]
        public void AnchorTierLuckCurve_ReproducesAnchorsIsMonotonicAndCapsExtremeLuck()
        {
            double[] start = { 73d, 20d, 5.5d, 1.1d, 0.4d };
            double[] late = { 50d, 27d, 15d, 5.5d, 2.5d };

            var curve = new AnchorTierLuckCurve(halfLuck: 100d, maxLuckTilt: 3.10d);
            Assert.That(curve.IsValid, Is.True);
            Assert.That(curve.InterpolationMode, Is.EqualTo(TierAnchorInterpolationMode.Geometric));

            // Exact anchor reproduction at luck = 0.
            double[] pStart0 = curve.EvaluateProbabilities(start, late, 0d, 0d);
            double[] pLate0 = curve.EvaluateProbabilities(start, late, 1d, 0d);
            Assert.That(pStart0, Is.EqualTo(new[] { 0.73d, 0.20d, 0.055d, 0.011d, 0.004d }).Within(1e-9));
            Assert.That(pLate0, Is.EqualTo(new[] { 0.50d, 0.27d, 0.15d, 0.055d, 0.025d }).Within(1e-9));

            // Geometric midpoint differs from linear midpoint while staying strictly between anchors.
            double geomMid = curve.EvaluateBaseWeight(73d, 50d, 0.5d);
            Assert.That(geomMid, Is.EqualTo(Math.Sqrt(73d * 50d)).Within(1e-9));
            var linearCurve = new AnchorTierLuckCurve(100d, 3.10d, TierAnchorInterpolationMode.Linear);
            Assert.That(linearCurve.EvaluateBaseWeight(73d, 50d, 0.5d), Is.EqualTo(61.5d).Within(1e-9));

            // Rank-count invariant normalization across R = 1..6.
            Assert.That(AnchorTierLuckCurve.NormalizeRank(0, 1), Is.EqualTo(0d));
            Assert.That(AnchorTierLuckCurve.NormalizeRank(0, 4), Is.EqualTo(-1d).Within(1e-12));
            Assert.That(AnchorTierLuckCurve.NormalizeRank(3, 4), Is.EqualTo(1d).Within(1e-12));
            Assert.That(AnchorTierLuckCurve.NormalizeRank(2, 5), Is.EqualTo(0d).Within(1e-12));
            Assert.That(AnchorTierLuckCurve.NormalizeRank(5, 6), Is.EqualTo(1d).Within(1e-12));

            // Odd-symmetric luck tilt and overflow safety near double.MaxValue.
            Assert.That(curve.EvaluateLuckTilt(-60d), Is.EqualTo(-curve.EvaluateLuckTilt(60d)).Within(1e-12));
            Assert.That(curve.EvaluateLuckTilt(100d), Is.EqualTo(1.55d).Within(1e-12));
            Assert.That(curve.EvaluateLuckTilt(double.MaxValue), Is.EqualTo(3.10d).Within(1e-12));
            Assert.That(curve.EvaluateLuckTilt(-double.MaxValue), Is.EqualTo(-3.10d).Within(1e-12));

            // Expected tier rank increases monotonically across luck (including negative luck) and progress.
            double prevLuckMean = double.NegativeInfinity;
            foreach (double luck in new[] { -200d, -30d, 0d, 15d, 30d, 60d, 100d, 200d, 500d, 2000d })
            {
                double mean = curve.EvaluateExpectedRank(start, late, 1d, luck);
                Assert.That(mean, Is.GreaterThan(prevLuckMean));
                prevLuckMean = mean;
            }

            double prevProgMean = double.NegativeInfinity;
            foreach (double prog in new[] { 0d, 0.25d, 0.5d, 0.75d, 1d })
            {
                double mean = curve.EvaluateExpectedRank(start, late, prog, 30d);
                Assert.That(mean, Is.GreaterThan(prevProgMean));
                prevProgMean = mean;
            }

            // High-luck calibration matches healthy target band and preserves lower/middle tiers at infinite luck.
            double[] pLate30 = curve.EvaluateProbabilities(start, late, 1d, 30d);
            double[] pLate100 = curve.EvaluateProbabilities(start, late, 1d, 100d);
            double[] pLateInf = curve.EvaluateProbabilities(start, late, 1d, 1e9d);
            Assert.That(pLate30[3] + pLate30[4], Is.EqualTo(0.182d).Within(0.002d));
            Assert.That(pLate100[3] + pLate100[4], Is.EqualTo(0.384d).Within(0.002d));
            Assert.That(pLateInf[3] + pLateInf[4], Is.EqualTo(0.780d).Within(0.002d));
            Assert.That(pLateInf[0] + pLateInf[1] + pLateInf[2], Is.GreaterThan(0.20d));
            Assert.That(pLateInf.Sum(), Is.EqualTo(1d).Within(1e-9));

            // Progression does not steal luck headroom: late high-luck strictly exceeds start high-luck.
            double[] pStartInf = curve.EvaluateProbabilities(start, late, 0d, 1e9d);
            Assert.That(pLateInf[3] + pLateInf[4], Is.GreaterThan(pStartInf[3] + pStartInf[4] + 0.20d));
        }

        [Test]
        public void AnchorTierLuckCurve_ZeroAnchorsSolversAndFailClosedGuards()
        {
            var curve = new AnchorTierLuckCurve(halfLuck: 100d, maxLuckTilt: 3.10d);

            // Both zero stays disabled; zero-to-positive unlocks cleanly in Geometric mode.
            Assert.That(curve.ApplyWeight(0d, 0d, 4, 5, 0.5d, 100d), Is.EqualTo(0d));
            Assert.That(curve.EvaluateBaseWeight(0d, 4d, 0d), Is.EqualTo(0d));
            Assert.That(curve.EvaluateBaseWeight(0d, 4d, 0.5d), Is.EqualTo(2d).Within(1e-9));
            Assert.That(curve.EvaluateBaseWeight(0d, 4d, 1d), Is.EqualTo(4d).Within(1e-9));

            // Inverse calibration solvers round-trip accurately across different tier counts.
            double[] late5 = { 50d, 27d, 15d, 5.5d, 2.5d };
            double solvedCap = AnchorTierLuckCurve.SolveMaxTiltForTopTierCap(late5, minTopRank: 3, targetTopShare: 0.78d);
            Assert.That(solvedCap, Is.EqualTo(3.10d).Within(0.01d));

            double solvedHalfLuck = AnchorTierLuckCurve.SolveHalfLuckForTargetShare(
                late5, minTopRank: 3, maxLuckTilt: solvedCap, referenceLuck: 100d, targetShareAtReferenceLuck: 0.384d);
            Assert.That(solvedHalfLuck, Is.GreaterThan(0d));

            var calibrated = new AnchorTierLuckCurve(solvedHalfLuck, solvedCap);
            double[] atRef = calibrated.EvaluateProbabilities(late5, late5, 1d, 100d);
            double[] atInf = calibrated.EvaluateProbabilities(late5, late5, 1d, 1e12d);
            Assert.That(atRef[3] + atRef[4], Is.EqualTo(0.384d).Within(1e-6));
            Assert.That(atInf[3] + atInf[4], Is.EqualTo(0.780d).Within(1e-6));

            // Zero tilt returns base share; impossible or invalid targets fail closed with NaN.
            Assert.That(AnchorTierLuckCurve.SolveMaxTiltForTopTierCap(late5, 3, 0.08d), Is.EqualTo(0d).Within(1e-12));
            Assert.That(double.IsNaN(AnchorTierLuckCurve.SolveMaxTiltForTopTierCap(late5, 3, 0.05d)), Is.True);
            Assert.That(double.IsNaN(AnchorTierLuckCurve.SolveMaxTiltForTopTierCap(late5, 3, 1.0d)), Is.True);
            Assert.That(double.IsNaN(AnchorTierLuckCurve.SolveMaxTiltForTopTierCap(new[] { 10d, 0d }, 1, 0.5d)), Is.True);
            Assert.That(double.IsNaN(AnchorTierLuckCurve.SolveHalfLuckForTargetShare(late5, 3, solvedCap, 100d, 0.85d)), Is.True);

            // Invalid curve parameters and negative/NaN weights fail closed.
            Assert.That(new AnchorTierLuckCurve(0d, 3d).IsValid, Is.False);
            Assert.That(new AnchorTierLuckCurve(100d, -1d).IsValid, Is.False);
            Assert.That(double.IsNaN(new AnchorTierLuckCurve(0d, 3d).EvaluateLuckTilt(30d)), Is.True);
            Assert.That(double.IsNaN(curve.ApplyWeight(-1d, 10d, 0, 5, 0.5d, 0d)), Is.True);
            Assert.That(double.IsNaN(curve.ApplyWeight(10d, 10d, 5, 5, 0.5d, 0d)), Is.True);
            Assert.That(curve.EvaluateProbabilities(new[] { 10d, -1d }, new[] { 10d, 1d }, 0.5d, 0d), Is.Empty);
            Assert.That(curve.EvaluateProbabilities(new[] { 10d }, new[] { 10d, 5d }, 0.5d, 0d), Is.Empty);
            Assert.That(double.IsNaN(curve.EvaluateExpectedRank(new[] { 0d, 0d }, new[] { 0d, 0d }, 0.5d, 0d)), Is.True);

            // MaxLuckTilt = 0 cleanly disables luck while preserving progression.
            var noLuckCurve = new AnchorTierLuckCurve(100d, 0d);
            Assert.That(noLuckCurve.IsValid, Is.True);
            Assert.That(noLuckCurve.EvaluateProbabilities(late5, late5, 1d, 500d),
                Is.EqualTo(new[] { 0.50d, 0.27d, 0.15d, 0.055d, 0.025d }).Within(1e-9));
        }

        private sealed class FixedRandom : Random
        {
            public int WeightedDraws { get; private set; }
            public int UniformDraws { get; private set; }

            public override double NextDouble()
            {
                WeightedDraws++;
                return 0.5d;
            }

            public override int Next(int maxValue)
            {
                UniformDraws++;
                return 0;
            }
        }
    }
}
