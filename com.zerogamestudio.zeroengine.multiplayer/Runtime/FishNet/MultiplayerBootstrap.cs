#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using FishNet.Managing;
using FishNet.Transporting;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.FishNet
{
    public sealed class MultiplayerBootstrap : MonoBehaviour
    {
        [SerializeField] private MultiplayerSessionConfig sessionConfig;
        [SerializeField] private FishNetConnectionDriver connectionDriver;

        private IPlatformRoomService _roomService;
        private IMultiplayerGameAdapter _gameAdapter;
        private bool _disposing;

        public MultiplayerSessionCoordinator Coordinator { get; private set; }
        public MultiplayerSessionConfig SessionConfig => sessionConfig;
        public FishNetConnectionDriver ConnectionDriver => connectionDriver;
        public HostKickedPeerGuard KickedPeerGuard { get; private set; }

        public void Configure(
            MultiplayerSessionConfig config,
            IPlatformRoomService roomService,
            FishNetConnectionDriver driver,
            IMultiplayerGameAdapter gameAdapter)
        {
            Configure(config, roomService, driver, gameAdapter, null, null);
        }

        public void Configure(
            MultiplayerSessionConfig config,
            IPlatformRoomService roomService,
            FishNetConnectionDriver driver,
            IMultiplayerGameAdapter gameAdapter,
            HostKickedPeerGuard kickedPeerGuard,
            IRemoteConnectionAuthorizer additionalAuthorizer = null)
        {
            if (Coordinator != null)
            {
                throw new InvalidOperationException("MultiplayerBootstrap is already configured.");
            }

            sessionConfig = config ?? throw new ArgumentNullException(nameof(config));
            _roomService = roomService ?? throw new ArgumentNullException(nameof(roomService));
            connectionDriver = driver ?? throw new ArgumentNullException(nameof(driver));
            _gameAdapter = gameAdapter ?? throw new ArgumentNullException(nameof(gameAdapter));
            KickedPeerGuard = kickedPeerGuard ?? new HostKickedPeerGuard();

            IRemoteConnectionAuthorizer platformAuthorizer = _roomService as IRemoteConnectionAuthorizer;
            var composite = new CompositeRemoteConnectionAuthorizer(
                KickedPeerGuard,
                platformAuthorizer,
                additionalAuthorizer);
            connectionDriver.ConfigureAuthorizer(composite);

            NetworkManager manager = connectionDriver.NetworkManager ?? connectionDriver.GetComponentInParent<NetworkManager>();
            if (manager != null && manager.ServerManager != null &&
                manager.ServerManager.GetAuthenticator() is ProtocolHandshakeAuthenticator handshakeAuth)
            {
                FishNetIdentityBridge identityBridge = connectionDriver.IdentityBridge ?? connectionDriver.GetComponentInParent<FishNetIdentityBridge>();
                Func<global::FishNet.Connection.NetworkConnection, OperationResult<PlatformUserId>> resolver = null;
                if (identityBridge != null)
                {
                    FishNetConnectionDriver capturedDriver = connectionDriver;
                    NetworkManager capturedManager = manager;
                    resolver = conn =>
                    {
                        Transport activeTransport = capturedDriver != null ? capturedDriver.ActiveTransport : null;
                        if (activeTransport == null && capturedManager != null && capturedManager.TransportManager != null)
                        {
                            activeTransport = capturedManager.TransportManager.Transport;
                        }

                        return activeTransport != null
                            ? identityBridge.ResolveRemoteUser(conn, activeTransport)
                            : OperationResult<PlatformUserId>.Failure(
                                MultiplayerErrorCode.IdentityRejected,
                                "multiplayer.fishnet.identity_context_invalid");
                    };
                }

                handshakeAuth.ConfigureKickedPeerGuard(KickedPeerGuard, resolver);
                connectionDriver.AttachHandshakeAuthenticator(handshakeAuth);
            }

            Coordinator = new MultiplayerSessionCoordinator(
                sessionConfig,
                _roomService,
                connectionDriver,
                _gameAdapter);
            Coordinator.Changed += HandleCoordinatorChanged;
            HandleCoordinatorChanged();
        }

        /// <summary>
        /// Synchronizes <see cref="HostKickedPeerGuard"/> session lifecycle with coordinator transitions:
        /// begins session for new ListenHost/DedicatedServer sessions without wiping same-session blocklists,
        /// marks disbanded rooms, and clears on Idle/Uninitialized/Disposed or Client role.
        /// </summary>
        public static void SyncKickedPeerGuard(
            HostKickedPeerGuard guard,
            SessionPhase phase,
            AuthorityRole authorityRole,
            RoomSnapshot room,
            SessionEndReason? terminalEndReason)
        {
            if (guard == null)
            {
                return;
            }

            if (phase == SessionPhase.Offline ||
                phase == SessionPhase.Initializing ||
                phase == SessionPhase.Idle)
            {
                if (!guard.ActiveSessionId.IsEmpty || guard.IsSessionDisbanded)
                {
                    guard.ClearSession();
                }

                return;
            }

            if (terminalEndReason == SessionEndReason.RoomDisbanded ||
                (room != null && room.ClosedReason == RoomClosedReason.HostDisbanded))
            {
                SessionId disbandSession = room != null && !room.SessionId.IsEmpty
                    ? room.SessionId
                    : guard.ActiveSessionId;
                if (!disbandSession.IsEmpty)
                {
                    if (guard.ActiveSessionId.IsEmpty)
                    {
                        guard.BeginSession(disbandSession, room != null ? room.HostId : default(PlatformUserId));
                    }

                    guard.MarkSessionDisbanded(disbandSession);
                }

                return;
            }

            if (room == null)
            {
                if (!guard.ActiveSessionId.IsEmpty || guard.IsSessionDisbanded)
                {
                    guard.ClearSession();
                }

                return;
            }

            if ((authorityRole == AuthorityRole.ListenHost || authorityRole == AuthorityRole.DedicatedServer) &&
                !room.SessionId.IsEmpty)
            {
                if (guard.ActiveSessionId != room.SessionId)
                {
                    guard.BeginSession(room.SessionId, room.HostId);
                }

                return;
            }

            if (authorityRole == AuthorityRole.Client &&
                (!guard.ActiveSessionId.IsEmpty || guard.IsSessionDisbanded))
            {
                guard.ClearSession();
            }
        }

        private void HandleCoordinatorChanged()
        {
            if (Coordinator == null || KickedPeerGuard == null)
            {
                return;
            }

            SyncKickedPeerGuard(
                KickedPeerGuard,
                Coordinator.Phase,
                Coordinator.AuthorityRole,
                Coordinator.CurrentRoom,
                Coordinator.TerminalEndReason);
        }

        public Task<OperationResult> InitializeAsync(CancellationToken cancellationToken)
        {
            if (Coordinator == null)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.bootstrap.not_configured"));
            }

            return Coordinator.InitializeAsync(cancellationToken);
        }

        private async void OnDestroy()
        {
            if (_disposing || Coordinator == null)
            {
                return;
            }

            _disposing = true;
            Coordinator.Changed -= HandleCoordinatorChanged;
            try
            {
                await Coordinator.DisposeAsync();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
            }
            finally
            {
                KickedPeerGuard?.ClearSession();
                Coordinator = null;
            }
        }
    }
}
#endif
