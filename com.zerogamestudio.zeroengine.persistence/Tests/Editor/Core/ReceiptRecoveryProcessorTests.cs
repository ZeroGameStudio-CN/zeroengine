using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class ReceiptRecoveryProcessorTests
    {
        [Test]
        public void AFailedInboxTransitionLeavesOnlyTheEarlierRevisionMarkedRecovered()
        {
            var granted = new HashSet<string>();
            var persisted = new List<string>();
            int rewardCount = 0;
            ReceiptRecoveryStepResult Commit(string id)
            {
                if (granted.Add(id))
                    rewardCount++;
                return ReceiptRecoveryStepResult.Complete();
            }

            ReceiptRecoveryResult first = ReceiptRecoveryProcessor<string>.Recover(new[] { "a", "b", "c" }, 1,
                Commit, (id, revision) =>
                {
                    if (id == "b")
                        return ReceiptRecoveryStepResult.Fail("write failed");
                    persisted.Add(id + ":" + revision);
                    return ReceiptRecoveryStepResult.Complete();
                });
            Assert.That(first.Succeeded, Is.False);
            Assert.That(first.RecoveredCount, Is.EqualTo(1));
            Assert.That(first.PersistedRevision, Is.EqualTo(2UL));
            Assert.That(first.Message, Is.EqualTo("write failed"));
            Assert.That(persisted, Is.EqualTo(new[] { "a:2" }));
            Assert.That(rewardCount, Is.EqualTo(2));

            ReceiptRecoveryResult retry = ReceiptRecoveryProcessor<string>.Recover(new[] { "b", "c" },
                first.PersistedRevision, Commit, (id, revision) =>
                {
                    persisted.Add(id + ":" + revision);
                    return ReceiptRecoveryStepResult.Complete();
                });
            Assert.That(retry.Succeeded, Is.True);
            Assert.That(retry.RecoveredCount, Is.EqualTo(2));
            Assert.That(retry.PersistedRevision, Is.EqualTo(4UL));
            Assert.That(rewardCount, Is.EqualTo(3));
            Assert.That(persisted, Is.EqualTo(new[] { "a:2", "b:3", "c:4" }));
        }

        [Test]
        public void ExhaustedRevisionNeverCallsTheGameCommitter()
        {
            ReceiptRecoveryResult result = ReceiptRecoveryProcessor<string>.Recover(new[] { "pending" }, ulong.MaxValue,
                _ => throw new AssertionException("No revision can record this commit."),
                (_, _) => throw new AssertionException("No transition is admissible."));
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RecoveredCount, Is.Zero);
            Assert.That(result.PersistedRevision, Is.EqualTo(ulong.MaxValue));
            Assert.That(result.Message, Is.EqualTo("receipt_recovery.revision_exhausted"));
        }

        [Test]
        public void FailedRewardCommitNeverPublishesOrAdvancesTheInbox()
        {
            ReceiptRecoveryResult result = ReceiptRecoveryProcessor<string>.Recover(new[] { "pending" }, 4,
                _ => ReceiptRecoveryStepResult.Fail("save failed"),
                (_, _) => throw new AssertionException("A failed reward is not recorded."));
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.RecoveredCount, Is.Zero);
            Assert.That(result.PersistedRevision, Is.EqualTo(4UL));
            Assert.That(result.Message, Is.EqualTo("save failed"));
        }
    }
}
