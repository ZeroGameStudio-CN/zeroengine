using System;
using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class RecoverySessionGateTests
    {
        [Test]
        public void DormantMemberAndDuplicateCompletionDoNotBlockTheActiveRoster()
        {
            var wait = new ActivePlayerWaitSet<string>(player => !string.IsNullOrWhiteSpace(player));
            wait.Reset(new[] { "host", "member-a", "member-b" });
            Assert.That(wait.TryMarkCompleted("host"), Is.True);
            Assert.That(wait.TryMarkCompleted("host"), Is.False);
            Assert.That(wait.TryMarkCompleted("member-a"), Is.True);
            Assert.That(wait.MarkDormant("member-b"), Is.True);
            Assert.That(wait.IsSatisfied, Is.True);
            Assert.That(wait.RequiredCount, Is.EqualTo(2));
            Assert.That(wait.TryMarkCompleted("member-b"), Is.False);
        }

        [Test]
        public void InvalidRosterDoesNotDiscardTheCurrentRosterOrItsCompletions()
        {
            var wait = new ActivePlayerWaitSet<string>(player => !string.IsNullOrWhiteSpace(player));
            wait.Reset(new[] { "host", "member" });
            Assert.That(wait.TryMarkCompleted("host"), Is.True);

            Assert.Throws<ArgumentException>(() => wait.Reset(new[] { "replacement", "replacement" }));

            Assert.That(wait.RequiredCount, Is.EqualTo(2));
            Assert.That(wait.CompletedCount, Is.EqualTo(1));
            Assert.That(wait.TryMarkCompleted("member"), Is.True);
            Assert.That(wait.MarkDormant("host"), Is.True);
            Assert.That(wait.IsSatisfied, Is.True);
            Assert.That(wait.CompletedCount, Is.EqualTo(1));
        }

        [Test]
        public void PauseGateRejectsConflictingAndStaleCommandsWithoutChangingState()
        {
            var session = new SessionId("game");
            var gate = new SessionPauseGate(session, 8);
            var first = new SessionPauseState(session, 8, 5, true);

            Assert.That(gate.TryApply(first, senderIsHost: true, out _), Is.True);
            Assert.That(gate.TryApply(first, senderIsHost: true, out _), Is.True);
            Assert.That(gate.TryApply(new SessionPauseState(session, 8, 5, false), true, out var conflict), Is.False);
            Assert.That(conflict, Is.EqualTo(SessionPauseError.ConflictingDuplicate));
            Assert.That(gate.TryApply(new SessionPauseState(session, 8, 4, false), true, out var stale), Is.False);
            Assert.That(stale, Is.EqualTo(SessionPauseError.StaleSequence));
            Assert.That(gate.IsPaused, Is.True);
            Assert.That(gate.LastSequence, Is.EqualTo(5UL));

            Assert.That(gate.TryApply(new SessionPauseState(session, 8, 6, false), true, out _), Is.True);
            Assert.That(gate.IsPaused, Is.False);
        }

        [Test]
        public void OnlyTheHostInTheBoundSessionAndEpochMayPause()
        {
            var session = new SessionId("game");
            var gate = new SessionPauseGate(session, 8);
            var command = new SessionPauseState(session, 8, 1, true);
            Assert.That(gate.TryApply(command, false, out var notHost), Is.False);
            Assert.That(notHost, Is.EqualTo(SessionPauseError.NotHost));
            Assert.That(gate.TryApply(new SessionPauseState(new SessionId("other-game"), 8, 1, true), true,
                out var wrongSession), Is.False);
            Assert.That(wrongSession, Is.EqualTo(SessionPauseError.SessionMismatch));
            Assert.That(gate.TryApply(new SessionPauseState(session, 7, 1, true), true, out var wrongEpoch), Is.False);
            Assert.That(wrongEpoch, Is.EqualTo(SessionPauseError.EpochMismatch));
            Assert.That(gate.LastSequence, Is.Zero);
            Assert.That(gate.IsPaused, Is.False);
        }
    }
}
