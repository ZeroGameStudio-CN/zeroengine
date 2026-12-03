using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    /// <summary>
    /// Owns one in-flight session operation and the stop barrier for that session.
    /// Callbacks keep the caller's synchronization context when one is available.
    /// </summary>
    public sealed class SessionOperationQueue<TKind> : IDisposable where TKind : struct, Enum
    {
        private readonly object _gate = new();
        private readonly OperationGenerationGate _generation = new();
        private readonly string _stopFailureMessageKey;
        private CancellationScope _operationCancellation;
        private CancellationScope _stopCancellation;
        private Task _operation = Task.CompletedTask;
        private Task<OperationResult> _stopping;
        private TKind _kind;
        private bool _stopFailed;
        private bool _disposed;

        public SessionOperationQueue(string stopFailureMessageKey = "multiplayer.error.leave_failed")
        {
            _stopFailureMessageKey = stopFailureMessageKey ?? throw new ArgumentNullException(nameof(stopFailureMessageKey));
        }

        public TKind Kind { get { lock (_gate) return _kind; } }
        public Task Completion { get { lock (_gate) return _operation; } }
        public bool IsRunning => !Completion.IsCompleted;
        public bool IsStopping { get { lock (_gate) return HasPendingStop; } }
        public bool StopFailed { get { lock (_gate) return _stopFailed; } }
        public bool IsDisposed { get { lock (_gate) return _disposed; } }

        private bool HasPendingStop => _stopping != null && !_stopping.IsCompleted;

        public Task DrainAsync()
        {
            lock (_gate) return Task.WhenAll(_operation, _stopping ?? Task.CompletedTask);
        }

        public void Start(TKind kind, Func<CancellationToken, Task> action, Action<Exception> failed,
            Action completed = null)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (failed == null) throw new ArgumentNullException(nameof(failed));

            TaskCompletionSource<bool> completion;
            CancellationScope cancellation;
            int version;
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(SessionOperationQueue<TKind>));
                if (!_operation.IsCompleted || HasPendingStop || _stopFailed)
                    throw new InvalidOperationException("Complete the current multiplayer operation and cleanup first.");

                completion = new TaskCompletionSource<bool>();
                cancellation = new CancellationScope();
                version = _generation.Begin();
                _kind = kind;
                _operationCancellation = cancellation;
                _operation = completion.Task;
            }

            _ = ExecuteAsync(action, failed, completed, cancellation, version, completion);
        }

        private async Task ExecuteAsync(Func<CancellationToken, Task> action, Action<Exception> failed, Action completed,
            CancellationScope cancellation, int version, TaskCompletionSource<bool> completion)
        {
            Exception error = null;
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                await action(cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested) { }
            catch (Exception exception) { error = exception; }

            lock (_gate)
            {
                if (ReferenceEquals(_operationCancellation, cancellation)) _operationCancellation = null;
            }
            cancellation.Release();
            completion.TrySetResult(true);
            lock (_gate)
            {
                if (_disposed || !_generation.IsCurrent(version) || cancellation.Token.IsCancellationRequested) return;
            }

            if (error != null) failed(error);
            else completed?.Invoke();
        }

        public Task<OperationResult> StopAsync(Action interrupt, Func<Task<OperationResult>> stopNetwork,
            Func<CancellationToken, Task> complete)
        {
            TaskCompletionSource<OperationResult> completion;
            CancellationScope cancellation;
            CancellationScope pendingCancellation;
            Task drain;
            lock (_gate)
            {
                if (HasPendingStop) return _stopping;
                if (_disposed) return Task.FromResult(Cancelled());
                if (interrupt == null) throw new ArgumentNullException(nameof(interrupt));
                if (stopNetwork == null) throw new ArgumentNullException(nameof(stopNetwork));
                if (complete == null) throw new ArgumentNullException(nameof(complete));

                completion = new TaskCompletionSource<OperationResult>();
                cancellation = new CancellationScope();
                _stopping = completion.Task;
                _stopCancellation = cancellation;
                drain = _operation;
                pendingCancellation = _operationCancellation;
                _generation.Invalidate();
            }

            _ = StopCoreAsync(interrupt, stopNetwork, complete, drain, pendingCancellation, cancellation, completion);
            return completion.Task;
        }

        private async Task StopCoreAsync(Action interrupt, Func<Task<OperationResult>> stopNetwork,
            Func<CancellationToken, Task> complete, Task drain, CancellationScope pendingCancellation,
            CancellationScope cancellation, TaskCompletionSource<OperationResult> completion)
        {
            OperationResult result;
            try
            {
                // A reconnect can itself be the operation being drained.
                try { interrupt(); }
                finally { pendingCancellation?.Cancel(); }
                await drain;
                cancellation.Token.ThrowIfCancellationRequested();
                result = await stopNetwork();
                cancellation.Token.ThrowIfCancellationRequested();
                if (result.Succeeded)
                {
                    await complete(cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested) { result = Cancelled(); }
            catch (Exception exception)
            {
                result = OperationResult.Failure(MultiplayerErrorCode.LeaveFailed, _stopFailureMessageKey, exception.Message);
            }

            lock (_gate)
            {
                if (ReferenceEquals(_stopCancellation, cancellation)) _stopCancellation = null;
                if (!_disposed) _stopFailed = !result.Succeeded;
            }
            cancellation.Release();
            completion.TrySetResult(result);
        }

        private static OperationResult Cancelled() =>
            OperationResult.Failure(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");

        public void Dispose()
        {
            CancellationScope pendingCancellation;
            CancellationScope stopCancellation;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _generation.Invalidate();
                pendingCancellation = _operationCancellation;
                stopCancellation = _stopCancellation;
            }

            try { pendingCancellation?.Cancel(); }
            finally { stopCancellation?.Cancel(); }
        }

        // A cancellation callback can complete its operation before Cancel returns.
        private sealed class CancellationScope
        {
            private readonly object _gate = new();
            private readonly CancellationTokenSource _source = new();
            private bool _isCancelling;
            private bool _released;

            internal CancellationScope() => Token = _source.Token;

            internal CancellationToken Token { get; }

            internal void Cancel()
            {
                lock (_gate)
                {
                    if (_released || _isCancelling) return;
                    _isCancelling = true;
                }

                try { _source.Cancel(); }
                finally
                {
                    lock (_gate)
                    {
                        _isCancelling = false;
                        if (_released) _source.Dispose();
                    }
                }
            }

            internal void Release()
            {
                lock (_gate)
                {
                    _released = true;
                    if (!_isCancelling) _source.Dispose();
                }
            }
        }
    }
}
