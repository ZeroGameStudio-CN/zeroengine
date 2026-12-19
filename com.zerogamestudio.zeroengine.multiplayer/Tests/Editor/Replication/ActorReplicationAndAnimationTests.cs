using NUnit.Framework;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.Replication
{
    [TestFixture]
    public sealed class ActorReplicationAndAnimationTests
    {
        [Test]
        public void AnimationPhaseController_DeadzoneCatchupHardResyncAndReconcileAntiReplay()
        {
            var ctrl = new ActorAnimationPhaseController();
            const int runHash = 1001;
            const int attackHash = 2002;

            var initial = MakeSnapshot(rev: 1u, epoch: 1u, actionSeq: 0u, hash: runHash, normTime: 0.2f, loop: true);
            var d1 = ctrl.Evaluate(in initial, currentLocalStateHash: 0, currentLocalNormalizedTime: 0f);
            Assert.That(d1.Action, Is.EqualTo(AnimationSyncAction.CrossFadeOrSnap));

            // Small phase drift (< 0.08) -> keep playing naturally
            var minorDrift = MakeSnapshot(rev: 2u, epoch: 1u, actionSeq: 0u, hash: runHash, normTime: 0.25f, loop: true);
            var d2 = ctrl.Evaluate(in minorDrift, currentLocalStateHash: runHash, currentLocalNormalizedTime: 0.21f);
            Assert.That(d2.Action, Is.EqualTo(AnimationSyncAction.KeepPlaying));
            Assert.That(d2.AdjustedPlaybackSpeed, Is.EqualTo(1f).Within(0.001f));

            // Medium phase drift (0.08..0.35) -> gentle speed catchup (1.15x)
            var medDrift = MakeSnapshot(rev: 3u, epoch: 1u, actionSeq: 0u, hash: runHash, normTime: 0.45f, loop: true);
            var d3 = ctrl.Evaluate(in medDrift, currentLocalStateHash: runHash, currentLocalNormalizedTime: 0.25f);
            Assert.That(d3.Action, Is.EqualTo(AnimationSyncAction.SpeedCatchup));
            Assert.That(d3.AdjustedPlaybackSpeed, Is.EqualTo(1.15f).Within(0.001f));

            // Large phase drift (>= 0.35) -> hard resync
            var bigDrift = MakeSnapshot(rev: 4u, epoch: 1u, actionSeq: 0u, hash: runHash, normTime: 0.80f, loop: false);
            var d4 = ctrl.Evaluate(in bigDrift, currentLocalStateHash: runHash, currentLocalNormalizedTime: 0.10f);
            Assert.That(d4.Action, Is.EqualTo(AnimationSyncAction.CrossFadeOrSnap));

            // Attack action triggered once; reconcile replay of same revision must NOT replay from frame 0
            var attack = MakeSnapshot(rev: 5u, epoch: 1u, actionSeq: 1u, hash: attackHash, normTime: 0.1f, loop: false, skipReconcile: true);
            var d5 = ctrl.Evaluate(in attack, currentLocalStateHash: runHash, currentLocalNormalizedTime: 0.8f);
            Assert.That(d5.Action, Is.EqualTo(AnimationSyncAction.CrossFadeOrSnap));
            Assert.That(d5.TriggerOneShotAction, Is.True);

            var reconcile = ctrl.Evaluate(in attack, currentLocalStateHash: attackHash, currentLocalNormalizedTime: 0.45f, isReconcileReplay: true);
            Assert.That(reconcile.Action, Is.EqualTo(AnimationSyncAction.KeepPlaying));
            Assert.That(reconcile.TriggerOneShotAction, Is.False);

            // Stale revision rejected
            var stale = MakeSnapshot(rev: 3u, epoch: 1u, actionSeq: 0u, hash: runHash, normTime: 0f, loop: true);
            Assert.That(ctrl.Evaluate(in stale, attackHash, 0.5f).Action, Is.EqualTo(AnimationSyncAction.IgnoreStale));

            // Epoch change with ActionTriggerSeq=0 resets old action trigger watermark so next epoch action 1 fires.
            var newEpochIdle = MakeSnapshot(rev: 1u, epoch: 2u, actionSeq: 0u, hash: runHash, normTime: 0f, loop: true);
            Assert.That(ctrl.Evaluate(in newEpochIdle, attackHash, 0.5f).TriggerOneShotAction, Is.False);
            Assert.That(ctrl.LastActionTriggerSeq, Is.EqualTo(0u));
            var newEpochAction1 = MakeSnapshot(rev: 2u, epoch: 2u, actionSeq: 1u, hash: attackHash, normTime: 0f, loop: false);
            Assert.That(ctrl.Evaluate(in newEpochAction1, runHash, 0f).TriggerOneShotAction, Is.True);
        }

        [Test]
        public void CombatReceiptLedger_DeduplicatesPerEpochAndResetsOnNewEpoch()
        {
            var ledger = new CombatReceiptLedger(capacity: 16);
            Assert.That(ledger.TryAdmit(1u, 1u), Is.True);
            Assert.That(ledger.TryAdmit(1u, 1u), Is.False, "Duplicate receipt in same epoch must be suppressed.");
            Assert.That(ledger.TryAdmit(1u, 2u), Is.True);

            // Advancing epoch resets ledger and accepts sequence 1 again; older epochs are rejected.
            Assert.That(ledger.TryAdmit(2u, 1u), Is.True);
            Assert.That(ledger.TryAdmit(1u, 99u), Is.False, "Stale epoch receipt must be rejected.");
            Assert.That(ledger.CurrentEpoch, Is.EqualTo(2u));
        }

        private static ActorAnimationSnapshot MakeSnapshot(
            uint rev, uint epoch, uint actionSeq, int hash, float normTime, bool loop, bool skipReconcile = false)
        {
            var flags = ActorAnimationTrackFlags.Visible;
            if (loop) flags |= ActorAnimationTrackFlags.Loop;
            if (skipReconcile) flags |= ActorAnimationTrackFlags.SkipReconcileReplay;
            return new ActorAnimationSnapshot
            {
                StateRevision = rev,
                Epoch = epoch,
                ActionTriggerSeq = actionSeq,
                PrimaryTrack = new ActorAnimationTrack
                {
                    StateOrClipHash = hash,
                    NormalizedTime = normTime,
                    PlaybackSpeed = 1f,
                    CrossFadeSeconds = 0.05f,
                    Flags = flags
                },
                OverrideTrack = new ActorAnimationTrack { PlaybackSpeed = 1f }
            };
        }
    }
}
