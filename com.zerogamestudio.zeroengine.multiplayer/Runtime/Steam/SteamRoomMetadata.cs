#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZeroEngine.Multiplayer.Steam
{
    public readonly struct SteamRoomDescriptor
    {
        private readonly string _roomCode;
        private readonly string _pingLocation;

        public SteamRoomDescriptor(
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            PlatformUserId hostId,
            RoomVisibility visibility,
            bool isJoinable,
            bool hasStarted)
            : this(productId, protocolVersion, gameProtocolVersion, contentRevision, buildVersion, gameRoomId,
                sessionId, sessionGeneration, phase, hostId, visibility, isJoinable, hasStarted, default)
        {
        }

        public SteamRoomDescriptor(
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            PlatformUserId hostId,
            RoomVisibility visibility,
            bool isJoinable,
            bool hasStarted,
            RoomPasswordAccess passwordAccess)
            : this(productId, protocolVersion, gameProtocolVersion, contentRevision, buildVersion, gameRoomId,
                sessionId, sessionGeneration, phase, hostId, visibility, isJoinable, hasStarted, passwordAccess, null)
        {
        }

        public SteamRoomDescriptor(
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            PlatformUserId hostId,
            RoomVisibility visibility,
            bool isJoinable,
            bool hasStarted,
            RoomPasswordAccess passwordAccess,
            IReadOnlyDictionary<ulong, int> publishedSeats)
            : this(productId, protocolVersion, gameProtocolVersion, contentRevision, buildVersion, gameRoomId,
                sessionId, sessionGeneration, phase, hostId, visibility, isJoinable, hasStarted, passwordAccess,
                publishedSeats, string.Empty, string.Empty, RoomClosedReason.None)
        {
        }

        public SteamRoomDescriptor(
            string productId,
            string protocolVersion,
            string gameProtocolVersion,
            string contentRevision,
            string buildVersion,
            string gameRoomId,
            SessionId sessionId,
            long sessionGeneration,
            SessionPhase phase,
            PlatformUserId hostId,
            RoomVisibility visibility,
            bool isJoinable,
            bool hasStarted,
            RoomPasswordAccess passwordAccess,
            IReadOnlyDictionary<ulong, int> publishedSeats,
            string roomCode,
            string pingLocation = "",
            RoomClosedReason closedReason = RoomClosedReason.None)
        {
            ProductId = productId;
            ProtocolVersion = protocolVersion;
            GameProtocolVersion = gameProtocolVersion;
            ContentRevision = contentRevision;
            BuildVersion = buildVersion;
            GameRoomId = gameRoomId;
            SessionId = sessionId;
            SessionGeneration = sessionGeneration;
            Phase = phase;
            HostId = hostId;
            Visibility = visibility;
            IsJoinable = isJoinable;
            HasStarted = hasStarted;
            PasswordAccess = passwordAccess;
            PublishedSeats = publishedSeats;
            _roomCode = roomCode == null ? string.Empty : roomCode.Trim();
            _pingLocation = pingLocation ?? string.Empty;
            ClosedReason = closedReason;
        }

        public string ProductId { get; }
        public string ProtocolVersion { get; }
        public string GameProtocolVersion { get; }
        public string ContentRevision { get; }
        public string BuildVersion { get; }
        public string GameRoomId { get; }
        public SessionId SessionId { get; }
        public long SessionGeneration { get; }
        public SessionPhase Phase { get; }
        public PlatformUserId HostId { get; }
        public RoomVisibility Visibility { get; }
        public bool IsJoinable { get; }
        public bool HasStarted { get; }
        public RoomPasswordAccess PasswordAccess { get; }
        public IReadOnlyDictionary<ulong, int> PublishedSeats { get; }
        public string RoomCode => _roomCode ?? string.Empty;
        public string PingLocation => _pingLocation ?? string.Empty;
        public RoomClosedReason ClosedReason { get; }
        public bool IsClosed => ClosedReason != RoomClosedReason.None;
    }

    public static class SteamRoomMetadata
    {
        public const int MaximumMetadataValueLength = 255;
        private const int MaximumValueLength = MaximumMetadataValueLength;
        private const string Locked = "locked";
        private const string AccessSalt = "access_salt";
        private const string AccessVerifier = "access_verifier";
        private const string AccessIterations = "access_kdf_iterations";
        internal const string SeatsKeySuffix = "seats";
        public const string RoomCodeKeySuffix = "code_v1";
        public const string PingLocationKeySuffix = "ploc_v1";
        public const string CloseReasonKeySuffix = "close_reason_v1";
        public const string CloseReasonDisbandedValue = "disbanded";
        public const string CloseReasonHostLeftValue = "host_left";
        public const string CloseReasonSessionEndedValue = "session_ended";
        public const string CloseReasonAdminClosedValue = "admin_closed";

        private static readonly string[] ReservedSuffixes =
        {
            "session", "generation", "state", "host", SeatsKeySuffix, Locked, AccessSalt, AccessVerifier, AccessIterations,
            RoomCodeKeySuffix, PingLocationKeySuffix, CloseReasonKeySuffix
        };

        public static bool TrySanitizePingLocation(string pingLocation, out string sanitized)
        {
            sanitized = string.Empty;
            if (string.IsNullOrWhiteSpace(pingLocation))
            {
                return false;
            }

            string trimmed = pingLocation.Trim();
            if (trimmed.Length > MaximumValueLength ||
                trimmed.IndexOf('\0') >= 0 ||
                Encoding.UTF8.GetByteCount(trimmed) > MaximumValueLength)
            {
                return false;
            }

            sanitized = trimmed;
            return true;
        }

        public static string CloseReasonToString(RoomClosedReason reason)
        {
            switch (reason)
            {
                case RoomClosedReason.HostDisbanded:
                    return CloseReasonDisbandedValue;
                case RoomClosedReason.HostLeft:
                    return CloseReasonHostLeftValue;
                case RoomClosedReason.SessionEnded:
                    return CloseReasonSessionEndedValue;
                case RoomClosedReason.AdminClosed:
                    return CloseReasonAdminClosedValue;
                default:
                    return string.Empty;
            }
        }

        public static bool TryReadCloseReason(string value, out RoomClosedReason reason)
        {
            if (string.Equals(value, CloseReasonDisbandedValue, StringComparison.Ordinal))
            {
                reason = RoomClosedReason.HostDisbanded;
                return true;
            }

            if (string.Equals(value, CloseReasonHostLeftValue, StringComparison.Ordinal))
            {
                reason = RoomClosedReason.HostLeft;
                return true;
            }

            if (string.Equals(value, CloseReasonSessionEndedValue, StringComparison.Ordinal))
            {
                reason = RoomClosedReason.SessionEnded;
                return true;
            }

            if (string.Equals(value, CloseReasonAdminClosedValue, StringComparison.Ordinal))
            {
                reason = RoomClosedReason.AdminClosed;
                return true;
            }

            reason = RoomClosedReason.None;
            return false;
        }

        /// <summary>
        /// Pre-checks whether all non-host human guest seats can be serialized into the 255-character
        /// Steam lobby metadata limit (approximately 12 guests with 17-digit SteamIDs).
        /// </summary>
        public static bool CanFormatSeatsWithinLimit(
            IReadOnlyList<RoomMember> members,
            out int requiredLength,
            out int omittedCount)
        {
            requiredLength = 0;
            omittedCount = 0;
            if (members == null || members.Count == 0)
            {
                return true;
            }

            int fitLength = 0;
            for (int i = 0; i < members.Count; i++)
            {
                RoomMember member = members[i];
                if (member.IsHost || member.IsBot || member.SeatIndex <= 0)
                {
                    continue;
                }

                if (!ulong.TryParse(member.User.Id.Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId) ||
                    steamId == 0)
                {
                    continue;
                }

                int tokenLength = steamId.ToString(CultureInfo.InvariantCulture).Length + 1 +
                                  member.SeatIndex.ToString(CultureInfo.InvariantCulture).Length;
                int totalNeeded = requiredLength > 0 ? tokenLength + 1 : tokenLength;
                requiredLength += totalNeeded;

                int fitNeeded = fitLength > 0 ? tokenLength + 1 : tokenLength;
                if (fitLength + fitNeeded <= MaximumValueLength)
                {
                    fitLength += fitNeeded;
                }
                else
                {
                    omittedCount++;
                }
            }

            return omittedCount == 0 && requiredLength <= MaximumValueLength;
        }

        /// <summary>
        /// Formats non-host human guest seats while reporting whether any guests had to be omitted
        /// due to Steam's 255-character lobby metadata limit.
        /// </summary>
        public static bool TryFormatSeats(
            IReadOnlyList<RoomMember> members,
            out string encoded,
            out int omittedCount)
        {
            encoded = string.Empty;
            omittedCount = 0;
            if (members == null || members.Count == 0)
            {
                return true;
            }

            var sb = new StringBuilder(64);
            for (int i = 0; i < members.Count; i++)
            {
                RoomMember member = members[i];
                if (member.IsHost || member.IsBot || member.SeatIndex <= 0)
                {
                    continue;
                }

                if (!ulong.TryParse(member.User.Id.Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId) ||
                    steamId == 0)
                {
                    continue;
                }

                string token = steamId.ToString(CultureInfo.InvariantCulture) + ":" +
                               member.SeatIndex.ToString(CultureInfo.InvariantCulture);
                int needed = sb.Length > 0 ? token.Length + 1 : token.Length;
                if (sb.Length + needed > MaximumValueLength)
                {
                    omittedCount++;
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.Append(',');
                }

                sb.Append(token);
            }

            encoded = sb.ToString();
            return omittedCount == 0;
        }

        public static string FormatSeats(IReadOnlyList<RoomMember> members)
        {
            TryFormatSeats(members, out string encoded, out _);
            return encoded;
        }

        public static bool TryParseSeats(string value, out IReadOnlyDictionary<ulong, int> seats)
        {
            seats = null;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var map = new Dictionary<ulong, int>();
            var usedSeats = new HashSet<int>();
            string[] entries = value.Split(',');
            for (int i = 0; i < entries.Length; i++)
            {
                string entry = entries[i].Trim();
                if (entry.Length == 0)
                    continue;
                int sep = entry.IndexOf(':');
                if (sep <= 0 || sep >= entry.Length - 1)
                    continue;
                if (!ulong.TryParse(entry.Substring(0, sep), NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId) || steamId == 0)
                    continue;
                if (!int.TryParse(entry.Substring(sep + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int seatIndex) || seatIndex <= 0)
                    continue;
                if (!map.ContainsKey(steamId) && usedSeats.Add(seatIndex))
                    map.Add(steamId, seatIndex);
            }

            if (map.Count == 0)
                return false;
            seats = map;
            return true;
        }

        public static IReadOnlyDictionary<string, string> Create(
            string prefix,
            RoomCreateOptions options,
            SessionId sessionId,
            long sessionGeneration,
            PlatformUserId hostId)
        {
            return Create(prefix, options, sessionId, sessionGeneration, hostId, string.Empty, string.Empty);
        }

        public static IReadOnlyDictionary<string, string> Create(
            string prefix,
            RoomCreateOptions options,
            SessionId sessionId,
            long sessionGeneration,
            PlatformUserId hostId,
            string roomCode,
            string pingLocation = "")
        {
            OperationResult<IReadOnlyDictionary<string, string>> result =
                TryCreate(prefix, options, sessionId, sessionGeneration, hostId, roomCode, pingLocation);
            if (!result.Succeeded)
            {
                throw new ArgumentException(result.MessageKey + " (" + string.Join(", ", result.MessageArguments) + ")", nameof(options));
            }

            return result.Value;
        }

        internal static OperationResult<IReadOnlyDictionary<string, string>> TryCreate(
            string prefix,
            RoomCreateOptions options,
            SessionId sessionId,
            long sessionGeneration,
            PlatformUserId hostId)
        {
            return TryCreate(prefix, options, sessionId, sessionGeneration, hostId, string.Empty, string.Empty);
        }

        internal static OperationResult<IReadOnlyDictionary<string, string>> TryCreate(
            string prefix,
            RoomCreateOptions options,
            SessionId sessionId,
            long sessionGeneration,
            PlatformUserId hostId,
            string roomCode,
            string pingLocation)
        {
            string normalizedPrefix = NormalizePrefix(prefix);
            Dictionary<string, string> values = CreateCompatibilityValues(
                normalizedPrefix, options.Compatibility, options.ProtocolVersion);
            values[normalizedPrefix + "session"] = sessionId.Value;
            values[normalizedPrefix + "generation"] = sessionGeneration.ToString(CultureInfo.InvariantCulture);
            values[normalizedPrefix + "state"] = "waiting";
            values[normalizedPrefix + "host"] = hostId.Value;
            values[normalizedPrefix + "visibility"] = VisibilityToString(options.Visibility);
            values[normalizedPrefix + "joinable"] = "1";
            RoomPasswordAccess access = options.Policy.PasswordAccess;
            if (access.IsLocked)
            {
                values[normalizedPrefix + Locked] = "1";
                values[normalizedPrefix + AccessSalt] = access.Salt;
                values[normalizedPrefix + AccessVerifier] = access.Verifier;
                values[normalizedPrefix + AccessIterations] = access.Iterations.ToString(CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrWhiteSpace(roomCode))
            {
                if (!RoomCodeUtility.TryNormalize(roomCode, out string normalizedCode))
                {
                    return OperationResult<IReadOnlyDictionary<string, string>>.Failure(
                        MultiplayerErrorCode.InvalidArgument,
                        "multiplayer.steam.metadata_room_code_invalid",
                        roomCode);
                }

                values[normalizedPrefix + RoomCodeKeySuffix] = normalizedCode;
            }

            // Oversized (>255 char) or missing ping location degrades gracefully to Unknown without failing create.
            if (TrySanitizePingLocation(pingLocation, out string sanitizedPingLocation))
            {
                values[normalizedPrefix + PingLocationKeySuffix] = sanitizedPingLocation;
            }

            return AddCustomMetadata(normalizedPrefix, values, options.Policy.CustomMetadata);
        }

        internal static OperationResult<IReadOnlyDictionary<string, string>> CreateSearchFilters(
            string prefix,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            IReadOnlyDictionary<string, string> filters)
        {
            OperationResult descriptor = CompatibilityValidator.ValidateDescriptor(compatibility, protocolVersion);
            if (!descriptor.Succeeded)
            {
                return OperationResult<IReadOnlyDictionary<string, string>>.FromFailure(descriptor);
            }

            string normalizedPrefix = NormalizePrefix(prefix);
            Dictionary<string, string> values = CreateCompatibilityValues(normalizedPrefix, compatibility, protocolVersion);
            values[normalizedPrefix + "visibility"] = "public";
            values[normalizedPrefix + "joinable"] = "1";

            var combined = AddCustomMetadata(normalizedPrefix, values, filters);
            if (!combined.Succeeded)
            {
                return combined;
            }

            OperationResult valid = ValidateValues(values);
            return valid.Succeeded ? combined : OperationResult<IReadOnlyDictionary<string, string>>.FromFailure(valid);
        }

        /// <summary>
        /// Builds minimal server-side search filters matching ONLY <c>&lt;prefix&gt;code_v1</c> so private,
        /// full, 51st+, and BuildIgnore lobbies are returned and accurately classified on the client.
        /// </summary>
        internal static OperationResult<IReadOnlyDictionary<string, string>> CreateRoomCodeSearchFilters(
            string prefix,
            string roomCode)
        {
            if (!RoomCodeUtility.TryNormalize(roomCode, out string normalizedCode))
            {
                return OperationResult<IReadOnlyDictionary<string, string>>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.steam.room_code_invalid",
                    roomCode ?? string.Empty);
            }

            string normalizedPrefix = NormalizePrefix(prefix);
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [normalizedPrefix + RoomCodeKeySuffix] = normalizedCode
            };
            OperationResult valid = ValidateValues(values);
            return valid.Succeeded
                ? OperationResult<IReadOnlyDictionary<string, string>>.Success(values)
                : OperationResult<IReadOnlyDictionary<string, string>>.FromFailure(valid);
        }

        private static Dictionary<string, string> CreateCompatibilityValues(
            string prefix, CompatibilityDescriptor compatibility, string protocolVersion)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [prefix + "product"] = compatibility.ProductId,
                [prefix + "protocol"] = protocolVersion,
                [prefix + "game_protocol"] = compatibility.GameProtocolVersion,
                [prefix + "content"] = compatibility.ContentRevision,
                [prefix + "build"] = compatibility.BuildVersion,
                [prefix + "room"] = compatibility.GameRoomId
            };
        }

        private static OperationResult<IReadOnlyDictionary<string, string>> AddCustomMetadata(
            string prefix, Dictionary<string, string> values, IReadOnlyDictionary<string, string> customMetadata)
        {
            if (customMetadata == null || customMetadata.Count == 0)
            {
                return OperationResult<IReadOnlyDictionary<string, string>>.Success(values);
            }

            var reserved = new HashSet<string>(values.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (string suffix in ReservedSuffixes)
            {
                reserved.Add(prefix + suffix);
            }

            foreach (KeyValuePair<string, string> pair in customMetadata)
            {
                if (!IsValidValue(pair))
                {
                    return OperationResult<IReadOnlyDictionary<string, string>>.FromFailure(InvalidValue(pair.Key));
                }

                if (!reserved.Add(pair.Key))
                {
                    return OperationResult<IReadOnlyDictionary<string, string>>.Failure(
                        MultiplayerErrorCode.InvalidConfiguration, "multiplayer.steam.metadata_key_conflict", pair.Key);
                }

                values.Add(pair.Key, pair.Value);
            }

            return OperationResult<IReadOnlyDictionary<string, string>>.Success(values);
        }

        public static OperationResult<SteamRoomDescriptor> Read(
            string prefix,
            Func<string, string> readValue)
        {
            if (readValue == null)
            {
                throw new ArgumentNullException(nameof(readValue));
            }

            string normalizedPrefix = NormalizePrefix(prefix);
            string product = ReadRequired(normalizedPrefix, "product", readValue);
            string protocol = ReadRequired(normalizedPrefix, "protocol", readValue);
            string gameProtocol = ReadRequired(normalizedPrefix, "game_protocol", readValue);
            string content = ReadRequired(normalizedPrefix, "content", readValue);
            string build = ReadRequired(normalizedPrefix, "build", readValue);
            string room = ReadRequired(normalizedPrefix, "room", readValue);
            string session = ReadRequired(normalizedPrefix, "session", readValue);
            string generationValue = ReadRequired(normalizedPrefix, "generation", readValue);
            string state = ReadRequired(normalizedPrefix, "state", readValue);
            string host = ReadRequired(normalizedPrefix, "host", readValue);
            string visibility = ReadRequired(normalizedPrefix, "visibility", readValue);
            string joinableValue = ReadRequired(normalizedPrefix, "joinable", readValue);

            if (string.IsNullOrWhiteSpace(product) || string.IsNullOrWhiteSpace(protocol) ||
                string.IsNullOrWhiteSpace(gameProtocol) || string.IsNullOrWhiteSpace(content) ||
                string.IsNullOrWhiteSpace(build) || string.IsNullOrWhiteSpace(room) ||
                string.IsNullOrWhiteSpace(session) || string.IsNullOrWhiteSpace(host) ||
                (joinableValue != "0" && joinableValue != "1"))
            {
                return OperationResult<SteamRoomDescriptor>.Failure(
                    MultiplayerErrorCode.JoinFailed,
                    "multiplayer.steam.metadata_missing");
            }

            long generation;
            if (!long.TryParse(generationValue, NumberStyles.None, CultureInfo.InvariantCulture, out generation) || generation < 1)
            {
                return OperationResult<SteamRoomDescriptor>.Failure(
                    MultiplayerErrorCode.SessionMismatch,
                    "multiplayer.steam.metadata_generation_invalid");
            }

            SessionPhase phase;
            bool started;
            bool stateJoinable;
            if (!TryReadState(state, out phase, out started, out stateJoinable))
            {
                return OperationResult<SteamRoomDescriptor>.Failure(
                    MultiplayerErrorCode.JoinFailed,
                    "multiplayer.steam.metadata_state_invalid",
                    state);
            }

            RoomVisibility roomVisibility;
            if (!TryReadVisibility(visibility, out roomVisibility))
            {
                return OperationResult<SteamRoomDescriptor>.Failure(
                    MultiplayerErrorCode.JoinFailed,
                    "multiplayer.steam.metadata_visibility_invalid",
                    visibility);
            }

            string lockedValue = ReadRequired(normalizedPrefix, Locked, readValue);
            RoomPasswordAccess access = default;
            if (!string.IsNullOrEmpty(lockedValue) && lockedValue != "0" &&
                !RoomPasswordAccess.TryRead(
                    lockedValue,
                    ReadRequired(normalizedPrefix, AccessSalt, readValue),
                    ReadRequired(normalizedPrefix, AccessVerifier, readValue),
                    ReadRequired(normalizedPrefix, AccessIterations, readValue),
                    out access))
            {
                return OperationResult<SteamRoomDescriptor>.Failure(
                    MultiplayerErrorCode.JoinFailed,
                    "multiplayer.steam.metadata_access_invalid");
            }

            string rawCode = ReadRequired(normalizedPrefix, RoomCodeKeySuffix, readValue);
            string normalizedRoomCode = RoomCodeUtility.TryNormalize(rawCode, out string validCode)
                ? validCode
                : string.Empty;

            string rawPingLoc = ReadRequired(normalizedPrefix, PingLocationKeySuffix, readValue);
            string sanitizedPingLoc = TrySanitizePingLocation(rawPingLoc, out string validPingLoc)
                ? validPingLoc
                : string.Empty;

            string rawCloseReason = ReadRequired(normalizedPrefix, CloseReasonKeySuffix, readValue);
            TryReadCloseReason(rawCloseReason, out RoomClosedReason closedReason);

            bool explicitJoinable = joinableValue == "1";
            TryParseSeats(ReadRequired(normalizedPrefix, SeatsKeySuffix, readValue), out IReadOnlyDictionary<ulong, int> publishedSeats);
            SteamRoomDescriptor descriptor = new SteamRoomDescriptor(
                product,
                protocol,
                gameProtocol,
                content,
                build,
                room,
                new SessionId(session),
                generation,
                phase,
                new PlatformUserId(host),
                roomVisibility,
                stateJoinable && explicitJoinable && closedReason == RoomClosedReason.None,
                started,
                access,
                publishedSeats,
                normalizedRoomCode,
                sanitizedPingLoc,
                closedReason);
            return OperationResult<SteamRoomDescriptor>.Success(descriptor);
        }

        public static string NormalizePrefix(string prefix)
        {
            string value = string.IsNullOrWhiteSpace(prefix) ? "ze_" : prefix.Trim();
            return value.EndsWith("_", StringComparison.Ordinal) ? value : value + "_";
        }

        public static OperationResult ValidateValues(IReadOnlyDictionary<string, string> values)
        {
            if (values == null || values.Count == 0)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidConfiguration,
                    "multiplayer.steam.metadata_empty");
            }

            foreach (KeyValuePair<string, string> pair in values)
            {
                if (!IsValidValue(pair))
                {
                    return InvalidValue(pair.Key);
                }
            }

            return OperationResult.Success();
        }

        private static bool IsValidValue(KeyValuePair<string, string> pair)
        {
            return !string.IsNullOrWhiteSpace(pair.Key) &&
                Encoding.UTF8.GetByteCount(pair.Key) <= Steamworks.Constants.k_nMaxLobbyKeyLength &&
                pair.Key.IndexOf('\0') < 0 &&
                pair.Value != null && pair.Value.Length <= MaximumValueLength && pair.Value.IndexOf('\0') < 0;
        }

        private static OperationResult InvalidValue(string key)
        {
            return OperationResult.Failure(
                MultiplayerErrorCode.InvalidConfiguration,
                "multiplayer.steam.metadata_value_invalid",
                key ?? string.Empty);
        }

        private static string ReadRequired(string prefix, string key, Func<string, string> readValue)
        {
            return readValue(prefix + key) ?? string.Empty;
        }

        private static string VisibilityToString(RoomVisibility visibility)
        {
            if (visibility == RoomVisibility.Public)
            {
                return "public";
            }

            return visibility == RoomVisibility.FriendsOnly ? "friends" : "private";
        }

        private static bool TryReadVisibility(string value, out RoomVisibility visibility)
        {
            if (string.Equals(value, "public", StringComparison.Ordinal))
            {
                visibility = RoomVisibility.Public;
                return true;
            }

            if (string.Equals(value, "friends", StringComparison.Ordinal))
            {
                visibility = RoomVisibility.FriendsOnly;
                return true;
            }

            if (string.Equals(value, "private", StringComparison.Ordinal))
            {
                visibility = RoomVisibility.Private;
                return true;
            }

            visibility = RoomVisibility.Private;
            return false;
        }

        private static bool TryReadState(
            string value,
            out SessionPhase phase,
            out bool started,
            out bool joinable)
        {
            started = false;
            joinable = true;
            if (string.Equals(value, "waiting", StringComparison.Ordinal))
            {
                phase = SessionPhase.InRoom;
                return true;
            }

            if (string.Equals(value, "connecting", StringComparison.Ordinal))
            {
                phase = SessionPhase.Connecting;
                return true;
            }

            if (string.Equals(value, "ready", StringComparison.Ordinal))
            {
                phase = SessionPhase.Ready;
                return true;
            }

            if (string.Equals(value, "starting", StringComparison.Ordinal))
            {
                phase = SessionPhase.Starting;
                joinable = false;
                return true;
            }

            if (string.Equals(value, "ingame", StringComparison.Ordinal))
            {
                phase = SessionPhase.InGame;
                started = true;
                return true;
            }

            if (string.Equals(value, "closed", StringComparison.Ordinal))
            {
                phase = SessionPhase.Recovery;
                joinable = false;
                return true;
            }

            phase = SessionPhase.Failed;
            return false;
        }
    }
}
#endif
