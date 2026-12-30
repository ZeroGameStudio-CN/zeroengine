using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Animation.Core
{
    public readonly struct AsepriteGeometrySummary
    {
        public readonly int ImageWidth, ImageHeight, FrameCount, CellWidth, CellHeight;
        public readonly int[] FrameDurationsMs;
        public AsepriteGeometrySummary(int imgW, int imgH, int count, int cellW, int cellH, int[] durationsMs)
        { ImageWidth = imgW; ImageHeight = imgH; FrameCount = count; CellWidth = cellW; CellHeight = cellH; FrameDurationsMs = durationsMs ?? Array.Empty<int>(); }
    }

    /// <summary>
    /// 零依赖 .animlib 双向 JSON 编解码器（读取/canonical 写出/SHA-256/Aseprite 几何解析），
    /// 保持 ZeroEngine.Animation.Core 在纯 .NET 与 Unity 中 100% 可移植。
    /// </summary>
    public static class AnimLibraryJsonCodec
    {
        private const int MaxDepth = 32;

        public static bool TryParse(string json, out AnimLibraryBlob lib, out string error, AnimValidationOptions opt = null)
        {
            lib = null;
            if (!TryParseRawJson(json, out object rootObj, out error)) return false;
            if (!(rootObj is Dictionary<string, object> root)) { error = "根节点必须是 JSON 对象。"; return false; }

            try
            {
                var blob = new AnimLibraryBlob
                {
                    SchemaVersion = RInt(root, "schemaVersion", 0),
                    LibraryId = AnimStableId.From(RStr(root, "libraryId")),
                    SourceHash = ComputeSha256Hex(json),
                    SourceGeometryPath = RStr(root, "sourceGeometryPath"),
                    Atlases = ParseAtlases(root)
                };
                ParseClipsInto(root, blob);
                blob.EnsureIndices();

                AnimValidationResult val = AnimLibraryValidator.Validate(blob, opt);
                if (!val.IsValid)
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < val.Issues.Length; i++)
                    {
                        if (val.Issues[i].Severity != AnimValidationSeverity.Error) continue;
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(val.Issues[i].ToString());
                    }
                    error = sb.ToString();
                    return false;
                }

                lib = blob;
                error = null;
                return true;
            }
            catch (FormatException ex) { error = ex.Message; return false; }
        }

        public static string Serialize(AnimLibraryBlob lib)
        {
            if (lib == null) throw new ArgumentNullException(nameof(lib));
            var sb = new StringBuilder(4096);
            sb.AppendLine("{");
            sb.AppendLine($"  \"schemaVersion\": {lib.SchemaVersion},");
            sb.AppendLine($"  \"libraryId\": \"{Esc(lib.LibraryId.Raw)}\",");
            if (!string.IsNullOrWhiteSpace(lib.SourceGeometryPath))
                sb.AppendLine($"  \"sourceGeometryPath\": \"{Esc(lib.SourceGeometryPath)}\",");

            if (lib.Atlases != null && lib.Atlases.Length > 0)
            {
                sb.Append("  \"atlas\": ");
                WriteAtlas(sb, in lib.Atlases[0], "  ");
                sb.AppendLine(",");
                if (lib.Atlases.Length > 1)
                {
                    sb.AppendLine("  \"additionalAtlases\": [");
                    for (int i = 1; i < lib.Atlases.Length; i++)
                    {
                        sb.Append("    ");
                        WriteAtlas(sb, in lib.Atlases[i], "    ");
                        sb.AppendLine(i + 1 < lib.Atlases.Length ? "," : string.Empty);
                    }
                    sb.AppendLine("  ],");
                }
            }

            sb.AppendLine("  \"clips\": [");
            for (int c = 0; c < lib.ClipCount; c++)
            {
                ref AnimClipBlob cl = ref lib.Clips[c];
                sb.AppendLine("    {");
                sb.AppendLine($"      \"clipId\": \"{Esc(cl.ClipId.Raw)}\",");
                sb.AppendLine($"      \"loopMode\": \"{cl.LoopMode}\",");
                sb.AppendLine($"      \"directionMode\": \"{cl.DirectionMode}\",");
                if (cl.MetersPerCycle > 0d) sb.AppendLine($"      \"metersPerCycle\": {F(cl.MetersPerCycle)},");
                if (cl.PhaseCarry != AnimPhaseCarryMode.ResetToZero) sb.AppendLine($"      \"phaseCarry\": \"{cl.PhaseCarry}\",");
                if (cl.IsPlaceholder) sb.AppendLine("      \"isPlaceholder\": true,");
                if (cl.IsOffensive) sb.AppendLine("      \"isOffensive\": true,");
                if (cl.EnterClipId.IsValid) sb.AppendLine($"      \"enterClipId\": \"{Esc(cl.EnterClipId.Raw)}\",");
                if (cl.ExitClipId.IsValid) sb.AppendLine($"      \"exitClipId\": \"{Esc(cl.ExitClipId.Raw)}\",");

                if (cl.MarkerCount > 0)
                {
                    sb.AppendLine("      \"markers\": [");
                    for (int i = 0; i < cl.MarkerCount; i++)
                    {
                        ref AnimMarkerBlob m = ref lib.Markers[cl.MarkerStart + i];
                        string pay = string.IsNullOrEmpty(m.Payload) ? string.Empty : $", \"payload\": \"{Esc(m.Payload)}\"";
                        sb.AppendLine($"        {{ \"markerId\": \"{Esc(m.MarkerId.Raw)}\", \"timeSeconds\": {F(m.TimeSeconds)}, \"frameIndex\": {m.FrameIndex}{pay} }}{(i + 1 < cl.MarkerCount ? "," : string.Empty)}");
                    }
                    sb.AppendLine("      ],");
                }

                if (cl.WindowCount > 0)
                {
                    sb.AppendLine("      \"windows\": [");
                    for (int i = 0; i < cl.WindowCount; i++)
                    {
                        ref AnimWindowBlob w = ref lib.Windows[cl.WindowStart + i];
                        sb.AppendLine($"        {{ \"windowId\": \"{Esc(w.WindowId.Raw)}\", \"startSeconds\": {F(w.StartSeconds)}, \"endSeconds\": {F(w.EndSeconds)} }}{(i + 1 < cl.WindowCount ? "," : string.Empty)}");
                    }
                    sb.AppendLine("      ],");
                }

                sb.AppendLine("      \"tracks\": [");
                for (int t = 0; t < cl.TrackCount; t++)
                {
                    ref AnimTrackBlob tr = ref lib.Tracks[cl.TrackStart + t];
                    sb.AppendLine("        {");
                    sb.AppendLine($"          \"direction\": \"{tr.Direction}\",");
                    sb.AppendLine($"          \"mirrorX\": {(tr.MirrorX ? "true" : "false")},");
                    if (tr.InvertNormalTangentX != tr.MirrorX) sb.AppendLine($"          \"invertNormalTangentX\": {(tr.InvertNormalTangentX ? "true" : "false")},");
                    if (tr.AtlasIndex != 0) sb.AppendLine($"          \"atlasIndex\": {tr.AtlasIndex},");
                    sb.AppendLine("          \"frames\": [");
                    for (int f = 0; f < tr.FrameCount; f++)
                    {
                        ref AnimFrameBlob fr = ref lib.Frames[tr.FrameStart + f];
                        string rootPart = fr.RootDeltaX != 0f || fr.RootDeltaY != 0f ? $", \"rootDeltaX\": {F(fr.RootDeltaX)}, \"rootDeltaY\": {F(fr.RootDeltaY)}" : string.Empty;
                        string sockPart = string.Empty;
                        if (fr.SocketCount > 0)
                        {
                            var ssb = new StringBuilder(", \"sockets\": [");
                            for (int s = 0; s < fr.SocketCount; s++)
                            {
                                ref AnimSocketBlob sk = ref lib.Sockets[fr.SocketStart + s];
                                if (s > 0) ssb.Append(", ");
                                ssb.Append($"{{ \"socketId\": \"{Esc(sk.SocketId.Raw)}\", \"x\": {F(sk.X)}, \"y\": {F(sk.Y)}, \"rotationDeg\": {F(sk.RotationDeg)} }}");
                            }
                            ssb.Append(']');
                            sockPart = ssb.ToString();
                        }
                        sb.AppendLine($"            {{ \"frameIndex\": {fr.FrameIndex}, \"col\": {fr.CellCol}, \"row\": {fr.CellRow}, \"durationMs\": {fr.DurationMs}{rootPart}{sockPart} }}{(f + 1 < tr.FrameCount ? "," : string.Empty)}");
                    }
                    sb.AppendLine("          ]");
                    sb.AppendLine(t + 1 < cl.TrackCount ? "        }," : "        }");
                }
                sb.AppendLine("      ]");
                sb.AppendLine(c + 1 < lib.ClipCount ? "    }," : "    }");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public static bool TryParseAsepriteGeometry(string json, out AsepriteGeometrySummary summary, out string error)
        {
            summary = default;
            if (!TryParseRawJson(json, out object rootObj, out error) || !(rootObj is Dictionary<string, object> root))
            { error = error ?? "Aseprite JSON 必须是对象。"; return false; }

            int imgW = 0, imgH = 0, cellW = 0, cellH = 0;
            if (root.TryGetValue("meta", out object metaObj) && metaObj is Dictionary<string, object> meta
                && meta.TryGetValue("size", out object szObj) && szObj is Dictionary<string, object> sz)
            { imgW = RInt(sz, "w", 0); imgH = RInt(sz, "h", 0); }

            var durs = new List<int>();
            if (root.TryGetValue("frames", out object framesObj))
            {
                if (framesObj is List<object> arr)
                {
                    for (int i = 0; i < arr.Count; i++)
                        if (arr[i] is Dictionary<string, object> fObj) ExtractAseFrame(fObj, ref cellW, ref cellH, durs);
                }
                else if (framesObj is Dictionary<string, object> map)
                {
                    var keys = new List<string>(map.Keys);
                    keys.Sort(StringComparer.Ordinal);
                    for (int i = 0; i < keys.Count; i++)
                        if (map[keys[i]] is Dictionary<string, object> fObj) ExtractAseFrame(fObj, ref cellW, ref cellH, durs);
                }
            }
            if (durs.Count == 0 && imgW <= 0) { error = "Aseprite JSON 缺少有效 frames 或 meta.size。"; return false; }
            summary = new AsepriteGeometrySummary(imgW, imgH, durs.Count, cellW, cellH, durs.ToArray());
            error = null;
            return true;
        }

        private static void ExtractAseFrame(Dictionary<string, object> fObj, ref int cellW, ref int cellH, List<int> durs)
        {
            durs.Add(Math.Max(16, RInt(fObj, "duration", 100)));
            if (cellW <= 0 && fObj.TryGetValue("frame", out object rObj) && rObj is Dictionary<string, object> rect)
            { cellW = RInt(rect, "w", 0); cellH = RInt(rect, "h", 0); }
        }

        public static string ComputeSha256Hex(string utf8)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(utf8 ?? string.Empty));
            var sb = new StringBuilder(64);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        public static bool TryParseRawJson(string json, out object value, out string error)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(json)) { error = "JSON 为空。"; return false; }
            try { var r = new Reader(json); value = r.Read(0); r.End(); error = null; return true; }
            catch (FormatException ex) { error = ex.Message; return false; }
        }

        private static AnimAtlasBlob[] ParseAtlases(Dictionary<string, object> root)
        {
            if (!root.TryGetValue("atlas", out object mainRaw) || !(mainRaw is Dictionary<string, object> mainObj))
                return Array.Empty<AnimAtlasBlob>();
            var list = new List<AnimAtlasBlob> { ParseAtlas(mainObj, "$.atlas") };
            if (root.TryGetValue("additionalAtlases", out object extraRaw) && extraRaw is List<object> extras)
                for (int i = 0; i < extras.Count; i++)
                {
                    if (!(extras[i] is Dictionary<string, object> eObj)) throw new FormatException($"$.additionalAtlases[{i}] 必须是对象。");
                    list.Add(ParseAtlas(eObj, $"$.additionalAtlases[{i}]"));
                }
            return list.ToArray();
        }

        private static AnimAtlasBlob ParseAtlas(Dictionary<string, object> obj, string path)
        {
            AnimSecondaryMapBlob[] sec = Array.Empty<AnimSecondaryMapBlob>();
            if (obj.TryGetValue("secondaryMaps", out object mr) && mr is List<object> ml && ml.Count > 0)
            {
                sec = new AnimSecondaryMapBlob[ml.Count];
                for (int i = 0; i < ml.Count; i++)
                {
                    if (!(ml[i] is Dictionary<string, object> mo)) throw new FormatException($"{path}.secondaryMaps[{i}] 必须是对象。");
                    sec[i] = new AnimSecondaryMapBlob
                    {
                        Kind = REnum(mo, "kind", AnimSecondaryMapKind.Diffuse, $"{path}.secondaryMaps[{i}].kind"),
                        AssetPath = RStr(mo, "assetPath"),
                        ExpectedWidth = RInt(mo, "expectedWidth", 0),
                        ExpectedHeight = RInt(mo, "expectedHeight", 0)
                    };
                }
            }
            return new AnimAtlasBlob
            {
                PixelsPerUnit = (float)RDbl(obj, "pixelsPerUnit", 0d),
                CanvasWidth = RInt(obj, "canvasWidth", 0),
                CanvasHeight = RInt(obj, "canvasHeight", 0),
                FootRow = RInt(obj, "footRow", 0),
                Columns = RInt(obj, "columns", 0),
                Rows = RInt(obj, "rows", 0),
                DiffuseAssetPath = RStr(obj, "diffuseAssetPath"),
                SecondaryMaps = sec
            };
        }

        private static void ParseClipsInto(Dictionary<string, object> root, AnimLibraryBlob blob)
        {
            if (!root.TryGetValue("clips", out object cr) || !(cr is List<object> cl)) return;
            var clips = new AnimClipBlob[cl.Count];
            var tracks = new List<AnimTrackBlob>(cl.Count * 2);
            var frames = new List<AnimFrameBlob>(cl.Count * 8);
            var sockets = new List<AnimSocketBlob>();
            var markers = new List<AnimMarkerBlob>();
            var windows = new List<AnimWindowBlob>();

            for (int i = 0; i < cl.Count; i++)
            {
                if (!(cl[i] is Dictionary<string, object> co)) throw new FormatException($"$.clips[{i}] 必须是对象。");
                string cp = $"$.clips[{i}]";
                int tStart = tracks.Count, mStart = markers.Count, wStart = windows.Count;
                int primaryMs = 0, minMs = int.MaxValue;

                if (co.TryGetValue("tracks", out object trRaw) && trRaw is List<object> trList)
                {
                    for (int t = 0; t < trList.Count; t++)
                    {
                        if (!(trList[t] is Dictionary<string, object> to)) throw new FormatException($"{cp}.tracks[{t}] 必须是对象。");
                        string tp = $"{cp}.tracks[{t}]";
                        bool mirrorX = RBool(to, "mirrorX", false);
                        int fStart = frames.Count;
                        int sumMs = 0;
                        if (to.TryGetValue("frames", out object frRaw) && frRaw is List<object> frList)
                        {
                            for (int f = 0; f < frList.Count; f++)
                            {
                                if (!(frList[f] is Dictionary<string, object> fo)) throw new FormatException($"{tp}.frames[{f}] 必须是对象。");
                                int durMs = RInt(fo, "durationMs", 0);
                                if (durMs > 0) sumMs += durMs;
                                int sStart = sockets.Count;
                                if (fo.TryGetValue("sockets", out object srRaw) && srRaw is List<object> sList)
                                {
                                    for (int s = 0; s < sList.Count; s++)
                                    {
                                        if (!(sList[s] is Dictionary<string, object> so)) throw new FormatException($"{tp}.frames[{f}].sockets[{s}] 必须是对象。");
                                        sockets.Add(new AnimSocketBlob
                                        {
                                            SocketId = AnimStableId.From(RStr(so, "socketId")),
                                            X = (float)RDbl(so, "x", 0d),
                                            Y = (float)RDbl(so, "y", 0d),
                                            RotationDeg = (float)RDbl(so, "rotationDeg", 0d)
                                        });
                                    }
                                }
                                frames.Add(new AnimFrameBlob
                                {
                                    FrameIndex = RInt(fo, "frameIndex", f),
                                    CellCol = RInt(fo, "col", 0),
                                    CellRow = RInt(fo, "row", 0),
                                    DurationMs = durMs,
                                    EndTimeMs = sumMs,
                                    RootDeltaX = (float)RDbl(fo, "rootDeltaX", 0d),
                                    RootDeltaY = (float)RDbl(fo, "rootDeltaY", 0d),
                                    SocketStart = sStart,
                                    SocketCount = sockets.Count - sStart
                                });
                            }
                        }
                        if (t == 0) primaryMs = sumMs;
                        if (sumMs < minMs) minMs = sumMs;
                        tracks.Add(new AnimTrackBlob
                        {
                            Direction = REnum(to, "direction", AnimDirection8.South, tp + ".direction"),
                            MirrorX = mirrorX,
                            InvertNormalTangentX = to.ContainsKey("invertNormalTangentX") ? RBool(to, "invertNormalTangentX", mirrorX) : mirrorX,
                            AtlasIndex = RInt(to, "atlasIndex", 0),
                            FrameStart = fStart,
                            FrameCount = frames.Count - fStart,
                            TotalDurationMs = sumMs
                        });
                    }
                }

                if (co.TryGetValue("markers", out object mkRaw) && mkRaw is List<object> mkList)
                    for (int m = 0; m < mkList.Count; m++)
                    {
                        if (!(mkList[m] is Dictionary<string, object> mo)) throw new FormatException($"{cp}.markers[{m}] 必须是对象。");
                        markers.Add(new AnimMarkerBlob
                        {
                            MarkerId = AnimStableId.From(RStr(mo, "markerId")),
                            TimeSeconds = mo.ContainsKey("timeSeconds") ? RDbl(mo, "timeSeconds", 0d) : RDbl(mo, "timeMs", 0d) / 1000d,
                            FrameIndex = RInt(mo, "frameIndex", 0),
                            Payload = RStr(mo, "payload")
                        });
                    }

                if (co.TryGetValue("windows", out object wkRaw) && wkRaw is List<object> wkList)
                    for (int w = 0; w < wkList.Count; w++)
                    {
                        if (!(wkList[w] is Dictionary<string, object> wo)) throw new FormatException($"{cp}.windows[{w}] 必须是对象。");
                        windows.Add(new AnimWindowBlob
                        {
                            WindowId = AnimStableId.From(RStr(wo, "windowId")),
                            StartSeconds = wo.ContainsKey("startSeconds") ? RDbl(wo, "startSeconds", 0d) : RDbl(wo, "startMs", 0d) / 1000d,
                            EndSeconds = wo.ContainsKey("endSeconds") ? RDbl(wo, "endSeconds", 0d) : RDbl(wo, "endMs", 0d) / 1000d
                        });
                    }

                clips[i] = new AnimClipBlob
                {
                    ClipId = AnimStableId.From(RStr(co, "clipId")),
                    LoopMode = REnum(co, "loopMode", AnimLoopMode.Loop, cp + ".loopMode"),
                    DirectionMode = REnum(co, "directionMode", AnimDirectionMode.Single, cp + ".directionMode"),
                    MetersPerCycle = RDbl(co, "metersPerCycle", 0d),
                    PhaseCarry = REnum(co, "phaseCarry", AnimPhaseCarryMode.ResetToZero, cp + ".phaseCarry"),
                    IsPlaceholder = RBool(co, "isPlaceholder", false),
                    IsOffensive = RBool(co, "isOffensive", false),
                    EnterClipId = AnimStableId.From(RStr(co, "enterClipId")),
                    ExitClipId = AnimStableId.From(RStr(co, "exitClipId")),
                    EnterClipIndex = -1,
                    ExitClipIndex = -1,
                    TrackStart = tStart,
                    TrackCount = tracks.Count - tStart,
                    MarkerStart = mStart,
                    MarkerCount = markers.Count - mStart,
                    WindowStart = wStart,
                    WindowCount = windows.Count - wStart,
                    PrimaryDurationMs = primaryMs,
                    MinTrackDurationMs = minMs == int.MaxValue ? 0 : minMs
                };
            }

            blob.Clips = clips;
            blob.Tracks = tracks.ToArray();
            blob.Frames = frames.ToArray();
            blob.Sockets = sockets.ToArray();
            blob.Markers = markers.ToArray();
            blob.Windows = windows.ToArray();
        }

        private static void WriteAtlas(StringBuilder sb, in AnimAtlasBlob a, string indent)
        {
            sb.AppendLine("{");
            sb.AppendLine($"{indent}  \"pixelsPerUnit\": {F(a.PixelsPerUnit)},");
            sb.AppendLine($"{indent}  \"canvasWidth\": {a.CanvasWidth},");
            sb.AppendLine($"{indent}  \"canvasHeight\": {a.CanvasHeight},");
            sb.AppendLine($"{indent}  \"footRow\": {a.FootRow},");
            sb.AppendLine($"{indent}  \"columns\": {a.Columns},");
            sb.AppendLine($"{indent}  \"rows\": {a.Rows},");
            bool hasSec = a.SecondaryMaps != null && a.SecondaryMaps.Length > 0;
            sb.AppendLine($"{indent}  \"diffuseAssetPath\": \"{Esc(a.DiffuseAssetPath)}\"{(hasSec ? "," : string.Empty)}");
            if (hasSec)
            {
                sb.AppendLine($"{indent}  \"secondaryMaps\": [");
                for (int i = 0; i < a.SecondaryMaps.Length; i++)
                {
                    ref AnimSecondaryMapBlob s = ref a.SecondaryMaps[i];
                    string exp = s.ExpectedWidth > 0 || s.ExpectedHeight > 0 ? $", \"expectedWidth\": {s.ExpectedWidth}, \"expectedHeight\": {s.ExpectedHeight}" : string.Empty;
                    sb.AppendLine($"{indent}    {{ \"kind\": \"{s.Kind}\", \"assetPath\": \"{Esc(s.AssetPath)}\"{exp} }}{(i + 1 < a.SecondaryMaps.Length ? "," : string.Empty)}");
                }
                sb.AppendLine($"{indent}  ]");
            }
            sb.Append($"{indent}}}");
        }

        private static string Esc(string s) => (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        private static string RStr(Dictionary<string, object> o, string k) => o.TryGetValue(k, out object v) && v is string s ? s : string.Empty;
        private static int RInt(Dictionary<string, object> o, string k, int def) => o.TryGetValue(k, out object v) && v is double d ? (int)Math.Round(d) : def;
        private static double RDbl(Dictionary<string, object> o, string k, double def) => o.TryGetValue(k, out object v) && v is double d ? d : def;
        private static bool RBool(Dictionary<string, object> o, string k, bool def) => o.TryGetValue(k, out object v) && v is bool b ? b : def;

        private static TEnum REnum<TEnum>(Dictionary<string, object> o, string k, TEnum def, string path) where TEnum : struct
        {
            if (!o.TryGetValue(k, out object raw) || raw == null) return def;
            if (raw is string s && !string.IsNullOrWhiteSpace(s))
            {
                string t = s.Trim();
                if ((t[0] < '0' || t[0] > '9') && t[0] != '-' && t[0] != '+'
                    && Enum.TryParse(t, true, out TEnum parsed) && Enum.IsDefined(typeof(TEnum), parsed)) return parsed;
            }
            throw new FormatException($"{path} 枚举值无效：{raw}");
        }

        private sealed class Reader
        {
            private readonly string _s;
            private int _p;
            public Reader(string s) { _s = s; if (_s.Length > 0 && _s[0] == '\uFEFF') _p = 1; }
            public void End() { Ws(); if (_p < _s.Length) throw new FormatException($"位置 {_p} 存在多余字符。"); }

            public object Read(int d)
            {
                if (d > MaxDepth) throw new FormatException("JSON 嵌套过深。");
                Ws();
                if (_p >= _s.Length) throw new FormatException("意外结束。");
                char c = _s[_p];
                if (c == '{') return ReadObj(d + 1);
                if (c == '[') return ReadArr(d + 1);
                if (c == '"') return ReadStr();
                if (c == 't') { Lit("true"); return true; }
                if (c == 'f') { Lit("false"); return false; }
                if (c == 'n') { Lit("null"); return null; }
                if (c == '-' || (c >= '0' && c <= '9')) return ReadNum();
                throw new FormatException($"位置 {_p} 非法字符 '{c}'。");
            }

            private Dictionary<string, object> ReadObj(int d)
            {
                _p++; var map = new Dictionary<string, object>(StringComparer.Ordinal); Ws();
                if (_p < _s.Length && _s[_p] == '}') { _p++; return map; }
                while (true)
                {
                    Ws(); string key = ReadStr(); Ws(); Expect(':');
                    map[key] = Read(d); Ws();
                    if (_p < _s.Length && _s[_p] == ',') { _p++; continue; }
                    Expect('}'); return map;
                }
            }

            private List<object> ReadArr(int d)
            {
                _p++; var list = new List<object>(); Ws();
                if (_p < _s.Length && _s[_p] == ']') { _p++; return list; }
                while (true)
                {
                    list.Add(Read(d)); Ws();
                    if (_p < _s.Length && _s[_p] == ',') { _p++; continue; }
                    Expect(']'); return list;
                }
            }

            private string ReadStr()
            {
                Expect('"'); var sb = new StringBuilder();
                while (_p < _s.Length)
                {
                    char c = _s[_p++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (_p >= _s.Length) throw new FormatException("转义截断。");
                        char e = _s[_p++];
                        if (e == 'u' && _p + 4 <= _s.Length && ushort.TryParse(_s.Substring(_p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort u))
                        { sb.Append((char)u); _p += 4; }
                        else sb.Append(e switch { '"' => '"', '\\' => '\\', '/' => '/', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => throw new FormatException($"非法转义 \\{e}") });
                    }
                    else sb.Append(c);
                }
                throw new FormatException("字符串未闭合。");
            }

            private double ReadNum()
            {
                int start = _p;
                if (_s[_p] == '-') _p++;
                while (_p < _s.Length && _s[_p] >= '0' && _s[_p] <= '9') _p++;
                if (_p < _s.Length && _s[_p] == '.') { _p++; while (_p < _s.Length && _s[_p] >= '0' && _s[_p] <= '9') _p++; }
                if (_p < _s.Length && (_s[_p] == 'e' || _s[_p] == 'E')) { _p++; if (_p < _s.Length && (_s[_p] == '+' || _s[_p] == '-')) _p++; while (_p < _s.Length && _s[_p] >= '0' && _s[_p] <= '9') _p++; }
                if (!double.TryParse(_s.Substring(start, _p - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw new FormatException("数字非法。");
                return v;
            }

            private void Lit(string t) { if (_p + t.Length > _s.Length || string.CompareOrdinal(_s, _p, t, 0, t.Length) != 0) throw new FormatException($"期望 {t}"); _p += t.Length; }
            private void Ws() { while (_p < _s.Length && (_s[_p] == ' ' || _s[_p] == '\t' || _s[_p] == '\r' || _s[_p] == '\n')) _p++; }
            private void Expect(char c) { if (_p >= _s.Length || _s[_p] != c) throw new FormatException($"位置 {_p} 期望 '{c}'"); _p++; }
        }
    }
}
