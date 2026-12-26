using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Tests.Motion
{
    [TestFixture]
    public sealed class Wave1CPredictionConvergenceTests
    {
        [Test]
        public void InputRingBuffer_TryCopyAfter_FlagsOverflowForHardResetInsteadOfSilentTruncation()
        {
            var ring = new InputRingBuffer<int>(capacity: 8);
            for (uint seq = 1u; seq <= 12u; seq++)
                ring.Record(seq, (int)seq * 10);

            var dest = new List<int>();
            Assert.IsFalse(ring.TryCopyAfter(afterSequence: 2u, dest, out bool overflow));
            Assert.IsTrue(overflow, "Span 10 > capacity 8 must signal mandatory hard-reset.");
            Assert.AreEqual(0, dest.Count);

            Assert.IsTrue(ring.TryCopyAfter(afterSequence: 6u, dest, out overflow));
            Assert.IsFalse(overflow);
            CollectionAssert.AreEqual(new[] { 70, 80, 90, 100, 110, 120 }, dest);
        }

        [Test]
        public void SampleSequenceAndActionTriggerSeq_RemainIndependentUnderRetransmission()
        {
            var motionRing = new InputRingBuffer<uint>(capacity: 16);
            var actionQueue = new ActionInputEdgeQueue(capacity: 8);
            actionQueue.Reset(newEpoch: 3u);

            for (uint sampleSeq = 1u; sampleSeq <= 5u; sampleSeq++)
                motionRing.Record(sampleSeq, sampleSeq);

            ActionInputEdge edge1 = actionQueue.Enqueue(originTick: 2u, actionMask: 1u << 0);
            ActionInputEdge edge2 = actionQueue.Enqueue(originTick: 5u, actionMask: 1u << 1);

            Assert.AreEqual(5u, motionRing.LatestSequence);
            Assert.AreEqual(1u, edge1.EdgeSequence);
            Assert.AreEqual(2u, edge2.EdgeSequence);

            // Pruning motion samples must never drop unacknowledged action edges.
            motionRing.PruneUpTo(5u);
            var unacked = new List<ActionInputEdge>();
            Assert.AreEqual(2, actionQueue.CopyUnackedWindow(4, unacked));
            Assert.AreEqual(1u, unacked[0].EdgeSequence);
            Assert.AreEqual(2u, unacked[1].EdgeSequence);
        }
    }
}
