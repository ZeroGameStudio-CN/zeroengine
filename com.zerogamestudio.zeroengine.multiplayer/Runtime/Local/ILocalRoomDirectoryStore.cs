using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.Multiplayer.Local
{
    /// <summary>
    /// Serializable room discovery descriptor stored in an <see cref="ILocalRoomDirectoryStore"/>
    /// so separate local processes can discover and join rooms solely by 6–8 character room code
    /// or public listing without pre-sharing RoomId or endpoint.
    /// </summary>
    public readonly struct LocalDirectoryRoomEntry
    {
        private readonly string _roomCode;
        private readonly string _address;
        private readonly string _protocolVersion;

        public LocalDirectoryRoomEntry(
            RoomId roomId,
            SessionId sessionId,
            long sessionGeneration,
            string roomCode,
            PlatformUser host,
            string address,
            ushort port,
            int memberCount,
            int maxMembers,
            int botCount,
            RoomVisibility visibility,
            bool isJoinable,
            bool isClosed,
            RoomClosedReason closedReason,
            SessionTopology topology,
            RoomPasswordAccess passwordAccess,
            string protocolVersion,
            CompatibilityDescriptor compatibility,
            long createdAtUnixMs,
            long updatedAtUnixMs,
            long expiresAtUnixMs,
            int hostProcessId = 0)
        {
            RoomId = roomId;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration < 1 ? 1 : sessionGeneration;
            _roomCode = roomCode == null ? string.Empty : roomCode.Trim();
            Host = host;
            _address = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
            Port = port;
            MemberCount = memberCount < 0 ? 0 : memberCount;
            MaxMembers = maxMembers < 1 ? 1 : maxMembers;
            BotCount = botCount < 0 ? 0 : botCount;
            Visibility = visibility;
            IsJoinable = isJoinable;
            IsClosed = isClosed || closedReason != RoomClosedReason.None;
            ClosedReason = closedReason;
            Topology = topology;
            PasswordAccess = passwordAccess;
            _protocolVersion = protocolVersion ?? string.Empty;
            Compatibility = compatibility;
            CreatedAtUnixMs = createdAtUnixMs < 0 ? 0 : createdAtUnixMs;
            UpdatedAtUnixMs = updatedAtUnixMs < 0 ? 0 : updatedAtUnixMs;
            ExpiresAtUnixMs = expiresAtUnixMs < 0 ? 0 : expiresAtUnixMs;
            HostProcessId = hostProcessId < 0 ? 0 : hostProcessId;
        }

        public RoomId RoomId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
        public string RoomCode => _roomCode ?? string.Empty;
        public PlatformUser Host { get; }
        public string Address => string.IsNullOrEmpty(_address) ? "127.0.0.1" : _address;
        public ushort Port { get; }
        public int MemberCount { get; }
        public int MaxMembers { get; }
        public int BotCount { get; }
        public RoomVisibility Visibility { get; }
        public bool IsJoinable { get; }
        public bool IsClosed { get; }
        public RoomClosedReason ClosedReason { get; }
        public SessionTopology Topology { get; }
        public RoomPasswordAccess PasswordAccess { get; }
        public bool IsLocked => PasswordAccess.IsLocked;
        public string ProtocolVersion => _protocolVersion ?? string.Empty;
        public CompatibilityDescriptor Compatibility { get; }
        public long CreatedAtUnixMs { get; }
        public long UpdatedAtUnixMs { get; }
        public long ExpiresAtUnixMs { get; }
        public int HostProcessId { get; }

        public string ConnectionEndpoint =>
            Port > 0
                ? Address + ":" + Port.ToString(CultureInfo.InvariantCulture)
                : Address;

        public bool HasValidIdentity =>
            !RoomId.IsEmpty &&
            !SessionId.IsEmpty &&
            SessionGeneration >= 1 &&
            (!Host.Id.IsEmpty || Topology == SessionTopology.DedicatedServer);

        public bool IsExpiredAt(long utcNowUnixMs)
        {
            return ExpiresAtUnixMs > 0 && utcNowUnixMs >= ExpiresAtUnixMs;
        }

        public LocalDirectoryRoomEntry WithRoomCode(string roomCode)
        {
            return new LocalDirectoryRoomEntry(
                RoomId,
                SessionId,
                SessionGeneration,
                roomCode,
                Host,
                Address,
                Port,
                MemberCount,
                MaxMembers,
                BotCount,
                Visibility,
                IsJoinable,
                IsClosed,
                ClosedReason,
                Topology,
                PasswordAccess,
                ProtocolVersion,
                Compatibility,
                CreatedAtUnixMs,
                UpdatedAtUnixMs,
                ExpiresAtUnixMs,
                HostProcessId);
        }

        public LocalDirectoryRoomEntry WithExpiration(long updatedAtUnixMs, long expiresAtUnixMs)
        {
            return new LocalDirectoryRoomEntry(
                RoomId,
                SessionId,
                SessionGeneration,
                RoomCode,
                Host,
                Address,
                Port,
                MemberCount,
                MaxMembers,
                BotCount,
                Visibility,
                IsJoinable,
                IsClosed,
                ClosedReason,
                Topology,
                PasswordAccess,
                ProtocolVersion,
                Compatibility,
                CreatedAtUnixMs,
                updatedAtUnixMs,
                expiresAtUnixMs,
                HostProcessId);
        }

        public RoomListing ToRoomListing(RoomLatencyEstimate latency)
        {
            return new RoomListing(
                RoomId,
                Host,
                MemberCount,
                MaxMembers,
                IsLocked,
                RoomCode,
                latency,
                CreatedAtUnixMs,
                Topology,
                BotCount);
        }
    }

    /// <summary>
    /// Pure-C# local room directory store enabling non-Steam room discovery by code or public list.
    /// </summary>
    public interface ILocalRoomDirectoryStore
    {
        OperationResult<LocalDirectoryRoomEntry> Publish(LocalDirectoryRoomEntry entry);
        OperationResult<LocalDirectoryRoomEntry> Update(LocalDirectoryRoomEntry entry);
        OperationResult Remove(RoomId roomId);
        bool TryFindByCode(string roomCode, out LocalDirectoryRoomEntry entry);
        bool TryFindByRoomId(RoomId roomId, out LocalDirectoryRoomEntry entry);
        IReadOnlyList<LocalDirectoryRoomEntry> ListPublic();
        int PruneExpired(long? utcNowUnixMs = null);
    }

    /// <summary>
    /// Optional extension for directory stores that can surface multiple rooms sharing a normalized code
    /// so <see cref="IRoomCodeDirectory.FindRoomByCodeAsync"/> can report <see cref="RoomCodeLookupStatus.Ambiguous"/>.
    /// </summary>
    public interface ILocalRoomMultiCodeDirectoryStore
    {
        IReadOnlyList<LocalDirectoryRoomEntry> FindAllByCode(string roomCode);
    }

    /// <summary>
    /// Thread-safe in-memory <see cref="ILocalRoomDirectoryStore"/> for single-process tests and local previews.
    /// </summary>
    public sealed class InMemoryLocalRoomDirectoryStore : ILocalRoomDirectoryStore
    {
        private readonly object _gate = new object();
        private readonly Dictionary<RoomId, LocalDirectoryRoomEntry> _roomsById =
            new Dictionary<RoomId, LocalDirectoryRoomEntry>();
        private readonly Dictionary<string, RoomId> _roomIdByCode =
            new Dictionary<string, RoomId>(StringComparer.Ordinal);
        private readonly Func<long> _utcNowUnixMs;
        private readonly long _defaultTtlMs;

        public InMemoryLocalRoomDirectoryStore(
            TimeSpan? defaultTtl = null,
            Func<long> utcNowUnixMsProvider = null)
        {
            TimeSpan resolvedTtl = defaultTtl ?? TimeSpan.FromMinutes(5);
            if (resolvedTtl <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(defaultTtl));
            }

            _defaultTtlMs = (long)resolvedTtl.TotalMilliseconds;
            _utcNowUnixMs = utcNowUnixMsProvider ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public OperationResult<LocalDirectoryRoomEntry> Publish(LocalDirectoryRoomEntry entry)
        {
            if (!entry.HasValidIdentity)
            {
                return OperationResult<LocalDirectoryRoomEntry>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.directory_entry_invalid");
            }

            string normalizedCode = string.Empty;
            if (!string.IsNullOrEmpty(entry.RoomCode))
            {
                if (!RoomCodeUtility.TryNormalize(entry.RoomCode, out normalizedCode))
                {
                    return OperationResult<LocalDirectoryRoomEntry>.Failure(
                        MultiplayerErrorCode.InvalidArgument,
                        "multiplayer.local.room_code_invalid",
                        entry.RoomCode);
                }
            }

            lock (_gate)
            {
                long now = _utcNowUnixMs();
                PruneExpiredLocked(now);

                if (!string.IsNullOrEmpty(normalizedCode) &&
                    _roomIdByCode.TryGetValue(normalizedCode, out RoomId ownerRoomId) &&
                    ownerRoomId != entry.RoomId)
                {
                    return OperationResult<LocalDirectoryRoomEntry>.Failure(
                        MultiplayerErrorCode.RoomCodeAmbiguous,
                        "multiplayer.local.room_code_collision",
                        normalizedCode);
                }

                RemoveCodeMappingForRoomLocked(entry.RoomId);

                LocalDirectoryRoomEntry normalized = NormalizeTimestamps(entry, normalizedCode, now);
                _roomsById[normalized.RoomId] = normalized;
                if (!string.IsNullOrEmpty(normalizedCode) && !normalized.IsClosed)
                {
                    _roomIdByCode[normalizedCode] = normalized.RoomId;
                }

                return OperationResult<LocalDirectoryRoomEntry>.Success(normalized);
            }
        }

        public OperationResult<LocalDirectoryRoomEntry> Update(LocalDirectoryRoomEntry entry)
        {
            if (!entry.HasValidIdentity)
            {
                return OperationResult<LocalDirectoryRoomEntry>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.directory_entry_invalid");
            }

            string normalizedCode = string.Empty;
            if (!string.IsNullOrEmpty(entry.RoomCode))
            {
                if (!RoomCodeUtility.TryNormalize(entry.RoomCode, out normalizedCode))
                {
                    return OperationResult<LocalDirectoryRoomEntry>.Failure(
                        MultiplayerErrorCode.InvalidArgument,
                        "multiplayer.local.room_code_invalid",
                        entry.RoomCode);
                }
            }

            lock (_gate)
            {
                long now = _utcNowUnixMs();
                PruneExpiredLocked(now);

                if (!string.IsNullOrEmpty(normalizedCode) &&
                    _roomIdByCode.TryGetValue(normalizedCode, out RoomId ownerRoomId) &&
                    ownerRoomId != entry.RoomId)
                {
                    return OperationResult<LocalDirectoryRoomEntry>.Failure(
                        MultiplayerErrorCode.RoomCodeAmbiguous,
                        "multiplayer.local.room_code_collision",
                        normalizedCode);
                }

                RemoveCodeMappingForRoomLocked(entry.RoomId);

                LocalDirectoryRoomEntry normalized = NormalizeTimestamps(entry, normalizedCode, now);
                _roomsById[normalized.RoomId] = normalized;
                if (!string.IsNullOrEmpty(normalizedCode) && !normalized.IsClosed)
                {
                    _roomIdByCode[normalizedCode] = normalized.RoomId;
                }

                return OperationResult<LocalDirectoryRoomEntry>.Success(normalized);
            }
        }

        public OperationResult Remove(RoomId roomId)
        {
            if (roomId.IsEmpty)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.room_id_invalid");
            }

            lock (_gate)
            {
                RemoveCodeMappingForRoomLocked(roomId);
                _roomsById.Remove(roomId);
                return OperationResult.Success();
            }
        }

        public bool TryFindByCode(string roomCode, out LocalDirectoryRoomEntry entry)
        {
            entry = default;
            if (!RoomCodeUtility.TryNormalize(roomCode, out string normalizedCode))
            {
                return false;
            }

            lock (_gate)
            {
                long now = _utcNowUnixMs();
                PruneExpiredLocked(now);

                if (!_roomIdByCode.TryGetValue(normalizedCode, out RoomId roomId))
                {
                    return false;
                }

                if (!_roomsById.TryGetValue(roomId, out LocalDirectoryRoomEntry found) || found.IsExpiredAt(now))
                {
                    _roomIdByCode.Remove(normalizedCode);
                    _roomsById.Remove(roomId);
                    return false;
                }

                entry = found;
                return true;
            }
        }

        public bool TryFindByRoomId(RoomId roomId, out LocalDirectoryRoomEntry entry)
        {
            entry = default;
            if (roomId.IsEmpty)
            {
                return false;
            }

            lock (_gate)
            {
                long now = _utcNowUnixMs();
                PruneExpiredLocked(now);

                if (!_roomsById.TryGetValue(roomId, out LocalDirectoryRoomEntry found) || found.IsExpiredAt(now))
                {
                    RemoveCodeMappingForRoomLocked(roomId);
                    _roomsById.Remove(roomId);
                    return false;
                }

                entry = found;
                return true;
            }
        }

        public IReadOnlyList<LocalDirectoryRoomEntry> ListPublic()
        {
            lock (_gate)
            {
                long now = _utcNowUnixMs();
                PruneExpiredLocked(now);

                List<LocalDirectoryRoomEntry> results = new List<LocalDirectoryRoomEntry>();
                foreach (LocalDirectoryRoomEntry item in _roomsById.Values)
                {
                    if (item.Visibility == RoomVisibility.Public && item.IsJoinable && !item.IsClosed)
                    {
                        results.Add(item);
                    }
                }

                results.Sort((left, right) => StringComparer.Ordinal.Compare(left.RoomId.Value, right.RoomId.Value));
                return results.AsReadOnly();
            }
        }

        public int PruneExpired(long? utcNowUnixMs = null)
        {
            lock (_gate)
            {
                return PruneExpiredLocked(utcNowUnixMs ?? _utcNowUnixMs());
            }
        }

        private LocalDirectoryRoomEntry NormalizeTimestamps(
            LocalDirectoryRoomEntry entry,
            string normalizedCode,
            long now)
        {
            long created = entry.CreatedAtUnixMs > 0 ? entry.CreatedAtUnixMs : now;
            long updated = entry.UpdatedAtUnixMs > 0 ? entry.UpdatedAtUnixMs : now;
            long expires = entry.ExpiresAtUnixMs > 0 ? entry.ExpiresAtUnixMs : now + _defaultTtlMs;
            return new LocalDirectoryRoomEntry(
                entry.RoomId,
                entry.SessionId,
                entry.SessionGeneration,
                normalizedCode,
                entry.Host,
                entry.Address,
                entry.Port,
                entry.MemberCount,
                entry.MaxMembers,
                entry.BotCount,
                entry.Visibility,
                entry.IsJoinable,
                entry.IsClosed,
                entry.ClosedReason,
                entry.Topology,
                entry.PasswordAccess,
                entry.ProtocolVersion,
                entry.Compatibility,
                created,
                updated,
                expires,
                entry.HostProcessId);
        }

        private void RemoveCodeMappingForRoomLocked(RoomId roomId)
        {
            if (_roomsById.TryGetValue(roomId, out LocalDirectoryRoomEntry existing) &&
                !string.IsNullOrEmpty(existing.RoomCode) &&
                _roomIdByCode.TryGetValue(existing.RoomCode, out RoomId mapped) &&
                mapped == roomId)
            {
                _roomIdByCode.Remove(existing.RoomCode);
            }
        }

        private int PruneExpiredLocked(long now)
        {
            List<RoomId> expired = null;
            foreach (KeyValuePair<RoomId, LocalDirectoryRoomEntry> pair in _roomsById)
            {
                if (pair.Value.IsExpiredAt(now))
                {
                    if (expired == null)
                    {
                        expired = new List<RoomId>();
                    }

                    expired.Add(pair.Key);
                }
            }

            if (expired == null)
            {
                return 0;
            }

            for (int i = 0; i < expired.Count; i++)
            {
                RoomId id = expired[i];
                RemoveCodeMappingForRoomLocked(id);
                _roomsById.Remove(id);
            }

            return expired.Count;
        }
    }
}
