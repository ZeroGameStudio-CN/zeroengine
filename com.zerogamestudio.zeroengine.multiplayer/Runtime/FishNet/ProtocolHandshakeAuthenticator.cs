#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using FishNet.Authenticating;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using UnityEngine;

namespace ZeroEngine.Multiplayer.FishNet
{
    public interface IProtocolCompatibilityValidator<TDescriptor>
    {
        // Zero accepts; other values are the consumer's stable wire rejection codes.
        byte Validate(TDescriptor client, TDescriptor server);
    }

    public readonly struct ProtocolHandshakeAdmission
    {
        private ProtocolHandshakeAdmission(bool accepted, byte rejectionCode, string reconnectTicket)
        {
            Accepted = accepted;
            RejectionCode = rejectionCode;
            ReconnectTicket = reconnectTicket ?? string.Empty;
        }

        public bool Accepted { get; }
        public byte RejectionCode { get; }
        public string ReconnectTicket { get; }

        public static ProtocolHandshakeAdmission Accept(string reconnectTicket = null) =>
            new(true, 0, reconnectTicket);

        public static ProtocolHandshakeAdmission Reject(byte rejectionCode)
        {
            if (rejectionCode == 0) throw new ArgumentOutOfRangeException(nameof(rejectionCode));
            return new ProtocolHandshakeAdmission(false, rejectionCode, null);
        }
    }

    public readonly struct ProtocolHandshakeReply<TDescriptor>
    {
        public ProtocolHandshakeReply(bool accepted, byte rejectionCode, TDescriptor descriptor, string reconnectTicket)
        {
            Accepted = accepted;
            RejectionCode = rejectionCode;
            Descriptor = descriptor;
            ReconnectTicket = reconnectTicket;
        }

        public bool Accepted { get; }
        public byte RejectionCode { get; }
        public TDescriptor Descriptor { get; }
        public string ReconnectTicket { get; }
    }

    /// <summary>Maps the consumer's concrete FishNet broadcasts without changing their wire identities.</summary>
    public interface IProtocolHandshakeWire<THello, TReply, TDescriptor>
        where THello : struct, IBroadcast
        where TReply : struct, IBroadcast
    {
        IProtocolCompatibilityValidator<TDescriptor> Compatibility { get; }
        TDescriptor LocalDescriptor { get; }
        THello CreateHello(string reconnectTicket);
        TDescriptor DescribeHello(THello hello);
        ProtocolHandshakeAdmission AdmitPeer(NetworkConnection connection, THello hello);
        TReply CreateReply(byte rejectionCode, string reconnectTicket);
        ProtocolHandshakeReply<TDescriptor> ReadReply(TReply reply);
    }

    /// <summary>Owns reliable handshake, unauthenticated connection deadlines, and the client ticket cache.</summary>
    public abstract class ProtocolHandshakeAuthenticator : Authenticator
    {
        private readonly Dictionary<int, float> _helloDeadlines = new();
        private Action _sendHello;
        private Action _unbindBroadcasts;
        private string _cachedReconnectTicket = string.Empty;

        protected RoomPasswordAccess HostPasswordAccess { get; set; }
        protected virtual float HelloTimeoutSeconds => 8f;
        protected virtual float Realtime => Time.realtimeSinceStartup;

        public override event Action<NetworkConnection, bool> OnAuthenticationResult;

        public sealed override void InitializeOnce(NetworkManager networkManager)
        {
            if (Initialized) return;
            base.InitializeOnce(networkManager);
            BindWire();
            if (_sendHello == null) throw new InvalidOperationException("A protocol wire adapter is required.");
            NetworkManager.ClientManager.OnClientConnectionState += HandleClientConnectionState;
            NetworkManager.ServerManager.OnRemoteConnectionState += HandleRemoteConnectionState;
        }

        protected abstract void BindWire();

        protected void BindBroadcasts<THello, TReply, TDescriptor>(IProtocolHandshakeWire<THello, TReply, TDescriptor> wire)
            where THello : struct, IBroadcast
            where TReply : struct, IBroadcast
        {
            if (wire == null) throw new ArgumentNullException(nameof(wire));
            if (_sendHello != null) throw new InvalidOperationException("The protocol wire adapter is already registered.");
            var compatibility = wire.Compatibility
                ?? throw new InvalidOperationException("A protocol compatibility validator is required.");

            void ReceiveHello(NetworkConnection connection, THello hello, Channel channel)
            {
                if (connection == null || !connection.IsValid || connection.IsAuthenticated
                    || channel != Channel.Reliable || !_helloDeadlines.Remove(connection.ClientId)
                    || !PrepareAdmission(connection))
                {
                    connection?.Disconnect(immediately: true);
                    return;
                }

                byte rejection = compatibility.Validate(wire.DescribeHello(hello), wire.LocalDescriptor);
                var admission = rejection == 0
                    ? wire.AdmitPeer(connection, hello)
                    : ProtocolHandshakeAdmission.Reject(rejection);
                if (!admission.Accepted && admission.RejectionCode == 0)
                {
                    connection.Disconnect(immediately: true);
                    return;
                }

                TReply response = wire.CreateReply(admission.RejectionCode, admission.ReconnectTicket);
                NetworkManager.ServerManager.Broadcast(connection, response, requireAuthenticated: false,
                    channel: Channel.Reliable);
                OnAuthenticationResult?.Invoke(connection, admission.Accepted);
            }

            void ReceiveReply(TReply message, Channel channel)
            {
                if (channel != Channel.Reliable) return;
                var reply = wire.ReadReply(message);
                byte rejection = reply.RejectionCode;
                if (rejection == 0)
                    rejection = compatibility.Validate(wire.LocalDescriptor, reply.Descriptor);
                bool accepted = reply.Accepted && rejection == 0;
                if (accepted && !string.IsNullOrWhiteSpace(reply.ReconnectTicket))
                    _cachedReconnectTicket = reply.ReconnectTicket;
                ReportClientResult(accepted, rejection);
            }

            Action<NetworkConnection, THello, Channel> helloHandler = ReceiveHello;
            Action<TReply, Channel> replyHandler = ReceiveReply;
            NetworkManager.ServerManager.RegisterBroadcast(helloHandler, requireAuthentication: false);
            try { NetworkManager.ClientManager.RegisterBroadcast(replyHandler); }
            catch
            {
                NetworkManager.ServerManager.UnregisterBroadcast(helloHandler);
                throw;
            }

            _sendHello = () => NetworkManager.ClientManager.Broadcast(wire.CreateHello(_cachedReconnectTicket), Channel.Reliable);
            _unbindBroadcasts = () =>
            {
                NetworkManager.ServerManager.UnregisterBroadcast(helloHandler);
                NetworkManager.ClientManager.UnregisterBroadcast(replyHandler);
            };
        }

        public sealed override void OnRemoteConnection(NetworkConnection connection)
        {
            if (connection != null && connection.IsValid && !connection.IsAuthenticated)
                _helloDeadlines[connection.ClientId] = Realtime + HelloTimeoutSeconds;
        }

        protected bool CheckRoomPassword(string password) => HostPasswordAccess.Matches(password);

        protected void ClearCachedReconnectTicket() => _cachedReconnectTicket = string.Empty;

        protected virtual bool PrepareAdmission(NetworkConnection connection) => true;
        protected virtual void OnClientStarted() { }
        protected abstract void ReportClientResult(bool accepted, byte rejectionCode);

        private void HandleClientConnectionState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Started) return;
            OnClientStarted();
            _sendHello();
        }

        private void HandleRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped && connection != null)
                _helloDeadlines.Remove(connection.ClientId);
        }

        protected virtual void Update()
        {
            if (_helloDeadlines.Count == 0 || NetworkManager == null) return;
            float now = Realtime;
            int timedOut = -1;
            foreach (var pending in _helloDeadlines)
            {
                if (now < pending.Value) continue;
                timedOut = pending.Key;
                break;
            }

            if (timedOut < 0) return;
            _helloDeadlines.Remove(timedOut);
            if (NetworkManager.ServerManager.Clients.TryGetValue(timedOut, out NetworkConnection connection))
                connection.Disconnect(immediately: true);
        }

        protected virtual void OnDestroy()
        {
            if (NetworkManager != null)
            {
                NetworkManager.ClientManager.OnClientConnectionState -= HandleClientConnectionState;
                NetworkManager.ServerManager.OnRemoteConnectionState -= HandleRemoteConnectionState;
                _unbindBroadcasts?.Invoke();
            }
            _helloDeadlines.Clear();
            ClearCachedReconnectTicket();
            HostPasswordAccess = default;
            _sendHello = null;
            _unbindBroadcasts = null;
        }
    }
}
#endif
