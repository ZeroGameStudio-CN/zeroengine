#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    public readonly struct SteamLobbyOperationTimeouts
    {
        public SteamLobbyOperationTimeouts(TimeSpan create, TimeSpan join, TimeSpan refresh, TimeSpan find)
        {
            if (create <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(create));
            }

            if (join <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(join));
            }

            if (refresh <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(refresh));
            }

            if (find <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(find));
            }

            Create = create;
            Join = join;
            Refresh = refresh;
            Find = find;
        }

        public TimeSpan Create { get; }
        public TimeSpan Join { get; }
        public TimeSpan Refresh { get; }
        public TimeSpan Find { get; }

        public static SteamLobbyOperationTimeouts Default =>
            new SteamLobbyOperationTimeouts(
                TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
    }

    public partial class SteamRoomService
    {
        private sealed class OperationClaim<T>
        {
            private int _claimed;
            private readonly TaskCompletionSource<OperationResult<T>> _completion =
                new TaskCompletionSource<OperationResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task<OperationResult<T>> Task => _completion.Task;

            public bool TryClaim() => Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;

            public void Finish(OperationResult<T> result) => _completion.TrySetResult(result);

            public void TryRetire(MultiplayerErrorCode code, string messageKey, params string[] arguments)
            {
                if (TryClaim())
                {
                    Finish(OperationResult<T>.Failure(code, messageKey, arguments));
                }
            }
        }

        private sealed class JoinOperation
        {
            private readonly object _gate = new object();
            private bool _canInheritMembership = true;
            private bool _inheritedMembership;

            public JoinOperation(CSteamID lobby)
            {
                Lobby = lobby;
            }

            public CSteamID Lobby { get; }
            public OperationClaim<RoomSnapshot> Claim { get; } = new OperationClaim<RoomSnapshot>();

            public bool TryInheritMembership()
            {
                lock (_gate)
                {
                    if (!_canInheritMembership)
                    {
                        return false;
                    }

                    _inheritedMembership = true;
                    return true;
                }
            }

            public bool StopInheritingMembership()
            {
                lock (_gate)
                {
                    _canInheritMembership = false;
                    bool inherited = _inheritedMembership;
                    _inheritedMembership = false;
                    return inherited;
                }
            }
        }

        private sealed class RefreshOperation
        {
            public RefreshOperation(CSteamID lobby)
            {
                Lobby = lobby;
            }

            public CSteamID Lobby { get; }
            public OperationClaim<RoomSnapshot> Caller { get; } = new OperationClaim<RoomSnapshot>();
            public TaskCompletionSource<bool> NativeDrained { get; } =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private async Task DrainRefreshAsync(RefreshOperation operation)
        {
            using var stopTimer = new CancellationTokenSource();
            try
            {
                Task drained = operation.NativeDrained.Task;
                if (!drained.IsCompleted &&
                    await Task.WhenAny(drained, _operationTimer.WaitAsync(_timeouts.Refresh, stopTimer.Token)) != drained)
                {
                    CompleteRefresh(operation, OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.Timeout, "multiplayer.steam.operation_timeout", "refresh"));
                }
            }
            catch (Exception exception)
            {
                CompleteRefresh(operation, OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed", exception.GetType().Name));
            }
            finally
            {
                stopTimer.Cancel();
            }
        }

        private void CompleteRefresh(RefreshOperation operation, OperationResult<RoomSnapshot> result)
        {
            if (operation == null || !ReferenceEquals(
                Interlocked.CompareExchange(ref _refreshOperation, null, operation), operation))
            {
                return;
            }

            operation.NativeDrained.TrySetResult(true);
            if (operation.Caller.TryClaim())
            {
                operation.Caller.Finish(result);
            }
        }

        private async Task<OperationResult<T>> RunLobbyOperationAsync<T>(
            OperationClaim<T> claim,
            Func<IDisposable> dispatch,
            TimeSpan timeout,
            string operationName,
            CancellationToken cancellationToken)
        {
            using var timerStop = new CancellationTokenSource();
            using var cancelled = cancellationToken.Register(() => claim.TryRetire(
                MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled"));
            try
            {
                using IDisposable call = claim.Task.IsCompleted ? null : dispatch();
                if (!claim.Task.IsCompleted &&
                    await Task.WhenAny(claim.Task, _operationTimer.WaitAsync(timeout, timerStop.Token)) != claim.Task)
                {
                    claim.TryRetire(MultiplayerErrorCode.Timeout, "multiplayer.steam.operation_timeout", operationName);
                }

                return await claim.Task;
            }
            finally
            {
                timerStop.Cancel();
            }
        }
    }
}
#endif
