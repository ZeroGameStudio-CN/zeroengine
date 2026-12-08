using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer.Recovery
{
    public enum RecoverySignalStatus
    {
        Completed,
        Cancelled,
        TimedOut
    }

    public readonly struct RecoverySignalResult<T>
    {
        internal RecoverySignalResult(RecoverySignalStatus status, T value = default)
        {
            Status = status;
            Value = value;
        }

        public RecoverySignalStatus Status { get; }
        public T Value { get; }
    }

    /// <summary>Waits for a recovery acknowledgement without polling or taking ownership of the signal.</summary>
    public static class RecoverySignal
    {
        public static async Task<RecoverySignalResult<T>> WaitAsync<T>(Task<T> acknowledgement, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (acknowledgement == null)
                throw new ArgumentNullException(nameof(acknowledgement));
            if (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(timeout));

            if (acknowledgement.IsCompleted)
                return new RecoverySignalResult<T>(RecoverySignalStatus.Completed, await acknowledgement.ConfigureAwait(false));
            if (cancellationToken.IsCancellationRequested)
                return new RecoverySignalResult<T>(RecoverySignalStatus.Cancelled);

            using var delayStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task delay = Task.Delay(timeout, delayStop.Token);
            await Task.WhenAny(acknowledgement, delay).ConfigureAwait(false);
            if (acknowledgement.IsCompleted)
            {
                delayStop.Cancel();
                return new RecoverySignalResult<T>(RecoverySignalStatus.Completed, await acknowledgement.ConfigureAwait(false));
            }

            return new RecoverySignalResult<T>(cancellationToken.IsCancellationRequested
                ? RecoverySignalStatus.Cancelled
                : RecoverySignalStatus.TimedOut);
        }
    }
}
