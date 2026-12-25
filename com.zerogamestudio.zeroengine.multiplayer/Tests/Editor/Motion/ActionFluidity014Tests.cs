using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Tests.Motion
{
    [TestFixture]
    public sealed class ActionFluidity014Tests
    {
        [Test]
        public void ActionInputEdgeQueue_QueuesCombosWithoutRttLockout_AndDeduplicatesIdempotentlyOnAuthority()
        {
            var queue = new ActionInputEdgeQueue(capacity: 16);
            queue.Reset(newEpoch: 3u);

            // Simulate 5 rapid action presses within 100ms before any reconcile ack arrives.
            ActionInputEdge e1 = queue.Enqueue(100u, 0x01u, ActionEdgePressKind.Press, 1, 0);
            ActionInputEdge e2 = queue.Enqueue(101u, 0x02u, ActionEdgePressKind.Press, 1, 0);
            ActionInputEdge e3 = queue.Enqueue(102u, 0x04u, ActionEdgePressKind.Press, -1, 0);
            ActionInputEdge e4 = queue.Enqueue(103u, 0x08u, ActionEdgePressKind.Press, 1, 0);
            ActionInputEdge e5 = queue.Enqueue(104u, 0x01u, ActionEdgePressKind.Release, 1, 0);

            Assert.That(queue.Count, Is.EqualTo(5));
            Assert.That(e5.EdgeSequence, Is.EqualTo(5u));

            // Wire window carries K=4 newest unacked edges in ascending sequence order.
            var wire = new List<ActionInputEdge>();
            Assert.That(queue.CopyUnackedWindow(4, wire), Is.EqualTo(4));
            Assert.That(wire[0].EdgeSequence, Is.EqualTo(2u));
            Assert.That(wire[3].EdgeSequence, Is.EqualTo(5u));

            // Server deduplicator accepts each edge once and marks retransmissions Duplicate (never fatal).
            var dedup = new AuthorityActionEdgeDeduplicator(windowSize: 64);
            dedup.Reset(newEpoch: 3u);

            Assert.That(dedup.TryAccept(e1, 102u, 30u, out ActionEdgeAckStatus s1), Is.True);
            Assert.That(s1, Is.EqualTo(ActionEdgeAckStatus.Accepted));
            Assert.That(dedup.TryAccept(e1, 103u, 30u, out ActionEdgeAckStatus s1Dup), Is.False);
            Assert.That(s1Dup, Is.EqualTo(ActionEdgeAckStatus.Duplicate));

            // Out-of-order newer edge arrives first, then missing earlier edge still accepted within window.
            Assert.That(dedup.TryAccept(e3, 104u, 30u, out ActionEdgeAckStatus s3), Is.True);
            Assert.That(s3, Is.EqualTo(ActionEdgeAckStatus.Accepted));
            Assert.That(dedup.TryAccept(e2, 105u, 30u, out ActionEdgeAckStatus s2), Is.True);
            Assert.That(s2, Is.EqualTo(ActionEdgeAckStatus.Accepted));

            // Stale epoch is expired.
            var stale = new ActionInputEdge(2u, 10u, 105u, 0x01u);
            Assert.That(dedup.TryAccept(stale, 106u, 30u, out ActionEdgeAckStatus staleStatus), Is.False);
            Assert.That(staleStatus, Is.EqualTo(ActionEdgeAckStatus.Expired));

            // Ack through seq 3 prunes 1..3, leaving 4..5.
            Assert.That(queue.AcknowledgeThrough(3u, 3u), Is.EqualTo(3));
            Assert.That(queue.Count, Is.EqualTo(2));
            Assert.That(queue.CopyUnackedWindow(4, wire), Is.EqualTo(2));
            Assert.That(wire[0].EdgeSequence, Is.EqualTo(4u));
            Assert.That(wire[1].EdgeSequence, Is.EqualTo(5u));
        }

        [Test]
        public void SessionTimingProfile_ConvertsRealSecondsConsistentlyAcross30HzAnd50Hz_AndDistinguishesFingerprints()
        {
            SessionTimingProfile p30 = SessionTimingProfile.Create30HzLegacy(wireSchemaVersion: 1);
            SessionTimingProfile p50 = SessionTimingProfile.Create50HzAction(wireSchemaVersion: 2);

            Assert.That(p30.CountdownTicks, Is.EqualTo(90u));
            Assert.That(p50.CountdownTicks, Is.EqualTo(150u));
            Assert.That(p30.ReconnectGraceTicks, Is.EqualTo(300u));
            Assert.That(p50.ReconnectGraceTicks, Is.EqualTo(500u));
            Assert.That(p30.DeathLingerTicks, Is.EqualTo(45u));
            Assert.That(p50.DeathLingerTicks, Is.EqualTo(75u));
            Assert.That(p50.MaxLagCompensationTicks, Is.EqualTo(8u)); // ceil(0.15 * 50) = 8 ticks (160ms ceiling)
            Assert.That(p30.ComputeCompatibilityFingerprint(), Is.Not.EqualTo(p50.ComputeCompatibilityFingerprint()));
        }

        [Test]
        public void OwnerPresentationSmoother_DecaysSoftErrorsAndCountsTrueVisibleSnapsSeparately()
        {
            var smoother = new OwnerPresentationSmoother(
                ignorePositionError: 0.02f,
                teleportThreshold: 2.0f,
                halfLifeSeconds: 0.05f,
                visibleSnapTelemetryThreshold: 0.5f);

            // Micro noise ignored
            Assert.That(smoother.RecordCorrection(new MotionVector3(0.01f, 0f, 0f)), Is.EqualTo(ActorReconcileKind.None));
            Assert.That(smoother.VisibleSnapCount, Is.EqualTo(0u));

            // Small correction damped exponentially without counting as a hard snap
            Assert.That(smoother.RecordCorrection(new MotionVector3(0.4f, 0f, 0f)), Is.EqualTo(ActorReconcileKind.SoftSmooth));
            Assert.That(smoother.SoftCorrectionCount, Is.EqualTo(1u));
            Assert.That(smoother.VisibleSnapCount, Is.EqualTo(0u));

            MotionVector3 afterHalfLife = smoother.Step(0.05f);
            Assert.That(afterHalfLife.X, Is.EqualTo(0.2f).Within(0.01f));

            // Forced room teleport snaps cleanly without inflating visible rubber-band snap telemetry
            Assert.That(smoother.RecordCorrection(new MotionVector3(10f, 0f, 0f), forceTeleport: true), Is.EqualTo(ActorReconcileKind.HardSnap));
            Assert.That(smoother.VisibleSnapCount, Is.EqualTo(0u));
            Assert.That(smoother.CurrentOffset.Length, Is.EqualTo(0f));

            // Unforced huge correction counts as a true visible snap
            Assert.That(smoother.RecordCorrection(new MotionVector3(3.0f, 0f, 0f), forceTeleport: false), Is.EqualTo(ActorReconcileKind.HardSnap));
            Assert.That(smoother.VisibleSnapCount, Is.EqualTo(1u));
        }
    }
}
