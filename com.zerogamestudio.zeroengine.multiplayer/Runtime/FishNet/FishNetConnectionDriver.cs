#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;
using UnityEngine;

namespace ZeroEngine.Multiplayer.FishNet
{
    public sealed class FishNetConnectionDriver : MonoBehaviour, INetworkConnectionDriver, IDedicatedServerConnectionDriver
    {
        [SerializeField] private NetworkManager networkManager;
        [SerializeField] private Transport transport;
        [SerializeField] private Transport routedTransport;
        [SerializeField] private FishNetIdentityBridge identityBridge;
        [SerializeField] private TransportMode transportMode = TransportMode.LocalDirect;
        [SerializeField] private string localAddress = "127.0.0.1";
        [SerializeField] private ushort port = 7770;

        private readonly Dictionary<int, PlatformUserId> _remoteUsers = new Dictionary<int, PlatformUserId>();
        private readonly Dictionary<int, NetworkConnection> _deferredAuthenticatedConnections =
            new Dictionary<int, NetworkConnection>();
        private bool _subscribed;
        private bool _intentionalStop;
        private bool _hostLocalClientStarting;
        private bool _isDedicatedServerMode;
        private bool _clientStartAborted;
        private bool _serverStartAborted;
        private bool _wasClientActive;
        private bool _wasServerActive;
        private PlatformUserId _activeHostId;
        private IRemoteConnectionAuthorizer _remoteAuthorizer;
        private ProtocolHandshakeAuthenticator _handshakeAuthenticator;
        private MultiplayerErrorCode _pendingClientRejectionCode = MultiplayerErrorCode.None;
        private string _pendingClientRejectionKey = string.Empty;
        private int _multipassTransportIndex = -1;

        public ConnectionPhase Phase { get; private set; } = ConnectionPhase.Stopped;
        public bool IsServer => networkManager != null && networkManager.IsServerStarted;
        public bool IsClient => networkManager != null && networkManager.IsClientStarted;
        public bool IsDedicatedServerMode => _isDedicatedServerMode;
        public TransportMode TransportMode => transportMode;
        public NetworkManager NetworkManager =>
            networkManager != null ? networkManager : (networkManager = GetComponentInParent<NetworkManager>());
        public FishNetIdentityBridge IdentityBridge =>
            identityBridge != null ? identityBridge : (identityBridge = GetComponentInParent<FishNetIdentityBridge>());
        public Transport ActiveTransport => transport;
        public Transport RoutedTransport => routedTransport;
        public string LocalAddress => localAddress ?? string.Empty;
        public ushort Port => port;
        public bool HasRemoteAuthorizer => _remoteAuthorizer != null;

        public event Action<ConnectionEvent> ConnectionEvent;

        private void OnEnable()
        {
            ResolveReferences();
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
            _hostLocalClientStarting = false;
            _clientStartAborted = false;
            _serverStartAborted = false;
            _deferredAuthenticatedConnections.Clear();
        }

        public void Configure(
            NetworkManager manager,
            Transport selectedTransport,
            FishNetIdentityBridge selectedIdentityBridge,
            TransportMode mode,
            string address,
            ushort selectedPort)
        {
            Configure(
                manager,
                selectedTransport,
                selectedTransport,
                selectedIdentityBridge,
                mode,
                address,
                selectedPort);
        }

        public void Configure(
            NetworkManager manager,
            Transport activeTransport,
            Transport selectedRoute,
            FishNetIdentityBridge selectedIdentityBridge,
            TransportMode mode,
            string address,
            ushort selectedPort)
        {
            Unsubscribe();
            networkManager = manager;
            transport = activeTransport;
            routedTransport = selectedRoute;
            identityBridge = selectedIdentityBridge;
            transportMode = mode;
            localAddress = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
            port = selectedPort;
            ResolveReferences();
            ConfigureMultipassRoute();
            if (IsSelectedRouteStopped())
            {
                ClearSessionTrackingState(default(PlatformUserId), dedicatedServerMode: false);
                if (Phase == ConnectionPhase.Failed)
                {
                    Phase = ConnectionPhase.Stopped;
                }
            }

            Subscribe();
        }

        public void UpdateConnectionEndpoint(string address, ushort? selectedPort = null)
        {
            if (!string.IsNullOrWhiteSpace(address))
            {
                localAddress = address.Trim();
            }

            if (selectedPort.HasValue && selectedPort.Value > 0)
            {
                port = selectedPort.Value;
            }
        }

        public void ConfigureAuthorizer(IRemoteConnectionAuthorizer authorizer)
        {
            _remoteAuthorizer = authorizer;
        }

        public void AttachHandshakeAuthenticator(ProtocolHandshakeAuthenticator authenticator)
        {
            if (ReferenceEquals(_handshakeAuthenticator, authenticator))
            {
                return;
            }

            if (_handshakeAuthenticator != null)
            {
                _handshakeAuthenticator.ClientHandshakeEvaluated -= OnClientHandshakeEvaluated;
            }

            _handshakeAuthenticator = authenticator;
            if (_handshakeAuthenticator != null)
            {
                _handshakeAuthenticator.ClientHandshakeEvaluated += OnClientHandshakeEvaluated;
            }
        }

        public void NotifyClientHandshakeRejection(byte rejectionCode)
        {
            if (rejectionCode == 0)
            {
                return;
            }

            MultiplayerErrorCode mapped = ProtocolHandshakeAuthenticator.MapRejectionToErrorCode(rejectionCode);
            _pendingClientRejectionCode = mapped;
            _pendingClientRejectionKey = ResolveRejectionMessageKey(mapped);
        }

        public OperationResult ValidateSetup()
        {
            ResolveReferences();
            if (networkManager == null)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.network_manager_missing");
            }

            if (transport == null || networkManager.TransportManager == null ||
                !ReferenceEquals(networkManager.TransportManager.Transport, transport))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.TransportUnavailable,
                    "multiplayer.fishnet.active_transport_mismatch");
            }

            OperationResult route = ConfigureMultipassRoute();
            if (!route.Succeeded)
            {
                return route;
            }

            if (identityBridge == null || port == 0 || string.IsNullOrWhiteSpace(localAddress))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.driver_configuration_invalid");
            }

            if (identityBridge.TransportMode != transportMode)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.identity_mode_mismatch");
            }

            return OperationResult.Success();
        }

        public async Task<OperationResult> StartHostAsync(
            HostConnectionOptions options,
            CancellationToken cancellationToken)
        {
            OperationResult precondition = ValidateHostStartPreconditions();
            if (!precondition.Succeeded)
            {
                return precondition;
            }

            Phase = ConnectionPhase.StartingHost;
            _intentionalStop = false;
            ClearSessionTrackingState(default(PlatformUserId), dedicatedServerMode: false);
            ConfigureSelectedTransport(ResolveHostAddress(options));

            try
            {
                OperationResult serverResult = await StartSelectedServerAsync(
                    "multiplayer.fishnet.server_start_rejected",
                    cancellationToken);
                if (!serverResult.Succeeded)
                {
                    return serverResult;
                }

                OperationResult localClientResult = await StartHostLocalClientAsync(cancellationToken);
                if (!localClientResult.Succeeded)
                {
                    return localClientResult;
                }

                DrainDeferredAuthenticatedConnections();
                _wasClientActive = true;
                Phase = ConnectionPhase.Hosting;
                Raise(ConnectionEventType.HostStarted, default(PlatformUserId));
                return OperationResult.Success();
            }
            catch (OperationCanceledException)
            {
                _hostLocalClientStarting = false;
                await StopStartedTransportsAsync();
                Phase = ConnectionPhase.Stopped;
                throw;
            }
            catch (Exception exception)
            {
                _hostLocalClientStarting = false;
                await StopStartedTransportsAsync();
                return Fail("multiplayer.fishnet.host_start_exception", exception.GetType().Name);
            }
        }

        public async Task<OperationResult> StartDedicatedServerAsync(
            DedicatedServerConnectionOptions options,
            CancellationToken cancellationToken)
        {
            if (options.Port > 0)
            {
                port = options.Port;
            }

            OperationResult precondition = ValidateHostStartPreconditions();
            if (!precondition.Succeeded)
            {
                return precondition;
            }

            Phase = ConnectionPhase.StartingHost;
            _intentionalStop = false;
            ClearSessionTrackingState(default(PlatformUserId), dedicatedServerMode: true);
            ConfigureSelectedTransport(string.IsNullOrWhiteSpace(options.BindAddress) ? localAddress : options.BindAddress.Trim());

            try
            {
                OperationResult serverResult = await StartSelectedServerAsync(
                    "multiplayer.fishnet.dedicated_start_rejected",
                    cancellationToken);
                if (!serverResult.Succeeded)
                {
                    _isDedicatedServerMode = false;
                    return serverResult;
                }

                _wasClientActive = false;
                Phase = ConnectionPhase.Hosting;
                Raise(ConnectionEventType.HostStarted, default(PlatformUserId));
                return OperationResult.Success();
            }
            catch (OperationCanceledException)
            {
                _isDedicatedServerMode = false;
                await StopStartedTransportsAsync();
                Phase = ConnectionPhase.Stopped;
                throw;
            }
            catch (Exception exception)
            {
                _isDedicatedServerMode = false;
                await StopStartedTransportsAsync();
                return Fail("multiplayer.fishnet.dedicated_start_exception", exception.GetType().Name);
            }
        }

        private OperationResult ValidateHostStartPreconditions()
        {
            OperationResult setup = ValidateSetup();
            if (!setup.Succeeded)
            {
                return setup;
            }

            if (_remoteAuthorizer == null)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.remote_authorizer_missing");
            }

            if (Phase != ConnectionPhase.Stopped && Phase != ConnectionPhase.Failed)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.fishnet.driver_busy");
            }

            return OperationResult.Success();
        }

        private string ResolveHostAddress(HostConnectionOptions options)
        {
            return transportMode == TransportMode.Relay &&
                   !string.IsNullOrWhiteSpace(options.ConnectionAddress)
                ? options.ConnectionAddress.Trim()
                : localAddress;
        }

        private async Task<OperationResult> StartSelectedServerAsync(
            string rejectedMessageKey,
            CancellationToken cancellationToken)
        {
            if (!IsSelectedServerStarted() && !StartSelectedConnection(true))
            {
                return Fail(rejectedMessageKey);
            }

            await WaitUntilAsync(() => IsSelectedServerStarted() || _serverStartAborted, cancellationToken);
            if (_serverStartAborted)
            {
                await StopStartedTransportsAsync();
                return Fail(rejectedMessageKey);
            }

            _wasServerActive = true;
            return OperationResult.Success();
        }

        private async Task<OperationResult> StartHostLocalClientAsync(CancellationToken cancellationToken)
        {
            _hostLocalClientStarting = true;
            _clientStartAborted = false;
            if (!IsSelectedClientStarted() && !StartSelectedConnection(false))
            {
                _hostLocalClientStarting = false;
                await StopStartedTransportsAsync();
                return Fail("multiplayer.fishnet.host_client_start_rejected");
            }

            await WaitUntilAsync(() => IsHostLocalClientReady() || HasHostLocalClientStartAborted(), cancellationToken);
            _hostLocalClientStarting = false;
            if (HasHostLocalClientStartAborted())
            {
                await StopStartedTransportsAsync();
                return Fail("multiplayer.fishnet.host_client_start_rejected");
            }

            return OperationResult.Success();
        }

        private bool IsHostLocalClientReady()
        {
            return IsSelectedClientStarted() &&
                   networkManager.ClientManager != null &&
                   networkManager.ClientManager.Connection != null;
        }

        private bool HasHostLocalClientStartAborted()
        {
            return _pendingClientRejectionCode != MultiplayerErrorCode.None ||
                   _clientStartAborted ||
                   _serverStartAborted;
        }

        public async Task<OperationResult> StartClientAsync(
            ClientConnectionOptions options,
            CancellationToken cancellationToken)
        {
            OperationResult setup = ValidateSetup();
            if (!setup.Succeeded)
            {
                return setup;
            }

            if (Phase != ConnectionPhase.Stopped && Phase != ConnectionPhase.Failed)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.Busy,
                    "multiplayer.fishnet.driver_busy");
            }

            string rawAddress = string.IsNullOrWhiteSpace(options.ConnectionAddress)
                ? options.HostId.Value
                : options.ConnectionAddress;
            string address = rawAddress == null ? string.Empty : rawAddress.Trim();
            if (string.IsNullOrWhiteSpace(address))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.fishnet.connection_address_missing");
            }

            Phase = ConnectionPhase.StartingClient;
            _intentionalStop = false;
            ClearSessionTrackingState(options.HostId, dedicatedServerMode: false);
            ConfigureSelectedTransport(address);

            try
            {
                if (!IsSelectedClientStarted() && !StartSelectedConnection(false))
                {
                    return Fail("multiplayer.fishnet.client_start_rejected");
                }

                await WaitUntilAsync(
                    () => IsSelectedClientStarted() ||
                          _pendingClientRejectionCode != MultiplayerErrorCode.None ||
                          _clientStartAborted,
                    cancellationToken);

                if (_pendingClientRejectionCode != MultiplayerErrorCode.None || _clientStartAborted)
                {
                    MultiplayerErrorCode rejectedCode = _pendingClientRejectionCode != MultiplayerErrorCode.None
                        ? _pendingClientRejectionCode
                        : MultiplayerErrorCode.TransportFailed;
                    string rejectedKey = !string.IsNullOrEmpty(_pendingClientRejectionKey)
                        ? _pendingClientRejectionKey
                        : "multiplayer.fishnet.client_disconnected";
                    _pendingClientRejectionCode = MultiplayerErrorCode.None;
                    _pendingClientRejectionKey = string.Empty;
                    _clientStartAborted = false;
                    await StopStartedTransportsAsync();
                    Phase = ConnectionPhase.Failed;
                    Raise(ConnectionEventType.LocalDisconnected, _activeHostId, rejectedCode, rejectedKey);
                    return OperationResult.Failure(rejectedCode, rejectedKey);
                }

                _wasClientActive = true;
                Phase = ConnectionPhase.Connected;
                Raise(ConnectionEventType.ClientConnected, _activeHostId);
                return OperationResult.Success();
            }
            catch (OperationCanceledException)
            {
                await StopStartedTransportsAsync();
                Phase = ConnectionPhase.Stopped;
                throw;
            }
            catch (Exception exception)
            {
                await StopStartedTransportsAsync();
                return Fail("multiplayer.fishnet.client_start_exception", exception.GetType().Name);
            }
        }

        public async Task<OperationResult> StopAsync(
            DisconnectIntent intent,
            CancellationToken cancellationToken)
        {
            ResolveReferences();
            if (networkManager == null || transport == null)
            {
                Phase = ConnectionPhase.Stopped;
                return OperationResult.Success();
            }

            if (transport is Multipass && _multipassTransportIndex < 0)
            {
                ConfigureMultipassRoute();
            }

            Phase = ConnectionPhase.Stopping;
            _intentionalStop = true;
            try
            {
                if (HasValidSelectedRoute() && GetSelectedConnectionState(false) != LocalConnectionState.Stopped)
                {
                    StopSelectedConnection(false);
                    await WaitUntilAsync(
                        () => GetSelectedConnectionState(false) == LocalConnectionState.Stopped,
                        cancellationToken);
                }

                if (HasValidSelectedRoute() && GetSelectedConnectionState(true) != LocalConnectionState.Stopped)
                {
                    StopSelectedConnection(true);
                    await WaitUntilAsync(
                        () => GetSelectedConnectionState(true) == LocalConnectionState.Stopped,
                        cancellationToken);
                }

                ClearSessionTrackingState(default(PlatformUserId), dedicatedServerMode: false);
                Phase = ConnectionPhase.Stopped;
                Raise(ConnectionEventType.Stopped, default(PlatformUserId));
                return OperationResult.Success();
            }
            catch (OperationCanceledException)
            {
                Phase = ConnectionPhase.Failed;
                throw;
            }
            catch (Exception exception)
            {
                return Fail("multiplayer.fishnet.stop_exception", exception.GetType().Name);
            }
            finally
            {
                _intentionalStop = false;
            }
        }

        private void ResolveReferences()
        {
            if (networkManager == null)
            {
                networkManager = GetComponentInParent<NetworkManager>();
            }

            if (networkManager != null && transport == null && networkManager.TransportManager != null)
            {
                transport = networkManager.TransportManager.Transport;
            }

            if (routedTransport == null)
            {
                routedTransport = transport;
            }

            if (identityBridge == null)
            {
                identityBridge = GetComponentInParent<FishNetIdentityBridge>();
            }

            if (_handshakeAuthenticator == null && networkManager != null && networkManager.ServerManager != null)
            {
                ProtocolHandshakeAuthenticator found = networkManager.ServerManager.GetAuthenticator() as ProtocolHandshakeAuthenticator;
                if (found != null)
                {
                    AttachHandshakeAuthenticator(found);
                }
            }
        }

        private void Subscribe()
        {
            if (_subscribed || networkManager == null || transport == null)
            {
                return;
            }

            networkManager.ServerManager.OnAuthenticationResult += OnAuthenticationResult;
            networkManager.ServerManager.OnRemoteConnectionState += OnRemoteConnectionState;
            transport.OnClientConnectionState += OnClientConnectionState;
            transport.OnServerConnectionState += OnServerConnectionState;
            if (_handshakeAuthenticator != null)
            {
                _handshakeAuthenticator.ClientHandshakeEvaluated -= OnClientHandshakeEvaluated;
                _handshakeAuthenticator.ClientHandshakeEvaluated += OnClientHandshakeEvaluated;
            }
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
            {
                return;
            }

            if (networkManager != null && networkManager.ServerManager != null)
            {
                networkManager.ServerManager.OnAuthenticationResult -= OnAuthenticationResult;
                networkManager.ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
            }

            if (transport != null)
            {
                transport.OnClientConnectionState -= OnClientConnectionState;
                transport.OnServerConnectionState -= OnServerConnectionState;
            }

            if (_handshakeAuthenticator != null)
            {
                _handshakeAuthenticator.ClientHandshakeEvaluated -= OnClientHandshakeEvaluated;
            }

            _subscribed = false;
        }

        private void OnClientHandshakeEvaluated(bool accepted, byte rejectionCode)
        {
            if (accepted)
            {
                _pendingClientRejectionCode = MultiplayerErrorCode.None;
                _pendingClientRejectionKey = string.Empty;
                return;
            }

            NotifyClientHandshakeRejection(rejectionCode);
        }

        private static string ResolveRejectionMessageKey(MultiplayerErrorCode code)
        {
            switch (code)
            {
                case MultiplayerErrorCode.KickedByHost:
                    return "multiplayer.error.kicked_by_host";
                case MultiplayerErrorCode.RoomDisbanded:
                    return "multiplayer.error.room_disbanded";
                case MultiplayerErrorCode.PresenceCapabilityMismatch:
                    return "multiplayer.error.presence_capability_mismatch";
                default:
                    return "multiplayer.fishnet.handshake_rejected";
            }
        }

        private void OnAuthenticationResult(NetworkConnection connection, bool authenticated)
        {
            if (!authenticated || connection == null)
            {
                return;
            }

            if (_hostLocalClientStarting)
            {
                _deferredAuthenticatedConnections[connection.ClientId] = connection;
                return;
            }

            ProcessAuthenticatedConnection(connection);
        }

        private void ProcessAuthenticatedConnection(NetworkConnection connection)
        {
            if (connection == null || IsLocalHostConnection(connection))
            {
                return;
            }

            OperationResult<PlatformUserId> identity = identityBridge.ResolveRemoteUser(connection, transport);
            if (!identity.Succeeded)
            {
                Raise(
                    ConnectionEventType.PeerRejected,
                    default(PlatformUserId),
                    identity.ErrorCode,
                    identity.MessageKey);
                transport.StopConnection(connection.ClientId, true);
                return;
            }

            OperationResult authorization;
            try
            {
                authorization = _remoteAuthorizer.AuthorizeRemoteUser(identity.Value);
            }
            catch (Exception exception)
            {
                authorization = OperationResult.Failure(
                    MultiplayerErrorCode.UnauthorizedPeer,
                    "multiplayer.fishnet.authorization_exception",
                    exception.GetType().Name);
            }

            if (!authorization.Succeeded)
            {
                Raise(
                    ConnectionEventType.PeerRejected,
                    identity.Value,
                    authorization.ErrorCode,
                    authorization.MessageKey);
                transport.StopConnection(connection.ClientId, true);
                return;
            }

            _remoteUsers[connection.ClientId] = identity.Value;
            Raise(ConnectionEventType.PeerConnected, identity.Value);
        }

        private void DrainDeferredAuthenticatedConnections()
        {
            if (_deferredAuthenticatedConnections.Count == 0)
            {
                return;
            }

            NetworkConnection[] connections =
                new NetworkConnection[_deferredAuthenticatedConnections.Count];
            _deferredAuthenticatedConnections.Values.CopyTo(connections, 0);
            _deferredAuthenticatedConnections.Clear();
            for (int i = 0; i < connections.Length; i++)
            {
                ProcessAuthenticatedConnection(connections[i]);
            }
        }

        private void OnRemoteConnectionState(
            NetworkConnection connection,
            RemoteConnectionStateArgs state)
        {
            if (state.ConnectionState != RemoteConnectionState.Stopped)
            {
                return;
            }

            _deferredAuthenticatedConnections.Remove(state.ConnectionId);
            PlatformUserId userId;
            if (_remoteUsers.TryGetValue(state.ConnectionId, out userId))
            {
                _remoteUsers.Remove(state.ConnectionId);
                if (!HasActiveConnectionForUser(userId))
                {
                    Raise(ConnectionEventType.PeerDisconnected, userId);
                }
            }
        }

        private bool HasActiveConnectionForUser(PlatformUserId userId)
        {
            foreach (PlatformUserId activeUser in _remoteUsers.Values)
            {
                if (activeUser == userId)
                {
                    return true;
                }
            }

            return false;
        }

        private void OnClientConnectionState(ClientConnectionStateArgs state)
        {
            if (IsOtherMultipassRoute(state.TransportIndex))
            {
                return;
            }

            if (state.ConnectionState == LocalConnectionState.Started)
            {
                _wasClientActive = true;
                return;
            }

            if (state.ConnectionState == LocalConnectionState.Stopped && !_intentionalStop)
            {
                if (Phase == ConnectionPhase.StartingClient ||
                    (Phase == ConnectionPhase.StartingHost && _hostLocalClientStarting))
                {
                    _wasClientActive = false;
                    _clientStartAborted = true;
                    return;
                }

                if (_wasClientActive)
                {
                    _wasClientActive = false;
                    Phase = ConnectionPhase.Failed;
                    MultiplayerErrorCode code = _pendingClientRejectionCode != MultiplayerErrorCode.None
                        ? _pendingClientRejectionCode
                        : MultiplayerErrorCode.TransportFailed;
                    string key = !string.IsNullOrEmpty(_pendingClientRejectionKey)
                        ? _pendingClientRejectionKey
                        : "multiplayer.fishnet.client_disconnected";
                    _pendingClientRejectionCode = MultiplayerErrorCode.None;
                    _pendingClientRejectionKey = string.Empty;
                    Raise(
                        ConnectionEventType.LocalDisconnected,
                        _activeHostId,
                        code,
                        key);
                }
            }
        }

        private void OnServerConnectionState(ServerConnectionStateArgs state)
        {
            if (IsOtherMultipassRoute(state.TransportIndex))
            {
                return;
            }

            if (state.ConnectionState == LocalConnectionState.Started)
            {
                _wasServerActive = true;
                return;
            }

            if (state.ConnectionState == LocalConnectionState.Stopped && !_intentionalStop)
            {
                if (Phase == ConnectionPhase.StartingHost)
                {
                    _wasServerActive = false;
                    _serverStartAborted = true;
                    return;
                }

                if (_wasServerActive)
                {
                    _wasServerActive = false;
                    Phase = ConnectionPhase.Failed;
                    Raise(
                        ConnectionEventType.Failed,
                        default(PlatformUserId),
                        MultiplayerErrorCode.TransportFailed,
                        "multiplayer.fishnet.server_stopped");
                }
            }
        }

        private bool IsLocalHostConnection(NetworkConnection connection)
        {
            if (_isDedicatedServerMode)
            {
                return false;
            }

            return networkManager != null && networkManager.ClientManager != null &&
                   networkManager.ClientManager.Started &&
                   networkManager.ClientManager.Connection != null &&
                   networkManager.ClientManager.Connection.IsValid &&
                   networkManager.ClientManager.Connection.ClientId == connection.ClientId;
        }

        private async Task StopStartedTransportsAsync()
        {
            _intentionalStop = true;
            try
            {
                if (HasValidSelectedRoute() && GetSelectedConnectionState(false) != LocalConnectionState.Stopped)
                {
                    StopSelectedConnection(false);
                }

                if (HasValidSelectedRoute() && GetSelectedConnectionState(true) != LocalConnectionState.Stopped)
                {
                    StopSelectedConnection(true);
                }

                await Task.Yield();
                ClearSessionTrackingState(default(PlatformUserId), dedicatedServerMode: false);
            }
            finally
            {
                _intentionalStop = false;
            }
        }

        private void ClearSessionTrackingState(PlatformUserId activeHostId, bool dedicatedServerMode)
        {
            _remoteUsers.Clear();
            _deferredAuthenticatedConnections.Clear();
            _hostLocalClientStarting = false;
            _isDedicatedServerMode = dedicatedServerMode;
            _clientStartAborted = false;
            _serverStartAborted = false;
            _wasClientActive = false;
            _wasServerActive = false;
            _pendingClientRejectionCode = MultiplayerErrorCode.None;
            _pendingClientRejectionKey = string.Empty;
            _activeHostId = activeHostId;
        }

        private bool HasValidSelectedRoute()
        {
            return transport != null && (!(transport is Multipass) || _multipassTransportIndex >= 0);
        }

        private bool IsSelectedRouteStopped()
        {
            return !HasValidSelectedRoute() ||
                   (GetSelectedConnectionState(true) == LocalConnectionState.Stopped &&
                    GetSelectedConnectionState(false) == LocalConnectionState.Stopped);
        }

        private bool IsSelectedServerStarted()
        {
            return networkManager != null &&
                   networkManager.IsServerStarted &&
                   HasValidSelectedRoute() &&
                   GetSelectedConnectionState(true) == LocalConnectionState.Started;
        }

        private bool IsSelectedClientStarted()
        {
            return networkManager != null &&
                   networkManager.IsClientStarted &&
                   HasValidSelectedRoute() &&
                   GetSelectedConnectionState(false) == LocalConnectionState.Started;
        }

        private bool IsOtherMultipassRoute(int eventTransportIndex)
        {
            return transport is Multipass &&
                   _multipassTransportIndex >= 0 &&
                   eventTransportIndex != _multipassTransportIndex;
        }

        private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
        {
            while (!condition())
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }

        private OperationResult ConfigureMultipassRoute()
        {
            _multipassTransportIndex = -1;
            if (transport == null)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.TransportUnavailable,
                    "multiplayer.fishnet.transport_missing");
            }

            if (!(transport is Multipass multipass))
            {
                if (routedTransport == null)
                {
                    routedTransport = transport;
                }

                return ReferenceEquals(transport, routedTransport)
                    ? OperationResult.Success()
                    : OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.fishnet.route_requires_multipass");
            }

            if (routedTransport == null)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.routed_transport_missing");
            }

            for (int index = 0; index < multipass.Transports.Count; index++)
            {
                if (ReferenceEquals(multipass.Transports[index], routedTransport))
                {
                    _multipassTransportIndex = index;
                    break;
                }
            }

            if (_multipassTransportIndex < 0)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.routed_transport_not_registered");
            }

            if (multipass.GlobalServerActions)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.fishnet.multipass_global_server_actions_enabled");
            }

            multipass.SetClientTransport(_multipassTransportIndex);
            return OperationResult.Success();
        }

        private void ConfigureSelectedTransport(string address)
        {
            if (transport is Multipass multipass)
            {
                multipass.SetClientTransport(_multipassTransportIndex);
                multipass.SetPort(port, _multipassTransportIndex);
                multipass.SetClientAddress(address, _multipassTransportIndex);
                return;
            }

            transport.SetPort(port);
            transport.SetClientAddress(address);
        }

        private bool StartSelectedConnection(bool server)
        {
            if (transport is Multipass multipass)
            {
                if (!server)
                {
                    multipass.SetClientTransport(_multipassTransportIndex);
                }

                return multipass.StartConnection(server, _multipassTransportIndex);
            }

            return transport.StartConnection(server);
        }

        private bool StopSelectedConnection(bool server)
        {
            if (transport is Multipass multipass)
            {
                if (!server)
                {
                    multipass.SetClientTransport(_multipassTransportIndex);
                }

                return multipass.StopConnection(server, _multipassTransportIndex);
            }

            return transport.StopConnection(server);
        }

        private LocalConnectionState GetSelectedConnectionState(bool server)
        {
            return transport is Multipass multipass
                ? multipass.GetConnectionState(server, _multipassTransportIndex)
                : transport.GetConnectionState(server);
        }

        private OperationResult Fail(string messageKey, params string[] arguments)
        {
            Phase = ConnectionPhase.Failed;
            Raise(
                ConnectionEventType.Failed,
                default(PlatformUserId),
                MultiplayerErrorCode.TransportFailed,
                messageKey);
            return OperationResult.Failure(
                MultiplayerErrorCode.TransportFailed,
                messageKey,
                arguments);
        }

        private void Raise(
            ConnectionEventType type,
            PlatformUserId userId,
            MultiplayerErrorCode errorCode = MultiplayerErrorCode.None,
            string messageKey = "")
        {
            Action<ConnectionEvent> handler = ConnectionEvent;
            if (handler != null)
            {
                handler(new ConnectionEvent(type, userId, errorCode, messageKey));
            }
        }
    }
}
#endif
