using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Entity;

namespace ZeroEngine.Tests.Core
{
    public class EntityLifecycleAndDeathPipelineTests
    {
        private interface ITestCapability { string Tag { get; } }
        private abstract class BaseTestComponent : IEntityTickableComponent
        {
            public int LogicTicks;
            public int PhysicTicks;
            public void LogicUpdate() => LogicTicks++;
            public void PhysicUpdate() => PhysicTicks++;
        }

        private sealed class AlphaComponent : BaseTestComponent, ITestCapability
        {
            public string Tag => "alpha";
        }

        private sealed class BetaComponent : BaseTestComponent { }

        [Test]
        public void EntityComponentRegistry_ResolvesExactTypesCapabilitiesAndTicksDeterministically()
        {
            var registry = new EntityComponentRegistry<BaseTestComponent>();
            var alpha = new AlphaComponent();
            var beta = new BetaComponent();

            Assert.That(registry.Add(alpha), Is.True);
            Assert.That(registry.Add(alpha), Is.False);
            Assert.That(registry.Add(beta), Is.True);
            Assert.That(registry.Count, Is.EqualTo(2));

            Assert.That(registry.Get<AlphaComponent>(), Is.SameAs(alpha));
            Assert.That(registry.TryGetCapability<ITestCapability>(out var cap), Is.True);
            Assert.That(cap.Tag, Is.EqualTo("alpha"));

            registry.LogicUpdateAll();
            registry.PhysicUpdateAll();
            Assert.That(alpha.LogicTicks, Is.EqualTo(1));
            Assert.That(beta.PhysicTicks, Is.EqualTo(1));

            Assert.That(registry.Remove(alpha), Is.True);
            Assert.That(registry.Contains<AlphaComponent>(), Is.False);
        }

        [Test]
        public void EntityActivationLifecycle_InvalidatesGenerationBeforeTeardownAndRunsLifo()
        {
            var lifecycle = new EntityActivationLifecycle();
            uint gen1 = lifecycle.Activate();
            Assert.That(lifecycle.IsCurrent(gen1), Is.True);

            var events = new List<string>();
            lifecycle.RegisterTeardown(() => events.Add($"first:active={lifecycle.IsActive},current={lifecycle.IsCurrent(gen1)}"));
            lifecycle.RegisterTeardown(() => events.Add($"second:active={lifecycle.IsActive},current={lifecycle.IsCurrent(gen1)}"));

            Assert.That(lifecycle.Deactivate(), Is.True);
            Assert.That(events, Is.EqualTo(new[]
            {
                "second:active=False,current=False",
                "first:active=False,current=False"
            }));
            Assert.That(lifecycle.IsCurrent(gen1), Is.False);
            Assert.That(lifecycle.Deactivate(), Is.False);

            // Registering while inactive invokes immediately so resources cannot leak.
            bool immediateRan = false;
            lifecycle.RegisterTeardown(() => immediateRan = true);
            Assert.That(immediateRan, Is.True);

            uint gen2 = lifecycle.Activate();
            Assert.That(gen2, Is.Not.EqualTo(gen1));
            Assert.That(lifecycle.IsCurrent(gen1), Is.False);
            Assert.That(lifecycle.IsCurrent(gen2), Is.True);
        }

        [Test]
        public void DeathLifecyclePipeline_DisallowRevive_BlocksPreventionRecoveryAndFiresConfirmedDeathOnce()
        {
            var host = new object();
            var pipeline = new DeathLifecyclePipeline<object> { AllowRevive = false };
            pipeline.ResetForActivation(1u);

            bool preventCalled = false;
            DeathRecoveryToken capturedToken = null;
            int confirmedDeaths = 0;
            int cleanupCalls = 0;

            var outcome = pipeline.Execute(
                context: host,
                recoveryTarget: host,
                triggerDeathEvents: true,
                tryPreventDeath: _ => { preventCalled = true; return true; },
                invokeBeforeDeath: (_, token) =>
                {
                    capturedToken = token ?? pipeline.CaptureRecoveryToken(host);
                },
                isAliveAfterBeforeDeath: _ => true, // Even a rogue heal cannot revive when AllowRevive == false.
                onConfirmedDeath: _ => confirmedDeaths++,
                onPostDeathCleanup: _ => cleanupCalls++);

            Assert.That(outcome, Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(preventCalled, Is.False);
            Assert.That(capturedToken, Is.Null);
            Assert.That(confirmedDeaths, Is.EqualTo(1));
            Assert.That(cleanupCalls, Is.EqualTo(1));

            // Re-entry while dying is ignored.
            var reentry = pipeline.Execute(host, host, true, onConfirmedDeath: _ => confirmedDeaths++);
            Assert.That(reentry, Is.EqualTo(DeathLifecycleOutcome.AlreadyDying));
            Assert.That(confirmedDeaths, Is.EqualTo(1));
        }

        [Test]
        public void DeathLifecyclePipeline_RevivableEntity_RecoversDuringWindowThenConfirmsOnceWhenExhausted()
        {
            var host = new object();
            var pipeline = new DeathLifecyclePipeline<object> { AllowRevive = true };
            pipeline.ResetForActivation(1u);

            float hp = 0f;
            int revivesRemaining = 1;
            int confirmedDeaths = 0;
            DeathRecoveryToken leakedToken = null;

            // First lethal hit: revived during BeforeDeath window; confirmed death does NOT run.
            var first = pipeline.Execute(
                context: host,
                recoveryTarget: host,
                triggerDeathEvents: true,
                invokeBeforeDeath: (_, token) =>
                {
                    leakedToken = token;
                    Assert.That(token, Is.Not.Null);
                    Assert.That(token.CanRestore(host), Is.True);
                    if (revivesRemaining > 0)
                    {
                        revivesRemaining--;
                        hp = 50f;
                    }
                },
                isAliveAfterBeforeDeath: _ => hp > 0f,
                onConfirmedDeath: _ => confirmedDeaths++);

            Assert.That(first, Is.EqualTo(DeathLifecycleOutcome.RecoveredBeforeDeath));
            Assert.That(confirmedDeaths, Is.EqualTo(0));
            Assert.That(pipeline.IsDying, Is.False);
            Assert.That(leakedToken.IsValid, Is.False);
            Assert.That(leakedToken.CanRestore(host), Is.False);

            // Second lethal hit: no revives left -> confirmed death fires once.
            hp = 0f;
            var second = pipeline.Execute(
                context: host,
                recoveryTarget: host,
                triggerDeathEvents: true,
                invokeBeforeDeath: (_, token) => Assert.That(token.CanRestore(host), Is.True),
                isAliveAfterBeforeDeath: _ => hp > 0f,
                onConfirmedDeath: _ => confirmedDeaths++);

            Assert.That(second, Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(confirmedDeaths, Is.EqualTo(1));
        }

        private sealed class ValueEqualA : BaseTestComponent
        {
            public override bool Equals(object obj) => obj is BaseTestComponent;
            public override int GetHashCode() => 42;
        }

        private sealed class ValueEqualB : BaseTestComponent
        {
            public override bool Equals(object obj) => obj is BaseTestComponent;
            public override int GetHashCode() => 42;
        }

        private sealed class ActionTickComponentA : IEntityTickableComponent
        {
            public int Ticks;
            private readonly Action _onTick;
            public ActionTickComponentA(Action onTick = null) => _onTick = onTick;
            public void LogicUpdate() { Ticks++; _onTick?.Invoke(); }
            public void PhysicUpdate() { }
        }

        private sealed class ActionTickComponentB : IEntityTickableComponent
        {
            public int Ticks;
            public void LogicUpdate() { Ticks++; }
            public void PhysicUpdate() { }
        }

        [Test]
        public void DeathLifecyclePipeline_CrossGenerationReset_ExceptionSafety_FrozenAllowRevive_AndNextLife()
        {
            var host = new object();
            var pipeline = new DeathLifecyclePipeline<object> { AllowRevive = false };
            pipeline.ResetForActivation(7u);

            // Re-activation inside invokeBeforeDeath supersedes gen 7 and leaves gen 8 unconfirmed.
            int confirmedDeaths = 0;
            int cleanups = 0;
            var superseded = pipeline.Execute(
                context: host,
                recoveryTarget: host,
                triggerDeathEvents: true,
                invokeBeforeDeath: (_, _) =>
                {
                    pipeline.AllowRevive = true; // Must NOT relax frozen AllowRevive for gen 7.
                    pipeline.ResetForActivation(8u);
                },
                onConfirmedDeath: _ => confirmedDeaths++,
                onPostDeathCleanup: _ => cleanups++);

            Assert.That(superseded, Is.EqualTo(DeathLifecycleOutcome.SupersededByReactivation));
            Assert.That(confirmedDeaths, Is.EqualTo(0));
            Assert.That(cleanups, Is.EqualTo(0));
            Assert.That(pipeline.HasConfirmedDeathInCurrentLife, Is.False);

            // Gen 8 confirms death; duplicate ResetForActivation(8u) is idempotent and does NOT clear confirmation.
            pipeline.AllowRevive = false;
            var gen8 = pipeline.Execute(host, host, true, onConfirmedDeath: _ => confirmedDeaths++, onPostDeathCleanup: _ => cleanups++);
            Assert.That(gen8, Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(confirmedDeaths, Is.EqualTo(1));
            pipeline.ResetForActivation(8u);
            Assert.That(pipeline.HasConfirmedDeathInCurrentLife, Is.True);

            // ResetForNextLife starts a new life within the same activation while preserving ConfirmedDeathCountInActivation.
            pipeline.ResetForNextLife();
            Assert.That(pipeline.IsDying, Is.False);
            Assert.That(pipeline.HasConfirmedDeathInCurrentLife, Is.False);
            Assert.That(pipeline.ConfirmedDeathCountInActivation, Is.EqualTo(1));

            // Pre-death exception resets IsDying so pipeline does not wedge permanently.
            Assert.Throws<InvalidOperationException>(() => pipeline.Execute(
                host, host, true,
                invokeBeforeDeath: (_, _) => throw new InvalidOperationException("pre-death boom")));
            Assert.That(pipeline.IsDying, Is.False);

            // Post-confirmation exception in onConfirmedDeath still runs onPostDeathCleanup.
            int cleanupAfterThrow = 0;
            Assert.Throws<InvalidOperationException>(() => pipeline.Execute(
                host, host, true,
                onConfirmedDeath: _ => throw new InvalidOperationException("confirmed boom"),
                onPostDeathCleanup: _ => cleanupAfterThrow++));
            Assert.That(cleanupAfterThrow, Is.EqualTo(1));
            Assert.That(pipeline.ConfirmedDeathCountInActivation, Is.EqualTo(2));

            // Foreign pipeline token is rejected by CanRestore.
            var otherPipeline = new DeathLifecyclePipeline<object> { AllowRevive = true };
            otherPipeline.ResetForActivation(1u);
            pipeline.ResetForActivation(9u);
            pipeline.AllowRevive = true;
            otherPipeline.Execute(host, host, true, invokeBeforeDeath: (_, foreignToken) =>
            {
                Assert.That(pipeline.CanRestore(foreignToken, host), Is.False);
            });
        }

        [Test]
        public void EntityActivationLifecycle_ReEntrantDeactivateAndGenerationGuard_DoNotDestroyNewGeneration()
        {
            var lifecycle = new EntityActivationLifecycle();
            uint gen1 = lifecycle.Activate();
            uint gen2 = 0u;
            bool newGenTornDown = false;

            // Registered first -> runs second in LIFO; attempts stale Deactivate().
            lifecycle.RegisterTeardown(() => lifecycle.Deactivate());
            // Registered second -> runs first in LIFO; re-activates into gen2 and registers a gen2 teardown.
            lifecycle.RegisterTeardown(() =>
            {
                gen2 = lifecycle.Activate();
                lifecycle.RegisterTeardown(() => newGenTornDown = true);
            });

            Assert.That(lifecycle.Deactivate(gen1), Is.True);
            Assert.That(lifecycle.IsCurrent(gen2), Is.True);
            Assert.That(newGenTornDown, Is.False);
            Assert.That(lifecycle.Deactivate(gen1), Is.False); // Stale gen1 rejected.
            Assert.That(lifecycle.Deactivate(gen2), Is.True);
            Assert.That(newGenTornDown, Is.True);
        }

        [Test]
        public void EntityComponentRegistry_ReferenceRemoval_IterationSafety_AndSubtypeResolveCache()
        {
            var registry = new EntityComponentRegistry<BaseTestComponent>();
            var a = new ValueEqualA();
            var b = new ValueEqualB();
            registry.Add(a);
            registry.Add(b);
            Assert.That(registry.Remove(b), Is.True);
            Assert.That(registry.Get<ValueEqualA>(), Is.SameAs(a));
            Assert.That(registry.Count, Is.EqualTo(1));
            Assert.That(registry.All.Count, Is.EqualTo(1));
            Assert.That(registry.All[0], Is.SameAs(a));

            // TryGetOrResolve<Base> caches Derived and hits without invoking resolver twice.
            var resolveRegistry = new EntityComponentRegistry<BaseTestComponent>();
            int resolveCalls = 0;
            Assert.That(resolveRegistry.TryGetOrResolve<BaseTestComponent>(() => { resolveCalls++; return new AlphaComponent(); }, out var first), Is.True);
            Assert.That(resolveRegistry.TryGetOrResolve<BaseTestComponent>(() => { resolveCalls++; return new AlphaComponent(); }, out var second), Is.True);
            Assert.That(resolveCalls, Is.EqualTo(1));
            Assert.That(second, Is.SameAs(first));

            // Self-removing during iteration does not skip subsequent items, and BOTH fresh and pre-cached All views hide tombstones.
            var tickRegistry = new EntityComponentRegistry<object>();
            var cachedAll = tickRegistry.All;
            ActionTickComponentA firstComp = null;
            int allCountDuringRemove = -1;
            bool hadNullInAll = true;
            object cachedFirstDuringRemove = null;
            var cachedEnumDuringRemove = new List<object>();
            firstComp = new ActionTickComponentA(() =>
            {
                tickRegistry.Remove(firstComp);
                allCountDuringRemove = cachedAll.Count;
                cachedFirstDuringRemove = cachedAll[0];
                hadNullInAll = false;
                for (int i = 0; i < cachedAll.Count; i++)
                    if (cachedAll[i] == null) hadNullInAll = true;
                foreach (var item in cachedAll)
                    cachedEnumDuringRemove.Add(item);
            });
            var secondComp = new ActionTickComponentB();
            tickRegistry.Add(firstComp);
            tickRegistry.Add(secondComp);
            tickRegistry.LogicUpdateAll();
            Assert.That(firstComp.Ticks, Is.EqualTo(1));
            Assert.That(secondComp.Ticks, Is.EqualTo(1));
            Assert.That(allCountDuringRemove, Is.EqualTo(1));
            Assert.That(cachedFirstDuringRemove, Is.SameAs(secondComp));
            Assert.That(cachedEnumDuringRemove, Is.EqualTo(new object[] { secondComp }));
            Assert.That(hadNullInAll, Is.False);
            Assert.That(tickRegistry.Count, Is.EqualTo(1));

            // Pre-cached All view also reflects Clear() during ForEach without exposing null tombstones.
            int countAfterClear = -1;
            var enumAfterClear = new List<object>();
            tickRegistry.ForEach(_ =>
            {
                tickRegistry.Clear();
                countAfterClear = cachedAll.Count;
                foreach (var item in cachedAll)
                    enumAfterClear.Add(item);
                Assert.Throws<ArgumentOutOfRangeException>(() => { var _unused = cachedAll[0]; });
            });
            Assert.That(countAfterClear, Is.EqualTo(0));
            Assert.That(enumAfterClear.Count, Is.EqualTo(0));
        }

        [Test]
        public void DeathLifecyclePipeline_CanOpenRecoveryReset_SilentDoubleCleanup_AndSyncNextLifeDeath()
        {
            var host = new object();
            var pipeline = new DeathLifecyclePipeline<object> { AllowRevive = true };
            pipeline.ResetForActivation(1u);

            // Reset inside canOpenRecoveryWindow must supersede immediately without issuing a token.
            bool beforeRan = false;
            var superseded = pipeline.Execute(
                host, host, true,
                canOpenRecoveryWindow: _ => { pipeline.ResetForActivation(2u); return true; },
                invokeBeforeDeath: (_, _) => beforeRan = true);
            Assert.That(superseded, Is.EqualTo(DeathLifecycleOutcome.SupersededByReactivation));
            Assert.That(beforeRan, Is.False);

            // Confirmed death -> ResetDyingState -> silent death must NOT run duplicate cleanup in same life.
            int cleanups = 0;
            Assert.That(pipeline.Execute(host, host, true, onPostDeathCleanup: _ => cleanups++),
                Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            pipeline.ResetDyingState();
            Assert.That(pipeline.Execute(host, host, false, onPostDeathCleanup: _ => cleanups++),
                Is.EqualTo(DeathLifecycleOutcome.AlreadyDying));
            Assert.That(cleanups, Is.EqualTo(1));

            // Synchronous ResetForNextLife + nested lethal death inside onConfirmedDeath executes cleanly.
            pipeline.ResetForActivation(3u);
            int nestedDeaths = 0;
            var outerOutcome = pipeline.Execute(
                host, host, true,
                onConfirmedDeath: _ =>
                {
                    nestedDeaths++;
                    if (nestedDeaths == 1)
                    {
                        pipeline.ResetForNextLife();
                        Assert.That(pipeline.Execute(host, host, true, onConfirmedDeath: _ => nestedDeaths++),
                            Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
                    }
                });
            Assert.That(outerOutcome, Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(nestedDeaths, Is.EqualTo(2));
        }
    }
}
