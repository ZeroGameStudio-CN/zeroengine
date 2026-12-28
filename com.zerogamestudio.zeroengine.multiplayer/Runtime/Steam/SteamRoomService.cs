#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    public partial class SteamRoomService :
        IPlatformRoomService,
        IRoomStatePublisher,
        IRemoteConnectionAuthorizer,
        IRoomDirectory,
        ILobbyReadinessService
    {
        private readonly ISteamRuntime _runtime;
        private readonly string _metadataPrefix;
        private readonly ISteamLobbyApi _lobbyApi;
        private readonly IOperationTimer _operationTimer;
        private readonly SteamLobbyOperationTimeouts _timeouts;
        private readonly string _readinessKey;
        private readonly SteamInviteRouter _inviteRouter;

        private OperationClaim<RoomSnapshot> _createOperation;
        private JoinOperation _joinOperation;
        private RefreshOperation _refreshOperation;
        private RoomSnapshot _currentRoom;
        private CSteamID _currentLobby = CSteamID.Nil;
        private (CSteamID Lobby, SessionId Session, PlatformUserId Member, bool Ready)? _acceptedLocalReadiness;
        private bool _disposed;

        public SteamRoomService(ISteamRuntime runtime, string metadataPrefix)
            : this(runtime, metadataPrefix, null)
        {
        }

        public SteamRoomService(
            ISteamRuntime runtime,
            string metadataPrefix,
            ISteamLobbyApi lobbyApi,
            IOperationTimer operationTimer = null,
            SteamLobbyOperationTimeouts? timeouts = null)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _metadataPrefix = SteamRoomMetadata.NormalizePrefix(metadataPrefix);
            _timeouts = timeouts ?? SteamLobbyOperationTimeouts.Default;
            if (_timeouts.Create <= TimeSpan.Zero || _timeouts.Join <= TimeSpan.Zero ||
                _timeouts.Refresh <= TimeSpan.Zero || _timeouts.Find <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeouts));
            }

            _readinessKey = Key("ready_v1");
            _operationTimer = operationTimer ?? new SteamOperationTimer();
            _lobbyApi = lobbyApi ?? new SteamworksLobbyApi();
            _lobbyApi.LobbyChatUpdated += OnLobbyChatUpdated;
            _lobbyApi.LobbyDataUpdated += OnLobbyDataUpdated;
            _inviteRouter = new SteamInviteRouter(_runtime);
            _inviteRouter.JoinRequested += OnJoinRequested;
        }

        public bool IsAvailable => !_disposed && _runtime.IsAvailable;
        public string UnavailableReasonKey => IsAvailable ? string.Empty : _runtime.UnavailableReasonKey;
        public PlatformUser LocalUser => _runtime.LocalUser;
        public RoomSnapshot CurrentRoom => _currentRoom;

        public event Action<PlatformRoomEvent> RoomEvent;
        public event Action<JoinRequest> JoinRequested;
        public event Action<RoomId> LobbyMetadataUpdated;

        public bool RequestLobbyMetadata(RoomId roomId)
        {
            if (_disposed || !IsAvailable || !TryParseLobby(roomId, out CSteamID lobby))
            {
                return false;
            }

            try
            {
                return _lobbyApi.RequestLobbyData(lobby);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public OperationResult<RoomSnapshot> SyncCurrentRoomMembers()
        {
            ThrowIfDisposed();
            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(available);
            }

            if (!_currentLobby.IsValid() || _currentRoom == null)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.steam.no_active_room");
            }

            OperationResult<RoomSnapshot> snapshot;
            try
            {
                snapshot = BuildSnapshot(_currentLobby);
            }
            catch (Exception exception)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound,
                    "multiplayer.steam.refresh_failed",
                    exception.GetType().Name);
            }

            if (!snapshot.Succeeded)
            {
                if (snapshot.ErrorCode == MultiplayerErrorCode.HostLeft && _currentRoom != null)
                {
                    Raise(RoomEventType.HostLeft, _currentRoom, _currentRoom.HostId);
                }

                return snapshot;
            }

            PublishHostSeatsIfChanged(_currentLobby, snapshot.Value);
            bool membersChanged = !HasSameSeatsAndPhases(_currentRoom.Members, snapshot.Value.Members);
            _currentRoom = snapshot.Value;
            if (membersChanged)
            {
                Raise(RoomEventType.RoomUpdated, _currentRoom, default);
            }

            return snapshot;
        }

        public async Task<OperationResult<RoomSnapshot>> CreateAsync(
            RoomCreateOptions options,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelledRoom();
            }

            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(available);
            }

            if (HasPendingOperation())
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.steam.operation_busy");
            }

            OperationResult<IReadOnlyDictionary<string, string>> metadata = SteamRoomMetadata.TryCreate(
                _metadataPrefix,
                options,
                new SessionId(Guid.NewGuid().ToString("N")),
                1,
                LocalUser.Id);
            if (!metadata.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(metadata.Result);
            }

            OperationResult metadataValidation = SteamRoomMetadata.ValidateValues(metadata.Value);
            if (!metadataValidation.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(metadataValidation);
            }

            var claim = new OperationClaim<RoomSnapshot>();
            _createOperation = claim;
            try
            {
                return await RunLobbyOperationAsync(claim, () =>
                {
                    _lobbyApi.CreateLobby(ToLobbyType(options.Visibility), options.MaxMembers,
                        (callback, ioFailure) => OnLobbyCreated(claim, metadata.Value, callback, ioFailure));
                    return null;
                }, _timeouts.Create, "create", cancellationToken);
            }
            finally
            {
                _createOperation = null;
            }
        }

        public async Task<OperationResult<RoomSnapshot>> JoinAsync(
            RoomId roomId,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelledRoom();
            }

            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(available);
            }

            if (HasPendingOperation())
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.steam.operation_busy");
            }

            if (!TryParseLobby(roomId, out CSteamID lobby))
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidArgument, "multiplayer.steam.room_id_invalid", roomId.Value);
            }

            // Only pre-validate lobby metadata when Steam already has cached lobby data locally.
            // Cold invites / uncached private lobbies populate metadata on JoinLobby -> OnLobbyEntered,
            // where BuildSnapshot enforces full metadata & policy validation and leaves unadopted lobbies on failure.
            if (HasCachedLobbyMetadata(lobby))
            {
                OperationResult policy = ValidateLobbyMetadata(key => _lobbyApi.GetLobbyData(lobby, key));
                if (!policy.Succeeded)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(policy);
                }
            }

            var operation = new JoinOperation(lobby);
            _joinOperation = operation;
            bool joined = false;
            try
            {
                OperationResult<RoomSnapshot> result = await RunLobbyOperationAsync(operation.Claim, () =>
                {
                    _lobbyApi.JoinLobby(lobby, (callback, ioFailure) => OnLobbyEntered(operation, callback, ioFailure));
                    return null;
                }, _timeouts.Join, "join", cancellationToken);
                joined = result.Succeeded;
                return result;
            }
            finally
            {
                try
                {
                    if (operation.StopInheritingMembership() && !joined)
                    {
                        LeaveUnadoptedLobby(lobby);
                    }
                }
                finally
                {
                    _joinOperation = null;
                }
            }
        }

        public Task<OperationResult> LeaveAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            var refresh = _refreshOperation;
            if (refresh != null && refresh.Caller.Task.Status == TaskStatus.RanToCompletion &&
                refresh.Caller.Task.Result.ErrorCode == MultiplayerErrorCode.Cancelled)
            {
                CompleteRefresh(refresh, CancelledRoom());
            }

            if (HasPendingOperation())
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.steam.operation_busy"));
            }

            RoomSnapshot previous = _currentRoom;
            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return Task.FromResult(available);
            }

            if (_currentLobby.IsValid())
            {
                if (_lobbyApi.GetLobbyOwner(_currentLobby).m_SteamID == ParseUserId(LocalUser.Id))
                {
                    var closed = TryCloseStage(() => _lobbyApi.SetLobbyJoinable(_currentLobby, false), "set_joinable_false");
                    if (!closed.Succeeded)
                        return Task.FromResult(closed);
                    closed = TryCloseStage(() => _lobbyApi.SetLobbyData(_currentLobby, Key("state"), "closed"), "state_closed");
                    if (!closed.Succeeded)
                        return Task.FromResult(closed);
                    closed = TryCloseStage(() => _lobbyApi.SetLobbyData(_currentLobby, Key("joinable"), "0"), "joinable_zero");
                    if (!closed.Succeeded)
                        return Task.FromResult(closed);
                }

                _lobbyApi.LeaveLobby(_currentLobby);
            }

            ClearCurrentLobby();
            if (previous != null)
            {
                Raise(RoomEventType.Closed, previous, default(PlatformUserId));
            }

            return Task.FromResult(OperationResult.Success());
        }

        private static OperationResult TryCloseStage(Func<bool> write, string stage)
        {
            try
            {
                if (write()) return OperationResult.Success();
            }
            catch (Exception)
            {
                // Steam reports a rejected write either by returning false or by throwing.
            }
            return OperationResult.Failure(MultiplayerErrorCode.LeaveFailed, "multiplayer.steam.close_failed", stage);
        }

        public OperationResult OpenInviteOverlay()
        {
            ThrowIfDisposed();
            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return available;
            }

            if (!_currentLobby.IsValid())
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.steam.invite_requires_room");
            }

            _lobbyApi.ActivateInviteOverlay(_currentLobby);
            return OperationResult.Success();
        }

        public async Task<OperationResult<RoomSnapshot>> RefreshAsync(
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelledRoom();
            }

            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(available);
            }

            if (!_currentLobby.IsValid())
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound,
                    "multiplayer.steam.no_current_room");
            }

            if (HasPendingOperation())
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.steam.refresh_busy");
            }

            var operation = new RefreshOperation(_currentLobby);
            _refreshOperation = operation;
            using var cancelled = cancellationToken.Register(() => operation.Caller.TryRetire(
                MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled"));
            if (operation.Caller.Task.IsCompleted)
            {
                CompleteRefresh(operation, CancelledRoom());
                return await operation.Caller.Task;
            }

            try
            {
                if (_lobbyApi.RequestLobbyData(operation.Lobby))
                {
                    // LobbyDataUpdate_t carries a lobby ID. Retain this request until its
                    // native notification or deadline even after the caller has cancelled.
                    _ = DrainRefreshAsync(operation);
                }
                else
                {
                    CompleteRefresh(operation, OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed"));
                }
            }
            catch (Exception exception)
            {
                CompleteRefresh(operation, OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed", exception.GetType().Name));
            }

            return await operation.Caller.Task;
        }

        public OperationResult PublishRoomState(RoomSnapshot room)
        {
            ThrowIfDisposed();
            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return available;
            }

            if (room == null || !_currentLobby.IsValid() || _currentRoom == null ||
                room.Id != _currentRoom.Id || room.SessionId != _currentRoom.SessionId ||
                _lobbyApi.GetLobbyOwner(_currentLobby).m_SteamID != ParseUserId(LocalUser.Id))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.steam.state_update_requires_host");
            }

            if ((!_currentRoom.IsJoinable || !room.IsJoinable) && !HasSameSeats(_currentRoom.Members, room.Members))
            {
                return OperationResult.Failure(MultiplayerErrorCode.SeatClaimed, "multiplayer.steam.admission_roster_changed");
            }

            string state = ToMetadataState(room.Phase);
            bool generationWritten = _lobbyApi.SetLobbyData(
                _currentLobby,
                Key("generation"),
                room.SessionGeneration.ToString(CultureInfo.InvariantCulture));
            bool stateWritten = _lobbyApi.SetLobbyData(_currentLobby, Key("state"), state);
            bool joinableWritten = _lobbyApi.SetLobbyData(
                _currentLobby,
                Key("joinable"),
                room.IsJoinable ? "1" : "0");
            PublishHostSeatsIfChanged(_currentLobby, room);
            bool lobbyUpdated = _lobbyApi.SetLobbyJoinable(_currentLobby, room.IsJoinable);
            if (!generationWritten || !stateWritten || !joinableWritten || !lobbyUpdated)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.steam.state_update_failed");
            }

            _currentRoom = room;
            return OperationResult.Success();
        }

        public OperationResult AuthorizeRemoteUser(PlatformUserId userId)
        {
            ThrowIfDisposed();
            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return available;
            }

            if (userId.IsEmpty || !_currentLobby.IsValid() || _currentRoom == null ||
                !_currentRoom.IsHost(LocalUser.Id))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.UnauthorizedPeer,
                    "multiplayer.steam.authorization_requires_host_room");
            }

            bool wasKnown = false;
            bool wasDisconnected = false;
            for (int i = 0; i < _currentRoom.Members.Count; i++)
            {
                RoomMember member = _currentRoom.Members[i];
                if (member.User.Id == userId)
                {
                    wasKnown = true;
                    wasDisconnected = member.ConnectionPhase == MemberConnectionPhase.Disconnected;
                    break;
                }
            }

            OperationResult<RoomSnapshot> current = BuildSnapshot(_currentLobby);
            if (!current.Succeeded)
            {
                return current.Result;
            }

            RoomSnapshot snapshot = current.Value;
            bool isMember = false;
            for (int i = 0; i < snapshot.Members.Count; i++)
            {
                if (snapshot.Members[i].User.Id == userId)
                {
                    isMember = true;
                    break;
                }
            }

            if (!isMember || !IsLiveLobbyMember(userId))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.UnauthorizedPeer,
                    "multiplayer.steam.remote_not_in_lobby");
            }

            if (snapshot.Members.Count > snapshot.MaxMembers)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.RoomFull,
                    "multiplayer.steam.room_over_capacity");
            }

            if (!snapshot.IsJoinable && !wasDisconnected)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.RoomStarted,
                    "multiplayer.steam.room_not_joinable");
            }

            PublishHostSeatsIfChanged(_currentLobby, snapshot);
            _currentRoom = snapshot;
            Raise(
                wasKnown ? RoomEventType.RoomUpdated : RoomEventType.MemberJoined,
                snapshot,
                userId);
            return OperationResult.Success();
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return default(ValueTask);
            }

            if (_runtime.IsAvailable)
            {
                LeaveDuringDisposal(_currentLobby);
                if (_joinOperation != null && _joinOperation.Lobby != _currentLobby)
                {
                    LeaveDuringDisposal(_joinOperation.Lobby);
                }
            }

            _disposed = true;
            _searchOperation?.TryRetire(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
            _createOperation?.TryRetire(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
            _joinOperation?.Claim.TryRetire(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
            CompleteRefresh(_refreshOperation, CancelledRoom());
            _createOperation = null;
            _joinOperation = null;
            ClearCurrentLobby();
            _inviteRouter.JoinRequested -= OnJoinRequested;
            _inviteRouter.Dispose();
            _lobbyApi.LobbyChatUpdated -= OnLobbyChatUpdated;
            _lobbyApi.LobbyDataUpdated -= OnLobbyDataUpdated;
            _lobbyApi.Dispose();
            return default(ValueTask);
        }

        private void ClearCurrentLobby()
        {
            _currentLobby = CSteamID.Nil;
            _currentRoom = null;
            _acceptedLocalReadiness = null;
        }

        private void LeaveDuringDisposal(CSteamID lobby)
        {
            if (!lobby.IsValid())
                return;
            try
            {
                _lobbyApi.LeaveLobby(lobby);
            }
            catch (Exception)
            {
                // Steam can shut down before its owner finishes disposal.
            }
        }
    }
}
#endif
