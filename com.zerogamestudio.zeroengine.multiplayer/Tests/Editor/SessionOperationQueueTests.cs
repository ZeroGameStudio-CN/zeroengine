using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class SessionOperationQueueTests
    {
        private enum OperationKind { Entry, Reconnect }

        [Test]
        public async Task StopCancelsAndDrainsEntryBeforeNetworkAndCoalescesRepeatedStop()
        {
            using var queue = new SessionOperationQueue<OperationKind>();
            var pending = new TaskCompletionSource<bool>();
            var seen = new List<string>();
            CancellationToken entryToken = default;
            int publications = 0;
            queue.Start(OperationKind.Reconnect, token =>
            {
                entryToken = token;
                return pending.Task;
            }, _ => publications++, () => publications++);

            var stopping = queue.StopAsync(() => seen.Add("interrupt"),
                () =>
                {
                    seen.Add("transport");
                    return Task.FromResult(OperationResult.Success());
                },
                _ =>
                {
                    seen.Add("cleanup");
                    return Task.CompletedTask;
                });

            Assert.That(queue.StopAsync(null, null, null), Is.SameAs(stopping));
            Assert.That(entryToken.IsCancellationRequested, Is.True);
            Assert.That(seen, Is.EqualTo(new[] { "interrupt" }));
            Assert.Throws<InvalidOperationException>(() =>
                queue.Start(OperationKind.Entry, _ => Task.CompletedTask, _ => { }));
            pending.SetException(new InvalidOperationException("cancelled entry"));
            Assert.That((await stopping).Succeeded, Is.True);
            Assert.That(seen, Is.EqualTo(new[] { "interrupt", "transport", "cleanup" }));
            Assert.That(publications, Is.Zero);
            Assert.That(queue.IsStopping || queue.IsRunning || queue.StopFailed, Is.False);
        }

        [Test]
        public async Task FailedCleanupRetainsBarrierUntilRetryAndKeepsConsumerErrorMapping()
        {
            using var queue = new SessionOperationQueue<OperationKind>("consumer.stop_failed");
            var failure = await queue.StopAsync(() => { }, () => Task.FromResult(OperationResult.Success()),
                _ => throw new InvalidOperationException("cleanup"));
            Assert.That(failure.ErrorCode, Is.EqualTo(MultiplayerErrorCode.LeaveFailed));
            Assert.That(failure.MessageKey, Is.EqualTo("consumer.stop_failed"));
            Assert.That(queue.StopFailed, Is.True);
            Assert.Throws<InvalidOperationException>(() =>
                queue.Start(OperationKind.Entry, _ => Task.CompletedTask, _ => { }));

            var result = await queue.StopAsync(() => { }, () => Task.FromResult(OperationResult.Success()),
                _ => Task.CompletedTask);
            Assert.That(result.Succeeded, Is.True);
            Assert.That(queue.StopFailed, Is.False);

            int completions = 0;
            queue.Start(OperationKind.Entry, _ => Task.CompletedTask, _ => Assert.Fail(), () => completions++);
            Assert.That(completions, Is.EqualTo(1));
        }

        [Test]
        public async Task OnlyOneConcurrentStartCanReserveTheQueue()
        {
            using var queue = new SessionOperationQueue<OperationKind>();
            var pending = new TaskCompletionSource<bool>();
            int accepted = 0;
            int rejected = 0;
            var starts = new Task[16];

            for (int i = 0; i < starts.Length; i++)
            {
                starts[i] = Task.Run(() =>
                {
                    try
                    {
                        queue.Start(OperationKind.Entry, _ => pending.Task, _ => { });
                        Interlocked.Increment(ref accepted);
                    }
                    catch (InvalidOperationException)
                    {
                        Interlocked.Increment(ref rejected);
                    }
                });
            }

            await Task.WhenAll(starts);
            Assert.That(accepted, Is.EqualTo(1));
            Assert.That(rejected, Is.EqualTo(starts.Length - 1));
            Assert.That(queue.IsRunning, Is.True);
            pending.SetResult(true);
            await queue.DrainAsync();
        }

        [Test]
        public async Task InlineCancellationDuringDisposeCanFinishTheOperation()
        {
            var queue = new SessionOperationQueue<OperationKind>();
            var pending = new TaskCompletionSource<bool>();
            CancellationTokenRegistration registration = default;
            int callbacks = 0;

            queue.Start(OperationKind.Entry, token =>
            {
                registration = token.Register(() => pending.SetCanceled());
                return pending.Task;
            }, _ => callbacks++, () => callbacks++);

            try
            {
                queue.Dispose();
                await queue.DrainAsync();
                Assert.That(queue.IsDisposed, Is.True);
                Assert.That(callbacks, Is.Zero);
            }
            finally
            {
                registration.Dispose();
            }
        }
    }
}
