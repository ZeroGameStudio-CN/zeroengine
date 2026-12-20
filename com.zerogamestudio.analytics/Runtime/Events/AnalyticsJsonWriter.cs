using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZGS.Analytics
{
    internal readonly struct BatchItemOutcome
    {
        public int Index { get; }
        public string EventId { get; }
        public string Status { get; }
        public int HttpStatus { get; }
        public double RetryAfterSeconds { get; }
        public string Reason { get; }

        public BatchItemOutcome(
            int index,
            string eventId,
            string status,
            int httpStatus,
            double retryAfterSeconds,
            string reason)
        {
            Index = index;
            EventId = eventId;
            Status = status;
            HttpStatus = httpStatus;
            RetryAfterSeconds = retryAfterSeconds;
            Reason = reason;
        }
    }

    internal readonly struct BatchResponseEnvelope
    {
        public int SchemaVersion { get; }
        public bool Ok { get; }
        public int Total { get; }
        public IReadOnlyList<BatchItemOutcome> Results { get; }

        public BatchResponseEnvelope(
            int schemaVersion,
            bool ok,
            int total,
            IReadOnlyList<BatchItemOutcome> results)
        {
            SchemaVersion = schemaVersion;
            Ok = ok;
            Total = total;
            Results = results;
        }
    }

    internal enum BatchResponseParseStatus
    {
        NotStructured,
        MalformedStructured,
        ValidEnvelope
    }

    /// <summary>
    /// Explicit AOT/IL2CPP-safe JSON writer and strict RFC 8259 v2 batch response parser.
    /// Sanitizes NaN/Infinity to null and unpaired UTF-16 surrogates to U+FFFD so
    /// serialized payloads always satisfy the server's strict JSON validator.
    /// </summary>
    internal static class AnalyticsJsonWriter
    {
        private const int MaxWriteDepth = 32;

        public static void AppendProperty(StringBuilder sb, string key, string value)
        {
            sb.Append('"');
            AppendEscaped(sb, key ?? string.Empty);
            sb.Append("\":\"");
            AppendEscaped(sb, value ?? string.Empty);
            sb.Append('"');
        }

        public static void AppendValue(StringBuilder sb, object value, int depth = 0)
        {
            if (value == null || depth > MaxWriteDepth)
            {
                sb.Append("null");
                return;
            }

            switch (value)
            {
                case string s:
                    sb.Append('"');
                    AppendEscaped(sb, s);
                    sb.Append('"');
                    break;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    break;
                case float f:
                    if (float.IsNaN(f) || float.IsInfinity(f))
                        sb.Append("null");
                    else
                        sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d))
                        sb.Append("null");
                    else
                        sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case decimal dec:
                    sb.Append(dec.ToString(CultureInfo.InvariantCulture));
                    break;
                case sbyte sbVal:
                    sb.Append(sbVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case byte bVal:
                    sb.Append(bVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case short sVal:
                    sb.Append(sVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case ushort usVal:
                    sb.Append(usVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case int iVal:
                    sb.Append(iVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case uint uiVal:
                    sb.Append(uiVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case long lVal:
                    sb.Append(lVal.ToString(CultureInfo.InvariantCulture));
                    break;
                case ulong ulVal:
                    if (ulVal <= (ulong)long.MaxValue)
                        sb.Append(ulVal.ToString(CultureInfo.InvariantCulture));
                    else
                    {
                        sb.Append('"');
                        sb.Append(ulVal.ToString(CultureInfo.InvariantCulture));
                        sb.Append('"');
                    }
                    break;
                case IDictionary dict:
                    sb.Append('{');
                    bool firstDict = true;
                    foreach (DictionaryEntry entry in dict)
                    {
                        if (entry.Value == null) continue;
                        if (!firstDict) sb.Append(',');
                        firstDict = false;
                        sb.Append('"');
                        AppendEscaped(sb, entry.Key?.ToString() ?? string.Empty);
                        sb.Append("\":");
                        AppendValue(sb, entry.Value, depth + 1);
                    }
                    sb.Append('}');
                    break;
                case IList list:
                    sb.Append('[');
                    bool firstItem = true;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (!firstItem) sb.Append(',');
                        firstItem = false;
                        AppendValue(sb, list[i], depth + 1);
                    }
                    sb.Append(']');
                    break;
                default:
                    sb.Append('"');
                    AppendEscaped(sb, value.ToString() ?? string.Empty);
                    sb.Append('"');
                    break;
            }
        }

        public static void AppendEscaped(StringBuilder sb, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        sb.Append(c);
                        sb.Append(text[++i]);
                    }
                    else
                    {
                        sb.Append('\uFFFD');
                    }
                    continue;
                }

                if (char.IsLowSurrogate(c))
                {
                    sb.Append('\uFFFD');
                    continue;
                }

                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 32)
                            sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
        }

        public static string BuildV2BatchPayload(string canonicalAppId, IReadOnlyList<EventQueueRecord> batch)
        {
            int approxBytes = 64;
            for (int i = 0; i < batch.Count; i++)
                approxBytes += batch[i].EventJson.Length + 2;

            var sb = new StringBuilder(approxBytes);
            sb.Append("{\"schema_version\":2,\"app_id\":\"");
            AppendEscaped(sb, canonicalAppId);
            sb.Append("\",\"events\":[");
            for (int i = 0; i < batch.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(batch[i].EventJson);
            }
            sb.Append("]}");
            return sb.ToString();
        }

        public static bool TryParseV2BatchResponse(string json, out BatchResponseEnvelope envelope) =>
            ParseV2BatchResponse(json, out envelope) == BatchResponseParseStatus.ValidEnvelope;

        /// <summary>
        /// Distinguishes genuinely unstructured error bodies (e.g. `{"detail":"..."}`) from
        /// structured v2 batch responses that failed strict JSON/schema parsing (e.g. duplicate
        /// keys, non-string `event_id`, malformed `00` numbers), so transport never mistakenly
        /// permanently quarantines events on a corrupted structured response.
        /// </summary>
        public static BatchResponseParseStatus ParseV2BatchResponse(string json, out BatchResponseEnvelope envelope)
        {
            envelope = default;
            if (string.IsNullOrWhiteSpace(json))
                return BatchResponseParseStatus.NotStructured;

            bool looksStructuredHint =
                json.IndexOf("\"schema_version\"", StringComparison.Ordinal) >= 0 ||
                json.IndexOf("\"results\"", StringComparison.Ordinal) >= 0;

            try
            {
                var parser = new MiniJsonParser(json);
                object rootObj = parser.ParseValue();
                parser.SkipWhitespace();
                if (!parser.IsAtEnd || !(rootObj is Dictionary<string, object> root))
                    return looksStructuredHint ? BatchResponseParseStatus.MalformedStructured : BatchResponseParseStatus.NotStructured;

                bool hasStructuredKeys = root.ContainsKey("schema_version") || root.ContainsKey("results");
                if (!hasStructuredKeys)
                    return BatchResponseParseStatus.NotStructured;

                if (!TryGetInt(root, "schema_version", out int schemaVersion) || schemaVersion != 2)
                    return BatchResponseParseStatus.MalformedStructured;
                if (!TryGetInt(root, "total", out int total) || total < 0)
                    return BatchResponseParseStatus.MalformedStructured;
                if (!root.TryGetValue("ok", out object okObj) || !(okObj is bool okBool))
                    return BatchResponseParseStatus.MalformedStructured;

                if (!root.TryGetValue("results", out object resultsObj) || !(resultsObj is List<object> rawList))
                    return BatchResponseParseStatus.MalformedStructured;

                var outcomes = new List<BatchItemOutcome>(rawList.Count);
                for (int i = 0; i < rawList.Count; i++)
                {
                    if (!(rawList[i] is Dictionary<string, object> item))
                        return BatchResponseParseStatus.MalformedStructured;
                    if (!TryGetInt(item, "index", out int index))
                        return BatchResponseParseStatus.MalformedStructured;
                    if (!TryGetInt(item, "http_status", out int httpStatus))
                        return BatchResponseParseStatus.MalformedStructured;
                    if (!item.TryGetValue("status", out object statusObj) || !(statusObj is string status) || string.IsNullOrEmpty(status))
                        return BatchResponseParseStatus.MalformedStructured;

                    // Strict event_id typing: if key is present it MUST be a non-empty string
                    // or explicit null (never number/bool/object/empty string).
                    string eventId = null;
                    if (item.TryGetValue("event_id", out object eidObj))
                    {
                        if (eidObj == null)
                        {
                            eventId = null;
                        }
                        else if (eidObj is string eidStr && !string.IsNullOrEmpty(eidStr))
                        {
                            eventId = eidStr;
                        }
                        else
                        {
                            return BatchResponseParseStatus.MalformedStructured;
                        }
                    }

                    string reason = null;
                    if (item.TryGetValue("reason", out object reasonObj))
                    {
                        if (reasonObj is string rs) reason = rs;
                        else if (reasonObj != null) return BatchResponseParseStatus.MalformedStructured;
                    }

                    double retryAfter = 0;
                    if (item.TryGetValue("retry_after_seconds", out object retryObj) && retryObj != null)
                    {
                        if (retryObj is long rl) retryAfter = rl;
                        else if (retryObj is double rd && !double.IsNaN(rd) && !double.IsInfinity(rd)) retryAfter = rd;
                        else return BatchResponseParseStatus.MalformedStructured;
                    }

                    outcomes.Add(new BatchItemOutcome(index, eventId, status, httpStatus, Math.Max(0, retryAfter), reason));
                }

                envelope = new BatchResponseEnvelope(schemaVersion, okBool, total, outcomes);
                return BatchResponseParseStatus.ValidEnvelope;
            }
            catch
            {
                envelope = default;
                return looksStructuredHint ? BatchResponseParseStatus.MalformedStructured : BatchResponseParseStatus.NotStructured;
            }
        }

        // Only used for authentication errors and recovery of pre-partitioned Editor records.
        internal static bool HasRootField(string json, string key, object expected)
        {
            if (string.IsNullOrEmpty(json)) return false;
            try
            {
                var parser = new MiniJsonParser(json);
                var root = parser.ParseValue() as Dictionary<string, object>;
                parser.SkipWhitespace();
                return parser.IsAtEnd && root != null && root.TryGetValue(key, out var value)
                    && Equals(value, expected);
            }
            catch (FormatException) { return false; }
            catch (OverflowException) { return false; }
        }

        private static bool TryGetInt(Dictionary<string, object> dict, string key, out int value)
        {
            value = 0;
            if (!dict.TryGetValue(key, out object obj) || !(obj is long l) || l < int.MinValue || l > int.MaxValue)
                return false;
            value = (int)l;
            return true;
        }

        private sealed class MiniJsonParser
        {
            private readonly string _src;
            private int _pos;
            private int _depth;

            public MiniJsonParser(string src) => _src = src;
            public bool IsAtEnd => _pos >= _src.Length;

            public void SkipWhitespace()
            {
                while (_pos < _src.Length && IsJsonWhitespace(_src[_pos]))
                    _pos++;
            }

            private static bool IsJsonWhitespace(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';

            public object ParseValue()
            {
                SkipWhitespace();
                if (_pos >= _src.Length) throw new FormatException("Unexpected EOF");
                if (++_depth > 16) throw new FormatException("Max depth exceeded");
                try
                {
                    char c = _src[_pos];
                    if (c == '{') return ParseObject();
                    if (c == '[') return ParseArray();
                    if (c == '"') return ParseString();
                    if (c == 't') { ExpectLiteral("true"); return true; }
                    if (c == 'f') { ExpectLiteral("false"); return false; }
                    if (c == 'n') { ExpectLiteral("null"); return null; }
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                    throw new FormatException("Unexpected token");
                }
                finally { _depth--; }
            }

            private Dictionary<string, object> ParseObject()
            {
                _pos++; // '{'
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == '}') { _pos++; return dict; }
                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _src.Length || _src[_pos] != '"') throw new FormatException("Expected string key");
                    string key = ParseString();
                    if (dict.ContainsKey(key))
                        throw new FormatException("Duplicate JSON object key");
                    SkipWhitespace();
                    if (_pos >= _src.Length || _src[_pos] != ':') throw new FormatException("Expected ':'");
                    _pos++;
                    object val = ParseValue();
                    dict.Add(key, val);
                    SkipWhitespace();
                    if (_pos >= _src.Length) throw new FormatException("Unterminated object");
                    if (_src[_pos] == '}') { _pos++; return dict; }
                    if (_src[_pos] != ',') throw new FormatException("Expected ','");
                    _pos++;
                }
            }

            private List<object> ParseArray()
            {
                _pos++; // '['
                var list = new List<object>();
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ']') { _pos++; return list; }
                while (true)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();
                    if (_pos >= _src.Length) throw new FormatException("Unterminated array");
                    if (_src[_pos] == ']') { _pos++; return list; }
                    if (_src[_pos] != ',') throw new FormatException("Expected ','");
                    _pos++;
                }
            }

            private string ParseString()
            {
                _pos++; // '"'
                var sb = new StringBuilder();
                while (_pos < _src.Length)
                {
                    char c = _src[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new FormatException("Unescaped control character in string");
                    if (c == '\\')
                    {
                        if (_pos >= _src.Length) throw new FormatException("Invalid escape");
                        char esc = _src[_pos++];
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
                                if (_pos + 4 > _src.Length) throw new FormatException("Invalid \\u escape");
                                string hex = _src.Substring(_pos, 4);
                                for (int h = 0; h < 4; h++)
                                {
                                    char hc = hex[h];
                                    bool isHex = (hc >= '0' && hc <= '9') || (hc >= 'a' && hc <= 'f') || (hc >= 'A' && hc <= 'F');
                                    if (!isHex) throw new FormatException("Invalid \\u hex digit");
                                }
                                _pos += 4;
                                sb.Append((char)Convert.ToInt32(hex, 16));
                                break;
                            default:
                                throw new FormatException("Unsupported escape");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated string");
            }

            private object ParseNumber()
            {
                // Strict RFC 8259 number grammar: no leading zeros (e.g. `00`, `-01`),
                // mandatory digits after `.` and `e`/`E`.
                int start = _pos;
                bool isFloat = false;
                if (_src[_pos] == '-') _pos++;
                if (_pos >= _src.Length) throw new FormatException("Invalid number");

                if (_src[_pos] == '0')
                {
                    _pos++;
                    if (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9')
                        throw new FormatException("Leading zeros are not allowed in JSON numbers");
                }
                else if (_src[_pos] >= '1' && _src[_pos] <= '9')
                {
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }
                else
                {
                    throw new FormatException("Invalid number");
                }

                if (_pos < _src.Length && _src[_pos] == '.')
                {
                    isFloat = true;
                    _pos++;
                    int fracStart = _pos;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                    if (_pos == fracStart) throw new FormatException("Expected fractional digits");
                }
                if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                {
                    isFloat = true;
                    _pos++;
                    if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                    int expStart = _pos;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                    if (_pos == expStart) throw new FormatException("Expected exponent digits");
                }

                string token = _src.Substring(start, _pos - start);
                if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                    return l;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
                    !double.IsNaN(d) && !double.IsInfinity(d))
                    return d;
                throw new FormatException("Invalid number");
            }

            private void ExpectLiteral(string literal)
            {
                if (_pos + literal.Length > _src.Length ||
                    string.CompareOrdinal(_src, _pos, literal, 0, literal.Length) != 0)
                    throw new FormatException("Invalid literal");
                _pos += literal.Length;
            }
        }
    }
}
