using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class RecoveryIncrementalQueueTests
    {
        [Test]
        public void MissingFrameCanArriveAfterAnUnsuccessfulDrain()
        {
            var queue = new RecoveryIncrementalQueue(20);
            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(22, new byte[] { 2 }), out _), Is.True);
            Assert.That(queue.TryDrain(22, out _, out var gap), Is.False);
            Assert.That(gap, Is.EqualTo(RecoveryIncrementalError.Gap));

            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(21, new byte[] { 1 }), out _), Is.True);
            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(21, new byte[] { 1 }), out _), Is.True);
            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(21, new byte[] { 9 }), out var duplicate), Is.False);
            Assert.That(duplicate, Is.EqualTo(RecoveryIncrementalError.ConflictingDuplicate));
            Assert.That(queue.TryDrain(22, out var ordered, out _), Is.True);
            Assert.That(ordered[0].Sequence, Is.EqualTo(21UL));
            Assert.That(ordered[1].Sequence, Is.EqualTo(22UL));
            Assert.That(queue.TryDrain(22, out _, out var drained), Is.False);
            Assert.That(drained, Is.EqualTo(RecoveryIncrementalError.AlreadyDrained));
        }

        [Test]
        public void FinalSequenceCanBeTheLargestRepresentableValue()
        {
            var queue = new RecoveryIncrementalQueue(ulong.MaxValue - 1);
            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(ulong.MaxValue, new byte[] { 1 }), out _), Is.True);
            Assert.That(queue.TryDrain(ulong.MaxValue, out var ordered, out var error), Is.True, error.ToString());
            Assert.That(ordered.Count, Is.EqualTo(1));
        }

        [Test]
        public void CapacityAppliesToDistinctFramesAndCallerBytesCannotMutateThem()
        {
            var queue = new RecoveryIncrementalQueue(0);
            var payload = new byte[64 * 1024];
            var first = new RecoveryIncrementalFrame(1, payload);
            payload[0] = 42;
            Assert.That(queue.TryQueue(first, out _), Is.True);

            for (ulong sequence = 2; sequence <= 64; sequence++)
                Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(sequence, payload), out _), Is.True);

            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(1, new byte[64 * 1024]), out _), Is.True);
            Assert.That(queue.TryQueue(new RecoveryIncrementalFrame(65, new byte[] { 1 }), out var full), Is.False);
            Assert.That(full, Is.EqualTo(RecoveryIncrementalError.CapacityExceeded));
            Assert.That(queue.TryDrain(64, out var ordered, out _), Is.True);
            var copy = ordered[0].CopyPayload();
            copy[0] = 21;
            Assert.That(ordered[0].CopyPayload()[0], Is.Zero);
        }
    }
}
