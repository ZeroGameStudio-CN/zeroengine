using System;
using NUnit.Framework;

namespace ZeroEngine.World.Navigation.Tests
{
    public sealed class PassageQueueTests
    {
        [Test]
        public void FreshExitsCannotStarveTheOppositeDirection()
        {
            var q = new PassageQueue(8, 1, 3, 10);
            Assert.True(q.Join(1001, false, 0, true, false, false));
            int admittedAt = -1;
            for (int t = 0; t < 1000; ++t)
            {
                Assert.True(q.Join(t, true, t, true, true, true));
                Assert.True(q.TryEnter(t, true, out int who));
                Assert.True(q.Leave(who));
                if (who == 1001) { admittedAt = t; break; }
            }
            Assert.AreEqual(3, admittedAt);
        }

        [Test]
        public void IncumbentKeepsPassageWhenClearanceShrinks()
        {
            var q = new PassageQueue(3, 2, 2, 8);
            Assert.True(q.Join(0, false, 1, true, false, false));
            Assert.True(q.TryEnter(1, true, out _));
            Assert.True(q.SetClearance(0, false));
            Assert.False(q.Cancel(0));
            Assert.True(q.Join(1, false, 2, true, false, false));
            Assert.False(q.TryEnter(2, true, out _));
            Assert.True(q.IsInside(0));
            Assert.True(q.Leave(0));
            Assert.False(q.TryEnter(3, false, out _));
            Assert.True(q.TryEnter(4, true, out int next));
            Assert.AreEqual(1, next);
            Assert.Throws<ArgumentOutOfRangeException>(() => q.TryEnter(3, true, out _));
        }

        [Test]
        public void SameDirectionBatchesDrainBeforeReversal()
        {
            var q = new PassageQueue(3, 2, 2, 20);
            Assert.True(q.Join(4, true, 1, true, true, false));
            Assert.True(q.Join(2, true, 1, true, true, false));
            Assert.True(q.Join(3, false, 1, true, false, false));
            Assert.False(q.Join(5, false, 1, true, false, false));
            Assert.True(q.TryEnter(1, true, out int a));
            Assert.AreEqual(2, a);
            Assert.True(q.TryEnter(1, true, out int b));
            Assert.AreEqual(4, b);
            Assert.True(q.Leave(a));
            Assert.False(q.TryEnter(30, true, out _));
            Assert.True(q.Leave(b));
            Assert.True(q.TryEnter(30, true, out int c));
            Assert.AreEqual(3, c);
            Assert.True(q.Leave(c));
            Assert.AreEqual(0, q.Waiting);
        }
    }
}
