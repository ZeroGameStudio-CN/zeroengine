using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Playtest.Numerics;

namespace ZeroEngine.Playtest.Tests.Editor
{
    [TestFixture]
    public sealed class PlaytestNumericsTests
    {
        [Test]
        public void PairPlan_FixedSeedIsDeterministic_AndAlternatingOrdersBalanceAbBa()
        {
            var plan1 = PairPlan.Create("exp.crit", "training.dummy", masterSeed: 20261225UL, pairCount: 20, PairOrderPolicy.AlternatingAbBa);
            var plan2 = PairPlan.Create("exp.crit", "training.dummy", masterSeed: 20261225UL, pairCount: 20, PairOrderPolicy.AlternatingAbBa);

            Assert.That(plan1.PlanDigest, Is.EqualTo(plan2.PlanDigest));
            Assert.That(plan1.Entries.Count, Is.EqualTo(20));

            int firstA = 0;
            int firstB = 0;
            for (int i = 0; i < 20; i++)
            {
                Assert.That(plan1.Entries[i].Key, Is.EqualTo(plan2.Entries[i].Key));
                if (plan1.Entries[i].FirstArm == ExperimentArm.ArmA) firstA++;
                else firstB++;
            }
            Assert.That(firstA, Is.EqualTo(10));
            Assert.That(firstB, Is.EqualTo(10));

            // M07: Hardcoded golden determinism vectors on DeterministicRng64(42)
            var rngA = new DeterministicRng64(42UL);
            ulong[] expectedGolden =
            {
                0x15780b2e0c2ec716UL,
                0x6104d9866d113a7eUL,
                0xae17533239e499a1UL,
                0xecb8ad4703b360a1UL
            };
            for (int i = 0; i < expectedGolden.Length; i++)
                Assert.That(rngA.NextUInt64(), Is.EqualTo(expectedGolden[i]), $"Golden RNG vector mismatch at index {i}.");
        }

        [Test]
        public void PairCollector_RejectsMissingDuplicateNonFiniteMismatchAndPreservesFailuresInDenominator()
        {
            var plan = PairPlan.Create("exp.edge", "training.edge", masterSeed: 101UL, pairCount: 7);
            var collector = new PairCollector();
            var metric = new MetricSpec("damage.effective", MetricDirection.HigherIsBetter);

            // Pair 0: valid
            collector.Add(plan.Entries[0].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.Valid, "base", "c1", "win");
            collector.Add(plan.Entries[0].Key, ExperimentArm.ArmB, metric.MetricId, 115.0, SampleStatus.Valid, "cand", "c1", "win");

            // Pair 1: missing Arm B
            collector.Add(plan.Entries[1].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.Valid, "base", "c1", "win");

            // Pair 2: duplicate Arm A
            collector.Add(plan.Entries[2].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.Valid, "base", "c1", "win");
            collector.Add(plan.Entries[2].Key, ExperimentArm.ArmA, metric.MetricId, 101.0, SampleStatus.Valid, "base", "c1", "win");
            collector.Add(plan.Entries[2].Key, ExperimentArm.ArmB, metric.MetricId, 110.0, SampleStatus.Valid, "cand", "c1", "win");

            // Pair 3: Arm B died (must NOT be turned into 0 and must stay in failure rate)
            collector.Add(plan.Entries[3].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.Valid, "base", "c1", "win");
            collector.Add(plan.Entries[3].Key, ExperimentArm.ArmB, metric.MetricId, 0.0, SampleStatus.Died, "cand", "c1", "win");

            // Pair 4: NaN auto-classified as NonFinite
            collector.Add(plan.Entries[4].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.Valid, "base", "c1", "win");
            collector.Add(plan.Entries[4].Key, ExperimentArm.ArmB, metric.MetricId, double.NaN, SampleStatus.Valid, "cand", "c1", "win");

            // Pair 5: Platform mismatch
            collector.Add(plan.Entries[5].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.Valid, "base", "c1", "win");
            collector.Add(plan.Entries[5].Key, ExperimentArm.ArmB, metric.MetricId, 120.0, SampleStatus.Valid, "cand", "c1", "mac");

            // Pair 6: TimedOut
            collector.Add(plan.Entries[6].Key, ExperimentArm.ArmA, metric.MetricId, 100.0, SampleStatus.TimedOut, "base", "c1", "win");
            collector.Add(plan.Entries[6].Key, ExperimentArm.ArmB, metric.MetricId, 120.0, SampleStatus.Valid, "cand", "c1", "win");

            var summary = PairedStats.Summarize(collector, metric, resamplingSeed: 77UL, bootstrapIterations: 300);

            Assert.That(summary.TotalPairs, Is.EqualTo(7));
            Assert.That(summary.ValidPairCount, Is.EqualTo(1));
            Assert.That(summary.ExcludedPairCount, Is.EqualTo(6));
            Assert.That(summary.ExclusionCounts[SampleStatus.MissingArm], Is.EqualTo(1));
            Assert.That(summary.ExclusionCounts[SampleStatus.DuplicateArm], Is.EqualTo(1));
            Assert.That(summary.ExclusionCounts[SampleStatus.Died], Is.EqualTo(1));
            Assert.That(summary.ExclusionCounts[SampleStatus.NonFinite], Is.EqualTo(1));
            Assert.That(summary.ExclusionCounts[SampleStatus.MetadataMismatch], Is.EqualTo(1));
            Assert.That(summary.ExclusionCounts[SampleStatus.TimedOut], Is.EqualTo(1));
            Assert.That(summary.ArmAFailureCount, Is.EqualTo(2)); // Pair 2 DuplicateArm + Pair 6 TimedOut
            Assert.That(summary.ArmADuplicateCount, Is.EqualTo(1));
            Assert.That(summary.ArmATimedOutCount, Is.EqualTo(1));
            Assert.That(summary.ArmBFailureCount, Is.EqualTo(2)); // Pair 3 Died + Pair 4 NonFinite
            Assert.That(summary.ArmBDiedCount, Is.EqualTo(1));
            Assert.That(summary.MedianDelta, Is.EqualTo(15.0).Within(1e-9));
        }

        [Test]
        public void PairedStats_ZeroBaselineSuppressesRelativePct_AndDirectionInversionReordersWorstPairs()
        {
            var plan = PairPlan.Create("exp.dir", "training.time", masterSeed: 55UL, pairCount: 4);

            // Zero baseline -> relative percentage must be suppressed (null)
            var zeroCollector = new PairCollector();
            var zeroMetric = new MetricSpec("proc.count", MetricDirection.HigherIsBetter, minBaselineForRelativePercent: 0.5);
            for (int i = 0; i < 4; i++)
            {
                zeroCollector.Add(plan.Entries[i].Key, ExperimentArm.ArmA, zeroMetric.MetricId, 0.0);
                zeroCollector.Add(plan.Entries[i].Key, ExperimentArm.ArmB, zeroMetric.MetricId, 2.0);
            }
            var zeroSummary = PairedStats.Summarize(zeroCollector, zeroMetric, resamplingSeed: 9UL, bootstrapIterations: 200);
            Assert.That(zeroSummary.IsRelativePercentSuppressed, Is.True);
            Assert.That(zeroSummary.RelativeMedianDeltaPct, Is.Null);

            // LowerIsBetter (clear time): positive B-A means slower (WORSE), negative B-A means faster (BETTER)
            var timeCollector = new PairCollector();
            var timeMetric = new MetricSpec("clear.seconds", MetricDirection.LowerIsBetter);
            double[] deltas = { -3.0, -1.0, +0.5, +4.0 };
            for (int i = 0; i < 4; i++)
            {
                timeCollector.Add(plan.Entries[i].Key, ExperimentArm.ArmA, timeMetric.MetricId, 10.0);
                timeCollector.Add(plan.Entries[i].Key, ExperimentArm.ArmB, timeMetric.MetricId, 10.0 + deltas[i]);
            }
            var timeSummary = PairedStats.Summarize(timeCollector, timeMetric, resamplingSeed: 9UL, bootstrapIterations: 200, worstCount: 2);
            Assert.That(timeSummary.WorstPairKeys[0], Is.EqualTo(plan.Entries[3].Key)); // +4.0s is worst
            Assert.That(timeSummary.BestPairKeys[0], Is.EqualTo(plan.Entries[0].Key));  // -3.0s is best
        }

        [Test]
        public void NoiseCheck_InteractionDelta_And_PressureBaseline_WorkDeterministically()
        {
            var plan = PairPlan.Create("exp.aa", "training.aa", masterSeed: 888UL, pairCount: 20);
            var aaCollector = new PairCollector();
            var dpsMetric = new MetricSpec("dps.effective", MetricDirection.HigherIsBetter);
            var rng = new DeterministicRng64(999UL);

            for (int i = 0; i < 20; i++)
            {
                double baseVal = 100.0 + (rng.NextUnitDouble() - 0.5) * 4.0;
                double armBVal = baseVal + (rng.NextUnitDouble() - 0.5) * 1.5;
                aaCollector.Add(plan.Entries[i].Key, ExperimentArm.ArmA, dpsMetric.MetricId, baseVal);
                aaCollector.Add(plan.Entries[i].Key, ExperimentArm.ArmB, dpsMetric.MetricId, armBVal);
            }

            var aaSummary = PairedStats.Summarize(aaCollector, dpsMetric, resamplingSeed: 123UL, bootstrapIterations: 500);
            var noise = PairedStats.EvaluateNoiseCheck(aaSummary, maxRelativeDriftPct: 5.0);
            Assert.That(noise.Passed, Is.True);

            // 4-arm interaction synergy: Y(AB) - Y(A) - Y(B) + Y(0) = +35 per seed
            var y0 = new Dictionary<ulong, double>();
            var yA = new Dictionary<ulong, double>();
            var yB = new Dictionary<ulong, double>();
            var yAB = new Dictionary<ulong, double>();
            for (ulong s = 1; s <= 12; s++)
            {
                y0[s] = 100.0 + s;
                yA[s] = 115.0 + s;
                yB[s] = 120.0 + s;
                yAB[s] = 170.0 + s; // +15 +20 +35 synergy
            }
            var inter = PairedStats.ComputeInteractionDelta(y0, yA, yB, yAB, resamplingSeed: 456UL, bootstrapIterations: 400);
            Assert.That(inter.MatchedSeedCount, Is.EqualTo(12));
            Assert.That(inter.MedianInteractionDelta, Is.EqualTo(35.0).Within(1e-6));
            Assert.That(inter.IsSignificantPositiveSynergy, Is.True);

            // Offline pressure baseline scan around 1.30x reference
            var flow = PressureBaseline.Evaluate(new EncounterPressureSample
            {
                EncounterId = "Room_3",
                TierLabel = "Standing",
                EffectivePlayerDps = 100.0,
                EncounterRequiredDps = 130.0
            });
            Assert.That(flow.Band, Is.EqualTo(PressureBand.FlowBand));
            Assert.That(flow.DeltaFromReferencePct, Is.EqualTo(0.0).Within(1e-6));

            var wall = PressureBaseline.Evaluate(new EncounterPressureSample
            {
                EncounterId = "Room_9",
                TierLabel = "Standing",
                EffectivePlayerDps = 100.0,
                EncounterRequiredDps = 210.0
            });
            Assert.That(wall.Band, Is.EqualTo(PressureBand.Wall));
        }

        [Test]
        public void NoiseCheck_PlanReconciliation_DuplicateOrderIndependence_AndSingleClusterGuards()
        {
            // I20: Zero-baseline A/A without maxAbsoluteDrift is INCONCLUSIVE (never PASS as "2%");
            // systematic bias (100 -> 102, CI=[2,2]) fails requireCiCrossesZero even when |drift|=2% <= 5%.
            var plan4 = PairPlan.Create("exp.bias", "t", masterSeed: 777UL, pairCount: 6);
            var zeroCol = new PairCollector();
            var m = new MetricSpec("m", MetricDirection.HigherIsBetter, minBaselineForRelativePercent: 0.5);
            var biasCol = new PairCollector();
            for (int i = 0; i < 6; i++)
            {
                zeroCol.Add(plan4.Entries[i].Key, ExperimentArm.ArmA, "m", 0.0);
                zeroCol.Add(plan4.Entries[i].Key, ExperimentArm.ArmB, "m", 2.0);
                biasCol.Add(plan4.Entries[i].Key, ExperimentArm.ArmA, "m", 100.0);
                biasCol.Add(plan4.Entries[i].Key, ExperimentArm.ArmB, "m", 102.0);
            }
            var zeroNoise = PairedStats.EvaluateNoiseCheck(PairedStats.Summarize(plan4, zeroCol, m, 11UL, 200), maxRelativeDriftPct: 5.0);
            Assert.That(zeroNoise.Passed, Is.False);
            Assert.That(zeroNoise.IsInconclusive, Is.True);

            var biasNoise = PairedStats.EvaluateNoiseCheck(PairedStats.Summarize(plan4, biasCol, m, 11UL, 200), maxRelativeDriftPct: 5.0);
            Assert.That(biasNoise.DriftWithinThreshold, Is.True);
            Assert.That(biasNoise.CiCrossesZero, Is.False);
            Assert.That(biasNoise.Passed, Is.False);

            // I21: Duplicate arrival order MUST NOT change failure rates; plan reconciliation tracks completely missing pairs.
            var col1 = new PairCollector();
            var col2 = new PairCollector();
            // Pair 0 completely missing; Pair 1 valid; Pair 2 B duplicate (Valid then Died vs Died then Valid)
            col1.Add(plan4.Entries[1].Key, ExperimentArm.ArmA, "m", 10);
            col1.Add(plan4.Entries[1].Key, ExperimentArm.ArmB, "m", 12);
            col1.Add(plan4.Entries[2].Key, ExperimentArm.ArmA, "m", 10);
            col1.Add(plan4.Entries[2].Key, ExperimentArm.ArmB, "m", 12, SampleStatus.Valid);
            col1.Add(plan4.Entries[2].Key, ExperimentArm.ArmB, "m", 0, SampleStatus.Died);

            col2.Add(plan4.Entries[1].Key, ExperimentArm.ArmA, "m", 10);
            col2.Add(plan4.Entries[1].Key, ExperimentArm.ArmB, "m", 12);
            col2.Add(plan4.Entries[2].Key, ExperimentArm.ArmA, "m", 10);
            col2.Add(plan4.Entries[2].Key, ExperimentArm.ArmB, "m", 0, SampleStatus.Died);
            col2.Add(plan4.Entries[2].Key, ExperimentArm.ArmB, "m", 12, SampleStatus.Valid);

            var s1 = PairedStats.Summarize(plan4, col1, m, 22UL, 200);
            var s2 = PairedStats.Summarize(plan4, col2, m, 22UL, 200);
            Assert.That(s1.PlannedPairCount, Is.EqualTo(6));
            Assert.That(s1.ObservedPairCount, Is.EqualTo(2));
            Assert.That(s1.ArmBFailureRate, Is.EqualTo(s2.ArmBFailureRate).Within(1e-9));
            Assert.That(s1.ArmBDuplicateCount, Is.EqualTo(1));
            Assert.That(s2.ArmBDuplicateCount, Is.EqualTo(1));

            // M04: PairKey CompareTo distinguishes ExperimentVersion; single-seed 4-arm interaction is NOT significant.
            var k1 = new PairKey("e", "v1", "s", "1", "b", "st", 10UL, 0);
            var k2 = new PairKey("e", "v2", "s", "1", "b", "st", 10UL, 0);
            Assert.That(k1.Equals(k2), Is.False);
            Assert.That(k1.CompareTo(k2), Is.Not.EqualTo(0));

            var oneSeed = PairedStats.ComputeInteractionDelta(
                new Dictionary<ulong, double> { [1UL] = 10 },
                new Dictionary<ulong, double> { [1UL] = 12 },
                new Dictionary<ulong, double> { [1UL] = 13 },
                new Dictionary<ulong, double> { [1UL] = 20 },
                resamplingSeed: 33UL, bootstrapIterations: 200);
            Assert.That(oneSeed.InsufficientClusters, Is.True);
            Assert.That(oneSeed.IsSignificantPositiveSynergy, Is.False);

            // F16: Original 2-parameter method-group and reflection binary compatibility for EvaluateNoiseCheck
            System.Func<PairedSummary, double?, NoiseCheckResult> legacyDelegate = PairedStats.EvaluateNoiseCheck;
            Assert.That(legacyDelegate(s1, 5.0), Is.Not.Null);
            Assert.That(typeof(PairedStats).GetMethod(
                nameof(PairedStats.EvaluateNoiseCheck),
                new[] { typeof(PairedSummary), typeof(double?) }), Is.Not.Null);

            // F19: Explicit SampleStatus.MissingArm and SampleStatus.Contaminated are accounted separately!
            var statusCol = new PairCollector();
            statusCol.Add(plan4.Entries[0].Key, ExperimentArm.ArmA, "m", 0, SampleStatus.MissingArm);
            statusCol.Add(plan4.Entries[0].Key, ExperimentArm.ArmB, "m", 0, SampleStatus.Contaminated);
            var statusSum = PairedStats.Summarize(plan4, statusCol, m, 44UL, 200);
            Assert.That(statusSum.ArmAMissingCount, Is.EqualTo(6));
            Assert.That(statusSum.ArmBContaminatedCount, Is.EqualTo(1));
            Assert.That(statusSum.ArmBMissingCount, Is.EqualTo(5));

            // R3-M03: Legacy un-planned Summarize(collector, ...) keeps failure rates strictly in [0, 1]
            // and treats missing null arms identically to explicit SampleStatus.MissingArm!
            var partialNullCol = new PairCollector();
            var partialExplicitCol = new PairCollector();
            partialNullCol.Add(plan4.Entries[0].Key, ExperimentArm.ArmA, "m", 10);
            partialNullCol.Add(plan4.Entries[0].Key, ExperimentArm.ArmB, "m", 12);
            partialNullCol.Add(plan4.Entries[1].Key, ExperimentArm.ArmA, "m", 10);
            partialNullCol.Add(plan4.Entries[2].Key, ExperimentArm.ArmA, "m", 10);

            partialExplicitCol.Add(plan4.Entries[0].Key, ExperimentArm.ArmA, "m", 10);
            partialExplicitCol.Add(plan4.Entries[0].Key, ExperimentArm.ArmB, "m", 12);
            partialExplicitCol.Add(plan4.Entries[1].Key, ExperimentArm.ArmA, "m", 10);
            partialExplicitCol.Add(plan4.Entries[1].Key, ExperimentArm.ArmB, "m", 0, SampleStatus.MissingArm);
            partialExplicitCol.Add(plan4.Entries[2].Key, ExperimentArm.ArmA, "m", 10);
            partialExplicitCol.Add(plan4.Entries[2].Key, ExperimentArm.ArmB, "m", 0, SampleStatus.MissingArm);

            var sumNull = PairedStats.Summarize(partialNullCol, m, 55UL, 200);
            var sumExplicit = PairedStats.Summarize(partialExplicitCol, m, 55UL, 200);
            Assert.That(sumNull.ArmBMissingCount, Is.EqualTo(2));
            Assert.That(sumNull.ArmBFailureRate, Is.EqualTo(2.0 / 3.0).Within(1e-9), "Unplanned failure rate must stay in [0, 1] (never 200%).");
            Assert.That(sumExplicit.ArmBFailureRate, Is.EqualTo(sumNull.ArmBFailureRate).Within(1e-9));

            var allMissingB = new PairCollector();
            for (int i = 0; i < 3; i++)
                allMissingB.Add(plan4.Entries[i].Key, ExperimentArm.ArmA, "m", 10);
            var sumAllMissingB = PairedStats.Summarize(allMissingB, m, 56UL, 200);
            Assert.That(sumAllMissingB.ArmBFailureRate, Is.EqualTo(1.0).Within(1e-9));
        }
    }
}
