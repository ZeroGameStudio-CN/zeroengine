using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Recovery;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests
{
    [TestFixture]
    public sealed class Wave1CRoomTransitionConvergenceTests
    {
        private static RoomTransitionIdentity MakeIdentity(uint epoch, string id, ulong seq) =>
            new(new SessionId("sess-w1c"), epoch, id, seq);

        [Test]
        public void PrepareTimeout_MarkUnresponsiveGuestsDormant_UnblocksHostCheckpoint()
        {
            var controller = new RoomTransitionSessionController();
            var proposal = new RoomTransitionProposal(MakeIdentity(1u, "tx-1", 10ul), "Room_A", contentFingerprint: 0xABCDEF01ul);

            Assert.IsTrue(controller.TryBeginPrepare(proposal, new[] { "host", "guest-1", "guest-2" }, nowSeconds: 100d, prepareTimeoutSeconds: 15d, out var err));
            Assert.AreEqual(RoomTransitionError.None, err);
            Assert.IsTrue(controller.TryAcknowledgePrepare(1u, "tx-1", "host", 0xABCDEF01ul, out _));
            Assert.IsFalse(controller.CanWriteCheckpoint);

            var dormant = new List<string>();
            Assert.IsTrue(controller.Tick(116d, PrepareTimeoutPolicy.MarkUnresponsiveGuestsDormant, "host", dormant, out var timedOutReason));
            Assert.AreEqual(RoomTransitionAbortReason.None, timedOutReason);
            Assert.AreEqual(2, dormant.Count);
            Assert.AreEqual(2, controller.DormantCount);
            Assert.AreEqual(1, controller.ActiveCount);
            Assert.IsTrue(controller.CanWriteCheckpoint, "Once unresponsive guests are dormant and host is ready, checkpoint write must proceed.");
        }

        [Test]
        public void PrepareAck_ContentFingerprintMismatch_RecordsNegativeAckAndFailsClosed()
        {
            var controller = new RoomTransitionSessionController();
            var proposal = new RoomTransitionProposal(MakeIdentity(1u, "tx-2", 11ul), "Room_B", contentFingerprint: 0x11223344ul);

            Assert.IsTrue(controller.TryBeginPrepare(proposal, new[] { "host", "guest-1" }, nowSeconds: 10d, prepareTimeoutSeconds: 15d, out _));
            Assert.IsFalse(controller.TryAcknowledgePrepare(1u, "tx-2", "guest-1", 0x99999999ul, out var err));
            Assert.AreEqual(RoomTransitionError.ContentFingerprintMismatch, err);
            Assert.AreEqual(RoomTransitionPhase.Failed, controller.Phase);
            Assert.AreEqual(RoomTransitionAbortReason.ContentFingerprintMismatch, controller.LastAbortReason);
            Assert.AreEqual("ContentFingerprintMismatch", controller.LastNegativeAckReason);
        }

        [Test]
        public void UncommittedCheckpointRollback_PreservesLastCommittedAuthorityAndAllowsRetry()
        {
            var controller = new RoomTransitionSessionController();
            var first = new RoomTransitionProposal(MakeIdentity(1u, "tx-1", 5ul), "Room_1");
            Assert.IsTrue(controller.TryBeginPrepare(first, new[] { "host" }, 0d, 10d, out _));
            Assert.IsTrue(controller.TryAcknowledgePrepare(1u, "tx-1", "host", out _));
            Assert.IsTrue(controller.TryBeginCheckpoint(1u, "tx-1", out _));
            Assert.IsTrue(controller.TryMarkCheckpointWritten(1u, "tx-1", 5ul, out _));
            Assert.IsTrue(controller.TryCommit(1u, "tx-1", 5ul, out _));
            Assert.AreEqual(5ul, controller.LastCommittedSequence);

            var second = new RoomTransitionProposal(MakeIdentity(1u, "tx-2", 6ul), "Room_2");
            Assert.IsTrue(controller.TryBeginPrepare(second, new[] { "host" }, 20d, 10d, out _));
            Assert.IsTrue(controller.TryAcknowledgePrepare(1u, "tx-2", "host", out _));
            Assert.IsTrue(controller.TryBeginCheckpoint(1u, "tx-2", out _));
            Assert.IsTrue(controller.TryRollbackUncommittedCheckpoint(1u, "tx-2", out var rollbackErr));
            Assert.AreEqual(RoomTransitionError.None, rollbackErr);
            Assert.AreEqual(RoomTransitionPhase.Failed, controller.Phase);
            Assert.AreEqual(RoomTransitionAbortReason.UncommittedCheckpointRolledBack, controller.LastAbortReason);
            Assert.AreEqual(5ul, controller.LastCommittedSequence, "Uncommitted rollback must not advance committed sequence.");

            var retry = new RoomTransitionProposal(MakeIdentity(1u, "tx-2-retry", 6ul), "Room_2");
            Assert.IsTrue(controller.TryBeginPrepare(retry, new[] { "host" }, 25d, 10d, out var retryErr));
            Assert.AreEqual(RoomTransitionError.None, retryErr);
        }

        [Test]
        public void ReplicatedPresentationLease_RestoresBaselineOnReleaseAndPoolReuse()
        {
            var lease = new ReplicatedPresentationLease<string>();
            uint gen1 = lease.Acquire("Idle_Baseline");
            Assert.IsTrue(lease.IsActive);

            // Re-acquiring while active preserves the original baseline and advances generation.
            uint gen2 = lease.Acquire("Attack_Override");
            Assert.Greater(gen2, gen1);
            Assert.IsFalse(lease.TryRelease(gen1, out _), "Stale generation must not release newer lease.");

            Assert.IsTrue(lease.TryRelease(gen2, out string restored));
            Assert.AreEqual("Idle_Baseline", restored);
            Assert.IsFalse(lease.IsActive);

            // Pool reuse while active force-restores baseline and invalidates prior generation token.
            uint gen3 = lease.Acquire("Run_Baseline");
            Assert.IsTrue(lease.TryResetForPoolReuse(out string poolRestored));
            Assert.AreEqual("Run_Baseline", poolRestored);
            Assert.IsFalse(lease.IsActive);
            Assert.IsFalse(lease.TryRelease(gen3, out _));
        }
    }
}
