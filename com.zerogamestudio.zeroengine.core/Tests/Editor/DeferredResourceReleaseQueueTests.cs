using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Pool;
using ZeroEngine.Testing.Allocations;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class DeferredResourceReleaseQueueTests
    {
        [Test]
        public void FlushReady_PreservesFifoOrder_WithTwoPointerCompaction()
        {
            var released = new List<string>();
            var queue = new DeferredResourceReleaseQueue<string>(released.Add);

            queue.Enqueue("a-f1", 1);
            queue.Enqueue("b-f3", 3);
            queue.Enqueue("c-f1", 1);
            queue.Enqueue("d-f2", 2);
            queue.Enqueue("e-f4", 4);
            queue.Enqueue("f-f1", 1);

            Assert.That(queue.FlushReady(currentFrame: 2), Is.EqualTo(3));
            Assert.That(released, Is.EqualTo(new[] { "a-f1", "c-f1", "f-f1" }));
            Assert.That(queue.PendingCount, Is.EqualTo(3));

            released.Clear();
            Assert.That(queue.FlushReady(currentFrame: 4), Is.EqualTo(2));
            Assert.That(released, Is.EqualTo(new[] { "b-f3", "d-f2" }));
            Assert.That(queue.PendingCount, Is.EqualTo(1));

            released.Clear();
            Assert.That(queue.FlushReady(currentFrame: 4, flushAll: true), Is.EqualTo(1));
            Assert.That(released, Is.EqualTo(new[] { "e-f4" }));
            Assert.That(queue.PendingCount, Is.Zero);
        }

        [Test]
        public void FlushReady_EnforcesGenerationFence_AndStopsMidBatchOnAdvance()
        {
            var released = new List<string>();
            var onReleasedLog = new List<string>();
            DeferredResourceReleaseQueue<string> queue = null;
            queue = new DeferredResourceReleaseQueue<string>(item =>
            {
                released.Add(item);
                if (item == "a")
                    queue.ClearAndAdvanceGeneration();
            });

            long gen1 = queue.CurrentGeneration;
            queue.Enqueue("a", 1);
            queue.Enqueue("b", 1);
            queue.Enqueue("c", 1);

            int count = queue.FlushReady(currentFrame: 2, expectedGeneration: gen1, onReleased: onReleasedLog.Add);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(released, Is.EqualTo(new[] { "a" }));
            Assert.That(onReleasedLog, Is.EqualTo(new[] { "a" }));
            Assert.That(queue.CurrentGeneration, Is.EqualTo(gen1 + 1));
            Assert.That(queue.PendingCount, Is.Zero);

            // Stale expectedGeneration must be a no-op even when new items exist.
            queue.Enqueue("d", 1);
            Assert.That(queue.FlushReady(currentFrame: 5, expectedGeneration: gen1), Is.Zero);
            Assert.That(queue.PendingCount, Is.EqualTo(1));
        }

        [Test]
        public void FlushReady_HonorsShouldAbort_BeforeAndDuringBatch()
        {
            bool aborted = true;
            var released = new List<string>();
            var queue = new DeferredResourceReleaseQueue<string>(item =>
            {
                released.Add(item);
                if (item == "a") aborted = true;
            });

            long gen = queue.CurrentGeneration;
            queue.Enqueue("a", 1);
            queue.Enqueue("b", 1);

            Assert.That(queue.FlushReady(2, gen, shouldAbort: () => aborted), Is.Zero);
            Assert.That(queue.PendingCount, Is.EqualTo(2));

            aborted = false;
            Assert.That(queue.FlushReady(2, gen, shouldAbort: () => aborted), Is.EqualTo(1));
            Assert.That(released, Is.EqualTo(new[] { "a" }));
        }

        [Test]
        public void FlushReady_IsolatesPerItemExceptions_AndInvokesOnReleased()
        {
            var released = new List<string>();
            var onReleasedLog = new List<string>();
            var errors = new List<Exception>();
            var queue = new DeferredResourceReleaseQueue<string>(item =>
            {
                if (item == "bad") throw new InvalidOperationException("release-fail");
                released.Add(item);
            });

            long gen = queue.CurrentGeneration;
            queue.Enqueue("ok-1", 1);
            queue.Enqueue("bad", 1);
            queue.Enqueue("ok-2", 1);

            int count = queue.FlushReady(2, gen, onReleased: onReleasedLog.Add, onError: errors.Add);
            Assert.That(count, Is.EqualTo(3));
            Assert.That(released, Is.EqualTo(new[] { "ok-1", "ok-2" }));
            Assert.That(onReleasedLog, Is.EqualTo(new[] { "ok-1", "bad", "ok-2" }));
            Assert.That(errors, Has.Count.EqualTo(1));
        }

        [Test]
        public void FlushReady_IsReentrantSafe_AndClearsScratchOnThrow()
        {
            var released = new List<string>();
            DeferredResourceReleaseQueue<string> queue = null;
            queue = new DeferredResourceReleaseQueue<string>(item =>
            {
                released.Add(item);
                if (item == "outer-1")
                {
                    queue.Enqueue("inner-1", 1);
                    queue.Enqueue("inner-2", 1);
                    // Re-entrant flush must NOT overwrite outer batch's _readyScratch.
                    int inner = queue.FlushReady(2, queue.CurrentGeneration);
                    Assert.That(inner, Is.EqualTo(2));
                }
            });

            queue.Enqueue("outer-1", 1);
            queue.Enqueue("outer-2", 1);
            Assert.That(queue.FlushReady(2, queue.CurrentGeneration), Is.EqualTo(2));
            Assert.That(released, Is.EqualTo(new[] { "outer-1", "inner-1", "inner-2", "outer-2" }));

            // Throwing without onError still clears _readyScratch in finally so no stale handle replays.
            var throwingReleased = new List<string>();
            var throwingQueue = new DeferredResourceReleaseQueue<string>(item =>
            {
                throwingReleased.Add(item);
                if (item == "boom") throw new InvalidOperationException("boom");
            });
            throwingQueue.Enqueue("boom", 1);
            throwingQueue.Enqueue("unreached", 1);
            Assert.Throws<InvalidOperationException>(() => throwingQueue.FlushReady(2));

            throwingReleased.Clear();
            throwingQueue.Enqueue("fresh", 1);
            Assert.That(throwingQueue.FlushReady(2), Is.EqualTo(1));
            Assert.That(throwingReleased, Is.EqualTo(new[] { "fresh" }));
        }

        [Test]
        public void FlushReady_SteadyState_AllocatesZeroBytes()
        {
            int releasedCount = 0;
            int callbackCount = 0;
            Action<int> releaseAction = _ => releasedCount++;
            Action<int> onReleased = _ => callbackCount++;
            Func<bool> neverAbort = static () => false;

            var queue = new DeferredResourceReleaseQueue<int>(releaseAction);
            long gen = queue.CurrentGeneration;

            // Warm up internal pending + _readyScratch buffers.
            for (int w = 0; w < 4; w++)
            {
                for (int i = 0; i < 8; i++) queue.Enqueue(i, currentFrame: 1);
                queue.FlushReady(currentFrame: 2, expectedGeneration: gen, shouldAbort: neverAbort, onReleased: onReleased);
            }

            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 8; i++) queue.Enqueue(i, currentFrame: 10);
                queue.FlushReady(currentFrame: 11, expectedGeneration: gen, shouldAbort: neverAbort, onReleased: onReleased);
            }, operations: 8, warmupIterations: 4, message: "DeferredResourceReleaseQueue steady-state Enqueue + FlushReady must allocate 0 B.");

            Assert.That(releasedCount, Is.GreaterThanOrEqualTo(8));
            Assert.That(callbackCount, Is.EqualTo(releasedCount));
        }
    }
}
