#if ZE_MULTIPLAYER_HAS_GAMEFEEL
using NUnit.Framework;
using ZeroEngine.Multiplayer.GameFeel;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.GameFeel
{
    public sealed class ReplicatedFeedbackGateTests
    {
        [Test]
        public void Gate_AttenuatesRemoteFeedbackDeduplicatesRetriesAndResetsOnNewEpoch()
        {
            var gate = new ReplicatedFeedbackGate(capacity: 16, policy: RemoteFeedbackPolicy.Default);
            var source = new NetworkEntityKey(new NetEntityId(7ul), 2u);

            Assert.That(gate.TryAccept(
                epoch: 1u, eventId: 5u, source, ReplicatedFeedbackAudience.RemotePeer,
                rawStrength: 1.0, nowSeconds: 10.0, retentionSeconds: 0.5,
                out double strength, out _), Is.True);
            Assert.That(strength, Is.EqualTo(0.45).Within(0.001));

            // Duplicate event in same epoch is suppressed.
            Assert.That(gate.TryAccept(
                epoch: 1u, eventId: 5u, source, ReplicatedFeedbackAudience.RemotePeer,
                rawStrength: 1.0, nowSeconds: 10.1, retentionSeconds: 0.5,
                out _, out _), Is.False);

            // Newer epoch resets ledger and accepts again with full local strength.
            Assert.That(gate.TryAccept(
                epoch: 2u, eventId: 5u, source, ReplicatedFeedbackAudience.LocalActor,
                rawStrength: 1.0, nowSeconds: 10.2, retentionSeconds: 0.5,
                out strength, out _), Is.True);
            Assert.That(strength, Is.EqualTo(1.0).Within(0.001));
        }

        [Test]
        public void LocalOnlyPolicy_SuppressesRemotePeersWhileAllowingLocalActor()
        {
            var gate = new ReplicatedFeedbackGate(capacity: 8, policy: RemoteFeedbackPolicy.LocalOnly);
            var source = new NetworkEntityKey(new NetEntityId(9ul), 1u);

            Assert.That(gate.TryAccept(
                epoch: 1u, eventId: 1u, source, ReplicatedFeedbackAudience.RemotePeer,
                rawStrength: 1.0, nowSeconds: 1.0, retentionSeconds: 0.25,
                out _, out _), Is.False);

            Assert.That(gate.TryAccept(
                epoch: 1u, eventId: 2u, source, ReplicatedFeedbackAudience.LocalActor,
                rawStrength: 0.8, nowSeconds: 1.0, retentionSeconds: 0.25,
                out double strength, out _), Is.True);
            Assert.That(strength, Is.EqualTo(0.8).Within(0.001));
        }

        [Test]
        public void OptimisticHitConfirmReconciler_DeduplicatesPredictedAndAuthorityHits()
        {
            var reconciler = new OptimisticHitConfirmReconciler(retentionSeconds: 0.5);
            reconciler.BeginEpoch(1u);
            var target = new NetworkEntityKey(new NetEntityId(7ul), 1u);

            Assert.That(reconciler.TryRegisterLocalContact(1u, causalId: 100u, target, nowSeconds: 1.0), Is.True);
            Assert.That(reconciler.TryRegisterLocalContact(1u, causalId: 100u, target, nowSeconds: 1.01), Is.False);

            Assert.That(reconciler.ConfirmAuthorityHit(1u, 100u, target, nowSeconds: 1.08),
                Is.EqualTo(OptimisticHitConfirmOutcome.ConfirmedAlreadyPredicted));
            Assert.That(reconciler.ConfirmAuthorityHit(1u, 100u, target, nowSeconds: 1.09),
                Is.EqualTo(OptimisticHitConfirmOutcome.DuplicateIgnored));

            Assert.That(reconciler.ConfirmAuthorityHit(1u, 101u, target, nowSeconds: 1.10),
                Is.EqualTo(OptimisticHitConfirmOutcome.ConfirmedUnpredicted));

            Assert.That(reconciler.TryRegisterLocalContact(1u, causalId: 102u, target, nowSeconds: 1.10), Is.True);
            Assert.That(reconciler.PruneExpired(2.0), Is.GreaterThanOrEqualTo(1));
            Assert.That(reconciler.ExpiredMissCount, Is.EqualTo(1u));
        }
    }
}
#endif
