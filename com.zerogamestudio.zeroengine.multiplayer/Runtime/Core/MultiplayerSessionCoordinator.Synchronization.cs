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
                        new MultiplayerSessionContext(
                            _room,
                            _isDedicatedServer ? default(PlatformUser) : _platform.LocalUser,
                            true,
                            _isDedicatedServer ? AuthorityRole.DedicatedServer : AuthorityRole.ListenHost),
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
            PlatformUserId normalizedPeerId = NormalizePeerId(peer.User.Id);
            if (normalizedPeerId.IsEmpty)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.error.restore_peer_missing"));
            }

            int generation;
            CancellationTokenSource peerCancellation;
            lock (_pendingPeerConnectionLock)
            {
                if (_revokedPeers.Contains(normalizedPeerId))
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.KickedByHost,
                        "multiplayer.error.peer_revoked");
                }

                if (_disposed || _operationInProgress ||
                    _activePeerRestores.Contains(normalizedPeerId) ||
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
                _activePeerRestores.Add(normalizedPeerId);
                peerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                _peerRestoreCancellations[normalizedPeerId] = peerCancellation;
            }

            try
            {
                OperationResult restore = await RunWithTimeout(
                    token => _game.RestorePeerAsync(peer, token),
                    _config.InitialSyncTimeout,
                    peerCancellation.Token,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.restore_failed");

                if (IsPeerRevoked(normalizedPeerId))
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.KickedByHost,
                        "multiplayer.error.peer_revoked");
                }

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
                    await _operationLock.WaitAsync(peerCancellation.Token);
                    lockAcquired = true;

                    bool isRevoked = false;
                    bool isStale = false;
                    bool shouldPublish = false;
                    lock (_roomSnapshotLock)
                    {
                        if (IsPeerRevoked(normalizedPeerId) ||
                            (_peerOccupancyValidator != null && !_peerOccupancyValidator(normalizedPeerId, peer.SeatIndex)))
                        {
                            isRevoked = true;
                        }
                        else if (!IsCurrent(generation) || !_driver.IsServer || Phase != SessionPhase.InGame)
                        {
                            isStale = true;
                        }
                        else if (_room != null)
                        {
                            if (!TryGetPeer(normalizedPeerId, out MultiplayerPeer activeMember))
                            {
                                isRevoked = true;
                            }
                            else
                            {
                                _room = _room.WithMemberPhase(activeMember.User.Id, MemberConnectionPhase.Ready);
                                shouldPublish = true;
                            }
                        }
                    }

                    if (isRevoked)
                    {
                        return OperationResult.Failure(
                            MultiplayerErrorCode.KickedByHost,
                            "multiplayer.error.peer_revoked");
                    }

                    if (isStale)
                    {
                        return SetLastResult(StaleResult());
                    }

                    if (shouldPublish)
                    {
                        OperationResult publish = PublishCurrentRoomState();
                        if (!publish.Succeeded)
                        {
                            return SetLastResult(publish);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (IsPeerRevoked(normalizedPeerId))
                    {
                        return OperationResult.Failure(
                            MultiplayerErrorCode.KickedByHost,
                            "multiplayer.error.peer_revoked");
                    }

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
                    _activePeerRestores.Remove(normalizedPeerId);
                    if (_peerRestoreCancellations.TryGetValue(normalizedPeerId, out CancellationTokenSource current) &&
                        ReferenceEquals(current, peerCancellation))
                    {
                        _peerRestoreCancellations.Remove(normalizedPeerId);
                    }
                }

                peerCancellation.Dispose();
                TryStartPendingPeerSynchronization();
            }
        }

        /// <summary>
        /// Atomically revokes a kicked peer on the server: suppresses future grace timers,
        /// cancels only that peer's in-flight RestorePeerAsync without disturbing other peers,
        /// and optionally strips the peer from the current RoomSnapshot.
        /// </summary>
        public void CancelPeerRecoveryForRevocation(PlatformUserId userId, bool removeFromSnapshot = true)
        {
            PlatformUserId normalizedId = NormalizePeerId(userId);
            if (normalizedId.IsEmpty)
            {
                return;
            }

            CancellationTokenSource restoreCts = null;
            lock (_pendingPeerConnectionLock)
            {
                _revokedPeers.Add(normalizedId);
                _pendingPeerConnections.Remove(normalizedId);
                if (_peerRestoreCancellations.TryGetValue(normalizedId, out restoreCts))
                {
                    _peerRestoreCancellations.Remove(normalizedId);
                }
            }

            if (restoreCts != null)
            {
                try { restoreCts.Cancel(); } catch (ObjectDisposedException) { }
            }

            CancelPeerReconnectExpiry(normalizedId);

            bool removed = false;
            SessionPhase? transitionTarget = null;
            if (removeFromSnapshot)
            {
                lock (_roomSnapshotLock)
                {
                    if (_room != null)
                    {
                        List<RoomMember> remaining = new List<RoomMember>(_room.Members.Count);
                        for (int i = 0; i < _room.Members.Count; i++)
                        {
                            RoomMember member = _room.Members[i];
                            if (NormalizePeerId(member.User.Id) == normalizedId)
                            {
                                removed = true;
                                continue;
                            }

                            remaining.Add(member);
                        }

                        if (removed)
                        {
                            _room = _room.WithMembers(remaining);
                            SessionPhase currentPhase = Phase;
                            if (currentPhase == SessionPhase.InRoom || currentPhase == SessionPhase.Ready)
                            {
                                SessionPhase targetPhase = MeetsReadyConditions()
                                    ? SessionPhase.Ready
                                    : SessionPhase.InRoom;
                                if (targetPhase != currentPhase)
                                {
                                    _room = _room.WithSession(
                                        _room.SessionGeneration,
                                        targetPhase,
                                        false,
                                        _room.IsJoinable);
                                    transitionTarget = targetPhase;
                                }
                            }
                        }
                    }
                }
            }

            if (removed)
            {
                PublishCurrentRoomState();
                if (transitionTarget.HasValue)
                {
                    Transition(transitionTarget.Value);
                }

                NotifyChanged();
            }
        }

        private bool IsPeerRevoked(PlatformUserId userId)
        {
            PlatformUserId normalizedId = NormalizePeerId(userId);
            if (normalizedId.IsEmpty)
            {
                return false;
            }

            lock (_pendingPeerConnectionLock)
            {
                return _revokedPeers.Contains(normalizedId);
            }
        }

        private static PlatformUserId NormalizePeerId(PlatformUserId userId)
        {
            return new PlatformUserId(userId.Value == null ? string.Empty : userId.Value.Trim());
        }

        private void CancelAllPeerRecoveries()
        {
            List<CancellationTokenSource> restores;
            List<CancellationTokenSource> expiries;
            lock (_pendingPeerConnectionLock)
            {
                restores = new List<CancellationTokenSource>(_peerRestoreCancellations.Values);
                _peerRestoreCancellations.Clear();
                expiries = new List<CancellationTokenSource>(_peerReconnectExpiry.Values);
                _peerReconnectExpiry.Clear();
            }

            for (int i = 0; i < restores.Count; i++)
            {
                try { restores[i].Cancel(); } catch (ObjectDisposedException) { }
            }

            for (int i = 0; i < expiries.Count; i++)
            {
                try { expiries[i].Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        private void QueuePendingPeerConnection(PlatformUserId userId)
        {
            PlatformUserId normalizedId = NormalizePeerId(userId);
            if (normalizedId.IsEmpty || normalizedId == NormalizePeerId(_platform.LocalUser.Id))
            {
                return;
            }

            lock (_pendingPeerConnectionLock)
            {
                if (_disposed || _intentionalLeave || _revokedPeers.Contains(normalizedId))
                {
                    return;
                }

                _pendingPeerConnections.Add(normalizedId);
            }

            TryStartPendingPeerSynchronization();
        }

        private void RemovePendingPeerConnection(PlatformUserId userId)
        {
            PlatformUserId normalizedId = NormalizePeerId(userId);
            if (normalizedId.IsEmpty)
            {
                return;
            }

            lock (_pendingPeerConnectionLock)
            {
                _pendingPeerConnections.Remove(normalizedId);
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
            PlatformUserId normalizedId = NormalizePeerId(peer.User.Id);
            OperationResult result = await SynchronizeConnectedPeerAsync(peer, true);
            if (!result.Succeeded && result.ErrorCode == MultiplayerErrorCode.Busy)
            {
                bool requeued = false;
                lock (_pendingPeerConnectionLock)
                {
                    if (!_disposed && !_intentionalLeave && !normalizedId.IsEmpty && !_revokedPeers.Contains(normalizedId))
                    {
                        _pendingPeerConnections.Add(normalizedId);
                        requeued = true;
                    }
                }

                if (requeued)
                {
                    await Task.Yield();
                    TryStartPendingPeerSynchronization();
                }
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
            PlatformUserId normalizedId = NormalizePeerId(peer.User.Id);
            bool updated = false;
            lock (_roomSnapshotLock)
            {
                if (_room == null || Phase != SessionPhase.InGame || IsPeerRevoked(normalizedId))
                {
                    return;
                }

                if (!TryGetPeer(normalizedId, out MultiplayerPeer activeMember))
                {
                    return;
                }

                _room = _room.WithMemberPhase(activeMember.User.Id, MemberConnectionPhase.Disconnected);
                updated = true;
            }

            if (!updated)
            {
                return;
            }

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
            PlatformUserId normalizedId = NormalizePeerId(peer.User.Id);
            CancellationTokenSource previous = null;
            var cancellation = new CancellationTokenSource();
            lock (_pendingPeerConnectionLock)
            {
                if (_peerReconnectExpiry.TryGetValue(normalizedId, out previous))
                {
                    _peerReconnectExpiry.Remove(normalizedId);
                }

                _peerReconnectExpiry[normalizedId] = cancellation;
            }

            if (previous != null)
            {
                try { previous.Cancel(); } catch (ObjectDisposedException) { }
            }

            RoomSnapshot room = _room;
            _ = ExpirePeerReconnectAfterDelayAsync(
                peer,
                normalizedId,
                room == null ? default(SessionId) : room.SessionId,
                room == null ? 0 : room.SessionGeneration,
                cancellation);
        }

        private async Task ExpirePeerReconnectAfterDelayAsync(
            MultiplayerPeer peer,
            PlatformUserId normalizedId,
            SessionId sessionId,
            long sessionGeneration,
            CancellationTokenSource cancellation)
        {
            try
            {
                await Task.Delay(_config.ReconnectGracePeriod, cancellation.Token);
                RoomSnapshot room = _room;
                if (!cancellation.IsCancellationRequested && room != null &&
                    room.SessionId == sessionId && room.SessionGeneration == sessionGeneration &&
                    Phase == SessionPhase.InGame && !IsPeerRevoked(normalizedId))
                {
                    ExpirePeerReconnect(peer);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_pendingPeerConnectionLock)
                {
                    if (_peerReconnectExpiry.TryGetValue(normalizedId, out CancellationTokenSource current) &&
                        ReferenceEquals(current, cancellation))
                    {
                        _peerReconnectExpiry.Remove(normalizedId);
                    }
                }

                cancellation.Dispose();
            }
        }

        private void CancelPeerReconnectExpiry(PlatformUserId userId)
        {
            PlatformUserId normalizedId = NormalizePeerId(userId);
            CancellationTokenSource cancellation = null;
            lock (_pendingPeerConnectionLock)
            {
                if (_peerReconnectExpiry.TryGetValue(normalizedId, out cancellation))
                {
                    _peerReconnectExpiry.Remove(normalizedId);
                }
            }

            if (cancellation != null)
            {
                try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
            }
        }

        private bool TryGetPeer(PlatformUserId userId, out MultiplayerPeer peer)
        {
            RoomSnapshot room = _room;
            PlatformUserId normalizedId = NormalizePeerId(userId);
            if (room != null && !normalizedId.IsEmpty)
            {
                for (int i = 0; i < room.Members.Count; i++)
                {
                    RoomMember member = room.Members[i];
                    if (NormalizePeerId(member.User.Id) == normalizedId)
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
