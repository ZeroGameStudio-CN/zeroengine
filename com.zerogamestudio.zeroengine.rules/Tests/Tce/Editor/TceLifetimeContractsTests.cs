using System;
using NUnit.Framework;

namespace ZeroEngine.TCE.Tests.Editor
{
    [TestFixture]
    public sealed class TceLifetimeContractsTests
    {
        private sealed class FakeLifetime : ITceObjectLifetime
        {
            public object Identity { get; } = new();
            public object NativeObject => Identity;
            public long Activation => 1;
            public long World => 1;
            public bool IsValid => true;
            public bool IsActive => true;
        }

        private sealed class FakeClock : ITceClock
        {
            public float Now => 0f;
        }

        private sealed class FakeActor : ITceActor
        {
            public bool IsAlive => true;
            public float DomainTime => 0f;
            public object NativeObject => this;
        }

        private sealed class StubLifetimeProvider : ITceLifetimeProvider
        {
            public TceLifetimeSnapshot Snapshot;
            public bool Available = true;

            public bool TryGetSnapshot(out TceLifetimeSnapshot snapshot)
            {
                snapshot = Snapshot;
                return Available;
            }
        }

        private sealed class CaptureLifetimeEffect : TceEffect<CaptureLifetimeEffectData>
        {
            public static ITceLifetimeProvider LastProvider;
            public override void Execute(ITceActor target, object source) => LastProvider = Context.Lifetime;
        }

        [Serializable]
        private sealed class CaptureLifetimeEffectData : TceEffectData<CaptureLifetimeEffect> { }

        [Test]
        public void TceLifetimeSnapshot_DistinguishesInactiveInfiniteAndFinite()
        {
            var inactive = TceLifetimeSnapshot.Inactive(generation: 2, revision: 1);
            Assert.IsFalse(inactive.IsActive);
            Assert.IsFalse(inactive.HasFiniteDuration);
            Assert.That(inactive.Generation, Is.EqualTo(2));
            Assert.That(inactive.Revision, Is.EqualTo(1));

            var infinite = TceLifetimeSnapshot.Infinite(generation: 3, revision: 4);
            Assert.IsTrue(infinite.IsActive);
            Assert.IsFalse(infinite.HasFiniteDuration);
            Assert.That(infinite.NormalizedRemaining, Is.EqualTo(0f));

            var finite = TceLifetimeSnapshot.Finite(remainingDuration: 2.5f, totalDuration: 5f, generation: 1, revision: 2);
            Assert.IsTrue(finite.IsActive);
            Assert.IsTrue(finite.HasFiniteDuration);
            Assert.That(finite.RemainingDuration, Is.EqualTo(2.5f));
            Assert.That(finite.TotalDuration, Is.EqualTo(5f));
            Assert.That(finite.NormalizedRemaining, Is.EqualTo(0.5f).Within(0.0001f));

            // TotalDuration normalizes up to RemainingDuration if caller passes smaller total.
            var normalized = TceLifetimeSnapshot.Finite(remainingDuration: 6f, totalDuration: 3f);
            Assert.That(normalized.TotalDuration, Is.EqualTo(6f));
            Assert.That(normalized.NormalizedRemaining, Is.EqualTo(1f));
        }

        [Test]
        public void TceLifetimeSnapshot_RejectsInvalidValues()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => TceLifetimeSnapshot.Finite(-0.1f, 5f));
            Assert.Throws<ArgumentOutOfRangeException>(() => TceLifetimeSnapshot.Finite(float.NaN, 5f));
            Assert.Throws<ArgumentOutOfRangeException>(() => TceLifetimeSnapshot.Finite(1f, float.PositiveInfinity));
        }

        [Test]
        public void TceInstallationContext_LegacyConstructorRemainsCompatible_AndIsolatesPerInstanceProviders()
        {
            var host = new TceObjectRef(new FakeLifetime());
            var clock = new FakeClock();
            var sharedDef = new object();

            // Legacy 6-arg constructor
            var legacy = new TceInstallationContext(sharedDef, host, host, clock, source: "s0", instanceKey: new object());
            Assert.IsNull(legacy.Lifetime);
            Assert.IsFalse(legacy.TryGetLifetimeSnapshot(out _));

            var providerA = new StubLifetimeProvider { Snapshot = TceLifetimeSnapshot.Finite(3f, 5f, generation: 1, revision: 1) };
            var providerB = new StubLifetimeProvider { Snapshot = TceLifetimeSnapshot.Finite(9f, 10f, generation: 2, revision: 3) };

            var installA = new TceInstallationContext(sharedDef, host, host, clock, source: "sA", instanceKey: new object(), providerA);
            var installB = new TceInstallationContext(sharedDef, host, host, clock, source: "sB", instanceKey: new object(), providerB);

            var execA = new TceExecutionContext(installA, new TceEventContext(host, host, host, host));
            var execB = new TceExecutionContext(installB, new TceEventContext(host, host, host, host));

            Assert.IsTrue(execA.TryGetLifetimeSnapshot(out var snapA));
            Assert.IsTrue(execB.TryGetLifetimeSnapshot(out var snapB));
            Assert.That(snapA.RemainingDuration, Is.EqualTo(3f));
            Assert.That(snapB.RemainingDuration, Is.EqualTo(9f));
            Assert.That(snapA.Generation, Is.Not.EqualTo(snapB.Generation));
        }

        [Test]
        public void TceRuntime_Install_PropagatesExplicitLifetimeWithoutLeakAcrossInstalls()
        {
            var actor = new FakeActor();
            var graph = new TceGraph();
            graph.AddTrigger(new OnInstallTriggerData());
            graph.AddEffect(new CaptureLifetimeEffectData());

            var runtime = new TceRuntime();
            var provider = new StubLifetimeProvider { Snapshot = TceLifetimeSnapshot.Finite(4f, 4f, generation: 7, revision: 0) };

            CaptureLifetimeEffect.LastProvider = null;
            runtime.Install("sourceA", actor, graph, clock: null, lifetime: provider);
            Assert.AreSame(provider, CaptureLifetimeEffect.LastProvider);

            // Reinstall without lifetime (legacy 4-arg overload) must not retain prior provider.
            runtime.Install("sourceB", actor, graph);
            Assert.IsNull(CaptureLifetimeEffect.LastProvider);

            runtime.Uninstall();
        }
    }
}
