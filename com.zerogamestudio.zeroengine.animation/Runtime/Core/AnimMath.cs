using System;

namespace ZeroEngine.Animation.Core
{
    /// <summary>纯 C# 方向滞回解析器与高精度区间事件/窗口采样器（零 GC）。</summary>
    public static class AnimMath
    {
        public const int MaxLoopsPerAdvance = 16;
        private const double TimeEpsilon = 1e-9d;

        public static AnimDirection8 CollapseToCardinal(AnimDirection8 d) => d switch
        {
            AnimDirection8.NorthEast => AnimDirection8.East,
            AnimDirection8.SouthEast => AnimDirection8.East,
            AnimDirection8.SouthWest => AnimDirection8.West,
            AnimDirection8.NorthWest => AnimDirection8.West,
            _ => d
        };

        public static AnimDirection8 ResolveDirection(
            float x, float y, AnimDirectionMode mode, bool hasCurrent, AnimDirection8 current,
            float fourDirTieBand = 0.093f, AnimFourDirectionTieBreak tieBreak = AnimFourDirectionTieBreak.Vertical)
        {
            if (mode == AnimDirectionMode.Single) return AnimDirection8.South;
            float sqr = x * x + y * y;
            if (float.IsNaN(sqr) || float.IsInfinity(sqr) || sqr <= 1e-8f) return hasCurrent ? current : AnimDirection8.South;
            float invLen = 1f / (float)Math.Sqrt(sqr);
            float nx = x * invLen, ny = y * invLen;

            if (mode == AnimDirectionMode.Eight)
            {
                double deg = Math.Atan2(nx, ny) * (180d / Math.PI);
                if (deg < 0d) deg += 360d;
                return (AnimDirection8)(((int)Math.Floor((deg + 22.5d) / 45d)) & 7);
            }

            float ax = Math.Abs(nx), ay = Math.Abs(ny);
            float band = float.IsNaN(fourDirTieBand) || fourDirTieBand < 0f ? 0f : fourDirTieBand;
            if (Math.Abs(ax - ay) <= band)
            {
                if (hasCurrent)
                {
                    AnimDirection8 c = CollapseToCardinal(current);
                    if (c == AnimDirection8.East || c == AnimDirection8.West)
                        return nx >= 0f ? AnimDirection8.East : AnimDirection8.West;
                    return ny >= 0f ? AnimDirection8.North : AnimDirection8.South;
                }
                return tieBreak == AnimFourDirectionTieBreak.Horizontal
                    ? (nx >= 0f ? AnimDirection8.East : AnimDirection8.West)
                    : (ny >= 0f ? AnimDirection8.North : AnimDirection8.South);
            }
            return ax > ay
                ? (nx >= 0f ? AnimDirection8.East : AnimDirection8.West)
                : (ny >= 0f ? AnimDirection8.North : AnimDirection8.South);
        }

        public static double WrapTime(double timeSeconds, double durationSeconds)
        {
            if (durationSeconds <= 0d || double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds)) return 0d;
            double m = timeSeconds % durationSeconds;
            return m < 0d ? m + durationSeconds : m;
        }

        public static int CollectMarkers(
            AnimLibraryBlob lib, int clipIndex, double prevTime, double nextTime, double duration,
            bool includeStart, Span<AnimMarkerHit> output, int writeOffset = 0)
        {
            if (lib == null || duration <= 0d || output.IsEmpty || writeOffset >= output.Length) return 0;
            ref AnimClipBlob clip = ref lib.Clips[clipIndex];
            if (clip.MarkerCount <= 0 || double.IsNaN(prevTime) || double.IsNaN(nextTime) || double.IsInfinity(prevTime) || double.IsInfinity(nextTime))
                return 0;
            double delta = nextTime - prevTime;
            if (delta < 0d) return 0;

            int written = 0;
            if (clip.LoopMode != AnimLoopMode.Loop)
            {
                double a = Math.Max(0d, Math.Min(prevTime, duration));
                double b = Math.Max(0d, Math.Min(nextTime, duration));
                if (delta == 0d && !includeStart) return 0;
                CollectSegment(lib, in clip, a, b, includeStart, output, writeOffset, ref written);
                return written;
            }

            if (delta == 0d)
            {
                if (!includeStart) return 0;
                double w = WrapTime(prevTime, duration);
                CollectSegment(lib, in clip, w, w, true, output, writeOffset, ref written);
                return written;
            }

            double startWrap = WrapTime(prevTime, duration);
            double remaining = delta;
            if (includeStart) CollectSegment(lib, in clip, startWrap, startWrap, true, output, writeOffset, ref written);

            double cursor = startWrap;
            int loops = 0;
            while (remaining > TimeEpsilon && loops < MaxLoopsPerAdvance && writeOffset + written < output.Length)
            {
                double toEnd = duration - cursor;
                if (remaining < toEnd - TimeEpsilon)
                {
                    CollectSegment(lib, in clip, cursor, cursor + remaining, false, output, writeOffset, ref written);
                    break;
                }
                CollectSegment(lib, in clip, cursor, duration, false, output, writeOffset, ref written);
                remaining -= toEnd;
                cursor = 0d;
                loops++;
                if (remaining >= -TimeEpsilon) CollectSegment(lib, in clip, 0d, 0d, true, output, writeOffset, ref written);
            }
            return written;
        }

        public static bool IsWindowOverlapping(
            AnimLibraryBlob lib, int clipIndex, AnimStableId windowId, double prevTime, double nextTime, double duration, bool includeStart)
            => TryGetWindowOverlapTime(lib, clipIndex, windowId, prevTime, nextTime, duration, includeStart, out _);

        /// <summary>检测窗口与区间是否相交，并返回窗口在本步内最早触发时刻（用于取消窗截断窗后幽灵事件）。</summary>
        public static bool TryGetWindowOverlapTime(
            AnimLibraryBlob lib, int clipIndex, AnimStableId windowId, double prevTime, double nextTime, double duration, bool includeStart, out double triggerTime)
        {
            triggerTime = nextTime;
            if (lib == null || !windowId.IsValid || duration <= 0d) return false;
            ref AnimClipBlob clip = ref lib.Clips[clipIndex];
            if (clip.WindowCount <= 0) return false;
            double delta = nextTime - prevTime;
            if (delta < 0d) return false;
            if (clip.LoopMode != AnimLoopMode.Loop)
            {
                double a = Math.Max(0d, Math.Min(prevTime, duration));
                double b = Math.Max(0d, Math.Min(nextTime, duration));
                return TryOverlapsSegment(lib, in clip, windowId, a, b, includeStart, out triggerTime);
            }
            double startW = WrapTime(prevTime, duration);
            if (delta >= duration - TimeEpsilon)
            {
                if (TryOverlapsSegment(lib, in clip, windowId, startW, duration, includeStart, out double t0)) { triggerTime = prevTime + (t0 - startW); return true; }
                if (TryOverlapsSegment(lib, in clip, windowId, 0d, duration, true, out double t1)) { triggerTime = prevTime + (duration - startW) + t1; return true; }
                return false;
            }
            if (startW + delta <= duration + TimeEpsilon)
            {
                if (TryOverlapsSegment(lib, in clip, windowId, startW, Math.Min(duration, startW + delta), includeStart, out double t0))
                { triggerTime = prevTime + (t0 - startW); return true; }
                return false;
            }
            if (TryOverlapsSegment(lib, in clip, windowId, startW, duration, includeStart, out double tA))
            { triggerTime = prevTime + (tA - startW); return true; }
            if (TryOverlapsSegment(lib, in clip, windowId, 0d, WrapTime(startW + delta, duration), true, out double tB))
            { triggerTime = prevTime + (duration - startW) + tB; return true; }
            return false;
        }

        private static bool TryOverlapsSegment(AnimLibraryBlob lib, in AnimClipBlob clip, AnimStableId id, double a, double b, bool includeA, out double earliest)
        {
            earliest = b;
            bool found = false;
            int end = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < end; i++)
            {
                ref AnimWindowBlob w = ref lib.Windows[i];
                if (w.WindowId != id) continue;
                bool ok = includeA
                    ? (w.EndSeconds >= a - TimeEpsilon && w.StartSeconds <= b + TimeEpsilon)
                    : (w.EndSeconds > a + TimeEpsilon && w.StartSeconds <= b + TimeEpsilon);
                if (ok)
                {
                    double enter = Math.Max(a, w.StartSeconds);
                    if (!found || enter < earliest) { earliest = enter; found = true; }
                }
            }
            return found;
        }

        public static bool IsWindowActiveAt(AnimLibraryBlob lib, int clipIndex, AnimStableId windowId, double localTime)
        {
            if (lib == null || !windowId.IsValid) return false;
            ref AnimClipBlob clip = ref lib.Clips[clipIndex];
            int end = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < end; i++)
                if (lib.Windows[i].WindowId == windowId && lib.Windows[i].Contains(localTime)) return true;
            return false;
        }

        private static void CollectSegment(
            AnimLibraryBlob lib, in AnimClipBlob clip, double a, double b, bool includeA,
            Span<AnimMarkerHit> output, int baseOff, ref int written)
        {
            int end = Math.Min(lib.Markers.Length, clip.MarkerStart + clip.MarkerCount);
            for (int i = Math.Max(0, clip.MarkerStart); i < end && baseOff + written < output.Length; i++)
            {
                ref AnimMarkerBlob m = ref lib.Markers[i];
                double t = m.TimeSeconds;
                bool hit = includeA
                    ? (t >= a - TimeEpsilon && t <= b + TimeEpsilon)
                    : (t > a + TimeEpsilon && t <= b + TimeEpsilon);
                if (hit) output[baseOff + written++] = new AnimMarkerHit(m.MarkerId, clip.ClipId, t, m.FrameIndex, m.Payload);
            }
        }

        private static bool OverlapsSegment(AnimLibraryBlob lib, in AnimClipBlob clip, AnimStableId id, double a, double b, bool includeA)
        {
            int end = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < end; i++)
            {
                ref AnimWindowBlob w = ref lib.Windows[i];
                if (w.WindowId != id) continue;
                bool ok = includeA
                    ? (w.EndSeconds >= a - TimeEpsilon && w.StartSeconds <= b + TimeEpsilon)
                    : (w.EndSeconds > a + TimeEpsilon && w.StartSeconds <= b + TimeEpsilon);
                if (ok) return true;
            }
            return false;
        }
    }
}
