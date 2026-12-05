using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Leaderboards.Steam
{
    internal sealed class SteamLeaderboardLane
    {
        private const int MaxUploads = 10;
        private const double UploadWindowSeconds = 601;

        private readonly bool isUpload;
        private readonly SemaphoreSlim gate = new(1, 1);
        private readonly Queue<double> attempts = new();
        private readonly Func<SteamAPICall_t, bool> isComplete;
        private readonly Func<double> clock;
        private readonly Func<TimeSpan, CancellationToken, Task> delay;
        private SteamAPICall_t pending = SteamAPICall_t.Invalid;

        internal SteamLeaderboardLane(bool isUpload, Func<SteamAPICall_t, bool> isComplete = null,
            Func<double> clock = null, Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            this.isUpload = isUpload;
            this.isComplete = isComplete ?? (call => SteamUtils.IsAPICallCompleted(call, out _));
            this.clock = clock ?? (() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
            this.delay = delay ?? Task.Delay;
        }

        internal async Task<T> RunAsync<T>(Func<Task<T>> request, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                double deadline = clock() + SteamLeaderboardCall.ResponseTimeout.TotalSeconds;
                while (pending != SteamAPICall_t.Invalid)
                {
                    if (isComplete(pending))
                    {
                        Complete();
                        break;
                    }
                    if (clock() >= deadline)
                        throw new TimeoutException("Previous Steam leaderboard request is still outstanding.");
                    await delay(TimeSpan.FromMilliseconds(50), ct);
                }

                while (isUpload && attempts.Count > 0)
                {
                    double remaining = UploadWindowSeconds - (clock() - attempts.Peek());
                    if (remaining <= 0) attempts.Dequeue();
                    else if (attempts.Count < MaxUploads) break;
                    else await delay(TimeSpan.FromSeconds(remaining), ct);
                }
                ct.ThrowIfCancellationRequested();
                return await request();
            }
            finally { gate.Release(); }
        }

        internal SteamAPICall_t Track(SteamAPICall_t call)
        {
            pending = call;
            if (isUpload && call != SteamAPICall_t.Invalid) attempts.Enqueue(clock());
            return call;
        }

        internal void Complete() => pending = SteamAPICall_t.Invalid;
    }
}
