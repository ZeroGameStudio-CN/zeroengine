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
        IRoomCodeDirectory,
        ILobbyReadinessService
    {
        private readonly ISteamRuntime _runtime;
        private readonly string _metadataPrefix;
        private readonly ISteamLobbyApi _lobbyApi;
        private readonly IOperationTimer _operationTimer;
        private readonly SteamLobbyOperationTimeouts _timeouts;
        private readonly string _readinessKey;
        private readonly SteamInviteRouter _inviteRouter;
        private readonly ISteamPingApi _pingApi;
        private readonly SteamPingLocationEstimator _latencyEstimator;
        private readonly bool _ownsLatencyEstimator;
        private readonly BuildMatchPolicy _buildMatchPolicy;
        private readonly bool _publishRoomCodeOnCreate;
        private readonly Func<string> _roomCodeGenerator;

        private OperationClaim<RoomSnapshot> _createOperation;
        private JoinOperation _joinOperation;
        private RefreshOperation _refreshOperation;
        private RoomSnapshot _currentRoom;
        private CSteamID _currentLobby = CSteamID.Nil;
        private (CSteamID Lobby, SessionId Session, PlatformUserId Member, bool Ready)? _acceptedLocalReadiness;
        private bool _needsPingLocationRepublish;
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
            : this(runtime, metadataPrefix, lobbyApi, operationTimer, timeouts, null, BuildMatchPolicy.Exact, false, null, null)
        {
        }

        public SteamRoomService(
            ISteamRuntime runtime,
            string metadataPrefix,
            ISteamLobbyApi lobbyApi,
            IOperationTimer operationTimer,
            SteamLobbyOperationTimeouts? timeouts,
            ISteamPingApi pingApi,
            BuildMatchPolicy buildMatchPolicy = BuildMatchPolicy.Exact,
            bool publishRoomCodeOnCreate = false,
            Func<string> roomCodeGenerator = null,
            SteamPingLocationEstimator latencyEstimator = null)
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
            _pingApi = pingApi;
            _buildMatchPolicy = buildMatchPolicy;
            _publishRoomCodeOnCreate = publishRoomCodeOnCreate;
            _roomCodeGenerator = roomCodeGenerator ?? (() => RoomCodeUtility.Generate(RoomCodeUtility.DefaultLength));
            if (latencyEstimator != null)
            {
                _latencyEstimator = latencyEstimator;
                _ownsLatencyEstimator = false;
            }
            else if (_pingApi != null)
            {
                _latencyEstimator = new SteamPingLocationEstimator(_runtime, _pingApi);
                _ownsLatencyEstimator = true;
            }

            if (_pingApi != null)
            {
                _pingApi.RelayNetworkReadinessChanged += OnRelayNetworkReadinessChanged;
            }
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
                if (snapshot.ErrorCode == MultiplayerErrorCode.RoomDisbanded && _currentRoom != null)
                {
                    ApplyDisbandedRoomAndRaiseClosed(_currentLobby, _currentRoom, _currentRoom.HostId);
                }
                else if (snapshot.ErrorCode == MultiplayerErrorCode.HostLeft && _currentRoom != null)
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

        public Task<OperationResult<RoomSnapshot>> CreateAsync(
            RoomCreateOptions options,
            CancellationToken cancellationToken)
        {
            string roomCode = _publishRoomCodeOnCreate ? _roomCodeGenerator() : string.Empty;
            return CreateAsync(options, roomCode, cancellationToken);
        }

        public async Task<OperationResult<RoomSnapshot>> CreateAsync(
            RoomCreateOptions options,
            string roomCode,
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

            string initialPingLocation = string.Empty;
            bool pendingPingLocation = false;
            if (_pingApi != null)
            {
                _pingApi.InitRelayNetworkAccess();
                if (_pingApi.IsRelayNetworkReady() &&
                    _pingApi.TryGetLocalPingLocationString(out string rawPingLocation))
                {
                    if (SteamRoomMetadata.TrySanitizePingLocation(rawPingLocation, out string safePingLocation))
                    {
                        initialPingLocation = safePingLocation;
                    }
                }
                else
                {
                    pendingPingLocation = true;
                }
            }

            OperationResult<IReadOnlyDictionary<string, string>> metadata = SteamRoomMetadata.TryCreate(
                _metadataPrefix,
                options,
                new SessionId(Guid.NewGuid().ToString("N")),
                1,
                LocalUser.Id,
                roomCode,
                initialPingLocation);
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
                OperationResult<RoomSnapshot> result = await RunLobbyOperationAsync(claim, () =>
                {
                    _lobbyApi.CreateLobby(ToLobbyType(options.Visibility), options.MaxMembers,
                        (callback, ioFailure) => OnLobbyCreated(claim, metadata.Value, callback, ioFailure));
                    return null;
                }, _timeouts.Create, "create", cancellationToken);
                if (result.Succeeded)
                {
                    _needsPingLocationRepublish = pendingPingLocation;
                    if (_needsPingLocationRepublish && _pingApi != null && _pingApi.IsRelayNetworkReady())
                    {
                        TryRepublishLocalPingLocation();
                    }
                }

                return result;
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
                    string codeKey = Key(SteamRoomMetadata.RoomCodeKeySuffix);
                    string existingCode = _lobbyApi.GetLobbyData(_currentLobby, codeKey);
                    if (!string.IsNullOrEmpty(existingCode) || (previous != null && !string.IsNullOrEmpty(previous.RoomCode)))
                    {
                        closed = TryCloseStage(() => _lobbyApi.SetLobbyData(_currentLobby, codeKey, string.Empty), "clear_room_code");
                        if (!closed.Succeeded)
                            return Task.FromResult(closed);
                    }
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

            if ((!_currentRoom.IsJoinable || !room.IsJoinable) &&
                !room.IsClosed &&
                !IsSubsetOfAdmittedSeats(_currentRoom.Members, room.Members))
            {
                return OperationResult.Failure(MultiplayerErrorCode.SeatClaimed, "multiplayer.steam.admission_roster_changed");
            }

            string state = room.IsClosed ? "closed" : ToMetadataState(room.Phase);
            bool effectiveJoinable = !room.IsClosed && room.IsJoinable;
            bool generationWritten = _lobbyApi.SetLobbyData(
                _currentLobby,
                Key("generation"),
                room.SessionGeneration.ToString(CultureInfo.InvariantCulture));
            bool stateWritten = _lobbyApi.SetLobbyData(_currentLobby, Key("state"), state);
            bool joinableWritten = _lobbyApi.SetLobbyData(
                _currentLobby,
                Key("joinable"),
                effectiveJoinable ? "1" : "0");

            bool extraMetadataWritten = true;
            if (room.IsClosed)
            {
                string closeReasonValue = SteamRoomMetadata.CloseReasonToString(room.ClosedReason);
                if (!string.IsNullOrEmpty(closeReasonValue))
                {
                    extraMetadataWritten &= _lobbyApi.SetLobbyData(
                        _currentLobby,
                        Key(SteamRoomMetadata.CloseReasonKeySuffix),
                        closeReasonValue);
                }

                string existingCode = _lobbyApi.GetLobbyData(_currentLobby, Key(SteamRoomMetadata.RoomCodeKeySuffix));
                if (!string.IsNullOrEmpty(existingCode) || !string.IsNullOrEmpty(_currentRoom.RoomCode))
                {
                    extraMetadataWritten &= _lobbyApi.SetLobbyData(
                        _currentLobby,
                        Key(SteamRoomMetadata.RoomCodeKeySuffix),
                        string.Empty);
                }

                _needsPingLocationRepublish = false;
            }
            else if (!string.Equals(room.RoomCode, _currentRoom.RoomCode, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(room.RoomCode))
                {
                    extraMetadataWritten &= _lobbyApi.SetLobbyData(
                        _currentLobby,
                        Key(SteamRoomMetadata.RoomCodeKeySuffix),
                        string.Empty);
                }
                else if (RoomCodeUtility.TryNormalize(room.RoomCode, out string normalizedCode))
                {
                    extraMetadataWritten &= _lobbyApi.SetLobbyData(
                        _currentLobby,
                        Key(SteamRoomMetadata.RoomCodeKeySuffix),
                        normalizedCode);
                }
            }

            PublishHostSeatsIfChanged(_currentLobby, room);
            bool lobbyUpdated = _lobbyApi.SetLobbyJoinable(_currentLobby, effectiveJoinable);
            if (!generationWritten || !stateWritten || !joinableWritten || !extraMetadataWritten || !lobbyUpdated)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.steam.state_update_failed");
            }

            _currentRoom = room;
            return OperationResult.Success();
        }

        /// <summary>
        /// Explicitly disbands the hosted Steam lobby: writes <c>state="closed"</c>, <c>joinable="0"</c>,
        /// <c>close_reason_v1="disbanded"</c>, clears <c>code_v1</c>, and bumps <c>SessionGeneration</c>
        /// so 0.17 clients converge to <c>HostLeft</c> while 0.18 clients detect <c>RoomDisbanded</c>.
        /// </summary>
        public Task<OperationResult> DisbandRoomAsync(string reasonKey, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return Task.FromResult(available);
            }

            if (!_currentLobby.IsValid() || _currentRoom == null || !_currentRoom.IsHost(LocalUser.Id))
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.steam.state_update_requires_host"));
            }

            RoomSnapshot disbanded = _currentRoom.WithClosed(
                RoomClosedReason.HostDisbanded,
                _currentRoom.SessionGeneration + 1,
                clearRoomCode: true);
            OperationResult published = PublishRoomState(disbanded);
            if (!published.Succeeded)
            {
                return Task.FromResult(published);
            }

            Raise(RoomEventType.Closed, disbanded, default(PlatformUserId));
            return Task.FromResult(OperationResult.Success());
        }

        /// <summary>
        /// Re-publishes the host's local SDR ping location (<c>&lt;prefix&gt;ploc_v1</c>) once relay
        /// network access reaches Current. Oversized (&gt;255 char) or missing locations are skipped safely.
        /// </summary>
        public bool TryRepublishLocalPingLocation()
        {
            if (_disposed || _pingApi == null || !IsAvailable ||
                !_currentLobby.IsValid() || _currentRoom == null ||
                _currentRoom.IsClosed || !_currentRoom.IsHost(LocalUser.Id))
            {
                return false;
            }

            if (_lobbyApi.GetLobbyOwner(_currentLobby).m_SteamID != ParseUserId(LocalUser.Id))
            {
                return false;
            }

            if (!_pingApi.IsRelayNetworkReady() ||
                !_pingApi.TryGetLocalPingLocationString(out string rawPingLocation) ||
                !SteamRoomMetadata.TrySanitizePingLocation(rawPingLocation, out string safePingLocation))
            {
                return false;
            }

            try
            {
                string key = Key(SteamRoomMetadata.PingLocationKeySuffix);
                string existing = _lobbyApi.GetLobbyData(_currentLobby, key) ?? string.Empty;
                if (string.Equals(existing, safePingLocation, StringComparison.Ordinal))
                {
                    _needsPingLocationRepublish = false;
                    return true;
                }

                if (_lobbyApi.SetLobbyData(_currentLobby, key, safePingLocation))
                {
                    _needsPingLocationRepublish = false;
                    return true;
                }
            }
            catch (Exception)
            {
                // Best-effort metadata publish.
            }

            return false;
        }

        private void OnRelayNetworkReadinessChanged(bool ready)
        {
            if (!ready || _disposed)
            {
                return;
            }

            if (_needsPingLocationRepublish)
            {
                TryRepublishLocalPingLocation();
            }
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
            _codeSearchOperation?.TryRetire(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
            _createOperation?.TryRetire(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
            _joinOperation?.Claim.TryRetire(MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
            CompleteRefresh(_refreshOperation, CancelledRoom());
            _createOperation = null;
            _joinOperation = null;
            ClearCurrentLobby();
            if (_pingApi != null)
            {
                _pingApi.RelayNetworkReadinessChanged -= OnRelayNetworkReadinessChanged;
            }

            if (_ownsLatencyEstimator && _latencyEstimator != null)
            {
                _latencyEstimator.Dispose();
            }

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
            _needsPingLocationRepublish = false;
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
