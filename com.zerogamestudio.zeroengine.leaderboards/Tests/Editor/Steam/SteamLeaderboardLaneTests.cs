using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Steamworks;

namespace ZeroEngine.Leaderboards.Steam.Tests
{
    public sealed class SteamLeaderboardLaneTests
    {
        [Test]
        public async Task UnknownUploadBlocksNewDispatchUntilOriginalCallSettles()
        {
            double time = 0;
            var original = new SteamAPICall_t(42);
            SteamAPICall_t observed = SteamAPICall_t.Invalid;
            bool settled = false;
            int writes = 0;
            var lane = new SteamLeaderboardLane(true, call =>
            {
                observed = call;
                return settled;
            }, () => time, (wait, _) =>
            {
                time += wait.TotalSeconds;
                return Task.CompletedTask;
            });

            await ExpectTimeoutAsync(lane.RunAsync<int>(() =>
            {
                writes++;
                lane.Track(original);
                throw new TimeoutException();
            }, CancellationToken.None));

            Task<int> WriteAgain() => lane.RunAsync(() => Task.FromResult(++writes), CancellationToken.None);
            await ExpectTimeoutAsync(WriteAgain());
            Assert.That(writes, Is.EqualTo(1));
            Assert.That(observed, Is.EqualTo(original));

            settled = true;
            Assert.That(await WriteAgain(), Is.EqualTo(2));
        }

        [Test]
        public async Task OnlyDispatchedUploadsCountTowardsTheRateLimit()
        {
            double time = 0;
            double waited = 0;
            var lane = new SteamLeaderboardLane(true, _ => true, () => time, (wait, _) =>
            {
                waited += wait.TotalSeconds;
                time += wait.TotalSeconds;
                return Task.CompletedTask;
            });

            for (int i = 1; i <= 11; i++)
            {
                var handle = new SteamAPICall_t((ulong)i);
                await lane.RunAsync(() => Task.FromResult(lane.Track(SteamAPICall_t.Invalid)), CancellationToken.None);
                if (i <= 10) Assert.That(waited, Is.Zero);
                await lane.RunAsync(() =>
                {
                    lane.Track(handle);
                    lane.Complete();
                    return Task.FromResult(handle);
                }, CancellationToken.None);
            }

            Assert.That(waited, Is.EqualTo(601));
        }

        [Test]
        public async Task CancelledWaiterCannotStartASecondPersonalQuery()
        {
            var lane = new SteamLeaderboardLane(false);
            var keepFirstOpen = new TaskCompletionSource<int>();
            Task<int> first = lane.RunAsync(() => keepFirstOpen.Task, CancellationToken.None);
            using var cancellation = new CancellationTokenSource();
            Task<int> second = lane.RunAsync(() => Task.FromResult(2), cancellation.Token);

            Assert.That(second.IsCompleted, Is.False);
            cancellation.Cancel();
            try
            {
                await second;
                Assert.Fail("The cancelled query reached the lane.");
            }
            catch (OperationCanceledException) { }

            keepFirstOpen.SetResult(1);
            Assert.That(await first, Is.EqualTo(1));
            Assert.That(await lane.RunAsync(() => Task.FromResult(3), CancellationToken.None), Is.EqualTo(3));
        }

        [Test]
        public async Task OfflineReadsAndUnconfiguredWritesDoNotTouchNativeSteam()
        {
            var board = new BoardRef("stage", LeaderboardOrder.HigherIsBetter);
            var reader = new SteamLeaderboardProvider(() => false, CancellationToken.None);
            Assert.That((await reader.ReadTopAsync(board, 1)).Status, Is.EqualTo(ReadStatus.Unavailable));
            Assert.That((await reader.ReadSelfAsync(board)).Status, Is.EqualTo(ReadStatus.Unavailable));
            Assert.That((await reader.SubmitAsync(board, 1)).Status, Is.EqualTo(SubmitStatus.Unsupported));

            var writer = new SteamLeaderboardProvider(() => AssertReadyNever(), CancellationToken.None,
                canSubmitScore: (_, _) => false);
            Assert.That((await writer.SubmitAsync(board, 1)).Status, Is.EqualTo(SubmitStatus.Rejected));
        }

        private static bool AssertReadyNever()
        {
            Assert.Fail("A rejected submission must never query Steam.");
            return false;
        }

        private static async Task ExpectTimeoutAsync(Task operation)
        {
            try
            {
                await operation;
                Assert.Fail("The outstanding call did not time out.");
            }
            catch (TimeoutException) { }
        }
    }
}
