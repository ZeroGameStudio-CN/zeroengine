using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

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
    public enum AnimBoxKind : byte { Hitbox = 0, Hurtbox = 1, Custom = 2 }
    public enum AnimMarkerDirectiveKind : byte { None = 0, JuiceSquash = 1, JuiceFlash = 2, JuiceShake = 3, Hitstop = 4, Audio = 5, Vfx = 6, Footstep = 7 }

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
                if (!IsLowerAlnum(id[i]) && id[i] != '.' && id[i] != '_' && id[i] != '-') return false;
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
        public static readonly AnimStableId MarkerHitstop = AnimStableId.From("hitstop");
        public static readonly AnimStableId MarkerJuiceSquash = AnimStableId.From("juice.squash");
        public static readonly AnimStableId MarkerJuiceFlash = AnimStableId.From("juice.flash");
        public static readonly AnimStableId MarkerJuiceShake = AnimStableId.From("juice.shake");
        public static readonly AnimStableId WindowCancel = AnimStableId.From("window.cancel");
        public static readonly AnimStableId WindowHitbox = AnimStableId.From("window.hitbox");

        public static readonly AnimStableId ChannelBlink = AnimStableId.From("blink");
        public static readonly AnimStableId ChannelBow = AnimStableId.From("bow");
        public static readonly AnimStableId ChannelOpacity = AnimStableId.From("opacity");
        public static readonly AnimStableId ChannelFlash = AnimStableId.From("flash");
    }

    /// <summary>零 GC 声明式帧事件指令（.animlib 标记直接驱动打击感/定帧/音效/特效，免去逐技能胶水代码）。</summary>
    public readonly struct AnimMarkerDirective
    {
        public readonly AnimMarkerDirectiveKind Kind;
        public readonly float Arg0, Arg1, Arg2;
        private readonly string _tagSource;
        private readonly int _tagOffset;

        /// <summary>零 GC 切片视图（无任何 Substring 堆分配）。</summary>
        public ReadOnlySpan<char> TagSpan => string.IsNullOrEmpty(_tagSource) || (uint)_tagOffset >= (uint)_tagSource.Length
            ? ReadOnlySpan<char>.Empty
            : _tagSource.AsSpan(_tagOffset);

        /// <summary>延迟按需字符串视图（当 payload 直接给出或 offset==0 时零分配）。</summary>
        public string Tag => string.IsNullOrEmpty(_tagSource) || (uint)_tagOffset >= (uint)_tagSource.Length
            ? string.Empty
            : (_tagOffset == 0 ? _tagSource : _tagSource.Substring(_tagOffset));

        public AnimMarkerDirective(AnimMarkerDirectiveKind kind, float arg0 = 0f, float arg1 = 0f, float arg2 = 0f, string tagSource = null, int tagOffset = 0)
        {
            Kind = kind; Arg0 = arg0; Arg1 = arg1; Arg2 = arg2;
            _tagSource = tagSource ?? string.Empty;
            _tagOffset = tagOffset < 0 ? 0 : tagOffset;
        }

        public static bool TryParse(AnimStableId markerId, string payload, out AnimMarkerDirective directive)
        {
            directive = default;
            if (!markerId.IsValid) return false;
            if (markerId == AnimKnownIds.MarkerFootstep)
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.Footstep, tagSource: payload);
                return true;
            }
            if (markerId == AnimKnownIds.MarkerHitstop)
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.Hitstop, ClampRange(ParseCsvFloat(payload, 0, 0.06f), 0.005f, 1f));
                return true;
            }
            if (markerId == AnimKnownIds.MarkerJuiceFlash)
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.JuiceFlash, ClampRange(ParseCsvFloat(payload, 0, 0.08f), 0.01f, 2f));
                return true;
            }
            if (markerId == AnimKnownIds.MarkerJuiceShake)
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.JuiceShake,
                    ClampRange(ParseCsvFloat(payload, 0, 3f), 0f, 32f),
                    ClampRange(ParseCsvFloat(payload, 1, 0.16f), 0.01f, 2f));
                return true;
            }
            if (markerId == AnimKnownIds.MarkerJuiceSquash)
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.JuiceSquash,
                    ClampRange(ParseCsvFloat(payload, 0, 1.18f), 0.4f, 1.8f),
                    ClampRange(ParseCsvFloat(payload, 1, 0.84f), 0.4f, 1.8f),
                    ClampRange(ParseCsvFloat(payload, 2, 0.14f), 0.01f, 2f));
                return true;
            }

            string raw = markerId.Raw;
            if (string.IsNullOrEmpty(raw)) return false;
            if (TryMatchPrefix(raw, "sfx", payload, out string src, out int off))
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.Audio, tagSource: src, tagOffset: off);
                return true;
            }
            if (TryMatchPrefix(raw, "vfx", payload, out src, out off) || TryMatchPrefix(raw, "cue", payload, out src, out off))
            {
                directive = new AnimMarkerDirective(AnimMarkerDirectiveKind.Vfx, tagSource: src, tagOffset: off);
                return true;
            }
            return false;
        }

        private static bool TryMatchPrefix(string raw, string prefix, string payload, out string tagSource, out int tagOffset)
        {
            if (string.Equals(raw, prefix, StringComparison.Ordinal))
            {
                tagSource = payload ?? string.Empty;
                tagOffset = 0;
                return !string.IsNullOrWhiteSpace(tagSource);
            }
            if (raw.Length > prefix.Length + 1 && raw.StartsWith(prefix, StringComparison.Ordinal) && raw[prefix.Length] == '.')
            {
                if (!string.IsNullOrWhiteSpace(payload)) { tagSource = payload; tagOffset = 0; }
                else { tagSource = raw; tagOffset = prefix.Length + 1; }
                return true;
            }
            tagSource = string.Empty;
            tagOffset = 0;
            return false;
        }

        private static float ParseCsvFloat(string csv, int index, float fallback)
        {
            if (string.IsNullOrWhiteSpace(csv)) return fallback;
            int cur = 0, start = 0;
            for (int i = 0; i <= csv.Length; i++)
            {
                if (i < csv.Length && csv[i] != ',' && csv[i] != ';') continue;
                if (cur == index)
                {
                    ReadOnlySpan<char> slice = csv.AsSpan(start, i - start).Trim();
                    return !slice.IsEmpty && float.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && !float.IsNaN(v) && !float.IsInfinity(v) ? v : fallback;
                }
                cur++; start = i + 1;
            }
            return fallback;
        }

        private static float ClampRange(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
    }

    // ─────────────── 扁平值类型 Blob（SoA 布局：Unity 直序列化、0 解析、L1 连续缓存） ───────────────

    [Serializable] public struct AnimSecondaryMapBlob { public AnimSecondaryMapKind Kind; public string AssetPath; public int ExpectedWidth, ExpectedHeight; }
    [Serializable] public struct AnimSocketBlob { public AnimStableId SocketId; public float X, Y, RotationDeg; }
    [Serializable] public struct AnimBoxBlob { public AnimStableId BoxId; public AnimBoxKind Kind; public float X, Y, Width, Height; }
    [Serializable] public struct AnimCurveKeyBlob { public float TimeSeconds, Value; public bool Stepped; }
    [Serializable] public struct AnimCurveBlob { public AnimStableId CurveId; public int KeyStart, KeyCount; }
    [Serializable] public struct AnimMarkerBlob { public AnimStableId MarkerId; public double TimeSeconds; public int FrameIndex; public string Payload; }
    [Serializable] public struct AnimWindowBlob { public AnimStableId WindowId; public double StartSeconds, EndSeconds; public bool Contains(double t) => t >= StartSeconds && t <= EndSeconds; }

    [Serializable]
    public struct AnimAtlasBlob
    {
        public float PixelsPerUnit;
        public int CanvasWidth, CanvasHeight, FootRow, Columns, Rows;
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
    public struct AnimFrameBlob
    {
        public int FrameIndex, CellCol, CellRow, DurationMs, EndTimeMs;
        public float RootDeltaX, RootDeltaY;
        public int SocketStart, SocketCount;
        public bool HasCustomRect;
        public int PixelX, PixelY, PixelW, PixelH;
        public int BoxStart, BoxCount;
    }

    [Serializable]
    public struct AnimTrackBlob
    {
        public AnimDirection8 Direction;
        public bool MirrorX, InvertNormalTangentX;
        public int AtlasIndex, FrameStart, FrameCount, TotalDurationMs;
        public double MetersPerCycle;
        public double TotalDurationSeconds => TotalDurationMs / 1000d;
    }

    [Serializable]
    public struct AnimClipBlob
    {
        public AnimStableId ClipId, EnterClipId, ExitClipId;
        public AnimLoopMode LoopMode;
        public AnimDirectionMode DirectionMode;
        public AnimPhaseCarryMode PhaseCarry;
        public double MetersPerCycle;
        public bool IsPlaceholder, IsOffensive;
        public int EnterClipIndex, ExitClipIndex;
        public int TrackStart, TrackCount, MarkerStart, MarkerCount, WindowStart, WindowCount, CurveStart, CurveCount;
        public int PrimaryDurationMs, MinTrackDurationMs;
        public double PrimaryDurationSeconds => PrimaryDurationMs / 1000d;
        public double MinTrackDurationSeconds => MinTrackDurationMs / 1000d;
    }

    [StructLayout(LayoutKind.Sequential)] public struct AnimGpuTrackDesc { public uint FrameStart, FrameCount; public float TotalDurationSeconds; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] public struct AnimGpuFrameEntry { public float EndTimeSeconds; public uint CellCol, CellRow, AtlasIndex; }

    /// <summary>扁平编译动作库（导入期一次性烘焙，运行时 0 解析、0 GC 开放定址查找）。</summary>
    [Serializable]
    public sealed class AnimLibraryBlob
    {
        public const int CurrentSchemaVersion = 1, MaxGpuLutFramesPerTrack = 256;

        public int SchemaVersion = CurrentSchemaVersion;
        public AnimStableId LibraryId;
        public string SourceHash = string.Empty, SourceGeometryPath = string.Empty;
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

        [NonSerialized] private int[] _buckets, _dirLut;
        [NonSerialized] private int _bucketMask;
        [NonSerialized] private object _initLock;

        public int AtlasCount => Atlases?.Length ?? 0;
        public int ClipCount => Clips?.Length ?? 0;

        public bool TryGetAtlas(int index, out AnimAtlasBlob atlas)
        {
            if (Atlases != null && (uint)index < (uint)Atlases.Length) { atlas = Atlases[index]; return true; }
            atlas = default; return false;
        }

        public void EnsureIndices()
        {
            if (Volatile.Read(ref _buckets) != null && _dirLut != null) return;
            object gate = Volatile.Read(ref _initLock) ?? Interlocked.CompareExchange(ref _initLock, new object(), null) ?? _initLock;
            lock (gate)
            {
                if (Volatile.Read(ref _buckets) != null && _dirLut != null) return;
                BuildIndicesLocked();
            }
        }

        private void BuildIndicesLocked()
        {
            int n = ClipCount, cap = 8;
            while (cap < n * 2) cap <<= 1;
            int[] buckets = new int[cap], dirLut = new int[n * 8];
            int mask = cap - 1;
            Array.Fill(buckets, -1); Array.Fill(dirLut, -1);

            for (int i = 0; i < n; i++)
            {
                ref AnimClipBlob c = ref Clips[i];
                if (c.ClipId.IsValid)
                {
                    int slot = (int)(c.ClipId.Hash & (uint)mask);
                    for (int p = 0; p < cap; p++, slot = (slot + 1) & mask)
                    {
                        if (buckets[slot] < 0) { buckets[slot] = i; break; }
                        if (Clips[buckets[slot]].ClipId == c.ClipId) break;
                    }
                }
                int tEnd = Math.Min(Tracks.Length, c.TrackStart + c.TrackCount);
                double minDurSec = double.PositiveInfinity;
                for (int t = Math.Max(0, c.TrackStart); t < tEnd; t++)
                {
                    int d = (int)Tracks[t].Direction;
                    if ((uint)d < 8u && dirLut[i * 8 + d] < 0) dirLut[i * 8 + d] = t;
                    if (Tracks[t].TotalDurationMs > 0)
                    {
                        double dur = Tracks[t].TotalDurationMs / 1000d;
                        if (dur < minDurSec) minDurSec = dur;
                    }
                }
                if (double.IsFinite(minDurSec) && minDurSec > 0d) NormalizeClipMetadataEndTimes(in c, minDurSec);
                SortClipMarkersInPlace(in c);
            }
            for (int i = 0; i < n; i++)
            {
                Clips[i].EnterClipIndex = LookupClip(Clips[i].EnterClipId, buckets, mask);
                Clips[i].ExitClipIndex = LookupClip(Clips[i].ExitClipId, buckets, mask);
            }
            _bucketMask = mask; _dirLut = dirLut;
            Volatile.Write(ref _buckets, buckets);
        }

        private void NormalizeClipMetadataEndTimes(in AnimClipBlob clip, double minDurSec)
        {
            if (Markers != null && clip.MarkerCount > 0)
            {
                int mStart = Math.Max(0, clip.MarkerStart), mEnd = Math.Min(Markers.Length, mStart + clip.MarkerCount);
                for (int i = mStart; i < mEnd; i++)
                {
                    double t = Markers[i].TimeSeconds;
                    if (t > minDurSec && t <= minDurSec + AnimMath.EndTimeTolerance) Markers[i].TimeSeconds = minDurSec;
                }
            }
            if (Windows != null && clip.WindowCount > 0)
            {
                int wStart = Math.Max(0, clip.WindowStart), wEnd = Math.Min(Windows.Length, wStart + clip.WindowCount);
                for (int i = wStart; i < wEnd; i++)
                {
                    double s = Windows[i].StartSeconds, e = Windows[i].EndSeconds;
                    if (s > e) continue;
                    if (s > minDurSec && s <= minDurSec + AnimMath.EndTimeTolerance) Windows[i].StartSeconds = minDurSec;
                    if (e > minDurSec && e <= minDurSec + AnimMath.EndTimeTolerance) Windows[i].EndSeconds = minDurSec;
                }
            }
        }

        private void SortClipMarkersInPlace(in AnimClipBlob clip)
        {
            if (Markers == null || clip.MarkerCount <= 1) return;
            int start = Math.Max(0, clip.MarkerStart);
            int end = Math.Min(Markers.Length, start + clip.MarkerCount);
            for (int i = start + 1; i < end; i++)
            {
                AnimMarkerBlob key = Markers[i];
                int j = i - 1;
                while (j >= start && Markers[j].TimeSeconds > key.TimeSeconds)
                {
                    Markers[j + 1] = Markers[j];
                    j--;
                }
                Markers[j + 1] = key;
            }
        }

        public void InvalidateIndices() { Volatile.Write(ref _buckets, null); _dirLut = null; }

        public bool TryGetClipIndex(AnimStableId clipId, out int index)
        {
            if (!clipId.IsValid || ClipCount == 0) { index = -1; return false; }
            EnsureIndices();
            index = LookupClip(clipId, Volatile.Read(ref _buckets), _bucketMask);
            return index >= 0;
        }

        private int LookupClip(AnimStableId clipId, int[] buckets, int mask)
        {
            if (!clipId.IsValid || buckets == null || ClipCount == 0) return -1;
            int slot = (int)(clipId.Hash & (uint)mask);
            for (int p = 0; p < buckets.Length; p++, slot = (slot + 1) & mask)
            {
                int idx = buckets[slot];
                if (idx < 0) return -1;
                if (Clips[idx].ClipId == clipId) return idx;
            }
            return -1;
        }

        public float EvaluateClipCurve(int clipIndex, AnimStableId curveId, double timeSeconds, float fallback = 0f)
        {
            if (!curveId.IsValid || double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds)
                || Curves == null || CurveKeys == null || (uint)clipIndex >= (uint)ClipCount)
                return fallback;
            ref AnimClipBlob clip = ref Clips[clipIndex];
            int cEnd = Math.Min(Curves.Length, clip.CurveStart + clip.CurveCount);
            for (int c = Math.Max(0, clip.CurveStart); c < cEnd; c++)
            {
                ref AnimCurveBlob cv = ref Curves[c];
                if (cv.CurveId != curveId || cv.KeyCount <= 0) continue;
                int ks = Math.Max(0, cv.KeyStart), ke = Math.Min(CurveKeys.Length, ks + cv.KeyCount);
                if (ke <= ks) return fallback;
                float t = (float)timeSeconds;
                if (t <= CurveKeys[ks].TimeSeconds) return CurveKeys[ks].Value;
                if (t >= CurveKeys[ke - 1].TimeSeconds) return CurveKeys[ke - 1].Value;
                for (int k = ks; k + 1 < ke; k++)
                {
                    ref AnimCurveKeyBlob a = ref CurveKeys[k], b = ref CurveKeys[k + 1];
                    if (t >= a.TimeSeconds && t <= b.TimeSeconds)
                    {
                        if (a.Stepped || b.TimeSeconds <= a.TimeSeconds + 1e-6f) return a.Value;
                        return a.Value + (b.Value - a.Value) * ((t - a.TimeSeconds) / (b.TimeSeconds - a.TimeSeconds));
                    }
                }
                return CurveKeys[ke - 1].Value;
            }
            return fallback;
        }

        public bool TryGetTrackIndex(int clipIndex, AnimDirection8 dir, out int trackIndex)
        {
            trackIndex = -1;
            if ((uint)clipIndex >= (uint)ClipCount) return false;
            EnsureIndices();
            ref AnimClipBlob c = ref Clips[clipIndex];
            if (c.TrackCount <= 0) return false;
            if (c.DirectionMode == AnimDirectionMode.Single) { trackIndex = c.TrackStart; return (uint)trackIndex < (uint)Tracks.Length; }
            int idx = _dirLut[clipIndex * 8 + ((int)dir & 7)];
            if (idx < 0 && c.DirectionMode == AnimDirectionMode.Four) idx = _dirLut[clipIndex * 8 + ((int)AnimMath.CollapseToCardinal(dir) & 7)];
            trackIndex = idx;
            return idx >= 0;
        }

        public int FindFrameOffset(in AnimTrackBlob track, double clampedSeconds)
        {
            int count = track.FrameCount;
            if (count <= 1 || clampedSeconds <= 0d) return 0;
            if (clampedSeconds >= track.TotalDurationSeconds) return count - 1;
            double ms = clampedSeconds * 1000d + 1e-6d;
            int lo = 0, hi = count - 1;
            while (lo < hi) { int mid = lo + ((hi - lo) >> 1); if (ms < Frames[track.FrameStart + mid].EndTimeMs) hi = mid; else lo = mid + 1; }
            return lo;
        }

        public bool ClipHasMarker(int clipIndex, AnimStableId markerId)
        {
            if ((uint)clipIndex >= (uint)ClipCount) return false;
            ref AnimClipBlob c = ref Clips[clipIndex];
            int end = Math.Min(Markers.Length, c.MarkerStart + c.MarkerCount);
            for (int i = Math.Max(0, c.MarkerStart); i < end; i++) if (Markers[i].MarkerId == markerId) return true;
            return false;
        }

        public bool TryGetSocket(in AnimFrameBlob frame, AnimStableId socketId, out AnimSocketBlob socket)
        {
            int end = Math.Min(Sockets.Length, frame.SocketStart + frame.SocketCount);
            for (int i = Math.Max(0, frame.SocketStart); i < end; i++)
                if (Sockets[i].SocketId == socketId) { socket = Sockets[i]; return true; }
            socket = default; return false;
        }

        public bool IsGpuLutCompatible(out string reason)
        {
            int tc = Tracks?.Length ?? 0, fc = Frames?.Length ?? 0;
            if (tc == 0 || fc == 0) { reason = "GPU Frame-LUT 需要至少 1 条有效轨道和 1 帧。"; return false; }
            for (int t = 0; t < tc; t++)
            {
                ref AnimTrackBlob tr = ref Tracks[t];
                if (tr.FrameCount <= 0) { reason = $"轨道 {t} 帧序列为空。"; return false; }
                if (tr.FrameCount > MaxGpuLutFramesPerTrack)
                {
                    reason = $"轨道 {t} 帧数 {tr.FrameCount} 超过 GPU Frame-LUT 上限 {MaxGpuLutFramesPerTrack}。";
                    return false;
                }
                int fEnd = Math.Min(fc, tr.FrameStart + tr.FrameCount);
                for (int f = Math.Max(0, tr.FrameStart); f < fEnd; f++)
                {
                    if (Frames[f].HasCustomRect)
                    {
                        reason = $"帧 {f} 使用自定义裁剪 rect，与固定网格 GPU Frame-LUT 不兼容。";
                        return false;
                    }
                }
            }
            reason = string.Empty;
            return true;
        }

        public void BuildGpuFrameLut(out AnimGpuTrackDesc[] gpuTracks, out AnimGpuFrameEntry[] gpuFrames)
        {
            int tc = Tracks?.Length ?? 0, fc = Frames?.Length ?? 0;
            gpuTracks = new AnimGpuTrackDesc[tc];
            gpuFrames = new AnimGpuFrameEntry[fc];
            for (int i = 0; i < fc; i++)
                gpuFrames[i] = new AnimGpuFrameEntry { EndTimeSeconds = Frames[i].EndTimeMs / 1000f, CellCol = (uint)Math.Max(0, Frames[i].CellCol), CellRow = (uint)Math.Max(0, Frames[i].CellRow) };
            for (int c = 0; c < ClipCount; c++)
            {
                ref AnimClipBlob clip = ref Clips[c];
                uint loopBit = clip.LoopMode == AnimLoopMode.Loop ? 1u : 0u;
                int tEnd = Math.Min(tc, clip.TrackStart + clip.TrackCount);
                for (int t = Math.Max(0, clip.TrackStart); t < tEnd; t++)
                {
                    ref AnimTrackBlob tr = ref Tracks[t];
                    gpuTracks[t] = new AnimGpuTrackDesc { FrameStart = (uint)Math.Max(0, tr.FrameStart), FrameCount = (uint)Math.Max(0, tr.FrameCount), TotalDurationSeconds = (float)tr.TotalDurationSeconds, Flags = loopBit | (tr.MirrorX ? 2u : 0u) };
                    int fEnd = Math.Min(fc, tr.FrameStart + tr.FrameCount);
                    for (int f = Math.Max(0, tr.FrameStart); f < fEnd; f++) gpuFrames[f].AtlasIndex = (uint)Math.Max(0, tr.AtlasIndex);
                }
            }
        }
    }

    // ─────────────── 运行期采样与快照值类型（零 GC） ───────────────

    public readonly struct AnimSocketSample
    {
        public readonly AnimStableId SocketId; public readonly float X, Y, RotationDeg; public readonly bool Mirrored;
        public AnimSocketSample(AnimStableId id, float x, float y, float rot, bool mirrored) { SocketId = id; X = x; Y = y; RotationDeg = rot; Mirrored = mirrored; }
    }

    public readonly struct AnimMarkerHit
    {
        public readonly AnimStableId MarkerId, ClipId; public readonly double TimeSeconds; public readonly int FrameIndex; public readonly string Payload; public readonly uint ActionGeneration;
        public AnimMarkerHit(AnimStableId markerId, AnimStableId clipId, double timeSeconds, int frameIndex, string payload, uint actionGeneration = 0u)
        { MarkerId = markerId; ClipId = clipId; TimeSeconds = timeSeconds; FrameIndex = frameIndex; Payload = payload ?? string.Empty; ActionGeneration = actionGeneration; }
        public bool TryParseDirective(out AnimMarkerDirective directive) => AnimMarkerDirective.TryParse(MarkerId, Payload, out directive);
    }

    public readonly struct AnimSampleResult
    {
        public readonly AnimSampleStatus Status; public readonly AnimLayerKind ActiveLayer; public readonly AnimStableId ClipId;
        public readonly int ClipIndex, TrackIndex, FrameIndex, CellCol, CellRow, AtlasIndex;
        public readonly AnimDirection8 Direction; public readonly bool MirrorX, InvertNormalTangentX, HasSecondaryNormal;
        public readonly double NormalizedTime, ClipTimeSeconds; public readonly float RootDeltaX, RootDeltaY;
        public bool IsValidFrame => Status == AnimSampleStatus.Ok || Status == AnimSampleStatus.Placeholder;

        public AnimSampleResult(AnimSampleStatus status, AnimLayerKind layer, AnimStableId clipId, int clipIndex, int trackIndex,
            AnimDirection8 dir, int frameIndex, int col, int row, bool mirrorX, bool invertNormalX, double normTime, double clipTime,
            float rootDx, float rootDy, bool hasNormal, int atlasIndex = 0)
        {
            Status = status; ActiveLayer = layer; ClipId = clipId; ClipIndex = clipIndex; TrackIndex = trackIndex; Direction = dir;
            FrameIndex = frameIndex; CellCol = col; CellRow = row; MirrorX = mirrorX; InvertNormalTangentX = invertNormalX;
            NormalizedTime = normTime; ClipTimeSeconds = clipTime; RootDeltaX = rootDx; RootDeltaY = rootDy; HasSecondaryNormal = hasNormal; AtlasIndex = atlasIndex;
        }
        public static AnimSampleResult Missing(AnimSampleStatus status, AnimLayerKind layer, AnimStableId clipId, AnimDirection8 dir)
            => new AnimSampleResult(status, layer, clipId, -1, -1, dir, 0, 0, 0, false, false, 0d, 0d, 0f, 0f, false, 0);
    }

    public readonly struct AnimActionHandle : IEquatable<AnimActionHandle>
    {
        public static readonly AnimActionHandle Invalid = default;
        public readonly uint Generation; public readonly AnimStableId ClipId;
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
        public readonly AnimActionHandle Handle; public readonly AnimEndReason Reason;
        public AnimActionEndedNotice(AnimActionHandle handle, AnimEndReason reason) { Handle = handle; Reason = reason; }
    }

    public readonly struct AnimDebugSnapshot
    {
        public readonly AnimLayerKind ActiveLayer; public readonly AnimStableId BaseClipId, ActionClipId; public readonly AnimDirection8 Direction;
        public readonly int FrameIndex, ActiveSpeedLeaseCount, MissingLookupCount;
        public readonly double EffectiveSpeed, BaseClockSeconds, ActionClockSeconds;
        public readonly bool HasActiveAction, HasExternalOverride; public readonly AnimSampleStatus LastStatus;

        public AnimDebugSnapshot(AnimLayerKind activeLayer, AnimStableId baseClipId, AnimStableId actionClipId, AnimDirection8 dir, int frameIndex,
            double effSpeed, int speedLeases, bool hasAction, bool hasOverride, double baseClock, double actionClock, int missingCount, AnimSampleStatus lastStatus)
        {
            ActiveLayer = activeLayer; BaseClipId = baseClipId; ActionClipId = actionClipId; Direction = dir; FrameIndex = frameIndex;
            EffectiveSpeed = effSpeed; ActiveSpeedLeaseCount = speedLeases; HasActiveAction = hasAction; HasExternalOverride = hasOverride;
            BaseClockSeconds = baseClock; ActionClockSeconds = actionClock; MissingLookupCount = missingCount; LastStatus = lastStatus;
        }
    }

    public readonly struct AnimPlaybackSnapshot
    {
        public readonly AnimDirection8 Direction; public readonly AnimStableId BaseClipId, BaseActiveClipId, ActionClipId, ActionActiveClipId;
        public readonly byte BasePhase, ActionPhase; public readonly double BaseClockSeconds, ActionClockSeconds, ActionSpeed;
        public readonly bool HasAction, BaseJustEntered, ActionJustEntered; public readonly int ActionPriority;

        public AnimPlaybackSnapshot(AnimDirection8 dir, AnimStableId baseId, AnimStableId baseActiveId, byte basePhase, double baseClock,
            bool hasAction, AnimStableId actId, AnimStableId actActiveId, byte actPhase, int actPrio, double actSpeed, double actClock,
            bool baseJustEntered, bool actionJustEntered)
        {
            Direction = dir; BaseClipId = baseId; BaseActiveClipId = baseActiveId; BasePhase = basePhase; BaseClockSeconds = baseClock;
            HasAction = hasAction; ActionClipId = actId; ActionActiveClipId = actActiveId; ActionPhase = actPhase; ActionPriority = actPrio;
            ActionSpeed = actSpeed; ActionClockSeconds = actClock; BaseJustEntered = baseJustEntered; ActionJustEntered = actionJustEntered;
        }
    }
}
