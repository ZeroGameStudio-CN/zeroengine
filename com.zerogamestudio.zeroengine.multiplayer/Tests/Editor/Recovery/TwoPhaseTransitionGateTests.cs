using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class TwoPhaseTransitionGateTests
    {
        private sealed class Descriptor
        {
            public Descriptor(uint epoch, string id, ulong sequence)
            {
                Identity = new RoomTransitionIdentity(new SessionId("session"), epoch, id, sequence);
            }

            public readonly RoomTransitionIdentity Identity;
        }

        private static TwoPhaseTransitionGate<string, Descriptor> Gate() =>
            new(player => !string.IsNullOrEmpty(player), descriptor => descriptor.Identity);

        [Test]
        public void HostCannotCommitUntilAllActiveSeatsAreReadyAndCheckpointIsWritten()
        {
            var gate = Gate();
            Assert.That(gate.TryPrepare(new Descriptor(7, "room", 12), new[] { "host", "guest" }, out _), Is.True);
            Assert.That(gate.TryMarkReady(7, "room", "host", out _), Is.True);
            Assert.That(gate.TryBeginCheckpoint(7, "room", out var readiness), Is.False);
            Assert.That(readiness, Is.EqualTo(RoomTransitionError.ActivePlayersNotReady));

            Assert.That(gate.TryMarkDormant(7, "room", "guest", out _), Is.True);
            Assert.That(gate.TryBeginCheckpoint(7, "room", out _), Is.True);
            Assert.That(gate.TryCommit(7, "room", 12, out var persistence), Is.False);
            Assert.That(persistence, Is.EqualTo(RoomTransitionError.CheckpointNotWritten));
            Assert.That(gate.TryMarkCheckpointWritten(7, "room", 11, out _), Is.False);
            Assert.That(gate.TryMarkCheckpointWritten(7, "room", 12, out _), Is.True);
            Assert.That(gate.TryCommit(7, "room", 12, out _), Is.True);
            Assert.That(gate.TryCommit(7, "room", 12, out _), Is.True);
            Assert.That(gate.DormantCount, Is.EqualTo(1));

            Assert.That(gate.TryPrepare(new Descriptor(7, "other", 12), new[] { "host" }, out var stale), Is.False);
            Assert.That(stale, Is.EqualTo(RoomTransitionError.StaleTransition));
        }

        [Test]
        public void BusyOrInvalidPreparationPreservesTheBoundDescriptor()
        {
            var gate = Gate();
            var current = new Descriptor(7, "room", 12);
            Assert.That(gate.TryPrepare(current, new[] { "host" }, out _), Is.True);
            Assert.That(gate.TryPrepare(new Descriptor(7, "other", 13), new[] { "guest" }, out var busy), Is.False);
            Assert.That(busy, Is.EqualTo(RoomTransitionError.Busy));

            gate.Fail();
            Assert.That(gate.TryPrepare(new Descriptor(7, "other", 13), new[] { "guest", "guest" }, out var roster), Is.False);
            Assert.That(roster, Is.EqualTo(RoomTransitionError.InvalidDescriptor));
            Assert.That(gate.Current, Is.SameAs(current));
            Assert.That(gate.ActiveCount, Is.EqualTo(1));
            Assert.That(gate.Phase, Is.EqualTo(RoomTransitionPhase.Failed));
        }

        [Test]
        public void RemoteCommitStillRequiresCurrentIdentityAndLocalReadiness()
        {
            var gate = Gate();
            Assert.That(gate.TryPrepare(new Descriptor(7, "room", 12), new[] { "guest" }, out _), Is.True);
            Assert.That(gate.TryAcceptRemoteCommit(7, "room", 12, out var readiness), Is.False);
            Assert.That(readiness, Is.EqualTo(RoomTransitionError.ActivePlayersNotReady));
            Assert.That(gate.TryMarkReady(7, "room", "guest", out _), Is.True);
            Assert.That(gate.TryAcceptRemoteCommit(6, "room", 12, out var epoch), Is.False);
            Assert.That(epoch, Is.EqualTo(RoomTransitionError.StaleEpoch));
            Assert.That(gate.TryAcceptRemoteCommit(7, "other", 12, out var id), Is.False);
            Assert.That(id, Is.EqualTo(RoomTransitionError.StaleTransition));
            Assert.That(gate.TryAcceptRemoteCommit(7, "room", 12, out _), Is.True);
            Assert.That(gate.Phase, Is.EqualTo(RoomTransitionPhase.Committed));
        }
    }
}
