using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Animation.Core
{
    /// <summary>
    /// 零外部依赖的确定性 .animlib (JSON Schema v1) 解析器与 SHA-256 哈希计算器。
    /// 保证 ZGS.Animation.Core 在纯 .NET、Unity、CI 工具中零第三方 DLL 依赖运行。
    /// </summary>
    public static class AnimLibraryJsonParser
    {
        private const int MaxJsonDepth = 32;

        public static bool TryParse(
            string jsonText,
            out AnimLibraryDef library,
            out string error,
            AnimValidationOptions validationOptions = null)
        {
            library = null;
            if (string.IsNullOrWhiteSpace(jsonText))
            {
                error = "JSON 文本为空。";
                return false;
            }

            string sourceHash = ComputeSha256Hex(jsonText);
            try
            {
                var reader = new JsonReader(jsonText);
                object rootObj = reader.ReadValue(0);
                reader.EnsureEnd();
                if (!(rootObj is Dictionary<string, object> root))
                {
                    error = "根节点必须是 JSON 对象。";
                    return false;
                }

                int schemaVersion = ReadInt(root, "schemaVersion", 0);
                AnimStableId libraryId = AnimStableId.From(ReadString(root, "libraryId", string.Empty));
                string sourceGeometryPath = ReadString(root, "sourceGeometryPath", string.Empty);
                AnimAtlasSpec atlas = ParseAtlas(root);
                AnimClipDef[] clips = ParseClips(root);

                var candidate = new AnimLibraryDef(schemaVersion, libraryId, atlas, clips, sourceHash, sourceGeometryPath);
                AnimValidationResult validation = AnimLibraryValidator.Validate(candidate, validationOptions);
                if (!validation.IsValid)
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < validation.Issues.Count; i++)
                    {
                        if (validation.Issues[i].Severity != AnimValidationSeverity.Error)
                        {
                            continue;
                        }

                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(validation.Issues[i].ToString());
                    }

                    error = sb.ToString();
                    return false;
                }

                library = candidate;
                error = null;
                return true;
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static string ComputeSha256Hex(string utf8Text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(utf8Text ?? string.Empty);
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }

                return sb.ToString();
            }
        }

        /// <summary>无第三方依赖的通用有界 JSON 文本解析（供编辑器几何校验等复用）。</summary>
        public static bool TryParseRawJson(string jsonText, out object root, out string error)
        {
            root = null;
            if (string.IsNullOrWhiteSpace(jsonText))
            {
                error = "JSON 文本为空。";
                return false;
            }

            try
            {
                var reader = new JsonReader(jsonText);
                root = reader.ReadValue(0);
                reader.EnsureEnd();
                error = null;
                return true;
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static AnimAtlasSpec ParseAtlas(Dictionary<string, object> root)
        {
            if (!root.TryGetValue("atlas", out object raw) || !(raw is Dictionary<string, object> obj))
            {
                return null;
            }

            float ppu = (float)ReadDouble(obj, "pixelsPerUnit", 0d);
            int canvasW = ReadInt(obj, "canvasWidth", 0);
            int canvasH = ReadInt(obj, "canvasHeight", 0);
            int footRow = ReadInt(obj, "footRow", 0);
            int cols = ReadInt(obj, "columns", 0);
            int rows = ReadInt(obj, "rows", 0);
            string diffusePath = ReadString(obj, "diffuseAssetPath", string.Empty);

            AnimSecondaryMapSpec[] secondaryMaps = Array.Empty<AnimSecondaryMapSpec>();
            if (obj.TryGetValue("secondaryMaps", out object mapsRaw) && mapsRaw is List<object> mapList && mapList.Count > 0)
            {
                secondaryMaps = new AnimSecondaryMapSpec[mapList.Count];
                for (int i = 0; i < mapList.Count; i++)
                {
                    if (!(mapList[i] is Dictionary<string, object> mapObj))
                    {
                        throw new FormatException($"$.atlas.secondaryMaps[{i}] 必须是对象。");
                    }

                    AnimSecondaryMapKind kind = ParseEnum(ReadString(mapObj, "kind", "Diffuse"), AnimSecondaryMapKind.Diffuse, $"$.atlas.secondaryMaps[{i}].kind");
                    string assetPath = ReadString(mapObj, "assetPath", string.Empty);
                    int expW = ReadInt(mapObj, "expectedWidth", 0);
                    int expH = ReadInt(mapObj, "expectedHeight", 0);
                    secondaryMaps[i] = new AnimSecondaryMapSpec(kind, assetPath, expW, expH);
                }
            }

            return new AnimAtlasSpec(ppu, canvasW, canvasH, footRow, cols, rows, diffusePath, secondaryMaps);
        }

        private static AnimClipDef[] ParseClips(Dictionary<string, object> root)
        {
            if (!root.TryGetValue("clips", out object raw) || !(raw is List<object> list))
            {
                return Array.Empty<AnimClipDef>();
            }

            var clips = new AnimClipDef[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is Dictionary<string, object> obj))
                {
                    throw new FormatException($"$.clips[{i}] 必须是对象。");
                }

                string clipPath = $"$.clips[{i}]";
                AnimStableId clipId = AnimStableId.From(ReadString(obj, "clipId", string.Empty));
                AnimLoopMode loopMode = ParseEnum(ReadString(obj, "loopMode", "Loop"), AnimLoopMode.Loop, clipPath + ".loopMode");
                AnimDirectionMode dirMode = ParseEnum(ReadString(obj, "directionMode", "Single"), AnimDirectionMode.Single, clipPath + ".directionMode");
                double metersPerCycle = ReadDouble(obj, "metersPerCycle", 0d);
                AnimPhaseCarryMode phaseCarry = ParseEnum(ReadString(obj, "phaseCarry", "ResetToZero"), AnimPhaseCarryMode.ResetToZero, clipPath + ".phaseCarry");
                bool isPlaceholder = ReadBool(obj, "isPlaceholder", false);
                bool isOffensive = ReadBool(obj, "isOffensive", false);
                AnimStableId enterClipId = AnimStableId.From(ReadString(obj, "enterClipId", string.Empty));
                AnimStableId exitClipId = AnimStableId.From(ReadString(obj, "exitClipId", string.Empty));

                AnimDirectionTrackDef[] tracks = ParseTracks(obj, clipPath);
                AnimMarkerDef[] markers = ParseMarkers(obj, clipPath);
                AnimWindowDef[] windows = ParseWindows(obj, clipPath);

                clips[i] = new AnimClipDef(
                    clipId,
                    loopMode,
                    dirMode,
                    tracks,
                    markers,
                    windows,
                    metersPerCycle,
                    phaseCarry,
                    isPlaceholder,
                    isOffensive,
                    enterClipId,
                    exitClipId);
            }

            return clips;
        }

        private static AnimDirectionTrackDef[] ParseTracks(Dictionary<string, object> clipObj, string clipPath)
        {
            if (!clipObj.TryGetValue("tracks", out object raw) || !(raw is List<object> list))
            {
                return Array.Empty<AnimDirectionTrackDef>();
            }

            var tracks = new AnimDirectionTrackDef[list.Count];
            for (int t = 0; t < list.Count; t++)
            {
                if (!(list[t] is Dictionary<string, object> obj))
                {
                    throw new FormatException($"{clipPath}.tracks[{t}] 必须是对象。");
                }

                string trackPath = $"{clipPath}.tracks[{t}]";
                AnimDirection8 direction = ParseEnum(ReadString(obj, "direction", "South"), AnimDirection8.South, trackPath + ".direction");
                bool mirrorX = ReadBool(obj, "mirrorX", false);
                bool? invertNormal = obj.ContainsKey("invertNormalTangentX") ? ReadBool(obj, "invertNormalTangentX", mirrorX) : (bool?)null;

                AnimFrameDef[] frames = Array.Empty<AnimFrameDef>();
                if (obj.TryGetValue("frames", out object framesRaw) && framesRaw is List<object> frameList)
                {
                    frames = new AnimFrameDef[frameList.Count];
                    for (int f = 0; f < frameList.Count; f++)
                    {
                        if (!(frameList[f] is Dictionary<string, object> fObj))
                        {
                            throw new FormatException($"{trackPath}.frames[{f}] 必须是对象。");
                        }

                        int frameIndex = ReadInt(fObj, "frameIndex", f);
                        int col = ReadInt(fObj, "col", 0);
                        int row = ReadInt(fObj, "row", 0);
                        int durationMs = ReadInt(fObj, "durationMs", 0);
                        float rootDx = (float)ReadDouble(fObj, "rootDeltaX", 0d);
                        float rootDy = (float)ReadDouble(fObj, "rootDeltaY", 0d);

                        AnimSocketDef[] sockets = Array.Empty<AnimSocketDef>();
                        if (fObj.TryGetValue("sockets", out object sockRaw) && sockRaw is List<object> sockList && sockList.Count > 0)
                        {
                            sockets = new AnimSocketDef[sockList.Count];
                            for (int s = 0; s < sockList.Count; s++)
                            {
                                if (!(sockList[s] is Dictionary<string, object> sObj))
                                {
                                    throw new FormatException($"{trackPath}.frames[{f}].sockets[{s}] 必须是对象。");
                                }

                                AnimStableId sid = AnimStableId.From(ReadString(sObj, "socketId", string.Empty));
                                float sx = (float)ReadDouble(sObj, "x", 0d);
                                float sy = (float)ReadDouble(sObj, "y", 0d);
                                float rot = (float)ReadDouble(sObj, "rotationDeg", 0d);
                                sockets[s] = new AnimSocketDef(sid, sx, sy, rot);
                            }
                        }

                        frames[f] = new AnimFrameDef(frameIndex, col, row, durationMs, rootDx, rootDy, sockets);
                    }
                }

                tracks[t] = new AnimDirectionTrackDef(direction, mirrorX, frames, invertNormal);
            }

            return tracks;
        }

        private static AnimMarkerDef[] ParseMarkers(Dictionary<string, object> clipObj, string clipPath)
        {
            if (!clipObj.TryGetValue("markers", out object raw) || !(raw is List<object> list) || list.Count == 0)
            {
                return Array.Empty<AnimMarkerDef>();
            }

            var markers = new AnimMarkerDef[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is Dictionary<string, object> obj))
                {
                    throw new FormatException($"{clipPath}.markers[{i}] 必须是对象。");
                }

                AnimStableId markerId = AnimStableId.From(ReadString(obj, "markerId", string.Empty));
                double timeSec = obj.ContainsKey("timeSeconds")
                    ? ReadDouble(obj, "timeSeconds", 0d)
                    : ReadDouble(obj, "timeMs", 0d) / 1000d;
                int frameIndex = ReadInt(obj, "frameIndex", 0);
                string payload = ReadString(obj, "payload", string.Empty);
                markers[i] = new AnimMarkerDef(markerId, timeSec, frameIndex, payload);
            }

            return markers;
        }

        private static AnimWindowDef[] ParseWindows(Dictionary<string, object> clipObj, string clipPath)
        {
            if (!clipObj.TryGetValue("windows", out object raw) || !(raw is List<object> list) || list.Count == 0)
            {
                return Array.Empty<AnimWindowDef>();
            }

            var windows = new AnimWindowDef[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is Dictionary<string, object> obj))
                {
                    throw new FormatException($"{clipPath}.windows[{i}] 必须是对象。");
                }

                AnimStableId windowId = AnimStableId.From(ReadString(obj, "windowId", string.Empty));
                double startSec = obj.ContainsKey("startSeconds")
                    ? ReadDouble(obj, "startSeconds", 0d)
                    : ReadDouble(obj, "startMs", 0d) / 1000d;
                double endSec = obj.ContainsKey("endSeconds")
                    ? ReadDouble(obj, "endSeconds", 0d)
                    : ReadDouble(obj, "endMs", 0d) / 1000d;
                windows[i] = new AnimWindowDef(windowId, startSec, endSec);
            }

            return windows;
        }

        private static TEnum ParseEnum<TEnum>(string text, TEnum fallback, string path) where TEnum : struct
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return fallback;
            }

            if (Enum.TryParse(text, ignoreCase: true, out TEnum parsed) && Enum.IsDefined(typeof(TEnum), parsed))
            {
                return parsed;
            }

            throw new FormatException($"{path} 枚举值无效：{text}");
        }

        private static string ReadString(Dictionary<string, object> obj, string key, string defaultValue)
        {
            if (!obj.TryGetValue(key, out object value) || value == null)
            {
                return defaultValue;
            }

            if (value is string s)
            {
                return s;
            }

            throw new FormatException($"字段 {key} 应为字符串。");
        }

        private static int ReadInt(Dictionary<string, object> obj, string key, int defaultValue)
        {
            if (!obj.TryGetValue(key, out object value) || value == null)
            {
                return defaultValue;
            }

            if (value is double d && Math.Floor(d) == d && d >= int.MinValue && d <= int.MaxValue)
            {
                return (int)d;
            }

            throw new FormatException($"字段 {key} 应为整数。");
        }

        private static double ReadDouble(Dictionary<string, object> obj, string key, double defaultValue)
        {
            if (!obj.TryGetValue(key, out object value) || value == null)
            {
                return defaultValue;
            }

            if (value is double d)
            {
                return d;
            }

            throw new FormatException($"字段 {key} 应为数值。");
        }

        private static bool ReadBool(Dictionary<string, object> obj, string key, bool defaultValue)
        {
            if (!obj.TryGetValue(key, out object value) || value == null)
            {
                return defaultValue;
            }

            if (value is bool b)
            {
                return b;
            }

            throw new FormatException($"字段 {key} 应为布尔值。");
        }

        private sealed class JsonReader
        {
            private readonly string _src;
            private int _pos;

            public JsonReader(string src)
            {
                _src = src;
                // 跳过可选 UTF-8 BOM。
                if (_src.Length > 0 && _src[0] == '\uFEFF')
                {
                    _pos = 1;
                }
            }

            public void EnsureEnd()
            {
                SkipWhitespace();
                if (_pos < _src.Length)
                {
                    throw new FormatException($"JSON 末尾存在多余字符（位置 {_pos}）。");
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxJsonDepth)
                {
                    throw new FormatException($"JSON 嵌套超过最大深度 {MaxJsonDepth}。");
                }

                SkipWhitespace();
                if (_pos >= _src.Length)
                {
                    throw new FormatException("JSON 提前结束。");
                }

                char c = _src[_pos];
                switch (c)
                {
                    case '{': return ReadObject(depth + 1);
                    case '[': return ReadArray(depth + 1);
                    case '"': return ReadStringToken();
                    case 't': ConsumeLiteral("true"); return true;
                    case 'f': ConsumeLiteral("false"); return false;
                    case 'n': ConsumeLiteral("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ReadNumberToken();
                        }

                        throw new FormatException($"位置 {_pos} 遇到非法 JSON 字符 '{c}'。");
                }
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                _pos++; // '{'
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (Peek('}'))
                {
                    _pos++;
                    return map;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (!Peek('"'))
                    {
                        throw new FormatException($"位置 {_pos} 期望对象键名字符串。");
                    }

                    string key = ReadStringToken();
                    SkipWhitespace();
                    Expect(':');
                    object val = ReadValue(depth);
                    map[key] = val;
                    SkipWhitespace();
                    if (Peek('}'))
                    {
                        _pos++;
                        return map;
                    }

                    Expect(',');
                }
            }

            private List<object> ReadArray(int depth)
            {
                _pos++; // '['
                var list = new List<object>();
                SkipWhitespace();
                if (Peek(']'))
                {
                    _pos++;
                    return list;
                }

                while (true)
                {
                    list.Add(ReadValue(depth));
                    SkipWhitespace();
                    if (Peek(']'))
                    {
                        _pos++;
                        return list;
                    }

                    Expect(',');
                }
            }

            private string ReadStringToken()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (_pos < _src.Length)
                {
                    char c = _src[_pos++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }

                    if (c == '\\')
                    {
                        if (_pos >= _src.Length)
                        {
                            throw new FormatException("字符串转义不完整。");
                        }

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
                                if (_pos + 4 > _src.Length)
                                {
                                    throw new FormatException("Unicode 转义长度不足。");
                                }

                                string hex = _src.Substring(_pos, 4);
                                if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                                {
                                    throw new FormatException($"非法 Unicode 转义：\\u{hex}");
                                }

                                sb.Append((char)code);
                                _pos += 4;
                                break;
                            default:
                                throw new FormatException($"非法转义字符：\\{esc}");
                        }
                    }
                    else if (c < 0x20)
                    {
                        throw new FormatException($"字符串内包含未转义控制字符（位置 {_pos - 1}）。");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                throw new FormatException("字符串未闭合。");
            }

            private double ReadNumberToken()
            {
                int start = _pos;
                if (Peek('-')) _pos++;
                while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                if (Peek('.'))
                {
                    _pos++;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }

                if (Peek('e') || Peek('E'))
                {
                    _pos++;
                    if (Peek('+') || Peek('-')) _pos++;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }

                string token = _src.Substring(start, _pos - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double num)
                    || double.IsNaN(num) || double.IsInfinity(num))
                {
                    throw new FormatException($"位置 {start} 数值格式非法：{token}");
                }

                return num;
            }

            private void ConsumeLiteral(string literal)
            {
                if (_pos + literal.Length > _src.Length
                    || string.Compare(_src, _pos, literal, 0, literal.Length, StringComparison.Ordinal) != 0)
                {
                    throw new FormatException($"位置 {_pos} 期望字面量 {literal}。");
                }

                _pos += literal.Length;
            }

            private void SkipWhitespace()
            {
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    {
                        _pos++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            private bool Peek(char expected) => _pos < _src.Length && _src[_pos] == expected;

            private void Expect(char expected)
            {
                if (_pos >= _src.Length || _src[_pos] != expected)
                {
                    throw new FormatException($"位置 {_pos} 期望字符 '{expected}'。");
                }

                _pos++;
            }
        }
    }
}
