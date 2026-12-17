using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.PlayerRouting.Editor
{
    public sealed class PlayerServicesSetupOptions
    {
        public string ResourcesRootFolder = "Assets/Resources";
        public bool SaveProjectDescriptor = true;
        public bool ClearLegacyOriginsOnSync = true;
        public bool PreferExactTargetFolder = false;
        public BuildTarget? ValidationBuildTarget;
    }

    public sealed class PlayerServicesSetupResult
    {
        public bool Succeeded => Validation != null && !Validation.HasErrors && string.IsNullOrEmpty(Error);
        public string Error = string.Empty;
        public List<string> WrittenPaths = new List<string>();
        public PlayerServicesValidationReport Validation = new PlayerServicesValidationReport();
    }

    /// <summary>
    /// Idempotent one-click setup engine backing <c>Tools/ZeroEngine/Player Services/Setup</c>.
    /// Applies a zero-secret server descriptor to <c>ZeroEnginePlayerRoutingConfig.asset</c>,
    /// <c>ZGSAnalyticsConfig.asset</c> (when ZGS.Analytics is installed), and
    /// <c>LeaderboardTrust.json</c> without ever creating duplicates or storing server secrets.
    /// </summary>
    public static class PlayerServicesSetupService
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        public static PlayerServicesSetupResult ApplyFromDescriptorFile(
            string descriptorJsonPath,
            PlayerServicesSetupOptions options = null)
        {
            var result = new PlayerServicesSetupResult();
            if (string.IsNullOrWhiteSpace(descriptorJsonPath) || !File.Exists(descriptorJsonPath))
            {
                result.Error = $"Descriptor file not found: '{descriptorJsonPath}'.";
                return result;
            }

            string rawJson = File.ReadAllText(descriptorJsonPath);
            if (!PlayerServicesDescriptor.TryParseJson(rawJson, out var descriptor, out string parseError))
            {
                result.Error = parseError;
                return result;
            }

            return ApplyDescriptor(descriptor, options);
        }

        public static PlayerServicesSetupResult ApplyDescriptor(
            PlayerServicesDescriptor descriptor,
            PlayerServicesSetupOptions options = null)
        {
            var result = new PlayerServicesSetupResult();
            if (descriptor == null)
            {
                result.Error = "Descriptor is null.";
                return result;
            }

            options ??= new PlayerServicesSetupOptions();
            string resourcesRoot = (options.ResourcesRootFolder ?? "Assets/Resources").Replace('\\', '/').TrimEnd('/');

            // Pre-compute merged LeaderboardTrust.json before mutating any assets so malformed
            // existing JSON fails closed without partially writing other assets.
            string lbPath = null;
            string mergedLeaderboardJson = null;
            if (descriptor.leaderboards != null && descriptor.leaderboards.enabled)
            {
                lbPath = options.PreferExactTargetFolder
                    ? $"{resourcesRoot}/LeaderboardTrust.json"
                    : ResolveSingleOrDefault(PlayerServicesValidator.DiscoverLeaderboardConfigPaths(), $"{resourcesRoot}/LeaderboardTrust.json");
                string fullLbPath = Path.GetFullPath(lbPath);
                string existingJson = null;
                if (File.Exists(fullLbPath))
                {
                    try
                    {
                        existingJson = StrictUtf8.GetString(File.ReadAllBytes(fullLbPath));
                    }
                    catch (Exception ex)
                    {
                        result.Error = $"Failed to read '{lbPath}' as strict UTF-8: {ex.Message}";
                        return result;
                    }
                }
                if (!TryMergeLeaderboardTrustJson(
                        existingJson,
                        descriptor.leaderboards,
                        options.ClearLegacyOriginsOnSync,
                        out mergedLeaderboardJson,
                        out string mergeError))
                {
                    result.Error = $"Failed to update '{lbPath}': {mergeError}";
                    return result;
                }
            }

            EnsureAssetFolderExists(resourcesRoot);

            // 1. Idempotently create or update ZeroEnginePlayerRoutingConfig.asset
            string routingPath = options.PreferExactTargetFolder
                ? $"{resourcesRoot}/ZeroEnginePlayerRoutingConfig.asset"
                : ResolveSingleOrDefault(PlayerServicesValidator.DiscoverRoutingConfigPaths(), $"{resourcesRoot}/ZeroEnginePlayerRoutingConfig.asset");
            var routingAsset = AssetDatabase.LoadAssetAtPath<ZeroEnginePlayerRoutingConfig>(routingPath);
            if (routingAsset == null)
            {
                EnsureParentAssetFolder(routingPath);
                routingAsset = ScriptableObject.CreateInstance<ZeroEnginePlayerRoutingConfig>();
                AssetDatabase.CreateAsset(routingAsset, routingPath);
            }

            routingAsset.enabled = descriptor.routing?.enabled ?? true;
            routingAsset.environment = string.IsNullOrWhiteSpace(descriptor.routing?.environment)
                ? (string.IsNullOrWhiteSpace(descriptor.environment) ? PlayerRouteEnvironment.DefaultEnvironment : descriptor.environment.Trim())
                : descriptor.routing.environment.Trim();
            routingAsset.directOrigin = (descriptor.routing?.directOrigin ?? ZeroEnginePlayerRoutingConfig.DefaultDirectOrigin).Trim();
            routingAsset.edgeOrigin = (descriptor.routing?.edgeOrigin ?? ZeroEnginePlayerRoutingConfig.DefaultEdgeOrigin).Trim();
            routingAsset.allowedLogicalOrigins = descriptor.routing?.allowedLogicalOrigins != null && descriptor.routing.allowedLogicalOrigins.Length > 0
                ? descriptor.routing.allowedLogicalOrigins.Select(x => (x ?? string.Empty).Trim()).Where(x => x.Length > 0).ToArray()
                : (string[])ZeroEnginePlayerRoutingConfig.DefaultAllowedLogicalOrigins.Clone();
            routingAsset.regionMode = ParseRegionMode(descriptor.routing?.regionMode);
            EditorUtility.SetDirty(routingAsset);
            result.WrittenPaths.Add(routingPath);

            // 2. Idempotently create or update ZGSAnalyticsConfig.asset when analytics is enabled & type is available
            if (descriptor.analytics != null && descriptor.analytics.enabled)
            {
                Type analyticsType = FindLoadedType("ZGS.Analytics.ZGSAnalyticsConfig");
                if (analyticsType != null)
                {
                    string analyticsPath = options.PreferExactTargetFolder
                        ? $"{resourcesRoot}/ZGSAnalyticsConfig.asset"
                        : ResolveSingleOrDefault(PlayerServicesValidator.DiscoverAnalyticsConfigPaths(), $"{resourcesRoot}/ZGSAnalyticsConfig.asset");
                    var analyticsAsset = AssetDatabase.LoadAssetAtPath(analyticsPath, analyticsType);
                    if (analyticsAsset == null)
                    {
                        EnsureParentAssetFolder(analyticsPath);
                        analyticsAsset = ScriptableObject.CreateInstance(analyticsType);
                        AssetDatabase.CreateAsset(analyticsAsset, analyticsPath);
                    }

                    var so = new SerializedObject(analyticsAsset);
                    SetBool(so, "EnableAnalytics", true);
                    SetString(so, "appId", descriptor.appId.Trim());
                    SetString(so, "zgsServerUrl", (descriptor.analytics.serverUrl ?? string.Empty).Trim());
                    SetBool(so, "enableDirectUploadV2", descriptor.analytics.enableDirectUploadV2);
                    SetString(so, "expectedCosBucketAppId", (descriptor.analytics.expectedCosBucketAppId ?? string.Empty).Trim());
                    SetString(so, "artifactUploadDomain", string.IsNullOrWhiteSpace(descriptor.analytics.artifactUploadDomain)
                        ? "prod"
                        : descriptor.analytics.artifactUploadDomain.Trim().ToLowerInvariant());
                    if (options.ClearLegacyOriginsOnSync)
                    {
                        SetString(so, "zgsDirectOrigin", string.Empty);
                        SetString(so, "zgsEdgeOrigin", string.Empty);
                    }
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(analyticsAsset);
                    result.WrittenPaths.Add(analyticsPath);
                }
            }

            // 3. Idempotently create or merge LeaderboardTrust.json when leaderboards are enabled
            if (!string.IsNullOrEmpty(lbPath) && mergedLeaderboardJson != null)
            {
                EnsureParentAssetFolder(lbPath);
                File.WriteAllText(Path.GetFullPath(lbPath), mergedLeaderboardJson, Utf8NoBom);
                AssetDatabase.ImportAsset(lbPath, ImportAssetOptions.ForceSynchronousImport);
                result.WrittenPaths.Add(lbPath);
            }

            // 4. Persist zero-secret descriptor copy under ProjectSettings/ (outside Resources/ so it never ships)
            if (options.SaveProjectDescriptor)
            {
                string descPath = Path.GetFullPath(PlayerServicesValidator.ProjectDescriptorRelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(descPath));
                File.WriteAllText(descPath, descriptor.ToJson(prettyPrint: true) + "\n");
                result.WrittenPaths.Add(PlayerServicesValidator.ProjectDescriptorRelativePath);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            result.Validation = PlayerServicesValidator.ValidateProject(
                buildTarget: options.ValidationBuildTarget,
                expectedDescriptor: descriptor);
            return result;
        }

        private static string ResolveSingleOrDefault(List<string> existing, string defaultAssetPath)
        {
            return existing != null && existing.Count == 1 ? existing[0] : defaultAssetPath;
        }

        private static PlayerRouteRegionMode ParseRegionMode(string raw)
        {
            if (Enum.TryParse<PlayerRouteRegionMode>(raw, ignoreCase: true, out var parsed))
                return parsed;
            return PlayerRouteRegionMode.Auto;
        }

        private static Type FindLoadedType(string fullName)
        {
            var direct = Type.GetType(fullName + ", ZGS.Analytics", throwOnError: false);
            if (direct != null) return direct;
            foreach (var t in TypeCache.GetTypesDerivedFrom<ScriptableObject>())
            {
                if (t != null && string.Equals(t.FullName, fullName, StringComparison.Ordinal))
                    return t;
            }
            return null;
        }

        private static void SetBool(SerializedObject so, string propName, bool value)
        {
            var p = so.FindProperty(propName);
            if (p != null && p.propertyType == SerializedPropertyType.Boolean)
                p.boolValue = value;
        }

        private static void SetString(SerializedObject so, string propName, string value)
        {
            var p = so.FindProperty(propName);
            if (p != null && p.propertyType == SerializedPropertyType.String)
                p.stringValue = value ?? string.Empty;
        }

        private static void EnsureParentAssetFolder(string assetPath)
        {
            string dir = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(dir))
                EnsureAssetFolderExists(dir);
        }

        private static void EnsureAssetFolderExists(string folderPath)
        {
            string norm = folderPath.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(norm))
                return;
            string[] parts = norm.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }

        internal static bool TryMergeLeaderboardTrustJson(
            string existingJson,
            PlayerServicesDescriptor.LeaderboardsDescriptor leaderboards,
            bool clearLegacyOrigins,
            out string mergedJson,
            out string error)
        {
            mergedJson = null;
            error = null;
            if (leaderboards == null)
            {
                error = "Leaderboards descriptor section is null.";
                return false;
            }

            OrderedJsonObject root;
            if (existingJson != null)
            {
                if (string.IsNullOrWhiteSpace(existingJson))
                {
                    error = "Existing LeaderboardTrust.json is empty or whitespace; refusing to overwrite.";
                    return false;
                }
                if (!LeaderboardTrustJsonCodec.TryParseObject(existingJson, out root, out error))
                    return false;
            }
            else
            {
                root = new OrderedJsonObject();
            }

            // Fail closed if existing "pobtest" property has any non-object value (including null/array/primitive).
            if (root.TryGetValue("pobtest", out object existingPobtestValue) &&
                !(existingPobtestValue is OrderedJsonObject))
            {
                error = "Existing 'pobtest' property must be a JSON object.";
                return false;
            }

            root.Set("enabled", true);
            root.Set("collectEvidence", leaderboards.collectEvidence);
            root.Set("endpoint", (leaderboards.endpoint ?? string.Empty).Trim());
            if (clearLegacyOrigins)
            {
                root.Remove("directOrigin");
                root.Remove("edgeOrigin");
            }
            root.Set("boardPrefix", (leaderboards.boardPrefix ?? string.Empty).Trim());
            root.Set("inputBoardPrefix", (leaderboards.inputBoardPrefix ?? string.Empty).Trim());

            if (leaderboards.testProfile != null && leaderboards.testProfile.enabled)
            {
                OrderedJsonObject testObj = root.TryGetObject("pobtest", out var existingTestObj)
                    ? existingTestObj
                    : new OrderedJsonObject();
                testObj.Set("enabled", true);
                testObj.Set("collectEvidence", leaderboards.testProfile.collectEvidence);
                testObj.Set("boardPrefix", (leaderboards.testProfile.boardPrefix ?? string.Empty).Trim());
                testObj.Set("inputBoardPrefix", (leaderboards.testProfile.inputBoardPrefix ?? string.Empty).Trim());
                root.Set("pobtest", testObj);
            }
            else if (leaderboards.testProfile != null && !leaderboards.testProfile.enabled)
            {
                if (root.TryGetObject("pobtest", out var existingTestObj))
                    existingTestObj.Set("enabled", false);
            }

            mergedJson = LeaderboardTrustJsonCodec.SerializePretty(root) + "\n";
            return true;
        }
    }

    internal sealed class OrderedJsonObject
    {
        public readonly List<KeyValuePair<string, object>> Entries = new List<KeyValuePair<string, object>>();

        public bool ContainsKey(string key)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].Key, key, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public bool TryGetValue(string key, out object value)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].Key, key, StringComparison.Ordinal))
                {
                    value = Entries[i].Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        public void Set(string key, object value)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].Key, key, StringComparison.Ordinal))
                {
                    Entries[i] = new KeyValuePair<string, object>(key, value);
                    return;
                }
            }
            Entries.Add(new KeyValuePair<string, object>(key, value));
        }

        public bool Remove(string key)
        {
            bool removed = false;
            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Entries[i].Key, key, StringComparison.Ordinal))
                {
                    Entries.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }

        public bool TryGetObject(string key, out OrderedJsonObject value)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].Key, key, StringComparison.Ordinal) &&
                    Entries[i].Value is OrderedJsonObject obj)
                {
                    value = obj;
                    return true;
                }
            }
            value = null;
            return false;
        }
    }

    internal readonly struct JsonRawNumber
    {
        public readonly string Raw;
        public JsonRawNumber(string raw) => Raw = raw;
    }

    internal static class LeaderboardTrustJsonCodec
    {
        private const int MaxDepth = 64;

        public static bool TryParseObject(string input, out OrderedJsonObject obj, out string error)
        {
            obj = null;
            if (input == null) { error = "Input JSON is null."; return false; }
            var parser = new Parser(input);
            if (!parser.TryParseRoot(out object root, out error)) return false;
            if (root is OrderedJsonObject parsedObj) { obj = parsedObj; return true; }
            error = "Root JSON value must be an object.";
            return false;
        }

        public static string SerializePretty(OrderedJsonObject root)
        {
            var sb = new StringBuilder(512);
            WriteValue(sb, root, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, int indent)
        {
            if (value == null) { sb.Append("null"); return; }
            if (value is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (value is string s) { WriteEscapedString(sb, s); return; }
            if (value is JsonRawNumber num) { sb.Append(num.Raw); return; }
            if (value is OrderedJsonObject obj)
            {
                if (obj.Entries.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                for (int i = 0; i < obj.Entries.Count; i++)
                {
                    AppendIndent(sb, indent + 1);
                    WriteEscapedString(sb, obj.Entries[i].Key);
                    sb.Append(": ");
                    WriteValue(sb, obj.Entries[i].Value, indent + 1);
                    if (i + 1 < obj.Entries.Count) sb.Append(',');
                    sb.Append('\n');
                }
                AppendIndent(sb, indent);
                sb.Append('}');
                return;
            }
            if (value is List<object> list)
            {
                if (list.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < list.Count; i++)
                {
                    AppendIndent(sb, indent + 1);
                    WriteValue(sb, list[i], indent + 1);
                    if (i + 1 < list.Count) sb.Append(',');
                    sb.Append('\n');
                }
                AppendIndent(sb, indent);
                sb.Append(']');
                return;
            }
            throw new InvalidOperationException("Unsupported JSON value type: " + value.GetType().FullName);
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++) sb.Append("  ");
        }

        private static void WriteEscapedString(StringBuilder sb, string value)
        {
            sb.Append('"');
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
                        if (c < 0x20) sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private struct Parser
        {
            private readonly string _text;
            private int _pos;

            public Parser(string text)
            {
                _text = text;
                _pos = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
            }

            public bool TryParseRoot(out object value, out string error)
            {
                SkipWhitespace();
                if (!TryParseValue(0, out value, out error)) return false;
                SkipWhitespace();
                if (_pos != _text.Length) { error = $"Unexpected trailing character at offset {_pos}."; return false; }
                return true;
            }

            private bool TryParseValue(int depth, out object value, out string error)
            {
                value = null; error = null;
                if (depth > MaxDepth) { error = "JSON nesting depth limit exceeded."; return false; }
                SkipWhitespace();
                if (_pos >= _text.Length) { error = "Unexpected end of JSON input."; return false; }
                char c = _text[_pos];
                if (c == '{') return TryParseObjectInternal(depth + 1, out value, out error);
                if (c == '[') return TryParseArray(depth + 1, out value, out error);
                if (c == '"') { if (!TryParseString(out string s, out error)) return false; value = s; return true; }
                if (c == 't' && MatchLiteral("true")) { value = true; return true; }
                if (c == 'f' && MatchLiteral("false")) { value = false; return true; }
                if (c == 'n' && MatchLiteral("null")) { value = null; return true; }
                if (c == '-' || (c >= '0' && c <= '9')) return TryParseNumber(out value, out error);
                error = $"Unexpected token '{c}' at offset {_pos}.";
                return false;
            }

            private bool TryParseObjectInternal(int depth, out object result, out string error)
            {
                result = null; error = null; _pos++;
                var obj = new OrderedJsonObject();
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == '}') { _pos++; result = obj; return true; }
                while (true)
                {
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != '"') { error = $"Expected property name at offset {_pos}."; return false; }
                    if (!TryParseString(out string key, out error)) return false;
                    SkipWhitespace();
                    if (_pos >= _text.Length || _text[_pos] != ':') { error = $"Expected ':' after property '{key}' at offset {_pos}."; return false; }
                    _pos++;
                    if (!TryParseValue(depth, out object val, out error)) return false;
                    if (obj.ContainsKey(key)) { error = $"Duplicate JSON property '{key}'."; return false; }
                    obj.Set(key, val);
                    SkipWhitespace();
                    if (_pos >= _text.Length) { error = "Unterminated JSON object."; return false; }
                    char next = _text[_pos++];
                    if (next == '}') { result = obj; return true; }
                    if (next != ',') { error = $"Expected ',' or '}}' at offset {_pos - 1}."; return false; }
                }
            }

            private bool TryParseArray(int depth, out object result, out string error)
            {
                result = null; error = null; _pos++;
                var list = new List<object>();
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == ']') { _pos++; result = list; return true; }
                while (true)
                {
                    if (!TryParseValue(depth, out object item, out error)) return false;
                    list.Add(item);
                    SkipWhitespace();
                    if (_pos >= _text.Length) { error = "Unterminated JSON array."; return false; }
                    char next = _text[_pos++];
                    if (next == ']') { result = list; return true; }
                    if (next != ',') { error = $"Expected ',' or ']' at offset {_pos - 1}."; return false; }
                }
            }

            private bool TryParseString(out string value, out string error)
            {
                value = null; error = null; _pos++;
                var sb = new StringBuilder();
                while (_pos < _text.Length)
                {
                    char c = _text[_pos++];
                    if (c == '"') { value = sb.ToString(); return true; }
                    if (c < 0x20) { error = $"Unescaped control character in string at offset {_pos - 1}."; return false; }
                    if (c != '\\')
                    {
                        if (char.IsHighSurrogate(c))
                        {
                            if (_pos >= _text.Length || !char.IsLowSurrogate(_text[_pos]))
                            { error = $"Unpaired raw high surrogate in string at offset {_pos - 1}."; return false; }
                            sb.Append(c);
                            sb.Append(_text[_pos++]);
                            continue;
                        }
                        if (char.IsLowSurrogate(c))
                        { error = $"Unpaired raw low surrogate in string at offset {_pos - 1}."; return false; }
                        sb.Append(c);
                        continue;
                    }
                    if (_pos >= _text.Length) { error = "Unterminated string escape."; return false; }
                    char esc = _text[_pos++];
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
                            if (!TryReadHex4(out int codeUnit))
                            { error = $"Invalid unicode escape at offset {_pos}."; return false; }
                            char ch = (char)codeUnit;
                            if (char.IsHighSurrogate(ch))
                            {
                                if (_pos + 6 > _text.Length || _text[_pos] != '\\' || _text[_pos + 1] != 'u')
                                { error = $"Unpaired high surrogate escape at offset {_pos - 6}."; return false; }
                                _pos += 2;
                                if (!TryReadHex4(out int lowUnit) || !char.IsLowSurrogate((char)lowUnit))
                                { error = $"Invalid low surrogate escape at offset {_pos - 4}."; return false; }
                                sb.Append(ch);
                                sb.Append((char)lowUnit);
                            }
                            else if (char.IsLowSurrogate(ch))
                            {
                                error = $"Unpaired low surrogate escape at offset {_pos - 6}.";
                                return false;
                            }
                            else
                            {
                                sb.Append(ch);
                            }
                            break;
                        default: error = $"Invalid escape character '\\{esc}' at offset {_pos - 1}."; return false;
                    }
                }
                error = "Unterminated JSON string.";
                return false;
            }

            private bool TryReadHex4(out int value)
            {
                value = 0;
                if (_pos + 4 > _text.Length) return false;
                int acc = 0;
                for (int i = 0; i < 4; i++)
                {
                    char c = _text[_pos + i];
                    int digit;
                    if (c >= '0' && c <= '9') digit = c - '0';
                    else if (c >= 'a' && c <= 'f') digit = c - 'a' + 10;
                    else if (c >= 'A' && c <= 'F') digit = c - 'A' + 10;
                    else return false;
                    acc = (acc << 4) | digit;
                }
                _pos += 4;
                value = acc;
                return true;
            }

            private bool TryParseNumber(out object value, out string error)
            {
                value = null; error = null; int start = _pos;
                if (_text[_pos] == '-') _pos++;
                if (_pos >= _text.Length) { error = "Invalid JSON number."; return false; }
                if (_text[_pos] == '0') _pos++;
                else if (_text[_pos] >= '1' && _text[_pos] <= '9') { while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9') _pos++; }
                else { error = $"Invalid JSON number at offset {start}."; return false; }
                if (_pos < _text.Length && _text[_pos] == '.')
                {
                    _pos++;
                    int fracStart = _pos;
                    while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9') _pos++;
                    if (_pos == fracStart) { error = $"Invalid fractional number at offset {start}."; return false; }
                }
                if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
                {
                    _pos++;
                    if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-')) _pos++;
                    int expStart = _pos;
                    while (_pos < _text.Length && _text[_pos] >= '0' && _text[_pos] <= '9') _pos++;
                    if (_pos == expStart) { error = $"Invalid exponent in number at offset {start}."; return false; }
                }
                value = new JsonRawNumber(_text.Substring(start, _pos - start));
                return true;
            }

            private bool MatchLiteral(string literal)
            {
                if (_pos + literal.Length > _text.Length) return false;
                for (int i = 0; i < literal.Length; i++) if (_text[_pos + i] != literal[i]) return false;
                _pos += literal.Length;
                return true;
            }

            private void SkipWhitespace()
            {
                while (_pos < _text.Length && (_text[_pos] == ' ' || _text[_pos] == '\t' || _text[_pos] == '\r' || _text[_pos] == '\n'))
                    _pos++;
            }
        }
    }
}
