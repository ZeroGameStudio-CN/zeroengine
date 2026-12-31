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
                    if (_terminalEndReason.HasValue)
                    {
                        return _terminalError;
                    }

                    if (!IsCurrent(generation) || Phase != SessionPhase.Reconnecting)
                    {
                        return _terminalEndReason.HasValue
                            ? _terminalError
                            : SetLastResult(OperationResult.Failure(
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
                        if (_terminalEndReason.HasValue)
                        {
                            return _terminalError;
                        }

                        return SetLastResult(OperationResult.Failure(
                            MultiplayerErrorCode.Cancelled,
                            "multiplayer.error.reconnect_cancelled"));
                    }

                    if (_terminalEndReason.HasValue)
                    {
                        return _terminalError;
                    }

                    UpdateReconnectElapsed(stopwatch.Elapsed);
                    OperationResult<RoomSnapshot> refresh = await RunWithTimeout(
                        token => _platform.RefreshAsync(token),
                        attempt.Timeout,
                        reconnectCancellation.Token,
                        MultiplayerErrorCode.RoomNotFound,
                        "multiplayer.error.reconnect_refresh_failed");
                    if (_terminalEndReason.HasValue)
                    {
                        return _terminalError;
                    }

                    if (!refresh.Succeeded)
                    {
                        lastFailure = refresh.Result;
                        if (refresh.ErrorCode == MultiplayerErrorCode.KickedByHost ||
                            refresh.ErrorCode == MultiplayerErrorCode.RoomDisbanded)
                        {
                            EnterTerminalRecovery(MapTerminalErrorCode(refresh.ErrorCode), refresh.Result);
                            return _terminalError;
                        }

                        if (refresh.ErrorCode == MultiplayerErrorCode.HostLeft)
                        {
                            EnterHostLeftRecovery();
                            return SetLastResult(refresh.Result);
                        }

                        continue;
                    }

                    RoomSnapshot refreshedRoom = refresh.Value;
                    if (refreshedRoom != null && refreshedRoom.IsClosed)
                    {
                        if (refreshedRoom.ClosedReason == RoomClosedReason.HostDisbanded ||
                            refreshedRoom.ClosedReason == RoomClosedReason.AdminClosed)
                        {
                            EnterTerminalRecovery(
                                SessionEndReason.RoomDisbanded,
                                OperationResult.Failure(
                                    MultiplayerErrorCode.RoomDisbanded,
                                    "multiplayer.error.room_disbanded"));
                            return _terminalError;
                        }

                        EnterHostLeftRecovery();
                        return SetLastResult(OperationResult.Failure(
                            MultiplayerErrorCode.HostLeft,
                            "multiplayer.error.host_left"));
                    }

                    if (refreshedRoom == null || refreshedRoom.HostId != reconnectRoom.HostId ||
                        refreshedRoom.SessionId != reconnectRoom.SessionId ||
                        refreshedRoom.SessionGeneration > reconnectRoom.SessionGeneration)
                    {
                        EnterHostLeftRecovery();
                        return SetLastResult(OperationResult.Failure(
                            MultiplayerErrorCode.HostLeft,
                            "multiplayer.error.reconnect_session_replaced"));
                    }

                    _room = ResolveReconnectedRoomSnapshot(reconnectRoom, refreshedRoom);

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
                    if (_terminalEndReason.HasValue)
                    {
                        return _terminalError;
                    }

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
                    if (_terminalEndReason.HasValue)
                    {
                        return _terminalError;
                    }

                    if (!start.Succeeded)
                    {
                        if (IsTerminalErrorCode(start.ErrorCode))
                        {
                            EnterTerminalRecovery(MapTerminalErrorCode(start.ErrorCode), start);
                            return _terminalError;
                        }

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
                    if (_terminalEndReason.HasValue)
                    {
                        await RunWithTimeout(
                            token => _driver.StopAsync(ResolveDisconnectIntent(_terminalEndReason.Value), token),
                            _config.LeaveTimeout,
                            CancellationToken.None,
                            MultiplayerErrorCode.LeaveFailed,
                            "multiplayer.error.reconnect_cleanup_failed");
                        return _terminalError;
                    }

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
                    if (_terminalEndReason.HasValue)
                    {
                        return _terminalError;
                    }

                    if (IsTerminalErrorCode(synchronize.ErrorCode))
                    {
                        EnterTerminalRecovery(MapTerminalErrorCode(synchronize.ErrorCode), synchronize);
                        return _terminalError;
                    }

                    if (Phase == SessionPhase.Synchronizing)
                    {
                        Transition(SessionPhase.Reconnecting);
                    }
                }

                if (_terminalEndReason.HasValue)
                {
                    return _terminalError;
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

        private static RoomSnapshot ResolveReconnectedRoomSnapshot(
            RoomSnapshot reconnectRoom,
            RoomSnapshot refreshedRoom)
        {
            if (refreshedRoom.SessionGeneration == reconnectRoom.SessionGeneration)
            {
                return MergeConnectionPhases(reconnectRoom, refreshedRoom).WithSession(
                    reconnectRoom.SessionGeneration,
                    reconnectRoom.Phase,
                    reconnectRoom.HasStarted,
                    reconnectRoom.IsJoinable);
            }

            return !string.IsNullOrWhiteSpace(refreshedRoom.ConnectionAddress)
                ? reconnectRoom.WithConnectionAddress(refreshedRoom.ConnectionAddress)
                : reconnectRoom;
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
            if (_terminalEndReason.HasValue)
            {
                return _terminalError;
            }

            bool canCancel = Phase == SessionPhase.Reconnecting ||
                (Phase == SessionPhase.Synchronizing && _activeReconnectCancellation != null);
            if (!canCancel)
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

        /// <summary>
        /// Records an authoritative terminal session reason (such as KickedByHost or RoomDisbanded),
        /// immediately cancelling any in-flight reconnect and preventing Cancelled/TransportFailed
        /// from overwriting the authoritative error.
        /// </summary>
        public OperationResult NotifyAuthoritativeTerminalState(SessionEndReason reason, OperationResult error)
        {
            ThrowIfDisposed();
            OperationResult resolvedError = !error.Succeeded
                ? error
                : OperationResult.Failure(
                    reason == SessionEndReason.KickedByHost
                        ? MultiplayerErrorCode.KickedByHost
                        : (reason == SessionEndReason.RoomDisbanded
                            ? MultiplayerErrorCode.RoomDisbanded
                            : MultiplayerErrorCode.HostLeft),
                    reason == SessionEndReason.KickedByHost
                        ? "multiplayer.error.kicked_by_host"
                        : (reason == SessionEndReason.RoomDisbanded
                            ? "multiplayer.error.room_disbanded"
                            : "multiplayer.error.host_left"));
            EnterTerminalRecovery(reason, resolvedError);
            return _terminalError;
        }

        public async Task<OperationResult> DisbandRoomAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (_room == null || (!_isDedicatedServer && !_room.IsHost(_platform.LocalUser.Id)))
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.error.disband_requires_authority"));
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
                CancelAllPeerRecoveries();

                // Freeze joinability, clear room code, bump generation, and publish explicit disband marker
                // before disconnecting peers so legacy 0.17 clients see HostLeft and 0.18 clients see RoomDisbanded.
                _room = _room.WithClosed(
                    RoomClosedReason.HostDisbanded,
                    _room.SessionGeneration + 1,
                    clearRoomCode: true);
                PublishCurrentRoomState();

                if (!_terminalEndReason.HasValue)
                {
                    _terminalEndReason = SessionEndReason.RoomDisbanded;
                    _terminalError = OperationResult.Failure(
                        MultiplayerErrorCode.RoomDisbanded,
                        "multiplayer.error.room_disbanded");
                }

                if (Phase != SessionPhase.Leaving && MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Leaving))
                {
                    Transition(SessionPhase.Leaving);
                }
                else if (Phase != SessionPhase.Leaving && MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Recovery))
                {
                    Transition(SessionPhase.Recovery);
                    Transition(SessionPhase.Leaving);
                }

                OperationResult stop = await RunWithTimeout(
                    token => _driver.StopAsync(DisconnectIntent.RoomDisbanded, token),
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
                    TransitionToFailedIfAllowed();
                    return SetLastResult(result);
                }

                CompleteSessionCleanup(SessionEndReason.RoomDisbanded);
                return SetLastResult(OperationResult.Success());
            }
            finally
            {
                EndOperation();
            }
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
            lock (_roomSnapshotLock)
            {
                if (_room != null && !IsPeerRevoked(peer.User.Id))
                {
                    _room = _room.WithMemberPhase(peer.User.Id, MemberConnectionPhase.Disconnected);
                }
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
                CancelAllPeerRecoveries();

                OperationResult transition = Transition(SessionPhase.Leaving);
                if (!transition.Succeeded)
                {
                    return SetLastResult(transition);
                }

                SessionEndReason endReason = ResolveSessionEndReason();
                DisconnectIntent disconnectIntent = ResolveDisconnectIntent(endReason);

                OperationResult stop = await RunWithTimeout(
                    token => _driver.StopAsync(disconnectIntent, token),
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

                CompleteSessionCleanup(endReason);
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
            CancelAllPeerRecoveries();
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
            EnterTerminalRecovery(
                SessionEndReason.HostLeft,
                OperationResult.Failure(
                    MultiplayerErrorCode.HostLeft,
                    "multiplayer.error.host_left"));
        }

        private void EnterTerminalRecovery(SessionEndReason reason, OperationResult error)
        {
            if (!_terminalEndReason.HasValue)
            {
                _terminalEndReason = reason;
                _terminalError = error;
            }

            _retryOperation = RetryOperationKind.None;
            _retryRoomId = default(RoomId);
            _activeReconnectCancellation?.Cancel();
            _operationGeneration.Invalidate();
            _reconnectRemaining = TimeSpan.Zero;
            _reconnectAttempt = 0;

            if (Phase == SessionPhase.InGame &&
                MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Reconnecting))
            {
                Transition(SessionPhase.Reconnecting);
            }

            if (Phase == SessionPhase.Reconnecting ||
                MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Recovery))
            {
                Transition(SessionPhase.Recovery);
            }

            SetLastResult(_terminalError);
        }

        private SessionEndReason ResolveSessionEndReason()
        {
            if (_terminalEndReason.HasValue)
            {
                return _terminalEndReason.Value;
            }

            if (_lastResult.ErrorCode == MultiplayerErrorCode.KickedByHost)
            {
                return SessionEndReason.KickedByHost;
            }

            if (_lastResult.ErrorCode == MultiplayerErrorCode.RoomDisbanded)
            {
                return SessionEndReason.RoomDisbanded;
            }

            if (_lastResult.ErrorCode == MultiplayerErrorCode.HostLeft)
            {
                return SessionEndReason.HostLeft;
            }

            if (_lastResult.ErrorCode == MultiplayerErrorCode.ReconnectExpired)
            {
                return SessionEndReason.ReconnectExpired;
            }

            return SessionEndReason.IntentionalLeave;
        }

        private static DisconnectIntent ResolveDisconnectIntent(SessionEndReason reason)
        {
            switch (reason)
            {
                case SessionEndReason.KickedByHost:
                    return DisconnectIntent.KickedByHost;
                case SessionEndReason.RoomDisbanded:
                    return DisconnectIntent.RoomDisbanded;
                case SessionEndReason.HostLeft:
                    return DisconnectIntent.HostLeft;
                case SessionEndReason.Shutdown:
                    return DisconnectIntent.Shutdown;
                case SessionEndReason.Failure:
                case SessionEndReason.ReconnectExpired:
                    return DisconnectIntent.Failure;
                default:
                    return DisconnectIntent.IntentionalLeave;
            }
        }

        private void CompleteSessionCleanup(SessionEndReason endReason)
        {
            _cleanupIncomplete = false;
            if (!_sessionEndedNotified)
            {
                _sessionEndedNotified = true;
                _game.OnSessionEnded(endReason);
            }

            _room = null;
            _isDedicatedServer = false;
            _terminalEndReason = null;
            _terminalError = default(OperationResult);
            _retryOperation = RetryOperationKind.None;
            _retryRoomId = default(RoomId);
            _inviteRouter.Clear();
            _reconnectRemaining = TimeSpan.Zero;
            _reconnectAttempt = 0;
            lock (_pendingPeerConnectionLock)
            {
                _revokedPeers.Clear();
            }

            if (Phase != SessionPhase.Idle && MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Idle))
            {
                Transition(SessionPhase.Idle);
            }
        }
    }
}
