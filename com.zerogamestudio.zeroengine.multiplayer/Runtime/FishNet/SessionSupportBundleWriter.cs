#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Multiplayer.FishNet
{
    [Serializable]
    public sealed class SessionSupportEvent
    {
        [SerializeField] private string timestampUtc;
        [SerializeField] private string eventName;
        [SerializeField] private string phase;
        [SerializeField] private string resultCode;
        [SerializeField] private string sessionHash;

        internal SessionSupportEvent(string eventName, string phase, string resultCode, string sessionHash)
        {
            timestampUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            this.eventName = SessionSupportBundleWriter.SanitizeToken(eventName, 48);
            this.phase = SessionSupportBundleWriter.SanitizeToken(phase, 48);
            this.resultCode = SessionSupportBundleWriter.SanitizeToken(resultCode, 64);
            this.sessionHash = SessionSupportBundleWriter.NormalizeHash(sessionHash);
        }

        public string TimestampUtc => timestampUtc;
        public string EventName => eventName;
        public string Phase => phase;
        public string ResultCode => resultCode;
        public string SessionHash => sessionHash;
    }

    public sealed class SessionSupportEventRing
    {
        public const int Capacity = 64;
        private readonly object _gate = new();
        private readonly Queue<SessionSupportEvent> _events = new(Capacity);

        /// <summary>The optional session hash is produced by SessionSupportBundleWriter.HashIdentifier.</summary>
        public SessionSupportEvent Record(string eventName, string phase, string resultCode, string sessionHash = null)
        {
            var entry = new SessionSupportEvent(eventName, phase, resultCode, sessionHash);
            lock (_gate)
            {
                if (_events.Count == Capacity) _events.Dequeue();
                _events.Enqueue(entry);
            }
            return entry;
        }

        public SessionSupportEvent[] CopyRecent()
        {
            lock (_gate) return _events.ToArray();
        }

        public void Reset()
        {
            lock (_gate) _events.Clear();
        }
    }

    public sealed class SessionSupportSnapshot
    {
        public string ReleaseChannel { get; set; }
        public string PolicyRevision { get; set; }
        public string BuildVersion { get; set; }
        public string ProtocolVersion { get; set; }
        public string ContentRevision { get; set; }
        public string LobbyId { get; set; }
        public string SessionId { get; set; }
        public string RetainedSessionHash { get; set; }
        public string SessionPhase { get; set; }
        public string AuthorityRole { get; set; }
        public int SeatCount { get; set; }
        public long RoundTripTimeMilliseconds { get; set; }
        public string ProtocolErrorCode { get; set; }
        public string ContentErrorCode { get; set; }
        public SessionSupportEvent[] RecentEvents { get; set; }
    }

    public readonly struct SessionSupportField
    {
        private SessionSupportField(string name, string jsonValue, bool identifier)
        {
            if (!SessionSupportBundleWriter.IsSafeName(name))
                throw new ArgumentException("Use an alphanumeric support field name, with optional underscores or hyphens.", nameof(name));
            if (!identifier && MustHash(name))
                throw new ArgumentException("Use Identifier for a potentially identifying support field.", nameof(name));
            Name = name;
            JsonValue = jsonValue;
        }

        internal string Name { get; }
        internal string JsonValue { get; }

        public static SessionSupportField Metric(string name, long value) =>
            new(name, value.ToString(CultureInfo.InvariantCulture), identifier: false);

        public static SessionSupportField EnumValue<T>(string name, T value) where T : struct, Enum
        {
            string token = Enum.IsDefined(typeof(T), value) ? value.ToString() : null;
            return new SessionSupportField(name, "\"" + SessionSupportBundleWriter.SanitizeToken(token, 64) + "\"",
                identifier: false);
        }

        public static SessionSupportField Identifier(string name, string value) =>
            new(name, "\"" + SessionSupportBundleWriter.HashIdentifier(value) + "\"", identifier: true);

        private static bool MustHash(string name)
        {
            return name.EndsWith("id", StringComparison.OrdinalIgnoreCase)
                || name.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ticket", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("credential", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    public static class SessionSupportBundleWriter
    {
        private const string HashPrefix = "sha256:";
        private const int DigestBytesInBundle = 16;

        private static readonly string[] ReservedNames =
        {
            "schemaVersion", "generatedAtUtc", "releaseChannel", "policyRevision", "buildVersion", "unityVersion",
            "buildType", "platform", "operatingSystem", "protocolVersion", "contentRevision", "lobbyHash",
            "sessionHash", "sessionPhase", "authorityRole", "seatCount", "roundTripTimeMilliseconds",
            "protocolErrorCode", "contentErrorCode", "recentEvents"
        };

        [Serializable]
        private sealed class Bundle
        {
            public int schemaVersion = 1;
            public string generatedAtUtc;
            public string releaseChannel;
            public string policyRevision;
            public string buildVersion;
            public string unityVersion;
            public string buildType;
            public string platform;
            public string operatingSystem;
            public string protocolVersion;
            public string contentRevision;
            public string lobbyHash;
            public string sessionHash;
            public string sessionPhase;
            public string authorityRole;
            public int seatCount;
            public long roundTripTimeMilliseconds;
            public string protocolErrorCode;
            public string contentErrorCode;
            public SessionSupportEvent[] recentEvents;
        }

        public static bool TryCreateJson(SessionSupportSnapshot snapshot, out string json, out string error,
            IReadOnlyList<SessionSupportField> extensions = null)
        {
            json = string.Empty;
            if (snapshot == null)
            {
                error = "Support snapshot is unavailable.";
                return false;
            }

            var bundle = new Bundle
            {
                generatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                releaseChannel = Limit(snapshot.ReleaseChannel),
                policyRevision = Limit(snapshot.PolicyRevision),
                buildVersion = Limit(snapshot.BuildVersion),
                unityVersion = Application.unityVersion,
#if DEVELOPMENT_BUILD
                buildType = "Development",
#else
                buildType = "Release",
#endif
                platform = Application.platform.ToString(),
                operatingSystem = SystemInfo.operatingSystem,
                protocolVersion = Limit(snapshot.ProtocolVersion),
                contentRevision = Limit(snapshot.ContentRevision),
                lobbyHash = HashIdentifier(snapshot.LobbyId),
                sessionHash = string.IsNullOrEmpty(snapshot.SessionId)
                    ? NormalizeHash(snapshot.RetainedSessionHash)
                    : HashIdentifier(snapshot.SessionId),
                sessionPhase = Limit(snapshot.SessionPhase),
                authorityRole = Limit(snapshot.AuthorityRole),
                seatCount = Math.Max(0, snapshot.SeatCount),
                roundTripTimeMilliseconds = Math.Max(0L, snapshot.RoundTripTimeMilliseconds),
                protocolErrorCode = Limit(snapshot.ProtocolErrorCode),
                contentErrorCode = Limit(snapshot.ContentErrorCode),
                recentEvents = snapshot.RecentEvents ?? Array.Empty<SessionSupportEvent>()
            };

            string baseJson = JsonUtility.ToJson(bundle, true);
            if (extensions == null || extensions.Count == 0)
            {
                json = baseJson;
                error = string.Empty;
                return true;
            }

            var names = new HashSet<string>(ReservedNames, StringComparer.OrdinalIgnoreCase);
            var result = new StringBuilder(baseJson.Substring(0, baseJson.LastIndexOf('}')).TrimEnd());
            foreach (SessionSupportField field in extensions)
            {
                if (string.IsNullOrEmpty(field.Name) || !names.Add(field.Name))
                {
                    error = "Support bundle contains an empty or overlapping extension field.";
                    return false;
                }
                result.Append(",\n  \"").Append(field.Name).Append("\": ").Append(field.JsonValue);
            }
            json = result.Append("\n}").ToString();
            error = string.Empty;
            return true;
        }

        public static bool TryWrite(SessionSupportSnapshot snapshot, string persistentRoot, int maximumBytes,
            out string outputPath, out string error, string filePrefix = "multiplayer-support",
            IReadOnlyList<SessionSupportField> extensions = null)
        {
            outputPath = string.Empty;
            if (!TryCreateJson(snapshot, out string json, out error, extensions)) return false;
            if (string.IsNullOrWhiteSpace(persistentRoot) || !IsSafeName(filePrefix))
            {
                error = "Support bundle output location is unavailable.";
                return false;
            }

            int limit = Math.Max(4096, Math.Min(262144, maximumBytes));
            if (Encoding.UTF8.GetByteCount(json) > limit)
            {
                error = $"Support bundle exceeded its {limit} byte limit.";
                return false;
            }

            string temporaryPath = null;
            bool ownsTemporaryFile = false;
            try
            {
                string directory = Path.Combine(persistentRoot, "SupportBundles");
                string fileName = filePrefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N") + ".json";
                string finalPath = Path.Combine(directory, fileName);
                Directory.CreateDirectory(directory);
                temporaryPath = finalPath + ".tmp";
                using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
                {
                    ownsTemporaryFile = true;
                    using var writer = new StreamWriter(output, new UTF8Encoding(false));
                    writer.Write(json);
                }
                File.Move(temporaryPath, finalPath);
                outputPath = finalPath;
                error = string.Empty;
                return true;
            }
            catch (Exception exception)
            {
                if (ownsTemporaryFile)
                {
                    try { File.Delete(temporaryPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                error = "Support bundle write failed: " + exception.GetType().Name;
                return false;
            }
        }

        public static string HashIdentifier(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            using SHA256 sha256 = SHA256.Create();
            byte[] hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(value.Trim()));
            var builder = new StringBuilder(HashPrefix, HashPrefix.Length + DigestBytesInBundle * 2);
            for (int i = 0; i < DigestBytesInBundle; i++)
                builder.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        internal static string NormalizeHash(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != HashPrefix.Length + DigestBytesInBundle * 2
                || !value.StartsWith(HashPrefix, StringComparison.Ordinal))
                return string.Empty;
            for (int i = HashPrefix.Length; i < value.Length; i++)
            {
                char c = value[i];
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return string.Empty;
            }
            return value;
        }

        internal static bool IsSafeName(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 48) return false;
            foreach (char c in value)
            {
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-') return false;
            }
            return true;
        }

        internal static string SanitizeToken(string value, int maximumLength)
        {
            if (string.IsNullOrWhiteSpace(value)) return "none";
            string trimmed = value.Trim();
            var output = new StringBuilder(Math.Min(trimmed.Length, maximumLength));
            for (int i = 0; i < trimmed.Length && output.Length < maximumLength; i++)
            {
                char c = trimmed[i];
                output.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            }
            return output.ToString();
        }

        private static string Limit(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "none";
            string trimmed = value.Trim();
            return trimmed.Length <= 128 ? trimmed : trimmed.Substring(0, 128);
        }
    }
}
#endif
