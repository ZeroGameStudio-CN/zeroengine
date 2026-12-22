using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>
    /// Pure pre-commit participant contract reading only from a pinned snapshot view
    /// to emit an optional patch coalesced into the active transaction without extra disk reads.
    /// </summary>
    public delegate bool SnapshotBootstrapParticipant<in TView, TPatch>(TView pinnedSnapshot, out TPatch patch);

    /// <summary>
    /// Reusable handle wrapping an in-flight commit task so multiple callers or transition lanes
    /// can observe and await the real commit outcome without cancelling the underlying durability operation.
    /// </summary>
    public sealed class CommitHandle<TResult>
    {
        public CommitHandle(Task<TResult> completion)
        {
            Completion = completion ?? throw new ArgumentNullException(nameof(completion));
        }

        public static CommitHandle<TResult> FromResult(TResult result) =>
            new CommitHandle<TResult>(Task.FromResult(result));

        public Task<TResult> Completion { get; }
        public bool IsCompleted => Completion.IsCompleted;

        /// <summary>
        /// Awaits the underlying commit result while honoring <paramref name="waitToken"/> only for this waiter.
        /// Cancelling <paramref name="waitToken"/> detaches this caller without cancelling the underlying commit.
        /// </summary>
        public Task<TResult> JoinAsync(CancellationToken waitToken = default)
        {
            if (Completion.IsCompleted || !waitToken.CanBeCanceled)
                return Completion;
            if (waitToken.IsCancellationRequested)
                return Task.FromCanceled<TResult>(waitToken);

            return JoinWithCancellationAsync(Completion, waitToken);
        }

        private static async Task<TResult> JoinWithCancellationAsync(Task<TResult> completion, CancellationToken waitToken)
        {
            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (waitToken.Register(state => ((TaskCompletionSource<bool>)state).TrySetResult(true), cancelTcs))
            {
                Task finished = await Task.WhenAny(completion, cancelTcs.Task).ConfigureAwait(false);
                if (finished != completion)
                    waitToken.ThrowIfCancellationRequested();
            }

            return await completion.ConfigureAwait(false);
        }
    }
}
