using System;

namespace ZeroEngine.Multiplayer.Local
{
    public enum LocalMultiplayerRole
    {
        None,
        Host,
        Client
    }

    public sealed class LocalDevelopmentRoomOptions
    {
        public LocalDevelopmentRoomOptions(
            LocalMultiplayerRole role,
            string address,
            ushort port,
            RoomId roomId,
            SessionId sessionId,
            long sessionGeneration,
            PlatformUser localUser,
            PlatformUser hostUser,
            PlatformUser expectedRemoteUser,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            int maxMembers,
            RoomVisibility visibility,
            bool exitOnReady = false)
            : this(
                role,
                address,
                port,
                roomId,
                sessionId,
                sessionGeneration,
                localUser,
                hostUser,
                expectedRemoteUser,
                compatibility,
                protocolVersion,
                maxMembers,
                visibility,
                exitOnReady,
                string.Empty,
                SessionTopology.ListenHost,
                false)
        {
        }

        private LocalDevelopmentRoomOptions(
            LocalMultiplayerRole role,
            string address,
            ushort port,
            RoomId roomId,
            SessionId sessionId,
            long sessionGeneration,
            PlatformUser localUser,
            PlatformUser hostUser,
            PlatformUser expectedRemoteUser,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            int maxMembers,
            RoomVisibility visibility,
            bool exitOnReady,
            string roomCode,
            SessionTopology topology,
            bool allowDynamicRoomDiscovery)
        {
            Role = role;
            Address = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
            Port = port;
            RoomId = roomId;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration;
            LocalUser = localUser;
            HostUser = hostUser;
            ExpectedRemoteUser = expectedRemoteUser;
            Compatibility = compatibility;
            ProtocolVersion = protocolVersion ?? string.Empty;
            MaxMembers = maxMembers;
            Visibility = visibility;
            ExitOnReady = exitOnReady;
            RoomCode = roomCode == null ? string.Empty : roomCode.Trim();
            Topology = topology;
            AllowDynamicRoomDiscovery = allowDynamicRoomDiscovery;
        }

        public LocalMultiplayerRole Role { get; }
        public string Address { get; }
        public ushort Port { get; }
        public RoomId RoomId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
        public PlatformUser LocalUser { get; }
        public PlatformUser HostUser { get; }
        public PlatformUser ExpectedRemoteUser { get; }
        public CompatibilityDescriptor Compatibility { get; }
        public string ProtocolVersion { get; }
        public int MaxMembers { get; }
        public RoomVisibility Visibility { get; }
        public bool ExitOnReady { get; }
        public string RoomCode { get; }
        public SessionTopology Topology { get; }
        public bool AllowDynamicRoomDiscovery { get; }

        /// <summary>
        /// Creates client options for discovering and joining a room purely via directory store / room code
        /// without pre-sharing RoomId, SessionId, HostUser, or endpoint.
        /// </summary>
        public static LocalDevelopmentRoomOptions CreateDiscoveryClient(
            PlatformUser localUser,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            int maxMembers = 4,
            RoomVisibility visibility = RoomVisibility.Private,
            bool exitOnReady = false)
        {
            return new LocalDevelopmentRoomOptions(
                LocalMultiplayerRole.Client,
                "127.0.0.1",
                0,
                default(RoomId),
                default(SessionId),
                1,
                localUser,
                default(PlatformUser),
                default(PlatformUser),
                compatibility,
                protocolVersion,
                maxMembers,
                visibility,
                exitOnReady,
                string.Empty,
                SessionTopology.ListenHost,
                true);
        }

        public LocalDevelopmentRoomOptions WithRoomCode(string roomCode)
        {
            return new LocalDevelopmentRoomOptions(
                Role,
                Address,
                Port,
                RoomId,
                SessionId,
                SessionGeneration,
                LocalUser,
                HostUser,
                ExpectedRemoteUser,
                Compatibility,
                ProtocolVersion,
                MaxMembers,
                Visibility,
                ExitOnReady,
                roomCode,
                Topology,
                AllowDynamicRoomDiscovery);
        }

        public LocalDevelopmentRoomOptions WithTopology(SessionTopology topology)
        {
            return new LocalDevelopmentRoomOptions(
                Role,
                Address,
                Port,
                RoomId,
                SessionId,
                SessionGeneration,
                LocalUser,
                HostUser,
                ExpectedRemoteUser,
                Compatibility,
                ProtocolVersion,
                MaxMembers,
                Visibility,
                ExitOnReady,
                RoomCode,
                topology,
                AllowDynamicRoomDiscovery);
        }

        public OperationResult Validate()
        {
            if (Role == LocalMultiplayerRole.None)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.local.role_missing");
            }

            if (AllowDynamicRoomDiscovery && Role == LocalMultiplayerRole.Client)
            {
                if (LocalUser.Id.IsEmpty)
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.local.identity_or_address_missing");
                }

                if (MaxMembers < 1 || string.IsNullOrWhiteSpace(ProtocolVersion))
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.local.room_descriptor_invalid");
                }

                return CompatibilityValidator.ValidateDescriptor(Compatibility, ProtocolVersion);
            }

            if (Port == 0 || RoomId.IsEmpty || SessionId.IsEmpty || SessionGeneration < 1)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.local.session_descriptor_invalid");
            }

            bool hostIdentityRequired = Topology != SessionTopology.DedicatedServer;
            if (LocalUser.Id.IsEmpty || (hostIdentityRequired && HostUser.Id.IsEmpty) || string.IsNullOrWhiteSpace(Address))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.local.identity_or_address_missing");
            }

            if (MaxMembers < 1 || string.IsNullOrWhiteSpace(ProtocolVersion))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.local.room_descriptor_invalid");
            }

            if (!string.IsNullOrEmpty(RoomCode) && !RoomCodeUtility.IsValid(RoomCode))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.local.room_code_invalid",
                    RoomCode);
            }

            return CompatibilityValidator.ValidateDescriptor(Compatibility, ProtocolVersion);
        }
    }
}
