using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public sealed partial class MultiplayerSessionCoordinator
    {
        private bool TryBeginOperation(out OperationResult failure)
        {
            ThrowIfDisposed();
            if (!_operationLock.Wait(0))
            {
                failure = OperationResult.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.error.operation_in_progress");
                return false;
            }

            _operationInProgress = true;
            failure = OperationResult.Success();
            NotifyChanged();
            return true;
        }

        private OperationResult InitializeCore(CancellationToken cancellationToken)
        {
            try
            {
                _operationGeneration.Begin();
                OperationResult transition = Transition(SessionPhase.Initializing);
                if (!transition.Succeeded)
                {
                    return SetLastResult(transition);
                }

                IReadOnlyList<string> configErrors = MultiplayerSessionSettings.Validate(_config);
                if (configErrors.Count > 0)
                {
                    OperationResult failure = OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        configErrors[0]);
                    Transition(SessionPhase.Failed);
                    return SetLastResult(failure);
                }

                if (!_platform.IsAvailable)
                {
                    OperationResult failure = OperationResult.Failure(
                        MultiplayerErrorCode.PlatformUnavailable,
                        string.IsNullOrWhiteSpace(_platform.UnavailableReasonKey)
                            ? "multiplayer.error.platform_unavailable"
                            : _platform.UnavailableReasonKey);
                    Transition(SessionPhase.Failed);
                    return SetLastResult(failure);
                }

                cancellationToken.ThrowIfCancellationRequested();
                Transition(SessionPhase.Idle);
                return SetLastResult(OperationResult.Success());
            }
            catch (OperationCanceledException)
            {
                OperationResult failure = OperationResult.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled");
                TransitionToFailedIfAllowed();
                return SetLastResult(failure);
            }
        }

        private void EndOperation()
        {
            if (_retryOperation != RetryOperationKind.CreateRoom)
            {
                _retryCreatePolicy = default;
            }

            _operationInProgress = false;
            _operationLock.Release();
            NotifyChanged();
            TryStartPendingPeerSynchronization();
        }

        private OperationResult Transition(SessionPhase target)
        {
            return _stateMachine.TryTransition(target);
        }

        private OperationResult PublishCurrentRoomState()
        {
            RoomSnapshot room = _room;
            if (room == null || (!_isDedicatedServer && !room.IsHost(_platform.LocalUser.Id)))
            {
                return OperationResult.Success();
            }

            IRoomStatePublisher publisher = _platform as IRoomStatePublisher;
            return publisher == null
                ? OperationResult.Success()
                : publisher.PublishRoomState(room);
        }

        private void TransitionToFailedIfAllowed()
        {
            if (MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Failed))
            {
                Transition(SessionPhase.Failed);
            }
        }

        private bool IsCurrent(int generation)
        {
            return _operationGeneration.IsCurrent(generation);
        }

        private OperationResult<RoomSnapshot> FailRoomOperation(OperationResult failure)
        {
            TransitionToFailedIfAllowed();
            ClearPendingPeerConnections();
            _room = null;
            SetLastResult(failure);
            return OperationResult<RoomSnapshot>.FromFailure(failure);
        }

        private OperationResult<RoomSnapshot> StaleRoomResult()
        {
            return OperationResult<RoomSnapshot>.FromFailure(SetLastResult(StaleResult()));
        }

        private static OperationResult StaleResult()
        {
            return OperationResult.Failure(
                MultiplayerErrorCode.StaleOperation,
                "multiplayer.error.stale_operation");
        }

        private static TimeSpan Minimum(TimeSpan left, TimeSpan right)
        {
            return left <= right ? left : right;
        }

        private OperationResult SetLastResult(OperationResult result)
        {
            _lastResult = result;
            NotifyChanged();
            return result;
        }

        private bool MeetsReadyConditions()
        {
            RoomSnapshot room = _room;
            bool isAuthority = _driver.IsServer &&
                (_isDedicatedServer || (room != null && room.IsHost(_platform.LocalUser.Id)));
            if (room == null || !isAuthority)
            {
                return false;
            }

            SeatCapacitySummary summary = room.GetCapacitySummary();
            int minimumHumans = ResolveMinimumHumanPlayers(_config, summary.BotCount);
            return summary.MeetsStartConditions(_config.MinimumPlayersToStart, minimumHumans);
        }

        private static int ResolveMinimumHumanPlayers(IMultiplayerSessionSettings config, int botCount)
        {
            IMultiplayerSessionBotSettings botSettings = config as IMultiplayerSessionBotSettings;
            if (botSettings != null)
            {
                return botSettings.MinimumHumanPlayersToStart < 0 ? 0 : botSettings.MinimumHumanPlayersToStart;
            }

            if (botCount > 0)
            {
                return 1;
            }

            return config.MinimumPlayersToStart < 1 ? 1 : config.MinimumPlayersToStart;
        }

        private void ResetSessionLifecycleState(bool isDedicatedServer)
        {
            _intentionalLeave = false;
            _isDedicatedServer = isDedicatedServer;
            _terminalEndReason = null;
            _terminalError = default(OperationResult);
            _sessionEndedNotified = false;
            lock (_pendingPeerConnectionLock)
            {
                _revokedPeers.Clear();
            }
        }

        private static bool IsTerminalErrorCode(MultiplayerErrorCode errorCode)
        {
            return errorCode == MultiplayerErrorCode.KickedByHost ||
                   errorCode == MultiplayerErrorCode.RoomDisbanded ||
                   errorCode == MultiplayerErrorCode.HostLeft;
        }

        private static SessionEndReason MapTerminalErrorCode(MultiplayerErrorCode errorCode)
        {
            switch (errorCode)
            {
                case MultiplayerErrorCode.KickedByHost:
                    return SessionEndReason.KickedByHost;
                case MultiplayerErrorCode.RoomDisbanded:
                    return SessionEndReason.RoomDisbanded;
                case MultiplayerErrorCode.HostLeft:
                    return SessionEndReason.HostLeft;
                default:
                    return SessionEndReason.Failure;
            }
        }

        private void OnPhaseChanged(SessionPhase previous, SessionPhase current)
        {
            NotifyChanged();
            TryStartPendingPeerSynchronization();
        }

        private void OnJoinRequested(JoinRequest request)
        {
            InviteRouteAction action = _inviteRouter.Route(request, Phase, _room);
            Action<JoinRequest, InviteRouteAction> handler = JoinRequestRouted;
            if (handler != null)
            {
                handler(request, action);
            }

            NotifyChanged();
        }

        private void OnRoomEvent(PlatformRoomEvent roomEvent)
        {
            if (_intentionalLeave || Phase == SessionPhase.Leaving || _room == null || roomEvent.RoomId != _room.Id)
            {
                return;
            }

            if (roomEvent.Snapshot != null && roomEvent.Snapshot.IsClosed &&
                roomEvent.Snapshot.SessionId == _room.SessionId)
            {
                if (roomEvent.Snapshot.ClosedReason == RoomClosedReason.HostDisbanded ||
                    roomEvent.Snapshot.ClosedReason == RoomClosedReason.AdminClosed)
                {
                    EnterTerminalRecovery(
                        SessionEndReason.RoomDisbanded,
                        OperationResult.Failure(
                            MultiplayerErrorCode.RoomDisbanded,
                            "multiplayer.error.room_disbanded"));
                    return;
                }

                EnterHostLeftRecovery();
                NotifyChanged();
                return;
            }

            if (roomEvent.Type == RoomEventType.Closed)
            {
                if (roomEvent.Snapshot != null && roomEvent.Snapshot.SessionId != _room.SessionId)
                {
                    return;
                }

                EnterTerminalRecovery(
                    SessionEndReason.RoomDisbanded,
                    OperationResult.Failure(
                        MultiplayerErrorCode.RoomDisbanded,
                        "multiplayer.error.room_disbanded"));
                return;
            }

            if (roomEvent.Type == RoomEventType.HostLeft)
            {
                if (roomEvent.Snapshot != null && roomEvent.Snapshot.SessionId != _room.SessionId)
                {
                    return;
                }

                EnterHostLeftRecovery();
                NotifyChanged();
                return;
            }

            if (roomEvent.SessionGeneration != _room.SessionGeneration &&
                !IsValidRemoteGenerationAdvance(roomEvent.Snapshot))
            {
                return;
            }

            if (roomEvent.Type == RoomEventType.MemberLeft)
            {
                RemovePendingPeerConnection(roomEvent.MemberId);
            }

            if (roomEvent.Type == RoomEventType.MemberLeft && Phase == SessionPhase.InGame)
            {
                if (IsPeerRevoked(roomEvent.MemberId))
                {
                    if (roomEvent.Snapshot != null)
                    {
                        _room = MergeConnectionPhases(_room, roomEvent.Snapshot);
                        NotifyChanged();
                    }

                    return;
                }

                MultiplayerPeer disconnectedPeer;
                if (TryGetPeer(roomEvent.MemberId, out disconnectedPeer))
                {
                    MarkPeerDisconnected(disconnectedPeer);
                }

                return;
            }

            if (roomEvent.Snapshot != null)
            {
                _room = MergeConnectionPhases(_room, roomEvent.Snapshot);
                ApplyRemoteRoomPhase();
            }

            if (roomEvent.Type == RoomEventType.MemberLeft)
            {
                if (Phase == SessionPhase.Ready || Phase == SessionPhase.Synchronizing)
                {
                    _room = _room.WithSession(
                        _room.SessionGeneration,
                        SessionPhase.InRoom,
                        false,
                        true);
                    Transition(SessionPhase.InRoom);
                    OperationResult publish = PublishCurrentRoomState();
                    if (!publish.Succeeded)
                    {
                        SetLastResult(publish);
                    }
                }
            }
            NotifyChanged();
            TryStartPendingPeerSynchronization();
        }

        private void ApplyRemoteRoomPhase()
        {
            if (_room == null || _isDedicatedServer || _room.IsHost(_platform.LocalUser.Id))
            {
                return;
            }

            if (_room.Phase == SessionPhase.Starting && Phase == SessionPhase.Ready)
            {
                Transition(SessionPhase.Starting);
            }
            else if (_room.Phase == SessionPhase.InGame &&
                     (Phase == SessionPhase.Ready || Phase == SessionPhase.Starting ||
                      Phase == SessionPhase.Synchronizing))
            {
                Transition(SessionPhase.InGame);
            }
            else if (_room.Phase == SessionPhase.Ready && Phase == SessionPhase.Starting)
            {
                Transition(SessionPhase.Ready);
            }
            else if (_room.Phase == SessionPhase.Failed &&
                     MultiplayerSessionStateMachine.CanTransition(Phase, SessionPhase.Failed))
            {
                Transition(SessionPhase.Failed);
                SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.remote_session_failed"));
            }
        }

        private bool IsValidRemoteGenerationAdvance(RoomSnapshot incoming)
        {
            if (incoming == null || _room == null || _isDedicatedServer || _room.IsHost(_platform.LocalUser.Id) ||
                incoming.Id != _room.Id || incoming.SessionId != _room.SessionId ||
                incoming.SessionGeneration <= _room.SessionGeneration)
            {
                return false;
            }

            return incoming.Phase == SessionPhase.Starting ||
                   incoming.Phase == SessionPhase.InGame ||
                   incoming.Phase == SessionPhase.Ready ||
                   incoming.Phase == SessionPhase.Failed;
        }

        private static RoomSnapshot MergeConnectionPhases(
            RoomSnapshot current,
            RoomSnapshot incoming)
        {
            if (current == null || incoming == null)
            {
                return incoming;
            }

            List<RoomMember> members = new List<RoomMember>(incoming.Members.Count);
            for (int i = 0; i < incoming.Members.Count; i++)
            {
                RoomMember next = incoming.Members[i];
                for (int j = 0; j < current.Members.Count; j++)
                {
                    RoomMember previous = current.Members[j];
                    if (previous.User.Id == next.User.Id)
                    {
                        MemberConnectionPhase mergedPhase = next.IsBot
                            ? next.ConnectionPhase
                            : SelectConnectionPhase(previous.ConnectionPhase, next.ConnectionPhase);
                        RoomSeatKind mergedKind = next.IsBot || !previous.IsBot ? next.SeatKind : previous.SeatKind;
                        string mergedBotProfile = !string.IsNullOrEmpty(next.BotProfileId)
                            ? next.BotProfileId
                            : previous.BotProfileId;
                        next = new RoomMember(
                            next.User,
                            mergedPhase,
                            next.IsHost,
                            next.SeatIndex,
                            mergedKind,
                            mergedBotProfile);
                        break;
                    }
                }

                members.Add(next);
            }

            RoomPasswordAccess passwordAccess = incoming.PasswordAccess.IsLocked
                ? incoming.PasswordAccess
                : current.PasswordAccess;
            string mergedRoomCode = !string.IsNullOrEmpty(incoming.RoomCode)
                ? incoming.RoomCode
                : (incoming.IsClosed ? string.Empty : current.RoomCode);
            RoomClosedReason mergedClosedReason = incoming.IsClosed
                ? incoming.ClosedReason
                : current.ClosedReason;
            SessionTopology mergedTopology = incoming.Topology != SessionTopology.ListenHost
                ? incoming.Topology
                : current.Topology;
            RoomSnapshotMetadata mergedMetadata = new RoomSnapshotMetadata(
                mergedRoomCode,
                mergedClosedReason,
                mergedTopology,
                incoming.Metadata.BotCount,
                incoming.Metadata.GraceReservedCount);
            string mergedConnectionAddress = !string.IsNullOrWhiteSpace(incoming.ConnectionAddress)
                ? incoming.ConnectionAddress
                : current.ConnectionAddress;

            return new RoomSnapshot(
                incoming.Id,
                incoming.HostId,
                members,
                incoming.MaxMembers,
                incoming.Visibility,
                incoming.IsJoinable,
                incoming.ProductId,
                incoming.ProtocolVersion,
                incoming.GameProtocolVersion,
                incoming.ContentRevision,
                incoming.BuildVersion,
                incoming.GameRoomId,
                incoming.SessionId,
                incoming.SessionGeneration,
                incoming.Phase,
                incoming.HasStarted,
                mergedConnectionAddress,
                passwordAccess,
                mergedMetadata);
        }

        private static MemberConnectionPhase SelectConnectionPhase(
            MemberConnectionPhase current,
            MemberConnectionPhase incoming)
        {
            if (incoming == MemberConnectionPhase.Disconnected)
            {
                return incoming;
            }

            if (current == MemberConnectionPhase.Disconnected)
            {
                return incoming == MemberConnectionPhase.LobbyOnly ? current : incoming;
            }

            return ConnectionPhaseRank(current) >= ConnectionPhaseRank(incoming)
                ? current
                : incoming;
        }

        private static int ConnectionPhaseRank(MemberConnectionPhase phase)
        {
            switch (phase)
            {
                case MemberConnectionPhase.Connecting:
                    return 1;
                case MemberConnectionPhase.Connected:
                    return 2;
                case MemberConnectionPhase.Synchronizing:
                    return 3;
                case MemberConnectionPhase.Ready:
                    return 4;
                default:
                    return 0;
            }
        }

        private void OnConnectionEvent(ConnectionEvent connectionEvent)
        {
            if (_intentionalLeave)
            {
                return;
            }

            if (connectionEvent.ErrorCode == MultiplayerErrorCode.KickedByHost)
            {
                EnterTerminalRecovery(
                    SessionEndReason.KickedByHost,
                    OperationResult.Failure(
                        MultiplayerErrorCode.KickedByHost,
                        string.IsNullOrWhiteSpace(connectionEvent.MessageKey)
                            ? "multiplayer.error.kicked_by_host"
                            : connectionEvent.MessageKey));
                return;
            }

            if (connectionEvent.ErrorCode == MultiplayerErrorCode.RoomDisbanded)
            {
                EnterTerminalRecovery(
                    SessionEndReason.RoomDisbanded,
                    OperationResult.Failure(
                        MultiplayerErrorCode.RoomDisbanded,
                        string.IsNullOrWhiteSpace(connectionEvent.MessageKey)
                            ? "multiplayer.error.room_disbanded"
                            : connectionEvent.MessageKey));
                return;
            }

            if (connectionEvent.ErrorCode == MultiplayerErrorCode.HostLeft)
            {
                EnterHostLeftRecovery();
                return;
            }

            if (connectionEvent.Type == ConnectionEventType.PeerRejected)
            {
                return;
            }

            if (connectionEvent.Type == ConnectionEventType.PeerConnected && _driver.IsServer)
            {
                if (IsPeerRevoked(connectionEvent.UserId))
                {
                    return;
                }

                MultiplayerPeer connectedPeer;
                if (TryGetPeer(connectionEvent.UserId, out connectedPeer))
                {
                    CancelPeerReconnectExpiry(connectedPeer.User.Id);
                }

                QueuePendingPeerConnection(connectionEvent.UserId);
                return;
            }

            if (connectionEvent.Type == ConnectionEventType.PeerDisconnected)
            {
                RemovePendingPeerConnection(connectionEvent.UserId);
                if (IsPeerRevoked(connectionEvent.UserId))
                {
                    return;
                }
            }

            if (_terminalEndReason.HasValue)
            {
                return;
            }

            bool localIsAuthority = _isDedicatedServer || (_room != null && _room.IsHost(_platform.LocalUser.Id));
            if (connectionEvent.Type == ConnectionEventType.LocalDisconnected &&
                Phase == SessionPhase.InGame && _config.ReconnectEnabled && !localIsAuthority)
            {
                _reconnectRemaining = _config.ReconnectHardDeadline;
                _reconnectAttempt = 0;
                Transition(SessionPhase.Reconnecting);
                SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.TransportFailed,
                    string.IsNullOrWhiteSpace(connectionEvent.MessageKey)
                        ? "multiplayer.error.connection_lost"
                        : connectionEvent.MessageKey));
            }
            else if (connectionEvent.Type == ConnectionEventType.LocalDisconnected && !localIsAuthority &&
                     (Phase == SessionPhase.InRoom ||
                      Phase == SessionPhase.Ready ||
                      Phase == SessionPhase.Starting ||
                      (Phase == SessionPhase.Synchronizing && _activeReconnectCancellation == null) ||
                      (Phase == SessionPhase.InGame && !_config.ReconnectEnabled)))
            {
                EnterTransportRecovery(connectionEvent);
            }
            else if ((connectionEvent.Type == ConnectionEventType.LocalDisconnected ||
                      connectionEvent.Type == ConnectionEventType.Failed) &&
                     Phase == SessionPhase.InGame && localIsAuthority)
            {
                EnterTransportRecovery(connectionEvent);
            }
            else if (connectionEvent.Type == ConnectionEventType.ClientConnected &&
                     Phase == SessionPhase.Reconnecting)
            {
                Transition(SessionPhase.Synchronizing);
            }
            else if (connectionEvent.Type == ConnectionEventType.PeerDisconnected &&
                     Phase == SessionPhase.InGame && _driver.IsServer)
            {
                MultiplayerPeer peer;
                if (TryGetPeer(connectionEvent.UserId, out peer))
                {
                    MarkPeerDisconnected(peer);
                }
            }
        }

        private void NotifyChanged()
        {
            Action handler = Changed;
            if (handler != null)
            {
                handler();
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(MultiplayerSessionCoordinator));
            }
        }

        private static async Task<OperationResult<T>> RunWithTimeout<T>(
            Func<CancellationToken, Task<OperationResult<T>>> operation,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            MultiplayerErrorCode exceptionCode,
            string exceptionMessageKey)
        {
            using (CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutSource.CancelAfter(timeout);
                try
                {
                    return await operation(timeoutSource.Token);
                }
                catch (OperationCanceledException)
                {
                    return cancellationToken.IsCancellationRequested
                        ? OperationResult<T>.Failure(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled")
                        : OperationResult<T>.Failure(MultiplayerErrorCode.Timeout, "multiplayer.error.timeout");
                }
                catch (Exception exception)
                {
                    return OperationResult<T>.Failure(
                        exceptionCode,
                        exceptionMessageKey,
                        exception.GetType().Name);
                }
            }
        }

        private static async Task<OperationResult> RunWithTimeout(
            Func<CancellationToken, Task<OperationResult>> operation,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            MultiplayerErrorCode exceptionCode,
            string exceptionMessageKey)
        {
            using (CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeoutSource.CancelAfter(timeout);
                try
                {
                    return await operation(timeoutSource.Token);
                }
                catch (OperationCanceledException)
                {
                    return cancellationToken.IsCancellationRequested
                        ? OperationResult.Failure(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled")
                        : OperationResult.Failure(MultiplayerErrorCode.Timeout, "multiplayer.error.timeout");
                }
                catch (Exception exception)
                {
                    return OperationResult.Failure(
                        exceptionCode,
                        exceptionMessageKey,
                        exception.GetType().Name);
                }
            }
        }
    }
}
