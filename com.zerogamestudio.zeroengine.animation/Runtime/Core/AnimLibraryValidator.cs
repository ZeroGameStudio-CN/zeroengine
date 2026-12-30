using System;
using System.Collections.Generic;

namespace ZeroEngine.Animation.Core
{
    public enum AnimValidationSeverity : byte { Warning = 0, Error = 1 }

    public readonly struct AnimValidationIssue
    {
        public readonly AnimValidationSeverity Severity;
        public readonly string Code, Path, Message;
        public AnimValidationIssue(AnimValidationSeverity s, string code, string path, string msg)
        { Severity = s; Code = code ?? string.Empty; Path = path ?? string.Empty; Message = msg ?? string.Empty; }
        public override string ToString() => $"[{Severity}:{Code}] {Path}: {Message}";
    }

    public sealed class AnimValidationOptions
    {
        public bool RequireProductionReady { get; set; }
        public bool RequireOffensiveContactMarker { get; set; }
        public bool RequireGpuLutCompatible { get; set; }
        public IReadOnlyList<AnimStableId> RequiredClipIds { get; set; }
    }

    public sealed class AnimValidationResult
    {
        public readonly AnimValidationIssue[] Issues;
        public readonly bool HasErrors;
        public bool IsValid => !HasErrors;
        public AnimValidationResult(List<AnimValidationIssue> issues)
        {
            Issues = issues == null || issues.Count == 0 ? Array.Empty<AnimValidationIssue>() : issues.ToArray();
            for (int i = 0; i < Issues.Length; i++) if (Issues[i].Severity == AnimValidationSeverity.Error) { HasErrors = true; break; }
        }
    }

    /// <summary>扁平 AnimLibraryBlob 静态校验器（导入门禁 / CI / 纯 .NET 共用）。</summary>
    public static class AnimLibraryValidator
    {
        public static AnimValidationResult Validate(AnimLibraryBlob lib, AnimValidationOptions opt = null)
        {
            var issues = new List<AnimValidationIssue>();
            if (lib == null) { Err(issues, "LIB_NULL", "$", "动画库不能为空。"); return new AnimValidationResult(issues); }
            if (lib.SchemaVersion != AnimLibraryBlob.CurrentSchemaVersion)
                Err(issues, "UNSUPPORTED_SCHEMA", "$.schemaVersion", $"仅支持 schemaVersion={AnimLibraryBlob.CurrentSchemaVersion}。");
            if (!lib.LibraryId.IsValid || !AnimStableId.IsValidCanonicalId(lib.LibraryId.Raw))
                Err(issues, "INVALID_LIBRARY_ID", "$.libraryId", $"无效 libraryId：{lib.LibraryId.Raw}");

            if (lib.Atlases == null || lib.Atlases.Length == 0) Err(issues, "ATLAS_MISSING", "$.atlas", "缺少图集配置。");
            else for (int a = 0; a < lib.Atlases.Length; a++) ValidateAtlas(in lib.Atlases[a], a == 0 ? "$.atlas" : $"$.additionalAtlases[{a - 1}]", issues);

            ValidateClips(lib, opt, issues);
            return new AnimValidationResult(issues);
        }

        private static void ValidateAtlas(in AnimAtlasBlob atlas, string p, List<AnimValidationIssue> issues)
        {
            if (float.IsNaN(atlas.PixelsPerUnit) || float.IsInfinity(atlas.PixelsPerUnit) || atlas.PixelsPerUnit <= 0f)
                Err(issues, "INVALID_PPU", p + ".pixelsPerUnit", "pixelsPerUnit 必须为有限正数。");
            if (atlas.CanvasWidth <= 0 || atlas.CanvasHeight <= 0) Err(issues, "INVALID_CANVAS", p + ".canvas", "画布宽高必须大于 0。");
            if (atlas.Columns <= 0 || atlas.Rows <= 0) Err(issues, "INVALID_GRID", p + ".grid", "行列数必须大于 0。");
            if (atlas.FootRow < 0 || atlas.FootRow >= atlas.CanvasHeight) Err(issues, "INVALID_FOOT_ROW", p + ".footRow", "footRow 越界。");

            int expW = atlas.CanvasWidth * atlas.Columns, expH = atlas.CanvasHeight * atlas.Rows;
            if (atlas.SecondaryMaps == null) return;
            for (int i = 0; i < atlas.SecondaryMaps.Length; i++)
            {
                ref AnimSecondaryMapBlob m = ref atlas.SecondaryMaps[i];
                string mp = $"{p}.secondaryMaps[{i}]";
                if (string.IsNullOrWhiteSpace(m.AssetPath)) Err(issues, "SECONDARY_MAP_EMPTY_PATH", mp, "附加贴图路径不能为空。");
                if (m.Kind != AnimSecondaryMapKind.Palette
                    && ((m.ExpectedWidth > 0 && m.ExpectedWidth != expW) || (m.ExpectedHeight > 0 && m.ExpectedHeight != expH)))
                    Err(issues, "SECONDARY_MAP_SIZE_MISMATCH", mp, $"附加贴图尺寸 {m.ExpectedWidth}x{m.ExpectedHeight} 与主图集 {expW}x{expH} 不一致。");
            }
        }

        private static void ValidateClips(AnimLibraryBlob lib, AnimValidationOptions opt, List<AnimValidationIssue> issues)
        {
            if (lib.Clips == null || lib.Clips.Length == 0) { Err(issues, "CLIPS_EMPTY", "$.clips", "至少需要定义一个动作。"); return; }

            var seen = new Dictionary<uint, string>();
            for (int i = 0; i < lib.Clips.Length; i++)
            {
                ref AnimClipBlob c = ref lib.Clips[i];
                string cp = $"$.clips[{i}]";
                if (!c.ClipId.IsValid || !AnimStableId.IsValidCanonicalId(c.ClipId.Raw)) Err(issues, "INVALID_CLIP_ID", cp + ".clipId", $"无效 clipId：{c.ClipId.Raw}");
                else if (seen.TryGetValue(c.ClipId.Hash, out string prev))
                    Err(issues, string.Equals(prev, c.ClipId.Raw, StringComparison.Ordinal) ? "DUPLICATE_CLIP_ID" : "CLIP_HASH_COLLISION", cp + ".clipId", $"动作 ID 冲突：{c.ClipId.Raw}");
                else seen.Add(c.ClipId.Hash, c.ClipId.Raw);

                if (double.IsNaN(c.MetersPerCycle) || double.IsInfinity(c.MetersPerCycle) || c.MetersPerCycle < 0d)
                    Err(issues, "INVALID_STRIDE", cp + ".metersPerCycle", "metersPerCycle 必须为非负有限值。");
                if (opt != null && opt.RequireProductionReady && c.IsPlaceholder)
                    Err(issues, "PLACEHOLDER_IN_PRODUCTION", cp, $"正式发布门禁拒绝占位动作：{c.ClipId.Raw}");
                if (opt != null && opt.RequireOffensiveContactMarker && c.IsOffensive && !lib.ClipHasMarker(i, AnimKnownIds.MarkerContact))
                    Err(issues, "MISSING_OFFENSIVE_CONTACT", cp, $"进攻动作缺少 contact 标记：{c.ClipId.Raw}");

                ValidateTracks(lib, in c, cp, opt, issues);
                ValidateMarkersAndWindows(lib, in c, cp, issues);
            }

            lib.EnsureIndices();
            ValidateChains(lib, issues);

            if (opt?.RequiredClipIds != null)
                for (int i = 0; i < opt.RequiredClipIds.Count; i++)
                    if (!lib.TryGetClipIndex(opt.RequiredClipIds[i], out _))
                        Err(issues, "MISSING_REQUIRED_CLIP", "$.clips", $"缺少必需动作：{opt.RequiredClipIds[i]}");
        }

        private static void ValidateTracks(AnimLibraryBlob lib, in AnimClipBlob clip, string cp, AnimValidationOptions opt, List<AnimValidationIssue> issues)
        {
            if (clip.TrackCount <= 0) { Err(issues, "TRACKS_EMPTY", cp + ".tracks", $"动作 {clip.ClipId.Raw} 缺少方向轨。"); return; }
            if (clip.DirectionMode == AnimDirectionMode.Single && clip.TrackCount != 1)
                Err(issues, "SINGLE_TRACK_COUNT", cp + ".tracks", $"Single 模式只能有 1 条轨道。");

            var seenDir = new HashSet<AnimDirection8>();
            int tEnd = Math.Min(lib.Tracks.Length, clip.TrackStart + clip.TrackCount);
            for (int t = Math.Max(0, clip.TrackStart); t < tEnd; t++)
            {
                ref AnimTrackBlob tr = ref lib.Tracks[t];
                string tp = $"{cp}.tracks[{t - clip.TrackStart}]";
                if (!Enum.IsDefined(typeof(AnimDirection8), tr.Direction)) { Err(issues, "INVALID_DIRECTION", tp, "方向枚举越界。"); continue; }
                if (!seenDir.Add(tr.Direction)) Err(issues, "DUPLICATE_DIRECTION", tp, $"重复方向轨：{tr.Direction}");
                if (clip.DirectionMode == AnimDirectionMode.Four
                    && tr.Direction != AnimDirection8.North && tr.Direction != AnimDirection8.East
                    && tr.Direction != AnimDirection8.South && tr.Direction != AnimDirection8.West)
                    Err(issues, "NON_CARDINAL_IN_FOUR_MODE", tp, $"Four 模式不允许斜向轨道：{tr.Direction}");
                if (tr.FrameCount <= 0) { Err(issues, "FRAMES_EMPTY", tp + ".frames", "帧序列为空。"); continue; }
                if (tr.FrameCount > AnimLibraryBlob.MaxGpuLutFramesPerTrack)
                {
                    var sev = opt != null && opt.RequireGpuLutCompatible ? AnimValidationSeverity.Error : AnimValidationSeverity.Warning;
                    issues.Add(new AnimValidationIssue(sev, "GPU_LUT_FRAME_LIMIT", tp + ".frames",
                        $"轨道帧数 {tr.FrameCount} 超过 GPU Frame-LUT 8 步二分上限 {AnimLibraryBlob.MaxGpuLutFramesPerTrack}。"));
                }

                bool hasAtlas = lib.TryGetAtlas(tr.AtlasIndex, out AnimAtlasBlob atlas);
                if (!hasAtlas) Err(issues, "ATLAS_INDEX_OUT_OF_RANGE", tp + ".atlasIndex", $"图集索引越界：{tr.AtlasIndex}");

                int fEnd = Math.Min(lib.Frames.Length, tr.FrameStart + tr.FrameCount);
                for (int f = Math.Max(0, tr.FrameStart); f < fEnd; f++)
                {
                    ref AnimFrameBlob fr = ref lib.Frames[f];
                    string fp = $"{tp}.frames[{f - tr.FrameStart}]";
                    if (fr.DurationMs <= 0) Err(issues, "NON_POSITIVE_DURATION", fp + ".durationMs", "帧时长必须 > 0 ms。");
                    if (fr.HasCustomRect)
                    {
                        if (fr.PixelX < 0 || fr.PixelY < 0 || fr.PixelW <= 0 || fr.PixelH <= 0)
                            Err(issues, "INVALID_CUSTOM_RECT", fp + ".rect", "紧密裁剪像素区域宽高必须 > 0 且起点非负。");
                    }
                    else if (fr.CellCol < 0 || fr.CellRow < 0) Err(issues, "NEGATIVE_CELL", fp, "格子坐标不能为负。");
                    else if (hasAtlas && atlas.Columns > 0 && atlas.Rows > 0 && (fr.CellCol >= atlas.Columns || fr.CellRow >= atlas.Rows))
                        Err(issues, "CELL_OUT_OF_BOUNDS", fp, $"坐标 ({fr.CellCol},{fr.CellRow}) 超出网格 {atlas.Columns}x{atlas.Rows}。");
                    if (float.IsNaN(fr.RootDeltaX) || float.IsInfinity(fr.RootDeltaX) || float.IsNaN(fr.RootDeltaY) || float.IsInfinity(fr.RootDeltaY))
                        Err(issues, "INVALID_ROOT_DELTA", fp, "根运动增量必须为有限值。");

                    int sEnd = Math.Min(lib.Sockets.Length, fr.SocketStart + fr.SocketCount);
                    for (int s = Math.Max(0, fr.SocketStart); s < sEnd; s++)
                    {
                        ref AnimSocketBlob sk = ref lib.Sockets[s];
                        if (!sk.SocketId.IsValid || !AnimStableId.IsValidCanonicalId(sk.SocketId.Raw))
                            Err(issues, "INVALID_SOCKET_ID", $"{fp}.sockets[{s - fr.SocketStart}]", $"无效挂点 ID：{sk.SocketId.Raw}");
                    }

                    int bEnd = Math.Min(lib.Boxes.Length, fr.BoxStart + fr.BoxCount);
                    for (int b = Math.Max(0, fr.BoxStart); b < bEnd; b++)
                    {
                        ref AnimBoxBlob bx = ref lib.Boxes[b];
                        string bp = $"{fp}.boxes[{b - fr.BoxStart}]";
                        if (!bx.BoxId.IsValid || !AnimStableId.IsValidCanonicalId(bx.BoxId.Raw))
                            Err(issues, "INVALID_BOX_ID", bp, $"无效判定盒 ID：{bx.BoxId.Raw}");
                        if (float.IsNaN(bx.X) || float.IsInfinity(bx.X) || float.IsNaN(bx.Y) || float.IsInfinity(bx.Y)
                            || float.IsNaN(bx.Width) || float.IsInfinity(bx.Width) || float.IsNaN(bx.Height) || float.IsInfinity(bx.Height)
                            || bx.Width <= 0f || bx.Height <= 0f)
                            Err(issues, "INVALID_BOX_BOUNDS", bp, $"判定盒坐标非有限值或宽高非正：({bx.X},{bx.Y},{bx.Width},{bx.Height})。");
                    }
                }
            }
        }

        private static void ValidateMarkersAndWindows(AnimLibraryBlob lib, in AnimClipBlob clip, string cp, List<AnimValidationIssue> issues)
        {
            double dur = clip.MinTrackDurationSeconds;
            int mEnd = Math.Min(lib.Markers.Length, clip.MarkerStart + clip.MarkerCount);
            for (int i = Math.Max(0, clip.MarkerStart); i < mEnd; i++)
            {
                ref AnimMarkerBlob m = ref lib.Markers[i];
                string mp = $"{cp}.markers[{i - clip.MarkerStart}]";
                if (!m.MarkerId.IsValid || !AnimStableId.IsValidCanonicalId(m.MarkerId.Raw)) Err(issues, "INVALID_MARKER_ID", mp, $"无效标记 ID：{m.MarkerId.Raw}");
                if (double.IsNaN(m.TimeSeconds) || double.IsInfinity(m.TimeSeconds) || m.TimeSeconds < 0d || (dur > 0d && m.TimeSeconds > dur + 1e-6d))
                    Err(issues, "MARKER_OUT_OF_RANGE", mp, $"标记时间 {m.TimeSeconds:F4}s 超出 [0, {dur:F4}]。");
            }
            int wEnd = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < wEnd; i++)
            {
                ref AnimWindowBlob w = ref lib.Windows[i];
                string wp = $"{cp}.windows[{i - clip.WindowStart}]";
                if (!w.WindowId.IsValid || !AnimStableId.IsValidCanonicalId(w.WindowId.Raw)) Err(issues, "INVALID_WINDOW_ID", wp, $"无效窗口 ID：{w.WindowId.Raw}");
                if (double.IsNaN(w.StartSeconds) || double.IsNaN(w.EndSeconds) || w.StartSeconds < 0d || w.EndSeconds < w.StartSeconds || (dur > 0d && w.EndSeconds > dur + 1e-6d))
                    Err(issues, "WINDOW_OUT_OF_RANGE", wp, $"窗口 [{w.StartSeconds:F4}, {w.EndSeconds:F4}] 非法或越界。");
            }

            int cEnd = Math.Min(lib.Curves.Length, clip.CurveStart + clip.CurveCount);
            for (int i = Math.Max(0, clip.CurveStart); i < cEnd; i++)
            {
                ref AnimCurveBlob cv = ref lib.Curves[i];
                string cvp = $"{cp}.curves[{i - clip.CurveStart}]";
                if (!cv.CurveId.IsValid || !AnimStableId.IsValidCanonicalId(cv.CurveId.Raw))
                    Err(issues, "INVALID_CURVE_ID", cvp, $"无效曲线 ID：{cv.CurveId.Raw}");
                if (cv.KeyCount <= 0)
                {
                    Err(issues, "CURVE_KEYS_EMPTY", cvp + ".keys", "曲线关键帧不能为空。");
                    continue;
                }
                int kEnd = Math.Min(lib.CurveKeys.Length, cv.KeyStart + cv.KeyCount);
                float prevT = float.NegativeInfinity;
                for (int k = Math.Max(0, cv.KeyStart); k < kEnd; k++)
                {
                    ref AnimCurveKeyBlob key = ref lib.CurveKeys[k];
                    string kp = $"{cvp}.keys[{k - cv.KeyStart}]";
                    if (float.IsNaN(key.TimeSeconds) || float.IsInfinity(key.TimeSeconds) || key.TimeSeconds < 0f
                        || float.IsNaN(key.Value) || float.IsInfinity(key.Value))
                        Err(issues, "INVALID_CURVE_KEY", kp, $"曲线关键帧非有限值或时间为负：t={key.TimeSeconds}, v={key.Value}。");
                    else if (key.TimeSeconds < prevT)
                        Err(issues, "CURVE_KEYS_UNSORTED", kp, $"曲线关键帧时间未按升序排列：{key.TimeSeconds} < {prevT}。");
                    else
                        prevT = key.TimeSeconds;
                }
            }
        }

        private static void ValidateChains(AnimLibraryBlob lib, List<AnimValidationIssue> issues)
        {
            for (int i = 0; i < lib.Clips.Length; i++)
            {
                ref AnimClipBlob c = ref lib.Clips[i];
                string cp = $"$.clips[{i}]";
                CheckRef(lib, i, c.EnterClipId, c.EnterClipIndex, cp + ".enterClipId", "ENTER", issues);
                CheckRef(lib, i, c.ExitClipId, c.ExitClipIndex, cp + ".exitClipId", "EXIT", issues);
            }
        }

        private static void CheckRef(AnimLibraryBlob lib, int selfIdx, AnimStableId targetId, int targetIdx, string path, string tag, List<AnimValidationIssue> issues)
        {
            if (!targetId.IsValid) return;
            if (targetIdx < 0) { Err(issues, $"MISSING_{tag}_CLIP", path, $"引用的 {tag} 动作不存在：{targetId.Raw}"); return; }
            if (targetIdx == selfIdx) { Err(issues, "TRANSITION_SELF_CYCLE", path, "不允许自循环。"); return; }
            ref AnimClipBlob t = ref lib.Clips[targetIdx];
            if (t.LoopMode == AnimLoopMode.Loop) Err(issues, $"{tag}_CLIP_MUST_NOT_LOOP", path, $"{tag} 过渡动作不得为 Loop。");
            if (t.EnterClipId.IsValid || t.ExitClipId.IsValid) Err(issues, "TRANSITION_CHAIN_DEPTH", path, $"{tag} 动作禁止嵌套过渡。");
        }

        private static void Err(List<AnimValidationIssue> list, string code, string path, string msg)
            => list.Add(new AnimValidationIssue(AnimValidationSeverity.Error, code, path, msg));
    }
}
