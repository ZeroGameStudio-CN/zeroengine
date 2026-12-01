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
    }
}
