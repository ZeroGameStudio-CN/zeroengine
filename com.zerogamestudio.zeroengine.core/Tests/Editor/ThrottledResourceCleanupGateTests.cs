using System;
using NUnit.Framework;
using ZeroEngine.Performance;

namespace ZeroEngine.Tests.Editor
{
    public sealed class ThrottledResourceCleanupGateTests
    {
        [Test]
        public void CoalescesRepeatedRequestsAndEnforcesCooldownUntilElapsed()
        {
            var gate = new ThrottledResourceCleanupGate(cooldownMs: 10_000, maxDeferralMs: 30_000);

            gate.Request(nowMs: 1_000, urgent: false);
            gate.Request(nowMs: 1_100, urgent: false);
            gate.Request(nowMs: 1_200, urgent: false);
            Assert.That(gate.CoalescedRequestCount, Is.EqualTo(2));
            Assert.That(gate.HasPendingRequest, Is.True);

            Assert.That(gate.TryBegin(nowMs: 1_300, safe: false, out _), Is.False, "Must wait for safe window.");
            Assert.That(gate.TryBegin(nowMs: 1_400, safe: true, out long t1), Is.True);
            Assert.That(gate.IsInFlight, Is.True);
            Assert.That(gate.TryBegin(nowMs: 1_500, safe: true, out _), Is.False, "Only one cleanup may be in flight.");

            gate.Complete(t1, nowMs: 2_000, success: true);
            Assert.That(gate.CompletedCount, Is.EqualTo(1));
            Assert.That(gate.HasPendingRequest, Is.False);

            // Request during cooldown -> deferred until cooldown elapsed
            gate.Request(nowMs: 5_000, urgent: false);
            Assert.That(gate.TryBegin(nowMs: 11_999, safe: true, out _), Is.False);
            Assert.That(gate.TryBegin(nowMs: 12_000, safe: true, out long t2), Is.True);
            gate.Complete(t2, nowMs: 12_200, success: true);
            Assert.That(gate.CompletedCount, Is.EqualTo(2));
        }

        [Test]
        public void UrgentAndMaxDeferralBypassCooldownWhileFailureRetainsPendingState()
        {
            var gate = new ThrottledResourceCleanupGate(cooldownMs: 50_000, maxDeferralMs: 10_000);

            gate.Request(nowMs: 0, urgent: false);
            Assert.That(gate.TryBegin(nowMs: 0, safe: true, out long t1), Is.True);
            gate.Complete(t1, nowMs: 100, success: true);

            // Max deferral (10s) overrides long 50s cooldown
            gate.Request(nowMs: 1_000, urgent: false);
            Assert.That(gate.TryBegin(nowMs: 10_999, safe: true, out _), Is.False);
            Assert.That(gate.TryBegin(nowMs: 11_000, safe: true, out long t2), Is.True);

            // Failed cleanup retains pending state without starting cooldown
            gate.Complete(t2, nowMs: 11_100, success: false);
            Assert.That(gate.HasPendingRequest, Is.True);
            Assert.That(gate.CompletedCount, Is.EqualTo(1));

            // Urgent bypasses cooldown immediately on safe window
            gate.Request(nowMs: 11_200, urgent: true);
            Assert.That(gate.IsUrgentPending, Is.True);
            Assert.That(gate.TryBegin(nowMs: 11_200, safe: true, out long t3), Is.True);
            gate.Complete(t3, nowMs: 11_300, success: true);
            Assert.That(gate.CompletedCount, Is.EqualTo(2));

            // Request arriving while in-flight is preserved after completion
            gate.Request(nowMs: 20_000, urgent: true);
            Assert.That(gate.TryBegin(nowMs: 20_000, safe: true, out long t4), Is.True);
            gate.Request(urgent: false);
            gate.Complete(t4, nowMs: 20_100, success: true);
            Assert.That(gate.HasPendingRequest, Is.True);

            Assert.Throws<InvalidOperationException>(() => gate.Complete(t4, nowMs: 20_200, success: true));
            gate.Reset();
            Assert.That(gate.HasPendingRequest, Is.False);
            Assert.That(gate.CompletedCount, Is.EqualTo(0));
        }
    }
}
