using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public sealed partial class MultiplayerSessionCoordinator : IAsyncDisposable
    {
        private readonly IMultiplayerSessionSettings _config;
        private readonly IPlatformRoomService _platform;
        private readonly INetworkConnectionDriver _driver;
        private readonly IMultiplayerGameAdapter _game;
        private readonly MultiplayerSessionStateMachine _stateMachine;
        private readonly OperationGenerationGate _operationGeneration = new OperationGenerationGate();
        private readonly InviteRouter _inviteRouter = new InviteRouter();
        private readonly SemaphoreSlim _operationLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<PlatformUserId, CancellationTokenSource> _peerReconnectExpiry =
            new Dictionary<PlatformUserId, CancellationTokenSource>();
        private readonly Dictionary<PlatformUserId, CancellationTokenSource> _peerRestoreCancellations =
            new Dictionary<PlatformUserId, CancellationTokenSource>();
        private readonly object _pendingPeerConnectionLock = new object();
        private readonly object _roomSnapshotLock = new object();
        private readonly HashSet<PlatformUserId> _pendingPeerConnections =
            new HashSet<PlatformUserId>();
        private readonly HashSet<PlatformUserId> _activePeerRestores =
            new HashSet<PlatformUserId>();
        private readonly HashSet<PlatformUserId> _revokedPeers =
            new HashSet<PlatformUserId>();
        private const int MaxConcurrentPeerRestores = 8;

        private RoomSnapshot _room;
        private OperationResult _lastResult = OperationResult.Success();
        private RetryOperationKind _retryOperation;
        private RoomId _retryRoomId;
        private RoomCreatePolicy _retryCreatePolicy;
        private bool _operationInProgress;
        private bool _intentionalLeave;
        private bool _cleanupIncomplete;
        private bool _disposed;
        private bool _isDedicatedServer;
        private bool _sessionEndedNotified;
        private SessionEndReason? _terminalEndReason;
        private OperationResult _terminalError;
        private Func<PlatformUserId, int, bool> _peerOccupancyValidator;
        private TimeSpan _reconnectRemaining;
        private int _reconnectAttempt;
        private CancellationTokenSource _activeReconnectCancellation;
        private bool _peerConnectionPumpRunning;

        public MultiplayerSessionCoordinator(
            IMultiplayerSessionSettings config,
            IPlatformRoomService platform,
            INetworkConnectionDriver driver,
            IMultiplayerGameAdapter game)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _platform = platform ?? throw new ArgumentNullException(nameof(platform));
            _driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _game = game ?? throw new ArgumentNullException(nameof(game));
            _stateMachine = new MultiplayerSessionStateMachine();
            _stateMachine.PhaseChanged += OnPhaseChanged;
            _platform.RoomEvent += OnRoomEvent;
            _platform.JoinRequested += OnJoinRequested;
            _driver.ConnectionEvent += OnConnectionEvent;
        }

        public SessionPhase Phase => _stateMachine.Phase;
        public RoomSnapshot CurrentRoom => _room;
        public int OperationGeneration => _operationGeneration.Current;
        public bool HasPendingInvite => _inviteRouter.HasPending;
        public SessionEndReason? TerminalEndReason => _terminalEndReason;
        public bool IsDedicatedServer => _isDedicatedServer;
        public AuthorityRole AuthorityRole =>
            _isDedicatedServer
                ? AuthorityRole.DedicatedServer
                : (_room != null && _room.IsHost(_platform.LocalUser.Id)
                    ? AuthorityRole.ListenHost
                    : (_room != null ? AuthorityRole.Client : AuthorityRole.None));

        public void SetPeerOccupancyValidator(Func<PlatformUserId, int, bool> validator)
        {
            _peerOccupancyValidator = validator;
        }

        public event Action Changed;
        public event Action<JoinRequest, InviteRouteAction> JoinRequestRouted;

        public MultiplayerSessionSnapshot GetSnapshot()
        {
            return new MultiplayerSessionSnapshot(
                Phase,
                _room,
                _platform.LocalUser,
                _driver.IsServer,
                _operationInProgress,
                _retryOperation,
                _lastResult,
                _reconnectRemaining,
                _reconnectAttempt);
        }

        public Task<OperationResult> InitializeAsync(CancellationToken cancellationToken)
        {
            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return Task.FromResult(busy);
            }

            try
            {
                return Task.FromResult(InitializeCore(cancellationToken));
            }
            finally
            {
                EndOperation();
            }
        }

        public Task<OperationResult<RoomSnapshot>> CreateRoomAsync(CancellationToken cancellationToken)
        {
            return CreateRoomAsync(default, cancellationToken);
        }

        public async Task<OperationResult<RoomSnapshot>> CreateRoomAsync(
            RoomCreatePolicy policy,
            CancellationToken cancellationToken)
        {
            if (_cleanupIncomplete)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.cleanup_required");
            }

            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return OperationResult<RoomSnapshot>.FromFailure(busy);
            }

            try
            {
                int generation = _operationGeneration.Begin();
                ResetSessionLifecycleState(isDedicatedServer: false);

                OperationResult transition = Transition(SessionPhase.CreatingRoom);
                if (!transition.Succeeded)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(SetLastResult(transition));
                }

                _room = null;
                _retryOperation = RetryOperationKind.CreateRoom;
                _retryRoomId = default(RoomId);
                _retryCreatePolicy = policy;
                CompatibilityDescriptor compatibility;
                try
                {
                    compatibility = _game.GetCompatibility();
                }
                catch (Exception exception)
                {
                    return FailRoomOperation(OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.error.compatibility_provider_failed",
                        exception.GetType().Name));
                }

                OperationResult descriptor = CompatibilityValidator.ValidateDescriptor(
                    compatibility,
                    _config.ProtocolVersion);
                if (!descriptor.Succeeded)
                {
                    return FailRoomOperation(descriptor);
                }

                RoomCreateOptions options = new RoomCreateOptions(
                    _config.DefaultVisibility,
                    _config.MaxPlayers,
                    _config.AllowJoinInProgress,
                    _config.ProtocolVersion,
                    compatibility,
                    policy);

                OperationResult<RoomSnapshot> create = await RunWithTimeout(
                    token => _platform.CreateAsync(options, token),
                    _config.CreateTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.error.create_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!create.Succeeded)
                {
                    return FailRoomOperation(create.Result);
                }

                if (create.Value == null)
                {
                    return await FailAfterCleanupAsync(OperationResult.Failure(
                        MultiplayerErrorCode.CreateFailed,
                        "multiplayer.error.create_returned_no_room"));
                }

                _room = create.Value;
                OperationResult prepare = await RunWithTimeout(
                    token => _game.PrepareSessionAsync(
                        new MultiplayerSessionContext(_room, _platform.LocalUser, true),
                        token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.host_prepare_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!prepare.Succeeded)
                {
                    return await FailAfterCleanupAsync(prepare);
                }

                transition = Transition(SessionPhase.Connecting);
                if (!transition.Succeeded)
                {
                    return await FailAfterCleanupAsync(transition);
                }

                HostConnectionOptions hostOptions = new HostConnectionOptions(_room.Id, _room.SessionId, _room.SessionGeneration, _room.ConnectionAddress);
                OperationResult start = await RunWithTimeout(
                    token => _driver.StartHostAsync(hostOptions, token),
                    _config.ConnectionTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.TransportFailed,
                    "multiplayer.error.host_start_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!start.Succeeded)
                {
                    return await FailAfterCleanupAsync(start);
                }

                transition = Transition(SessionPhase.Synchronizing);
                if (!transition.Succeeded)
                {
                    return await FailAfterCleanupAsync(transition);
                }

                OperationResult synchronize = await RunWithTimeout(
                    token => _game.SynchronizeLocalAsync(
                        new MultiplayerSessionContext(_room, _platform.LocalUser, true),
                        token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.host_sync_failed");
                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!synchronize.Succeeded)
                {
                    return await FailAfterCleanupAsync(synchronize);
                }

                _room = _room
                    .WithMemberPhase(_platform.LocalUser.Id, MemberConnectionPhase.Ready)
                    .WithSession(_room.SessionGeneration, SessionPhase.InRoom, false, true);
                OperationResult publish = PublishCurrentRoomState();
                if (!publish.Succeeded)
                {
                    return await FailAfterCleanupAsync(publish);
                }

                transition = Transition(SessionPhase.InRoom);
                if (!transition.Succeeded)
                {
                    return await FailAfterCleanupAsync(transition);
                }

                _retryOperation = RetryOperationKind.None;
                SetLastResult(OperationResult.Success());
                return OperationResult<RoomSnapshot>.Success(_room);
            }
            finally
            {
                EndOperation();
            }
        }

        public Task<OperationResult<RoomSnapshot>> StartDedicatedServerAsync(CancellationToken cancellationToken)
        {
            return StartDedicatedServerAsync(default, cancellationToken);
        }

        public async Task<OperationResult<RoomSnapshot>> StartDedicatedServerAsync(
            RoomCreatePolicy policy,
            CancellationToken cancellationToken,
            string bindAddress = "0.0.0.0",
            ushort port = 0)
        {
            if (_cleanupIncomplete)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.cleanup_required");
            }

            IDedicatedServerConnectionDriver dedicatedDriver = _driver as IDedicatedServerConnectionDriver;
            if (dedicatedDriver == null)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.error.dedicated_driver_unavailable");
            }

            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return OperationResult<RoomSnapshot>.FromFailure(busy);
            }

            try
            {
                int generation = _operationGeneration.Begin();
                ResetSessionLifecycleState(isDedicatedServer: true);

                OperationResult transition = Transition(SessionPhase.CreatingRoom);
                if (!transition.Succeeded)
                {
                    _isDedicatedServer = false;
                    return OperationResult<RoomSnapshot>.FromFailure(SetLastResult(transition));
                }

                _room = null;
                _retryOperation = RetryOperationKind.None;
                _retryRoomId = default(RoomId);
                _retryCreatePolicy = policy;
                CompatibilityDescriptor compatibility;
                try
                {
                    compatibility = _game.GetCompatibility();
                }
                catch (Exception exception)
                {
                    _isDedicatedServer = false;
                    return FailRoomOperation(OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.error.compatibility_provider_failed",
                        exception.GetType().Name));
                }

                OperationResult descriptor = CompatibilityValidator.ValidateDescriptor(
                    compatibility,
                    _config.ProtocolVersion);
                if (!descriptor.Succeeded)
                {
                    _isDedicatedServer = false;
                    return FailRoomOperation(descriptor);
                }

                RoomCreateOptions options = new RoomCreateOptions(
                    _config.DefaultVisibility,
                    _config.MaxPlayers,
                    _config.AllowJoinInProgress,
                    _config.ProtocolVersion,
                    compatibility,
                    policy);

                OperationResult<RoomSnapshot> create = await RunWithTimeout(
                    token => _platform.CreateAsync(options, token),
                    _config.CreateTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.error.create_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!create.Succeeded)
                {
                    _isDedicatedServer = false;
                    return FailRoomOperation(create.Result);
                }

                if (create.Value == null)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(OperationResult.Failure(
                        MultiplayerErrorCode.CreateFailed,
                        "multiplayer.error.create_returned_no_room"));
                }

                _room = create.Value.IsDedicatedServer
                    ? create.Value
                    : create.Value.WithMetadata(create.Value.Metadata.WithTopology(SessionTopology.DedicatedServer));

                var dedicatedContext = new MultiplayerSessionContext(
                    _room,
                    default(PlatformUser),
                    true,
                    AuthorityRole.DedicatedServer);

                OperationResult prepare = await RunWithTimeout(
                    token => _game.PrepareSessionAsync(dedicatedContext, token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.host_prepare_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!prepare.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(prepare);
                }

                transition = Transition(SessionPhase.Connecting);
                if (!transition.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(transition);
                }

                OperationResult start = await RunWithTimeout(
                    token => dedicatedDriver.StartDedicatedServerAsync(
                        new DedicatedServerConnectionOptions(
                            _room.Id,
                            _room.SessionId,
                            _room.SessionGeneration,
                            bindAddress,
                            port,
                            _config.MaxPlayers),
                        token),
                    _config.ConnectionTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.TransportFailed,
                    "multiplayer.error.dedicated_start_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!start.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(start);
                }

                transition = Transition(SessionPhase.Synchronizing);
                if (!transition.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(transition);
                }

                OperationResult synchronize = await RunWithTimeout(
                    token => _game.SynchronizeLocalAsync(dedicatedContext, token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.host_sync_failed");

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!synchronize.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(synchronize);
                }

                SessionPhase targetPhase = MeetsReadyConditions() ? SessionPhase.Ready : SessionPhase.InRoom;
                _room = _room.WithSession(_room.SessionGeneration, targetPhase, false, true);
                OperationResult publish = PublishCurrentRoomState();
                if (!publish.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(publish);
                }

                transition = Transition(targetPhase);
                if (!transition.Succeeded)
                {
                    _isDedicatedServer = false;
                    return await FailAfterCleanupAsync(transition);
                }

                _retryOperation = RetryOperationKind.None;
                SetLastResult(OperationResult.Success());
                return OperationResult<RoomSnapshot>.Success(_room);
            }
            finally
            {
                EndOperation();
            }
        }

        public async Task<OperationResult<RoomSnapshot>> JoinRoomAsync(
            RoomId roomId,
            CancellationToken cancellationToken)
        {
            if (_cleanupIncomplete)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.cleanup_required");
            }

            if (roomId.IsEmpty)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.error.room_id_missing");
            }

            OperationResult busy;
            if (!TryBeginOperation(out busy))
            {
                return OperationResult<RoomSnapshot>.FromFailure(busy);
            }

            try
            {
                int generation = _operationGeneration.Begin();
                ResetSessionLifecycleState(isDedicatedServer: false);

                OperationResult transition = Transition(SessionPhase.JoiningRoom);
                if (!transition.Succeeded)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(SetLastResult(transition));
                }

                _room = null;
                _retryOperation = RetryOperationKind.JoinRoom;
                _retryRoomId = roomId;

                OperationResult<RoomSnapshot> join = await RunWithTimeout(
                    token => _platform.JoinAsync(roomId, token),
                    _config.JoinTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.JoinFailed,
                    "multiplayer.error.join_failed");

                if (_terminalEndReason.HasValue)
                {
                    if (join.Succeeded && join.Value != null)
                    {
                        _room ??= join.Value;
                    }

                    return OperationResult<RoomSnapshot>.FromFailure(_terminalError);
                }

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!join.Succeeded)
                {
                    return FailRoomOperation(join.Result);
                }

                if (join.Value == null)
                {
                    return await FailAfterCleanupAsync(OperationResult.Failure(
                        MultiplayerErrorCode.JoinFailed,
                        "multiplayer.error.join_returned_no_room"));
                }

                _room = join.Value;
                if (_room.IsClosed)
                {
                    MultiplayerErrorCode closedCode =
                        _room.ClosedReason == RoomClosedReason.HostDisbanded ||
                        _room.ClosedReason == RoomClosedReason.AdminClosed
                            ? MultiplayerErrorCode.RoomDisbanded
                            : MultiplayerErrorCode.HostLeft;
                    return await FailAfterCleanupAsync(OperationResult.Failure(
                        closedCode,
                        closedCode == MultiplayerErrorCode.RoomDisbanded
                            ? "multiplayer.error.room_disbanded"
                            : "multiplayer.error.host_left"));
                }

                if (!_room.IsJoinable)
                {
                    return await FailAfterCleanupAsync(OperationResult.Failure(
                        _room.HasStarted || _room.Phase == SessionPhase.Starting ||
                        _room.Phase == SessionPhase.InGame
                            ? MultiplayerErrorCode.RoomStarted
                            : MultiplayerErrorCode.JoinFailed,
                        "multiplayer.error.room_not_joinable"));
                }

                CompatibilityDescriptor localCompatibility;
                try
                {
                    localCompatibility = _game.GetCompatibility(_room.GameRoomId);
                }
                catch (Exception exception)
                {
                    return await FailAfterCleanupAsync(OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.error.compatibility_provider_failed",
                        exception.GetType().Name));
                }

                OperationResult compatibility = CompatibilityValidator.Validate(
                    _room,
                    localCompatibility,
                    _config.ProtocolVersion,
                    _config.BuildMatchPolicy);
                if (!compatibility.Succeeded)
                {
                    return await FailAfterCleanupAsync(compatibility);
                }

                OperationResult prepare = await RunWithTimeout(
                    token => _game.PrepareSessionAsync(
                        new MultiplayerSessionContext(_room, _platform.LocalUser, false),
                        token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.client_prepare_failed");

                if (_terminalEndReason.HasValue)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(_terminalError);
                }

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!prepare.Succeeded)
                {
                    return await FailAfterCleanupAsync(prepare);
                }

                transition = Transition(SessionPhase.Connecting);
                if (!transition.Succeeded)
                {
                    return await FailAfterCleanupAsync(transition);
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
                    _config.ConnectionTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.TransportFailed,
                    "multiplayer.error.client_start_failed");

                if (_terminalEndReason.HasValue)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(_terminalError);
                }

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!start.Succeeded)
                {
                    if (IsTerminalErrorCode(start.ErrorCode))
                    {
                        _retryOperation = RetryOperationKind.None;
                    }

                    return await FailAfterCleanupAsync(start);
                }

                transition = Transition(SessionPhase.Synchronizing);
                if (!transition.Succeeded)
                {
                    return await FailAfterCleanupAsync(transition);
                }

                OperationResult synchronize = await RunWithTimeout(
                    token => _game.SynchronizeLocalAsync(
                        new MultiplayerSessionContext(_room, _platform.LocalUser, false),
                        token),
                    _config.InitialSyncTimeout,
                    cancellationToken,
                    MultiplayerErrorCode.SynchronizationFailed,
                    "multiplayer.error.client_sync_failed");

                if (_terminalEndReason.HasValue)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(_terminalError);
                }

                if (!IsCurrent(generation))
                {
                    return StaleRoomResult();
                }

                if (!synchronize.Succeeded)
                {
                    return await FailAfterCleanupAsync(synchronize);
                }

                _room = _room.WithMemberPhase(_platform.LocalUser.Id, MemberConnectionPhase.Ready);
                SessionPhase target = _room.HasStarted || _room.Phase == SessionPhase.InGame
                    ? SessionPhase.InGame
                    : SessionPhase.Ready;
                _room = _room.WithSession(
                    _room.SessionGeneration,
                    target,
                    target == SessionPhase.InGame,
                    _room.IsJoinable);
                transition = Transition(target);
                if (!transition.Succeeded)
                {
                    return await FailAfterCleanupAsync(transition);
                }

                _retryOperation = RetryOperationKind.None;
                SetLastResult(OperationResult.Success());
                return OperationResult<RoomSnapshot>.Success(_room);
            }
            finally
            {
                EndOperation();
            }
        }

        public async Task<OperationResult<RoomSnapshot>> AcceptJoinRequestAsync(CancellationToken cancellationToken)
        {
            if (!_inviteRouter.HasPending)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.no_pending_invite");
            }

            bool mustLeave = Phase == SessionPhase.InRoom || Phase == SessionPhase.Ready ||
                             Phase == SessionPhase.InGame || Phase == SessionPhase.Recovery;
            bool canJoin = Phase == SessionPhase.Idle || Phase == SessionPhase.Failed || mustLeave;
            if (!canJoin)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.invite_not_ready");
            }

            JoinRequest request;
            _inviteRouter.TryTakePending(out request);
            NotifyChanged();

            if (mustLeave)
            {
                OperationResult leave = await LeaveAsync(cancellationToken);
                if (!leave.Succeeded)
                {
                    return OperationResult<RoomSnapshot>.FromFailure(leave);
                }
            }

            return await JoinRoomAsync(request.RoomId, cancellationToken);
        }

        public OperationResult DismissJoinRequest()
        {
            if (!_inviteRouter.HasPending)
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.no_pending_invite"));
            }

            _inviteRouter.Clear();
            NotifyChanged();
            return SetLastResult(OperationResult.Success());
        }

        public OperationResult Invite()
        {
            if (_room == null || !_room.IsHost(_platform.LocalUser.Id) ||
                (Phase != SessionPhase.InRoom && Phase != SessionPhase.Ready))
            {
                return SetLastResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.error.invite_not_available"));
            }

            return SetLastResult(_platform.OpenInviteOverlay());
        }
    }
}
