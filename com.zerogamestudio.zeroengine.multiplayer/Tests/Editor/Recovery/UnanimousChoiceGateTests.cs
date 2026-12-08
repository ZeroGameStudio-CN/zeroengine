using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class UnanimousChoiceGateTests
    {
        private static UnanimousChoiceGate<string> Gate() => new(player => !string.IsNullOrEmpty(player), 5, 3);

        [Test]
        public void RejoinedMemberMustSubmitAFreshChoiceForTheSameStep()
        {
            var gate = Gate();
            Assert.That(gate.TryBeginStep(10, 2, new[] { "host", "guest" }), Is.True);
            Assert.That(gate.TrySelect(10, 2, "host", 1, 2, 3), Is.True);
            Assert.That(gate.TrySelect(10, 2, "guest", uint.MaxValue, 0, 3), Is.True);
            Assert.That(gate.TryGetConsensus(out _), Is.False);

            Assert.That(gate.TryBeginStep(10, 2, new[] { "host" }), Is.True);
            Assert.That(gate.TryGetConsensus(out var hostOnly), Is.True);
            Assert.That(hostOnly, Is.EqualTo(2));
            Assert.That(gate.TryBeginStep(10, 2, new[] { "host", "guest" }), Is.True);
            Assert.That(gate.GetChoice("guest"), Is.EqualTo(-1));
            Assert.That(gate.TrySelect(10, 2, "guest", uint.MaxValue, 2, 3), Is.False);
            Assert.That(gate.TrySelect(10, 2, "guest", 1, 2, 3), Is.True);
            Assert.That(gate.TryGetConsensus(out var agreed), Is.True);
            Assert.That(agreed, Is.EqualTo(2));
        }

        [Test]
        public void ChoiceLimitAndInvalidStepLeaveTheLastValidVoteUntouched()
        {
            var gate = Gate();
            Assert.That(gate.TryBeginStep(10, 2, new[] { "host" }), Is.True);
            Assert.That(gate.TrySelect(10, 2, "host", 1, 1, 3), Is.True);

            uint revision = gate.Revision;
            Assert.That(gate.TrySelect(10, 2, "host", 2, 3, 4), Is.False);
            Assert.That(gate.TryBeginStep(10, 3, new[] { "host" }), Is.False);
            Assert.That(gate.TryBeginStep(11, 3, new[] { "host", "host" }), Is.False);
            Assert.That(gate.GetChoice("host"), Is.EqualTo(1));
            Assert.That(gate.Revision, Is.EqualTo(revision));
            Assert.That(gate.TrySelect(10, 2, "host", 2, 1, 3), Is.True);
            Assert.That(gate.Revision, Is.EqualTo(revision));
        }

        [Test]
        public void NewCheckpointClearsBothVotesAndInputSequenceHistory()
        {
            var gate = Gate();
            Assert.That(gate.TryBeginStep(10, 2, new[] { "host" }), Is.True);
            Assert.That(gate.TrySelect(10, 2, "host", 100, 1, 3), Is.True);
            Assert.That(gate.TryBeginStep(11, 3, new[] { "host" }), Is.True);
            Assert.That(gate.TrySelect(10, 2, "host", 101, 1, 3), Is.False);
            Assert.That(gate.TrySelect(11, 3, "host", 1, 0, 3), Is.True);
            Assert.That(gate.CountForChoice(0), Is.EqualTo(1));
        }
    }
}
