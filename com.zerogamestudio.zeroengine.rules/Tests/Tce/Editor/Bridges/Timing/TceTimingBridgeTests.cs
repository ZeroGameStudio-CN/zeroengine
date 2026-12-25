#if ZE_TCE_HAS_CORE
using System;
using NUnit.Framework;
using ZeroEngine.TCE;
using ZeroEngine.TCE.Timing;
using ZeroEngine.Timing;

namespace ZeroEngine.TCE.Tests.Timing.Editor
{
    [TestFixture]
    public sealed class TceTimingBridgeTests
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

        private sealed class ThrowingOnSecondFreezeService : ITimeControlService
        {
            private readonly TimeControlService _inner = new();
            private int _freezeCalls;

            public event Action<TimeDomainId, float> DomainScaleChanged
            {
                add => _inner.DomainScaleChanged += value;
                remove => _inner.DomainScaleChanged -= value;
            }

            public float GetScale(TimeDomainId domain) => _inner.GetScale(domain);
            public bool IsFrozen(TimeDomainId domain) => _inner.IsFrozen(domain);
            public void SetBaseScale(TimeDomainId domain, float scale, float recoveryDuration = 0f) => _inner.SetBaseScale(domain, scale, recoveryDuration);
            public ITimeScaleHandle SetScaleModifier(object token, TimeDomainId domain, float scale, float durationSeconds = 0f, float recoveryDuration = 0f, string reason = null) =>
                _inner.SetScaleModifier(token, domain, scale, durationSeconds, recoveryDuration, reason);

            public ITimeScaleHandle Freeze(object token, TimeDomainId domain, float durationSeconds = 0f, float recoveryDuration = 0f, string reason = null)
            {
                if (++_freezeCalls == 2) throw new InvalidOperationException("Simulated partial freeze failure.");
                return _inner.Freeze(token, domain, durationSeconds, recoveryDuration, reason);
            }

            public void Release(object token, TimeDomainId domain, float recoveryDuration = 0f) => _inner.Release(token, domain, recoveryDuration);
            public void ResetDomain(TimeDomainId domain) => _inner.ResetDomain(domain);
            public void ResetAll() => _inner.ResetAll();
            public void Tick(float unscaledDeltaTime) => _inner.Tick(unscaledDeltaTime);
        }

        [Test]
        public void TceTimeScaleScope_BindsToEffectScope_AndPreservesOverlappingFreezeAndSlowModifiers()
        {
            var service = new TimeControlService();
            var enemy = new TimeDomainId("enemy");
            var proj = new TimeDomainId("projectile");
            var slowToken = new object();
            using var slowHandle = service.SetScaleModifier(slowToken, enemy, 0.5f, reason: "slow");

            var receiver = new TceObjectRef(new FakeLifetime());
            var scopeA = new TceEffectScope();
            var scopeB = new TceEffectScope();

            Assert.IsTrue(TceTimeScaleScope.TryBindFreezeToEffectScope(scopeA, receiver, service, new[] { enemy, proj }));
            Assert.IsTrue(TceTimeScaleScope.TryBindFreezeToEffectScope(scopeB, receiver, service, new[] { enemy }));

            Assert.That(service.GetScale(enemy), Is.EqualTo(0f));
            Assert.That(service.GetScale(proj), Is.EqualTo(0f));

            // Releasing A frees projectile, while enemy stays frozen due to B.
            scopeA.Dispose();
            scopeA.Dispose(); // idempotent double dispose
            Assert.That(service.GetScale(proj), Is.EqualTo(1f));
            Assert.That(service.GetScale(enemy), Is.EqualTo(0f));

            // Releasing B restores enemy to the active 0.5x slow modifier, NOT 1.0f.
            scopeB.Dispose();
            Assert.That(service.GetScale(enemy), Is.EqualTo(0.5f).Within(0.0001f));
        }

        [Test]
        public void TceTimeScaleScope_RollsBackAcquiredHandles_WhenSecondDomainThrows()
        {
            var service = new ThrowingOnSecondFreezeService();
            var enemy = new TimeDomainId("enemy");
            var proj = new TimeDomainId("projectile");

            using var scope = new TceTimeScaleScope();
            Assert.Throws<InvalidOperationException>(() =>
                scope.TryFreezeDomains(service, new[] { enemy, proj }));

            Assert.That(scope.ActiveCount, Is.EqualTo(0));
            Assert.IsFalse(service.IsFrozen(enemy));
            Assert.That(service.GetScale(enemy), Is.EqualTo(1f));
        }

        [Test]
        public void TceTimeScaleScope_RejectsInvalidDomainAtomically_AndRollsBackListenerThrow()
        {
            var service = new TimeControlService();
            var enemy = new TimeDomainId("enemy");

            using var scope = new TceTimeScaleScope();
            Assert.IsFalse(scope.TryFreezeDomains(service, new[] { enemy, default(TimeDomainId) }));
            Assert.That(scope.ActiveCount, Is.EqualTo(0));
            Assert.IsFalse(service.IsFrozen(enemy));

            // Synchronous DomainScaleChanged listener throwing during Freeze must still roll back the registered request.
            bool shouldThrow = true;
            service.DomainScaleChanged += (d, scale) =>
            {
                if (shouldThrow && scale <= 0f)
                {
                    shouldThrow = false;
                    throw new InvalidOperationException("Listener failed on freeze.");
                }
            };

            var ex = Assert.Throws<InvalidOperationException>(() =>
                scope.TryFreezeDomains(service, new[] { enemy }));
            Assert.That(ex.Message, Does.Contain("Listener failed"));
            Assert.That(scope.ActiveCount, Is.EqualTo(0));
            Assert.IsFalse(service.IsFrozen(enemy));
            Assert.That(service.GetScale(enemy), Is.EqualTo(1f));
        }

        [Test]
        public void TceTimeScaleScope_RollsBackAllLeases_WhenListenerDisposesOrReleasesDuringAcquisition()
        {
            var service = new TimeControlService();
            var enemy = new TimeDomainId("enemy");
            var proj = new TimeDomainId("projectile");

            var disposeScope = new TceTimeScaleScope();
            bool disposedInCallback = false;
            Action<TimeDomainId, float> disposeListener = (d, scale) =>
            {
                if (!disposedInCallback && d.Equals(enemy) && scale <= 0f)
                {
                    disposedInCallback = true;
                    disposeScope.Dispose();
                }
            };
            service.DomainScaleChanged += disposeListener;
            try
            {
                Assert.IsFalse(disposeScope.TryFreezeDomains(service, new[] { enemy, proj }));
                Assert.IsTrue(disposedInCallback);
                Assert.That(disposeScope.ActiveCount, Is.EqualTo(0));
                Assert.IsFalse(service.IsFrozen(enemy));
                Assert.IsFalse(service.IsFrozen(proj));
                Assert.That(service.GetScale(enemy), Is.EqualTo(1f));
                Assert.That(service.GetScale(proj), Is.EqualTo(1f));
            }
            finally
            {
                service.DomainScaleChanged -= disposeListener;
            }

            using var releaseScope = new TceTimeScaleScope();
            bool releasedInCallback = false;
            Action<TimeDomainId, float> releaseListener = (d, scale) =>
            {
                if (!releasedInCallback && d.Equals(enemy) && scale < 1f)
                {
                    releasedInCallback = true;
                    releaseScope.ReleaseAll(0f);
                }
            };
            service.DomainScaleChanged += releaseListener;
            try
            {
                Assert.IsFalse(releaseScope.TryApplyScaleModifiers(service, new[] { enemy, proj }, 0.25f));
                Assert.IsTrue(releasedInCallback);
                Assert.That(releaseScope.ActiveCount, Is.EqualTo(0));
                Assert.That(service.GetScale(enemy), Is.EqualTo(1f));
                Assert.That(service.GetScale(proj), Is.EqualTo(1f));
            }
            finally
            {
                service.DomainScaleChanged -= releaseListener;
            }
        }
    }
}
#endif
