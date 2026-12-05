using System;
using NUnit.Framework;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class StateIntentFrameTests
    {
        private static readonly StateIntentStamp Stamp = new(1, 2, 10);

        [Test]
        public void ChoosesByLayerPriorityAndAuthoredOrderRegardlessOfArrival()
        {
            var offers = new[]
            {
                new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Base, -100, 0, "navigation", 10),
                new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Tactics, 30, 0, "approach", 20),
                new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Emergency, 99, 0, "lower-priority-dodge", 30),
                new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Emergency, 5, 2, "later-configured-dodge", 40),
                new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Emergency, 5, 1, "first-configured-dodge", 0)
            };
            for (int direction = -1; direction <= 1; direction += 2)
            {
                var frame = new StateIntentFrame<int>(2);
                frame.Begin(Stamp, true);
                for (int i = 0; i < offers.Length; i++) frame.Submit(offers[direction > 0 ? i : offers.Length - 1 - i]);
                frame.Seal();
                Assert.That(frame.Read(0).HasValue, Is.True);
                Assert.That(frame.Read(0).Value, Is.Zero);
                Assert.That(frame.Read(0).Source, Is.EqualTo("first-configured-dodge"));
                Assert.That(frame.Read(1).Decision, Is.EqualTo(StateIntentDecision.Neutral));
            }
        }

        [Test]
        public void AValidHolderSurvivesAnEmergencyProposalAndHardConstraintsStillApply()
        {
            var frame = new StateIntentFrame<int>(2);
            frame.Begin(Stamp, true);
            frame.Retain(0, 1, "charge");
            frame.Retain(1, 2, "movement");
            frame.Submit(new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Emergency, -5, 2, "emergency release", 0));
            frame.Block(1);
            frame.Seal();
            Assert.That(frame.Read(0).Value, Is.EqualTo(1));
            Assert.That(frame.Read(0).Decision, Is.EqualTo(StateIntentDecision.Held));
            Assert.That(frame.Read(1).Decision, Is.EqualTo(StateIntentDecision.Blocked));
            Assert.Throws<InvalidOperationException>(() => frame.Block(0));
        }

        [Test]
        public void CompletedHandoffDropsThePreviousDriverAndUsesFreshStepInputs()
        {
            var frame = new StateIntentFrame<int>(2);
            frame.Begin(Stamp, true);
            frame.Retain(0, 1, "AI hold");
            frame.Seal();
            var next = new StateIntentStamp(Stamp.Activation, Stamp.Driver + 1, Stamp.Step + 1);
            frame.Begin(next, true);
            Assert.That(frame.Submit(new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Base, 0, 0, "old AI", 2)),
                Is.EqualTo(StateIntentSubmission.Stale));
            Assert.That(frame.Submit(new StateIntentProposal<int>(next, 1, StateIntentLayer.Base, 0, 0, "input", 3)),
                Is.EqualTo(StateIntentSubmission.Accepted));
            frame.Seal();
            Assert.That(frame.Read(0).HasValue, Is.False);
            Assert.That(frame.Read(1).Value, Is.EqualTo(3));
            Assert.Throws<InvalidOperationException>(() => frame.Begin(next, true));
        }

        [Test]
        public void StaleActivationCannotEraseTheCurrentIntentFrame()
        {
            var frame = new StateIntentFrame<int>(1);
            frame.Begin(Stamp, true);
            frame.Retain(0, 7, "current");
            var older = new StateIntentStamp(Stamp.Activation - 1, Stamp.Driver, Stamp.Step + 1);
            Assert.Throws<InvalidOperationException>(() => frame.Begin(older, true));
            var olderDriver = new StateIntentStamp(Stamp.Activation, Stamp.Driver - 1, Stamp.Step + 1);
            Assert.Throws<InvalidOperationException>(() => frame.Begin(olderDriver, true));

            frame.Seal();
            Assert.That(frame.Read(0).Value, Is.EqualTo(7));
            var newer = new StateIntentStamp(Stamp.Activation + 1, Stamp.Driver, 0);
            frame.Begin(newer, true);
            frame.Seal();
            Assert.That(frame.Read(0).HasValue, Is.False);
        }

        [Test]
        public void ConsumesExplicitRejectedAttemptEdgesOnceAndLeavesContinuousInputAvailable()
        {
            var frame = new StateIntentFrame<int>(3);
            frame.Begin(Stamp, true);
            frame.Submit(new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Base, 0, 0, "movement", -1));
            frame.Submit(new StateIntentProposal<int>(Stamp, 1, StateIntentLayer.Base, 0, 1, "dash pressed", 1));
            frame.Submit(new StateIntentProposal<int>(Stamp, 2, StateIntentLayer.Base, 0, 2, "jump pressed", 1));
            frame.Seal();
            Assert.That(frame.TryConsumeEdge(1, out _), Is.True);
            Assert.That(frame.TryConsumeEdge(2, out _), Is.True);
            Assert.That(frame.TryConsumeEdge(1, out _), Is.False);
            Assert.That(frame.Read(2).Decision, Is.EqualTo(StateIntentDecision.Consumed));
            Assert.That(frame.Read(0).Value, Is.EqualTo(-1));
        }

        [Test]
        public void DistinguishesDuplicateAndConflictingConfigurationAndDeniesUnauthorisedInput()
        {
            var frame = new StateIntentFrame<int>(1);
            frame.Begin(Stamp, true);
            var first = new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Base, 0, 0, "first", 4);
            Assert.That(frame.Submit(first), Is.EqualTo(StateIntentSubmission.Accepted));
            Assert.That(frame.Submit(first), Is.EqualTo(StateIntentSubmission.Duplicate));
            Assert.That(frame.Submit(new StateIntentProposal<int>(Stamp, 0, StateIntentLayer.Base, 0, 0, "second", 5)),
                Is.EqualTo(StateIntentSubmission.Conflict));
            frame.Seal();
            Assert.That(frame.Read(0).Decision, Is.EqualTo(StateIntentDecision.ConflictingOrder));
            var next = new StateIntentStamp(Stamp.Activation, Stamp.Driver, Stamp.Step + 1);
            frame.Begin(next, false);
            Assert.That(frame.Submit(new StateIntentProposal<int>(next, 0, StateIntentLayer.Base, 0, 0, "first", 4)),
                Is.EqualTo(StateIntentSubmission.Unauthorised));
            frame.Seal();
            Assert.That(frame.Read(0).Decision, Is.EqualTo(StateIntentDecision.Unauthorised));
            Assert.That(frame.TryConsumeEdge(0, out _), Is.False);
        }
    }
}
