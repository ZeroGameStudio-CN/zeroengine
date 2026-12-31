using System;

namespace ZeroEngine.Animation.Core
{
    /// <summary>纯 C# 方向滞回解析器与高精度区间事件/窗口采样器（零 GC）。</summary>
    public static class AnimMath
    {
        public const int MaxLoopsPerAdvance = 16;
        internal const double TimeEpsilon = 1e-9d;
        internal const double EndTimeTolerance = 1e-6d;

        public static AnimDirection8 CollapseToCardinal(AnimDirection8 d) => d switch
        {
            AnimDirection8.NorthEast or AnimDirection8.SouthEast => AnimDirection8.East,
            AnimDirection8.SouthWest or AnimDirection8.NorthWest => AnimDirection8.West,
            _ => d
        };

        public static AnimDirection8 ResolveDirection(
            float x, float y, AnimDirectionMode mode, bool hasCurrent, AnimDirection8 current,
            float fourDirTieBand = 0.093f, AnimFourDirectionTieBreak tieBreak = AnimFourDirectionTieBreak.Vertical)
        {
            if (mode == AnimDirectionMode.Single) return AnimDirection8.South;
            float sqr = x * x + y * y;
            if (float.IsNaN(sqr) || float.IsInfinity(sqr) || sqr <= 1e-8f) return hasCurrent ? current : AnimDirection8.South;
            float inv = 1f / (float)Math.Sqrt(sqr);
            float nx = x * inv, ny = y * inv;

            if (mode == AnimDirectionMode.Eight)
            {
                double deg = Math.Atan2(nx, ny) * (180d / Math.PI);
                return (AnimDirection8)(((int)Math.Floor(((deg < 0d ? deg + 360d : deg) + 22.5d) / 45d)) & 7);
            }

            float ax = Math.Abs(nx), ay = Math.Abs(ny);
            float band = float.IsNaN(fourDirTieBand) || fourDirTieBand < 0f ? 0f : fourDirTieBand;
            bool preferHorizontal = Math.Abs(ax - ay) <= band
                ? (hasCurrent ? CollapseToCardinal(current) is AnimDirection8.East or AnimDirection8.West : tieBreak == AnimFourDirectionTieBreak.Horizontal)
                : ax > ay;
            return preferHorizontal ? (nx >= 0f ? AnimDirection8.East : AnimDirection8.West) : (ny >= 0f ? AnimDirection8.North : AnimDirection8.South);
        }

        public static double WrapTime(double timeSeconds, double durationSeconds)
        {
            if (durationSeconds <= 0d || double.IsNaN(timeSeconds) || double.IsInfinity(timeSeconds)) return 0d;
            double m = timeSeconds % durationSeconds;
            if (m < 0d) m += durationSeconds;
            return m >= durationSeconds - TimeEpsilon ? 0d : m;
        }

        public static int CollectMarkers(
            AnimLibraryBlob lib, int clipIndex, double prevTime, double nextTime, double duration,
            bool includeStart, Span<AnimMarkerHit> output, int writeOffset = 0, uint actionGeneration = 0u)
        {
            if (lib == null || duration <= 0d || output.IsEmpty || writeOffset >= output.Length || (uint)clipIndex >= (uint)lib.ClipCount) return 0;
            lib.EnsureIndices();
            ref AnimClipBlob clip = ref lib.Clips[clipIndex];
            double delta = nextTime - prevTime;
            if (clip.MarkerCount <= 0 || double.IsNaN(delta) || double.IsInfinity(delta) || delta < 0d) return 0;

            int written = 0;
            if (clip.LoopMode != AnimLoopMode.Loop)
            {
                if (delta == 0d && !includeStart) return 0;
                CollectSegment(lib, in clip, Math.Clamp(prevTime, 0d, duration), Math.Clamp(nextTime, 0d, duration), duration, includeStart, output, writeOffset, ref written, actionGeneration);
                return written;
            }

            double startWrap = WrapTime(prevTime, duration);
            if (includeStart) CollectSegment(lib, in clip, startWrap, startWrap, duration, true, output, writeOffset, ref written, actionGeneration);
            if (delta == 0d) return written;

            double cursor = startWrap, remaining = delta;
            for (int loops = 0; remaining > TimeEpsilon && loops < MaxLoopsPerAdvance && writeOffset + written < output.Length; loops++)
            {
                double toEnd = duration - cursor;
                if (remaining < toEnd - TimeEpsilon) { CollectSegment(lib, in clip, cursor, cursor + remaining, duration, false, output, writeOffset, ref written, actionGeneration); break; }
                CollectSegment(lib, in clip, cursor, duration, duration, false, output, writeOffset, ref written, actionGeneration);
                remaining -= toEnd; cursor = 0d;
                if (remaining >= -TimeEpsilon) CollectSegment(lib, in clip, 0d, 0d, duration, true, output, writeOffset, ref written, actionGeneration);
            }
            return written;
        }

        public static bool IsWindowOverlapping(AnimLibraryBlob lib, int clipIndex, AnimStableId windowId, double prevTime, double nextTime, double duration, bool includeStart)
            => TryGetWindowOverlapTime(lib, clipIndex, windowId, prevTime, nextTime, duration, includeStart, out _);

        public static bool TryGetWindowOverlapTime(
            AnimLibraryBlob lib, int clipIndex, AnimStableId windowId, double prevTime, double nextTime, double duration, bool includeStart, out double triggerTime)
        {
            triggerTime = nextTime;
            if (lib == null || !windowId.IsValid || duration <= 0d || (uint)clipIndex >= (uint)lib.ClipCount) return false;
            lib.EnsureIndices();
            ref AnimClipBlob clip = ref lib.Clips[clipIndex];
            double delta = nextTime - prevTime;
            if (clip.WindowCount <= 0 || double.IsNaN(delta) || double.IsInfinity(delta) || delta < 0d) return false;

            if (clip.LoopMode != AnimLoopMode.Loop)
                return TryOverlapsSegment(lib, in clip, windowId, Math.Clamp(prevTime, 0d, duration), Math.Clamp(nextTime, 0d, duration), duration, includeStart, out triggerTime);

            double startW = WrapTime(prevTime, duration);
            double firstEnd = Math.Min(duration, startW + delta);
            if (TryOverlapsSegment(lib, in clip, windowId, startW, firstEnd, duration, includeStart, out double t0))
            { triggerTime = prevTime + (t0 - startW); return true; }

            if (delta >= duration - TimeEpsilon || startW + delta >= duration - TimeEpsilon)
            {
                double secondEnd = delta >= duration - TimeEpsilon ? duration : Math.Max(0d, startW + delta - duration);
                if (TryOverlapsSegment(lib, in clip, windowId, 0d, secondEnd, duration, true, out double t1))
                { triggerTime = prevTime + Math.Max(0d, duration - startW) + t1; return true; }
            }
            return false;
        }

        public static bool IsWindowActiveAt(AnimLibraryBlob lib, int clipIndex, AnimStableId windowId, double localTime)
        {
            if (lib == null || !windowId.IsValid || (uint)clipIndex >= (uint)lib.ClipCount) return false;
            lib.EnsureIndices();
            ref AnimClipBlob clip = ref lib.Clips[clipIndex];
            int end = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < end; i++)
                if (lib.Windows[i].WindowId == windowId && lib.Windows[i].Contains(localTime)) return true;
            return false;
        }

        private static bool TryOverlapsSegment(AnimLibraryBlob lib, in AnimClipBlob clip, AnimStableId id, double a, double b, double duration, bool includeA, out double earliest)
        {
            earliest = b;
            bool found = false;
            double upper = b + TimeEpsilon;
            int end = Math.Min(lib.Windows.Length, clip.WindowStart + clip.WindowCount);
            for (int i = Math.Max(0, clip.WindowStart); i < end; i++)
            {
                ref AnimWindowBlob w = ref lib.Windows[i];
                if (w.WindowId != id) continue;
                double wStart = (w.StartSeconds > duration && w.StartSeconds <= duration + EndTimeTolerance) ? duration : w.StartSeconds;
                double wEnd = (w.EndSeconds > duration && w.EndSeconds <= duration + EndTimeTolerance) ? duration : w.EndSeconds;
                bool ok = includeA ? (wEnd >= a - TimeEpsilon && wStart <= upper) : (wEnd > a + TimeEpsilon && wStart <= upper);
                if (!ok) continue;
                double enter = Math.Clamp(Math.Max(a, wStart), a, b);
                if (!found || enter < earliest) { earliest = enter; found = true; }
            }
            return found;
        }

        private static void CollectSegment(AnimLibraryBlob lib, in AnimClipBlob clip, double a, double b, double duration, bool includeA, Span<AnimMarkerHit> output, int baseOff, ref int written, uint actionGeneration)
        {
            double upper = b + TimeEpsilon;
            int end = Math.Min(lib.Markers.Length, clip.MarkerStart + clip.MarkerCount);
            for (int i = Math.Max(0, clip.MarkerStart); i < end && baseOff + written < output.Length; i++)
            {
                ref AnimMarkerBlob m = ref lib.Markers[i];
                double t = (m.TimeSeconds > duration && m.TimeSeconds <= duration + EndTimeTolerance) ? duration : m.TimeSeconds;
                bool hit = includeA ? (t >= a - TimeEpsilon && t <= upper) : (t > a + TimeEpsilon && t <= upper);
                if (hit) output[baseOff + written++] = new AnimMarkerHit(m.MarkerId, clip.ClipId, t, m.FrameIndex, m.Payload, actionGeneration);
            }
        }
    }
}
