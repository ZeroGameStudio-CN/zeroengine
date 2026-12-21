using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class WorldPresentationReplicatorTests
    {
        private sealed class FakeTransport : IWorldPresentationTransport
        {
            public readonly List<(WorldPresentationBatch Batch, WorldPresentationReliability Reliability)> Sent =
                new List<(WorldPresentationBatch, WorldPresentationReliability)>();

            public void SendBatch(in WorldPresentationBatch batch, WorldPresentationReliability reliability) =>
                Sent.Add((batch, reliability));
        }

        private sealed class FakeSink : IWorldPresentationSink
        {
            public readonly HashSet<WorldPresentationAnchor> UnreadyAnchors = new HashSet<WorldPresentationAnchor>();
            public readonly List<(WorldPresentationCue Cue, float Elapsed, uint AdoptedViewId)> PlayedCues =
                new List<(WorldPresentationCue, float, uint)>();
            public readonly Dictionary<uint, WorldPresentationLeaseSnapshot> ActiveLeases =
                new Dictionary<uint, WorldPresentationLeaseSnapshot>();
            public readonly List<uint> EndedLeases = new List<uint>();
            public readonly List<uint> CancelledPredictions = new List<uint>();
            public readonly HashSet<uint> AlivePredictionViews = new HashSet<uint>();
            public bool FailNextCuePlayback;
            public int ClearCount;

            public bool IsAnchorReady(WorldPresentationAnchor anchor) =>
                !anchor.IsAttached || !UnreadyAnchors.Contains(anchor);

            public bool TryPlayCue(in WorldPresentationCue cue, float elapsedSeconds, uint adoptedPredictionViewId)
            {
                if (FailNextCuePlayback)
                {
                    FailNextCuePlayback = false;
                    return false;
                }

                PlayedCues.Add((cue, elapsedSeconds, adoptedPredictionViewId));
                return true;
            }

            public bool TryApplyLease(in WorldPresentationLeaseSnapshot lease, float elapsedSeconds)
            {
                ActiveLeases[lease.InstanceId] = lease;
                return true;
            }

            public void EndLease(uint instanceId, in WorldPresentationLeaseSnapshot terminal)
            {
                ActiveLeases.Remove(instanceId);
                EndedLeases.Add(instanceId);
            }

            public void CancelPredictionView(uint localViewId)
            {
                AlivePredictionViews.Remove(localViewId);
                CancelledPredictions.Add(localViewId);
            }

            public bool IsPredictionViewAlive(uint localViewId) => AlivePredictionViews.Contains(localViewId);

            public void ClearAll()
            {
                ActiveLeases.Clear();
                ClearCount++;
            }
        }

        [Test]
        public void Cues_SplitByReliability_NeverEnterBaselines_AndDeduplicateByEventId()
        {
            var authTransport = new FakeTransport();
            var authSink = new FakeSink();
            var authority = new WorldPresentationReplicator(authTransport, authSink);
            authority.Configure(epoch: 3u, isAuthority: true, enabled: true, authorityTick: 100u);

            var clientTransport = new FakeTransport();
            var clientSink = new FakeSink();
            var client = new WorldPresentationReplicator(clientTransport, clientSink);
            client.Configure(epoch: 3u, isAuthority: false, enabled: true);

            // Cosmetic unreliable hit blood + Critical reliable ultimate burst
            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/hit_blood", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    priority: WorldPresentationPriority.Cosmetic, reliability: WorldPresentationReliability.Unreliable),
                100u, out uint hitId, out var r1), Is.True);
            Assert.That(r1, Is.EqualTo(WorldPresentationRejectReason.None));

            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/ult_burst", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    priority: WorldPresentationPriority.Critical, reliability: WorldPresentationReliability.Reliable),
                100u, out uint ultId, out var r2), Is.True);
            Assert.That(r2, Is.EqualTo(WorldPresentationRejectReason.None));
            Assert.That(ultId, Is.Not.EqualTo(hitId));

            authority.Flush(100u);
            Assert.That(authTransport.Sent.Count, Is.EqualTo(2));
            Assert.That(authTransport.Sent[0].Reliability, Is.EqualTo(WorldPresentationReliability.Reliable));
            Assert.That(authTransport.Sent[0].Batch.Cues.Length, Is.EqualTo(1));
            Assert.That(authTransport.Sent[0].Batch.Cues[0].RecipeId, Is.EqualTo("vfx/ult_burst"));
            Assert.That(authTransport.Sent[1].Reliability, Is.EqualTo(WorldPresentationReliability.Unreliable));
            Assert.That(authTransport.Sent[1].Batch.Cues.Length, Is.EqualTo(1));
            Assert.That(authTransport.Sent[1].Batch.Cues[0].RecipeId, Is.EqualTo("vfx/hit_blood"));

            // Baseline must NEVER replay one-shot cues
            authority.FlushBaseline(105u);
            Assert.That(authTransport.Sent.Count, Is.EqualTo(3));
            Assert.That(authTransport.Sent[2].Batch.IsBaseline, Is.True);
            Assert.That(authTransport.Sent[2].Batch.Cues.Length, Is.EqualTo(0));

            // Deliver both cues plus duplicate delivery of the reliable cue
            client.ReceiveBatch(authTransport.Sent[0].Batch);
            client.ReceiveBatch(authTransport.Sent[0].Batch);
            client.ReceiveBatch(authTransport.Sent[1].Batch);
            client.Step(0.016f, 1.0f, 102u, 1f / 60f);

            Assert.That(clientSink.PlayedCues.Count, Is.EqualTo(2));
            var clientDiag = client.CaptureDiagnostics();
            Assert.That(clientDiag.CuesPlayed, Is.EqualTo(2));
            Assert.That(clientDiag.RejectedDuplicateOrStale, Is.EqualTo(1));
        }

        [Test]
        public void CueBudget_EvictsLowerPriorityCosmeticBeforeRejectingCriticalUltBurst()
        {
            var transport = new FakeTransport();
            var authority = new WorldPresentationReplicator(
                transport,
                new FakeSink(),
                new WorldPresentationReplicatorOptions { MaximumCuesPerFlush = 2 });
            authority.Configure(epoch: 1u, isAuthority: true, enabled: true);

            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/blood_1", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    priority: WorldPresentationPriority.Cosmetic, reliability: WorldPresentationReliability.Unreliable),
                10u, out _, out _), Is.True);
            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/blood_2", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    priority: WorldPresentationPriority.Cosmetic, reliability: WorldPresentationReliability.Unreliable),
                10u, out _, out _), Is.True);

            // Third cosmetic hits budget
            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/blood_3", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    priority: WorldPresentationPriority.Cosmetic, reliability: WorldPresentationReliability.Unreliable),
                10u, out _, out var cosmeticReject), Is.False);
            Assert.That(cosmeticReject, Is.EqualTo(WorldPresentationRejectReason.BudgetExceeded));

            // Critical ultimate burst evicts a cosmetic cue and succeeds
            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/ult_burst", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    priority: WorldPresentationPriority.Critical, reliability: WorldPresentationReliability.Reliable),
                10u, out _, out var critReject), Is.True);
            Assert.That(critReject, Is.EqualTo(WorldPresentationRejectReason.None));

            authority.Flush(10u);
            Assert.That(transport.Sent.Count, Is.EqualTo(2));
            Assert.That(transport.Sent[0].Batch.Cues[0].RecipeId, Is.EqualTo("vfx/ult_burst"));
            Assert.That(transport.Sent[1].Batch.Cues.Length, Is.EqualTo(1));
        }

        [Test]
        public void Leases_SupportOutOfOrderUpdates_LateJoinBaseline_AndProtectNewerDeltaAcrossBaseline()
        {
            var authTransport = new FakeTransport();
            var authority = new WorldPresentationReplicator(authTransport, new FakeSink());
            authority.Configure(epoch: 5u, isAuthority: true, enabled: true);

            var clientSink = new FakeSink();
            var client = new WorldPresentationReplicator(new FakeTransport(), clientSink);
            client.Configure(epoch: 5u, isAuthority: false, enabled: true);

            Assert.That(authority.TryBeginLease(
                new WorldPresentationLeaseRequest("vfx/aura_a", WorldPresentationPose.Identity, WorldPresentationAnchor.ForActor(1)),
                20u, out uint leaseA, out _), Is.True);
            authority.Flush(20u);
            var beginABatch = authTransport.Sent[0].Batch;

            // Update A and start B
            Assert.That(authority.TryUpdateLease(leaseA, 22u,
                new WorldPresentationPose(5f, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f),
                WorldPresentationAnchor.ForActor(1), 0.1f, 1f, WorldPresentationFlags.None,
                out _, reliability: WorldPresentationReliability.Unreliable), Is.True);
            Assert.That(authority.TryBeginLease(
                new WorldPresentationLeaseRequest("vfx/aura_b", WorldPresentationPose.Identity, WorldPresentationAnchor.ForActor(2)),
                22u, out uint leaseB, out _), Is.True);
            authority.Flush(22u);
            // Sent[1] = Reliable Begin B (seq 2), Sent[2] = Unreliable Change A (seq 3)
            var beginBBatch = authTransport.Sent[1].Batch;
            var changeABatch = authTransport.Sent[2].Batch;

            // Emit baseline BEFORE B was ended, then end A, then deliver B delta AFTER baseline to verify protection
            authority.FlushBaseline(24u);
            var baselineBatch = authTransport.Sent[3].Batch; // seq 4, contains A & B

            // Simulate a newer lease C born at seq 5, delivered BEFORE baseline seq 4 arrives out of order
            Assert.That(authority.TryBeginLease(
                new WorldPresentationLeaseRequest("vfx/aura_c", WorldPresentationPose.Identity, WorldPresentationAnchor.ForActor(3)),
                25u, out uint leaseC, out _), Is.True);
            authority.Flush(25u);
            var beginCBatch = authTransport.Sent[4].Batch; // seq 5

            // Deliver seq 1 (A), seq 3 (Change A), seq 5 (C), THEN seq 4 (baseline with A+B, missing C)
            client.ReceiveBatch(beginABatch);
            client.ReceiveBatch(changeABatch);
            client.ReceiveBatch(beginCBatch);
            client.ReceiveBatch(baselineBatch);
            client.Step(0.016f, 1.0f, 26u, 1f / 60f);

            // Both baseline B AND newer delta C must survive; A has latest posX=5
            Assert.That(clientSink.ActiveLeases.ContainsKey(leaseA), Is.True);
            Assert.That(clientSink.ActiveLeases.ContainsKey(leaseB), Is.True);
            Assert.That(clientSink.ActiveLeases.ContainsKey(leaseC), Is.True);
            Assert.That(clientSink.ActiveLeases[leaseA].Pose.PosX, Is.EqualTo(5f));

            // End A and ensure late stale updates for A cannot reopen it
            Assert.That(authority.EndLease(leaseA, 28u), Is.True);
            authority.Flush(28u);
            var endABatch = authTransport.Sent[5].Batch;
            client.ReceiveBatch(endABatch);
            client.Step(0.016f, 1.1f, 29u, 1f / 60f);
            Assert.That(clientSink.ActiveLeases.ContainsKey(leaseA), Is.False);
            Assert.That(clientSink.EndedLeases, Does.Contain(leaseA));

            // Re-sending stale change for ended leaseA is rejected
            client.ReceiveBatch(changeABatch);
            client.Step(0.016f, 1.2f, 30u, 1f / 60f);
            Assert.That(clientSink.ActiveLeases.ContainsKey(leaseA), Is.False);
        }

        [Test]
        public void Prediction_AdoptsFirstAuthorityCue_WithoutSwallowingSecondDistinctOccurrence()
        {
            var authTransport = new FakeTransport();
            var authority = new WorldPresentationReplicator(authTransport, new FakeSink());
            authority.Configure(epoch: 2u, isAuthority: true, enabled: true);

            var clientSink = new FakeSink();
            var client = new WorldPresentationReplicator(new FakeTransport(), clientSink);
            client.Configure(epoch: 2u, isAuthority: false, enabled: true);

            var cause = new WorldPresentationCause(actorId: 1, inputSequence: 77u, slot: 0, cue: 3);
            clientSink.AlivePredictionViews.Add(9001u);
            Assert.That(client.TryRegisterPrediction(1, in cause, "vfx/charge", localViewId: 9001u, nowSeconds: 1.0f), Is.True);

            // Two distinct authoritative occurrences sharing the same input/recipe (e.g. dual TCE triggers)
            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/charge", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    cause: cause, reliability: WorldPresentationReliability.Reliable),
                50u, out uint firstId, out _), Is.True);
            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/charge", WorldPresentationPose.Identity, WorldPresentationAnchor.None,
                    cause: cause, reliability: WorldPresentationReliability.Reliable),
                50u, out uint secondId, out _), Is.True);
            Assert.That(secondId, Is.Not.EqualTo(firstId));

            authority.Flush(50u);
            client.ReceiveBatch(authTransport.Sent[0].Batch);
            client.Step(0.016f, 1.05f, 51u, 1f / 60f);

            Assert.That(clientSink.PlayedCues.Count, Is.EqualTo(2));
            Assert.That(clientSink.PlayedCues[0].AdoptedViewId, Is.EqualTo(9001u));
            Assert.That(clientSink.PlayedCues[1].AdoptedViewId, Is.EqualTo(0u));
            Assert.That(client.CaptureDiagnostics().PredictionsConfirmed, Is.EqualTo(1));
        }

        [Test]
        public void WaitingCue_WaitsForAnchorThenPlays_OrTimesOutWithDistinctCounter()
        {
            var authTransport = new FakeTransport();
            var authority = new WorldPresentationReplicator(authTransport, new FakeSink());
            authority.Configure(epoch: 4u, isAuthority: true, enabled: true);

            var clientSink = new FakeSink();
            var client = new WorldPresentationReplicator(
                new FakeTransport(),
                clientSink,
                new WorldPresentationReplicatorOptions { AnchorWaitTimeoutSeconds = 0.5f });
            client.Configure(epoch: 4u, isAuthority: false, enabled: true);

            var readySoon = WorldPresentationAnchor.ForEntity(new NetworkEntityKey(new NetEntityId(10ul), 1u));
            var neverReady = WorldPresentationAnchor.ForEntity(new NetworkEntityKey(new NetEntityId(11ul), 1u));
            clientSink.UnreadyAnchors.Add(readySoon);
            clientSink.UnreadyAnchors.Add(neverReady);

            authority.TryEmitCue(new WorldPresentationCueRequest("vfx/a", WorldPresentationPose.Identity, readySoon, reliability: WorldPresentationReliability.Reliable), 10u, out _, out _);
            authority.TryEmitCue(new WorldPresentationCueRequest("vfx/b", WorldPresentationPose.Identity, neverReady, reliability: WorldPresentationReliability.Reliable), 10u, out _, out _);
            authority.Flush(10u);

            client.ReceiveBatch(authTransport.Sent[0].Batch);
            client.Step(0.1f, 1.0f, 11u, 1f / 60f);
            Assert.That(clientSink.PlayedCues.Count, Is.EqualTo(0));
            Assert.That(client.PendingCueCount, Is.EqualTo(2));

            clientSink.UnreadyAnchors.Remove(readySoon);
            client.Step(0.1f, 1.1f, 12u, 1f / 60f);
            Assert.That(clientSink.PlayedCues.Count, Is.EqualTo(1));
            Assert.That(clientSink.PlayedCues[0].Cue.RecipeId, Is.EqualTo("vfx/a"));

            client.Step(0.5f, 1.6f, 40u, 1f / 60f);
            Assert.That(client.PendingCueCount, Is.EqualTo(0));
            var diag = client.CaptureDiagnostics();
            Assert.That(diag.RejectedWaitTimedOut, Is.EqualTo(1));
            Assert.That(diag.LastFailureRecipe, Is.EqualTo("vfx/b"));
        }

        [Test]
        public void DisabledGate_RecordsExplicitGateRejectionAndSendsDisableBarrier()
        {
            var authTransport = new FakeTransport();
            var authority = new WorldPresentationReplicator(authTransport, new FakeSink());
            authority.Configure(epoch: 1u, isAuthority: true, enabled: false);

            Assert.That(authority.TryEmitCue(
                new WorldPresentationCueRequest("vfx/ult", WorldPresentationPose.Identity, WorldPresentationAnchor.None),
                1u, out _, out var reject), Is.False);
            Assert.That(reject, Is.EqualTo(WorldPresentationRejectReason.GateDisabled));
            Assert.That(authority.CaptureDiagnostics().RejectedByGate, Is.EqualTo(1));

            authority.Configure(epoch: 1u, isAuthority: true, enabled: true);
            authority.Configure(epoch: 1u, isAuthority: true, enabled: false, authorityTick: 5u);
            Assert.That(authTransport.Sent.Count, Is.EqualTo(1));
            Assert.That(authTransport.Sent[0].Batch.Enabled, Is.False);
        }
    }
}
