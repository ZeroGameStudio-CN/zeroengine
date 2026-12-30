using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ZeroEngine.Animation.Core
{
    public enum AnimDirection8 : byte { North = 0, NorthEast = 1, East = 2, SouthEast = 3, South = 4, SouthWest = 5, West = 6, NorthWest = 7 }
    public enum AnimDirectionMode : byte { Single = 1, Four = 4, Eight = 8 }
    public enum AnimFourDirectionTieBreak : byte { Vertical = 0, Horizontal = 1 }
    public enum AnimLoopMode : byte { Loop = 0, Once = 1, HoldLast = 2 }
    public enum AnimPhaseCarryMode : byte { ResetToZero = 0, CarryNormalizedPhase = 1 }
    public enum AnimSampleStatus : byte { Ok = 0, Placeholder = 1, MissingClip = 2, MissingDirection = 3, EmptyLibrary = 4 }
    public enum AnimEndReason : byte { Completed = 0, Interrupted = 1, Reset = 2, Disposed = 3 }
    public enum AnimLayerKind : byte { Base = 0, Action = 1, ExternalOverride = 2 }
    public enum AnimSecondaryMapKind : byte { Diffuse = 0, Normal = 1, Emission = 2, Mask = 3, Palette = 4 }

    /// <summary>32-bit FNV-1a 稳定语义 ID（可直接被 Unity 序列化，运行时 O(1) 零 GC 比较）。</summary>
    [Serializable]
    public struct AnimStableId : IEquatable<AnimStableId>
    {
        public static readonly AnimStableId None = default;
        public uint Hash;
        public string Raw;
        public bool IsValid => Hash != 0u;

        private AnimStableId(uint hash, string raw) { Hash = hash; Raw = raw ?? string.Empty; }

        public static AnimStableId From(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return None;
            string n = id.Trim();
            uint h = ComputeFnv1a32(n);
            return new AnimStableId(h == 0u ? 1u : h, n);
        }

        public static bool IsValidCanonicalId(string id)
        {
            if (string.IsNullOrEmpty(id) || !IsLowerAlnum(id[0]) || !IsLowerAlnum(id[id.Length - 1])) return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                if (!IsLowerAlnum(c) && c != '.' && c != '_' && c != '-') return false;
            }
            return true;
        }

        public static uint ComputeFnv1a32(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0u;
            uint h = 2166136261u;
            for (int i = 0; i < s.Length; i++)
            {
                h = (h ^ (byte)(s[i] & 0xFF)) * 16777619u;
                if (s[i] > 0xFF) h = (h ^ (byte)(s[i] >> 8)) * 16777619u;
            }
            return h;
        }

        private static bool IsLowerAlnum(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        public bool Equals(AnimStableId o) => Hash == o.Hash && string.Equals(Raw ?? string.Empty, o.Raw ?? string.Empty, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is AnimStableId o && Equals(o);
        public override int GetHashCode() => unchecked((int)Hash);
        public override string ToString() => string.IsNullOrEmpty(Raw) ? $"#{Hash:X8}" : Raw;
        public static bool operator ==(AnimStableId a, AnimStableId b) => a.Equals(b);
        public static bool operator !=(AnimStableId a, AnimStableId b) => !a.Equals(b);
    }

    public static class AnimKnownIds
    {
        public static readonly AnimStableId ClipIdle = AnimStableId.From("idle");
        public static readonly AnimStableId ClipWalk = AnimStableId.From("walk");
        public static readonly AnimStableId ClipRun = AnimStableId.From("run");
        public static readonly AnimStableId ClipBasicAttack = AnimStableId.From("attack.basic");
        public static readonly AnimStableId ClipGuard = AnimStableId.From("guard");
        public static readonly AnimStableId ClipHit = AnimStableId.From("hit");
        public static readonly AnimStableId ClipBreak = AnimStableId.From("break");
        public static readonly AnimStableId ClipBreakEnter = AnimStableId.From("break.enter");
        public static readonly AnimStableId ClipDefeat = AnimStableId.From("defeat");
        public static readonly AnimStableId ClipInteract = AnimStableId.From("interact");

        public static readonly AnimStableId MarkerContact = AnimStableId.From("contact");
        public static readonly AnimStableId MarkerFootstep = AnimStableId.From("footstep");
        public static readonly AnimStableId WindowCancel = AnimStableId.From("window.cancel");
        public static readonly AnimStableId WindowHitbox = AnimStableId.From("window.hitbox");

        public static readonly AnimStableId ChannelBlink = AnimStableId.From("blink");
        public static readonly AnimStableId ChannelBow = AnimStableId.From("bow");
        public static readonly AnimStableId ChannelOpacity = AnimStableId.From("opacity");
        public static readonly AnimStableId ChannelFlash = AnimStableId.From("flash");
    }

    // ─────────────── 扁平值类型 Blob（DOTS SoA 风格：Unity 直序列化、0 运行时 JSON 解析、L1 连续缓存） ───────────────

    [Serializable]
    public struct AnimSecondaryMapBlob
    {
        public AnimSecondaryMapKind Kind;
        public string AssetPath;
        public int ExpectedWidth;
        public int ExpectedHeight;
    }

    [Serializable]
    public struct AnimAtlasBlob
    {
        public float PixelsPerUnit;
        public int CanvasWidth;
        public int CanvasHeight;
        public int FootRow;
        public int Columns;
        public int Rows;
        public string DiffuseAssetPath;
        public AnimSecondaryMapBlob[] SecondaryMaps;

        public bool HasSecondaryMap(AnimSecondaryMapKind kind)
        {
            if (SecondaryMaps == null) return false;
            for (int i = 0; i < SecondaryMaps.Length; i++)
                if (SecondaryMaps[i].Kind == kind && !string.IsNullOrWhiteSpace(SecondaryMaps[i].AssetPath)) return true;
            return false;
        }
    }

    [Serializable]
    public struct AnimSocketBlob
    {
        public AnimStableId SocketId;
        public float X;
        public float Y;
        public float RotationDeg;
    }

    public enum AnimBoxKind : byte { Hitbox = 0, Hurtbox = 1, Custom = 2 }

    [Serializable]
    public struct AnimBoxBlob
    {
        public AnimStableId BoxId;
        public AnimBoxKind Kind;
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [Serializable]
    public struct AnimCurveKeyBlob
    {
        public float TimeSeconds;
        public float Value;
        public bool Stepped;
    }

    [Serializable]
    public struct AnimCurveBlob
    {
        public AnimStableId CurveId;
        public int KeyStart;
        public int KeyCount;
    }

    [Serializable]
    public struct AnimFrameBlob
    {
        public int FrameIndex;
        public int CellCol;
        public int CellRow;
        public int DurationMs;
        public int EndTimeMs;
        public float RootDeltaX;
        public float RootDeltaY;
        public int SocketStart;
        public int SocketCount;
        // 可选紧密裁剪帧像素区域（HasCustomRect=false 时沿用等分网格，向后兼容）
        public bool HasCustomRect;
        public int PixelX;
        public int PixelY;
        public int PixelW;
        public int PixelH;
        // 可选帧级受击/攻击判定盒（Hitbox / Hurtbox）
        public int BoxStart;
        public int BoxCount;
    }

    [Serializable]
    public struct AnimTrackBlob
    {
        public AnimDirection8 Direction;
        public bool MirrorX;
        public bool InvertNormalTangentX;
        public int AtlasIndex;
        public int FrameStart;
        public int FrameCount;
        public int TotalDurationMs;
        public double TotalDurationSeconds => TotalDurationMs / 1000d;
    }

    [Serializable]
    public struct AnimMarkerBlob
    {
        public AnimStableId MarkerId;
        public double TimeSeconds;
        public int FrameIndex;
        public string Payload;
    }

    [Serializable]
    public struct AnimWindowBlob
    {
        public AnimStableId WindowId;
        public double StartSeconds;
        public double EndSeconds;
        public bool Contains(double t) => t >= StartSeconds && t <= EndSeconds;
    }

    [Serializable]
    public struct AnimClipBlob
    {
        public AnimStableId ClipId;
        public AnimLoopMode LoopMode;
        public AnimDirectionMode DirectionMode;
        public double MetersPerCycle;
        public AnimPhaseCarryMode PhaseCarry;
        public bool IsPlaceholder;
        public bool IsOffensive;
        public AnimStableId EnterClipId;
        public AnimStableId ExitClipId;
        public int EnterClipIndex;
        public int ExitClipIndex;
        public int TrackStart;
        public int TrackCount;
        public int MarkerStart;
        public int MarkerCount;
        public int WindowStart;
        public int WindowCount;
        public int CurveStart;
        public int CurveCount;
        public int PrimaryDurationMs;
        public int MinTrackDurationMs;
        public double PrimaryDurationSeconds => PrimaryDurationMs / 1000d;
        public double MinTrackDurationSeconds => MinTrackDurationMs / 1000d;
    }

    /// <summary>GPU 帧表 LUT 描述符（16 字节对齐，供 Shader 直接按 clip/track 索引查帧）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AnimGpuTrackDesc
    {
        public uint FrameStart;
        public uint FrameCount;
        public float TotalDurationSeconds;
        public uint Flags; // bit 0: Loop, bit 1: MirrorX
    }

    /// <summary>GPU 帧表 LUT 单帧条目（16 字节对齐，直接从 AnimFrameBlob 零转换打包）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AnimGpuFrameEntry
    {
        public float EndTimeSeconds;
        public uint CellCol;
        public uint CellRow;
        public uint AtlasIndex;
    }

    /// <summary>扁平编译动作库（导入期一次性烘焙，运行时 0 解析、0 GC 开放定址查找）。</summary>
    [Serializable]
    public sealed class AnimLibraryBlob
    {
        public const int CurrentSchemaVersion = 1;
        public const int MaxGpuLutFramesPerTrack = 256;

        public int SchemaVersion = CurrentSchemaVersion;
        public AnimStableId LibraryId;
        public string SourceHash = string.Empty;
        public string SourceGeometryPath = string.Empty;
        public AnimAtlasBlob[] Atlases = Array.Empty<AnimAtlasBlob>();
        public AnimClipBlob[] Clips = Array.Empty<AnimClipBlob>();
        public AnimTrackBlob[] Tracks = Array.Empty<AnimTrackBlob>();
        public AnimFrameBlob[] Frames = Array.Empty<AnimFrameBlob>();
        public AnimSocketBlob[] Sockets = Array.Empty<AnimSocketBlob>();
        public AnimMarkerBlob[] Markers = Array.Empty<AnimMarkerBlob>();
        public AnimWindowBlob[] Windows = Array.Empty<AnimWindowBlob>();
        public AnimBoxBlob[] Boxes = Array.Empty<AnimBoxBlob>();
        public AnimCurveBlob[] Curves = Array.Empty<AnimCurveBlob>();
        public AnimCurveKeyBlob[] CurveKeys = Array.Empty<AnimCurveKeyBlob>();

        [NonSerialized] private int[] _buckets;
        [NonSerialized] private int _bucketMask;
        [NonSerialized] private int[] _dirLut; // Clips.Length * 8 -> track index (-1 if absent)

        public int AtlasCount => Atlases?.Length ?? 0;
        public int ClipCount => Clips?.Length ?? 0;

        public bool TryGetAtlas(int index, out AnimAtlasBlob atlas)
        {
            if (Atlases != null && (uint)index < (uint)Atlases.Length) { atlas = Atlases[index]; return true; }
            atlas = default;
            return false;
        }

        public void EnsureIndices()
        {
            if (System.Threading.Volatile.Read(ref _buckets) != null && _dirLut != null) return;
            int n = Clips?.Length ?? 0;
            int cap = 8;
            while (cap < n * 2) cap <<= 1;
            int[] localBuckets = new int[cap];
            int localMask = cap - 1;
            for (int i = 0; i < cap; i++) localBuckets[i] = -1;

            int[] localDirLut = new int[n * 8];
            for (int i = 0; i < localDirLut.Length; i++) localDirLut[i] = -1;

            for (int i = 0; i < n; i++)
            {
                ref AnimClipBlob c = ref Clips[i];
                if (c.ClipId.IsValid)
                {
                    int slot = (int)(c.ClipId.Hash & (uint)localMask);
                    for (int p = 0; p < cap; p++)
                    {
                        if (localBuckets[slot] < 0) { localBuckets[slot] = i; break; }
                        if (Clips[localBuckets[slot]].ClipId == c.ClipId) break;
                        slot = (slot + 1) & localMask;
                    }
                }

                int baseOffset = i * 8;
                int tEnd = Math.Min(Tracks.Length, c.TrackStart + c.TrackCount);
                for (int t = Math.Max(0, c.TrackStart); t < tEnd; t++)
                {
                    int d = (int)Tracks[t].Direction;
                    if ((uint)d < 8u && localDirLut[baseOffset + d] < 0) localDirLut[baseOffset + d] = t;
                }
            }

            // 先基于局部表预解析 Enter/Exit，再原子发布索引表避免并发读到半初始化数组
            for (int i = 0; i < n; i++)
            {
                Clips[i].EnterClipIndex = LookupClipLocal(Clips[i].EnterClipId, localBuckets, localMask);
                Clips[i].ExitClipIndex = LookupClipLocal(Clips[i].ExitClipId, localBuckets, localMask);
            }

            _bucketMask = localMask;
            _dirLut = localDirLut;
            System.Threading.Volatile.Write(ref _buckets, localBuckets);
        }

        private int LookupClipLocal(AnimStableId clipId, int[] buckets, int mask)
        {
            if (!clipId.IsValid || Clips == null || Clips.Length == 0) return -1;
            int slot = (int)(clipId.Hash & (uint)mask);
            for (int p = 0; p < buckets.Length; p++)
            {
                int idx = buckets[slot];
                if (idx < 0) return -1;
                if (Clips[idx].ClipId == clipId) return idx;
                slot = (slot + 1) & mask;
            }
            return -1;
        }

        public void InvalidateIndices()
        {
            System.Threading.Volatile.Write(ref _buckets, null);
            _dirLut = null;
        }

        public bool TryGetClipIndex(AnimStableId clipId, out int index)
        {
            if (!clipId.IsValid || Clips == null || Clips.Length == 0) { index = -1; return false; }
            EnsureIndices();
            int[] buckets = System.Threading.Volatile.Read(ref _buckets);
            int mask = _bucketMask;
            int slot = (int)(clipId.Hash & (uint)mask);
            for (int p = 0; p < buckets.Length; p++)
            {
                int idx = buckets[slot];
                if (idx < 0) { index = -1; return false; }
                if (Clips[idx].ClipId == clipId) { index = idx; return true; }
                slot = (slot + 1) & mask;
            }
            index = -1;
            return false;
        }

        public float EvaluateClipCurve(int clipIndex, AnimStableId curveId, double timeSeconds, float fallback = 0f)
        {
            if (!curveId.IsValid || Clips == null || Curves == null || CurveKeys == null || (uint)clipIndex >= (uint)Clips.Length)
                return fallback;
            ref AnimClipBlob clip = ref Clips[clipIndex];
            int cEnd = Math.Min(Curves.Length, clip.CurveStart + clip.CurveCount);
            for (int c = Math.Max(0, clip.CurveStart); c < cEnd; c++)
            {
                ref AnimCurveBlob curve = ref Curves[c];
                if (curve.CurveId != curveId || curve.KeyCount <= 0) continue;
                int kStart = Math.Max(0, curve.KeyStart);
                int kEnd = Math.Min(CurveKeys.Length, kStart + curve.KeyCount);
                if (kEnd <= kStart) return fallback;
                float t = (float)timeSeconds;
                if (t <= CurveKeys[kStart].TimeSeconds) return CurveKeys[kStart].Value;
                if (t >= CurveKeys[kEnd - 1].TimeSeconds) return CurveKeys[kEnd - 1].Value;
                for (int k = kStart; k + 1 < kEnd; k++)
                {
                    ref AnimCurveKeyBlob a = ref CurveKeys[k];
                    ref AnimCurveKeyBlob b = ref CurveKeys[k + 1];
                    if (t >= a.TimeSeconds && t <= b.TimeSeconds)
                    {
                        if (a.Stepped || b.TimeSeconds <= a.TimeSeconds + 1e-6f) return a.Value;
                        float u = (t - a.TimeSeconds) / (b.TimeSeconds - a.TimeSeconds);
                        return a.Value + (b.Value - a.Value) * u;
                    }
                }
                return CurveKeys[kEnd - 1].Value;
            }
            return fallback;
        }

        public bool TryGetTrackIndex(int clipIndex, AnimDirection8 dir, out int trackIndex)
        {
            trackIndex = -1;
            if (Clips == null || (uint)clipIndex >= (uint)Clips.Length) return false;
            EnsureIndices();
            ref AnimClipBlob c = ref Clips[clipIndex];
            if (c.TrackCount <= 0) return false;
            if (c.DirectionMode == AnimDirectionMode.Single) { trackIndex = c.TrackStart; return (uint)trackIndex < (uint)Tracks.Length; }
            int lutIdx = _dirLut[clipIndex * 8 + ((int)dir & 7)];
            if (lutIdx >= 0) { trackIndex = lutIdx; return true; }
            if (c.DirectionMode == AnimDirectionMode.Four)
            {
                AnimDirection8 card = AnimMath.CollapseToCardinal(dir);
                lutIdx = _dirLut[clipIndex * 8 + ((int)card & 7)];
                if (lutIdx >= 0) { trackIndex = lutIdx; return true; }
            }
            return false;
        }

        public int FindFrameOffset(in AnimTrackBlob track, double clampedSeconds)
        {
            int count = track.FrameCount;
            if (count <= 1 || clampedSeconds <= 0d) return 0;
            if (clampedSeconds >= track.TotalDurationSeconds) return count - 1;
            double ms = clampedSeconds * 1000d + 1e-6d;
            int low = 0, high = count - 1;
            while (low < high)
            {
                int mid = low + ((high - low) >> 1);
                if (ms < Frames[track.FrameStart + mid].EndTimeMs) high = mid;
                else low = mid + 1;
            }
            return low;
        }

        public bool ClipHasMarker(int clipIndex, AnimStableId markerId)
        {
            if (Clips == null || (uint)clipIndex >= (uint)Clips.Length) return false;
            ref AnimClipBlob c = ref Clips[clipIndex];
            int end = Math.Min(Markers.Length, c.MarkerStart + c.MarkerCount);
            for (int i = Math.Max(0, c.MarkerStart); i < end; i++)
                if (Markers[i].MarkerId == markerId) return true;
            return false;
        }

        public bool TryGetSocket(in AnimFrameBlob frame, AnimStableId socketId, out AnimSocketBlob socket)
        {
            int end = Math.Min(Sockets.Length, frame.SocketStart + frame.SocketCount);
            for (int i = Math.Max(0, frame.SocketStart); i < end; i++)
                if (Sockets[i].SocketId == socketId) { socket = Sockets[i]; return true; }
            socket = default;
            return false;
        }

        /// <summary>直接从扁平表构建 GPU 帧表 LUT（供 CrowdGpuAnimBatcher 一次上传 StructuredBuffer）。</summary>
        public void BuildGpuFrameLut(out AnimGpuTrackDesc[] gpuTracks, out AnimGpuFrameEntry[] gpuFrames)
        {
            int tc = Tracks?.Length ?? 0;
            int fc = Frames?.Length ?? 0;
            gpuTracks = new AnimGpuTrackDesc[tc];
            gpuFrames = new AnimGpuFrameEntry[fc];
            for (int i = 0; i < fc; i++)
            {
                ref AnimFrameBlob f = ref Frames[i];
                gpuFrames[i] = new AnimGpuFrameEntry
                {
                    EndTimeSeconds = f.EndTimeMs / 1000f,
                    CellCol = (uint)Math.Max(0, f.CellCol),
                    CellRow = (uint)Math.Max(0, f.CellRow),
                    AtlasIndex = 0u
                };
            }
            for (int c = 0; c < ClipCount; c++)
            {
                ref AnimClipBlob clip = ref Clips[c];
                uint loopBit = clip.LoopMode == AnimLoopMode.Loop ? 1u : 0u;
                int tEnd = Math.Min(tc, clip.TrackStart + clip.TrackCount);
                for (int t = Math.Max(0, clip.TrackStart); t < tEnd; t++)
                {
                    ref AnimTrackBlob tr = ref Tracks[t];
                    gpuTracks[t] = new AnimGpuTrackDesc
                    {
                        FrameStart = (uint)Math.Max(0, tr.FrameStart),
                        FrameCount = (uint)Math.Max(0, tr.FrameCount),
                        TotalDurationSeconds = (float)tr.TotalDurationSeconds,
                        Flags = loopBit | (tr.MirrorX ? 2u : 0u)
                    };
                    int fEnd = Math.Min(fc, tr.FrameStart + tr.FrameCount);
                    for (int f = Math.Max(0, tr.FrameStart); f < fEnd; f++)
                        gpuFrames[f].AtlasIndex = (uint)Math.Max(0, tr.AtlasIndex);
                }
            }
        }
    }

    // ─────────────── 运行期采样与快照值类型（零 GC） ───────────────

    public readonly struct AnimSocketSample
    {
        public readonly AnimStableId SocketId;
        public readonly float X, Y, RotationDeg;
        public readonly bool Mirrored;
        public AnimSocketSample(AnimStableId id, float x, float y, float rot, bool mirrored) { SocketId = id; X = x; Y = y; RotationDeg = rot; Mirrored = mirrored; }
    }

    public readonly struct AnimMarkerHit
    {
        public readonly AnimStableId MarkerId, ClipId;
        public readonly double TimeSeconds;
        public readonly int FrameIndex;
        public readonly string Payload;
        public AnimMarkerHit(AnimStableId markerId, AnimStableId clipId, double timeSeconds, int frameIndex, string payload)
        { MarkerId = markerId; ClipId = clipId; TimeSeconds = timeSeconds; FrameIndex = frameIndex; Payload = payload ?? string.Empty; }
    }

    public readonly struct AnimSampleResult
    {
        public readonly AnimSampleStatus Status;
        public readonly AnimLayerKind ActiveLayer;
        public readonly AnimStableId ClipId;
        public readonly int ClipIndex, TrackIndex, FrameIndex, CellCol, CellRow, AtlasIndex;
        public readonly AnimDirection8 Direction;
        public readonly bool MirrorX, InvertNormalTangentX, HasSecondaryNormal;
        public readonly double NormalizedTime, ClipTimeSeconds;
        public readonly float RootDeltaX, RootDeltaY;
        public bool IsValidFrame => Status == AnimSampleStatus.Ok || Status == AnimSampleStatus.Placeholder;

        public AnimSampleResult(
            AnimSampleStatus status, AnimLayerKind layer, AnimStableId clipId, int clipIndex, int trackIndex,
            AnimDirection8 dir, int frameIndex, int col, int row, bool mirrorX, bool invertNormalX,
            double normTime, double clipTime, float rootDx, float rootDy, bool hasNormal, int atlasIndex = 0)
        {
            Status = status; ActiveLayer = layer; ClipId = clipId; ClipIndex = clipIndex; TrackIndex = trackIndex;
            Direction = dir; FrameIndex = frameIndex; CellCol = col; CellRow = row;
            MirrorX = mirrorX; InvertNormalTangentX = invertNormalX; NormalizedTime = normTime;
            ClipTimeSeconds = clipTime; RootDeltaX = rootDx; RootDeltaY = rootDy;
            HasSecondaryNormal = hasNormal; AtlasIndex = atlasIndex;
        }

        public static AnimSampleResult Missing(AnimSampleStatus status, AnimLayerKind layer, AnimStableId clipId, AnimDirection8 dir)
            => new AnimSampleResult(status, layer, clipId, -1, -1, dir, 0, 0, 0, false, false, 0d, 0d, 0f, 0f, false, 0);
    }

    public readonly struct AnimActionHandle : IEquatable<AnimActionHandle>
    {
        public static readonly AnimActionHandle Invalid = default;
        public readonly uint Generation;
        public readonly AnimStableId ClipId;
        public bool IsValid => Generation != 0u;
        public AnimActionHandle(uint gen, AnimStableId clipId) { Generation = gen; ClipId = clipId; }
        public bool Equals(AnimActionHandle o) => Generation == o.Generation && ClipId == o.ClipId;
        public override bool Equals(object obj) => obj is AnimActionHandle o && Equals(o);
        public override int GetHashCode() => unchecked(((int)Generation * 397) ^ ClipId.GetHashCode());
        public static bool operator ==(AnimActionHandle a, AnimActionHandle b) => a.Equals(b);
        public static bool operator !=(AnimActionHandle a, AnimActionHandle b) => !a.Equals(b);
    }

    public readonly struct AnimActionEndedNotice
    {
        public readonly AnimActionHandle Handle;
        public readonly AnimEndReason Reason;
        public AnimActionEndedNotice(AnimActionHandle handle, AnimEndReason reason) { Handle = handle; Reason = reason; }
    }

    public readonly struct AnimDebugSnapshot
    {
        public readonly AnimLayerKind ActiveLayer;
        public readonly AnimStableId BaseClipId, ActionClipId;
        public readonly AnimDirection8 Direction;
        public readonly int FrameIndex, ActiveSpeedLeaseCount, MissingLookupCount;
        public readonly double EffectiveSpeed, BaseClockSeconds, ActionClockSeconds;
        public readonly bool HasActiveAction, HasExternalOverride;
        public readonly AnimSampleStatus LastStatus;

        public AnimDebugSnapshot(
            AnimLayerKind activeLayer, AnimStableId baseClipId, AnimStableId actionClipId, AnimDirection8 dir,
            int frameIndex, double effSpeed, int speedLeases, bool hasAction, bool hasOverride,
            double baseClock, double actionClock, int missingCount, AnimSampleStatus lastStatus)
        {
            ActiveLayer = activeLayer; BaseClipId = baseClipId; ActionClipId = actionClipId; Direction = dir;
            FrameIndex = frameIndex; EffectiveSpeed = effSpeed; ActiveSpeedLeaseCount = speedLeases;
            HasActiveAction = hasAction; HasExternalOverride = hasOverride; BaseClockSeconds = baseClock;
            ActionClockSeconds = actionClock; MissingLookupCount = missingCount; LastStatus = lastStatus;
        }
    }

    public readonly struct AnimPlaybackSnapshot
    {
        public readonly AnimDirection8 Direction;
        public readonly AnimStableId BaseClipId, BaseActiveClipId, ActionClipId, ActionActiveClipId;
        public readonly byte BasePhase, ActionPhase;
        public readonly double BaseClockSeconds, ActionClockSeconds, ActionSpeed;
        public readonly bool HasAction, BaseJustEntered, ActionJustEntered;
        public readonly int ActionPriority;

        public AnimPlaybackSnapshot(
            AnimDirection8 dir, AnimStableId baseId, AnimStableId baseActiveId, byte basePhase, double baseClock,
            bool hasAction, AnimStableId actId, AnimStableId actActiveId, byte actPhase, int actPrio,
            double actSpeed, double actClock, bool baseJustEntered, bool actionJustEntered)
        {
            Direction = dir; BaseClipId = baseId; BaseActiveClipId = baseActiveId; BasePhase = basePhase;
            BaseClockSeconds = baseClock; HasAction = hasAction; ActionClipId = actId; ActionActiveClipId = actActiveId;
            ActionPhase = actPhase; ActionPriority = actPrio; ActionSpeed = actSpeed; ActionClockSeconds = actClock;
            BaseJustEntered = baseJustEntered; ActionJustEntered = actionJustEntered;
        }
    }
}
