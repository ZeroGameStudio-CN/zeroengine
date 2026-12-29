using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ZeroEngine.Multiplayer
{
    public readonly struct PlatformUserId : IEquatable<PlatformUserId>
    {
        public PlatformUserId(string value)
        {
            Value = value ?? string.Empty;
        }

        public string Value { get; }
        public bool IsEmpty => string.IsNullOrEmpty(Value);

        public bool Equals(PlatformUserId other)
        {
            return string.Equals(Value, other.Value, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is PlatformUserId && Equals((PlatformUserId)obj);
        }

        public override int GetHashCode()
        {
            return StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        }

        public override string ToString()
        {
            return Value ?? string.Empty;
        }

        public static bool operator ==(PlatformUserId left, PlatformUserId right) => left.Equals(right);
        public static bool operator !=(PlatformUserId left, PlatformUserId right) => !left.Equals(right);
    }

    public readonly struct RoomId : IEquatable<RoomId>
    {
        public RoomId(string value)
        {
            Value = value ?? string.Empty;
        }

        public string Value { get; }
        public bool IsEmpty => string.IsNullOrEmpty(Value);
        public bool Equals(RoomId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is RoomId && Equals((RoomId)obj);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(RoomId left, RoomId right) => left.Equals(right);
        public static bool operator !=(RoomId left, RoomId right) => !left.Equals(right);
    }

    public readonly struct SessionId : IEquatable<SessionId>
    {
        public SessionId(string value)
        {
            Value = value ?? string.Empty;
        }

        public string Value { get; }
        public bool IsEmpty => string.IsNullOrEmpty(Value);
        public bool Equals(SessionId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is SessionId && Equals((SessionId)obj);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(SessionId left, SessionId right) => left.Equals(right);
        public static bool operator !=(SessionId left, SessionId right) => !left.Equals(right);
    }

    public enum RoomVisibility
    {
        Private,
        FriendsOnly,
        Public
    }

    public enum SessionPhase
    {
        Offline,
        Initializing,
        Idle,
        CreatingRoom,
        JoiningRoom,
        InRoom,
        Connecting,
        Synchronizing,
        Ready,
        Starting,
        InGame,
        Reconnecting,
        Recovery,
        Leaving,
        Failed
    }

    public enum MemberConnectionPhase
    {
        LobbyOnly,
        Connecting,
        Connected,
        Synchronizing,
        Ready,
        Disconnected
    }

    public enum ConnectionPhase
    {
        Stopped,
        StartingHost,
        Hosting,
        StartingClient,
        Connected,
        Stopping,
        Failed
    }

    public enum RoomEventType
    {
        RoomUpdated,
        MemberJoined,
        MemberLeft,
        HostLeft,
        DataChanged,
        Closed
    }

    public enum ConnectionEventType
    {
        HostStarted,
        ClientConnected,
        PeerConnected,
        PeerDisconnected,
        LocalDisconnected,
        Stopped,
        Failed,
        PeerRejected
    }

    public enum DisconnectIntent
    {
        IntentionalLeave,
        Retry,
        Shutdown,
        HostLeft,
        Failure,
        KickedByHost,
        RoomDisbanded
    }

    public enum SessionEndReason
    {
        IntentionalLeave,
        HostLeft,
        ReconnectExpired,
        Failure,
        Shutdown,
        KickedByHost,
        RoomDisbanded
    }

    public enum TransportMode
    {
        SteamP2P,
        LocalDirect,
        LanDirect,
        Relay,
        DedicatedServer,
        Custom
    }

    public enum BuildMatchPolicy
    {
        Exact,
        Ignore
    }

    public enum MultiplayerLogLevel
    {
        None,
        Error,
        Info,
        Verbose
    }

    public enum MultiplayerErrorCode
    {
        None,
        InvalidConfiguration,
        InvalidState,
        InvalidArgument,
        PlatformUnavailable,
        RoomNotFound,
        Busy,
        Cancelled,
        Timeout,
        StaleOperation,
        CreateFailed,
        JoinFailed,
        LeaveFailed,
        TransportFailed,
        TransportUnavailable,
        ConnectionTimeout,
        IdentityRejected,
        SynchronizationFailed,
        RoomFull,
        RoomStarted,
        InviteExpired,
        ProductMismatch,
        ProtocolMismatch,
        GameProtocolMismatch,
        ContentMismatch,
        BuildMismatch,
        GameRoomMismatch,
        UnauthorizedPeer,
        SeatClaimed,
        SessionMismatch,
        HostLeft,
        ReconnectExpired,
        Unknown,
        KickedByHost,
        RoomDisbanded,
        RoomCodeAmbiguous,
        PresenceCapabilityMismatch,
        ModerationDenied,
        CommunicationRestricted
    }

    public enum InviteRouteAction
    {
        Present,
        ConfirmLeaveCurrentSession,
        QueueUntilStable,
        IgnoreDuplicate
    }

    public enum ReconnectBlockReason
    {
        None,
        Cancelled,
        AttemptsExhausted,
        HardDeadlineExceeded,
        GraceExpired
    }

    public enum RetryOperationKind
    {
        None,
        CreateRoom,
        JoinRoom
    }

    public readonly struct PlatformUser
    {
        public PlatformUser(PlatformUserId id, string displayName)
        {
            Id = id;
            DisplayName = displayName ?? string.Empty;
        }

        public PlatformUserId Id { get; }
        public string DisplayName { get; }
    }

    public readonly struct RoomMember
    {
        private readonly string _botProfileId;

        public RoomMember(PlatformUser user, MemberConnectionPhase connectionPhase, bool isHost, int seatIndex)
            : this(user, connectionPhase, isHost, seatIndex, RoomSeatKind.Human, string.Empty)
        {
        }

        public RoomMember(
            PlatformUser user,
            MemberConnectionPhase connectionPhase,
            bool isHost,
            int seatIndex,
            RoomSeatKind seatKind,
            string botProfileId = "")
        {
            User = user;
            ConnectionPhase = connectionPhase;
            IsHost = isHost;
            SeatIndex = seatIndex;
            SeatKind = seatKind;
            _botProfileId = botProfileId == null ? string.Empty : botProfileId.Trim();
        }

        public PlatformUser User { get; }
        public MemberConnectionPhase ConnectionPhase { get; }
        public bool IsHost { get; }
        public int SeatIndex { get; }
        public RoomSeatKind SeatKind { get; }
        public string BotProfileId => _botProfileId ?? string.Empty;
        public bool IsBot => SeatKind == RoomSeatKind.Bot;
        public bool IsHuman => SeatKind == RoomSeatKind.Human;

        public RoomMember WithConnectionPhase(MemberConnectionPhase phase)
        {
            return new RoomMember(User, phase, IsHost, SeatIndex, SeatKind, BotProfileId);
        }

        public RoomMember WithUser(PlatformUser user)
        {
            return new RoomMember(user, ConnectionPhase, IsHost, SeatIndex, SeatKind, BotProfileId);
        }
    }

    public readonly struct CompatibilityDescriptor
    {
        public CompatibilityDescriptor(
            string productId,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId)
        {
            ProductId = productId ?? string.Empty;
            GameProtocolVersion = gameProtocolVersion ?? string.Empty;
            ContentRevision = contentRevision ?? string.Empty;
            BuildVersion = buildVersion ?? string.Empty;
            GameRoomId = gameRoomId ?? string.Empty;
        }

        public string ProductId { get; }
        public string GameProtocolVersion { get; }
        public string ContentRevision { get; }
        public string BuildVersion { get; }
        public string GameRoomId { get; }
    }

    public readonly struct RoomCreatePolicy
    {
        private static readonly IReadOnlyDictionary<string, string> EmptyMetadata =
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

        private readonly IReadOnlyDictionary<string, string> _customMetadata;

        public RoomCreatePolicy(
            IReadOnlyDictionary<string, string> customMetadata,
            RoomPasswordAccess passwordAccess = default)
        {
            _customMetadata = customMetadata == null || customMetadata.Count == 0
                ? null
                : new ReadOnlyDictionary<string, string>(
                    new Dictionary<string, string>(customMetadata, StringComparer.Ordinal));
            PasswordAccess = passwordAccess;
        }

        public IReadOnlyDictionary<string, string> CustomMetadata => _customMetadata ?? EmptyMetadata;
        public RoomPasswordAccess PasswordAccess { get; }
    }

    public readonly struct RoomCreateOptions
    {
        public RoomCreateOptions(
            RoomVisibility visibility,
            int maxMembers,
            bool allowJoinInProgress,
            string protocolVersion,
            CompatibilityDescriptor compatibility)
            : this(visibility, maxMembers, allowJoinInProgress, protocolVersion, compatibility, default)
        {
        }

        public RoomCreateOptions(
            RoomVisibility visibility,
            int maxMembers,
            bool allowJoinInProgress,
            string protocolVersion,
            CompatibilityDescriptor compatibility,
            RoomCreatePolicy policy)
        {
            Visibility = visibility;
            MaxMembers = maxMembers;
            AllowJoinInProgress = allowJoinInProgress;
            ProtocolVersion = protocolVersion ?? string.Empty;
            Compatibility = compatibility;
            Policy = policy;
        }

        public RoomVisibility Visibility { get; }
        public int MaxMembers { get; }
        public bool AllowJoinInProgress { get; }
        public string ProtocolVersion { get; }
        public CompatibilityDescriptor Compatibility { get; }
        public RoomCreatePolicy Policy { get; }
    }

    public readonly struct RoomListing
    {
        private readonly string _roomCode;

        public RoomListing(RoomId roomId, PlatformUser host, int memberCount, int maxMembers, bool isLocked)
            : this(roomId, host, memberCount, maxMembers, isLocked, string.Empty, RoomLatencyEstimate.Unknown(roomId), 0L, SessionTopology.ListenHost, 0)
        {
        }

        public RoomListing(
            RoomId roomId,
            PlatformUser host,
            int memberCount,
            int maxMembers,
            bool isLocked,
            string roomCode,
            RoomLatencyEstimate latency,
            long createdAtUnixMs = 0L,
            SessionTopology topology = SessionTopology.ListenHost,
            int botCount = 0)
        {
            RoomId = roomId;
            Host = host;
            MemberCount = memberCount < 0 ? 0 : memberCount;
            MaxMembers = maxMembers < 0 ? 0 : maxMembers;
            IsLocked = isLocked;
            _roomCode = roomCode == null ? string.Empty : roomCode.Trim();
            Latency = latency;
            CreatedAtUnixMs = createdAtUnixMs < 0L ? 0L : createdAtUnixMs;
            Topology = topology;
            BotCount = botCount < 0 ? 0 : botCount;
        }

        public RoomId RoomId { get; }
        public PlatformUser Host { get; }
        public int MemberCount { get; }
        public int MaxMembers { get; }
        public bool IsLocked { get; }
        public string RoomCode => _roomCode ?? string.Empty;
        public RoomLatencyEstimate Latency { get; }
        public long CreatedAtUnixMs { get; }
        public SessionTopology Topology { get; }
        public int BotCount { get; }
        public int OpenSlots => MaxMembers > MemberCount ? MaxMembers - MemberCount : 0;
    }

    public sealed class RoomSnapshot
    {
        private readonly IReadOnlyList<RoomMember> _members;

        public RoomSnapshot(
            RoomId id,
            PlatformUserId hostId,
            IEnumerable<RoomMember> members,
            int maxMembers,
            RoomVisibility visibility,
            bool isJoinable,
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            bool hasStarted,
            string connectionAddress = "")
            : this(id, hostId, members, maxMembers, visibility, isJoinable, productId, protocolVersion,
                gameProtocolVersion, contentRevision, buildVersion, gameRoomId, sessionId,
                sessionGeneration, phase, hasStarted, connectionAddress, default, default)
        {
        }

        public RoomSnapshot(
            RoomId id,
            PlatformUserId hostId,
            IEnumerable<RoomMember> members,
            int maxMembers,
            RoomVisibility visibility,
            bool isJoinable,
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            bool hasStarted,
            string connectionAddress,
            RoomPasswordAccess passwordAccess)
            : this(id, hostId, members, maxMembers, visibility, isJoinable, productId, protocolVersion,
                gameProtocolVersion, contentRevision, buildVersion, gameRoomId, sessionId,
                sessionGeneration, phase, hasStarted, connectionAddress, passwordAccess, default)
        {
        }

        public RoomSnapshot(
            RoomId id,
            PlatformUserId hostId,
            IEnumerable<RoomMember> members,
            int maxMembers,
            RoomVisibility visibility,
            bool isJoinable,
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            bool hasStarted,
            string connectionAddress,
            RoomPasswordAccess passwordAccess,
            RoomSnapshotMetadata metadata)
        {
            Id = id;
            HostId = hostId;
            _members = new List<RoomMember>(members ?? Array.Empty<RoomMember>()).AsReadOnly();
            MaxMembers = maxMembers;
            Visibility = visibility;
            IsJoinable = isJoinable;
            ProductId = productId ?? string.Empty;
            ProtocolVersion = protocolVersion ?? string.Empty;
            GameProtocolVersion = gameProtocolVersion ?? string.Empty;
            ContentRevision = contentRevision ?? string.Empty;
            BuildVersion = buildVersion ?? string.Empty;
            GameRoomId = gameRoomId ?? string.Empty;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration;
            Phase = phase;
            HasStarted = hasStarted;
            ConnectionAddress = connectionAddress ?? string.Empty;
            PasswordAccess = passwordAccess;
            Metadata = metadata;
        }

        public RoomId Id { get; }
        public PlatformUserId HostId { get; }
        public IReadOnlyList<RoomMember> Members => _members;
        public int MaxMembers { get; }
        public RoomVisibility Visibility { get; }
        public bool IsJoinable { get; }
        public string ProductId { get; }
        public string ProtocolVersion { get; }
        public string GameProtocolVersion { get; }
        public string ContentRevision { get; }
        public string BuildVersion { get; }
        public string GameRoomId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
        public SessionPhase Phase { get; }
        public bool HasStarted { get; }
        public string ConnectionAddress { get; }
        public RoomPasswordAccess PasswordAccess { get; }
        public RoomSnapshotMetadata Metadata { get; }
        public string RoomCode => Metadata.RoomCode;
        public RoomClosedReason ClosedReason => Metadata.ClosedReason;
        public SessionTopology Topology => Metadata.Topology;
        public bool IsClosed => Metadata.IsClosed;
        public bool IsDedicatedServer => Metadata.Topology == SessionTopology.DedicatedServer;

        public bool IsHost(PlatformUserId userId)
        {
            return !HostId.IsEmpty && HostId == userId;
        }

        public SeatCapacitySummary GetCapacitySummary()
        {
            int humanConnected = 0;
            int humanReady = 0;
            int botCount = 0;
            int disconnectedHumans = 0;

            for (int i = 0; i < _members.Count; i++)
            {
                RoomMember member = _members[i];
                if (member.IsBot)
                {
                    botCount++;
                    continue;
                }

                if (member.ConnectionPhase == MemberConnectionPhase.Disconnected)
                {
                    disconnectedHumans++;
                    continue;
                }

                humanConnected++;
                if (member.ConnectionPhase == MemberConnectionPhase.Ready)
                {
                    humanReady++;
                }
            }

            int effectiveBots = botCount > Metadata.BotCount ? botCount : Metadata.BotCount;
            int effectiveGrace = disconnectedHumans > Metadata.GraceReservedCount
                ? disconnectedHumans
                : Metadata.GraceReservedCount;
            return new SeatCapacitySummary(MaxMembers, humanConnected, humanReady, effectiveBots, effectiveGrace);
        }

        public RoomSnapshot WithSession(long generation, SessionPhase phase, bool hasStarted, bool isJoinable)
        {
            return new RoomSnapshot(
                Id,
                HostId,
                _members,
                MaxMembers,
                Visibility,
                isJoinable,
                ProductId,
                ProtocolVersion,
                GameProtocolVersion,
                ContentRevision,
                BuildVersion,
                GameRoomId,
                SessionId,
                generation,
                phase,
                hasStarted,
                ConnectionAddress,
                PasswordAccess,
                Metadata);
        }

        public RoomSnapshot WithMemberPhase(PlatformUserId userId, MemberConnectionPhase phase)
        {
            List<RoomMember> members = new List<RoomMember>(_members.Count);
            for (int i = 0; i < _members.Count; i++)
            {
                RoomMember member = _members[i];
                members.Add(member.User.Id == userId ? member.WithConnectionPhase(phase) : member);
            }

            RoomSnapshotMetadata nextMetadata = ComputeUpdatedMetadata(members);
            return new RoomSnapshot(
                Id,
                HostId,
                members,
                MaxMembers,
                Visibility,
                IsJoinable,
                ProductId,
                ProtocolVersion,
                GameProtocolVersion,
                ContentRevision,
                BuildVersion,
                GameRoomId,
                SessionId,
                SessionGeneration,
                Phase,
                HasStarted,
                ConnectionAddress,
                PasswordAccess,
                nextMetadata);
        }

        public RoomSnapshot WithMembers(IEnumerable<RoomMember> members)
        {
            List<RoomMember> nextMembers = new List<RoomMember>(members ?? Array.Empty<RoomMember>());
            RoomSnapshotMetadata nextMetadata = ComputeUpdatedMetadata(nextMembers);
            return new RoomSnapshot(
                Id,
                HostId,
                nextMembers,
                MaxMembers,
                Visibility,
                IsJoinable,
                ProductId,
                ProtocolVersion,
                GameProtocolVersion,
                ContentRevision,
                BuildVersion,
                GameRoomId,
                SessionId,
                SessionGeneration,
                Phase,
                HasStarted,
                ConnectionAddress,
                PasswordAccess,
                nextMetadata);
        }

        private RoomSnapshotMetadata ComputeUpdatedMetadata(IReadOnlyList<RoomMember> nextMembers)
        {
            CountBotsAndDisconnectedHumans(_members, out int oldBots, out int oldDisconnected);
            CountBotsAndDisconnectedHumans(nextMembers, out int newBots, out int newDisconnected);
            int nextBots = Math.Max(0, Metadata.BotCount + (newBots - oldBots));
            int nextGrace = Math.Max(0, Metadata.GraceReservedCount + (newDisconnected - oldDisconnected));
            return Metadata.WithCounts(nextBots, nextGrace);
        }

        private static void CountBotsAndDisconnectedHumans(
            IReadOnlyList<RoomMember> members,
            out int botCount,
            out int disconnectedHumans)
        {
            botCount = 0;
            disconnectedHumans = 0;
            if (members == null)
            {
                return;
            }

            for (int i = 0; i < members.Count; i++)
            {
                RoomMember member = members[i];
                if (member.IsBot)
                {
                    botCount++;
                }
                else if (member.ConnectionPhase == MemberConnectionPhase.Disconnected)
                {
                    disconnectedHumans++;
                }
            }
        }

        public RoomSnapshot WithMetadata(RoomSnapshotMetadata metadata)
        {
            return new RoomSnapshot(
                Id,
                HostId,
                _members,
                MaxMembers,
                Visibility,
                IsJoinable,
                ProductId,
                ProtocolVersion,
                GameProtocolVersion,
                ContentRevision,
                BuildVersion,
                GameRoomId,
                SessionId,
                SessionGeneration,
                Phase,
                HasStarted,
                ConnectionAddress,
                PasswordAccess,
                metadata);
        }

        public RoomSnapshot WithRoomCode(string roomCode)
        {
            return WithMetadata(Metadata.WithRoomCode(roomCode));
        }

        public RoomSnapshot WithClosed(
            RoomClosedReason closedReason,
            long? nextGeneration = null,
            bool clearRoomCode = true)
        {
            RoomSnapshotMetadata nextMetadata = Metadata.WithClosedReason(closedReason, clearRoomCode);
            return new RoomSnapshot(
                Id,
                HostId,
                _members,
                MaxMembers,
                Visibility,
                false,
                ProductId,
                ProtocolVersion,
                GameProtocolVersion,
                ContentRevision,
                BuildVersion,
                GameRoomId,
                SessionId,
                nextGeneration ?? SessionGeneration,
                SessionPhase.Recovery,
                HasStarted,
                ConnectionAddress,
                PasswordAccess,
                nextMetadata);
        }
    }

    public readonly struct JoinRequest
    {
        public JoinRequest(RoomId roomId, PlatformUser sender)
        {
            RoomId = roomId;
            Sender = sender;
        }

        public RoomId RoomId { get; }
        public PlatformUser Sender { get; }
    }

    public readonly struct PlatformRoomEvent
    {
        public PlatformRoomEvent(
            RoomEventType type,
            RoomId roomId,
            long sessionGeneration,
            RoomSnapshot snapshot,
            PlatformUserId memberId)
        {
            Type = type;
            RoomId = roomId;
            SessionGeneration = sessionGeneration;
            Snapshot = snapshot;
            MemberId = memberId;
        }

        public RoomEventType Type { get; }
        public RoomId RoomId { get; }
        public long SessionGeneration { get; }
        public RoomSnapshot Snapshot { get; }
        public PlatformUserId MemberId { get; }
    }

    public readonly struct HostConnectionOptions
    {
        public HostConnectionOptions(RoomId roomId, SessionId sessionId, long sessionGeneration)
        {
            RoomId = roomId;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration;
        }

        public RoomId RoomId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
    }

    public readonly struct ClientConnectionOptions
    {
        public ClientConnectionOptions(
            RoomId roomId,
            PlatformUserId hostId,
            SessionId sessionId,
            long sessionGeneration,
            string connectionAddress = "")
        {
            RoomId = roomId;
            HostId = hostId;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration;
            ConnectionAddress = connectionAddress ?? string.Empty;
        }

        public RoomId RoomId { get; }
        public PlatformUserId HostId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
        public string ConnectionAddress { get; }
    }

    public readonly struct ConnectionEvent
    {
        public ConnectionEvent(
            ConnectionEventType type,
            PlatformUserId userId,
            MultiplayerErrorCode errorCode,
            string messageKey)
        {
            Type = type;
            UserId = userId;
            ErrorCode = errorCode;
            MessageKey = messageKey ?? string.Empty;
        }

        public ConnectionEventType Type { get; }
        public PlatformUserId UserId { get; }
        public MultiplayerErrorCode ErrorCode { get; }
        public string MessageKey { get; }
    }

    public readonly struct MultiplayerSessionContext
    {
        public MultiplayerSessionContext(RoomSnapshot room, PlatformUser localUser, bool isHost)
            : this(
                room,
                localUser,
                isHost,
                isHost
                    ? (room != null && room.IsDedicatedServer ? AuthorityRole.DedicatedServer : AuthorityRole.ListenHost)
                    : AuthorityRole.Client)
        {
        }

        public MultiplayerSessionContext(
            RoomSnapshot room,
            PlatformUser localUser,
            bool isHost,
            AuthorityRole authorityRole)
        {
            Room = room;
            LocalUser = localUser;
            IsHost = isHost;
            AuthorityRole = authorityRole;
        }

        public RoomSnapshot Room { get; }
        public PlatformUser LocalUser { get; }
        public bool IsHost { get; }
        public AuthorityRole AuthorityRole { get; }
        public bool IsDedicatedServer => AuthorityRole == AuthorityRole.DedicatedServer;
    }

    public readonly struct MultiplayerPeer
    {
        public MultiplayerPeer(PlatformUser user, int seatIndex)
        {
            User = user;
            SeatIndex = seatIndex;
        }

        public PlatformUser User { get; }
        public int SeatIndex { get; }
    }

    public readonly struct ReconnectAttempt
    {
        public ReconnectAttempt(int number, TimeSpan delay, TimeSpan timeout)
        {
            Number = number;
            Delay = delay;
            Timeout = timeout;
        }

        public int Number { get; }
        public TimeSpan Delay { get; }
        public TimeSpan Timeout { get; }
    }
}
