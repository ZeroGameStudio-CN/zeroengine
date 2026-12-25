using NUnit.Framework;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class FeedbackFlashFatigueTests
    {
        [Test]
        public void RapidConsecutiveHitsAt133ms_PreserveFirstPeakThenDampenStrobeAndRecover()
        {
            var fatigue = new FeedbackFlashFatigue<int>();

            float g1 = fatigue.Evaluate(1, priority: 3, nowSeconds: 0.000, out var t1);
            Assert.That(g1, Is.EqualTo(1f).Within(1e-5f));
            fatigue.Commit(1, in t1);

            float g2 = fatigue.Evaluate(1, priority: 3, nowSeconds: 0.133, out var t2);
            Assert.That(g2, Is.LessThan(0.90f).And.GreaterThan(0.65f));
            fatigue.Commit(1, in t2);

            float g3 = fatigue.Evaluate(1, priority: 3, nowSeconds: 0.266, out var t3);
            Assert.That(g3, Is.LessThan(g2));
            fatigue.Commit(1, in t3);

            float g4 = fatigue.Evaluate(1, priority: 3, nowSeconds: 0.399, out var t4);
            Assert.That(g4, Is.LessThanOrEqualTo(0.68f).And.GreaterThanOrEqualTo(fatigue.Policy.MinGain));
            fatigue.Commit(1, in t4);

            // Different target stays completely independent
            float otherGain = fatigue.Evaluate(2, priority: 3, nowSeconds: 0.399, out _);
            Assert.That(otherGain, Is.EqualTo(1f).Within(1e-5f));

            // Alternating lower -> higher priority inside the same burst cannot bypass damping
            fatigue.Evaluate(1, priority: 1, nowSeconds: 0.532, out var tNorm);
            fatigue.Commit(1, in tNorm);
            float gAltCrit = fatigue.Evaluate(1, priority: 3, nowSeconds: 0.665, out var tAlt);
            Assert.That(gAltCrit, Is.LessThanOrEqualTo(0.68f));
            fatigue.Commit(1, in tAlt);

            // Full quiet recovery restores 1.0 gain
            float gRecovered = fatigue.Evaluate(1, priority: 3, nowSeconds: 1.500, out _);
            Assert.That(gRecovered, Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void StrictFirstPriorityUpgradePreservesFullPeak_AndUncommittedEvaluationDoesNotPollute()
        {
            var fatigue = new FeedbackFlashFatigue<int>();

            float gNorm = fatigue.Evaluate(7, priority: 1, nowSeconds: 0.0, out var tNorm);
            Assert.That(gNorm, Is.EqualTo(1f));
            fatigue.Commit(7, in tNorm);

            // Uncommitted probe leaves state untouched
            float gUncommitted = fatigue.Evaluate(7, priority: 3, nowSeconds: 0.05, out _);
            Assert.That(gUncommitted, Is.EqualTo(1f));

            // Committed first upgrade preserves 1.0 peak and lifts MaxRecentPriority
            float gUpgrade = fatigue.Evaluate(7, priority: 3, nowSeconds: 0.06, out var tUp);
            Assert.That(gUpgrade, Is.EqualTo(1f));
            fatigue.Commit(7, in tUp);

            // Second hit at same upgraded priority is attenuated
            float gSecondCrit = fatigue.Evaluate(7, priority: 3, nowSeconds: 0.19, out _);
            Assert.That(gSecondCrit, Is.LessThan(0.75f));

            // Clear resets pooled target immediately
            fatigue.Clear(7);
            float gReused = fatigue.Evaluate(7, priority: 3, nowSeconds: 0.20, out _);
            Assert.That(gReused, Is.EqualTo(1f));
        }

        [Test]
        public void BoundedCapacityPrunesExpiredAndDeadKeysWithoutUnboundedGrowth()
        {
            int deadKey = 1;
            var policy = new FeedbackFlashFatiguePolicy(0.52f, 0.55f, 1.60f, capacity: 4);
            var fatigue = new FeedbackFlashFatigue<int>(policy, isAlive: key => key != deadKey);

            for (int i = 1; i <= 4; i++)
            {
                fatigue.Evaluate(i, 1, 0.0, out var t);
                fatigue.Commit(i, in t);
            }
            Assert.That(fatigue.TrackedCount, Is.EqualTo(4));

            // Inserting 5th key prunes deadKey (1) instead of wiping live keys
            fatigue.Evaluate(5, 1, 0.05, out var t5);
            fatigue.Commit(5, in t5);
            Assert.That(fatigue.TrackedCount, Is.LessThanOrEqualTo(4));
            Assert.That(fatigue.Evaluate(2, 1, 0.06, out _), Is.LessThan(1f));
        }

        [Test]
        public void FullCapacityLiveOverflow_EvictsWeakestOrOldestSingleEntryWithoutClearingActiveBurst()
        {
            var policy = new FeedbackFlashFatiguePolicy(0.52f, 0.55f, 1.60f, capacity: 4);
            var fatigue = new FeedbackFlashFatigue<int>(policy);

            // Target 100 receives two rapid crits (high fatigue = 0.90+, recent hit at t=0.10)
            float g1 = fatigue.Evaluate(100, 3, 0.00, out var t1);
            fatigue.Commit(100, in t1);
            float g2 = fatigue.Evaluate(100, 3, 0.10, out var t2);
            fatigue.Commit(100, in t2);
            Assert.That(g1, Is.EqualTo(1f));
            Assert.That(g2, Is.LessThan(0.85f));

            // Fill remaining capacity with 3 other live targets (target 201 is oldest/lowest fatigue)
            for (int i = 0; i < 3; i++)
            {
                fatigue.Evaluate(201 + i, 3, 0.02 + i * 0.03, out var tk);
                fatigue.Commit(201 + i, in tk);
            }
            Assert.That(fatigue.TrackedCount, Is.EqualTo(4));

            // Overflow with a 5th live target at t=0.11: must evict only weakest/oldest (201), NOT clear target 100!
            fatigue.Evaluate(300, 3, 0.11, out var tOverflow);
            fatigue.Commit(300, in tOverflow);
            Assert.That(fatigue.TrackedCount, Is.EqualTo(4));

            float g3 = fatigue.Evaluate(100, 3, 0.20, out _);
            Assert.That(g3, Is.LessThan(g2), "High-fatigue burst target must retain damping after live capacity overflow.");
        }

        [Test]
        public void DefaultZeroInitializedPolicy_IsRejectedByConstructor()
        {
            Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                new FeedbackFlashFatigue<int>(default(FeedbackFlashFatiguePolicy)));
        }
    }
}
