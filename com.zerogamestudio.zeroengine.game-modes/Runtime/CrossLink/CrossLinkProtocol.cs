using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

#nullable enable

namespace ZeroEngine.CrossLink
{
    public static class CrossLinkEventTypes
    {
        public const string SessionStarted = "session.started";
        public const string SessionVictory = "session.victory";
        public const string SessionDefeat = "session.defeat";
        public const string BossEntered = "boss.entered";
        public const string BossDefeated = "boss.defeated";
        public const string AchievementUnlocked = "achievement.unlocked";
        public const string CharacterChanged = "character.changed";
        public const string MilestoneReached = "milestone.reached";
        public const string GrantIssued = "grant.issued";
    }

    public static class CrossLinkProtocol
    {
        public const string SnapshotSchemaV1 = "zerolink.snapshot.v1";
        public const string EventSchemaV1 = "zerolink.event.v1";
        public const string GrantSchemaV1 = "zerolink.grant.v1";
        public const string EndpointSchemaV1 = "zerolink.endpoint.v1";
        public const string HelloSchemaV1 = "zerolink.hello.v1";
        public const string HelloAckSchemaV1 = "zerolink.hello_ack.v1";
        public const string PingSchemaV1 = "zerolink.ping.v1";
        public const string PongSchemaV1 = "zerolink.pong.v1";
        public const string ClaimLedgerSchemaV1 = "zerolink.claims.v1";
        public const string TransportNdjsonTcpV1 = "ndjson_tcp_v1";
        public const string RootEnvVar = "ZERO_LINK_ROOT";

        public const int MaxIdLength = 64;
        public const int MaxSnapshotBytes = 4 * 1024 * 1024;
        public const int MaxGrantBytes = 64 * 1024;
        public const int MaxLineBytes = 64 * 1024;
        public const int MaxEventsPerPoll = 128;

        internal static readonly Encoding Utf8NoBom = new UTF8Encoding(false, true);

        public static string ResolveRootDirectory(string? overrideRoot = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideRoot)) return Path.GetFullPath(overrideRoot);
            var envRoot = Environment.GetEnvironmentVariable(RootEnvVar);
            if (!string.IsNullOrWhiteSpace(envRoot)) return Path.GetFullPath(envRoot);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                return Path.Combine(localAppData, "ZeroGameStudio", "ZeroLink");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(string.IsNullOrWhiteSpace(home) ? "." : home, ".zerogamestudio", "ZeroLink");
        }

        public static bool IsSafeId(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value!.Length > MaxIdLength) return false;
            if (value.Contains("..", StringComparison.Ordinal)) return false;
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) return false;
            }
            return true;
        }

        public static long UtcNowUnixSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        public static long UtcNowUnixMillis() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public static bool TryWriteAtomicBytes(string targetPath, byte[] bytes, out string? error)
        {
            error = null;
            try
            {
                var dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = targetPath + $".tmp.{Guid.NewGuid():N}";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(targetPath)) File.Replace(tmp, targetPath, null, true);
                else File.Move(tmp, targetPath);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool TryReadBoundedUtf8(string path, int maxBytes, out string content)
        {
            content = string.Empty;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length <= 0 || fs.Length > maxBytes) return false;
                var buf = new byte[fs.Length];
                var read = 0;
                while (read < buf.Length)
                {
                    var n = fs.Read(buf, read, buf.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                content = Utf8NoBom.GetString(buf, 0, read);
                return true;
            }
            catch { return false; }
        }

        public static bool TryParseObject(string? json, out JObject? obj)
        {
            obj = null;
            if (string.IsNullOrWhiteSpace(json)) return false;
            try { obj = JObject.Parse(json); return obj != null; }
            catch { return false; }
        }

        public static string SerializeCompact(JToken token) => token.ToString(Formatting.None);
        public static string SerializeCanonicalSorted(JObject obj) => SortToken(obj).ToString(Formatting.None);

        private static JToken SortToken(JToken token)
        {
            if (token is JObject o)
            {
                var props = new List<JProperty>(o.Properties());
                props.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                var sorted = new JObject();
                for (var i = 0; i < props.Count; i++) sorted.Add(props[i].Name, SortToken(props[i].Value));
                return sorted;
            }
            if (token is JArray a)
            {
                var arr = new JArray();
                for (var i = 0; i < a.Count; i++) arr.Add(SortToken(a[i]));
                return arr;
            }
            return token.DeepClone();
        }
    }

    public sealed class CrossLinkEvent
    {
        public CrossLinkEvent(
            string sourceGame,
            long seq,
            long timestampUnixMs,
            string eventType,
            IReadOnlyList<string>? semanticTags = null,
            JObject? payload = null)
        {
            SourceGame = sourceGame ?? string.Empty;
            Seq = seq;
            TimestampUnixMs = timestampUnixMs;
            EventType = eventType ?? string.Empty;
            Tags = semanticTags ?? Array.Empty<string>();
            Payload = payload != null ? (JObject)payload.DeepClone() : new JObject();
        }

        public CrossLinkEvent(
            string sourceGame,
            long seq,
            long timestampUnixMs,
            string eventType,
            IReadOnlyList<string>? semanticTags,
            IReadOnlyDictionary<string, string>? stringPayload)
            : this(sourceGame, seq, timestampUnixMs, eventType, semanticTags, FromStringMap(stringPayload))
        {
        }

        public string SourceGame { get; }
        public long Seq { get; }
        public long TimestampUnixMs { get; }
        public string EventType { get; }
        public string EventId => $"{SourceGame}_{Seq}";
        public IReadOnlyList<string> Tags { get; }
        public JObject Payload { get; }

        public bool TryGetString(string path, out string value)
        {
            var tok = Payload.SelectToken(path);
            if (tok != null && tok.Type != JTokenType.Null)
            {
                value = tok.Type == JTokenType.String ? (tok.Value<string>() ?? string.Empty) : tok.ToString(Formatting.None);
                return true;
            }
            value = string.Empty;
            return false;
        }

        public bool TryGetDouble(string path, out double value)
        {
            var tok = Payload.SelectToken(path);
            if (tok != null && (tok.Type == JTokenType.Integer || tok.Type == JTokenType.Float))
            {
                value = tok.Value<double>();
                return true;
            }
            if (tok != null && tok.Type == JTokenType.String &&
                double.TryParse(tok.Value<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return true;
            value = 0;
            return false;
        }

        public bool TryGetBool(string path, out bool value)
        {
            var tok = Payload.SelectToken(path);
            if (tok != null && tok.Type == JTokenType.Boolean) { value = tok.Value<bool>(); return true; }
            value = false;
            return false;
        }

        public bool HasTag(string tag)
        {
            for (var i = 0; i < Tags.Count; i++)
                if (string.Equals(Tags[i], tag, StringComparison.Ordinal)) return true;
            return false;
        }

        public JObject ToEnvelopeJson() => new()
        {
            ["schema"] = CrossLinkProtocol.EventSchemaV1,
            ["source_game"] = SourceGame,
            ["seq"] = Seq,
            ["ts_unix_ms"] = TimestampUnixMs,
            ["event_type"] = EventType,
            ["semantic_tags"] = new JArray(Tags),
            ["payload"] = Payload.DeepClone()
        };

        public static bool TryFromEnvelopeJson(JObject obj, out CrossLinkEvent? ev)
        {
            ev = null;
            if (!string.Equals(obj.Value<string>("schema"), CrossLinkProtocol.EventSchemaV1, StringComparison.Ordinal)) return false;
            var sourceGame = obj.Value<string>("source_game");
            var eventType = obj.Value<string>("event_type");
            if (!CrossLinkProtocol.IsSafeId(sourceGame) || !CrossLinkProtocol.IsSafeId(eventType)) return false;
            var tags = new List<string>();
            if (obj["semantic_tags"] is JArray arr)
                foreach (var t in arr) if (t.Type == JTokenType.String) tags.Add(t.Value<string>() ?? string.Empty);
            ev = new CrossLinkEvent(
                sourceGame!,
                obj.Value<long?>("seq") ?? 0L,
                obj.Value<long?>("ts_unix_ms") ?? 0L,
                eventType!,
                tags,
                obj["payload"] as JObject);
            return true;
        }

        private static JObject FromStringMap(IReadOnlyDictionary<string, string>? map)
        {
            var o = new JObject();
            if (map != null) foreach (var kv in map) o[kv.Key] = kv.Value;
            return o;
        }
    }
}
