using NUnit.Framework;

namespace ZeroEngine.Combat.Tests
{
    public sealed class CooperationSessionTests
    {
        private static CooperationSession<int> Prepare(CooperationMode mode)
        {
            return new CooperationSession<int>(41, mode, 10, new[]
            {
                new CooperationMember<int>(10, 100),
                new CooperationMember<int>(20, 200)
            }, now: 0, prepareTimeout: 5, executeTimeout: 3);
        }

        [Test]
        public void SynchronizedReleaseRequiresRealEntriesAndBothReadinessReceipts()
        {
            var session = Prepare(CooperationMode.Synchronized);
            Assert.That(session.Ready(41, 10, 30, 1), Is.EqualTo(CooperationResult.WrongExecution));
            Assert.That(session.Entered(41, 10, 100, 30, 1), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Entered(41, 20, 201, 31, 1), Is.EqualTo(CooperationResult.WrongRequest));
            Assert.That(session.Entered(41, 20, 200, 31, 1), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Ready(41, 10, 30, 2), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Ready(41, 10, 30, 2), Is.EqualTo(CooperationResult.ObsoleteSequence));
            Assert.That(session.TryRelease(2), Is.False);
            Assert.That(session.Ready(41, 20, 31, 2), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.TryRelease(2), Is.True);
            Assert.That(session.TryRelease(2), Is.False);
            Assert.That(session.Finished(41, 20, 31, 3), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Phase, Is.EqualTo(CooperationPhase.Executing));
            Assert.That(session.Finished(41, 10, 30, 3), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Phase, Is.EqualTo(CooperationPhase.Completed));
        }

        [Test]
        public void FollowUpWaitsForLeadEffectAndRetainsTheLeadCompletion()
        {
            var session = Prepare(CooperationMode.FollowUp);
            Assert.That(session.Entered(41, 10, 100, 30, 1), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Entered(41, 20, 200, 31, 1), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Ready(41, 10, 30, 2), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Ready(41, 20, 31, 2), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.TryRelease(1), Is.False);
            Assert.That(session.LeadEffect(41, 20, 31, 3), Is.EqualTo(CooperationResult.WrongPhase));
            Assert.That(session.LeadEffect(41, 10, 30, 3), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Finished(41, 10, 30, 4), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Phase, Is.EqualTo(CooperationPhase.Preparing));
            Assert.That(session.TryRelease(1), Is.True);
            Assert.That(session.Finished(41, 20, 31, 3), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Phase, Is.EqualTo(CooperationPhase.Completed));
        }

        [Test]
        public void GameClockExpiryCancelsOnceAndDropsLateReceipts()
        {
            var session = Prepare(CooperationMode.Synchronized);
            Assert.That(session.Entered(40, 10, 100, 30, 1), Is.EqualTo(CooperationResult.WrongSession));
            Assert.That(session.Entered(41, 10, 100, 30, 1), Is.EqualTo(CooperationResult.Accepted));
            Assert.That(session.Expire(4), Is.False);
            Assert.That(session.Expire(4), Is.False);
            Assert.That(session.Expire(5), Is.True);
            Assert.That(session.Expire(6), Is.False);
            Assert.That(session.CancelReason, Is.EqualTo(CooperationCancelReason.ReadinessTimeout));
            Assert.That(session.Ready(41, 10, 30, 2), Is.EqualTo(CooperationResult.WrongPhase));
            Assert.That(session.Cancel(CooperationCancelReason.EncounterEnded), Is.False);
        }
    }
}