using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer.Recovery
{
    public sealed class PendingSnapshotTransfer<TPlayer, TResult>
    {
        private readonly TaskCompletionSource<TResult> snapshot = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<TResult> catchup = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool snapshotAccepted;
        private bool catchupSent;

        internal PendingSnapshotTransfer(TPlayer player, int connectionId, RecoverySnapshotId snapshotId)
        {
            Player = player;
            ConnectionId = connectionId;
            SnapshotId = snapshotId;
        }

        public TPlayer Player { get; }
        public int ConnectionId { get; }
        public RecoverySnapshotId SnapshotId { get; }
        public Task<TResult> SnapshotApplied => snapshot.Task;
        public Task<TResult> CatchupApplied => catchup.Task;

        public bool TryAcknowledgeSnapshot(TResult result, bool succeeded)
        {
            if (snapshot.Task.IsCompleted)
                return false;

            snapshotAccepted = succeeded;
            if (!succeeded)
                catchup.TrySetResult(result);
            return snapshot.TrySetResult(result);
        }

        public bool TryMarkCatchupSent()
        {
            if (!snapshotAccepted || catchupSent || catchup.Task.IsCompleted)
                return false;

            catchupSent = true;
            return true;
        }

        public bool TryAcknowledgeCatchup(TResult result) => catchupSent && catchup.TrySetResult(result);

        internal void Fail(TResult failure)
        {
            snapshot.TrySetResult(failure);
            catchup.TrySetResult(failure);
        }
    }

    /// <summary>
    /// Tracks independent logical players on the transport dispatcher. Callers authenticate and check the
    /// session before forwarding ACKs. Pending tasks may be awaited concurrently.
    /// </summary>
    public sealed class SnapshotTransferTracker<TPlayer, TResult>
    {
        private readonly Dictionary<TPlayer, PendingSnapshotTransfer<TPlayer, TResult>> pending = new();

        public PendingSnapshotTransfer<TPlayer, TResult> Begin(TPlayer player, int connectionId,
            RecoverySnapshotId snapshotId, TResult superseded)
        {
            if (connectionId < 0)
                throw new ArgumentOutOfRangeException(nameof(connectionId));
            if (!snapshotId.IsValid)
                throw new ArgumentException("A snapshot identity is required.", nameof(snapshotId));
            if (TryFind(connectionId, snapshotId, out _))
                throw new InvalidOperationException("A wire identity already belongs to a pending snapshot transfer.");

            Cancel(player, superseded);
            var current = new PendingSnapshotTransfer<TPlayer, TResult>(player, connectionId, snapshotId);
            pending.Add(player, current);
            return current;
        }

        public bool TryFind(int connectionId, RecoverySnapshotId snapshotId,
            out PendingSnapshotTransfer<TPlayer, TResult> transfer)
        {
            foreach (var candidate in pending.Values)
            {
                if (candidate.ConnectionId == connectionId && candidate.SnapshotId == snapshotId)
                {
                    transfer = candidate;
                    return true;
                }
            }

            transfer = null;
            return false;
        }

        public bool IsCurrent(PendingSnapshotTransfer<TPlayer, TResult> transfer) =>
            transfer != null && pending.TryGetValue(transfer.Player, out var current) && ReferenceEquals(current, transfer);

        public bool Complete(PendingSnapshotTransfer<TPlayer, TResult> transfer) =>
            IsCurrent(transfer) && pending.Remove(transfer.Player);

        public bool Cancel(TPlayer player, TResult failure)
        {
            if (!pending.Remove(player, out var transfer))
                return false;

            transfer.Fail(failure);
            return true;
        }

        public void CancelAll(TResult failure)
        {
            foreach (var transfer in pending.Values)
                transfer.Fail(failure);
            pending.Clear();
        }
    }
}
