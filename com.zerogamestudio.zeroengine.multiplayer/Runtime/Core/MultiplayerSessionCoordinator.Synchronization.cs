using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public sealed partial class MultiplayerSessionCoordinator
    {
        public async Task<OperationResult> SynchronizePeerAsync(
            MultiplayerPeer peer,
            CancellationToken cancellationToken)
        {
            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return busy;
            }

            try
            {
                int generation = _operationGeneration.Begin();
                if (!_driver.IsServer)
                {
                    return SetLastResult(OperationResult.Failure(
                        MultiplayerErrorCode.InvalidState,
                        "multiplayer.error.server_required"));
                }

                OperationResult transition = Transition(SessionPhase.Synchronizing);
                if (!transition.Succeeded)
                {
                    return SetLastResult(transition);
                }

                OperationResult sync = await RunWithTimeout(
                    token => _game.SynchronizePeerAsync(peer, token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.peer_sync_failed");

                if (!IsCurrent(generation))
                {
                    return SetLastResult(StaleResult());
                }

                if (!sync.Succeeded)
                {
                    if (_room != null)
                    {
                        _room = _room.WithSession(
                            _room.SessionGeneration,
                            SessionPhase.InRoom,
                            false,
                            true);
                        PublishCurrentRoomState();
                    }

                    Transition(SessionPhase.InRoom);
                    return SetLastResult(sync);
                }

                if (_room != null)
                {
                    _room = _room.WithMemberPhase(peer.User.Id, MemberConnectionPhase.Ready);
                }

                SessionPhase target = MeetsReadyConditions() ? SessionPhase.Ready : SessionPhase.InRoom;
                if (_room != null)
                {
                    _room = _room.WithSession(
                        _room.SessionGeneration,
                        target,
                        false,
                        true);
                    OperationResult publish = PublishCurrentRoomState();
                    if (!publish.Succeeded)
                    {
                        _room = _room.WithSession(
                            _room.SessionGeneration,
                            SessionPhase.InRoom,
                            false,
                            true);
                        PublishCurrentRoomState();
                        Transition(SessionPhase.InRoom);
                        return SetLastResult(publish);
                    }
                }

                OperationResult targetTransition = Transition(target);
                if (!targetTransition.Succeeded)
                {
                    return SetLastResult(targetTransition);
                }

                return SetLastResult(OperationResult.Success());
            }
            finally
            {
                EndOperation();
            }
        }

        public OperationResult ConfirmLocalSynchronization(SessionId sessionId, long sessionGeneration)
        {
            if (_room == null || _room.SessionId != sessionId ||
                _room.SessionGeneration != sessionGeneration)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.SessionMismatch,
                    "multiplayer.error.sync_session_mismatch"));
            }

            if (Phase != SessionPhase.Synchronizing)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.sync_confirmation_unexpected"));
            }

            _room = _room.WithMemberPhase(_platform.LocalUser.Id, MemberConnectionPhase.Ready);
            _reconnectRemaining = TimeSpan.Zero;
            SessionPhase target = _room.HasStarted || _room.Phase == SessionPhase.InGame
                ? SessionPhase.InGame
                : SessionPhase.Ready;
            _room = _room.WithSession(
                _room.SessionGeneration,
                target,
                target == SessionPhase.InGame,
                _room.IsJoinable);
            OperationResult transition = Transition(target);
            return SetLastResult(transition);
        }

        public OperationResult ConfirmRemoteSessionStarted(
            SessionId sessionId,
            long sessionGeneration)
        {
            if (_driver.IsServer || _room == null || _room.IsHost(_platform.LocalUser.Id))
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.remote_start_confirmation_unavailable"));
            }

            bool validGeneration =
                (Phase == SessionPhase.Ready &&
                 sessionGeneration == _room.SessionGeneration + 1) ||
                (Phase == SessionPhase.Starting &&
                 sessionGeneration == _room.SessionGeneration) ||
                (Phase == SessionPhase.InGame &&
                 sessionGeneration == _room.SessionGeneration);
            if (_room.SessionId != sessionId || !validGeneration)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.SessionMismatch,
                    "multiplayer.error.remote_start_session_mismatch"));
            }

            if (Phase == SessionPhase.InGame)
            {
                return SetLastResult(OperationResult.Success());
            }

            if (Phase != SessionPhase.Ready && Phase != SessionPhase.Starting)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.remote_start_confirmation_unexpected"));
            }

            _room = _room.WithSession(
                sessionGeneration,
                SessionPhase.InGame,
                true,
                _config.AllowJoinInProgress);
            OperationResult transition = Transition(SessionPhase.InGame);
            return SetLastResult(transition);
        }

        public async Task<OperationResult> StartGameAsync(CancellationToken cancellationToken)
        {
            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return busy;
            }

            try
            {
                int operationGeneration = _operationGeneration.Begin();
                if (!MeetsReadyConditions())
                {
                    return SetLastResult(OperationResult.Failure(
                        MultiplayerErrorCode.InvalidState,
                        "multiplayer.error.start_conditions_not_met"));
                }

                OperationResult transition = Transition(SessionPhase.Starting);
                if (!transition.Succeeded)
                {
                    return SetLastResult(transition);
                }

                long startingGeneration = _room.SessionGeneration + 1;
                _room = _room.WithSession(startingGeneration, SessionPhase.Starting, false, false);
                NotifyChanged();

                OperationResult publish = PublishCurrentRoomState();
                if (!publish.Succeeded)
                {
                    _room = _room.WithSession(
                        startingGeneration + 1,
                        SessionPhase.Ready,
                        false,
                        true);
                    OperationResult rollbackPublish = PublishCurrentRoomState();
                    if (!rollbackPublish.Succeeded)
                    {
                        _room = _room.WithSession(
                            startingGeneration + 1,
                            SessionPhase.Failed,
                            false,
                            false);
                        Transition(SessionPhase.Failed);
                        return SetLastResult(rollbackPublish);
                    }

                    Transition(SessionPhase.Ready);
                    return SetLastResult(publish);
                }

                OperationResult prepare = await RunWithTimeout(
                    token => _game.PrepareSessionAsync(
                        new MultiplayerSessionContext(_room, _platform.LocalUser, true),
                        token),
                    _config.StartTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.start_failed");

                if (!IsCurrent(operationGeneration))
                {
                    return SetLastResult(StaleResult());
                }

                if (!prepare.Succeeded)
                {
                    _room = _room.WithSession(
                        startingGeneration + 1,
                        SessionPhase.Ready,
                        false,
                        true);
                    OperationResult rollbackPublish = PublishCurrentRoomState();
                    if (!rollbackPublish.Succeeded)
                    {
                        _room = _room.WithSession(
                            startingGeneration + 1,
                            SessionPhase.Failed,
                            false,
                            false);
                        Transition(SessionPhase.Failed);
                        return SetLastResult(rollbackPublish);
                    }

                    Transition(SessionPhase.Ready);
                    return SetLastResult(prepare);
                }

                _room = _room.WithSession(
                    startingGeneration,
                    SessionPhase.InGame,
                    true,
                    _config.AllowJoinInProgress);
                publish = PublishCurrentRoomState();
                if (!publish.Succeeded)
                {
                    _room = _room.WithSession(
                        startingGeneration,
                        SessionPhase.Failed,
                        true,
                        false);
                    PublishCurrentRoomState();
                    Transition(SessionPhase.Failed);
                    return SetLastResult(publish);
                }

                Transition(SessionPhase.InGame);
                return SetLastResult(OperationResult.Success());
            }
            finally
            {
                EndOperation();
            }
        }

        public async Task<OperationResult> RestorePeerAsync(
            MultiplayerPeer peer,
            CancellationToken cancellationToken)
        {
            if (peer.User.Id.IsEmpty)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.error.restore_peer_missing"));
            }

            int generation;
            lock (_pendingPeerConnectionLock)
            {
                if (_disposed || _operationInProgress ||
                    _activePeerRestores.Contains(peer.User.Id) ||
                    _activePeerRestores.Count >= MaxConcurrentPeerRestores)
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.Busy,
                        "multiplayer.error.operation_in_progress");
                }

                if (!_driver.IsServer || Phase != SessionPhase.InGame)
                {
                    return SetLastResult(OperationResult.Failure(
                        MultiplayerErrorCode.InvalidState,
                        "multiplayer.error.server_restore_not_available"));
                }

                generation = _operationGeneration.Current;
                _activePeerRestores.Add(peer.User.Id);
            }

            try
            {
                OperationResult restore = await RunWithTimeout(
                    token => _game.RestorePeerAsync(peer, token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.restore_failed");

                if (!IsCurrent(generation) || !_driver.IsServer || Phase != SessionPhase.InGame)
                {
                    return SetLastResult(StaleResult());
                }

                if (!restore.Succeeded)
                {
                    return SetLastResult(restore);
                }

                bool lockAcquired = false;
                try
                {
                    await _operationLock.WaitAsync(cancellationToken);
                    lockAcquired = true;
                    if (!IsCurrent(generation) || !_driver.IsServer || Phase != SessionPhase.InGame)
                    {
                        return SetLastResult(StaleResult());
                    }

                    if (_room != null)
                    {
                        _room = _room.WithMemberPhase(peer.User.Id, MemberConnectionPhase.Ready);
                        OperationResult publish = PublishCurrentRoomState();
                        if (!publish.Succeeded)
                        {
                            return SetLastResult(publish);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return SetLastResult(OperationResult.Failure(
                        MultiplayerErrorCode.Cancelled,
                        "multiplayer.error.restore_failed"));
                }
                catch (ObjectDisposedException)
                {
                    return SetLastResult(StaleResult());
                }
                finally
                {
                    if (lockAcquired)
                    {
                        try { _operationLock.Release(); } catch (ObjectDisposedException) { }
                    }
                }

                return SetLastResult(OperationResult.Success());
            }
            finally
            {
                lock (_pendingPeerConnectionLock)
                {
                    _activePeerRestores.Remove(peer.User.Id);
                }

                TryStartPendingPeerSynchronization();
            }
        }

        private void QueuePendingPeerConnection(PlatformUserId userId)
        {
            if (userId.IsEmpty || userId == _platform.LocalUser.Id)
            {
                return;
            }

            lock (_pendingPeerConnectionLock)
            {
                if (_disposed || _intentionalLeave)
                {
                    return;
                }

                _pendingPeerConnections.Add(userId);
            }

            TryStartPendingPeerSynchronization();
        }

        private void RemovePendingPeerConnection(PlatformUserId userId)
        {
            lock (_pendingPeerConnectionLock)
            {
                _pendingPeerConnections.Remove(userId);
            }
        }

        private void ClearPendingPeerConnections()
        {
            lock (_pendingPeerConnectionLock)
            {
                _pendingPeerConnections.Clear();
            }
        }

        private void TryStartPendingPeerSynchronization()
        {
            lock (_pendingPeerConnectionLock)
            {
                if (_peerConnectionPumpRunning || _pendingPeerConnections.Count == 0 ||
                    _disposed || _intentionalLeave || _operationInProgress || !_driver.IsServer ||
                    (Phase != SessionPhase.InRoom &&
                     Phase != SessionPhase.Ready &&
                     Phase != SessionPhase.InGame))
                {
                    return;
                }

                _peerConnectionPumpRunning = true;
            }

            _ = DrainPendingPeerConnectionsAsync();
        }

        private async Task DrainPendingPeerConnectionsAsync()
        {
            while (true)
            {
                List<MultiplayerPeer> concurrentRestores = null;
                PlatformUserId userId = default(PlatformUserId);
                MultiplayerPeer peer = default(MultiplayerPeer);
                bool restoring = false;

                lock (_pendingPeerConnectionLock)
                {
                    if (_disposed || _intentionalLeave || _operationInProgress || !_driver.IsServer ||
                        (Phase != SessionPhase.InRoom &&
                         Phase != SessionPhase.Ready &&
                         Phase != SessionPhase.InGame))
                    {
                        _peerConnectionPumpRunning = false;
                        return;
                    }

                    restoring = Phase == SessionPhase.InGame;
                    if (restoring)
                    {
                        int availableSlots = MaxConcurrentPeerRestores - _activePeerRestores.Count;
                        if (availableSlots <= 0)
                        {
                            _peerConnectionPumpRunning = false;
                            return;
                        }

                        var readyUsers = new List<PlatformUserId>();
                        foreach (PlatformUserId pendingUserId in _pendingPeerConnections)
                        {
                            if (readyUsers.Count >= availableSlots)
                            {
                                break;
                            }

                            if (_activePeerRestores.Contains(pendingUserId) || !TryGetPeer(pendingUserId, out MultiplayerPeer candidate))
                            {
                                continue;
                            }

                            readyUsers.Add(pendingUserId);
                            concurrentRestores ??= new List<MultiplayerPeer>();
                            concurrentRestores.Add(candidate);
                        }

                        if (concurrentRestores == null || concurrentRestores.Count == 0)
                        {
                            _peerConnectionPumpRunning = false;
                            return;
                        }

                        for (int i = 0; i < readyUsers.Count; i++)
                        {
                            _pendingPeerConnections.Remove(readyUsers[i]);
                        }
                    }
                    else
                    {
                        bool found = false;
                        foreach (PlatformUserId pendingUserId in _pendingPeerConnections)
                        {
                            if (!TryGetPeer(pendingUserId, out peer))
                            {
                                continue;
                            }

                            userId = pendingUserId;
                            found = true;
                            break;
                        }

                        if (!found)
                        {
                            _peerConnectionPumpRunning = false;
                            return;
                        }

                        _pendingPeerConnections.Remove(userId);
                    }
                }

                if (restoring)
                {
                    for (int i = 0; i < concurrentRestores.Count; i++)
                    {
                        MultiplayerPeer restoreTarget = concurrentRestores[i];
                        _ = RunConcurrentPeerRestoreAsync(restoreTarget);
                    }

                    continue;
                }

                OperationResult result = await SynchronizeConnectedPeerAsync(peer, false);
                if (!result.Succeeded && result.ErrorCode == MultiplayerErrorCode.Busy)
                {
                    lock (_pendingPeerConnectionLock)
                    {
                        _pendingPeerConnections.Add(userId);
                        _peerConnectionPumpRunning = false;
                    }

                    await Task.Yield();
                    TryStartPendingPeerSynchronization();
                    return;
                }
            }
        }

        private async Task RunConcurrentPeerRestoreAsync(MultiplayerPeer peer)
        {
            OperationResult result = await SynchronizeConnectedPeerAsync(peer, true);
            if (!result.Succeeded && result.ErrorCode == MultiplayerErrorCode.Busy)
            {
                lock (_pendingPeerConnectionLock)
                {
                    if (!_disposed && !_intentionalLeave)
                    {
                        _pendingPeerConnections.Add(peer.User.Id);
                    }
                }

                await Task.Yield();
                TryStartPendingPeerSynchronization();
            }
        }

        private async Task<OperationResult> SynchronizeConnectedPeerAsync(
            MultiplayerPeer peer,
            bool restoring)
        {
            try
            {
                if (restoring)
                {
                    return await RestorePeerAsync(peer, CancellationToken.None);
                }

                return await SynchronizePeerAsync(peer, CancellationToken.None);
            }
            catch (Exception exception)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.peer_sync_exception",
                    exception.GetType().Name));
            }
        }

        private void MarkPeerDisconnected(MultiplayerPeer peer)
        {
            if (_room == null || Phase != SessionPhase.InGame)
            {
                return;
            }

            _room = _room.WithMemberPhase(peer.User.Id, MemberConnectionPhase.Disconnected);
            OperationResult publish = PublishCurrentRoomState();
            if (!publish.Succeeded)
            {
                SetLastResult(publish);
            }

            _game.OnPeerDisconnected(peer, _config.ReconnectGracePeriod);
            SchedulePeerReconnectExpiry(peer);
            NotifyChanged();
        }

        private void SchedulePeerReconnectExpiry(MultiplayerPeer peer)
        {
            CancelPeerReconnectExpiry(peer.User.Id);
            var cancellation = new CancellationTokenSource();
            _peerReconnectExpiry[peer.User.Id] = cancellation;
            _ = ExpirePeerReconnectAfterDelayAsync(
                peer,
                _room == null ? default(SessionId) : _room.SessionId,
                _room == null ? 0 : _room.SessionGeneration,
                cancellation);
        }

        private async Task ExpirePeerReconnectAfterDelayAsync(
            MultiplayerPeer peer,
            SessionId sessionId,
            long sessionGeneration,
            CancellationTokenSource cancellation)
        {
            try
            {
                await Task.Delay(_config.ReconnectGracePeriod, cancellation.Token);
                if (!cancellation.IsCancellationRequested && _room != null &&
                    _room.SessionId == sessionId && _room.SessionGeneration == sessionGeneration &&
                    Phase == SessionPhase.InGame)
                {
                    ExpirePeerReconnect(peer);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (_peerReconnectExpiry.TryGetValue(peer.User.Id, out CancellationTokenSource current) &&
                    ReferenceEquals(current, cancellation))
                {
                    _peerReconnectExpiry.Remove(peer.User.Id);
                }

                cancellation.Dispose();
            }
        }

        private void CancelPeerReconnectExpiry(PlatformUserId userId)
        {
            if (_peerReconnectExpiry.TryGetValue(userId, out CancellationTokenSource cancellation))
            {
                _peerReconnectExpiry.Remove(userId);
                cancellation.Cancel();
            }
        }

        private bool TryGetPeer(PlatformUserId userId, out MultiplayerPeer peer)
        {
            if (_room != null)
            {
                for (int i = 0; i < _room.Members.Count; i++)
                {
                    RoomMember member = _room.Members[i];
                    if (member.User.Id == userId)
                    {
                        peer = new MultiplayerPeer(member.User, member.SeatIndex);
                        return true;
                    }
                }
            }

            peer = default(MultiplayerPeer);
            return false;
        }
    }
}
