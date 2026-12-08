using System;
using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class SnapshotTransferTrackerTests
    {
        [Test]
        public void OnlyTheExactConnectionAndSnapshotIdentifyTheCurrentTransfer()
        {
            var tracker = new SnapshotTransferTracker<string, string>();
            var oldSnapshot = new RecoverySnapshotId("old");
            var newSnapshot = new RecoverySnapshotId("new");
            var old = tracker.Begin("player-a", 3, oldSnapshot, "superseded");
            var other = tracker.Begin("player-b", 4, new RecoverySnapshotId("other"), "superseded");
            var current = tracker.Begin("player-a", 5, newSnapshot, "superseded");

            Assert.That(old.SnapshotApplied.Result, Is.EqualTo("superseded"));
            Assert.That(old.CatchupApplied.Result, Is.EqualTo("superseded"));
            Assert.That(other.SnapshotApplied.IsCompleted, Is.False);
            Assert.That(tracker.TryFind(3, oldSnapshot, out _), Is.False);
            Assert.That(tracker.TryFind(3, newSnapshot, out _), Is.False);
            Assert.That(tracker.TryFind(5, newSnapshot, out var found), Is.True);
            Assert.That(found, Is.SameAs(current));
            Assert.That(tracker.Complete(old), Is.False);
            Assert.That(tracker.IsCurrent(current), Is.True);
        }

        [Test]
        public void AnActiveConnectionSnapshotPairCannotBeReused()
        {
            var tracker = new SnapshotTransferTracker<string, string>();
            var snapshot = new RecoverySnapshotId("same");
            var before = tracker.Begin("first", 3, snapshot, "superseded");

            Assert.Throws<InvalidOperationException>(() => tracker.Begin("second", 3, snapshot, "superseded"));

            Assert.That(tracker.TryFind(3, snapshot, out var current), Is.True);
            Assert.That(current, Is.SameAs(before));
            Assert.That(before.SnapshotApplied.IsCompleted, Is.False);
        }

        [Test]
        public void CatchupCanOnlyCompleteAfterAnAcceptedSnapshotAndItsOwnSend()
        {
            var tracker = new SnapshotTransferTracker<string, string>();
            var current = tracker.Begin("player", 3, new RecoverySnapshotId("snap"), "superseded");

            Assert.That(current.TryAcknowledgeCatchup("early"), Is.False);
            Assert.That(current.TryMarkCatchupSent(), Is.False);
            Assert.That(current.TryAcknowledgeSnapshot("applied", true), Is.True);
            Assert.That(current.TryAcknowledgeSnapshot("duplicate rejection", false), Is.False);
            Assert.That(current.TryAcknowledgeCatchup("early"), Is.False);
            Assert.That(current.TryMarkCatchupSent(), Is.True);
            Assert.That(current.TryMarkCatchupSent(), Is.False);
            Assert.That(current.TryAcknowledgeCatchup("caught up"), Is.True);
            Assert.That(current.TryAcknowledgeCatchup("duplicate"), Is.False);
            Assert.That(current.SnapshotApplied.Result, Is.EqualTo("applied"));
            Assert.That(current.CatchupApplied.Result, Is.EqualTo("caught up"));
            Assert.That(tracker.Complete(current), Is.True);
        }

        [Test]
        public void EndSessionReleasesEachCurrentTransferWithoutChangingCompletedAcknowledgements()
        {
            var tracker = new SnapshotTransferTracker<string, string>();
            var first = tracker.Begin("player-a", 3, new RecoverySnapshotId("a"), "superseded");
            var second = tracker.Begin("player-b", 4, new RecoverySnapshotId("b"), "superseded");
            Assert.That(first.TryAcknowledgeSnapshot("applied", true), Is.True);

            tracker.CancelAll("session ended");

            Assert.That(tracker.IsCurrent(first), Is.False);
            Assert.That(tracker.IsCurrent(second), Is.False);
            Assert.That(first.SnapshotApplied.Result, Is.EqualTo("applied"));
            Assert.That(first.CatchupApplied.Result, Is.EqualTo("session ended"));
            Assert.That(second.SnapshotApplied.Result, Is.EqualTo("session ended"));
            Assert.That(second.CatchupApplied.Result, Is.EqualTo("session ended"));
        }
    }
}
