#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using FishNet.Authenticating;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using UnityEngine;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Session;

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
        private readonly Dictionary<int, PresenceCapabilities> _connectionPresenceCapabilities = new();
        private Action _sendHello;
        private Action _unbindBroadcasts;
        private string _cachedReconnectTicket = string.Empty;
        private Func<NetworkConnection, OperationResult<PlatformUserId>> _peerUserResolver;

        protected RoomPasswordAccess HostPasswordAccess { get; set; }
        protected HostKickedPeerGuard KickedPeerGuard { get; private set; }
        protected virtual float HelloTimeoutSeconds => 8f;
        protected virtual float Realtime => Time.realtimeSinceStartup;

        public byte LastClientRejectionCode { get; private set; }
        public PresenceCapabilities LocalNegotiatedPresenceCapabilities { get; private set; }

        public override event Action<NetworkConnection, bool> OnAuthenticationResult;
        public event Action<bool, byte> ClientHandshakeEvaluated;
        public event Action<int, PresenceCapabilities> ConnectionPresenceCapabilitiesNegotiated;
        public event Action<PresenceCapabilities> LocalPresenceCapabilitiesNegotiated;

        public void ConfigureKickedPeerGuard(
            HostKickedPeerGuard guard,
            Func<NetworkConnection, OperationResult<PlatformUserId>> peerUserResolver = null)
        {
            KickedPeerGuard = guard;
            _peerUserResolver = peerUserResolver;
        }

        public bool TryGetNegotiatedPresenceCapabilities(int clientId, out PresenceCapabilities capabilities)
        {
            return _connectionPresenceCapabilities.TryGetValue(clientId, out capabilities);
        }

        public static bool EvaluateGuardAdmission(
            HostKickedPeerGuard guard,
            PlatformUserId userId,
            out byte rejectionCode)
        {
            rejectionCode = 0;
            if (guard == null)
            {
                return true;
            }

            HandshakeRejectionCode code = guard.EvaluateHandshakeRejection(userId);
            if (code == HandshakeRejectionCode.None)
            {
                return true;
            }

            rejectionCode = (byte)code;
            return false;
        }

        public static bool ShouldBypassGuardForLocalClient(
            bool clientManagerStarted,
            bool localConnectionValid,
            int localClientId,
            int candidateClientId)
        {
            return clientManagerStarted && localConnectionValid &&
                   localClientId >= 0 && localClientId == candidateClientId;
        }

        public static MultiplayerErrorCode MapRejectionToErrorCode(byte rejectionCode)
        {
            switch ((HandshakeRejectionCode)rejectionCode)
            {
                case HandshakeRejectionCode.None:
                    return MultiplayerErrorCode.None;
                case HandshakeRejectionCode.KickedByHost:
                    return MultiplayerErrorCode.KickedByHost;
                case HandshakeRejectionCode.RoomDisbanded:
                    return MultiplayerErrorCode.RoomDisbanded;
                case HandshakeRejectionCode.MissingRequiredCapability:
                    return MultiplayerErrorCode.PresenceCapabilityMismatch;
                case HandshakeRejectionCode.ProtocolMajorMismatch:
                    return MultiplayerErrorCode.ProtocolMismatch;
                case HandshakeRejectionCode.BuildMismatch:
                    return MultiplayerErrorCode.BuildMismatch;
                case HandshakeRejectionCode.ContentFingerprintMismatch:
                case HandshakeRejectionCode.MissingRequiredContentDomain:
                    return MultiplayerErrorCode.ContentMismatch;
                default:
                    return MultiplayerErrorCode.IdentityRejected;
            }
        }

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

                byte guardRejection = EvaluateServerGuardRejection(connection);
                byte rejection = guardRejection != 0
                    ? guardRejection
                    : compatibility.Validate(wire.DescribeHello(hello), wire.LocalDescriptor);
                var admission = rejection == 0
                    ? wire.AdmitPeer(connection, hello)
                    : ProtocolHandshakeAdmission.Reject(rejection);
                if (!admission.Accepted && admission.RejectionCode == 0)
                {
                    connection.Disconnect(immediately: true);
                    return;
                }

                if (admission.Accepted)
                {
                    PresenceCapabilities negotiated = ResolvePresenceCapabilities(compatibility, wire.LocalDescriptor);
                    _connectionPresenceCapabilities[connection.ClientId] = negotiated;
                    ConnectionPresenceCapabilitiesNegotiated?.Invoke(connection.ClientId, negotiated);
                }
                else
                {
                    _connectionPresenceCapabilities.Remove(connection.ClientId);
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
                LastClientRejectionCode = accepted ? (byte)0 : rejection;
                if (accepted)
                {
                    if (!string.IsNullOrWhiteSpace(reply.ReconnectTicket))
                        _cachedReconnectTicket = reply.ReconnectTicket;
                    LocalNegotiatedPresenceCapabilities = ResolvePresenceCapabilities(compatibility, wire.LocalDescriptor);
                    LocalPresenceCapabilitiesNegotiated?.Invoke(LocalNegotiatedPresenceCapabilities);
                }
                else
                {
                    ResetLocalNegotiatedPresenceCapabilities();
                }

                ClientHandshakeEvaluated?.Invoke(accepted, rejection);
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

        protected void ResetLocalNegotiatedPresenceCapabilities()
        {
            if (LocalNegotiatedPresenceCapabilities != PresenceCapabilities.None)
            {
                LocalNegotiatedPresenceCapabilities = PresenceCapabilities.None;
                LocalPresenceCapabilitiesNegotiated?.Invoke(PresenceCapabilities.None);
            }
        }

        protected virtual bool PrepareAdmission(NetworkConnection connection) => true;
        protected virtual void OnClientStarted() { }
        protected abstract void ReportClientResult(bool accepted, byte rejectionCode);

        private void HandleClientConnectionState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Stopping ||
                args.ConnectionState == LocalConnectionState.Stopped)
            {
                ResetLocalNegotiatedPresenceCapabilities();
                return;
            }

            if (args.ConnectionState != LocalConnectionState.Started) return;
            ResetLocalNegotiatedPresenceCapabilities();
            OnClientStarted();
            _sendHello();
        }

        private void HandleRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped && connection != null)
            {
                _helloDeadlines.Remove(connection.ClientId);
                _connectionPresenceCapabilities.Remove(connection.ClientId);
            }
        }

        private byte EvaluateServerGuardRejection(NetworkConnection connection)
        {
            if (KickedPeerGuard == null)
            {
                return 0;
            }

            // Never kick the ListenHost local client connection via the remote guard.
            // Require ClientManager.Started && Connection.IsValid so DedicatedServer never exempts
            // a remote peer matching an unstarted/default ClientManager.Connection.
            if (NetworkManager != null && NetworkManager.ClientManager != null &&
                NetworkManager.ClientManager.Connection != null &&
                ShouldBypassGuardForLocalClient(
                    NetworkManager.ClientManager.Started,
                    NetworkManager.ClientManager.Connection.IsValid,
                    NetworkManager.ClientManager.Connection.ClientId,
                    connection.ClientId))
            {
                return 0;
            }

            if (KickedPeerGuard.IsSessionDisbanded)
            {
                return (byte)HandshakeRejectionCode.RoomDisbanded;
            }

            if (_peerUserResolver == null)
            {
                return 0;
            }

            OperationResult<PlatformUserId> resolved;
            try
            {
                resolved = _peerUserResolver(connection);
            }
            catch
            {
                return 0;
            }

            if (!resolved.Succeeded || resolved.Value.IsEmpty)
            {
                return 0;
            }

            EvaluateGuardAdmission(KickedPeerGuard, resolved.Value, out byte rejection);
            return rejection;
        }

        private static PresenceCapabilities ResolvePresenceCapabilities<TDescriptor>(
            IProtocolCompatibilityValidator<TDescriptor> compatibility,
            TDescriptor localDescriptor)
        {
            if (compatibility is StructuredProtocolCompatibilityValidator structuredValidator &&
                localDescriptor is StructuredHandshakeDescriptor structuredLocal)
            {
                return structuredValidator.ResolveEffectivePresenceCapabilities(structuredLocal);
            }

            return PresenceCapabilities.None;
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
            _connectionPresenceCapabilities.Clear();
            ResetLocalNegotiatedPresenceCapabilities();
            LastClientRejectionCode = 0;
            ClearCachedReconnectTicket();
            HostPasswordAccess = default;
            _sendHello = null;
            _unbindBroadcasts = null;
        }
    }
}
#endif
