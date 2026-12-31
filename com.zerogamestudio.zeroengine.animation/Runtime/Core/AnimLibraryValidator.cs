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
            if (lib.SchemaVersion != AnimLibraryBlob.CurrentSchemaVersion) Err(issues, "UNSUPPORTED_SCHEMA", "$.schemaVersion", $"仅支持 schemaVersion={AnimLibraryBlob.CurrentSchemaVersion}。");
            if (!ValidId(lib.LibraryId)) Err(issues, "INVALID_LIBRARY_ID", "$.libraryId", $"无效 libraryId：{lib.LibraryId.Raw}");

            if (lib.AtlasCount == 0) Err(issues, "ATLAS_MISSING", "$.atlas", "缺少图集配置。");
            else for (int a = 0; a < lib.AtlasCount; a++) ValidateAtlas(in lib.Atlases[a], a == 0 ? "$.atlas" : $"$.additionalAtlases[{a - 1}]", issues);

            ValidateClips(lib, opt, issues);
            return new AnimValidationResult(issues);
        }

        private static void ValidateAtlas(in AnimAtlasBlob atlas, string p, List<AnimValidationIssue> issues)
        {
            if (!Finite(atlas.PixelsPerUnit) || atlas.PixelsPerUnit <= 0f) Err(issues, "INVALID_PPU", p + ".pixelsPerUnit", "pixelsPerUnit 必须为有限正数。");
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
                if (m.Kind != AnimSecondaryMapKind.Palette && ((m.ExpectedWidth > 0 && m.ExpectedWidth != expW) || (m.ExpectedHeight > 0 && m.ExpectedHeight != expH)))
                    Err(issues, "SECONDARY_MAP_SIZE_MISMATCH", mp, $"附加贴图尺寸 {m.ExpectedWidth}x{m.ExpectedHeight} 与主图集 {expW}x{expH} 不一致。");
            }
        }

        private static void ValidateClips(AnimLibraryBlob lib, AnimValidationOptions opt, List<AnimValidationIssue> issues)
        {
            if (lib.ClipCount == 0) { Err(issues, "CLIPS_EMPTY", "$.clips", "至少需要定义一个动作。"); return; }
            var seen = new Dictionary<uint, string>();
            for (int i = 0; i < lib.ClipCount; i++)
            {
                ref AnimClipBlob c = ref lib.Clips[i];
                string cp = $"$.clips[{i}]";
                if (!ValidId(c.ClipId)) Err(issues, "INVALID_CLIP_ID", cp + ".clipId", $"无效 clipId：{c.ClipId.Raw}");
                else if (seen.TryGetValue(c.ClipId.Hash, out string prev))
                    Err(issues, string.Equals(prev, c.ClipId.Raw, StringComparison.Ordinal) ? "DUPLICATE_CLIP_ID" : "CLIP_HASH_COLLISION", cp + ".clipId", $"动作 ID 冲突：{c.ClipId.Raw}");
                else seen.Add(c.ClipId.Hash, c.ClipId.Raw);

                if (!Finite(c.MetersPerCycle) || c.MetersPerCycle < 0d) Err(issues, "INVALID_STRIDE", cp + ".metersPerCycle", "metersPerCycle 必须为非负有限值。");
                if (opt?.RequireProductionReady == true && c.IsPlaceholder) Err(issues, "PLACEHOLDER_IN_PRODUCTION", cp, $"正式发布门禁拒绝占位动作：{c.ClipId.Raw}");
                if (opt?.RequireOffensiveContactMarker == true && c.IsOffensive && !lib.ClipHasMarker(i, AnimKnownIds.MarkerContact))
                    Err(issues, "MISSING_OFFENSIVE_CONTACT", cp, $"进攻动作缺少 contact 标记：{c.ClipId.Raw}");

                ValidateTracks(lib, in c, cp, opt, issues);
                ValidateMetadata(lib, in c, cp, issues);
            }

            lib.EnsureIndices();
            for (int i = 0; i < lib.ClipCount; i++)
            {
                ref AnimClipBlob c = ref lib.Clips[i];
                CheckRef(lib, i, c.EnterClipId, c.EnterClipIndex, $"$.clips[{i}].enterClipId", "ENTER", issues);
                CheckRef(lib, i, c.ExitClipId, c.ExitClipIndex, $"$.clips[{i}].exitClipId", "EXIT", issues);
            }
            if (opt?.RequiredClipIds != null)
                for (int i = 0; i < opt.RequiredClipIds.Count; i++)
                    if (!lib.TryGetClipIndex(opt.RequiredClipIds[i], out _))
                        Err(issues, "MISSING_REQUIRED_CLIP", "$.clips", $"缺少必需动作：{opt.RequiredClipIds[i]}");
        }

        private static void ValidateTracks(AnimLibraryBlob lib, in AnimClipBlob clip, string cp, AnimValidationOptions opt, List<AnimValidationIssue> issues)
        {
            if (clip.TrackCount <= 0) { Err(issues, "TRACKS_EMPTY", cp + ".tracks", $"动作 {clip.ClipId.Raw} 缺少方向轨。"); return; }
            if (clip.DirectionMode == AnimDirectionMode.Single && clip.TrackCount != 1) Err(issues, "SINGLE_TRACK_COUNT", cp + ".tracks", "Single 模式只能有 1 条轨道。");

            var seenDir = new HashSet<AnimDirection8>();
            int tEnd = Math.Min(lib.Tracks.Length, clip.TrackStart + clip.TrackCount);
            for (int t = Math.Max(0, clip.TrackStart); t < tEnd; t++)
            {
                ref AnimTrackBlob tr = ref lib.Tracks[t];
                string tp = $"{cp}.tracks[{t - clip.TrackStart}]";
                if ((uint)tr.Direction > (uint)AnimDirection8.NorthWest) { Err(issues, "INVALID_DIRECTION", tp, "方向枚举越界。"); continue; }
                if (!seenDir.Add(tr.Direction)) Err(issues, "DUPLICATE_DIRECTION", tp, $"重复方向轨：{tr.Direction}");
                if (!Finite(tr.MetersPerCycle) || tr.MetersPerCycle < 0d) Err(issues, "INVALID_TRACK_STRIDE", tp + ".metersPerCycle", "轨道 metersPerCycle 必须为非负有限值。");
                if (clip.DirectionMode == AnimDirectionMode.Four && tr.Direction is not (AnimDirection8.North or AnimDirection8.East or AnimDirection8.South or AnimDirection8.West))
                    Err(issues, "NON_CARDINAL_IN_FOUR_MODE", tp, $"Four 模式不允许斜向轨道：{tr.Direction}");
                if (tr.FrameCount <= 0) { Err(issues, "FRAMES_EMPTY", tp + ".frames", "帧序列为空。"); continue; }
                if (tr.FrameCount > AnimLibraryBlob.MaxGpuLutFramesPerTrack)
                    issues.Add(new AnimValidationIssue(opt?.RequireGpuLutCompatible == true ? AnimValidationSeverity.Error : AnimValidationSeverity.Warning, "GPU_LUT_FRAME_LIMIT", tp + ".frames", $"轨道帧数 {tr.FrameCount} 超过 GPU Frame-LUT 上限 {AnimLibraryBlob.MaxGpuLutFramesPerTrack}。"));

                bool hasAtlas = lib.TryGetAtlas(tr.AtlasIndex, out AnimAtlasBlob atlas);
                if (!hasAtlas) Err(issues, "ATLAS_INDEX_OUT_OF_RANGE", tp + ".atlasIndex", $"图集索引越界：{tr.AtlasIndex}");
                ValidateTrackFrames(lib, in tr, tp, hasAtlas, in atlas, opt, issues);
            }

            if (opt?.RequireProductionReady == true)
                ValidateRequiredDirections(clip.DirectionMode, seenDir, cp + ".tracks", issues);
        }

        private static void ValidateTrackFrames(AnimLibraryBlob lib, in AnimTrackBlob tr, string tp, bool hasAtlas, in AnimAtlasBlob atlas, AnimValidationOptions opt, List<AnimValidationIssue> issues)
        {
            int fEnd = Math.Min(lib.Frames.Length, tr.FrameStart + tr.FrameCount);
            for (int f = Math.Max(0, tr.FrameStart); f < fEnd; f++)
            {
                ref AnimFrameBlob fr = ref lib.Frames[f];
                string fp = $"{tp}.frames[{f - tr.FrameStart}]";
                if (fr.DurationMs <= 0) Err(issues, "NON_POSITIVE_DURATION", fp + ".durationMs", "帧时长必须 > 0 ms。");
                ValidateFrameGeometry(in fr, fp, hasAtlas, in atlas, opt, issues);
                if (!Finite(fr.RootDeltaX) || !Finite(fr.RootDeltaY)) Err(issues, "INVALID_ROOT_DELTA", fp, "根运动增量必须为有限值。");
                ValidateFrameAttachments(lib, in fr, fp, issues);
            }
        }

        private static void ValidateFrameGeometry(in AnimFrameBlob fr, string fp, bool hasAtlas, in AnimAtlasBlob atlas, AnimValidationOptions opt, List<AnimValidationIssue> issues)
        {
            if (fr.HasCustomRect)
            {
                if (fr.PixelX < 0 || fr.PixelY < 0 || fr.PixelW <= 0 || fr.PixelH <= 0)
                    Err(issues, "INVALID_CUSTOM_RECT", fp + ".rect", "紧密裁剪像素区域非法。");
                else if (HasValidAtlasDimensions(hasAtlas, in atlas)
                    && (fr.PixelX + fr.PixelW > atlas.CanvasWidth * atlas.Columns || fr.PixelY + fr.PixelH > atlas.CanvasHeight * atlas.Rows))
                    Err(issues, "CUSTOM_RECT_OUT_OF_BOUNDS", fp + ".rect", "紧密裁剪像素区域超出图集尺寸。");
                if (opt?.RequireGpuLutCompatible == true)
                    Err(issues, "GPU_LUT_CUSTOM_RECT_UNSUPPORTED", fp + ".rect", "GPU Frame-LUT 模式不支持自定义裁剪 rect。");
                return;
            }
            if (fr.CellCol < 0 || fr.CellRow < 0) Err(issues, "NEGATIVE_CELL", fp, "格子坐标不能为负。");
            else if (hasAtlas && atlas.Columns > 0 && atlas.Rows > 0 && (fr.CellCol >= atlas.Columns || fr.CellRow >= atlas.Rows))
                Err(issues, "CELL_OUT_OF_BOUNDS", fp, $"坐标 ({fr.CellCol},{fr.CellRow}) 超出网格 {atlas.Columns}x{atlas.Rows}。");
        }

        private static bool HasValidAtlasDimensions(bool hasAtlas, in AnimAtlasBlob atlas)
            => hasAtlas && atlas.CanvasWidth > 0 && atlas.CanvasHeight > 0 && atlas.Columns > 0 && atlas.Rows > 0;

        private static void ValidateFrameAttachments(AnimLibraryBlob lib, in AnimFrameBlob fr, string fp, List<AnimValidationIssue> issues)
        {
            int sEnd = Math.Min(lib.Sockets.Length, fr.SocketStart + fr.SocketCount);
            for (int s = Math.Max(0, fr.SocketStart); s < sEnd; s++)
            {
                ref AnimSocketBlob sk = ref lib.Sockets[s];
                string sp = $"{fp}.sockets[{s - fr.SocketStart}]";
                if (!ValidId(sk.SocketId)) Err(issues, "INVALID_SOCKET_ID", sp, $"无效挂点 ID：{sk.SocketId.Raw}");
                if (!Finite(sk.X) || !Finite(sk.Y) || !Finite(sk.RotationDeg)) Err(issues, "INVALID_SOCKET", sp, "挂点坐标与角度必须为有限值。");
            }
            int bEnd = Math.Min(lib.Boxes.Length, fr.BoxStart + fr.BoxCount);
            for (int b = Math.Max(0, fr.BoxStart); b < bEnd; b++)
            {
                ref AnimBoxBlob bx = ref lib.Boxes[b];
                string bp = $"{fp}.boxes[{b - fr.BoxStart}]";
                if (!ValidId(bx.BoxId)) Err(issues, "INVALID_BOX_ID", bp, $"无效判定盒 ID：{bx.BoxId.Raw}");
                if (!Finite(bx.X) || !Finite(bx.Y) || !Finite(bx.Width) || !Finite(bx.Height) || bx.Width <= 0f || bx.Height <= 0f)
                    Err(issues, "INVALID_BOX_BOUNDS", bp, $"判定盒坐标非有限值或宽高非正：({bx.X},{bx.Y},{bx.Width},{bx.Height})。");
            }
        }

        private static void ValidateRequiredDirections(AnimDirectionMode mode, HashSet<AnimDirection8> seenDir, string path, List<AnimValidationIssue> issues)
        {
            if (mode == AnimDirectionMode.Four)
            {
                CheckDirection(seenDir, AnimDirection8.North, path, "Four", issues);
                CheckDirection(seenDir, AnimDirection8.East, path, "Four", issues);
                CheckDirection(seenDir, AnimDirection8.South, path, "Four", issues);
                CheckDirection(seenDir, AnimDirection8.West, path, "Four", issues);
            }
            else if (mode == AnimDirectionMode.Eight)
            {
                for (int d = 0; d < 8; d++) CheckDirection(seenDir, (AnimDirection8)d, path, "Eight", issues);
            }
        }

        private static void CheckDirection(HashSet<AnimDirection8> seenDir, AnimDirection8 dir, string path, string modeName, List<AnimValidationIssue> issues)
        {
            if (!seenDir.Contains(dir)) Err(issues, "MISSING_REQUIRED_DIRECTION", path, $"{modeName} 模式正式门禁缺少 {dir} 方向轨。");
        }

        private static void ValidateMetadata(AnimLibraryBlob lib, in AnimClipBlob clip, string cp, List<AnimValidationIssue> issues)
        {
            double dur = clip.MinTrackDurationSeconds;
            int mEnd = Math.Min(lib.Markers.Length, clip.MarkerStart + clip.MarkerCount);
            for (int i = Math.Max(0, clip.MarkerStart); i < mEnd; i++)
            {
                ref AnimMarkerBlob m = ref lib.Markers[i];
                string mp = $"{cp}.markers[{i - clip.MarkerStart}]";
                if (!ValidId(m.MarkerId)) Err(issues, "INVALID_MARKER_ID", mp, $"无效标记 ID：{m.MarkerId.Raw}");
                if (!Finite(m.TimeSeconds) || m.TimeSeconds < 0d || (dur > 0d && m.TimeSeconds > dur + 1e-6d))
                    Err(issues, "MARKER_OUT_OF_RANGE", mp, $"标记时间 {m.TimeSeconds:F4}s 超出 [0, {dur:F4}]。");
            }

            int wEnd = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < wEnd; i++)
            {
                ref AnimWindowBlob w = ref lib.Windows[i];
                string wp = $"{cp}.windows[{i - clip.WindowStart}]";
                if (!ValidId(w.WindowId)) Err(issues, "INVALID_WINDOW_ID", wp, $"无效窗口 ID：{w.WindowId.Raw}");
                if (!Finite(w.StartSeconds) || !Finite(w.EndSeconds) || w.StartSeconds < 0d || w.EndSeconds < w.StartSeconds || (dur > 0d && w.EndSeconds > dur + 1e-6d))
                    Err(issues, "WINDOW_OUT_OF_RANGE", wp, $"窗口 [{w.StartSeconds:F4}, {w.EndSeconds:F4}] 非法或越界。");
            }

            int cEnd = Math.Min(lib.Curves.Length, clip.CurveStart + clip.CurveCount);
            for (int i = Math.Max(0, clip.CurveStart); i < cEnd; i++)
            {
                ref AnimCurveBlob cv = ref lib.Curves[i];
                string cvp = $"{cp}.curves[{i - clip.CurveStart}]";
                if (!ValidId(cv.CurveId)) Err(issues, "INVALID_CURVE_ID", cvp, $"无效曲线 ID：{cv.CurveId.Raw}");
                if (cv.KeyCount <= 0) { Err(issues, "CURVE_KEYS_EMPTY", cvp + ".keys", "曲线关键帧不能为空。"); continue; }
                int kEnd = Math.Min(lib.CurveKeys.Length, cv.KeyStart + cv.KeyCount);
                float prevT = float.NegativeInfinity;
                for (int k = Math.Max(0, cv.KeyStart); k < kEnd; k++)
                {
                    ref AnimCurveKeyBlob key = ref lib.CurveKeys[k];
                    string kp = $"{cvp}.keys[{k - cv.KeyStart}]";
                    if (!Finite(key.TimeSeconds) || key.TimeSeconds < 0f || !Finite(key.Value)) Err(issues, "INVALID_CURVE_KEY", kp, $"曲线关键帧非法：t={key.TimeSeconds}, v={key.Value}。");
                    else if (key.TimeSeconds < prevT) Err(issues, "CURVE_KEYS_UNSORTED", kp, $"曲线关键帧未升序：{key.TimeSeconds} < {prevT}。");
                    else prevT = key.TimeSeconds;
                }
            }
        }

        private static void CheckRef(AnimLibraryBlob lib, int selfIdx, AnimStableId id, int idx, string path, string tag, List<AnimValidationIssue> issues)
        {
            if (!id.IsValid) return;
            if (idx < 0) { Err(issues, $"MISSING_{tag}_CLIP", path, $"引用的 {tag} 动作不存在：{id.Raw}"); return; }
            if (idx == selfIdx) { Err(issues, "TRANSITION_SELF_CYCLE", path, "不允许自循环。"); return; }
            ref AnimClipBlob t = ref lib.Clips[idx];
            if (t.LoopMode == AnimLoopMode.Loop) Err(issues, $"{tag}_CLIP_MUST_NOT_LOOP", path, $"{tag} 过渡动作不得为 Loop。");
            if (t.EnterClipId.IsValid || t.ExitClipId.IsValid) Err(issues, "TRANSITION_CHAIN_DEPTH", path, $"{tag} 动作禁止嵌套过渡。");
        }

        private static bool ValidId(AnimStableId id) => id.IsValid && AnimStableId.IsValidCanonicalId(id.Raw);
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private static void Err(List<AnimValidationIssue> list, string code, string path, string msg) => list.Add(new AnimValidationIssue(AnimValidationSeverity.Error, code, path, msg));
    }
}
