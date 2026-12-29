using System;
using System.Collections.Generic;

namespace ZeroEngine.Animation.Core
{
    /// <summary>单帧不可变定义。</summary>
    public sealed class AnimFrameDef
    {
        public static readonly AnimSocketDef[] EmptySockets = Array.Empty<AnimSocketDef>();

        public int FrameIndex { get; }
        public int CellCol { get; }
        public int CellRow { get; }
        public int DurationMs { get; }
        public double DurationSeconds => DurationMs / 1000d;
        public float RootDeltaX { get; }
        public float RootDeltaY { get; }
        public IReadOnlyList<AnimSocketDef> Sockets => _sockets;

        private readonly AnimSocketDef[] _sockets;

        public AnimFrameDef(
            int frameIndex,
            int cellCol,
            int cellRow,
            int durationMs,
            float rootDeltaX = 0f,
            float rootDeltaY = 0f,
            AnimSocketDef[] sockets = null)
        {
            FrameIndex = frameIndex;
            CellCol = cellCol;
            CellRow = cellRow;
            DurationMs = durationMs;
            RootDeltaX = rootDeltaX;
            RootDeltaY = rootDeltaY;
            _sockets = sockets == null || sockets.Length == 0 ? EmptySockets : (AnimSocketDef[])sockets.Clone();
        }

        public bool TryGetSocket(AnimStableId socketId, out AnimSocketDef socket)
        {
            for (int i = 0; i < _sockets.Length; i++)
            {
                if (_sockets[i].SocketId == socketId)
                {
                    socket = _sockets[i];
                    return true;
                }
            }

            socket = default;
            return false;
        }
    }

    /// <summary>单个方向轨的不可变帧表与预计算累积时间戳。</summary>
    public sealed class AnimDirectionTrackDef
    {
        public AnimDirection8 Direction { get; }
        public bool MirrorX { get; }
        public bool InvertNormalTangentX { get; }
        public IReadOnlyList<AnimFrameDef> Frames => _frames;
        public double TotalDurationSeconds { get; }

        private readonly AnimFrameDef[] _frames;
        private readonly double[] _frameEndTimes;

        public AnimDirectionTrackDef(
            AnimDirection8 direction,
            bool mirrorX,
            AnimFrameDef[] frames,
            bool? invertNormalTangentX = null)
        {
            Direction = direction;
            MirrorX = mirrorX;
            InvertNormalTangentX = invertNormalTangentX ?? mirrorX;
            _frames = frames == null ? Array.Empty<AnimFrameDef>() : (AnimFrameDef[])frames.Clone();
            _frameEndTimes = new double[_frames.Length];

            long sumMs = 0L;
            for (int i = 0; i < _frames.Length; i++)
            {
                int ms = _frames[i] != null && _frames[i].DurationMs > 0
                    ? _frames[i].DurationMs
                    : 0;
                sumMs += ms;
                _frameEndTimes[i] = sumMs / 1000d;
            }

            TotalDurationSeconds = sumMs / 1000d;
        }

        /// <summary>在已裁剪的 [0, TotalDurationSeconds] 时间上定位帧索引（零 GC）。</summary>
        public int FindFrameIndex(double clampedTimeSeconds)
        {
            int count = _frames.Length;
            if (count <= 1)
            {
                return 0;
            }

            if (clampedTimeSeconds <= 0d)
            {
                return 0;
            }

            if (clampedTimeSeconds >= TotalDurationSeconds)
            {
                return count - 1;
            }

            // 二分查找首帧满足 frameEndTime > clampedTimeSeconds。
            int low = 0;
            int high = count - 1;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (clampedTimeSeconds < _frameEndTimes[mid])
                {
                    high = mid;
                }
                else
                {
                    low = mid + 1;
                }
            }

            return low;
        }

        public AnimFrameDef GetFrame(int index) => _frames[index];
    }

    /// <summary>单个语义动作的不可变定义。</summary>
    public sealed class AnimClipDef
    {
        public AnimStableId ClipId { get; }
        public AnimLoopMode LoopMode { get; }
        public AnimDirectionMode DirectionMode { get; }
        public double MetersPerCycle { get; }
        public AnimPhaseCarryMode PhaseCarry { get; }
        public bool IsPlaceholder { get; }
        public bool IsOffensive { get; }
        public AnimStableId EnterClipId { get; }
        public AnimStableId ExitClipId { get; }
        public IReadOnlyList<AnimDirectionTrackDef> Tracks => _tracks;
        public IReadOnlyList<AnimMarkerDef> Markers => _markers;
        public IReadOnlyList<AnimWindowDef> Windows => _windows;
        public double PrimaryDurationSeconds { get; }
        public double MinTrackDurationSeconds { get; }

        private readonly AnimDirectionTrackDef[] _tracks;
        private readonly int[] _directionToTrackIndex;
        private readonly AnimMarkerDef[] _markers;
        private readonly AnimWindowDef[] _windows;

        public AnimClipDef(
            AnimStableId clipId,
            AnimLoopMode loopMode,
            AnimDirectionMode directionMode,
            AnimDirectionTrackDef[] tracks,
            AnimMarkerDef[] markers = null,
            AnimWindowDef[] windows = null,
            double metersPerCycle = 0d,
            AnimPhaseCarryMode phaseCarry = AnimPhaseCarryMode.ResetToZero,
            bool isPlaceholder = false,
            bool isOffensive = false,
            AnimStableId enterClipId = default,
            AnimStableId exitClipId = default)
        {
            ClipId = clipId;
            LoopMode = loopMode;
            DirectionMode = directionMode;
            MetersPerCycle = metersPerCycle;
            PhaseCarry = phaseCarry;
            IsPlaceholder = isPlaceholder;
            IsOffensive = isOffensive;
            EnterClipId = enterClipId;
            ExitClipId = exitClipId;

            _tracks = tracks == null ? Array.Empty<AnimDirectionTrackDef>() : (AnimDirectionTrackDef[])tracks.Clone();
            _directionToTrackIndex = new int[8];
            for (int i = 0; i < 8; i++)
            {
                _directionToTrackIndex[i] = -1;
            }

            double primaryDuration = 0d;
            double minDuration = double.PositiveInfinity;
            for (int i = 0; i < _tracks.Length; i++)
            {
                AnimDirectionTrackDef track = _tracks[i];
                if (track == null)
                {
                    continue;
                }

                if (track.TotalDurationSeconds > 0d)
                {
                    if (primaryDuration <= 0d)
                    {
                        primaryDuration = track.TotalDurationSeconds;
                    }

                    if (track.TotalDurationSeconds < minDuration)
                    {
                        minDuration = track.TotalDurationSeconds;
                    }
                }

                int dirIndex = (int)track.Direction;
                if (dirIndex >= 0 && dirIndex < 8 && _directionToTrackIndex[dirIndex] < 0)
                {
                    _directionToTrackIndex[dirIndex] = i;
                }
            }

            PrimaryDurationSeconds = primaryDuration;
            MinTrackDurationSeconds = double.IsInfinity(minDuration) ? 0d : minDuration;

            if (markers == null || markers.Length == 0)
            {
                _markers = Array.Empty<AnimMarkerDef>();
            }
            else
            {
                _markers = (AnimMarkerDef[])markers.Clone();
                Array.Sort(_markers, CompareMarkers);
            }

            _windows = windows == null || windows.Length == 0
                ? Array.Empty<AnimWindowDef>()
                : (AnimWindowDef[])windows.Clone();
        }

        private static int CompareMarkers(AnimMarkerDef a, AnimMarkerDef b)
        {
            int cmp = a.TimeSeconds.CompareTo(b.TimeSeconds);
            return cmp != 0 ? cmp : a.FrameIndex.CompareTo(b.FrameIndex);
        }

        /// <summary>按方向 O(1) 查找方向轨；Single 模式直接返回唯一轨道。</summary>
        public bool TryGetTrack(AnimDirection8 direction, out AnimDirectionTrackDef track)
        {
            if (DirectionMode == AnimDirectionMode.Single)
            {
                if (_tracks.Length > 0 && _tracks[0] != null)
                {
                    track = _tracks[0];
                    return true;
                }

                track = null;
                return false;
            }

            int dirIndex = (int)direction;
            if (dirIndex >= 0 && dirIndex < 8)
            {
                int trackIndex = _directionToTrackIndex[dirIndex];
                if (trackIndex >= 0)
                {
                    track = _tracks[trackIndex];
                    return true;
                }
            }

            track = null;
            return false;
        }

        public bool IsWindowActive(AnimStableId windowId, double timeSeconds)
        {
            for (int i = 0; i < _windows.Length; i++)
            {
                if (_windows[i].WindowId == windowId && _windows[i].Contains(timeSeconds))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>检测步进区间 [prevTime, currTime]（含 Loop 跨圈）是否与指定判定窗口重叠，防止卡顿掉帧漏判连段取消。</summary>
        public bool IsWindowOverlapping(
            AnimStableId windowId,
            double prevTime,
            double currTime,
            AnimLoopMode loopMode,
            double totalDuration)
        {
            if (_windows.Length == 0 || !windowId.IsValid || totalDuration <= 0d)
            {
                return false;
            }

            double lo = Math.Min(prevTime, currTime);
            double hi = Math.Max(prevTime, currTime);

            for (int i = 0; i < _windows.Length; i++)
            {
                if (_windows[i].WindowId != windowId)
                {
                    continue;
                }

                double wStart = _windows[i].StartSeconds;
                double wEnd = _windows[i].EndSeconds;

                if (loopMode != AnimLoopMode.Loop)
                {
                    double cLo = Math.Max(0d, Math.Min(lo, totalDuration));
                    double cHi = Math.Max(0d, Math.Min(hi, totalDuration));
                    if (cHi >= wStart && cLo <= wEnd)
                    {
                        return true;
                    }
                }
                else
                {
                    if (hi - lo >= totalDuration)
                    {
                        return true;
                    }

                    double wLo = AnimIntervalSampler.WrapTime(lo, totalDuration);
                    double span = hi - lo;
                    if (wLo + span <= totalDuration)
                    {
                        if (wLo + span >= wStart && wLo <= wEnd)
                        {
                            return true;
                        }
                    }
                    else
                    {
                        // 跨圈拆分为 [wLo, totalDuration] 与 [0, wLo + span - totalDuration] 两段检测。
                        double tailEnd = (wLo + span) - totalDuration;
                        if ((totalDuration >= wStart && wLo <= wEnd) || (tailEnd >= wStart && 0d <= wEnd))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        public bool HasMarker(AnimStableId markerId)
        {
            for (int i = 0; i < _markers.Length; i++)
            {
                if (_markers[i].MarkerId == markerId)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>配对附加贴图规格（法线/自发光/遮罩/色板）。</summary>
    public readonly struct AnimSecondaryMapSpec
    {
        public AnimSecondaryMapKind Kind { get; }
        public string AssetPath { get; }
        public int ExpectedWidth { get; }
        public int ExpectedHeight { get; }

        public AnimSecondaryMapSpec(AnimSecondaryMapKind kind, string assetPath, int expectedWidth = 0, int expectedHeight = 0)
        {
            Kind = kind;
            AssetPath = assetPath ?? string.Empty;
            ExpectedWidth = expectedWidth;
            ExpectedHeight = expectedHeight;
        }
    }

    /// <summary>角色图集与像素尺度基线规格。</summary>
    public sealed class AnimAtlasSpec
    {
        public float PixelsPerUnit { get; }
        public int CanvasWidth { get; }
        public int CanvasHeight { get; }
        public int FootRow { get; }
        public int Columns { get; }
        public int Rows { get; }
        public string DiffuseAssetPath { get; }
        public IReadOnlyList<AnimSecondaryMapSpec> SecondaryMaps => _secondaryMaps;
        public bool HasNormalMap { get; }

        private readonly AnimSecondaryMapSpec[] _secondaryMaps;

        public AnimAtlasSpec(
            float pixelsPerUnit,
            int canvasWidth,
            int canvasHeight,
            int footRow,
            int columns,
            int rows,
            string diffuseAssetPath = "",
            AnimSecondaryMapSpec[] secondaryMaps = null)
        {
            PixelsPerUnit = pixelsPerUnit;
            CanvasWidth = canvasWidth;
            CanvasHeight = canvasHeight;
            FootRow = footRow;
            Columns = columns;
            Rows = rows;
            DiffuseAssetPath = diffuseAssetPath ?? string.Empty;
            _secondaryMaps = secondaryMaps == null || secondaryMaps.Length == 0
                ? Array.Empty<AnimSecondaryMapSpec>()
                : (AnimSecondaryMapSpec[])secondaryMaps.Clone();

            bool hasNormal = false;
            for (int i = 0; i < _secondaryMaps.Length; i++)
            {
                if (_secondaryMaps[i].Kind == AnimSecondaryMapKind.Normal && !string.IsNullOrWhiteSpace(_secondaryMaps[i].AssetPath))
                {
                    hasNormal = true;
                    break;
                }
            }

            HasNormalMap = hasNormal;
        }
    }

    /// <summary>已编译的不可变角色动作库，支持 O(1) 零 GC 哈希索引。</summary>
    public sealed class AnimLibraryDef
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; }
        public AnimStableId LibraryId { get; }
        public string SourceHash { get; }
        public string SourceGeometryPath { get; }
        public AnimAtlasSpec Atlas { get; }
        public IReadOnlyList<AnimClipDef> Clips => _clips;

        private readonly AnimClipDef[] _clips;
        private readonly int[] _buckets;
        private readonly int _bucketMask;

        public AnimLibraryDef(
            int schemaVersion,
            AnimStableId libraryId,
            AnimAtlasSpec atlas,
            AnimClipDef[] clips,
            string sourceHash = "",
            string sourceGeometryPath = "")
        {
            SchemaVersion = schemaVersion;
            LibraryId = libraryId;
            Atlas = atlas;
            SourceHash = sourceHash ?? string.Empty;
            SourceGeometryPath = sourceGeometryPath ?? string.Empty;
            _clips = clips == null ? Array.Empty<AnimClipDef>() : (AnimClipDef[])clips.Clone();

            // 构建开放定址哈希表，确保运行时 TryGetClip O(1) 零 GC。
            int capacity = 8;
            while (capacity < _clips.Length * 2)
            {
                capacity <<= 1;
            }

            _buckets = new int[capacity];
            _bucketMask = capacity - 1;
            for (int i = 0; i < _buckets.Length; i++)
            {
                _buckets[i] = -1;
            }

            for (int i = 0; i < _clips.Length; i++)
            {
                AnimClipDef clip = _clips[i];
                if (clip == null || !clip.ClipId.IsValid)
                {
                    continue;
                }

                int slot = (int)(clip.ClipId.Hash & (uint)_bucketMask);
                for (int probe = 0; probe < _buckets.Length; probe++)
                {
                    int existing = _buckets[slot];
                    if (existing < 0)
                    {
                        _buckets[slot] = i;
                        break;
                    }

                    if (_clips[existing].ClipId == clip.ClipId)
                    {
                        break;
                    }

                    slot = (slot + 1) & _bucketMask;
                }
            }
        }

        public bool TryGetClipIndex(AnimStableId clipId, out int clipIndex)
        {
            if (!clipId.IsValid || _clips.Length == 0)
            {
                clipIndex = -1;
                return false;
            }

            int slot = (int)(clipId.Hash & (uint)_bucketMask);
            for (int probe = 0; probe < _buckets.Length; probe++)
            {
                int index = _buckets[slot];
                if (index < 0)
                {
                    clipIndex = -1;
                    return false;
                }

                if (_clips[index].ClipId == clipId)
                {
                    clipIndex = index;
                    return true;
                }

                slot = (slot + 1) & _bucketMask;
            }

            clipIndex = -1;
            return false;
        }

        public bool TryGetClip(AnimStableId clipId, out AnimClipDef clip)
        {
            if (TryGetClipIndex(clipId, out int index))
            {
                clip = _clips[index];
                return true;
            }

            clip = null;
            return false;
        }

        public AnimClipDef GetClip(int index) => _clips[index];
    }
}
