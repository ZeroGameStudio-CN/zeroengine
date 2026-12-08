using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class RecoverySignalTests
    {
        private static readonly TimeSpan Budget = TimeSpan.FromMinutes(1);

        [Test]
        public async Task AcknowledgementReceivedBeforeWaitingIsReturned()
        {
            using var stop = new CancellationTokenSource();
            stop.Cancel();

            var result = await RecoverySignal.WaitAsync(Task.FromResult(7), Budget, stop.Token);

            Assert.That(result.Status, Is.EqualTo(RecoverySignalStatus.Completed));
            Assert.That(result.Value, Is.EqualTo(7));
        }

        [Test]
        public async Task CancellingAnIncompleteWaitLeavesTheAcknowledgementOwnedByItsProducer()
        {
            using var stop = new CancellationTokenSource();
            var signal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<RecoverySignalResult<int>> wait = RecoverySignal.WaitAsync(signal.Task, Budget, stop.Token);
            stop.Cancel();

            Assert.That((await wait).Status, Is.EqualTo(RecoverySignalStatus.Cancelled));
            Assert.That(signal.Task.IsCompleted, Is.False);
            Assert.That(signal.TrySetResult(9), Is.True);
        }

        [Test]
        public async Task ExpiredDeadlineReturnsTimeoutAndDoesNotConsumeTheSignal()
        {
            var signal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var result = await RecoverySignal.WaitAsync(signal.Task, TimeSpan.Zero, CancellationToken.None);

            Assert.That(result.Status, Is.EqualTo(RecoverySignalStatus.TimedOut));
            Assert.That(signal.Task.IsCompleted, Is.False);
        }

        [Test]
        public async Task CompletingOnePlayerDoesNotFinishTheOtherPlayersWait()
        {
            var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = new CancellationTokenSource();
            Task<RecoverySignalResult<int>> firstWait = RecoverySignal.WaitAsync(first.Task, Budget, stop.Token);
            Task<RecoverySignalResult<int>> secondWait = RecoverySignal.WaitAsync(second.Task, Budget, stop.Token);
            second.SetResult(2);

            Assert.That((await secondWait).Value, Is.EqualTo(2));
            Assert.That(firstWait.IsCompleted, Is.False);
            first.SetResult(1);
            Assert.That((await firstWait).Value, Is.EqualTo(1));
        }

        [Test]
        public void FaultedAcknowledgementIsNotReportedAsATimeout()
        {
            var error = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await RecoverySignal.WaitAsync(
                    Task.FromException<int>(new InvalidOperationException("callback failed")), Budget, CancellationToken.None);
            });
            Assert.That(error.Message, Is.EqualTo("callback failed"));
        }
    }
}
