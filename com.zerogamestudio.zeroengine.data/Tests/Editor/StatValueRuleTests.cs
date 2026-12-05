using System;
using NUnit.Framework;
using ZeroEngine.StatSystem;
using ZeroEngine.StatSystem.Core;

namespace ZeroEngine.Data.Tests
{
    public sealed class StatValueRuleTests
    {
        [Test]
        public void NestedHandoffToTheSameTargetKeepsItsPendingClamp()
        {
            var source = new StatValueRules(() => new StatMaximumRule(_ => new StatMaximumProjection(100, -1)),
                () => { }, _ => { });
            var a = new CurrentStat(10);
            var b = new CurrentStat(10);
            var options = new StatMaximumTransferOptions(StatTransferDirection.Decrease);
            using var first = source.RedirectGainTo(a.GetValueRules(), true, 1, StatCurrentGainFilter.AllWrites, options);
            using var second = source.RedirectGainTo(b.GetValueRules(), true, 1, StatCurrentGainFilter.AllWrites, options);
            using var third = source.RedirectGainTo(b.GetValueRules(), true, 1, StatCurrentGainFilter.AllWrites, options);
            a.OnValueChange += (_, _) => second.Dispose();

            first.Dispose();
            Assert.That((b.MaxValue, b.CurrentValue), Is.EqualTo((9f, 9f)));
        }

        private struct RemovingAdapter : IStatModifierAdapter<StatModifier, object>
        {
            internal System.Collections.Generic.List<StatModifier> Modifiers;
            public ModifierKind Kind(StatModifier modifier) => ModifierKind.Flat;
            public float Value(StatModifier modifier)
            {
                Modifiers.Remove(modifier);
                return 1f;
            }
            public int Order(StatModifier modifier) => 0;
            public int TypeId(StatModifier modifier) => 0;
            public object Source(StatModifier modifier) => null;
            public bool Matches(StatModifier candidate, StatModifier request, object source) => false;
        }

        [Test]
        public void GroupedNativeEvaluationReadsTheSampledItemAfterItsValueRemovesIt()
        {
            var modifiers = new System.Collections.Generic.List<StatModifier> { new StatModifier(0, StatModType.Flat) };
            float value = StatKernel<StatModifier, object, RemovingAdapter>.EvaluateGrouped(0, modifiers, 0, 100,
                new RemovingAdapter { Modifiers = modifiers });
            Assert.That(modifiers, Is.Empty);
            Assert.That(value, Is.EqualTo(1));
        }

        [Test]
        public void RecipientBaseSurvivesCancellationAcrossThreeScales()
        {
            const double large = 1.329227995784916e36;
            const double medium = 1152921504606846976d;
            StatValueRules Source(double amount) => new StatValueRules(
                () => new StatMaximumRule(_ => new StatMaximumProjection(100, amount)), () => { }, _ => { });
            var recipient = new CurrentStat(1);
            var target = recipient.GetValueRules();
            var both = new StatMaximumTransferOptions(StatTransferDirection.Both);
            using var high = Source(large).RedirectGainTo(target, true, 1, StatCurrentGainFilter.AllWrites, both);
            using var subtractMedium = Source(-medium).RedirectGainTo(target, true, 1, StatCurrentGainFilter.AllWrites, both);
            using var subtractHigh = Source(-large).RedirectGainTo(target, true, 1, StatCurrentGainFilter.AllWrites, both);
            using var addMedium = Source(medium).RedirectGainTo(target, true, 1, StatCurrentGainFilter.AllWrites, both);
            Assert.That(recipient.MaxValue, Is.EqualTo(1));
        }

        [Test]
        public void IgnoredNativeKindSeparatesAdditiveOperationsRegardlessOfItsPayload()
        {
            var percent = new StatModifier(0.5f, StatModType.PercentAdd);
            var separator = new StatModifier(1, (StatModType)999);
            var baseline = new StatModifierBaseline<StatModifier>(Array.Empty<StatModifier>());
            StatModifierOperand Sample(StatModifier mod) => new(
                mod.ModType == StatModType.PercentAdd ? ModifierKind.AdditivePercent : ModifierKind.Unknown, mod.Value);
            float Evaluate(System.Collections.Generic.IReadOnlyList<StatModifierOperand> chain) =>
                StatModifierOperand.EvaluateOrdered(100, chain, false, false);
            var projection = baseline.Project(new[] {percent, separator, percent}, default, Sample, Evaluate, Evaluate);
            Assert.That(projection.Transfer, Is.EqualTo(125));
        }

        [Test]
        public void OffDirectionFlatDoesNotSplitTheTransferredAdditiveGroup()
        {
            var baseline = new StatModifierBaseline<StatModifier>(Array.Empty<StatModifier>());
            var first = new StatModifier(1, StatModType.PercentAdd);
            var second = new StatModifier(1, StatModType.PercentAdd);
            var reduction = new StatModifier(-1, StatModType.Flat);
            StatModifierOperand Sample(StatModifier mod) => new(
                mod.ModType == StatModType.Flat ? ModifierKind.Flat : ModifierKind.AdditivePercent, mod.Value);
            float Evaluate(System.Collections.Generic.IReadOnlyList<StatModifierOperand> chain) =>
                StatModifierOperand.EvaluateOrdered(100, chain, false, false);
            var before = baseline.Project(new[] {first, second}, default, Sample, Evaluate, Evaluate);
            var after = baseline.Project(new[] {first, reduction, second}, default, Sample, Evaluate, Evaluate);
            Assert.That(before.Transfer, Is.EqualTo(200));
            Assert.That(after.Transfer, Is.EqualTo(200));
            Assert.That(after.RetainedMaximum, Is.EqualTo(99));
        }

        [Test]
        public void TransferredFlatDoesNotBreakTheSourcesExistingAdditiveGroup()
        {
            var first = new StatModifier(1, StatModType.PercentAdd);
            var second = new StatModifier(1, StatModType.PercentAdd);
            var baseline = new StatModifierBaseline<StatModifier>(new[] {first, second});
            var added = new StatModifier(2, StatModType.Flat);
            StatModifierOperand Sample(StatModifier mod) => new(
                mod.ModType == StatModType.Flat ? ModifierKind.Flat : ModifierKind.AdditivePercent, mod.Value);
            float Evaluate(System.Collections.Generic.IReadOnlyList<StatModifierOperand> chain) =>
                StatModifierOperand.EvaluateOrdered(100, chain, false, false);
            var projection = baseline.Project(new[] {first, added, second}, default, Sample, Evaluate, Evaluate);
            Assert.That(projection.RetainedMaximum, Is.EqualTo(300));
            Assert.That(projection.Transfer, Is.EqualTo(104));
        }

        [Test]
        public void ReentrantWithdrawalPublishesTheSuccessorBeforeNestedWrites()
        {
            var source = new CurrentStat(100);
            var firstTarget = new CurrentStat(50);
            var secondTarget = new CurrentStat(50);
            var finalTarget = new CurrentStat(50);
            var rules = source.GetValueRules();
            using var first = rules.RedirectGainTo(firstTarget.GetValueRules(), true, 1);
            using var second = rules.RedirectGainTo(secondTarget.GetValueRules(), true, 1);
            using var final = rules.RedirectGainTo(finalTarget.GetValueRules(), true, 1);
            source.AddModifier(new StatModifier(20, StatModType.Flat));
            firstTarget.OnValueChange += (_, _) =>
            {
                second.Dispose();
                finalTarget.IncreaseCurrent(20);
            };

            first.Dispose();
            Assert.That((secondTarget.MaxValue, finalTarget.MaxValue, finalTarget.CurrentValue), Is.EqualTo((50f, 70f, 70f)));
        }

        [Test]
        public void AListChangeDuringSamplingRemakesTheProjection()
        {
            var installed = new System.Collections.Generic.List<StatModifier> { new StatModifier(5, StatModType.Flat) };
            var target = new CurrentStat(50);
            StatValueRules source = null;
            float Evaluate(System.Collections.Generic.IReadOnlyList<StatModifierOperand> chain) =>
                StatModifierOperand.EvaluateOrdered(100, chain, false, false);
            source = new StatValueRules(() =>
            {
                var baseline = new StatModifierBaseline<StatModifier>(installed);
                return new StatMaximumRule(options => baseline.Project(installed, options, item =>
                {
                    if (installed.Count == 1)
                    {
                        installed.Add(new StatModifier(20, StatModType.Flat));
                        source.ModifiersChanged();
                    }
                    return new StatModifierOperand(ModifierKind.Flat, item.Value);
                }, Evaluate, Evaluate));
            }, () => { }, _ => { });

            using var grant = source.RedirectGainTo(target.GetValueRules(), true, 1);
            Assert.That((source.EffectiveMaximum(125), target.MaxValue), Is.EqualTo((105f, 70f)));
        }

        [Test]
        public void SeparateMaximumSourcesCancelWithoutDiscardingASmallGrant()
        {
            const double large = 1152921504606846976d;
            StatValueRules Source(double amount) =>
                new StatValueRules(() => new StatMaximumRule(_ => new StatMaximumProjection(100, amount)), () => { }, _ => { });
            var target = new CurrentStat(0f);
            using var first = Source(large).RedirectGainTo(target.GetValueRules(), true, 1);
            using var small = Source(1).RedirectGainTo(target.GetValueRules(), true, 1);
            using var last = Source(-large).RedirectGainTo(target.GetValueRules(), true, 1,
                StatCurrentGainFilter.AllWrites, new StatMaximumTransferOptions(StatTransferDirection.Decrease));
            Assert.That(target.MaxValue, Is.EqualTo(1f));
        }

        private struct CountingAdapter : IStatModifierAdapter<StatModifier, object>
        {
            private int reads;
            public ModifierKind Kind(StatModifier modifier) => ModifierKind.Flat;
            public float Value(StatModifier modifier) => ++reads;
            public int Order(StatModifier modifier) => 0;
            public int TypeId(StatModifier modifier) => 0;
            public object Source(StatModifier modifier) => null;
            public bool Matches(StatModifier candidate, StatModifier request, object source) => false;
        }

        [Test]
        public void NativeEvaluationPreservesTheStateOfAStructAdapterBetweenSamples()
        {
            var modifiers = new[] { new StatModifier(0, StatModType.Flat), new StatModifier(0, StatModType.Flat) };
            Assert.That(StatKernel<StatModifier, object, CountingAdapter>.EvaluateOrdered(0, modifiers, false, false),
                Is.EqualTo(3));
            Assert.That(StatKernel<StatModifier, object, CountingAdapter>.EvaluateGrouped(0, modifiers, 0, 100),
                Is.EqualTo(3));
        }

        [Test]
        public void MaximumOwnerCanReleaseItselfInsidePromotion()
        {
            var previousTarget = new CurrentStat(50f);
            var nextTarget = new CurrentStat(50f);
            IDisposable second = null;
            int captures = 0;
            var source = new StatValueRules(() =>
            {
                bool nextOwner = ++captures == 2;
                return new StatMaximumRule(_ =>
                {
                    if (nextOwner) second.Dispose();
                    return new StatMaximumProjection(100, 20);
                });
            }, () => { }, _ => { });

            using var first = source.RedirectGainTo(previousTarget.GetValueRules(), true, 1);
            using (second = source.RedirectGainTo(nextTarget.GetValueRules(), true, 1))
            {
                Assert.That(previousTarget.MaxValue, Is.EqualTo(70));
                first.Dispose();
                Assert.That(source.HasMaximumRedirect, Is.False);
                Assert.That((previousTarget.MaxValue, nextTarget.MaxValue), Is.EqualTo((50f, 50f)));
            }
        }

        [Test]
        public void ReentrantModifierMutationDoesNotPublishTheEarlierProjection()
        {
            var target = new CurrentStat(50f);
            StatValueRules source = null;
            float modifier = 20;
            source = new StatValueRules(() => new StatMaximumRule(_ =>
            {
                float earlier = modifier;
                if (modifier == 20)
                {
                    modifier = 30;
                    source.ModifiersChanged();
                }
                return new StatMaximumProjection(100, earlier);
            }), () => { }, _ => { });
            var seen = new System.Collections.Generic.List<float>();
            target.OnValueChange += (_, maximum) => seen.Add(maximum);

            using var route = source.RedirectGainTo(target.GetValueRules(), true, 1);
            Assert.That(target.MaxValue, Is.EqualTo(80));
            Assert.That(seen, Is.EqualTo(new[] {80f}));
        }

        [Test]
        public void WaitingMaximumOwnerKeepsItsOwnAcquisitionBoundary()
        {
            var source = new CurrentStat(100f);
            var target = new CurrentStat(50f);
            var successor = new CurrentStat(50f);
            using var first = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1);
            source.AddModifier(new StatModifier(20, StatModType.Flat));
            using var second = source.GetValueRules().RedirectGainTo(successor.GetValueRules(), true, 1);
            source.AddModifier(new StatModifier(10, StatModType.Flat));
            first.Dispose();
            Assert.That((source.MaxValue, target.MaxValue, successor.MaxValue),
                Is.EqualTo((120f, 50f, 60f)));
        }

        [Test]
        public void RemovingTheFirstRepeatedOccurrenceDoesNotExemptTheLaterCopy()
        {
            var source = new CurrentStat(100);
            var target = new CurrentStat(50);
            var modifier = new StatModifier(20f, StatModType.Flat);
            source.AddModifier(modifier);
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1);
            source.AddModifier(modifier);
            Assert.That((source.MaxValue, target.MaxValue), Is.EqualTo((120f, 70f)));
            Assert.That(source.RemoveModifier(modifier), Is.True);
            Assert.That((source.MaxValue, target.MaxValue), Is.EqualTo((100f, 70f)));
        }

        [Test]
        public void OrderedProjectionPreservesNeutralGroupSeparators()
        {
            var installed = new[]
            {
                new StatModifier(1, StatModType.PercentAdd),
                new StatModifier(0, StatModType.Flat),
                new StatModifier(1, StatModType.PercentAdd)
            };
            var baseline = new StatModifierBaseline<StatModifier>(Array.Empty<StatModifier>());
            StatModifierOperand Sample(StatModifier mod) => new(
                mod.ModType == StatModType.Flat ? ModifierKind.Flat : ModifierKind.AdditivePercent, mod.Value);
            float Evaluate(System.Collections.Generic.IReadOnlyList<StatModifierOperand> chain) =>
                StatModifierOperand.EvaluateOrdered(100, chain, false, false);
            var projected = baseline.Project(installed, new StatMaximumTransferOptions(StatTransferDirection.Both),
                Sample, Evaluate, Evaluate);
            Assert.That(projected.RetainedMaximum, Is.EqualTo(100f));
            Assert.That(projected.Transfer, Is.EqualTo(300d));
        }

        [Test]
        public void ExemptLiveModifierIsSampledOnceAndNeverProducesAPhantomTransfer()
        {
            var installed = new[] { new StatModifier(20, StatModType.Flat) };
            var baseline = new StatModifierBaseline<StatModifier>(installed);
            int reads = 0;
            StatModifierOperand Sample(StatModifier _) => new(ModifierKind.Flat, ++reads == 1 ? 20 : 10);
            float Evaluate(System.Collections.Generic.IReadOnlyList<StatModifierOperand> chain) =>
                StatModifierOperand.EvaluateOrdered(100, chain, false, false);
            var projection = baseline.Project(installed, default, Sample, Evaluate, Evaluate);
            Assert.That(reads, Is.EqualTo(1));
            Assert.That(projection.RetainedMaximum, Is.EqualTo(120f));
            Assert.That(projection.Transfer, Is.Zero);
        }

        [TestCase(100000000f, 1e-8f)]
        [TestCase(1152921504606846976f, 8.67361737988403547e-19f)]
        public void SignedMaximumCancellationKeepsSubFloatPrecisionUntilAddingTheTarget(float baseMaximum, float factor)
        {
            var source = new CurrentStat(baseMaximum);
            var target = new CurrentStat(baseMaximum);
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1,
                StatCurrentGainFilter.AllWrites, new StatMaximumTransferOptions(StatTransferDirection.Decrease));
            source.AddModifier(new StatModifier(factor, StatModType.PercentMult));
            Assert.That((source.MaxValue, target.MaxValue), Is.EqualTo((baseMaximum, 1f)));
        }

        [Test]
        public void LegacyMaximumWithNoTransferContinuesToUseTheLiveRawValue()
        {
            float currentMaximum = 100;
            var source = new StatValueRules(() => currentMaximum, () => () => currentMaximum, () => { }, _ => { });
            var target = new CurrentStat(50);
            using var route = source.RedirectGainTo(target.GetValueRules(), true, 1);
            currentMaximum = 90;
            Assert.That(source.EffectiveMaximum(currentMaximum), Is.EqualTo(90));
            Assert.That(target.MaxValue, Is.EqualTo(50));
        }

        [Test]
        public void MaximumRoute_UsesCurrentBoundsForBothSidesOfTheComparison()
        {
            var health = new CurrentStat(100);
            var energy = new CurrentStat(50);
            health.AddModifier(new StatModifier(20, StatModType.Flat));
            Assert.That(health.MaxValue, Is.EqualTo(120));
            ((Stat)health).MaxValue = 110;
            using var route = health.GetValueRules().RedirectGainTo(energy.GetValueRules(), true, 1);
            Assert.That((health.MaxValue, energy.MaxValue), Is.EqualTo((110f, 50f)));
        }

        [Test]
        public void ExistingMaximumTransferRefreshesSourceWhenGrantIsClippedToZero()
        {
            var source = new CurrentStat(100, 100);
            var target = new CurrentStat(50, 20);
            ((Stat)source).MaxValue = 100f;
            source.AddModifier(new StatModifier(50, StatModType.Flat));
            source.AddModifier(new StatModifier(-50, StatModType.Flat));
            Assert.That((source.CurrentValue, source.MaxValue), Is.EqualTo((100f, 100f)));

            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1f,
                StatCurrentGainFilter.AllWrites, new StatMaximumTransferOptions(StatTransferDirection.Increase, true));
            Assert.That((source.CurrentValue, source.MaxValue, target.MaxValue), Is.EqualTo((50f, 50f, 50f)));
        }

        [Test]
        public void MaximumRoute_PublishesBothTargetsBeforeRunningEitherCallback()
        {
            var health = new CurrentStat(100);
            var first = new CurrentStat(50);
            var second = new CurrentStat(50);
            using var original = health.GetValueRules().RedirectGainTo(first.GetValueRules(), true, 1);
            using var next = health.GetValueRules().RedirectGainTo(second.GetValueRules(), true, 1);
            health.AddModifier(new StatModifier(20, StatModType.Flat));
            first.OnValueChange += (_, _) => second.IncreaseCurrent(20);
            original.Dispose();
            Assert.That((first.MaxValue, second.MaxValue, second.CurrentValue), Is.EqualTo((50f, 70f, 70f)));
        }

        [Test]
        public void PinsAndCurrentRedirects_RespectDepletionAndUnclippedGain()
        {
            var stats = new Stats();
            var hp = new CurrentStat(100, 80);
            var energy = new CurrentStat(60, 12);
            stats.SetStat(new StatId("test.hp"), hp);
            stats.SetStat(new StatId("test.energy"), energy);
            int zero = 0;
            hp.OnCurrentValueZero += () => zero++;
            using var pin = stats.LockCurrent("test.hp", 1, true);
            using var redirect = stats.RedirectGain("test.hp", "test.energy", false, 2);
            using var reverse = stats.RedirectGain("test.energy", "test.hp", false, 1);
            Assert.That(hp.CurrentValue, Is.EqualTo(1));
            hp.InitCurrent(120f, 120f);
            Assert.That((hp.CurrentValue, energy.CurrentValue), Is.EqualTo((1f, 12f)));
            hp.IncreaseCurrent(18);
            Assert.That(energy.CurrentValue, Is.EqualTo(48));
            hp.IncreaseCurrent(400);
            Assert.That(energy.CurrentValue, Is.EqualTo(60));
            hp.SetCurrent(90);
            Assert.That(hp.CurrentValue, Is.EqualTo(1));
            hp.IncreaseCurrent(-1);
            hp.SetCurrent(0);
            Assert.That(hp.CurrentValue, Is.Zero);
            Assert.That(zero, Is.EqualTo(1));
            pin.Dispose();
            Assert.That(hp.CurrentValue, Is.Zero);
        }

        [Test]
        public void CurrentUpperBoundAndDeltaFilter_KeepRevivalSeparateFromOrdinaryAndMaximumGains()
        {
            var stats = new Stats();
            var vitality = new CurrentStat(100f, 75f);
            var resource = new CurrentStat(60f, 12f);
            stats.SetStat(new StatId("vitality"), vitality);
            stats.SetStat(new StatId("resource"), resource);
            int depletions = 0;
            vitality.OnCurrentValueZero += () => depletions++;
            using var ceiling = stats.LockCurrent("vitality", 1f, StatCurrentLockMode.UpperBound);
            using var deltaRoute = stats.RedirectGain("vitality", "resource", false, 2f, StatCurrentGainFilter.DeltaOnly);
            using var maximumRoute = stats.RedirectGain("vitality", "resource", true, 0.5f);

            Assert.That(vitality.CurrentValue, Is.EqualTo(1f));
            vitality.IncreaseCurrent(10f);
            vitality.AddModifier(new StatModifier(20f, StatModType.Flat));
            Assert.That((vitality.MaxValue, vitality.CurrentValue, resource.MaxValue, resource.CurrentValue),
                Is.EqualTo((100f, 1f, 70f, 32f)));
            vitality.IncreaseCurrent(-1f);
            Assert.That(vitality.CurrentValue, Is.Zero);
            vitality.RestoreCurrent(50f);
            Assert.That((vitality.CurrentValue, resource.CurrentValue), Is.EqualTo((1f, 32f)));
            vitality.IncreaseCurrent(-1f);
            Assert.That((vitality.CurrentValue, depletions), Is.EqualTo((0f, 2)));
        }

        [Test]
        public void CurrentLowerBoundAllowsIncreasesAndUsesExistingLockPrecedence()
        {
            var stat = new CurrentStat(20f, 3f);
            var rules = stat.GetValueRules();
            using var floor = rules.LockCurrent(4f, StatCurrentLockMode.LowerBound);
            Assert.That(stat.CurrentValue, Is.EqualTo(4f));
            stat.IncreaseCurrent(7f);
            Assert.That(stat.CurrentValue, Is.EqualTo(11f));
            using (rules.LockCurrent(2f, StatCurrentLockMode.UpperBound))
                Assert.That(stat.CurrentValue, Is.EqualTo(2f));
            stat.SetCurrent(0f);
            Assert.That(stat.CurrentValue, Is.EqualTo(4f));
        }

        [Test]
        public void LegacyCurrentResolverCannotSilentlyTreatDecreaseOnlyAsAnUpperBound()
        {
            float value = 30;
            StatValueRules rules = null;
            rules = new StatValueRules(() => 100, () => () => 100,
                () => value = rules.ResolveCurrent(value), _ => { });

            Assert.Throws<InvalidOperationException>(() => rules.LockCurrent(30, StatCurrentLockMode.DecreaseOnly));
            Assert.That(rules.ResolveCurrent(40), Is.EqualTo(40));
            using var legacy = rules.LockCurrent(5, true);
            Assert.That(value, Is.EqualTo(5));
        }

        [Test]
        public void DecreaseOnlyBlocksEveryOrdinaryIncreaseAndAllowsCappedRestoration()
        {
            var source = new CurrentStat(100f, 70f);
            var resource = new CurrentStat(80f, 20f);
            using var lockRule = source.GetValueRules().LockCurrent(30f, StatCurrentLockMode.DecreaseOnly);
            Assert.That(source.CurrentValue, Is.EqualTo(30f));

            source.IncreaseCurrent(-10f);
            source.IncreaseCurrent(5f);
            source.SetCurrent(29f);
            source.AddModifier(new StatModifier(10f, StatModType.Flat), this);
            Assert.That(source.CurrentValue, Is.EqualTo(20f));

            using var oneHealth = source.GetValueRules().LockCurrent(1f, StatCurrentLockMode.DecreaseOnly);
            using var route = source.GetValueRules().RedirectGainTo(resource.GetValueRules(), false, 1f,
                StatCurrentGainFilter.DeltaOnly);
            Assert.That(source.CurrentValue, Is.EqualTo(1f));
            source.IncreaseCurrent(-1f);
            source.IncreaseCurrent(5f);
            Assert.That((source.CurrentValue, resource.CurrentValue), Is.EqualTo((0f, 25f)));
            source.RestoreCurrent(30f);
            Assert.That((source.CurrentValue, resource.CurrentValue), Is.EqualTo((1f, 25f)));
        }

        [TestCase(StatTransferDirection.Increase, 7f, 24f)]
        [TestCase(StatTransferDirection.Decrease, 14f, 17f)]
        [TestCase(StatTransferDirection.Both, 10f, 21f)]
        public void CurrentTransferSelectsDirectionBeforeClamping(StatTransferDirection direction,
            float sourceAfter, float targetAfter)
        {
            var source = new CurrentStat(50, 10);
            var target = new CurrentStat(50, 20);
            // Explicit state restoration always stays on the source in this configuration.
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), false, 1f,
                StatCurrentGainFilter.DeltaOnly, new StatMaximumTransferOptions(direction));
            source.RestoreCurrent(10);
            source.IncreaseCurrent(4);
            source.IncreaseCurrent(-3);
            Assert.That((source.CurrentValue, target.CurrentValue), Is.EqualTo((sourceAfter, targetAfter)));
            source.RestoreCurrent(18);
            Assert.That((source.CurrentValue, target.CurrentValue), Is.EqualTo((18f, targetAfter)));
        }

        [TestCase(false, 120f, 102.8f, 60f)]
        [TestCase(true, 100f, 122.8f, 50f)]
        public void PositiveCapacityCompoundsAndAnUnselectedReductionStaysOnTheSource(
            bool includeExisting, float sourceAfter, float expectedTarget, float sourceWithReduction)
        {
            var source = new CurrentStat(100, 1);
            var target = new CurrentStat(50, 10);
            source.AddModifier(new StatModifier(1.2f, StatModType.PercentMult));
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1,
                StatCurrentGainFilter.AllWrites, new StatMaximumTransferOptions(StatTransferDirection.Increase,
                    includeExisting));
            var first = new StatModifier(1.2f, StatModType.PercentMult);
            var second = new StatModifier(1.2f, StatModType.PercentMult);
            source.AddModifier(first);
            Assert.That(target.MaxValue, Is.EqualTo(expectedTarget - 28.8f).Within(0.0001f));
            source.AddModifier(second);
            Assert.That(source.MaxValue, Is.EqualTo(sourceAfter).Within(0.0001f));
            Assert.That(target.MaxValue, Is.EqualTo(expectedTarget).Within(0.0001f));
            var reduction = new StatModifier(0.5f, StatModType.PercentMult);
            source.AddModifier(reduction);
            Assert.That(source.MaxValue, Is.EqualTo(sourceWithReduction).Within(0.0001f));
            Assert.That(target.MaxValue, Is.EqualTo(expectedTarget).Within(0.0001f));
            Assert.That(target.CurrentValue, Is.EqualTo(10));
            source.RemoveModifier(second);
            Assert.That(target.MaxValue, Is.EqualTo(expectedTarget - 28.8f).Within(0.0001f));
            route.Dispose();
            Assert.That(source.MaxValue, Is.EqualTo(72f).Within(0.0001f));
            Assert.That(target.MaxValue, Is.EqualTo(50));
        }

        [TestCase(StatTransferDirection.Decrease, 144f, 40f)]
        [TestCase(StatTransferDirection.Both, 120f, 52f)]
        public void MaximumTransferMovesSelectedReductions(StatTransferDirection direction, float sourceAfter, float targetAfter)
        {
            var source = new CurrentStat(100, 1);
            var target = new CurrentStat(100, 30);
            source.AddModifier(new StatModifier(1.2f, StatModType.PercentMult));
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1,
                StatCurrentGainFilter.AllWrites, new StatMaximumTransferOptions(direction));
            source.AddModifier(new StatModifier(1.2f, StatModType.PercentMult));
            var reduction = new StatModifier(0.5f, StatModType.PercentMult);
            source.AddModifier(reduction);
            Assert.That(source.MaxValue, Is.EqualTo(sourceAfter).Within(0.0001f));
            Assert.That(target.MaxValue, Is.EqualTo(targetAfter).Within(0.0001f));
            source.RemoveModifier(reduction);
            Assert.That(target.MaxValue, Is.EqualTo(direction == StatTransferDirection.Both ? 124f : 100f).Within(0.0001f));
        }

        [Test]
        public void AllWritesRedirectStillIncludesExplicitRestoration()
        {
            var source = new CurrentStat(50f, 0f);
            var recipient = new CurrentStat(50f, 0f);
            using var first = source.GetValueRules().RedirectGainTo(recipient.GetValueRules(), false, 0.5f);
            source.RestoreCurrent(20f);
            Assert.That((source.CurrentValue, recipient.CurrentValue), Is.EqualTo((0f, 10f)));
        }

        [Test]
        public void RedirectedCapacity_RespectsTheRecipientsConfiguredBounds()
        {
            var source = new CurrentStat(100, 1);
            var target = new CurrentStat(50, 30);
            ((Stat)target).MaxValue = 60f;
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1f);
            var bonus = new StatModifier(20f, StatModType.Flat);
            source.AddModifier(bonus, this, IncreaseType.Flat);
            target.IncreaseCurrent(100f);
            Assert.That((source.MaxValue, target.MaxValue, target.CurrentValue), Is.EqualTo((100f, 60f, 60f)));
            source.RemoveModifier(bonus);
            Assert.That((target.MaxValue, target.CurrentValue), Is.EqualTo((50f, 50f)));
        }

        [Test]
        public void LargeMaximumGain_PreservesSmallSourceCapacityExactly()
        {
            var source = new CurrentStat(1, 1);
            var target = new CurrentStat(10, 2);
            using var route = source.GetValueRules().RedirectGainTo(target.GetValueRules(), true, 1);
            source.AddModifier(new StatModifier(1073741824f, StatModType.Flat), this, IncreaseType.Percent);
            Assert.That(source.MaxValue, Is.EqualTo(1f));
            Assert.That(target.CurrentValue, Is.EqualTo(2f));
        }

        [Test]
        public void MaximumRedirect_TracksOnlyNewModifiersAndReleasesTheirSource()
        {
            var hp = new CurrentStat(100, 50);
            var energy = new CurrentStat(50, 30);
            var old = new StatModifier(20, StatModType.Flat);
            hp.AddModifier(old, this, IncreaseType.Percent);
            var source = new object();
            using var route = hp.GetValueRules().RedirectGainTo(energy.GetValueRules(), true, 1);
            using var secondOwner = hp.GetValueRules().RedirectGainTo(energy.GetValueRules(), true, 1);
            float reportedCapacity = energy.MaxValue;
            energy.OnValueChanged += change => reportedCapacity = change.NewValue;
            float reportedHealthCap = hp.MaxValue;
            hp.OnValueChanged += change => reportedHealthCap = change.NewValue;
            var percent = new StatModifier(1.5f, StatModType.PercentMult);
            hp.AddModifier(percent, source, IncreaseType.Percent);
            Assert.That(hp.MaxValue, Is.EqualTo(120));
            Assert.That(energy.MaxValue, Is.EqualTo(110));
            Assert.That((reportedHealthCap, reportedCapacity), Is.EqualTo((120f, 110f)));
            Assert.That(energy.CurrentValue, Is.EqualTo(30));
            var reduction = new StatModifier(0.5f, StatModType.PercentMult);
            hp.AddModifier(reduction, this, IncreaseType.Percent);
            Assert.That((hp.MaxValue, energy.MaxValue), Is.EqualTo((60f, 110f)));
            hp.RemoveModifier(reduction);
            hp.RemoveModifier(old);
            Assert.That(hp.MaxValue, Is.EqualTo(100));
            Assert.That(energy.MaxValue, Is.EqualTo(100));
            route.Dispose();
            Assert.That(energy.MaxValue, Is.EqualTo(100));
            hp.RemoveAllModifiersFromSource(source);
            Assert.That(energy.MaxValue, Is.EqualTo(50));
            hp.AddModifier(old, this, IncreaseType.Percent);
            Assert.That(hp.MaxValue, Is.EqualTo(100));
            Assert.That(energy.MaxValue, Is.EqualTo(70));
            secondOwner.Dispose();
            Assert.That(hp.MaxValue, Is.EqualTo(120));
            Assert.That(energy.MaxValue, Is.EqualTo(50));
            Assert.That(energy.CurrentValue, Is.EqualTo(30));
        }
    }
}
