using NUnit.Framework;
using ZeroEngine.StatSystem;

namespace ZeroEngine.Data.Tests
{
    public sealed class StatValueRuleTests
    {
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
            Assert.That((hp.MaxValue, energy.MaxValue), Is.EqualTo((60f, 80f)));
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
