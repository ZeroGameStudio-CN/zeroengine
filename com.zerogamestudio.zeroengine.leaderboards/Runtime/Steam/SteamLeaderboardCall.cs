using System;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Leaderboards.Steam
{
    internal sealed class SteamLeaderboardException : Exception
    {
        public SteamLeaderboardException(string message) : base(message) { }
    }

    internal static class SteamLeaderboardCall
    {
        internal static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(20);

        internal static async Task<T> AwaitAsync<T>(Func<SteamAPICall_t> start, CancellationToken ct) where T : struct
        {
            ct.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(ResponseTimeout);
            using var registration = deadline.Token.Register(() => completion.TrySetCanceled());
            using var callback = CallResult<T>.Create((data, ioFailure) =>
            {
                if (ioFailure) completion.TrySetException(new SteamLeaderboardException("Steam leaderboard I/O failure."));
                else completion.TrySetResult(data);
            });

            ct.ThrowIfCancellationRequested();
            var call = start();
            if (call == SteamAPICall_t.Invalid)
                throw new SteamLeaderboardException("Steam did not dispatch the leaderboard request.");
            callback.Set(call);
            try { return await completion.Task; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Steam leaderboard callback timed out.");
            }
        }

        internal static bool IsUnavailable(Exception error) => error is
            SteamLeaderboardException or TimeoutException or InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException;
    }
}
