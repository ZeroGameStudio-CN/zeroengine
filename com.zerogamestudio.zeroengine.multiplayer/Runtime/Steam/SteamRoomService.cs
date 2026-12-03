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

            OperationResult policy = ValidateLobbyMetadata(key => _lobbyApi.GetLobbyData(lobby, key));
            if (!policy.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(policy);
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

        private void OnLobbyCreated(
            OperationClaim<RoomSnapshot> claim,
            IReadOnlyDictionary<string, string> metadata,
            LobbyCreated_t callback,
            bool ioFailure)
        {
            var lobby = new CSteamID(callback.m_ulSteamIDLobby);
            bool created = !ioFailure && callback.m_eResult == EResult.k_EResultOK && lobby.IsValid();
            if (!ReferenceEquals(_createOperation, claim) || !claim.TryClaim())
            {
                if (created)
                {
                    LeaveUnadoptedLobby(lobby);
                }

                return;
            }

            if (!created)
            {
                claim.Finish(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.CreateFailed, "multiplayer.steam.create_failed", callback.m_eResult.ToString()));
                return;
            }

            OperationResult<RoomSnapshot> snapshot;
            try
            {
                snapshot = InitializeCreatedLobby(lobby, metadata);
            }
            catch (Exception exception)
            {
                snapshot = OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.CreateFailed, "multiplayer.steam.create_failed", exception.GetType().Name);
            }

            if (!snapshot.Succeeded)
            {
                snapshot = LeaveAfterFailure(lobby, snapshot);
            }

            FinishLobbyEntry(claim, lobby, snapshot, default, MultiplayerErrorCode.CreateFailed, "multiplayer.steam.create_failed");
        }

        private OperationResult<RoomSnapshot> InitializeCreatedLobby(
            CSteamID lobby, IReadOnlyDictionary<string, string> metadata)
        {
            foreach (KeyValuePair<string, string> pair in metadata)
            {
                if (!_lobbyApi.SetLobbyData(lobby, pair.Key, pair.Value))
                {
                    return OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.CreateFailed, "multiplayer.steam.metadata_write_failed", pair.Key);
                }
            }

            if (!_lobbyApi.SetLobbyJoinable(lobby, true))
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.CreateFailed, "multiplayer.steam.joinable_update_failed");
            }

            return BuildSnapshot(lobby);
        }

        private void OnLobbyEntered(JoinOperation operation, LobbyEnter_t callback, bool ioFailure)
        {
            var lobby = new CSteamID(callback.m_ulSteamIDLobby);
            var response = (EChatRoomEnterResponse)callback.m_EChatRoomEnterResponse;
            bool entered = !ioFailure && response == EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess &&
                lobby.IsValid();
            if (!ReferenceEquals(_joinOperation, operation) || !operation.Claim.TryClaim())
            {
                if (entered && lobby != _currentLobby)
                {
                    JoinOperation active = _joinOperation;
                    if (active == null || ReferenceEquals(active, operation) ||
                        active.Lobby != lobby || !active.TryInheritMembership())
                    {
                        LeaveUnadoptedLobby(lobby);
                    }
                }

                return;
            }

            OperationResult<RoomSnapshot> snapshot;
            if (!entered || lobby != operation.Lobby)
            {
                snapshot = OperationResult<RoomSnapshot>.Failure(
                    response == EChatRoomEnterResponse.k_EChatRoomEnterResponseFull
                        ? MultiplayerErrorCode.RoomFull : MultiplayerErrorCode.JoinFailed,
                    "multiplayer.steam.join_failed", response.ToString());
            }
            else
            {
                try
                {
                    snapshot = BuildSnapshot(lobby);
                }
                catch (Exception exception)
                {
                    snapshot = OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.JoinFailed, "multiplayer.steam.join_failed", exception.GetType().Name);
                }
            }

            if (!snapshot.Succeeded)
            {
                bool inherited = operation.StopInheritingMembership();
                if (entered)
                {
                    snapshot = LeaveAfterFailure(lobby, snapshot);
                }

                if (inherited && (!entered || operation.Lobby != lobby))
                {
                    snapshot = LeaveAfterFailure(operation.Lobby, snapshot);
                }
            }

            FinishLobbyEntry(operation.Claim, lobby, snapshot, LocalUser.Id, MultiplayerErrorCode.JoinFailed, "multiplayer.steam.join_failed");
        }

        private void FinishLobbyEntry(
            OperationClaim<RoomSnapshot> claim,
            CSteamID lobby,
            OperationResult<RoomSnapshot> snapshot,
            PlatformUserId eventMember,
            MultiplayerErrorCode failureCode,
            string failureKey)
        {
            if (snapshot.Succeeded)
            {
                _acceptedLocalReadiness = null;
                _currentLobby = lobby;
                _currentRoom = snapshot.Value;
                try
                {
                    Raise(RoomEventType.RoomUpdated, snapshot.Value, eventMember);
                }
                catch (Exception exception)
                {
                    snapshot = OperationResult<RoomSnapshot>.Failure(failureCode, failureKey, exception.Message);
                    if (_currentLobby == lobby)
                    {
                        ClearCurrentLobby();
                        snapshot = LeaveAfterFailure(lobby, snapshot);
                    }
                }
            }

            claim.Finish(snapshot);
        }

        private OperationResult<RoomSnapshot> LeaveAfterFailure(
            CSteamID lobby, OperationResult<RoomSnapshot> failure)
        {
            try
            {
                LeaveUnadoptedLobby(lobby);
                return failure;
            }
            catch (Exception exception)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.LeaveFailed, "multiplayer.steam.leave_failed", exception.GetType().Name);
            }
        }

        private void LeaveUnadoptedLobby(CSteamID lobby)
        {
            if (lobby != _currentLobby && _runtime.IsAvailable)
            {
                _lobbyApi.LeaveLobby(lobby);
            }
        }

        private void OnLobbyChatUpdated(LobbyChatUpdate_t callback)
        {
            if (!_currentLobby.IsValid() || callback.m_ulSteamIDLobby != _currentLobby.m_SteamID)
            {
                return;
            }

            PlatformUserId changed = new PlatformUserId(
                callback.m_ulSteamIDUserChanged.ToString(CultureInfo.InvariantCulture));
            EChatMemberStateChange change = (EChatMemberStateChange)callback.m_rgfChatMemberStateChange;
            bool entered = (change & EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0;
            bool left = (change & (EChatMemberStateChange.k_EChatMemberStateChangeLeft |
                                   EChatMemberStateChange.k_EChatMemberStateChangeDisconnected |
                                   EChatMemberStateChange.k_EChatMemberStateChangeKicked |
                                   EChatMemberStateChange.k_EChatMemberStateChangeBanned)) != 0;

            RoomSnapshot previous = _currentRoom;
            if (left && _acceptedLocalReadiness is { } confirmed && changed == confirmed.Member)
                _acceptedLocalReadiness = null;
            if (left && previous != null && changed == previous.HostId)
            {
                Raise(RoomEventType.HostLeft, previous, changed);
                return;
            }

            OperationResult<RoomSnapshot> snapshot = BuildSnapshot(_currentLobby);
            if (!snapshot.Succeeded)
            {
                return;
            }

            _currentRoom = snapshot.Value;
            Raise(
                entered ? RoomEventType.MemberJoined : left ? RoomEventType.MemberLeft : RoomEventType.RoomUpdated,
                _currentRoom,
                changed);
        }

        private void OnLobbyDataUpdated(LobbyDataUpdate_t callback)
        {
            if (!_currentLobby.IsValid() || callback.m_ulSteamIDLobby != _currentLobby.m_SteamID)
            {
                return;
            }

            if (callback.m_ulSteamIDMember != callback.m_ulSteamIDLobby)
            {
                if (callback.m_bSuccess != 0)
                {
                    Raise(RoomEventType.DataChanged, _currentRoom, new PlatformUserId(
                        callback.m_ulSteamIDMember.ToString(CultureInfo.InvariantCulture)));
                }

                return;
            }

            RefreshOperation operation = _refreshOperation;
            if (operation != null && operation.Lobby != _currentLobby)
            {
                operation = null;
            }

            if (callback.m_bSuccess == 0)
            {
                CompleteRefresh(operation, OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed"));
                return;
            }

            OperationResult<RoomSnapshot> snapshot;
            try
            {
                snapshot = BuildSnapshot(_currentLobby);
            }
            catch (Exception exception)
            {
                snapshot = OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed", exception.GetType().Name);
            }

            if (snapshot.Succeeded)
            {
                _currentRoom = snapshot.Value;
            }

            CompleteRefresh(operation, snapshot);
            if (snapshot.Succeeded)
            {
                Raise(RoomEventType.DataChanged, snapshot.Value, default);
            }
        }

        private OperationResult<RoomSnapshot> BuildSnapshot(CSteamID lobby)
        {
            string Read(string key) => _lobbyApi.GetLobbyData(lobby, key);
            OperationResult<SteamRoomDescriptor> metadata = SteamRoomMetadata.Read(_metadataPrefix, Read);
            if (!metadata.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(metadata.Result);
            }

            OperationResult policy = ValidateLobbyMetadata(Read);
            if (!policy.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(policy);
            }

            SteamRoomDescriptor descriptor = metadata.Value;
            CSteamID lobbyOwner = _lobbyApi.GetLobbyOwner(lobby);
            if (!lobbyOwner.IsValid() || lobbyOwner.m_SteamID.ToString() != descriptor.HostId.Value)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.HostLeft,
                    "multiplayer.steam.host_identity_mismatch");
            }

            RoomSnapshot previous = _currentLobby == lobby && _currentRoom?.SessionId == descriptor.SessionId
                ? _currentRoom : null;
            var live = new Dictionary<ulong, PlatformUser>();
            int count = _lobbyApi.GetNumLobbyMembers(lobby);
            for (int i = 0; i < count; i++)
            {
                CSteamID member = _lobbyApi.GetLobbyMemberByIndex(lobby, i);
                if (!member.IsValid() || live.ContainsKey(member.m_SteamID))
                {
                    return OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.InvalidState, "multiplayer.steam.invalid_member_list");
                }

                var id = new PlatformUserId(member.m_SteamID.ToString(CultureInfo.InvariantCulture));
                live.Add(member.m_SteamID, new PlatformUser(id, _lobbyApi.GetPersonaName(member)));
            }

            List<RoomMember> members = ProjectSeats(live, lobbyOwner.m_SteamID, previous, descriptor.IsJoinable);
            RoomSnapshot snapshot = new RoomSnapshot(
                new RoomId(lobby.m_SteamID.ToString(CultureInfo.InvariantCulture)),
                descriptor.HostId,
                members,
                _lobbyApi.GetLobbyMemberLimit(lobby),
                descriptor.Visibility,
                descriptor.IsJoinable,
                descriptor.ProductId,
                descriptor.ProtocolVersion,
                descriptor.GameProtocolVersion,
                descriptor.ContentRevision,
                descriptor.BuildVersion,
                descriptor.GameRoomId,
                descriptor.SessionId,
                descriptor.SessionGeneration,
                descriptor.Phase,
                descriptor.HasStarted,
                descriptor.HostId.Value,
                descriptor.PasswordAccess);
            return OperationResult<RoomSnapshot>.Success(snapshot);
        }

        private static List<RoomMember> ProjectSeats(
            Dictionary<ulong, PlatformUser> live, ulong hostId, RoomSnapshot previous, bool joinable)
        {
            if (!joinable && previous != null)
            {
                // Every locked update projects live presence onto the last admitted seats.
                // A lobby callback may remove a member, but cannot give that seat to a newcomer.
                var frozen = new List<RoomMember>(previous.Members.Count);
                foreach (RoomMember member in previous.Members)
                {
                    frozen.Add(live.TryGetValue(ParseUserId(member.User.Id), out PlatformUser present)
                        ? new RoomMember(present, member.ConnectionPhase, member.IsHost, member.SeatIndex)
                        : member.WithConnectionPhase(MemberConnectionPhase.Disconnected));
                }

                return frozen;
            }

            var ordered = new List<ulong>(live.Keys);
            ordered.Sort();
            if (ordered.Remove(hostId))
            {
                ordered.Insert(0, hostId);
            }

            var seats = new List<RoomMember>(ordered.Count);
            foreach (ulong id in ordered)
            {
                PlatformUser user = live[id];
                MemberConnectionPhase phase = MemberConnectionPhase.LobbyOnly;
                if (previous != null)
                {
                    foreach (RoomMember member in previous.Members)
                    {
                        if (member.User.Id == user.Id)
                        {
                            phase = member.ConnectionPhase;
                            break;
                        }
                    }
                }

                seats.Add(new RoomMember(user, phase, id == hostId, seats.Count));
            }

            return seats;
        }

        private static bool HasSameSeats(IReadOnlyList<RoomMember> admitted, IReadOnlyList<RoomMember> proposed)
        {
            if (admitted.Count != proposed.Count)
            {
                return false;
            }

            for (int i = 0; i < admitted.Count; i++)
            {
                if (admitted[i].SeatIndex != proposed[i].SeatIndex || admitted[i].User.Id != proposed[i].User.Id ||
                    admitted[i].IsHost != proposed[i].IsHost)
                {
                    return false;
                }
            }

            return true;
        }

        private void OnJoinRequested(JoinRequest request)
        {
            Action<JoinRequest> handler = JoinRequested;
            if (handler != null)
            {
                handler(request);
            }
        }

        private OperationResult EnsureAvailable()
        {
            if (!_runtime.IsAvailable)
            {
                OperationResult initialized = _runtime.EnsureInitialized();
                if (!initialized.Succeeded)
                {
                    return initialized;
                }
            }

            return OperationResult.Success();
        }

        private bool HasPendingOperation()
        {
            return _searchOperation != null || _createOperation != null || _joinOperation != null ||
                   _refreshOperation != null;
        }

        /// <summary>Optional game-owned admission fields. Called before the platform join and when a snapshot is read.</summary>
        protected virtual OperationResult ValidateLobbyMetadata(Func<string, string> readValue) =>
            OperationResult.Success();

        /// <summary>Read cached lobby fields on the same platform API used for browsing and invitations.</summary>
        protected OperationResult<T> ReadLobbyMetadata<T>(RoomId roomId, Func<Func<string, string>, OperationResult<T>> read)
        {
            ThrowIfDisposed();
            if (!TryParseLobby(roomId, out CSteamID lobby))
            {
                return OperationResult<T>.Failure(
                    MultiplayerErrorCode.InvalidArgument, "multiplayer.steam.room_id_invalid", roomId.Value);
            }

            OperationResult available = EnsureAvailable();
            return available.Succeeded
                ? read(key => _lobbyApi.GetLobbyData(lobby, key))
                : OperationResult<T>.FromFailure(available);
        }

        private static bool TryParseLobby(RoomId roomId, out CSteamID lobby)
        {
            lobby = CSteamID.Nil;
            if (roomId.IsEmpty || !ulong.TryParse(roomId.Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out ulong value))
            {
                return false;
            }

            lobby = new CSteamID(value);
            return lobby.IsValid();
        }

        private string Key(string suffix)
        {
            return _metadataPrefix + suffix;
        }

        private void Raise(RoomEventType type, RoomSnapshot snapshot, PlatformUserId memberId)
        {
            Action<PlatformRoomEvent> handler = RoomEvent;
            if (handler != null && snapshot != null)
            {
                handler(new PlatformRoomEvent(
                    type,
                    snapshot.Id,
                    snapshot.SessionGeneration,
                    snapshot,
                    memberId));
            }
        }

        private OperationResult<RoomSnapshot> CancelledRoom()
        {
            return OperationResult<RoomSnapshot>.Failure(
                MultiplayerErrorCode.Cancelled,
                "multiplayer.error.cancelled");
        }

        private static ELobbyType ToLobbyType(RoomVisibility visibility)
        {
            if (visibility == RoomVisibility.Public)
            {
                return ELobbyType.k_ELobbyTypePublic;
            }

            return visibility == RoomVisibility.FriendsOnly
                ? ELobbyType.k_ELobbyTypeFriendsOnly
                : ELobbyType.k_ELobbyTypePrivate;
        }

        private static string ToMetadataState(SessionPhase phase)
        {
            if (phase == SessionPhase.Connecting || phase == SessionPhase.Synchronizing)
            {
                return "connecting";
            }

            if (phase == SessionPhase.Ready)
            {
                return "ready";
            }

            if (phase == SessionPhase.Starting)
            {
                return "starting";
            }

            if (phase == SessionPhase.InGame)
            {
                return "ingame";
            }

            return phase == SessionPhase.Recovery || phase == SessionPhase.Failed
                ? "closed"
                : "waiting";
        }

        private static ulong ParseUserId(PlatformUserId userId)
        {
            ulong value;
            return ulong.TryParse(userId.Value, out value) ? value : 0;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SteamRoomService));
            }
        }
    }
}
#endif
