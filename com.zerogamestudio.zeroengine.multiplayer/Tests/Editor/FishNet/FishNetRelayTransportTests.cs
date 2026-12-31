#if UNITY_INCLUDE_TESTS && ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Transporting;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.FishNet;
using Object = UnityEngine.Object;

namespace ZeroEngine.Multiplayer.Tests.FishNet
{
    public sealed class FishNetRelayTransportTests
    {
        [Test]
        public void FishNetIdentityBridge_RelayMode_IsPlatformAuthenticatedAndFailsClosedWithoutResolver()
        {
            var go = new GameObject(nameof(FishNetIdentityBridge_RelayMode_IsPlatformAuthenticatedAndFailsClosedWithoutResolver))
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                FishNetIdentityBridge bridge = go.AddComponent<FishNetIdentityBridge>();
                StubFishNetTransport transport = go.AddComponent<StubFishNetTransport>();
                transport.RemoteAddresses[7] = "127.0.0.1";
                var conn = new NetworkConnection { ClientId = 7 };

                bridge.Configure(TransportMode.Relay, "dev-fallback");
                Assert.That(bridge.IsPlatformAuthenticated, Is.True);

                // Without an explicit relay resolver, Relay mode MUST fail closed (never fall back to dev-fallback).
                OperationResult<PlatformUserId> missing = bridge.ResolveRemoteUser(conn, transport);
                Assert.That(missing.Succeeded, Is.False);
                Assert.That(missing.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));
                Assert.That(missing.MessageKey, Is.EqualTo("multiplayer.fishnet.relay_identity_resolver_missing"));

                // Even if a LocalDirect dev resolver is set, Relay mode ignores it and still fails closed.
                bridge.SetLocalDevelopmentUserIdResolver(_ => "dev-spoofed");
                OperationResult<PlatformUserId> stillMissing = bridge.ResolveRemoteUser(conn, transport);
                Assert.That(stillMissing.Succeeded, Is.False);
                Assert.That(stillMissing.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));
                Assert.That(stillMissing.MessageKey, Is.EqualTo("multiplayer.fishnet.relay_identity_resolver_missing"));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void FishNetIdentityBridge_RelayMode_ResolvesSignedIdentityAndResetsCleanlyAcrossModeSwitch()
        {
            var go = new GameObject(nameof(FishNetIdentityBridge_RelayMode_ResolvesSignedIdentityAndResetsCleanlyAcrossModeSwitch))
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            try
            {
                FishNetIdentityBridge bridge = go.AddComponent<FishNetIdentityBridge>();
                StubFishNetTransport transport = go.AddComponent<StubFishNetTransport>();
                transport.RemoteAddresses[5] = "76561198012345678";
                var conn5 = new NetworkConnection { ClientId = 5 };
                var conn6 = new NetworkConnection { ClientId = 6 };

                bridge.Configure(TransportMode.Relay, "dev-fallback");
                bridge.SetRelayUserIdResolver(c => c.ClientId == 5 ? "  guest:0123456789abcdef  " : "   ");
                Assert.That(bridge.IsPlatformAuthenticated, Is.True);

                OperationResult<PlatformUserId> ok = bridge.ResolveRemoteUser(conn5, transport);
                Assert.That(ok.Succeeded, Is.True);
                Assert.That(ok.Value, Is.EqualTo(new PlatformUserId("guest:0123456789abcdef")));

                // Blank identity fails closed.
                OperationResult<PlatformUserId> blank = bridge.ResolveRemoteUser(conn6, transport);
                Assert.That(blank.Succeeded, Is.False);
                Assert.That(blank.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));
                Assert.That(blank.MessageKey, Is.EqualTo("multiplayer.fishnet.relay_identity_missing"));

                // Throwing relay resolver fails closed.
                bridge.SetRelayUserIdResolver(_ => throw new InvalidOperationException("ticket-missing"));
                OperationResult<PlatformUserId> failed = bridge.ResolveRemoteUser(conn5, transport);
                Assert.That(failed.Succeeded, Is.False);
                Assert.That(failed.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));
                Assert.That(failed.MessageKey, Is.EqualTo("multiplayer.fishnet.relay_identity_resolver_failed"));

                // Clearing relay resolver restores fail-closed missing error.
                bridge.SetRelayUserIdResolver(null);
                OperationResult<PlatformUserId> cleared = bridge.ResolveRemoteUser(conn5, transport);
                Assert.That(cleared.Succeeded, Is.False);
                Assert.That(cleared.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));
                Assert.That(cleared.MessageKey, Is.EqualTo("multiplayer.fishnet.relay_identity_resolver_missing"));

                // Custom IFishNetRemoteIdentityResolver works alongside Relay and is cleared on Configure switch to SteamP2P.
                bridge.SetRemoteIdentityResolver(new DelegateRemoteIdentityResolver(
                    isPlatformAuthenticated: true,
                    resolver: (_, __) => OperationResult<PlatformUserId>.Success(new PlatformUserId("steam:76561198012345678"))));
                OperationResult<PlatformUserId> viaCustom = bridge.ResolveRemoteUser(conn5, transport);
                Assert.That(viaCustom.Succeeded, Is.True);
                Assert.That(viaCustom.Value, Is.EqualTo(new PlatformUserId("steam:76561198012345678")));

                // Re-configuring back to SteamP2P must not leak previous Relay/custom resolvers.
                bridge.Configure(TransportMode.SteamP2P, string.Empty);
                Assert.That(bridge.IsPlatformAuthenticated, Is.True);
                OperationResult<PlatformUserId> steamOk = bridge.ResolveRemoteUser(conn5, transport);
                Assert.That(steamOk.Succeeded, Is.True);
                Assert.That(steamOk.Value, Is.EqualTo(new PlatformUserId("76561198012345678")));

                // Re-configuring to LocalDirect restores untrusted dev semantics.
                bridge.Configure(TransportMode.LocalDirect, "local-dev-peer");
                Assert.That(bridge.IsPlatformAuthenticated, Is.False);
                OperationResult<PlatformUserId> localOk = bridge.ResolveRemoteUser(conn5, transport);
                Assert.That(localOk.Succeeded, Is.True);
                Assert.That(localOk.Value, Is.EqualTo(new PlatformUserId("local-dev-peer")));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void FishNetConnectionDriver_Multipass_DualRouteSwitchBetweenSteamAndRelay()
        {
            using var harness = new MultipassDriverHarness();

            // 1. SteamP2P route (index 0): Relay route (index 1) must receive ZERO calls.
            harness.ConfigureRoute(harness.SteamTransport, TransportMode.SteamP2P, "127.0.0.1", 7770);
            Assert.That(harness.Driver.ValidateSetup().Succeeded, Is.True);
            Assert.That(harness.Multipass.ClientTransport, Is.SameAs(harness.SteamTransport));

            OperationResult steamHost = Complete(harness.Driver.StartHostAsync(
                new HostConnectionOptions(new RoomId("r-steam"), new SessionId("s-steam"), 1, "relay://ignored-for-steam:17770"),
                CancellationToken.None));
            Assert.That(steamHost.Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Hosting));
            Assert.That(harness.SteamTransport.StartServerCalls, Is.EqualTo(1));
            Assert.That(harness.SteamTransport.StartClientCalls, Is.EqualTo(1));
            Assert.That(harness.SteamTransport.LastClientAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(harness.RelayTransport.StartServerCalls, Is.EqualTo(0));
            Assert.That(harness.RelayTransport.StartClientCalls, Is.EqualTo(0));

            Assert.That(Complete(harness.Driver.StopAsync(DisconnectIntent.IntentionalLeave, CancellationToken.None)).Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Stopped));
            Assert.That(harness.SteamTransport.StopServerCalls, Is.EqualTo(1));
            Assert.That(harness.SteamTransport.StopClientCalls, Is.EqualTo(1));
            Assert.That(harness.RelayTransport.StopServerCalls, Is.EqualTo(0));

            // 2. Switch same driver & Multipass to Relay route (index 1): Steam must receive ZERO new calls.
            const string shanghaiHostAddr = "relay://game-direct.zerogamestudio.com:17770?alloc=42&epoch=1&node=cn-shanghai-01";
            harness.ConfigureRoute(harness.RelayTransport, TransportMode.Relay, "127.0.0.1", 17770);
            Assert.That(harness.Driver.ValidateSetup().Succeeded, Is.True);
            Assert.That(harness.Multipass.ClientTransport, Is.SameAs(harness.RelayTransport));

            OperationResult relayHost = Complete(harness.Driver.StartHostAsync(
                new HostConnectionOptions(new RoomId("r-relay"), new SessionId("s-relay"), 1, shanghaiHostAddr),
                CancellationToken.None));
            Assert.That(relayHost.Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Hosting));
            Assert.That(harness.RelayTransport.StartServerCalls, Is.EqualTo(1));
            Assert.That(harness.RelayTransport.StartClientCalls, Is.EqualTo(1));
            Assert.That(harness.RelayTransport.LastClientAddress, Is.EqualTo(shanghaiHostAddr));
            Assert.That(harness.RelayTransport.LastPort, Is.EqualTo((ushort)17770));
            Assert.That(harness.SteamTransport.StartServerCalls, Is.EqualTo(1));
            Assert.That(harness.SteamTransport.StartClientCalls, Is.EqualTo(1));

            // Unrelated Multipass route (Steam index 0) emitting Stopped must NOT disrupt active Relay host.
            harness.SteamTransport.EmitClientState(LocalConnectionState.Stopped);
            harness.SteamTransport.EmitServerState(LocalConnectionState.Stopped);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Hosting));

            Assert.That(Complete(harness.Driver.StopAsync(DisconnectIntent.IntentionalLeave, CancellationToken.None)).Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Stopped));
            Assert.That(harness.RelayTransport.StopServerCalls, Is.EqualTo(1));
            Assert.That(harness.RelayTransport.StopClientCalls, Is.EqualTo(1));
        }

        [Test]
        public void FishNetConnectionDriver_RelayClientAndHost_RelocateAndReconnectWithoutStateResidue()
        {
            using var harness = new MultipassDriverHarness();
            var events = new List<ConnectionEvent>();
            harness.Driver.ConnectionEvent += events.Add;

            const string shanghaiAddr = "relay://game-direct.zerogamestudio.com:17770?alloc=100&epoch=1&node=cn-shanghai-01";
            const string svAddr = "relay://43.162.109.71:17770?alloc=101&epoch=2&node=us-siliconvalley-01";
            const string relocatedHostAddr = "relay://43.162.109.71:17770?alloc=200&epoch=3&node=us-siliconvalley-01";

            harness.ConfigureRoute(harness.RelayTransport, TransportMode.Relay, "127.0.0.1", 17770);

            // Initial client connection to Shanghai node.
            OperationResult firstConnect = Complete(harness.Driver.StartClientAsync(
                new ClientConnectionOptions(new RoomId("r-1"), new PlatformUserId("steam:1"), new SessionId("s-1"), 1, "  " + shanghaiAddr + "  "),
                CancellationToken.None));
            Assert.That(firstConnect.Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Connected));
            Assert.That(harness.RelayTransport.LastClientAddress, Is.EqualTo(shanghaiAddr));
            Assert.That(harness.RelayTransport.LastPort, Is.EqualTo((ushort)17770));

            // Simulate sudden Relay node outage -> LocalDisconnected + Failed phase.
            harness.RelayTransport.SimulateUnexpectedClientDrop();
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Failed));
            Assert.That(events[events.Count - 1].Type, Is.EqualTo(ConnectionEventType.LocalDisconnected));

            // Reconnect directly from Failed phase to relocated Silicon Valley node without StopAsync.
            OperationResult relocatedConnect = Complete(harness.Driver.StartClientAsync(
                new ClientConnectionOptions(new RoomId("r-1"), new PlatformUserId("steam:1"), new SessionId("s-1"), 1, svAddr),
                CancellationToken.None));
            Assert.That(relocatedConnect.Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Connected));
            Assert.That(harness.RelayTransport.LastClientAddress, Is.EqualTo(svAddr));
            Assert.That(events[events.Count - 1].Type, Is.EqualTo(ConnectionEventType.ClientConnected));

            // Clean stop, UpdateConnectionEndpoint, then StartHostAsync on relocated node with zero state residue.
            Assert.That(Complete(harness.Driver.StopAsync(DisconnectIntent.IntentionalLeave, CancellationToken.None)).Succeeded, Is.True);
            harness.Driver.UpdateConnectionEndpoint(relocatedHostAddr, 17771);
            Assert.That(harness.Driver.LocalAddress, Is.EqualTo(relocatedHostAddr));
            Assert.That(harness.Driver.Port, Is.EqualTo((ushort)17771));

            OperationResult relocatedHost = Complete(harness.Driver.StartHostAsync(
                new HostConnectionOptions(new RoomId("r-1"), new SessionId("s-1"), 1),
                CancellationToken.None));
            Assert.That(relocatedHost.Succeeded, Is.True);
            Assert.That(harness.Driver.Phase, Is.EqualTo(ConnectionPhase.Hosting));
            Assert.That(harness.RelayTransport.LastClientAddress, Is.EqualTo(relocatedHostAddr));
            Assert.That(harness.RelayTransport.LastPort, Is.EqualTo((ushort)17771));
        }

        [Test]
        public void FishNetConnectionDriver_RelayHost_AuthenticatesViaRelayResolverAndRejectsUnresolvedPeer()
        {
            using var harness = new MultipassDriverHarness();
            var events = new List<ConnectionEvent>();
            harness.Driver.ConnectionEvent += events.Add;

            harness.ConfigureRoute(harness.RelayTransport, TransportMode.Relay, "relay://sh:17770", 17770);
            Assert.That(Complete(harness.Driver.StartHostAsync(
                new HostConnectionOptions(new RoomId("r-auth"), new SessionId("s-auth"), 1),
                CancellationToken.None)).Succeeded, Is.True);

            // Reserve MultipassId 0 for the host's local client connection, then register two remote peers
            // so Multipass allocates distinct MultipassIds (1, 2) and translates MultipassId <-> TransportId.
            int mpHostLocal = harness.SimulateRemotePeerConnected(harness.RelayTransport, transportConnectionId: 0);
            Assert.That(mpHostLocal, Is.EqualTo(0));
            harness.RelayTransport.RemoteAddresses[100] = "guest:verified10";
            harness.RelayTransport.RemoteAddresses[101] = string.Empty;
            int mpPeerOk = harness.SimulateRemotePeerConnected(harness.RelayTransport, transportConnectionId: 100);
            int mpPeerBad = harness.SimulateRemotePeerConnected(harness.RelayTransport, transportConnectionId: 101);
            Assert.That(mpPeerOk, Is.Not.EqualTo(mpHostLocal));
            Assert.That(mpPeerBad, Is.Not.EqualTo(mpHostLocal));
            Assert.That(harness.Multipass.GetConnectionAddress(mpPeerOk), Is.EqualTo("guest:verified10"));

            harness.IdentityBridge.SetRelayUserIdResolver(c => harness.Multipass.GetConnectionAddress(c.ClientId));

            // Verified remote connection is accepted and emits PeerConnected.
            harness.SimulateServerAuthenticatedConnection(new NetworkConnection { ClientId = mpPeerOk });
            Assert.That(events[events.Count - 1].Type, Is.EqualTo(ConnectionEventType.PeerConnected));
            Assert.That(events[events.Count - 1].UserId, Is.EqualTo(new PlatformUserId("guest:verified10")));
            Assert.That(harness.RelayTransport.StoppedRemoteConnectionIds, Has.No.Member(100));

            // Unresolved remote connection is rejected with IdentityRejected and disconnected on the underlying Relay transport.
            harness.SimulateServerAuthenticatedConnection(new NetworkConnection { ClientId = mpPeerBad });
            Assert.That(events[events.Count - 1].Type, Is.EqualTo(ConnectionEventType.PeerRejected));
            Assert.That(events[events.Count - 1].ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));
            Assert.That(harness.RelayTransport.StoppedRemoteConnectionIds, Has.Member(101));
        }

        private static T Complete<T>(Task<T> task)
        {
            Assert.That(task.IsCompleted, Is.True, "Expected synchronous stub FishNet driver operation to complete without blocking the Unity main thread.");
            return task.GetAwaiter().GetResult();
        }

        private sealed class MultipassDriverHarness : IDisposable
        {
            private readonly GameObject _root;

            public NetworkManager NetworkManager { get; }
            public ServerManager ServerManager { get; }
            public ClientManager ClientManager { get; }
            public TransportManager TransportManager { get; }
            public Multipass Multipass { get; }
            public StubFishNetTransport SteamTransport { get; }
            public StubFishNetTransport RelayTransport { get; }
            public FishNetIdentityBridge IdentityBridge { get; }
            public FishNetConnectionDriver Driver { get; }

            public MultipassDriverHarness()
            {
                _root = new GameObject(nameof(MultipassDriverHarness))
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                _root.SetActive(false);

                NetworkManager = _root.AddComponent<NetworkManager>();
                ServerManager = _root.AddComponent<ServerManager>();
                ClientManager = _root.AddComponent<ClientManager>();
                TransportManager = _root.AddComponent<TransportManager>();
                Multipass = _root.AddComponent<Multipass>();
                SteamTransport = _root.AddComponent<StubFishNetTransport>();
                RelayTransport = _root.AddComponent<StubFishNetTransport>();
                IdentityBridge = _root.AddComponent<FishNetIdentityBridge>();
                Driver = _root.AddComponent<FishNetConnectionDriver>();

                Multipass.GlobalServerActions = false;
                var transportsField = typeof(Multipass).GetField("_transports", BindingFlags.NonPublic | BindingFlags.Instance);
                transportsField.SetValue(Multipass, new List<Transport> { SteamTransport, RelayTransport });

                TransportManager.Transport = Multipass;
                SetAutoProperty(NetworkManager, nameof(NetworkManager.ServerManager), ServerManager);
                SetAutoProperty(NetworkManager, nameof(NetworkManager.ClientManager), ClientManager);
                SetAutoProperty(NetworkManager, nameof(NetworkManager.TransportManager), TransportManager);
                SetAutoProperty(ServerManager, nameof(ServerManager.NetworkManager), NetworkManager);
                SetAutoProperty(ClientManager, nameof(ClientManager.NetworkManager), NetworkManager);

                SteamTransport.BindManagers(ServerManager, ClientManager);
                RelayTransport.BindManagers(ServerManager, ClientManager);
                Multipass.Initialize(NetworkManager, 0);

                Driver.ConfigureAuthorizer(new AllowAllAuthorizer());
            }

            public void ConfigureRoute(StubFishNetTransport route, TransportMode mode, string address, ushort port)
            {
                IdentityBridge.Configure(mode, mode == TransportMode.LocalDirect ? "local-dev" : string.Empty);
                Driver.Configure(NetworkManager, Multipass, route, IdentityBridge, mode, address, port);
            }

            public int SimulateRemotePeerConnected(StubFishNetTransport route, int transportConnectionId)
            {
                int assignedMultipassId = -1;
                void Capture(RemoteConnectionStateArgs args)
                {
                    if (args.ConnectionState == RemoteConnectionState.Started)
                    {
                        assignedMultipassId = args.ConnectionId;
                    }
                }

                Multipass.OnRemoteConnectionState += Capture;
                try
                {
                    route.EmitRemoteState(RemoteConnectionState.Started, transportConnectionId);
                }
                finally
                {
                    Multipass.OnRemoteConnectionState -= Capture;
                }

                Assert.That(assignedMultipassId, Is.GreaterThanOrEqualTo(0), "Expected Multipass to assign a MultipassId.");
                return assignedMultipassId;
            }

            public void SimulateServerAuthenticatedConnection(NetworkConnection connection)
            {
                MethodInfo method = typeof(FishNetConnectionDriver).GetMethod(
                    "OnAuthenticationResult",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                method.Invoke(Driver, new object[] { connection, true });
            }

            public void Dispose()
            {
                Object.DestroyImmediate(_root);
            }

            private static void SetAutoProperty(object target, string propertyName, object value)
            {
                PropertyInfo prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(target, value);
                    return;
                }

                FieldInfo backing = target.GetType().GetField("<" + propertyName + ">k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
                backing?.SetValue(target, value);
            }
        }

        private sealed class AllowAllAuthorizer : IRemoteConnectionAuthorizer
        {
            public OperationResult AuthorizeRemoteUser(PlatformUserId userId) => OperationResult.Success();
        }

        private sealed class DelegateRemoteIdentityResolver : IFishNetRemoteIdentityResolver
        {
            private readonly Func<NetworkConnection, Transport, OperationResult<PlatformUserId>> _resolver;

            public DelegateRemoteIdentityResolver(
                bool isPlatformAuthenticated,
                Func<NetworkConnection, Transport, OperationResult<PlatformUserId>> resolver)
            {
                IsPlatformAuthenticated = isPlatformAuthenticated;
                _resolver = resolver;
            }

            public bool IsPlatformAuthenticated { get; }

            public OperationResult<PlatformUserId> ResolveRemoteUser(NetworkConnection connection, Transport transport)
            {
                return _resolver(connection, transport);
            }
        }

        private sealed class StubFishNetTransport : Transport
        {
            private ServerManager _serverManager;
            private ClientManager _clientManager;
            private LocalConnectionState _serverState = LocalConnectionState.Stopped;
            private LocalConnectionState _clientState = LocalConnectionState.Stopped;
            private string _clientAddress = string.Empty;
            private ushort _port;

            public Dictionary<int, string> RemoteAddresses { get; } = new Dictionary<int, string>();
            public List<int> StoppedRemoteConnectionIds { get; } = new List<int>();
            public int StartServerCalls { get; private set; }
            public int StartClientCalls { get; private set; }
            public int StopServerCalls { get; private set; }
            public int StopClientCalls { get; private set; }
            public string LastClientAddress => _clientAddress;
            public ushort LastPort => _port;

            public void BindManagers(ServerManager serverManager, ClientManager clientManager)
            {
                _serverManager = serverManager;
                _clientManager = clientManager;
            }

            public override event Action<ClientConnectionStateArgs> OnClientConnectionState;
            public override event Action<ServerConnectionStateArgs> OnServerConnectionState;
            public override event Action<RemoteConnectionStateArgs> OnRemoteConnectionState;
            public override event Action<ClientReceivedDataArgs> OnClientReceivedData;
            public override event Action<ServerReceivedDataArgs> OnServerReceivedData;

            public override string GetConnectionAddress(int connectionId)
            {
                return RemoteAddresses.TryGetValue(connectionId, out string addr) ? addr : string.Empty;
            }

            public override void SetClientAddress(string address) => _clientAddress = address ?? string.Empty;
            public override string GetClientAddress() => _clientAddress;
            public override void SetPort(ushort port) => _port = port;
            public override ushort GetPort() => _port;

            public override LocalConnectionState GetConnectionState(bool server) => server ? _serverState : _clientState;
            public override RemoteConnectionState GetConnectionState(int connectionId) => RemoteConnectionState.Stopped;

            public override bool StartConnection(bool server)
            {
                if (server)
                {
                    StartServerCalls++;
                    _serverState = LocalConnectionState.Started;
                    SetManagerStarted(_serverManager, true);
                    OnServerConnectionState?.Invoke(new ServerConnectionStateArgs(LocalConnectionState.Started, Index));
                    return true;
                }

                StartClientCalls++;
                _clientState = LocalConnectionState.Started;
                SetManagerStarted(_clientManager, true);
                SetClientConnection(_clientManager, CreateAuthenticatedConnection(0));
                OnClientConnectionState?.Invoke(new ClientConnectionStateArgs(LocalConnectionState.Started, Index));
                return true;
            }

            public override bool StopConnection(bool server)
            {
                if (server)
                {
                    StopServerCalls++;
                    _serverState = LocalConnectionState.Stopped;
                    SetManagerStarted(_serverManager, false);
                    OnServerConnectionState?.Invoke(new ServerConnectionStateArgs(LocalConnectionState.Stopped, Index));
                    return true;
                }

                StopClientCalls++;
                _clientState = LocalConnectionState.Stopped;
                SetManagerStarted(_clientManager, false);
                SetClientConnection(_clientManager, NetworkManager.EmptyConnection);
                OnClientConnectionState?.Invoke(new ClientConnectionStateArgs(LocalConnectionState.Stopped, Index));
                return true;
            }

            public override bool StopConnection(int connectionId, bool immediately)
            {
                StoppedRemoteConnectionIds.Add(connectionId);
                return true;
            }

            public override void Shutdown()
            {
                _serverState = LocalConnectionState.Stopped;
                _clientState = LocalConnectionState.Stopped;
            }

            public void SimulateUnexpectedClientDrop()
            {
                _clientState = LocalConnectionState.Stopped;
                SetManagerStarted(_clientManager, false);
                SetClientConnection(_clientManager, NetworkManager.EmptyConnection);
                OnClientConnectionState?.Invoke(new ClientConnectionStateArgs(LocalConnectionState.Stopped, Index));
            }

            public void EmitClientState(LocalConnectionState state)
            {
                OnClientConnectionState?.Invoke(new ClientConnectionStateArgs(state, Index));
            }

            public void EmitServerState(LocalConnectionState state)
            {
                OnServerConnectionState?.Invoke(new ServerConnectionStateArgs(state, Index));
            }

            public void EmitRemoteState(RemoteConnectionState state, int connectionId)
            {
                OnRemoteConnectionState?.Invoke(new RemoteConnectionStateArgs(state, connectionId, Index));
            }

            public override void HandleClientConnectionState(ClientConnectionStateArgs connectionStateArgs) { }
            public override void HandleServerConnectionState(ServerConnectionStateArgs connectionStateArgs) { }
            public override void HandleRemoteConnectionState(RemoteConnectionStateArgs connectionStateArgs) { }
            public override void SendToServer(byte channelId, ArraySegment<byte> segment) { }
            public override void SendToClient(byte channelId, ArraySegment<byte> segment, int connectionId) { }
            public override void HandleClientReceivedDataArgs(ClientReceivedDataArgs receivedDataArgs) { }
            public override void HandleServerReceivedDataArgs(ServerReceivedDataArgs receivedDataArgs) { }
            public override void IterateIncoming(bool asServer) { }
            public override void IterateOutgoing(bool asServer) { }
            public override int GetMTU(byte channel) => 1200;

            private static NetworkConnection CreateAuthenticatedConnection(int clientId)
            {
                var conn = new NetworkConnection { ClientId = clientId };
                PropertyInfo prop = typeof(NetworkConnection).GetProperty(
                    nameof(NetworkConnection.IsAuthenticated),
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(conn, true);
                }
                else
                {
                    FieldInfo backing = typeof(NetworkConnection).GetField(
                        "<IsAuthenticated>k__BackingField",
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    backing?.SetValue(conn, true);
                }

                return conn;
            }

            private static void SetManagerStarted(object manager, bool started)
            {
                if (manager == null) return;
                PropertyInfo prop = manager.GetType().GetProperty("Started", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(manager, started);
                    return;
                }

                FieldInfo backing = manager.GetType().GetField("<Started>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
                backing?.SetValue(manager, started);
            }

            private static void SetClientConnection(ClientManager manager, NetworkConnection connection)
            {
                if (manager == null) return;
                FieldInfo field = typeof(ClientManager).GetField("Connection", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (field != null)
                {
                    field.SetValue(manager, connection);
                    return;
                }

                PropertyInfo prop = typeof(ClientManager).GetProperty("Connection", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(manager, connection);
                    return;
                }

                FieldInfo backing = typeof(ClientManager).GetField("<Connection>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
                backing?.SetValue(manager, connection);
            }
        }
    }
}
#endif
