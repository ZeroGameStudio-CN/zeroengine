using System;

namespace ZeroEngine.Multiplayer
{
    public static class PresenceProtocolConstants
    {
        public const int PresenceProtocolVersion = 1;
    }

    /// <summary>
    /// Reserved engine presence capability bits (bits 32–47) for structured handshake negotiation.
    /// Bits 0–31 remain completely available to consumer games.
    /// </summary>
    [Flags]
    public enum PresenceCapabilities : ulong
    {
        None = 0ul,
        V1 = 1ul << 32,
        Pointer = 1ul << 33,
        Chat = 1ul << 34,
        Danmaku = 1ul << 35,
        Focus = 1ul << 36,
        Moderation = 1ul << 37,
        BotSeats = 1ul << 38,
        AllV1 = V1 | Pointer | Chat | Danmaku | Focus | Moderation | BotSeats,
        ReservedMask = 0xFFFFul << 32
    }

    /// <summary>
    /// Computes exact mutual capability intersections after structured handshake acceptance.
    /// Note: StructuredHandshakeEvaluator.NegotiatedOptionalCapabilities omits bits that are
    /// required by BOTH peers; unioning localRequired restores the exact mutual set.
    /// </summary>
    public static class PresenceCapabilityNegotiator
    {
        public static ulong ResolveEffectiveRaw(ulong localRequired, ulong negotiatedOptional)
        {
            return localRequired | negotiatedOptional;
        }

        public static PresenceCapabilities ResolveEffective(
            PresenceCapabilities localRequired,
            ulong negotiatedOptional)
        {
            ulong effective = ((ulong)localRequired | negotiatedOptional) & (ulong)PresenceCapabilities.ReservedMask;
            return (PresenceCapabilities)effective;
        }

        public static PresenceCapabilities ResolveFromPeerDescriptors(
            ulong clientRequired,
            ulong clientOptional,
            ulong serverRequired,
            ulong serverOptional)
        {
            ulong clientAll = clientRequired | clientOptional;
            ulong serverAll = serverRequired | serverOptional;
            return (PresenceCapabilities)((clientAll & serverAll) & (ulong)PresenceCapabilities.ReservedMask);
        }

        public static bool HasPresenceV1(PresenceCapabilities effective)
        {
            return (effective & PresenceCapabilities.V1) == PresenceCapabilities.V1;
        }

        public static bool Supports(PresenceCapabilities effective, PresenceCapabilities feature)
        {
            return feature != PresenceCapabilities.None && (effective & feature) == feature;
        }
    }

    public enum RoomSeatKind : byte
    {
        Human = 0,
        Bot = 1
    }

    public enum RoomClosedReason : byte
    {
        None = 0,
        HostDisbanded = 1,
        HostLeft = 2,
        SessionEnded = 3,
        AdminClosed = 4
    }

    public enum SessionTopology : byte
    {
        ListenHost = 0,
        DedicatedServer = 1
    }

    public enum AuthorityRole : byte
    {
        None = 0,
        Client = 1,
        ListenHost = 2,
        DedicatedServer = 3
    }

    public enum ModerationActorKind : byte
    {
        None = 0,
        Host = 1,
        Admin = 2,
        ServerAuthority = 3
    }

    /// <summary>
    /// Cross-provider scoped user identity preventing bare-ID collisions across Steam, EOS,
    /// console networks, and LocalDirect.
    /// </summary>
    public readonly struct UserIdentityKey : IEquatable<UserIdentityKey>
    {
        private readonly string _providerId;
        private readonly string _normalizedUserId;

        public UserIdentityKey(string providerId, PlatformUserId userId)
        {
            _providerId = NormalizeProviderId(providerId);
            _normalizedUserId = userId.Value == null ? string.Empty : userId.Value.Trim();
        }

        public string ProviderId => _providerId ?? string.Empty;
        public PlatformUserId UserId => new PlatformUserId(_normalizedUserId ?? string.Empty);
        public bool IsEmpty => string.IsNullOrEmpty(_normalizedUserId);

        public string ToCanonicalString()
        {
            if (IsEmpty)
            {
                return string.Empty;
            }

            return string.IsNullOrEmpty(ProviderId)
                ? _normalizedUserId
                : ProviderId + ":" + _normalizedUserId;
        }

        public bool Equals(UserIdentityKey other)
        {
            return string.Equals(ProviderId, other.ProviderId, StringComparison.Ordinal) &&
                   string.Equals(_normalizedUserId ?? string.Empty, other._normalizedUserId ?? string.Empty, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is UserIdentityKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(ProviderId),
                StringComparer.Ordinal.GetHashCode(_normalizedUserId ?? string.Empty));
        }

        public override string ToString()
        {
            return ToCanonicalString();
        }

        public static bool operator ==(UserIdentityKey left, UserIdentityKey right) => left.Equals(right);
        public static bool operator !=(UserIdentityKey left, UserIdentityKey right) => !left.Equals(right);

        private static string NormalizeProviderId(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId))
            {
                return string.Empty;
            }

            string trimmed = providerId.Trim();
            char[] buffer = new char[trimmed.Length];
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                buffer[i] = c >= 'A' && c <= 'Z' ? (char)(c - 'A' + 'a') : c;
            }

            return new string(buffer);
        }
    }

    /// <summary>
    /// Extensible immutable metadata carried alongside RoomSnapshot while preserving binary
    /// compatibility of legacy 17-parameter and 18-parameter RoomSnapshot constructors.
    /// </summary>
    public readonly struct RoomSnapshotMetadata : IEquatable<RoomSnapshotMetadata>
    {
        private readonly string _roomCode;

        public RoomSnapshotMetadata(
            string roomCode,
            RoomClosedReason closedReason = RoomClosedReason.None,
            SessionTopology topology = SessionTopology.ListenHost,
            int botCount = 0,
            int graceReservedCount = 0)
        {
            _roomCode = roomCode == null ? string.Empty : roomCode.Trim();
            ClosedReason = closedReason;
            Topology = topology;
            BotCount = botCount < 0 ? 0 : botCount;
            GraceReservedCount = graceReservedCount < 0 ? 0 : graceReservedCount;
        }

        public string RoomCode => _roomCode ?? string.Empty;
        public RoomClosedReason ClosedReason { get; }
        public SessionTopology Topology { get; }
        public int BotCount { get; }
        public int GraceReservedCount { get; }
        public bool IsClosed => ClosedReason != RoomClosedReason.None;

        public RoomSnapshotMetadata WithRoomCode(string roomCode)
        {
            return new RoomSnapshotMetadata(roomCode, ClosedReason, Topology, BotCount, GraceReservedCount);
        }

        public RoomSnapshotMetadata WithClosedReason(RoomClosedReason closedReason, bool clearRoomCode = false)
        {
            return new RoomSnapshotMetadata(
                clearRoomCode ? string.Empty : RoomCode,
                closedReason,
                Topology,
                BotCount,
                GraceReservedCount);
        }

        public RoomSnapshotMetadata WithTopology(SessionTopology topology)
        {
            return new RoomSnapshotMetadata(RoomCode, ClosedReason, topology, BotCount, GraceReservedCount);
        }

        public RoomSnapshotMetadata WithCounts(int botCount, int graceReservedCount)
        {
            return new RoomSnapshotMetadata(RoomCode, ClosedReason, Topology, botCount, graceReservedCount);
        }

        public bool Equals(RoomSnapshotMetadata other)
        {
            return string.Equals(RoomCode, other.RoomCode, StringComparison.Ordinal) &&
                   ClosedReason == other.ClosedReason &&
                   Topology == other.Topology &&
                   BotCount == other.BotCount &&
                   GraceReservedCount == other.GraceReservedCount;
        }

        public override bool Equals(object obj)
        {
            return obj is RoomSnapshotMetadata other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(RoomCode),
                (int)ClosedReason,
                (int)Topology,
                BotCount,
                GraceReservedCount);
        }

        public static bool operator ==(RoomSnapshotMetadata left, RoomSnapshotMetadata right) => left.Equals(right);
        public static bool operator !=(RoomSnapshotMetadata left, RoomSnapshotMetadata right) => !left.Equals(right);
    }

    /// <summary>
    /// Unified room occupancy projection separating connected humans, ready humans, bot seats,
    /// disconnected-grace reservations, and effective open slots.
    /// </summary>
    public readonly struct SeatCapacitySummary : IEquatable<SeatCapacitySummary>
    {
        public SeatCapacitySummary(
            int maxSeats,
            int humanConnectedCount,
            int humanReadyCount,
            int botCount,
            int graceReservedCount)
        {
            MaxSeats = maxSeats < 0 ? 0 : maxSeats;
            HumanConnectedCount = humanConnectedCount < 0 ? 0 : humanConnectedCount;
            HumanReadyCount = humanReadyCount < 0 ? 0 : humanReadyCount;
            BotCount = botCount < 0 ? 0 : botCount;
            GraceReservedCount = graceReservedCount < 0 ? 0 : graceReservedCount;
        }

        public int MaxSeats { get; }
        public int HumanConnectedCount { get; }
        public int HumanReadyCount { get; }
        public int BotCount { get; }
        public int GraceReservedCount { get; }

        public int TotalOccupiedSeats => HumanConnectedCount + BotCount + GraceReservedCount;
        public int EffectiveOpenSlots => Math.Max(0, MaxSeats - TotalOccupiedSeats);
        public int TotalReadyCount => HumanReadyCount + BotCount;
        public bool HasOpenSlot => EffectiveOpenSlots > 0;

        public bool MeetsStartConditions(int minimumTotalPlayers, int minimumHumanPlayers)
        {
            int requiredTotal = minimumTotalPlayers < 1 ? 1 : minimumTotalPlayers;
            int requiredHumans = minimumHumanPlayers < 0 ? 0 : minimumHumanPlayers;
            if (HumanConnectedCount < requiredHumans)
            {
                return false;
            }

            if (HumanConnectedCount + BotCount < requiredTotal)
            {
                return false;
            }

            if (GraceReservedCount > 0)
            {
                return false;
            }

            return HumanReadyCount == HumanConnectedCount;
        }

        public bool Equals(SeatCapacitySummary other)
        {
            return MaxSeats == other.MaxSeats &&
                   HumanConnectedCount == other.HumanConnectedCount &&
                   HumanReadyCount == other.HumanReadyCount &&
                   BotCount == other.BotCount &&
                   GraceReservedCount == other.GraceReservedCount;
        }

        public override bool Equals(object obj)
        {
            return obj is SeatCapacitySummary other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(MaxSeats, HumanConnectedCount, HumanReadyCount, BotCount, GraceReservedCount);
        }

        public static bool operator ==(SeatCapacitySummary left, SeatCapacitySummary right) => left.Equals(right);
        public static bool operator !=(SeatCapacitySummary left, SeatCapacitySummary right) => !left.Equals(right);
    }

    /// <summary>
    /// Unambiguous 5-tuple identifying a target seat occupancy for moderation commands.
    /// Prevents kicking a newcomer after seat index reuse.
    /// </summary>
    public readonly struct KickTargetDescriptor : IEquatable<KickTargetDescriptor>
    {
        public KickTargetDescriptor(
            SessionId sessionId,
            uint stateEpoch,
            int seatIndex,
            PlatformUserId targetUserId,
            ulong occupancyGeneration)
        {
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            SeatIndex = seatIndex;
            TargetUserId = new PlatformUserId(targetUserId.Value == null ? string.Empty : targetUserId.Value.Trim());
            OccupancyGeneration = occupancyGeneration;
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public int SeatIndex { get; }
        public PlatformUserId TargetUserId { get; }
        public ulong OccupancyGeneration { get; }

        public bool IsValid =>
            !SessionId.IsEmpty &&
            StateEpoch != 0u &&
            SeatIndex >= 0 &&
            !TargetUserId.IsEmpty &&
            OccupancyGeneration != 0ul;

        public bool Equals(KickTargetDescriptor other)
        {
            return SessionId == other.SessionId &&
                   StateEpoch == other.StateEpoch &&
                   SeatIndex == other.SeatIndex &&
                   TargetUserId == other.TargetUserId &&
                   OccupancyGeneration == other.OccupancyGeneration;
        }

        public override bool Equals(object obj)
        {
            return obj is KickTargetDescriptor other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(SessionId, StateEpoch, SeatIndex, TargetUserId, OccupancyGeneration);
        }

        public static bool operator ==(KickTargetDescriptor left, KickTargetDescriptor right) => left.Equals(right);
        public static bool operator !=(KickTargetDescriptor left, KickTargetDescriptor right) => !left.Equals(right);
    }

    /// <summary>
    /// Separates authoritative game-session removal from best-effort platform-lobby removal
    /// (e.g. Steam lobbies have no native kick API and rely on handshake/guard denial).
    /// </summary>
    public readonly struct ModerationKickOutcome
    {
        public ModerationKickOutcome(
            OperationResult sessionRemoval,
            OperationResult platformLobbyRemoval,
            PlatformUserId removedUserId,
            int removedSeatIndex,
            ulong removedOccupancyGeneration)
        {
            SessionRemoval = sessionRemoval;
            PlatformLobbyRemoval = platformLobbyRemoval;
            RemovedUserId = removedUserId;
            RemovedSeatIndex = removedSeatIndex;
            RemovedOccupancyGeneration = removedOccupancyGeneration;
        }

        public OperationResult SessionRemoval { get; }
        public OperationResult PlatformLobbyRemoval { get; }
        public PlatformUserId RemovedUserId { get; }
        public int RemovedSeatIndex { get; }
        public ulong RemovedOccupancyGeneration { get; }
        public bool Succeeded => SessionRemoval.Succeeded;
    }

    public interface IRoomModerationService
    {
        System.Threading.Tasks.Task<OperationResult<ModerationKickOutcome>> KickSeatAsync(
            KickTargetDescriptor target,
            string reasonKey,
            System.Threading.CancellationToken cancellationToken);

        System.Threading.Tasks.Task<OperationResult> DisbandRoomAsync(
            string reasonKey,
            System.Threading.CancellationToken cancellationToken);
    }

    public interface IBotSeatController
    {
        System.Threading.Tasks.Task<OperationResult<RoomMember>> AddBotSeatAsync(
            string botProfileId,
            string displayName,
            int requestedSeatIndex,
            System.Threading.CancellationToken cancellationToken);

        System.Threading.Tasks.Task<OperationResult> RemoveBotSeatAsync(
            int seatIndex,
            ulong expectedOccupancyGeneration,
            System.Threading.CancellationToken cancellationToken);
    }
}
