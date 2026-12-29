using System;
using System.Collections.Generic;

namespace ZeroEngine.Animation.Core
{
    public enum AnimValidationSeverity : byte
    {
        Warning = 0,
        Error = 1
    }

    public readonly struct AnimValidationIssue
    {
        public AnimValidationSeverity Severity { get; }
        public string Code { get; }
        public string Path { get; }
        public string Message { get; }

        public AnimValidationIssue(AnimValidationSeverity severity, string code, string path, string message)
        {
            Severity = severity;
            Code = code ?? string.Empty;
            Path = path ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public override string ToString() => $"[{Severity}:{Code}] {Path}: {Message}";
    }

    public sealed class AnimValidationOptions
    {
        public bool RequireProductionReady { get; set; }
        public bool RequireOffensiveContactMarker { get; set; }
        public IReadOnlyList<AnimStableId> RequiredClipIds { get; set; }
    }

    public sealed class AnimValidationResult
    {
        public IReadOnlyList<AnimValidationIssue> Issues => _issues;
        public bool HasErrors { get; }
        public bool IsValid => !HasErrors;

        private readonly AnimValidationIssue[] _issues;

        public AnimValidationResult(List<AnimValidationIssue> issues)
        {
            _issues = issues == null || issues.Count == 0
                ? Array.Empty<AnimValidationIssue>()
                : issues.ToArray();

            bool hasErrors = false;
            for (int i = 0; i < _issues.Length; i++)
            {
                if (_issues[i].Severity == AnimValidationSeverity.Error)
                {
                    hasErrors = true;
                    break;
                }
            }

            HasErrors = hasErrors;
        }
    }

    /// <summary>纯 C# 静态动画库校验器（可用于导入门禁、CI 检查与纯 .NET 单测）。</summary>
    public static class AnimLibraryValidator
    {
        public static AnimValidationResult Validate(AnimLibraryDef library, AnimValidationOptions options = null)
        {
            var issues = new List<AnimValidationIssue>();
            if (library == null)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "LIB_NULL", "$", "动画库不能为空。"));
                return new AnimValidationResult(issues);
            }

            if (library.SchemaVersion != AnimLibraryDef.CurrentSchemaVersion)
            {
                issues.Add(new AnimValidationIssue(
                    AnimValidationSeverity.Error,
                    "UNSUPPORTED_SCHEMA",
                    "$.schemaVersion",
                    $"仅支持 schemaVersion={AnimLibraryDef.CurrentSchemaVersion}，当前为 {library.SchemaVersion}。"));
            }

            if (!library.LibraryId.IsValid || !AnimStableId.IsValidCanonicalId(library.LibraryId.Raw))
            {
                issues.Add(new AnimValidationIssue(
                    AnimValidationSeverity.Error,
                    "INVALID_LIBRARY_ID",
                    "$.libraryId",
                    $"libraryId 必须是规范小写语义 ID：{library.LibraryId.Raw}"));
            }

            ValidateAtlas(library.Atlas, issues);
            ValidateClips(library, options, issues);

            return new AnimValidationResult(issues);
        }

        private static void ValidateAtlas(AnimAtlasSpec atlas, List<AnimValidationIssue> issues)
        {
            if (atlas == null)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "ATLAS_MISSING", "$.atlas", "缺少图集基线配置 atlas。"));
                return;
            }

            if (!IsFinite(atlas.PixelsPerUnit) || atlas.PixelsPerUnit <= 0f)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_PPU", "$.atlas.pixelsPerUnit", "pixelsPerUnit 必须为有限正数。"));
            }

            if (atlas.CanvasWidth <= 0 || atlas.CanvasHeight <= 0)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_CANVAS", "$.atlas.canvas", "canvasWidth 与 canvasHeight 必须大于 0。"));
            }

            if (atlas.Columns <= 0 || atlas.Rows <= 0)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_GRID", "$.atlas.grid", "columns 与 rows 必须大于 0。"));
            }

            if (atlas.FootRow < 0 || atlas.FootRow >= atlas.CanvasHeight)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_FOOT_ROW", "$.atlas.footRow", "footRow 超出画布高度范围。"));
            }

            int expectedAtlasW = atlas.CanvasWidth * atlas.Columns;
            int expectedAtlasH = atlas.CanvasHeight * atlas.Rows;
            for (int i = 0; i < atlas.SecondaryMaps.Count; i++)
            {
                AnimSecondaryMapSpec map = atlas.SecondaryMaps[i];
                string path = $"$.atlas.secondaryMaps[{i}]";
                if (string.IsNullOrWhiteSpace(map.AssetPath))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "SECONDARY_MAP_EMPTY_PATH", path, "附加贴图路径不能为空。"));
                }

                if (map.Kind != AnimSecondaryMapKind.Palette
                    && ((map.ExpectedWidth > 0 && map.ExpectedWidth != expectedAtlasW)
                        || (map.ExpectedHeight > 0 && map.ExpectedHeight != expectedAtlasH)))
                {
                    issues.Add(new AnimValidationIssue(
                        AnimValidationSeverity.Error,
                        "SECONDARY_MAP_SIZE_MISMATCH",
                        path,
                        $"附加贴图预期尺寸 {map.ExpectedWidth}x{map.ExpectedHeight} 与主图集 {expectedAtlasW}x{expectedAtlasH} 不一致。"));
                }
            }
        }

        private static void ValidateClips(AnimLibraryDef library, AnimValidationOptions options, List<AnimValidationIssue> issues)
        {
            if (library.Clips.Count == 0)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "CLIPS_EMPTY", "$.clips", "动画库至少需要定义一个动作。"));
                return;
            }

            var seenIds = new Dictionary<uint, string>();
            for (int i = 0; i < library.Clips.Count; i++)
            {
                AnimClipDef clip = library.Clips[i];
                string path = $"$.clips[{i}]";
                if (clip == null)
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "CLIP_NULL", path, "动作定义不能为空。"));
                    continue;
                }

                if (!clip.ClipId.IsValid || !AnimStableId.IsValidCanonicalId(clip.ClipId.Raw))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_CLIP_ID", path + ".clipId", $"无效的语义动作 ID：{clip.ClipId.Raw}"));
                }
                else if (seenIds.TryGetValue(clip.ClipId.Hash, out string existingRaw))
                {
                    string code = string.Equals(existingRaw, clip.ClipId.Raw, StringComparison.Ordinal)
                        ? "DUPLICATE_CLIP_ID"
                        : "CLIP_HASH_COLLISION";
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, code, path + ".clipId", $"动作 ID 冲突：{clip.ClipId.Raw} 与 {existingRaw}。"));
                }
                else
                {
                    seenIds.Add(clip.ClipId.Hash, clip.ClipId.Raw);
                }

                if (!IsFinite(clip.MetersPerCycle) || clip.MetersPerCycle < 0d)
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_STRIDE", path + ".metersPerCycle", "metersPerCycle 必须为非负有限值。"));
                }

                if (options != null && options.RequireProductionReady && clip.IsPlaceholder)
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "PLACEHOLDER_IN_PRODUCTION", path, $"正式发布门禁拒绝占位动作：{clip.ClipId.Raw}。"));
                }

                if (options != null && options.RequireOffensiveContactMarker && clip.IsOffensive && !clip.HasMarker(AnimKnownIds.MarkerContact))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "MISSING_OFFENSIVE_CONTACT", path, $"进攻动作缺少 contact 命中帧标记：{clip.ClipId.Raw}。"));
                }

                ValidateTracks(library.Atlas, clip, path, issues);
                ValidateMarkersAndWindows(clip, path, issues);
            }

            ValidateEnterExitChains(library, issues);

            if (options?.RequiredClipIds != null)
            {
                for (int i = 0; i < options.RequiredClipIds.Count; i++)
                {
                    AnimStableId req = options.RequiredClipIds[i];
                    if (!library.TryGetClip(req, out _))
                    {
                        issues.Add(new AnimValidationIssue(
                            AnimValidationSeverity.Error,
                            "MISSING_REQUIRED_CLIP",
                            "$.clips",
                            $"缺少必需语义动作：{req}。"));
                    }
                }
            }
        }

        private static void ValidateTracks(AnimAtlasSpec atlas, AnimClipDef clip, string clipPath, List<AnimValidationIssue> issues)
        {
            if (clip.Tracks.Count == 0)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "TRACKS_EMPTY", clipPath + ".tracks", $"动作 {clip.ClipId.Raw} 至少需要一条方向轨。"));
                return;
            }

            if (clip.DirectionMode == AnimDirectionMode.Single && clip.Tracks.Count != 1)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "SINGLE_TRACK_COUNT", clipPath + ".tracks", $"Single 方向模式只能有 1 条轨道，当前为 {clip.Tracks.Count}。"));
            }

            var seenDirections = new HashSet<AnimDirection8>();
            for (int t = 0; t < clip.Tracks.Count; t++)
            {
                AnimDirectionTrackDef track = clip.Tracks[t];
                string trackPath = $"{clipPath}.tracks[{t}]";
                if (track == null)
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "TRACK_NULL", trackPath, "方向轨不能为空。"));
                    continue;
                }

                if (!Enum.IsDefined(typeof(AnimDirection8), track.Direction))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_DIRECTION", trackPath, $"方向枚举值越界：{track.Direction}。"));
                    continue;
                }

                if (!seenDirections.Add(track.Direction))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "DUPLICATE_DIRECTION", trackPath, $"动作 {clip.ClipId.Raw} 存在重复方向轨：{track.Direction}。"));
                }

                if (clip.DirectionMode == AnimDirectionMode.Four
                    && track.Direction != AnimDirection8.North
                    && track.Direction != AnimDirection8.East
                    && track.Direction != AnimDirection8.South
                    && track.Direction != AnimDirection8.West)
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "NON_CARDINAL_IN_FOUR_MODE", trackPath, $"Four 方向模式不允许斜向轨道：{track.Direction}。"));
                }

                if (track.Frames.Count == 0)
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "FRAMES_EMPTY", trackPath + ".frames", $"方向轨 {track.Direction} 帧序列为空。"));
                    continue;
                }

                for (int f = 0; f < track.Frames.Count; f++)
                {
                    AnimFrameDef frame = track.Frames[f];
                    string framePath = $"{trackPath}.frames[{f}]";
                    if (frame == null)
                    {
                        issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "FRAME_NULL", framePath, "帧定义不能为空。"));
                        continue;
                    }

                    if (frame.DurationMs <= 0)
                    {
                        issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "NON_POSITIVE_DURATION", framePath + ".durationMs", $"帧时长必须大于 0 ms，当前为 {frame.DurationMs}。"));
                    }

                    if (frame.CellCol < 0 || frame.CellRow < 0)
                    {
                        issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "NEGATIVE_CELL", framePath, "图集格子坐标不能为负数。"));
                    }
                    else if (atlas != null && atlas.Columns > 0 && atlas.Rows > 0
                        && (frame.CellCol >= atlas.Columns || frame.CellRow >= atlas.Rows))
                    {
                        issues.Add(new AnimValidationIssue(
                            AnimValidationSeverity.Error,
                            "CELL_OUT_OF_BOUNDS",
                            framePath,
                            $"图集坐标 ({frame.CellCol},{frame.CellRow}) 超出网格范围 {atlas.Columns}x{atlas.Rows}。"));
                    }

                    if (!IsFinite(frame.RootDeltaX) || !IsFinite(frame.RootDeltaY))
                    {
                        issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_ROOT_DELTA", framePath, "2D 根运动增量必须为有限值。"));
                    }

                    for (int s = 0; s < frame.Sockets.Count; s++)
                    {
                        AnimSocketDef socket = frame.Sockets[s];
                        string socketPath = $"{framePath}.sockets[{s}]";
                        if (!socket.SocketId.IsValid || !AnimStableId.IsValidCanonicalId(socket.SocketId.Raw))
                        {
                            issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_SOCKET_ID", socketPath, $"无效挂点 ID：{socket.SocketId.Raw}"));
                        }

                        if (!IsFinite(socket.X) || !IsFinite(socket.Y) || !IsFinite(socket.RotationDeg))
                        {
                            issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_SOCKET_VALUE", socketPath, "挂点坐标和角度必须为有限值。"));
                        }
                    }
                }
            }
        }

        private static void ValidateMarkersAndWindows(AnimClipDef clip, string clipPath, List<AnimValidationIssue> issues)
        {
            double maxDuration = clip.MinTrackDurationSeconds > 0d ? clip.MinTrackDurationSeconds : clip.PrimaryDurationSeconds;
            for (int i = 0; i < clip.Markers.Count; i++)
            {
                AnimMarkerDef marker = clip.Markers[i];
                string path = $"{clipPath}.markers[{i}]";
                if (!marker.MarkerId.IsValid || !AnimStableId.IsValidCanonicalId(marker.MarkerId.Raw))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_MARKER_ID", path, $"无效事件标记 ID：{marker.MarkerId.Raw}"));
                }

                if (!IsFinite(marker.TimeSeconds) || marker.TimeSeconds < 0d || (maxDuration > 0d && marker.TimeSeconds > maxDuration))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "MARKER_OUT_OF_RANGE", path, $"事件时间戳 {marker.TimeSeconds:F4}s 超出最短方向轨总时长 {maxDuration:F4}s。"));
                }
            }

            for (int i = 0; i < clip.Windows.Count; i++)
            {
                AnimWindowDef window = clip.Windows[i];
                string path = $"{clipPath}.windows[{i}]";
                if (!window.WindowId.IsValid || !AnimStableId.IsValidCanonicalId(window.WindowId.Raw))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "INVALID_WINDOW_ID", path, $"无效判定窗口 ID：{window.WindowId.Raw}"));
                }

                if (!IsFinite(window.StartSeconds) || !IsFinite(window.EndSeconds)
                    || window.StartSeconds < 0d
                    || window.EndSeconds <= window.StartSeconds
                    || (maxDuration > 0d && window.EndSeconds > maxDuration))
                {
                    issues.Add(new AnimValidationIssue(
                        AnimValidationSeverity.Error,
                        "WINDOW_OUT_OF_RANGE",
                        path,
                        $"判定窗口 [{window.StartSeconds:F4}, {window.EndSeconds:F4}] 非法或超出最短方向轨总时长 {maxDuration:F4}s。"));
                }
            }
        }

        private static void ValidateEnterExitChains(AnimLibraryDef library, List<AnimValidationIssue> issues)
        {
            for (int i = 0; i < library.Clips.Count; i++)
            {
                AnimClipDef clip = library.Clips[i];
                if (clip == null)
                {
                    continue;
                }

                string path = $"$.clips[{i}]";
                CheckChainTarget(library, clip, clip.EnterClipId, path + ".enterClipId", isEnter: true, issues);
                CheckChainTarget(library, clip, clip.ExitClipId, path + ".exitClipId", isEnter: false, issues);
            }
        }

        private static void CheckChainTarget(
            AnimLibraryDef library,
            AnimClipDef origin,
            AnimStableId targetId,
            string path,
            bool isEnter,
            List<AnimValidationIssue> issues)
        {
            if (!targetId.IsValid)
            {
                return;
            }

            if (targetId == origin.ClipId)
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "TRANSITION_SELF_CYCLE", path, $"动作 {origin.ClipId.Raw} 不能指向自身。"));
                return;
            }

            if (!library.TryGetClip(targetId, out AnimClipDef target))
            {
                issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "TRANSITION_TARGET_MISSING", path, $"过渡目标动作不存在：{targetId.Raw}。"));
                return;
            }

            // 检测过渡链是否成环（最大遍历深度不超过动作总数）。
            var visited = new HashSet<AnimStableId> { origin.ClipId };
            AnimClipDef cursor = target;
            while (cursor != null)
            {
                if (!visited.Add(cursor.ClipId))
                {
                    issues.Add(new AnimValidationIssue(AnimValidationSeverity.Error, "TRANSITION_CYCLE", path, $"动作 {origin.ClipId.Raw} 的过渡链存在环路。"));
                    return;
                }

                AnimStableId nextId = isEnter ? cursor.EnterClipId : cursor.ExitClipId;
                if (!nextId.IsValid || !library.TryGetClip(nextId, out cursor))
                {
                    break;
                }
            }
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }
}
