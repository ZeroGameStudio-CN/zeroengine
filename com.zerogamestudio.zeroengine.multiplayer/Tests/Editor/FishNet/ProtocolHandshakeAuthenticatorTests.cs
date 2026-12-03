#if UNITY_INCLUDE_TESTS && ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Client;
using FishNet.Managing.Logging;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Managing.Transporting;
using FishNet.Transporting;
using FishNet.Transporting.Tugboat;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.FishNet;
using Object = UnityEngine.Object;

namespace ZeroEngine.Multiplayer.Tests.FishNet
{
    public sealed class ProtocolHandshakeAuthenticatorTests
    {
        private const byte Incompatible = 1;
        private const byte WrongPassword = 2;
        private const byte InvalidTicket = 3;
        private const string Password = "test-room-password";
        private const string IssuedTicket = "test-reconnect-ticket";
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;

        private GameObject _fixture;
        private LevelLoggingConfiguration _logging;
        private NetworkManager _network;
        private HandshakeAuthenticatorProbe _authenticator;
        private DisconnectProbe _transport;
        private Wire _wire;
        private readonly List<bool> _serverResults = new();

        [SetUp]
        public void SetUp()
        {
            _serverResults.Clear();
            _fixture = new GameObject(nameof(ProtocolHandshakeAuthenticatorTests));
            _fixture.SetActive(false);
            _network = _fixture.AddComponent<NetworkManager>();
            _logging = ScriptableObject.CreateInstance<LevelLoggingConfiguration>();
            typeof(NetworkManager).GetField("_logging", PrivateInstance).SetValue(_network, _logging);

            // Use the registered FishNet delegates on stopped managers and a deterministic clock.
            var server = _fixture.AddComponent<ServerManager>();
            var client = _fixture.AddComponent<ClientManager>();
            var transport = _fixture.AddComponent<TransportManager>();
            var time = _fixture.AddComponent<TimeManager>();
            _transport = _fixture.AddComponent<DisconnectProbe>();
            transport.Transport = _transport;
            SetProperty(_network, nameof(NetworkManager.ServerManager), server);
            SetProperty(_network, nameof(NetworkManager.ClientManager), client);
            SetProperty(_network, nameof(NetworkManager.TransportManager), transport);
            SetProperty(_network, nameof(NetworkManager.TimeManager), time);
            SetProperty(server, nameof(ServerManager.NetworkManager), _network);
            SetProperty(client, nameof(ClientManager.NetworkManager), _network);
            SetProperty(time, nameof(TimeManager.NetworkManager), _network);

            _authenticator = _fixture.AddComponent<HandshakeAuthenticatorProbe>();
            _wire = new Wire(_authenticator.MatchesPassword);
            Assert.That(RoomPasswordAccess.TryCreate(Password, out var access, out var error), Is.True, error);
            _authenticator.Configure(_wire, access);
            _authenticator.InitializeOnce(_network);
            _authenticator.OnAuthenticationResult += (_, accepted) => _serverResults.Add(accepted);
        }

        [TearDown]
        public void TearDown()
        {
            if (_authenticator)
                _authenticator.ReleaseBindings();
            if (_fixture)
                Object.DestroyImmediate(_fixture);
            if (_logging)
                Object.DestroyImmediate(_logging);
        }

        [Test]
        public void ReliableHelloIsAdmittedOnceAndClearsItsDeadline()
        {
            var connection = AwaitHello(12);
            ReceiveHello(connection, ValidHello());

            Assert.That(_serverResults, Is.EqualTo(new[] { true }));
            Assert.That(_wire.Replies.Single().ReconnectTicket, Is.EqualTo(IssuedTicket));
            Assert.That(_wire.AdmissionCalls, Is.EqualTo(1));

            _authenticator.Now = 9f;
            _authenticator.Tick();
            Assert.That(_transport.Disconnected, Is.Empty);

            ReceiveHello(connection, ValidHello());
            Assert.That(_serverResults, Has.Count.EqualTo(1));
            Assert.That(_transport.Disconnected, Is.EqualTo(new[] { connection.ClientId }));
        }

        [TestCase(90, Password, "", Incompatible, 0)]
        [TestCase(91, "wrong-password", "", WrongPassword, 1)]
        [TestCase(91, Password, "rejected-ticket", InvalidTicket, 1)]
        public void HelloRejectionIsReportedAndKeepsItsWireCode(
            int protocol, string password, string ticket, byte rejection, int admissionCalls)
        {
            ReceiveHello(AwaitHello(20), new Hello { Protocol = protocol, Password = password, Ticket = ticket });

            Assert.That(_serverResults, Is.EqualTo(new[] { false }));
            Assert.That(_wire.AdmissionCalls, Is.EqualTo(admissionCalls));
            var reply = _wire.Replies.Single();
            Assert.That(reply.RejectionCode, Is.EqualTo(rejection));
            Assert.That(reply.ReconnectTicket, Is.Empty);
        }

        [Test]
        public void UnreliableHelloDoesNotEnterAdmissionPolicy()
        {
            var connection = AwaitHello(24);
            ReceiveHello(connection, ValidHello(), Channel.Unreliable);

            Assert.That(_wire.AdmissionCalls, Is.Zero);
            Assert.That(_wire.Replies, Is.Empty);
            Assert.That(_serverResults, Is.Empty);
            Assert.That(_transport.Disconnected, Is.EqualTo(new[] { connection.ClientId }));
        }

        [Test]
        public void HelloDeadlineDisconnectsOnlyTheUnansweredConnection()
        {
            var answered = AwaitHello(31);
            var waiting = AwaitHello(32);
            ReceiveHello(answered, ValidHello());
            _authenticator.Now = 7.9f;
            _authenticator.Tick();
            Assert.That(_transport.Disconnected, Is.Empty);

            _authenticator.Now = 8f;
            _authenticator.Tick();
            _authenticator.Tick();
            Assert.That(_transport.Disconnected, Is.EqualTo(new[] { waiting.ClientId }));
            Assert.That(_serverResults, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void RemoteStopClearsPendingHello()
        {
            var connection = AwaitHello(43);
            var handler = (Action<NetworkConnection, RemoteConnectionStateArgs>)
                ReadField(_network.ServerManager, nameof(ServerManager.OnRemoteConnectionState));
            handler(connection, new RemoteConnectionStateArgs(RemoteConnectionState.Stopped, connection.ClientId, 0));

            _authenticator.Now = 9f;
            _authenticator.Tick();
            Assert.That(_transport.Disconnected, Is.Empty);
        }

        [Test]
        public void ClientUsesOnlyTicketsFromAcceptedCompatibleReliableReplies()
        {
            var handler = (Action<Reply, Channel>)Handlers(_network.ClientManager).Single();
            handler(new Reply { Protocol = 91, Accepted = true, Ticket = "unreliable" }, Channel.Unreliable);
            handler(new Reply { Protocol = 90, Accepted = true, Ticket = "incompatible" }, Channel.Reliable);
            handler(new Reply { Protocol = 91, Accepted = true, Ticket = IssuedTicket }, Channel.Reliable);
            handler(new Reply { Protocol = 91, Rejection = InvalidTicket, Ticket = "rejected" }, Channel.Reliable);

            Assert.That(_authenticator.ClientResults, Is.EqualTo(new[]
            {
                (false, Incompatible), (true, (byte)0), (false, InvalidTicket)
            }));
            var stateHandler = (Action<ClientConnectionStateArgs>)
                ReadField(_network.ClientManager, nameof(ClientManager.OnClientConnectionState));
            stateHandler(new ClientConnectionStateArgs(LocalConnectionState.Started, 0));
            Assert.That(_wire.Hellos.Single().Ticket, Is.EqualTo(IssuedTicket));
        }

        [Test]
        public void ReleaseUnregistersBroadcastAndConnectionCallbacks()
        {
            _authenticator.InitializeOnce(_network);
            Assert.That(Handlers(_network.ServerManager), Has.Length.EqualTo(1));
            Assert.That(Handlers(_network.ClientManager), Has.Length.EqualTo(1));

            _authenticator.ReleaseBindings();
            Assert.That(Handlers(_network.ServerManager), Is.Empty);
            Assert.That(Handlers(_network.ClientManager), Is.Empty);
            Assert.That(ReadField(_network.ClientManager, nameof(ClientManager.OnClientConnectionState)), Is.Null);
            Assert.That(ReadField(_network.ServerManager, nameof(ServerManager.OnRemoteConnectionState)), Is.Null);
        }

        private NetworkConnection AwaitHello(int id)
        {
            var connection = new NetworkConnection { ClientId = id };
            SetProperty(connection, nameof(NetworkConnection.NetworkManager), _network);
            _network.ServerManager.Clients.Add(id, connection);
            _authenticator.OnRemoteConnection(connection);
            return connection;
        }

        private void ReceiveHello(NetworkConnection connection, Hello value, Channel channel = Channel.Reliable) =>
            ((Action<NetworkConnection, Hello, Channel>)Handlers(_network.ServerManager).Single())(connection, value, channel);

        private static Hello ValidHello() => new() { Protocol = 91, Password = Password, Ticket = string.Empty };

        private static void SetProperty(object target, string name, object value) =>
            target.GetType().GetProperty(name).SetValue(target, value);

        private static object ReadField(object target, string name) =>
            target.GetType().GetField(name, PrivateInstance).GetValue(target);

        private static Delegate[] Handlers(object manager)
        {
            var registered = (IDictionary)ReadField(manager, "_broadcastHandlers");
            return registered.Values.Cast<object>()
                .SelectMany(handler => ((IList)ReadField(handler, "_handlers")).OfType<Delegate>())
                .ToArray();
        }

        public struct Hello : IBroadcast
        {
            public int Protocol;
            public string Password;
            public string Ticket;
        }

        public struct Reply : IBroadcast
        {
            public int Protocol;
            public bool Accepted;
            public byte Rejection;
            public string Ticket;
        }

        private sealed class Wire : IProtocolHandshakeWire<Hello, Reply, int>, IProtocolCompatibilityValidator<int>
        {
            private readonly Func<string, bool> _matchesPassword;
            internal int AdmissionCalls { get; private set; }
            internal List<Hello> Hellos { get; } = new();
            internal List<ProtocolHandshakeReply<int>> Replies { get; } = new();

            internal Wire(Func<string, bool> matchesPassword) => _matchesPassword = matchesPassword;

            public IProtocolCompatibilityValidator<int> Compatibility => this;
            public int LocalDescriptor => 91;
            public int DescribeHello(Hello hello) => hello.Protocol;
            public byte Validate(int client, int server) => client == server ? (byte)0 : Incompatible;

            public Hello CreateHello(string ticket)
            {
                var hello = ValidHello();
                hello.Ticket = ticket;
                Hellos.Add(hello);
                return hello;
            }

            public ProtocolHandshakeAdmission AdmitPeer(NetworkConnection connection, Hello hello)
            {
                AdmissionCalls++;
                if (!_matchesPassword(hello.Password))
                    return ProtocolHandshakeAdmission.Reject(WrongPassword);
                if (!string.IsNullOrEmpty(hello.Ticket) && hello.Ticket != IssuedTicket)
                    return ProtocolHandshakeAdmission.Reject(InvalidTicket);
                return ProtocolHandshakeAdmission.Accept(IssuedTicket);
            }

            public Reply CreateReply(byte rejectionCode, string reconnectTicket)
            {
                var reply = new Reply
                {
                    Protocol = LocalDescriptor,
                    Accepted = rejectionCode == 0,
                    Rejection = rejectionCode,
                    Ticket = reconnectTicket
                };
                Replies.Add(ReadReply(reply));
                return reply;
            }

            public ProtocolHandshakeReply<int> ReadReply(Reply reply) =>
                new(reply.Accepted, reply.Rejection, reply.Protocol, reply.Ticket);
        }
    }

    internal sealed class HandshakeAuthenticatorProbe : ProtocolHandshakeAuthenticator
    {
        private IProtocolHandshakeWire<ProtocolHandshakeAuthenticatorTests.Hello, ProtocolHandshakeAuthenticatorTests.Reply, int> _wire;
        internal float Now { get; set; }
        internal List<(bool Accepted, byte Rejection)> ClientResults { get; } = new();
        protected override float Realtime => Now;

        internal void Configure(
            IProtocolHandshakeWire<ProtocolHandshakeAuthenticatorTests.Hello, ProtocolHandshakeAuthenticatorTests.Reply, int> wire,
            RoomPasswordAccess password)
        {
            _wire = wire;
            HostPasswordAccess = password;
        }

        internal bool MatchesPassword(string password) => CheckRoomPassword(password);
        internal void Tick() => Update();
        internal void ReleaseBindings() => OnDestroy();
        protected override void BindWire() => BindBroadcasts(_wire);
        protected override void ReportClientResult(bool accepted, byte rejectionCode) =>
            ClientResults.Add((accepted, rejectionCode));
    }

    internal sealed class DisconnectProbe : Tugboat
    {
        internal List<int> Disconnected { get; } = new();

        public override bool StopConnection(int connectionId, bool immediately)
        {
            Disconnected.Add(connectionId);
            return true;
        }
    }
}
#endif
