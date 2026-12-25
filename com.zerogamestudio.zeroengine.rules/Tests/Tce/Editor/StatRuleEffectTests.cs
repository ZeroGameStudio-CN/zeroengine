using System;
using NUnit.Framework;

namespace ZeroEngine.TCE.Tests.Editor
{
    public sealed class StatRuleEffectTests
    {
        private sealed class Actor : ITceActor
        {
            public bool IsAlive => true;
            public float DomainTime => 0;
            public object NativeObject { get; set; }
        }

        [Test]
        public void GraphInstallsBothRulesAndReleasesThemExactlyOnce()
        {
            int installed = 0, released = 0;
            var binding = new TceStatRuleBinding((id, value, allowZero) =>
            {
                Assert.That((id, value, allowZero), Is.EqualTo(("hp", 1f, true)));
                installed++;
                return new TceActionLease(() => released++);
            }, (from, to, maximum, ratio) =>
            {
                Assert.That((from, to, maximum, ratio), Is.EqualTo(("hp", "mana", true, 0.5f)));
                installed++;
                return new TceActionLease(() => released++);
            });
            var actor = new Actor { NativeObject = binding };
            var graph = new TceGraph();
            graph.AddTrigger(new OnInstallTriggerData());
            graph.AddEffect(new LockStatCurrentEffectData { Stat = "hp" });
            graph.AddEffect(new RedirectStatGainEffectData { From = "hp", To = "mana", Channel = TceStatGainChannel.Maximum, Ratio = 0.5f });
            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph);
            Assert.That(installed, Is.EqualTo(2));
            binding.EndLifetime();
            runtime.Uninstall();
            Assert.That(released, Is.EqualTo(2));
        }

        [TestCase(TceStatGainChannel.Current, 1, 0)]
        [TestCase(TceStatGainChannel.Maximum, 0, 1)]
        [TestCase(TceStatGainChannel.Both, 1, 1)]
        public void GraphAppliesOnlySelectedGainChannels(TceStatGainChannel channel, int expectedCurrent, int expectedMaximum)
        {
            int current = 0, maximum = 0, released = 0;
            var binding = new TceStatRuleBinding((_, _, _) => null, (from, to, isMaximum, ratio) =>
            {
                Assert.That((from, to, ratio), Is.EqualTo(("hp", "mana", 0.5f)));
                if (isMaximum) maximum++;
                else current++;
                return new TceActionLease(() => released++);
            });
            var actor = new Actor { NativeObject = binding };
            var graph = new TceGraph();
            graph.AddTrigger(new OnInstallTriggerData());
            graph.AddEffect(new RedirectStatGainEffectData { From = "hp", To = "mana", Channel = channel, Ratio = 0.5f });
            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph);
            Assert.That((current, maximum), Is.EqualTo((expectedCurrent, expectedMaximum)));
            binding.EndLifetime();
            runtime.Uninstall();
            Assert.That(released, Is.EqualTo(expectedCurrent + expectedMaximum));
        }

        [Test]
        public void BothChannelsPassTheirOwnDirectionAndOnlyMaximumIncludesExistingModifiers()
        {
            var binding = new TceStatRuleBinding((_, _, _) => throw new InvalidOperationException(),
                (_, _, _, _) => throw new InvalidOperationException(),
                (id, value, mode, _) =>
                {
                    Assert.That((id, value, mode), Is.EqualTo(("vitality", 1f, TceStatCurrentLockMode.DecreaseOnly)));
                    return new TceActionLease(() => {});
                },
                (from, to, ratio, filter, direction) =>
                {
                    Assert.That((from, to, ratio, filter, direction),
                        Is.EqualTo(("vitality", "resource", 2f, TceStatCurrentGainFilter.DeltaOnly,
                            TceStatTransferDirection.Both)));
                    return new TceActionLease(() => {});
                },
                (from, to, ratio, direction, includeExisting) =>
                {
                    Assert.That((from, to, ratio, direction, includeExisting),
                        Is.EqualTo(("vitality", "resource", 2f, TceStatTransferDirection.Decrease, true)));
                    return new TceActionLease(() => {});
                });
            using var ceiling = new LockStatCurrentEffectData
            {
                Stat = "vitality", Mode = TceStatCurrentLockMode.DecreaseOnly
            }.Apply(binding);
            using var transfer = new RedirectStatGainEffectData
            {
                From = "vitality", To = "resource", Channel = TceStatGainChannel.Both, Ratio = 2f,
                CurrentGainFilter = TceStatCurrentGainFilter.DeltaOnly, CurrentDirection = TceStatTransferDirection.Both,
                MaximumDirection = TceStatTransferDirection.Decrease, IncludeExistingMaximumModifiers = true
            }.Apply(binding);
            Assert.That(ceiling, Is.Not.Null);
            Assert.That(transfer, Is.Not.Null);
        }

        [Test]
        public void LegacyBindingDoesNotSilentlyInstallAnUnfilteredTransfer()
        {
            var binding = new TceStatRuleBinding((_, _, _) => throw new InvalidOperationException(),
                (_, _, _, _) => throw new InvalidOperationException());
            var effect = new RedirectStatGainEffectData
            {
                From = "vitality", To = "resource", Channel = TceStatGainChannel.Both,
                CurrentGainFilter = TceStatCurrentGainFilter.DeltaOnly
            };
            Assert.That(effect.Apply(binding), Is.Null);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CombinedRedirectReleasesCurrentWhenMaximumFails(bool throws)
        {
            int activeCurrent = 0;
            var binding = new TceStatRuleBinding((_, _, _) => null, (from, to, isMaximum, ratio) =>
            {
                if (isMaximum)
                {
                    if (throws) throw new InvalidOperationException("Maximum registration failed.");
                    return null;
                }
                activeCurrent++;
                return new TceActionLease(() => activeCurrent--);
            });
            var data = new RedirectStatGainEffectData { From = "hp", To = "mana", Channel = TceStatGainChannel.Both };

            if (throws) Assert.Throws<InvalidOperationException>(() => data.Apply(binding));
            else Assert.That(data.Apply(binding), Is.Null);
            Assert.That(activeCurrent, Is.Zero);
        }
    }
}
