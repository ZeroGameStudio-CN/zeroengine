using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZeroEngine.Leaderboards.Catalog
{
    /// <summary>
    /// Strict zero-dependency JSON parser and serializer for public leaderboard catalogs and disk cache records.
    /// Rejects duplicate keys (including post-unescape duplicates), missing required fields, null-as-value,
    /// bool/int confusion, floats-as-int, integer overflow, invalid escapes, trailing tokens, and byte/depth/token floods.
    /// </summary>
    public static class LeaderboardCatalogJson
    {
        private const int MaxDepth = 8;
        private const int MaxTokens = 4096;
        private const int MaxMetaKeys = 16;
        private const int MaxMetaKeyBytes = 32;
        private const int MaxMetaValueBytes = 128;

        private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        public static bool TryParseSnapshot(
            byte[] utf8Bytes,
            int maxBytes,
            out LeaderboardCatalogSnapshot snapshot,
            out string reason)
        {
            snapshot = null;
            if (utf8Bytes == null || utf8Bytes.Length == 0 || utf8Bytes.Length > maxBytes)
            {
                reason = "invalid_size";
                return false;
            }
            string json;
            try
            {
                json = StrictUtf8.GetString(utf8Bytes);
            }
            catch (DecoderFallbackException)
            {
                reason = "invalid_utf8";
                return false;
            }
            return TryParseSnapshot(json, maxBytes, out snapshot, out reason);
        }

        public static bool TryParseSnapshot(
            string json,
            int maxBytes,
            out LeaderboardCatalogSnapshot snapshot,
            out string reason)
        {
            snapshot = null;
            if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) > maxBytes)
            {
                reason = "invalid_size";
                return false;
            }
            var reader = new StrictJsonReader(json);
            if (!reader.TryReadRootObject(out var root, out reason))
                return false;
            return TryBuildSnapshot(root, out snapshot, out reason);
        }

        public static bool TryParseCacheRecord(
            string json,
            int maxBytes,
            out LeaderboardCatalogCacheRecord record,
            out string reason)
        {
            record = null;
            if (string.IsNullOrEmpty(json) || Encoding.UTF8.GetByteCount(json) > maxBytes)
            {
                reason = "invalid_size";
                return false;
            }
            var reader = new StrictJsonReader(json);
            if (!reader.TryReadRootObject(out var root, out reason))
                return false;

            if (!CheckAllowedKeys(root, CacheRecordRequiredKeys, CacheRecordOptionalKeys, out reason))
                return false;
            if (!TryGetInt32(root, "formatVersion", out int formatVersion, out reason)) return false;
            if (!TryGetString(root, "endpoint", out string endpoint, out reason)) return false;
            if (!TryGetString(root, "channel", out string channel, out reason)) return false;
            if (!TryGetInt64(root, "fetchedAtUnix", out long fetchedAtUnix, out reason)) return false;

            string etag = null;
            if (root.TryGetValue("etag", out var etagVal) && etagVal.Kind != JsonKind.Null)
            {
                if (etagVal.Kind != JsonKind.String)
                {
                    reason = "invalid_etag_type";
                    return false;
                }
                etag = etagVal.StringValue;
            }

            if (!root.TryGetValue("snapshot", out var snapVal) || snapVal.Kind != JsonKind.Object)
            {
                reason = "missing_snapshot";
                return false;
            }
            if (!TryBuildSnapshot(snapVal.ObjectValue, out var snapshot, out reason))
                return false;

            record = new LeaderboardCatalogCacheRecord(formatVersion, endpoint, channel, etag, fetchedAtUnix, snapshot);
            reason = null;
            return true;
        }

        public static string SerializeSnapshot(LeaderboardCatalogSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var sb = new StringBuilder(512);
            WriteSnapshot(sb, snapshot);
            return sb.ToString();
        }

        public static string SerializeCacheRecord(LeaderboardCatalogCacheRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (record.Snapshot == null) throw new ArgumentException("Cache record snapshot is required.", nameof(record));
            var sb = new StringBuilder(1024);
            sb.Append('{');
            sb.Append("\"channel\":"); WriteJsonString(sb, record.Channel);
            sb.Append(",\"endpoint\":"); WriteJsonString(sb, record.Endpoint);
            sb.Append(",\"etag\":");
            if (record.ETag == null) sb.Append("null");
            else WriteJsonString(sb, record.ETag);
            sb.Append(",\"fetchedAtUnix\":"); sb.Append(record.FetchedAtUnix.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"formatVersion\":"); sb.Append(record.FormatVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"snapshot\":"); WriteSnapshot(sb, record.Snapshot);
            sb.Append('}');
            return sb.ToString();
        }

        private static readonly HashSet<string> SnapshotRequiredKeys = new(StringComparer.Ordinal)
        {
            "schemaVersion", "channel", "revision", "acceptNewRuns", "collectEvidence", "ttlSeconds", "noticeKey", "entries"
        };
        private static readonly HashSet<string> SnapshotOptionalKeys = new(StringComparer.Ordinal) { "meta" };

        private static readonly HashSet<string> EntryRequiredKeys = new(StringComparer.Ordinal)
        {
            "slot", "mode", "season", "logicalBoard", "submitBoard", "readBoard", "descending", "writable", "readonlyArchive"
        };
        private static readonly HashSet<string> EntryOptionalKeys = new(StringComparer.Ordinal) { "meta" };

        private static readonly HashSet<string> CacheRecordRequiredKeys = new(StringComparer.Ordinal)
        {
            "formatVersion", "endpoint", "channel", "fetchedAtUnix", "snapshot"
        };
        private static readonly HashSet<string> CacheRecordOptionalKeys = new(StringComparer.Ordinal) { "etag" };

        private static bool TryBuildSnapshot(
            Dictionary<string, JsonValue> obj,
            out LeaderboardCatalogSnapshot snapshot,
            out string reason)
        {
            snapshot = null;
            if (!TryGetInt32(obj, "schemaVersion", out int schemaVersion, out reason))
                return false;
            if (schemaVersion != LeaderboardCatalogValidator.SchemaVersion)
            {
                reason = "unsupported_schema";
                return false;
            }
            if (!CheckAllowedKeys(obj, SnapshotRequiredKeys, SnapshotOptionalKeys, out reason))
                return false;
            if (!TryGetString(obj, "channel", out string channel, out reason)) return false;
            if (!TryGetString(obj, "revision", out string revision, out reason)) return false;
            if (!TryGetBool(obj, "acceptNewRuns", out bool acceptNewRuns, out reason)) return false;
            if (!TryGetBool(obj, "collectEvidence", out bool collectEvidence, out reason)) return false;
            if (!TryGetInt32(obj, "ttlSeconds", out int ttlSeconds, out reason)) return false;
            if (!TryGetString(obj, "noticeKey", out string noticeKey, out reason)) return false;

            if (!obj.TryGetValue("entries", out var entriesVal) || entriesVal.Kind != JsonKind.Array)
            {
                reason = "invalid_entries";
                return false;
            }
            var rawEntries = entriesVal.ArrayValue;
            if (rawEntries.Count > LeaderboardCatalogValidator.MaxEntries)
            {
                reason = "invalid_entries";
                return false;
            }

            IReadOnlyDictionary<string, object> rootMeta = null;
            if (obj.TryGetValue("meta", out var rootMetaVal))
            {
                if (!TryParseBoundedMeta(rootMetaVal, out rootMeta, out reason))
                    return false;
            }

            var entries = new LeaderboardCatalogEntry[rawEntries.Count];
            for (int i = 0; i < rawEntries.Count; i++)
            {
                if (rawEntries[i].Kind != JsonKind.Object)
                {
                    reason = "invalid_entry";
                    return false;
                }
                if (!TryBuildEntry(rawEntries[i].ObjectValue, out entries[i], out reason))
                    return false;
            }

            snapshot = new LeaderboardCatalogSnapshot(
                schemaVersion, channel, revision, acceptNewRuns, collectEvidence, ttlSeconds, noticeKey, entries, rootMeta);
            reason = null;
            return true;
        }

        private static bool TryBuildEntry(
            Dictionary<string, JsonValue> obj,
            out LeaderboardCatalogEntry entry,
            out string reason)
        {
            entry = null;
            if (!CheckAllowedKeys(obj, EntryRequiredKeys, EntryOptionalKeys, out reason))
                return false;
            if (!TryGetString(obj, "slot", out string slot, out reason)) return false;
            if (!TryGetString(obj, "mode", out string mode, out reason)) return false;
            if (!TryGetInt32(obj, "season", out int season, out reason)) return false;
            if (!TryGetString(obj, "logicalBoard", out string logicalBoard, out reason)) return false;
            if (!TryGetString(obj, "submitBoard", out string submitBoard, out reason)) return false;
            if (!TryGetString(obj, "readBoard", out string readBoard, out reason)) return false;
            if (!TryGetBool(obj, "descending", out bool descending, out reason)) return false;
            if (!TryGetBool(obj, "writable", out bool writable, out reason)) return false;
            if (!TryGetBool(obj, "readonlyArchive", out bool readonlyArchive, out reason)) return false;

            IReadOnlyDictionary<string, object> meta = null;
            if (obj.TryGetValue("meta", out var metaVal))
            {
                if (!TryParseBoundedMeta(metaVal, out meta, out reason))
                    return false;
            }

            entry = new LeaderboardCatalogEntry(
                slot, mode, season, logicalBoard, submitBoard, readBoard, descending, writable, readonlyArchive, meta);
            reason = null;
            return true;
        }

        private static bool TryParseBoundedMeta(JsonValue value, out IReadOnlyDictionary<string, object> meta, out string reason)
        {
            meta = null;
            if (value.Kind != JsonKind.Object)
            {
                reason = "invalid_meta";
                return false;
            }
            var obj = value.ObjectValue;
            if (obj.Count > MaxMetaKeys)
            {
                reason = "invalid_meta_count";
                return false;
            }
            var map = new Dictionary<string, object>(obj.Count, StringComparer.Ordinal);
            foreach (var kv in obj)
            {
                if (string.IsNullOrEmpty(kv.Key) || !LeaderboardCatalogValidator.IsPrintableAscii(kv.Key, MaxMetaKeyBytes))
                {
                    reason = "invalid_meta_key";
                    return false;
                }
                // Bounded forward-compatible metadata: preserve known scalar types, ignore unknown nested/non-scalar shapes safely.
                switch (kv.Value.Kind)
                {
                    case JsonKind.String:
                        if (!LeaderboardCatalogValidator.IsPrintableAscii(kv.Value.StringValue, MaxMetaValueBytes))
                        {
                            reason = "invalid_meta_value";
                            return false;
                        }
                        map[kv.Key] = kv.Value.StringValue;
                        break;
                    case JsonKind.Bool:
                        map[kv.Key] = kv.Value.BoolValue;
                        break;
                    case JsonKind.Integer:
                        if (kv.Value.Int64Value < int.MinValue || kv.Value.Int64Value > int.MaxValue)
                        {
                            reason = "invalid_meta_value";
                            return false;
                        }
                        map[kv.Key] = (int)kv.Value.Int64Value;
                        break;
                    default:
                        // Unknown future meta value kinds remain ignored by v1 readers while still bounded by byte/depth/token limits.
                        break;
                }
            }
            meta = map;
            reason = null;
            return true;
        }

        private static bool CheckAllowedKeys(
            Dictionary<string, JsonValue> obj,
            HashSet<string> required,
            HashSet<string> optional,
            out string reason)
        {
            foreach (var req in required)
            {
                if (!obj.ContainsKey(req))
                {
                    reason = "missing_field_" + req;
                    return false;
                }
            }
            foreach (var key in obj.Keys)
            {
                if (!required.Contains(key) && !optional.Contains(key))
                {
                    reason = "unknown_field";
                    return false;
                }
            }
            reason = null;
            return true;
        }

        private static bool TryGetString(Dictionary<string, JsonValue> obj, string key, out string val, out string reason)
        {
            val = null;
            if (!obj.TryGetValue(key, out var j) || j.Kind != JsonKind.String)
            {
                reason = "invalid_field_" + key;
                return false;
            }
            val = j.StringValue;
            reason = null;
            return true;
        }

        private static bool TryGetBool(Dictionary<string, JsonValue> obj, string key, out bool val, out string reason)
        {
            val = false;
            if (!obj.TryGetValue(key, out var j) || j.Kind != JsonKind.Bool)
            {
                reason = "invalid_field_" + key;
                return false;
            }
            val = j.BoolValue;
            reason = null;
            return true;
        }

        private static bool TryGetInt32(Dictionary<string, JsonValue> obj, string key, out int val, out string reason)
        {
            val = 0;
            if (!obj.TryGetValue(key, out var j) || j.Kind != JsonKind.Integer ||
                j.Int64Value < int.MinValue || j.Int64Value > int.MaxValue)
            {
                reason = "invalid_field_" + key;
                return false;
            }
            val = (int)j.Int64Value;
            reason = null;
            return true;
        }

        private static bool TryGetInt64(Dictionary<string, JsonValue> obj, string key, out long val, out string reason)
        {
            val = 0;
            if (!obj.TryGetValue(key, out var j) || j.Kind != JsonKind.Integer)
            {
                reason = "invalid_field_" + key;
                return false;
            }
            val = j.Int64Value;
            reason = null;
            return true;
        }

        private static void WriteSnapshot(StringBuilder sb, LeaderboardCatalogSnapshot snapshot)
        {
            sb.Append('{');
            sb.Append("\"acceptNewRuns\":"); sb.Append(snapshot.AcceptNewRuns ? "true" : "false");
            sb.Append(",\"channel\":"); WriteJsonString(sb, snapshot.Channel);
            sb.Append(",\"collectEvidence\":"); sb.Append(snapshot.CollectEvidence ? "true" : "false");
            sb.Append(",\"entries\":[");
            for (int i = 0; i < snapshot.Entries.Count; i++)
            {
                if (i > 0) sb.Append(',');
                WriteEntry(sb, snapshot.Entries[i]);
            }
            sb.Append(']');
            if (snapshot.Meta != null && snapshot.Meta.Count > 0)
            {
                sb.Append(",\"meta\":");
                WriteMeta(sb, snapshot.Meta);
            }
            sb.Append(",\"noticeKey\":"); WriteJsonString(sb, snapshot.NoticeKey);
            sb.Append(",\"revision\":"); WriteJsonString(sb, snapshot.Revision);
            sb.Append(",\"schemaVersion\":"); sb.Append(snapshot.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"ttlSeconds\":"); sb.Append(snapshot.TtlSeconds.ToString(CultureInfo.InvariantCulture));
            sb.Append('}');
        }

        private static void WriteEntry(StringBuilder sb, LeaderboardCatalogEntry entry)
        {
            sb.Append('{');
            sb.Append("\"descending\":"); sb.Append(entry.Descending ? "true" : "false");
            sb.Append(",\"logicalBoard\":"); WriteJsonString(sb, entry.LogicalBoard);
            if (entry.Meta != null && entry.Meta.Count > 0)
            {
                sb.Append(",\"meta\":");
                WriteMeta(sb, entry.Meta);
            }
            sb.Append(",\"mode\":"); WriteJsonString(sb, entry.Mode);
            sb.Append(",\"readBoard\":"); WriteJsonString(sb, entry.ReadBoard);
            sb.Append(",\"readonlyArchive\":"); sb.Append(entry.ReadonlyArchive ? "true" : "false");
            sb.Append(",\"season\":"); sb.Append(entry.Season.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"slot\":"); WriteJsonString(sb, entry.Slot);
            sb.Append(",\"submitBoard\":"); WriteJsonString(sb, entry.SubmitBoard);
            sb.Append(",\"writable\":"); sb.Append(entry.Writable ? "true" : "false");
            sb.Append('}');
        }

        private static void WriteMeta(StringBuilder sb, IReadOnlyDictionary<string, object> meta)
        {
            var keys = new List<string>(meta.Keys);
            keys.Sort(StringComparer.Ordinal);
            sb.Append('{');
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0) sb.Append(',');
                WriteJsonString(sb, keys[i]);
                sb.Append(':');
                var v = meta[keys[i]];
                if (v is string s) WriteJsonString(sb, s);
                else if (v is bool b) sb.Append(b ? "true" : "false");
                else if (v is int n) sb.Append(n.ToString(CultureInfo.InvariantCulture));
                else sb.Append("null");
            }
            sb.Append('}');
        }

        private static void WriteJsonString(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20)
                                sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else
                                sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private enum JsonKind { Null, Bool, Integer, Float, String, Array, Object }

        private readonly struct JsonValue
        {
            public readonly JsonKind Kind;
            public readonly bool BoolValue;
            public readonly long Int64Value;
            public readonly string StringValue;
            public readonly List<JsonValue> ArrayValue;
            public readonly Dictionary<string, JsonValue> ObjectValue;

            private JsonValue(JsonKind kind, bool b = false, long i64 = 0, string s = null,
                List<JsonValue> arr = null, Dictionary<string, JsonValue> obj = null)
            {
                Kind = kind;
                BoolValue = b;
                Int64Value = i64;
                StringValue = s;
                ArrayValue = arr;
                ObjectValue = obj;
            }

            public static JsonValue Null => new(JsonKind.Null);
            public static JsonValue Float => new(JsonKind.Float);
            public static JsonValue Bool(bool v) => new(JsonKind.Bool, b: v);
            public static JsonValue Integer(long v) => new(JsonKind.Integer, i64: v);
            public static JsonValue String(string v) => new(JsonKind.String, s: v);
            public static JsonValue Array(List<JsonValue> v) => new(JsonKind.Array, arr: v);
            public static JsonValue Object(Dictionary<string, JsonValue> v) => new(JsonKind.Object, obj: v);
        }

        private struct StrictJsonReader
        {
            private readonly string text;
            private int pos;
            private int tokens;

            public StrictJsonReader(string text)
            {
                this.text = text;
                pos = 0;
                tokens = 0;
            }

            public bool TryReadRootObject(out Dictionary<string, JsonValue> root, out string reason)
            {
                root = null;
                SkipWhitespace();
                if (!TryReadValue(0, out var val, out reason))
                    return false;
                if (val.Kind != JsonKind.Object)
                {
                    reason = "invalid_json_root";
                    return false;
                }
                SkipWhitespace();
                if (pos != text.Length)
                {
                    reason = "trailing_json";
                    return false;
                }
                root = val.ObjectValue;
                reason = null;
                return true;
            }

            private bool TryReadValue(int depth, out JsonValue val, out string reason)
            {
                val = default;
                if (++tokens > MaxTokens)
                {
                    reason = "json_too_many_tokens";
                    return false;
                }
                if (depth > MaxDepth)
                {
                    reason = "json_too_deep";
                    return false;
                }
                SkipWhitespace();
                if (pos >= text.Length)
                {
                    reason = "invalid_json";
                    return false;
                }
                char c = text[pos];
                if (c == '{') return TryReadObject(depth + 1, out val, out reason);
                if (c == '[') return TryReadArray(depth + 1, out val, out reason);
                if (c == '"')
                {
                    if (!TryReadString(out string s, out reason)) return false;
                    val = JsonValue.String(s);
                    return true;
                }
                if (c == 't') return TryReadLiteral("true", JsonValue.Bool(true), out val, out reason);
                if (c == 'f') return TryReadLiteral("false", JsonValue.Bool(false), out val, out reason);
                if (c == 'n') return TryReadLiteral("null", JsonValue.Null, out val, out reason);
                if (c == '-' || (c >= '0' && c <= '9')) return TryReadNumber(out val, out reason);
                reason = "invalid_json";
                return false;
            }

            private bool TryReadObject(int depth, out JsonValue val, out string reason)
            {
                val = default;
                pos++; // '{'
                var dict = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
                SkipWhitespace();
                if (pos < text.Length && text[pos] == '}')
                {
                    pos++;
                    val = JsonValue.Object(dict);
                    reason = null;
                    return true;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (pos >= text.Length || text[pos] != '"')
                    {
                        reason = "invalid_json";
                        return false;
                    }
                    if (!TryReadString(out string key, out reason))
                        return false;
                    if (dict.ContainsKey(key))
                    {
                        reason = "duplicate_json_key";
                        return false;
                    }
                    SkipWhitespace();
                    if (pos >= text.Length || text[pos] != ':')
                    {
                        reason = "invalid_json";
                        return false;
                    }
                    pos++;
                    if (!TryReadValue(depth, out var item, out reason))
                        return false;
                    dict[key] = item;
                    SkipWhitespace();
                    if (pos >= text.Length)
                    {
                        reason = "invalid_json";
                        return false;
                    }
                    char next = text[pos++];
                    if (next == '}')
                    {
                        val = JsonValue.Object(dict);
                        reason = null;
                        return true;
                    }
                    if (next != ',')
                    {
                        reason = "invalid_json";
                        return false;
                    }
                }
            }

            private bool TryReadArray(int depth, out JsonValue val, out string reason)
            {
                val = default;
                pos++; // '['
                var list = new List<JsonValue>();
                SkipWhitespace();
                if (pos < text.Length && text[pos] == ']')
                {
                    pos++;
                    val = JsonValue.Array(list);
                    reason = null;
                    return true;
                }
                while (true)
                {
                    if (!TryReadValue(depth, out var item, out reason))
                        return false;
                    list.Add(item);
                    SkipWhitespace();
                    if (pos >= text.Length)
                    {
                        reason = "invalid_json";
                        return false;
                    }
                    char next = text[pos++];
                    if (next == ']')
                    {
                        val = JsonValue.Array(list);
                        reason = null;
                        return true;
                    }
                    if (next != ',')
                    {
                        reason = "invalid_json";
                        return false;
                    }
                }
            }

            private bool TryReadString(out string result, out string reason)
            {
                result = null;
                pos++; // '"'
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"')
                    {
                        result = sb.ToString();
                        reason = null;
                        return true;
                    }
                    if (c < 0x20)
                    {
                        reason = "invalid_json_control_char";
                        return false;
                    }
                    if (c == '\\')
                    {
                        if (pos >= text.Length)
                        {
                            reason = "invalid_json_escape";
                            return false;
                        }
                        char esc = text[pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (!TryReadHex4(out ushort codeUnit))
                                {
                                    reason = "invalid_json_escape";
                                    return false;
                                }
                                if (codeUnit >= 0xD800 && codeUnit <= 0xDBFF)
                                {
                                    if (pos + 6 > text.Length || text[pos] != '\\' || text[pos + 1] != 'u')
                                    {
                                        reason = "invalid_json_surrogate";
                                        return false;
                                    }
                                    pos += 2;
                                    if (!TryReadHex4(out ushort low) || low < 0xDC00 || low > 0xDFFF)
                                    {
                                        reason = "invalid_json_surrogate";
                                        return false;
                                    }
                                    sb.Append((char)codeUnit);
                                    sb.Append((char)low);
                                }
                                else if (codeUnit >= 0xDC00 && codeUnit <= 0xDFFF)
                                {
                                    reason = "invalid_json_surrogate";
                                    return false;
                                }
                                else
                                {
                                    sb.Append((char)codeUnit);
                                }
                                break;
                            default:
                                reason = "invalid_json_escape";
                                return false;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                reason = "invalid_json";
                return false;
            }

            private bool TryReadHex4(out ushort value)
            {
                value = 0;
                if (pos + 4 > text.Length) return false;
                int acc = 0;
                for (int i = 0; i < 4; i++)
                {
                    char h = text[pos++];
                    int d;
                    if (h >= '0' && h <= '9') d = h - '0';
                    else if (h >= 'a' && h <= 'f') d = 10 + (h - 'a');
                    else if (h >= 'A' && h <= 'F') d = 10 + (h - 'A');
                    else return false;
                    acc = (acc << 4) | d;
                }
                value = (ushort)acc;
                return true;
            }

            private bool TryReadLiteral(string literal, JsonValue result, out JsonValue val, out string reason)
            {
                val = default;
                if (pos + literal.Length > text.Length ||
                    string.CompareOrdinal(text, pos, literal, 0, literal.Length) != 0)
                {
                    reason = "invalid_json";
                    return false;
                }
                pos += literal.Length;
                val = result;
                reason = null;
                return true;
            }

            private bool TryReadNumber(out JsonValue val, out string reason)
            {
                val = default;
                int start = pos;
                if (text[pos] == '-') pos++;
                if (pos >= text.Length)
                {
                    reason = "invalid_json_number";
                    return false;
                }
                if (text[pos] == '0')
                {
                    pos++;
                    if (pos < text.Length && text[pos] >= '0' && text[pos] <= '9')
                    {
                        reason = "invalid_json_number";
                        return false;
                    }
                }
                else if (text[pos] >= '1' && text[pos] <= '9')
                {
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }
                else
                {
                    reason = "invalid_json_number";
                    return false;
                }

                bool isFloat = false;
                if (pos < text.Length && text[pos] == '.')
                {
                    isFloat = true;
                    pos++;
                    int fracStart = pos;
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                    if (pos == fracStart)
                    {
                        reason = "invalid_json_number";
                        return false;
                    }
                }
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    isFloat = true;
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    int expStart = pos;
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                    if (pos == expStart)
                    {
                        reason = "invalid_json_number";
                        return false;
                    }
                }

                string slice = text.Substring(start, pos - start);
                if (isFloat)
                {
                    if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ||
                        double.IsNaN(d) || double.IsInfinity(d))
                    {
                        reason = "invalid_json_number";
                        return false;
                    }
                    val = JsonValue.Float;
                    reason = null;
                    return true;
                }

                if (!long.TryParse(slice, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long i64))
                {
                    reason = "integer_overflow";
                    return false;
                }
                val = JsonValue.Integer(i64);
                reason = null;
                return true;
            }

            private void SkipWhitespace()
            {
                while (pos < text.Length)
                {
                    char c = text[pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                    else break;
                }
            }
        }
    }
}
