#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using FishNet.Connection;
using FishNet.Transporting;
using UnityEngine;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>
    /// Optional pluggable remote-identity resolver for non-Steam transports (LAN, Relay, EOS, DedicatedServer).
    /// </summary>
    public interface IFishNetRemoteIdentityResolver
    {
        bool IsPlatformAuthenticated { get; }

        OperationResult<PlatformUserId> ResolveRemoteUser(
            NetworkConnection connection,
            Transport transport);
    }

    public sealed class FishNetIdentityBridge : MonoBehaviour
    {
        [SerializeField] private TransportMode transportMode = TransportMode.LocalDirect;
        [SerializeField] private string localDevelopmentRemoteUserId = "local-client";
        [SerializeField] private bool logUntrustedLocalIdentity = true;

        private bool _loggedUntrustedIdentity;
        private Func<NetworkConnection, string> _localDevelopmentUserIdResolver;
        private Func<NetworkConnection, string> _relayUserIdResolver;
        private IFishNetRemoteIdentityResolver _remoteIdentityResolver;

        public TransportMode TransportMode => transportMode;
        public bool IsPlatformAuthenticated =>
            _remoteIdentityResolver != null
                ? _remoteIdentityResolver.IsPlatformAuthenticated
                : (transportMode == TransportMode.SteamP2P || transportMode == TransportMode.Relay);

        public void Configure(TransportMode mode, string localRemoteUserId)
        {
            Configure(mode, localRemoteUserId, null);
        }

        public void Configure(
            TransportMode mode,
            string localRemoteUserId,
            Func<NetworkConnection, string> localRemoteUserIdResolver)
        {
            transportMode = mode;
            localDevelopmentRemoteUserId = localRemoteUserId ?? string.Empty;
            _localDevelopmentUserIdResolver = localRemoteUserIdResolver;
            _relayUserIdResolver = null;
            _remoteIdentityResolver = null;
            _loggedUntrustedIdentity = false;
        }

        public void SetLocalDevelopmentUserIdResolver(Func<NetworkConnection, string> resolver)
        {
            _localDevelopmentUserIdResolver = resolver;
        }

        public void SetRelayUserIdResolver(Func<NetworkConnection, string> resolver)
        {
            _relayUserIdResolver = resolver;
        }

        public void SetRemoteIdentityResolver(IFishNetRemoteIdentityResolver resolver)
        {
            _remoteIdentityResolver = resolver;
            _loggedUntrustedIdentity = false;
        }

        public OperationResult<PlatformUserId> ResolveRemoteUser(
            NetworkConnection connection,
            Transport transport)
        {
            if (connection == null || transport == null || connection.ClientId < 0)
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.identity_context_invalid");
            }

            if (_remoteIdentityResolver != null)
            {
                return ResolveWithCustomResolver(connection, transport);
            }

            if (transportMode == TransportMode.Relay)
            {
                return ResolveRelayUser(connection);
            }

            string connectionAddress;
            try
            {
                connectionAddress = transport.GetConnectionAddress(connection.ClientId);
            }
            catch (Exception exception)
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.identity_address_failed",
                    exception.GetType().Name);
            }

            return transportMode == TransportMode.SteamP2P
                ? ResolveSteamUser(connectionAddress)
                : ResolveLocalDirectUser(connection, connectionAddress);
        }

        private OperationResult<PlatformUserId> ResolveWithCustomResolver(
            NetworkConnection connection,
            Transport transport)
        {
            try
            {
                OperationResult<PlatformUserId> custom = _remoteIdentityResolver.ResolveRemoteUser(connection, transport);
                if (!custom.Succeeded)
                {
                    return custom;
                }

                string normalized = custom.Value.Value == null ? string.Empty : custom.Value.Value.Trim();
                if (string.IsNullOrEmpty(normalized))
                {
                    return OperationResult<PlatformUserId>.Failure(
                        MultiplayerErrorCode.IdentityRejected,
                        "multiplayer.fishnet.custom_identity_missing");
                }

                return OperationResult<PlatformUserId>.Success(new PlatformUserId(normalized));
            }
            catch (Exception exception)
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.custom_identity_resolver_failed",
                    exception.GetType().Name);
            }
        }

        private OperationResult<PlatformUserId> ResolveRelayUser(NetworkConnection connection)
        {
            if (_relayUserIdResolver == null)
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.relay_identity_resolver_missing");
            }

            string resolvedRelayIdentity;
            try
            {
                resolvedRelayIdentity = _relayUserIdResolver(connection);
            }
            catch (Exception exception)
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.relay_identity_resolver_failed",
                    exception.GetType().Name);
            }

            if (string.IsNullOrWhiteSpace(resolvedRelayIdentity))
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.relay_identity_missing");
            }

            return OperationResult<PlatformUserId>.Success(
                new PlatformUserId(resolvedRelayIdentity.Trim()));
        }

        private static OperationResult<PlatformUserId> ResolveSteamUser(string connectionAddress)
        {
            ulong steamId;
            if (string.IsNullOrWhiteSpace(connectionAddress) ||
                !ulong.TryParse(connectionAddress, out steamId) || steamId == 0)
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.steam_identity_invalid");
            }

            return OperationResult<PlatformUserId>.Success(
                new PlatformUserId(steamId.ToString()));
        }

        private OperationResult<PlatformUserId> ResolveLocalDirectUser(
            NetworkConnection connection,
            string connectionAddress)
        {
            string localIdentity;
            if (_localDevelopmentUserIdResolver != null)
            {
                string resolvedCustomIdentity;
                try
                {
                    resolvedCustomIdentity = _localDevelopmentUserIdResolver(connection);
                }
                catch (Exception exception)
                {
                    return OperationResult<PlatformUserId>.Failure(
                        MultiplayerErrorCode.IdentityRejected,
                        "multiplayer.fishnet.local_identity_resolver_failed",
                        exception.GetType().Name);
                }

                if (string.IsNullOrWhiteSpace(resolvedCustomIdentity))
                {
                    return OperationResult<PlatformUserId>.Failure(
                        MultiplayerErrorCode.IdentityRejected,
                        "multiplayer.fishnet.local_identity_missing");
                }

                localIdentity = resolvedCustomIdentity.Trim();
            }
            else
            {
                localIdentity = string.IsNullOrWhiteSpace(localDevelopmentRemoteUserId)
                    ? "local:" + (connectionAddress ?? string.Empty)
                    : localDevelopmentRemoteUserId.Trim();
            }

            if (string.IsNullOrWhiteSpace(localIdentity) || string.Equals(localIdentity, "local:", StringComparison.Ordinal))
            {
                return OperationResult<PlatformUserId>.Failure(
                    MultiplayerErrorCode.IdentityRejected,
                    "multiplayer.fishnet.local_identity_missing");
            }

            if (logUntrustedLocalIdentity && !_loggedUntrustedIdentity)
            {
                _loggedUntrustedIdentity = true;
                Debug.LogWarning(
                    "[ZeroEngine.Multiplayer] LocalDirect identity is an explicit development identity and is not platform authenticated.",
                    this);
            }

            return OperationResult<PlatformUserId>.Success(new PlatformUserId(localIdentity));
        }
    }
}
#endif
