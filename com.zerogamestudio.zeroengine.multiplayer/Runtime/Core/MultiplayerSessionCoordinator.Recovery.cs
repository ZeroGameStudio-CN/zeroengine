using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public sealed partial class MultiplayerSessionCoordinator
    {
        public async Task<OperationResult> ReconnectClientAsync(CancellationToken cancellationToken)
        {
            if (Phase != SessionPhase.Reconnecting || _driver.IsServer || _room == null)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.client_reconnect_not_available"));
            }

            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return busy;
            }

            CancellationTokenSource reconnectCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeReconnectCancellation = reconnectCancellation;
            try
            {
                int generation = _operationGeneration.Begin();
                RoomSnapshot reconnectRoom = _room;
                ReconnectPolicy policy = MultiplayerSessionSettings.CreateReconnectPolicy(_config);
                Stopwatch stopwatch = Stopwatch.StartNew();
                OperationResult lastFailure = OperationResult.Failure(
                    MultiplayerErrorCode.TransportFailed,
                    "multiplayer.error.connection_lost");

                for (int attemptIndex = 0; attemptIndex < policy.MaxAttempts; attemptIndex++)
                {
                    if (!IsCurrent(generation) || Phase != SessionPhase.Reconnecting)
                    {
                        return SetLastResult(OperationResult.Failure(
                            MultiplayerErrorCode.Cancelled,
                            "multiplayer.error.reconnect_cancelled"));
                    }

                    ReconnectBlockReason block = policy.Evaluate(
                        attemptIndex,
                        stopwatch.Elapsed,
                        reconnectCancellation.IsCancellationRequested,
                        out ReconnectAttempt attempt);
                    if (block != ReconnectBlockReason.None)
                    {
                        break;
                    }

                    _reconnectAttempt = attempt.Number;
                    UpdateReconnectElapsed(stopwatch.Elapsed);
                    try
                    {
                        if (attempt.Delay > TimeSpan.Zero)
                        {
                            await Task.Delay(attempt.Delay, reconnectCancellation.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        return SetLastResult(OperationResult.Failure(
                            MultiplayerErrorCode.Cancelled,
                            "multiplayer.error.reconnect_cancelled"));
                    }

                    UpdateReconnectElapsed(stopwatch.Elapsed);
                    OperationResult<RoomSnapshot> refresh = await RunWithTimeout(
                        token => _platform.RefreshAsync(token),
                        attempt.Timeout,
                        reconnectCancellation.Token,
                        MultiplayerErrorCode.RoomNotFound,
                        "multiplayer.error.reconnect_refresh_failed");
                    if (!refresh.Succeeded)
                    {
                        lastFailure = refresh.Result;
                        if (refresh.ErrorCode == MultiplayerErrorCode.HostLeft)
                        {
                            EnterHostLeftRecovery();
                            return SetLastResult(refresh.Result);
                        }

                        continue;
                    }

                    RoomSnapshot refreshedRoom = refresh.Value;
                    if (refreshedRoom == null || refreshedRoom.HostId != reconnectRoom.HostId ||
                        refreshedRoom.SessionId != reconnectRoom.SessionId ||
                        refreshedRoom.SessionGeneration > reconnectRoom.SessionGeneration)
                    {
                        EnterHostLeftRecovery();
                        return SetLastResult(OperationResult.Failure(
                            MultiplayerErrorCode.HostLeft,
                            "multiplayer.error.reconnect_session_replaced"));
                    }

                    if (refreshedRoom.SessionGeneration == reconnectRoom.SessionGeneration)
                    {
                        _room = MergeConnectionPhases(reconnectRoom, refreshedRoom).WithSession(
                            reconnectRoom.SessionGeneration,
                            reconnectRoom.Phase,
                            reconnectRoom.HasStarted,
                            reconnectRoom.IsJoinable);
                    }
                    else
                    {
                        _room = reconnectRoom;
                    }

                    MultiplayerSessionContext context = new MultiplayerSessionContext(
                        _room,
                        _platform.LocalUser,
                        false);
                    OperationResult prepare = await RunWithTimeout(
                        token => _game.PrepareSessionAsync(context, token),
                        attempt.Timeout,
                        reconnectCancellation.Token,
                        MultiplayerErrorCode.SynchronizationFailed,
                        "multiplayer.error.reconnect_prepare_failed");
                    if (!prepare.Succeeded)
                    {
                        lastFailure = prepare;
                        continue;
                    }

                    OperationResult start = await RunWithTimeout(
                        token => _driver.StartClientAsync(
                            new ClientConnectionOptions(
                                _room.Id,
                                _room.HostId,
                                _room.SessionId,
                                _room.SessionGeneration,
                                _room.ConnectionAddress),
                            token),
                        attempt.Timeout,
                        reconnectCancellation.Token,
                        MultiplayerErrorCode.TransportFailed,
                        "multiplayer.error.reconnect_transport_failed");
                    if (!start.Succeeded)
                    {
                        lastFailure = start;
                        continue;
                    }

                    if (Phase == SessionPhase.Reconnecting)
                    {
                        Transition(SessionPhase.Synchronizing);
                    }

                    OperationResult synchronize = await RunWithTimeout(
                        token => _game.SynchronizeLocalAsync(context, token),
                        Minimum(attempt.Timeout, _config.InitialSyncTimeout),
                        reconnectCancellation.Token,
                        MultiplayerErrorCode.SynchronizationFailed,
                        "multiplayer.error.reconnect_sync_failed");
                    if (synchronize.Succeeded)
                    {
                        _reconnectAttempt = 0;
                        _reconnectRemaining = TimeSpan.Zero;
                        return ConfirmLocalSynchronization(_room.SessionId, _room.SessionGeneration);
                    }

                    lastFailure = synchronize;
                    await RunWithTimeout(
                        token => _driver.StopAsync(DisconnectIntent.Failure, token),
                        _config.LeaveTimeout,
                        CancellationToken.None,
                        MultiplayerErrorCode.LeaveFailed,
                        "multiplayer.error.reconnect_cleanup_failed");
                    if (Phase == SessionPhase.Synchronizing)
                    {
                        Transition(SessionPhase.Reconnecting);
                    }
                }

                _reconnectAttempt = policy.MaxAttempts;
                if (Phase == SessionPhase.Reconnecting)
                {
                    return ExpireReconnect();
                }

                return SetLastResult(lastFailure);
            }
            finally
            {
                if (ReferenceEquals(_activeReconnectCancellation, reconnectCancellation))
                {
                    _activeReconnectCancellation = null;
                }

                reconnectCancellation.Dispose();
                EndOperation();
            }
        }

        public Task<OperationResult<RoomSnapshot>> RetryAsync(CancellationToken cancellationToken)
        {
            switch (_retryOperation)
            {
                case RetryOperationKind.CreateRoom:
                    return CreateRoomAsync(_retryCreatePolicy, cancellationToken);
                case RetryOperationKind.JoinRoom:
                    return JoinRoomAsync(_retryRoomId, cancellationToken);
                default:
                    return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.InvalidState,
                        "multiplayer.error.retry_not_available"));
            }
        }

        public OperationResult CancelReconnect()
        {
            if (Phase != SessionPhase.Reconnecting)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.reconnect_not_active"));
            }

            _activeReconnectCancellation?.Cancel();
            _operationGeneration.Invalidate();
            _reconnectRemaining = TimeSpan.Zero;
            _reconnectAttempt = 0;
            Transition(SessionPhase.Recovery);
            return SetLastResult(OperationResult.Failure(
                MultiplayerErrorCode.Cancelled,
                "multiplayer.error.reconnect_cancelled"));
        }

        public OperationResult ExpireReconnect()
        {
            if (Phase != SessionPhase.Reconnecting)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.reconnect_not_active"));
            }

            _operationGeneration.Invalidate();
            _reconnectRemaining = TimeSpan.Zero;
            _reconnectAttempt = 0;
            Transition(SessionPhase.Recovery);
            return SetLastResult(OperationResult.Failure(
                MultiplayerErrorCode.ReconnectExpired,
                "multiplayer.error.reconnect_expired"));
        }

        public OperationResult ExpirePeerReconnect(MultiplayerPeer peer)
        {
            if (!_driver.IsServer || Phase != SessionPhase.InGame)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.server_peer_expiry_not_available"));
            }

            _game.OnPeerReconnectExpired(peer);
            if (_room != null)
            {
                _room = _room.WithMemberPhase(peer.User.Id, MemberConnectionPhase.Disconnected);
            }

            return SetLastResult(OperationResult.Success());
        }

        public void UpdateReconnectElapsed(TimeSpan elapsed)
        {
            if (Phase != SessionPhase.Reconnecting)
            {
                return;
            }

            _reconnectRemaining = elapsed >= _config.ReconnectHardDeadline
                ? TimeSpan.Zero
                : _config.ReconnectHardDeadline - elapsed;
            NotifyChanged();
        }

        public async Task<OperationResult> LeaveAsync(CancellationToken cancellationToken)
        {
            if (Phase == SessionPhase.Idle)
            {
                return OperationResult.Success();
            }

            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return busy;
            }

            try
            {
                _operationGeneration.Invalidate();
                _intentionalLeave = true;
                ClearPendingPeerConnections();

                OperationResult transition = Transition(SessionPhase.Leaving);
                if (!transition.Succeeded)
                {
                    return SetLastResult(transition);
                }

                OperationResult stop = await RunWithTimeout(
                    token => _driver.StopAsync(DisconnectIntent.IntentionalLeave, token),
                    _config.LeaveTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.LeaveFailed,
                    "multiplayer.error.stop_failed");

                OperationResult leave = await RunWithTimeout(
                    token => _platform.LeaveAsync(token),
                    _config.LeaveTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.LeaveFailed,
                    "multiplayer.error.leave_failed");

                OperationResult result = !stop.Succeeded ? stop : leave;
                if (!result.Succeeded)
                {
                    _cleanupIncomplete = true;
                    Transition(SessionPhase.Failed);
                    return SetLastResult(result);
                }

                _cleanupIncomplete = false;
                _game.OnSessionEnded(SessionEndReason.IntentionalLeave);
                _room = null;
                _retryOperation = RetryOperationKind.None;
                _retryRoomId = default(RoomId);
                _inviteRouter.Clear();
                _reconnectRemaining = TimeSpan.Zero;
                _reconnectAttempt = 0;
                Transition(SessionPhase.Idle);
                return SetLastResult(result);
            }
            finally
            {
                EndOperation();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ClearPendingPeerConnections();
            _activeReconnectCancellation?.Cancel();
            _activeReconnectCancellation = null;
            var expiries = new List<CancellationTokenSource>(_peerReconnectExpiry.Values);
            _peerReconnectExpiry.Clear();
            foreach (CancellationTokenSource expiry in expiries)
            {
                expiry.Cancel();
            }
            _stateMachine.PhaseChanged -= OnPhaseChanged;
            _platform.RoomEvent -= OnRoomEvent;
            _platform.JoinRequested -= OnJoinRequested;
            _driver.ConnectionEvent -= OnConnectionEvent;
            await _platform.DisposeAsync();
            _operationLock.Dispose();
        }

        private async Task<OperationResult> CleanupFailedJoinAsync()
        {
            OperationResult stop = await RunWithTimeout(
                token => _driver.StopAsync(DisconnectIntent.Failure, token),
                _config.LeaveTimeout,
                CancellationToken.None,
                MultiplayerErrorCode.LeaveFailed,
                "multiplayer.error.cleanup_stop_failed");

            OperationResult leave = await RunWithTimeout(
                token => _platform.LeaveAsync(token),
                _config.LeaveTimeout,
                CancellationToken.None,
                MultiplayerErrorCode.LeaveFailed,
                "multiplayer.error.cleanup_leave_failed");
            return !stop.Succeeded ? stop : leave;
        }

        private async Task<OperationResult<RoomSnapshot>> FailAfterCleanupAsync(
            OperationResult failure)
        {
            OperationResult cleanup = await CleanupFailedJoinAsync();
            _cleanupIncomplete = !cleanup.Succeeded;
            if (_cleanupIncomplete)
            {
                _retryOperation = RetryOperationKind.None;
                return FailRoomOperation(cleanup);
            }

            return FailRoomOperation(failure);
        }

        private void EnterTransportRecovery(ConnectionEvent connectionEvent)
        {
            if (!MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Recovery))
            {
                return;
            }

            _reconnectRemaining = TimeSpan.Zero;
            _reconnectAttempt = 0;
            Transition(SessionPhase.Recovery);
            SetLastResult(OperationResult.Failure(
                connectionEvent.ErrorCode == MultiplayerErrorCode.None
                    ? MultiplayerErrorCode.TransportFailed
                    : connectionEvent.ErrorCode,
                string.IsNullOrWhiteSpace(connectionEvent.MessageKey)
                    ? "multiplayer.error.host_transport_failed"
                    : connectionEvent.MessageKey));
        }

        private void EnterHostLeftRecovery()
        {
            if (Phase == SessionPhase.InGame)
            {
                Transition(SessionPhase.Reconnecting);
            }

            if (Phase == SessionPhase.Reconnecting ||
                MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Recovery))
            {
                _reconnectRemaining = TimeSpan.Zero;
                _reconnectAttempt = 0;
                Transition(SessionPhase.Recovery);
                SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.HostLeft,
                    "multiplayer.error.host_left"));
            }
        }
    }
}
