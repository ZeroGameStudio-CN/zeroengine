using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Pool;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class GenerationalResourceLeaseTests
    {
        [Test]
        public void LeaseTable_PreventsCrossGenerationOverDecrement_AndHandlesDuplicateRelease()
        {
            var table = new GenerationalResourceLeaseTable<string>();

            var lease1 = table.Acquire("camera.copy");
            var lease2 = table.Acquire("camera.copy");
            Assert.That(table.GetActiveCount("camera.copy"), Is.EqualTo(2));
            Assert.That(lease1.IsValid, Is.True);

            // Duplicate release is idempotent and must not over-decrement.
            lease1.Release();
            lease1.Release();
            Assert.That(table.GetActiveCount("camera.copy"), Is.EqualTo(1));
            Assert.That(lease1.IsValid, Is.False);

            // Advance generation (e.g., scene transition / pool teardown) and acquire a fresh lease.
            int nextGen = table.AdvanceGeneration();
            Assert.That(nextGen, Is.EqualTo(2));
            Assert.That(table.GetActiveCount("camera.copy"), Is.EqualTo(0));
            Assert.That(lease2.IsValid, Is.False);

            var freshLease = table.Acquire("camera.copy");
            Assert.That(table.GetActiveCount("camera.copy"), Is.EqualTo(1));

            // Stale lease from generation 1 releasing now MUST NOT decrement generation 2's count!
            lease2.Release();
            Assert.That(table.GetActiveCount("camera.copy"), Is.EqualTo(1));
            Assert.That(freshLease.IsValid, Is.True);

            freshLease.Dispose();
            Assert.That(table.GetActiveCount("camera.copy"), Is.EqualTo(0));
            Assert.That(table.TotalActiveLeases, Is.EqualTo(0));
        }

        [Test]
        public void DeferredReleaseQueue_DefersUntilNextFrame_AndFlushesAllOnTeardown()
        {
            var released = new List<string>();
            var queue = new DeferredResourceReleaseQueue<string>(released.Add);

            queue.Enqueue("handle.a", currentFrame: 10);
            queue.Enqueue("handle.b", currentFrame: 10);

            Assert.That(queue.FlushReady(currentFrame: 10), Is.EqualTo(0));
            Assert.That(queue.PendingCount, Is.EqualTo(2));

            queue.Enqueue("handle.c", currentFrame: 11);
            Assert.That(queue.FlushReady(currentFrame: 11), Is.EqualTo(2));
            Assert.That(released, Is.EquivalentTo(new[] { "handle.a", "handle.b" }));
            Assert.That(queue.PendingCount, Is.EqualTo(1));

            Assert.That(queue.FlushReady(currentFrame: 11, flushAll: true), Is.EqualTo(1));
            Assert.That(released, Is.EquivalentTo(new[] { "handle.a", "handle.b", "handle.c" }));
            Assert.That(queue.PendingCount, Is.EqualTo(0));
        }
    }
}
