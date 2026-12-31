using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Animation.Core
{
    public readonly struct AsepriteFrameRect
    {
        public readonly int X, Y, W, H, DurationMs;
        public AsepriteFrameRect(int x, int y, int w, int h, int durationMs) { X = x; Y = y; W = w; H = h; DurationMs = durationMs; }
    }

    public readonly struct AsepriteGeometrySummary
    {
        public readonly int ImageWidth, ImageHeight, FrameCount, CellWidth, CellHeight;
        public readonly int[] FrameDurationsMs;
        public readonly AsepriteFrameRect[] FrameRects;
        public AsepriteGeometrySummary(int imgW, int imgH, int count, int cellW, int cellH, int[] durationsMs, AsepriteFrameRect[] frameRects = null)
        { ImageWidth = imgW; ImageHeight = imgH; FrameCount = count; CellWidth = cellW; CellHeight = cellH; FrameDurationsMs = durationsMs ?? Array.Empty<int>(); FrameRects = frameRects ?? Array.Empty<AsepriteFrameRect>(); }
    }

    /// <summary>零依赖 .animlib 双向 JSON 编解码器（读取/canonical 写出/SHA-256/Aseprite 几何解析）。</summary>
    public static class AnimLibraryJsonCodec
    {
        private const int MaxDepth = 32;

        public static bool TryParse(string json, out AnimLibraryBlob lib, out string error, AnimValidationOptions opt = null)
        {
            lib = null;
            if (!TryParseRawJson(json, out object rootObj, out error)) return false;
            if (rootObj is not Dictionary<string, object> root) { error = "根节点必须是 JSON 对象。"; return false; }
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
                        if (val.Issues[i].Severity == AnimValidationSeverity.Error) { if (sb.Length > 0) sb.AppendLine(); sb.Append(val.Issues[i]); }
                    error = sb.ToString();
                    return false;
                }
                lib = blob; error = null; return true;
            }
            catch (FormatException ex) { error = ex.Message; return false; }
        }

        public static string Serialize(AnimLibraryBlob lib)
        {
            if (lib == null) throw new ArgumentNullException(nameof(lib));
            var sb = new StringBuilder(4096);
            sb.AppendLine("{").AppendLine($"  \"schemaVersion\": {lib.SchemaVersion},").AppendLine($"  \"libraryId\": \"{Esc(lib.LibraryId.Raw)}\",");
            if (!string.IsNullOrWhiteSpace(lib.SourceGeometryPath)) sb.AppendLine($"  \"sourceGeometryPath\": \"{Esc(lib.SourceGeometryPath)}\",");

            if (lib.AtlasCount > 0)
            {
                sb.Append("  \"atlas\": "); WriteAtlas(sb, in lib.Atlases[0], "  "); sb.AppendLine(",");
                if (lib.AtlasCount > 1)
                {
                    sb.AppendLine("  \"additionalAtlases\": [");
                    for (int i = 1; i < lib.AtlasCount; i++) { sb.Append("    "); WriteAtlas(sb, in lib.Atlases[i], "    "); sb.AppendLine(i + 1 < lib.AtlasCount ? "," : ""); }
                    sb.AppendLine("  ],");
                }
            }

            sb.AppendLine("  \"clips\": [");
            for (int c = 0; c < lib.ClipCount; c++) WriteClip(sb, lib, in lib.Clips[c], c + 1 < lib.ClipCount);
            return sb.AppendLine("  ]").AppendLine("}").ToString();
        }

        public static bool TryParseAsepriteGeometry(string json, out AsepriteGeometrySummary summary, out string error)
        {
            summary = default;
            if (!TryParseRawJson(json, out object rootObj, out error) || rootObj is not Dictionary<string, object> root) { error ??= "Aseprite JSON 必须是对象。"; return false; }
            int imgW = 0, imgH = 0, cellW = 0, cellH = 0;
            if (root.TryGetValue("meta", out object mo) && mo is Dictionary<string, object> meta && meta.TryGetValue("size", out object so) && so is Dictionary<string, object> sz)
            { imgW = RInt(sz, "w", 0); imgH = RInt(sz, "h", 0); }

            var durs = new List<int>(); var rects = new List<AsepriteFrameRect>();
            if (root.TryGetValue("frames", out object fo))
            {
                if (fo is List<object> arr) { for (int i = 0; i < arr.Count; i++) if (arr[i] is Dictionary<string, object> f) ExtractAseFrame(f, ref cellW, ref cellH, durs, rects); }
                else if (fo is Dictionary<string, object> map)
                {
                    var keys = new List<string>(map.Keys); keys.Sort(CompareNaturalKey);
                    for (int i = 0; i < keys.Count; i++) if (map[keys[i]] is Dictionary<string, object> f) ExtractAseFrame(f, ref cellW, ref cellH, durs, rects);
                }
            }
            if (durs.Count == 0 && imgW <= 0) { error = "Aseprite JSON 缺少有效 frames 或 meta.size。"; return false; }
            summary = new AsepriteGeometrySummary(imgW, imgH, durs.Count, cellW, cellH, durs.ToArray(), rects.ToArray());
            error = null; return true;
        }

        public static int CompareNaturalKey(string a, string b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            int ia = 0, ib = 0;
            while (ia < a.Length && ib < b.Length)
            {
                if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
                {
                    int sa = ia, sb = ib;
                    while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                    while (ib < b.Length && char.IsDigit(b[ib])) ib++;
                    int za = sa; while (za < ia && a[za] == '0') za++;
                    int zb = sb; while (zb < ib && b[zb] == '0') zb++;
                    int la = ia - za, lb = ib - zb;
                    if (la != lb) return la.CompareTo(lb);
                    for (int k = 0; k < la; k++) if (a[za + k] != b[zb + k]) return a[za + k].CompareTo(b[zb + k]);
                    if ((ia - sa) != (ib - sb)) return (ia - sa).CompareTo(ib - sb);
                }
                else { if (a[ia] != b[ib]) return a[ia].CompareTo(b[ib]); ia++; ib++; }
            }
            return a.Length.CompareTo(b.Length);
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

        private static void ExtractAseFrame(Dictionary<string, object> fObj, ref int cellW, ref int cellH, List<int> durs, List<AsepriteFrameRect> rects)
        {
            int dur = Math.Max(16, RInt(fObj, "duration", 100)); durs.Add(dur);
            int x = 0, y = 0, w = 0, h = 0;
            if (fObj.TryGetValue("frame", out object ro) && ro is Dictionary<string, object> r)
            { x = RInt(r, "x", 0); y = RInt(r, "y", 0); w = RInt(r, "w", 0); h = RInt(r, "h", 0); if (cellW <= 0) { cellW = w; cellH = h; } }
            rects.Add(new AsepriteFrameRect(x, y, w, h, dur));
        }

        private static AnimAtlasBlob[] ParseAtlases(Dictionary<string, object> root)
        {
            if (!root.TryGetValue("atlas", out object mr) || mr is not Dictionary<string, object> mainObj) return Array.Empty<AnimAtlasBlob>();
            var list = new List<AnimAtlasBlob> { ParseAtlas(mainObj, "$.atlas") };
            if (root.TryGetValue("additionalAtlases", out object er) && er is List<object> extras)
                for (int i = 0; i < extras.Count; i++) list.Add(ParseAtlas(Obj(extras[i], $"$.additionalAtlases[{i}]"), $"$.additionalAtlases[{i}]"));
            return list.ToArray();
        }

        private static AnimAtlasBlob ParseAtlas(Dictionary<string, object> o, string path)
        {
            var sec = Array.Empty<AnimSecondaryMapBlob>();
            if (o.TryGetValue("secondaryMaps", out object mr) && mr is List<object> ml && ml.Count > 0)
            {
                sec = new AnimSecondaryMapBlob[ml.Count];
                for (int i = 0; i < ml.Count; i++)
                {
                    var mo = Obj(ml[i], $"{path}.secondaryMaps[{i}]");
                    sec[i] = new AnimSecondaryMapBlob { Kind = REnum(mo, "kind", AnimSecondaryMapKind.Diffuse, $"{path}.secondaryMaps[{i}].kind"), AssetPath = RStr(mo, "assetPath"), ExpectedWidth = RInt(mo, "expectedWidth", 0), ExpectedHeight = RInt(mo, "expectedHeight", 0) };
                }
            }
            return new AnimAtlasBlob { PixelsPerUnit = (float)RDbl(o, "pixelsPerUnit", 0d), CanvasWidth = RInt(o, "canvasWidth", 0), CanvasHeight = RInt(o, "canvasHeight", 0), FootRow = RInt(o, "footRow", 0), Columns = RInt(o, "columns", 0), Rows = RInt(o, "rows", 0), DiffuseAssetPath = RStr(o, "diffuseAssetPath"), SecondaryMaps = sec };
        }

        private static void ParseClipsInto(Dictionary<string, object> root, AnimLibraryBlob blob)
        {
            if (!root.TryGetValue("clips", out object cr) || cr is not List<object> cl) return;
            var clips = new AnimClipBlob[cl.Count];
            var tracks = new List<AnimTrackBlob>(cl.Count * 2); var frames = new List<AnimFrameBlob>(cl.Count * 8);
            var sockets = new List<AnimSocketBlob>(); var markers = new List<AnimMarkerBlob>(); var windows = new List<AnimWindowBlob>();
            var boxes = new List<AnimBoxBlob>(); var curves = new List<AnimCurveBlob>(); var keys = new List<AnimCurveKeyBlob>();

            for (int i = 0; i < cl.Count; i++)
            {
                string cp = $"$.clips[{i}]";
                var co = Obj(cl[i], cp);
                int tStart = tracks.Count, mStart = markers.Count, wStart = windows.Count, cvStart = curves.Count, primaryMs = 0, minMs = int.MaxValue;

                if (co.TryGetValue("tracks", out object trRaw) && trRaw is List<object> trList)
                    for (int t = 0; t < trList.Count; t++)
                    {
                        string tp = $"{cp}.tracks[{t}]"; var to = Obj(trList[t], tp);
                        bool mirrorX = RBool(to, "mirrorX", false); int fStart = frames.Count, sumMs = 0;
                        if (to.TryGetValue("frames", out object frRaw) && frRaw is List<object> frList)
                            for (int f = 0; f < frList.Count; f++)
                            {
                                var fo = Obj(frList[f], $"{tp}.frames[{f}]");
                                int durMs = RInt(fo, "durationMs", 0); if (durMs > 0) sumMs += durMs;
                                int sStart = sockets.Count, bStart = boxes.Count;
                                if (fo.TryGetValue("sockets", out object sr) && sr is List<object> sl)
                                    for (int s = 0; s < sl.Count; s++) { var so = Obj(sl[s], $"{tp}.frames[{f}].sockets[{s}]"); sockets.Add(new AnimSocketBlob { SocketId = AnimStableId.From(RStr(so, "socketId")), X = (float)RDbl(so, "x", 0d), Y = (float)RDbl(so, "y", 0d), RotationDeg = (float)RDbl(so, "rotationDeg", 0d) }); }
                                if (fo.TryGetValue("boxes", out object br) && br is List<object> bl)
                                    for (int b = 0; b < bl.Count; b++) { var bo = Obj(bl[b], $"{tp}.frames[{f}].boxes[{b}]"); boxes.Add(new AnimBoxBlob { BoxId = AnimStableId.From(RStr(bo, "boxId")), Kind = REnum(bo, "kind", AnimBoxKind.Hitbox, $"{tp}.frames[{f}].boxes[{b}].kind"), X = (float)RDbl(bo, "x", 0d), Y = (float)RDbl(bo, "y", 0d), Width = (float)RDbl(bo, "w", 0d), Height = (float)RDbl(bo, "h", 0d) }); }
                                bool hasRect = fo.TryGetValue("rect", out object rr) && rr is Dictionary<string, object>;
                                var ro = hasRect ? (Dictionary<string, object>)rr : null;
                                frames.Add(new AnimFrameBlob
                                {
                                    FrameIndex = RInt(fo, "frameIndex", f), CellCol = RInt(fo, "col", 0), CellRow = RInt(fo, "row", 0),
                                    DurationMs = durMs, EndTimeMs = sumMs, RootDeltaX = (float)RDbl(fo, "rootDeltaX", 0d), RootDeltaY = (float)RDbl(fo, "rootDeltaY", 0d),
                                    SocketStart = sStart, SocketCount = sockets.Count - sStart, BoxStart = bStart, BoxCount = boxes.Count - bStart,
                                    HasCustomRect = hasRect, PixelX = hasRect ? RInt(ro, "x", 0) : 0, PixelY = hasRect ? RInt(ro, "y", 0) : 0, PixelW = hasRect ? RInt(ro, "w", 0) : 0, PixelH = hasRect ? RInt(ro, "h", 0) : 0
                                });
                            }
                        if (t == 0) primaryMs = sumMs;
                        if (sumMs < minMs) minMs = sumMs;
                        tracks.Add(new AnimTrackBlob { Direction = REnum(to, "direction", AnimDirection8.South, tp + ".direction"), MirrorX = mirrorX, InvertNormalTangentX = to.ContainsKey("invertNormalTangentX") ? RBool(to, "invertNormalTangentX", mirrorX) : mirrorX, AtlasIndex = RInt(to, "atlasIndex", 0), FrameStart = fStart, FrameCount = frames.Count - fStart, TotalDurationMs = sumMs, MetersPerCycle = RDbl(to, "metersPerCycle", 0d) });
                    }

                double minDurSec = minMs == int.MaxValue ? 0d : minMs / 1000d;
                ParseClipMarkersAndWindows(co, cp, minDurSec, markers, windows);
                if (co.TryGetValue("curves", out object cvr) && cvr is List<object> cvl)
                    for (int cv = 0; cv < cvl.Count; cv++)
                    {
                        var cvo = Obj(cvl[cv], $"{cp}.curves[{cv}]"); int ks = keys.Count;
                        if (cvo.TryGetValue("keys", out object kr) && kr is List<object> kl)
                            for (int k = 0; k < kl.Count; k++) { var ko = Obj(kl[k], $"{cp}.curves[{cv}].keys[{k}]"); keys.Add(new AnimCurveKeyBlob { TimeSeconds = (float)RDbl(ko, "t", 0d), Value = (float)RDbl(ko, "v", 0d), Stepped = RBool(ko, "stepped", false) }); }
                        curves.Add(new AnimCurveBlob { CurveId = AnimStableId.From(RStr(cvo, "curveId")), KeyStart = ks, KeyCount = keys.Count - ks });
                    }

                clips[i] = new AnimClipBlob
                {
                    ClipId = AnimStableId.From(RStr(co, "clipId")), LoopMode = REnum(co, "loopMode", AnimLoopMode.Loop, cp + ".loopMode"),
                    DirectionMode = REnum(co, "directionMode", AnimDirectionMode.Single, cp + ".directionMode"), MetersPerCycle = RDbl(co, "metersPerCycle", 0d),
                    PhaseCarry = REnum(co, "phaseCarry", AnimPhaseCarryMode.ResetToZero, cp + ".phaseCarry"), IsPlaceholder = RBool(co, "isPlaceholder", false),
                    IsOffensive = RBool(co, "isOffensive", false), EnterClipId = AnimStableId.From(RStr(co, "enterClipId")), ExitClipId = AnimStableId.From(RStr(co, "exitClipId")),
                    EnterClipIndex = -1, ExitClipIndex = -1, TrackStart = tStart, TrackCount = tracks.Count - tStart, MarkerStart = mStart, MarkerCount = markers.Count - mStart,
                    WindowStart = wStart, WindowCount = windows.Count - wStart, CurveStart = cvStart, CurveCount = curves.Count - cvStart,
                    PrimaryDurationMs = primaryMs, MinTrackDurationMs = minMs == int.MaxValue ? 0 : minMs
                };
            }
            blob.Clips = clips; blob.Tracks = tracks.ToArray(); blob.Frames = frames.ToArray(); blob.Sockets = sockets.ToArray();
            blob.Markers = markers.ToArray(); blob.Windows = windows.ToArray(); blob.Boxes = boxes.ToArray(); blob.Curves = curves.ToArray(); blob.CurveKeys = keys.ToArray();
        }

        private static void ParseClipMarkersAndWindows(Dictionary<string, object> co, string cp, double minDurSec, List<AnimMarkerBlob> markers, List<AnimWindowBlob> windows)
        {
            int mStart = markers.Count;
            if (co.TryGetValue("markers", out object mr) && mr is List<object> ml)
            {
                for (int m = 0; m < ml.Count; m++)
                {
                    var mo = Obj(ml[m], $"{cp}.markers[{m}]");
                    double tSec = mo.ContainsKey("timeSeconds") ? RDbl(mo, "timeSeconds", 0d) : RDbl(mo, "timeMs", 0d) / 1000d;
                    if (minDurSec > 0d && tSec > minDurSec && tSec <= minDurSec + AnimMath.EndTimeTolerance) tSec = minDurSec;
                    markers.Add(new AnimMarkerBlob { MarkerId = AnimStableId.From(RStr(mo, "markerId")), TimeSeconds = tSec, FrameIndex = RInt(mo, "frameIndex", 0), Payload = RStr(mo, "payload") });
                }
                for (int mi = mStart + 1; mi < markers.Count; mi++)
                {
                    AnimMarkerBlob key = markers[mi];
                    int mj = mi - 1;
                    while (mj >= mStart && markers[mj].TimeSeconds > key.TimeSeconds) { markers[mj + 1] = markers[mj]; mj--; }
                    markers[mj + 1] = key;
                }
            }
            if (co.TryGetValue("windows", out object wr) && wr is List<object> wl)
            {
                for (int w = 0; w < wl.Count; w++)
                {
                    var wo = Obj(wl[w], $"{cp}.windows[{w}]");
                    double sSec = wo.ContainsKey("startSeconds") ? RDbl(wo, "startSeconds", 0d) : RDbl(wo, "startMs", 0d) / 1000d;
                    double eSec = wo.ContainsKey("endSeconds") ? RDbl(wo, "endSeconds", 0d) : RDbl(wo, "endMs", 0d) / 1000d;
                    if (minDurSec > 0d && sSec <= eSec)
                    {
                        if (sSec > minDurSec && sSec <= minDurSec + AnimMath.EndTimeTolerance) sSec = minDurSec;
                        if (eSec > minDurSec && eSec <= minDurSec + AnimMath.EndTimeTolerance) eSec = minDurSec;
                    }
                    windows.Add(new AnimWindowBlob { WindowId = AnimStableId.From(RStr(wo, "windowId")), StartSeconds = sSec, EndSeconds = eSec });
                }
            }
        }

        private static void WriteAtlas(StringBuilder sb, in AnimAtlasBlob a, string ind)
        {
            bool hasSec = a.SecondaryMaps != null && a.SecondaryMaps.Length > 0;
            sb.AppendLine("{").AppendLine($"{ind}  \"pixelsPerUnit\": {F(a.PixelsPerUnit)},").AppendLine($"{ind}  \"canvasWidth\": {a.CanvasWidth},")
              .AppendLine($"{ind}  \"canvasHeight\": {a.CanvasHeight},").AppendLine($"{ind}  \"footRow\": {a.FootRow},")
              .AppendLine($"{ind}  \"columns\": {a.Columns},").AppendLine($"{ind}  \"rows\": {a.Rows},")
              .AppendLine($"{ind}  \"diffuseAssetPath\": \"{Esc(a.DiffuseAssetPath)}\"{(hasSec ? "," : "")}");
            if (hasSec)
            {
                sb.AppendLine($"{ind}  \"secondaryMaps\": [");
                for (int i = 0; i < a.SecondaryMaps.Length; i++)
                {
                    ref AnimSecondaryMapBlob s = ref a.SecondaryMaps[i];
                    string exp = s.ExpectedWidth > 0 || s.ExpectedHeight > 0 ? $", \"expectedWidth\": {s.ExpectedWidth}, \"expectedHeight\": {s.ExpectedHeight}" : "";
                    sb.AppendLine($"{ind}    {{ \"kind\": \"{s.Kind}\", \"assetPath\": \"{Esc(s.AssetPath)}\"{exp} }}{(i + 1 < a.SecondaryMaps.Length ? "," : "")}");
                }
                sb.AppendLine($"{ind}  ]");
            }
            sb.Append($"{ind}}}");
        }

        private static void WriteClip(StringBuilder sb, AnimLibraryBlob lib, in AnimClipBlob cl, bool trailingComma)
        {
            sb.AppendLine("    {").AppendLine($"      \"clipId\": \"{Esc(cl.ClipId.Raw)}\",").AppendLine($"      \"loopMode\": \"{cl.LoopMode}\",").AppendLine($"      \"directionMode\": \"{cl.DirectionMode}\",");
            if (cl.MetersPerCycle > 0d) sb.AppendLine($"      \"metersPerCycle\": {F(cl.MetersPerCycle)},");
            if (cl.PhaseCarry != AnimPhaseCarryMode.ResetToZero) sb.AppendLine($"      \"phaseCarry\": \"{cl.PhaseCarry}\",");
            if (cl.IsPlaceholder) sb.AppendLine("      \"isPlaceholder\": true,");
            if (cl.IsOffensive) sb.AppendLine("      \"isOffensive\": true,");
            if (cl.EnterClipId.IsValid) sb.AppendLine($"      \"enterClipId\": \"{Esc(cl.EnterClipId.Raw)}\",");
            if (cl.ExitClipId.IsValid) sb.AppendLine($"      \"exitClipId\": \"{Esc(cl.ExitClipId.Raw)}\",");

            if (cl.MarkerCount > 0)
            {
                sb.AppendLine("      \"markers\": [");
                for (int i = 0; i < cl.MarkerCount; i++) { ref AnimMarkerBlob m = ref lib.Markers[cl.MarkerStart + i]; sb.AppendLine($"        {{ \"markerId\": \"{Esc(m.MarkerId.Raw)}\", \"timeSeconds\": {F(m.TimeSeconds)}, \"frameIndex\": {m.FrameIndex}{(string.IsNullOrEmpty(m.Payload) ? "" : $", \"payload\": \"{Esc(m.Payload)}\"")} }}{(i + 1 < cl.MarkerCount ? "," : "")}"); }
                sb.AppendLine("      ],");
            }
            if (cl.WindowCount > 0)
            {
                sb.AppendLine("      \"windows\": [");
                for (int i = 0; i < cl.WindowCount; i++) { ref AnimWindowBlob w = ref lib.Windows[cl.WindowStart + i]; sb.AppendLine($"        {{ \"windowId\": \"{Esc(w.WindowId.Raw)}\", \"startSeconds\": {F(w.StartSeconds)}, \"endSeconds\": {F(w.EndSeconds)} }}{(i + 1 < cl.WindowCount ? "," : "")}"); }
                sb.AppendLine("      ],");
            }
            if (cl.CurveCount > 0 && lib.Curves != null && lib.CurveKeys != null)
            {
                sb.AppendLine("      \"curves\": [");
                for (int i = 0; i < cl.CurveCount; i++)
                {
                    ref AnimCurveBlob cv = ref lib.Curves[cl.CurveStart + i];
                    sb.Append($"        {{ \"curveId\": \"{Esc(cv.CurveId.Raw)}\", \"keys\": [");
                    for (int k = 0; k < cv.KeyCount; k++) { ref AnimCurveKeyBlob ky = ref lib.CurveKeys[cv.KeyStart + k]; if (k > 0) sb.Append(", "); sb.Append($"{{ \"t\": {F(ky.TimeSeconds)}, \"v\": {F(ky.Value)}{(ky.Stepped ? ", \"stepped\": true" : "")} }}"); }
                    sb.AppendLine($"] }}{(i + 1 < cl.CurveCount ? "," : "")}");
                }
                sb.AppendLine("      ],");
            }
            sb.AppendLine("      \"tracks\": [");
            for (int t = 0; t < cl.TrackCount; t++)
            {
                ref AnimTrackBlob tr = ref lib.Tracks[cl.TrackStart + t];
                sb.AppendLine("        {").AppendLine($"          \"direction\": \"{tr.Direction}\",").AppendLine($"          \"mirrorX\": {(tr.MirrorX ? "true" : "false")},");
                if (tr.InvertNormalTangentX != tr.MirrorX) sb.AppendLine($"          \"invertNormalTangentX\": {(tr.InvertNormalTangentX ? "true" : "false")},");
                if (tr.AtlasIndex != 0) sb.AppendLine($"          \"atlasIndex\": {tr.AtlasIndex},");
                if (tr.MetersPerCycle > 0d) sb.AppendLine($"          \"metersPerCycle\": {F(tr.MetersPerCycle)},");
                sb.AppendLine("          \"frames\": [");
                for (int f = 0; f < tr.FrameCount; f++)
                {
                    ref AnimFrameBlob fr = ref lib.Frames[tr.FrameStart + f];
                    sb.Append($"            {{ \"frameIndex\": {fr.FrameIndex}, \"col\": {fr.CellCol}, \"row\": {fr.CellRow}, \"durationMs\": {fr.DurationMs}");
                    if (fr.HasCustomRect) sb.Append($", \"rect\": {{ \"x\": {fr.PixelX}, \"y\": {fr.PixelY}, \"w\": {fr.PixelW}, \"h\": {fr.PixelH} }}");
                    if (fr.RootDeltaX != 0f || fr.RootDeltaY != 0f) sb.Append($", \"rootDeltaX\": {F(fr.RootDeltaX)}, \"rootDeltaY\": {F(fr.RootDeltaY)}");
                    if (fr.SocketCount > 0)
                    {
                        sb.Append(", \"sockets\": [");
                        for (int s = 0; s < fr.SocketCount; s++) { ref AnimSocketBlob sk = ref lib.Sockets[fr.SocketStart + s]; if (s > 0) sb.Append(", "); sb.Append($"{{ \"socketId\": \"{Esc(sk.SocketId.Raw)}\", \"x\": {F(sk.X)}, \"y\": {F(sk.Y)}, \"rotationDeg\": {F(sk.RotationDeg)} }}"); }
                        sb.Append(']');
                    }
                    if (fr.BoxCount > 0 && lib.Boxes != null)
                    {
                        sb.Append(", \"boxes\": [");
                        for (int b = 0; b < fr.BoxCount; b++) { ref AnimBoxBlob bx = ref lib.Boxes[fr.BoxStart + b]; if (b > 0) sb.Append(", "); sb.Append($"{{ \"boxId\": \"{Esc(bx.BoxId.Raw)}\", \"kind\": \"{bx.Kind}\", \"x\": {F(bx.X)}, \"y\": {F(bx.Y)}, \"w\": {F(bx.Width)}, \"h\": {F(bx.Height)} }}"); }
                        sb.Append(']');
                    }
                    sb.AppendLine($" }}{(f + 1 < tr.FrameCount ? "," : "")}");
                }
                sb.AppendLine("          ]").AppendLine(t + 1 < cl.TrackCount ? "        }," : "        }");
            }
            sb.AppendLine("      ]").AppendLine(trailingComma ? "    }," : "    }");
        }

        private static Dictionary<string, object> Obj(object raw, string path) => raw as Dictionary<string, object> ?? throw new FormatException($"{path} 必须是对象。");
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
                if ((t[0] < '0' || t[0] > '9') && t[0] != '-' && t[0] != '+' && Enum.TryParse(t, true, out TEnum parsed) && Enum.IsDefined(typeof(TEnum), parsed)) return parsed;
            }
            throw new FormatException($"{path} 枚举值无效：{raw}");
        }

        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break; case '"': sb.Append("\\\""); break; case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break; case '\t': sb.Append("\\t"); break; case '\b': sb.Append("\\b"); break; case '\f': sb.Append("\\f"); break;
                    default: if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); else sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private sealed class Reader
        {
            private readonly string _s; private int _p;
            public Reader(string s) { _s = s; if (_s.Length > 0 && _s[0] == '\uFEFF') _p = 1; }
            public void End() { Ws(); if (_p < _s.Length) throw new FormatException($"位置 {_p} 存在多余字符。"); }

            public object Read(int d)
            {
                if (d > MaxDepth) throw new FormatException("JSON 嵌套过深。");
                Ws(); if (_p >= _s.Length) throw new FormatException("意外结束。");
                return _s[_p] switch
                {
                    '{' => ReadObj(d + 1), '[' => ReadArr(d + 1), '"' => ReadStr(),
                    't' => Lit("true", true), 'f' => Lit("false", false), 'n' => Lit("null", null),
                    '-' or (>= '0' and <= '9') => ReadNum(),
                    _ => throw new FormatException($"位置 {_p} 非法字符 '{_s[_p]}'。")
                };
            }

            private Dictionary<string, object> ReadObj(int d)
            {
                _p++; var map = new Dictionary<string, object>(StringComparer.Ordinal); Ws();
                if (_p < _s.Length && _s[_p] == '}') { _p++; return map; }
                while (true) { Ws(); string key = ReadStr(); Ws(); Expect(':'); map[key] = Read(d); Ws(); if (_p < _s.Length && _s[_p] == ',') { _p++; continue; } Expect('}'); return map; }
            }

            private List<object> ReadArr(int d)
            {
                _p++; var list = new List<object>(); Ws();
                if (_p < _s.Length && _s[_p] == ']') { _p++; return list; }
                while (true) { list.Add(Read(d)); Ws(); if (_p < _s.Length && _s[_p] == ',') { _p++; continue; } Expect(']'); return list; }
            }

            private string ReadStr()
            {
                Expect('"'); var sb = new StringBuilder();
                while (_p < _s.Length)
                {
                    char c = _s[_p++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_p >= _s.Length) throw new FormatException("转义截断。");
                    char e = _s[_p++];
                    if (e == 'u' && _p + 4 <= _s.Length && ushort.TryParse(_s.Substring(_p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort u)) { sb.Append((char)u); _p += 4; }
                    else sb.Append(e switch { '"' => '"', '\\' => '\\', '/' => '/', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => throw new FormatException($"非法转义 \\{e}") });
                }
                throw new FormatException("字符串未闭合。");
            }

            private double ReadNum()
            {
                int start = _p;
                if (_s[_p] == '-') _p++;
                while (_p < _s.Length && char.IsDigit(_s[_p])) _p++;
                if (_p < _s.Length && _s[_p] == '.') { _p++; while (_p < _s.Length && char.IsDigit(_s[_p])) _p++; }
                if (_p < _s.Length && (_s[_p] == 'e' || _s[_p] == 'E')) { _p++; if (_p < _s.Length && (_s[_p] == '+' || _s[_p] == '-')) _p++; while (_p < _s.Length && char.IsDigit(_s[_p])) _p++; }
                if (!double.TryParse(_s.Substring(start, _p - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw new FormatException("数字非法。");
                return v;
            }

            private object Lit(string t, object v) { if (_p + t.Length > _s.Length || string.CompareOrdinal(_s, _p, t, 0, t.Length) != 0) throw new FormatException($"期望 {t}"); _p += t.Length; return v; }
            private void Ws() { while (_p < _s.Length && (_s[_p] is ' ' or '\t' or '\r' or '\n')) _p++; }
            private void Expect(char c) { if (_p >= _s.Length || _s[_p] != c) throw new FormatException($"位置 {_p} 期望 '{c}'"); _p++; }
        }
    }
}
