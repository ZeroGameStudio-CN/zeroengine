using System;

namespace ZeroEngine.Animation.Core
{
    /// <summary>
    /// 精确区间事件采集器：采用严格半开区间 (prevTime, currTime]（入口 0 帧闭区间），
    /// 杜绝掉帧漏事件、暂停/倒拖重复发事件以及大 dt 多圈爆音。
    /// </summary>
    public static class AnimIntervalSampler
    {
        public static int CollectMarkersInInterval(
            AnimClipDef clip,
            double prevTime,
            double currTime,
            AnimLoopMode loopMode,
            double totalDuration,
            Span<AnimMarkerHit> buffer,
            bool includeZeroBoundary = false,
            int maxLoops = 1)
        {
            if (clip == null
                || clip.Markers.Count == 0
                || buffer.Length == 0
                || !IsFinite(totalDuration)
                || totalDuration <= 0d
                || !IsFinite(prevTime)
                || !IsFinite(currTime))
            {
                return 0;
            }

            // 倒拖（currTime < prevTime）不触发任何前进事件。
            if (currTime < prevTime)
            {
                return 0;
            }

            // 停留在同一时间戳时，仅在显式刚进入首帧 0 时允许触发 t == 0 标记。
            if (currTime == prevTime)
            {
                if (!includeZeroBoundary || currTime != 0d)
                {
                    return 0;
                }

                return EmitRange(clip, 0d, 0d, includeStart: true, buffer, 0);
            }

            if (loopMode != AnimLoopMode.Loop)
            {
                double clampedPrev = Clamp(prevTime, 0d, totalDuration);
                double clampedCurr = Clamp(currTime, 0d, totalDuration);
                if (clampedCurr < clampedPrev)
                {
                    return 0;
                }

                bool incStart = includeZeroBoundary && clampedPrev == 0d;
                if (clampedCurr == clampedPrev && !incStart)
                {
                    return 0;
                }

                return EmitRange(clip, clampedPrev, clampedCurr, incStart, buffer, 0);
            }

            // Loop 模式：计算跨圈次数并按 maxLoops 限流，避免卡顿后单帧触发数十次音效。
            int safeMaxLoops = maxLoops < 1 ? 1 : maxLoops;
            double delta = currTime - prevTime;
            double maxSpan = totalDuration * safeMaxLoops;
            if (delta > maxSpan)
            {
                prevTime = currTime - maxSpan;
                delta = maxSpan;
                includeZeroBoundary = false;
            }

            int written = 0;
            double cursor = prevTime;
            double remaining = delta;
            bool firstSegment = true;

            while (remaining > 0d && written < buffer.Length)
            {
                double localStart = WrapTime(cursor, totalDuration);
                double toCycleEnd = totalDuration - localStart;
                if (toCycleEnd <= 0d)
                {
                    toCycleEnd = totalDuration;
                    localStart = 0d;
                }

                bool incStart = firstSegment && includeZeroBoundary && localStart == 0d;
                if (remaining < toCycleEnd)
                {
                    double localEnd = localStart + remaining;
                    written = EmitRange(clip, localStart, localEnd, incStart, buffer, written);
                    break;
                }

                written = EmitRange(clip, localStart, totalDuration, incStart, buffer, written);
                cursor += toCycleEnd;
                remaining -= toCycleEnd;
                firstSegment = false;

                // 跨圈或恰好落于周期终点进入下一轮 0 点时，补采恰好位于 t == 0 的标记（下一帧从 (0, dt] 起步不会重复）。
                if (written < buffer.Length)
                {
                    written = EmitRange(clip, 0d, 0d, includeStart: true, buffer, written);
                }
            }

            return written;
        }

        private static int EmitRange(
            AnimClipDef clip,
            double start,
            double end,
            bool includeStart,
            Span<AnimMarkerHit> buffer,
            int offset)
        {
            var markers = clip.Markers;
            for (int i = 0; i < markers.Count && offset < buffer.Length; i++)
            {
                AnimMarkerDef marker = markers[i];
                double t = marker.TimeSeconds;
                bool afterStart = includeStart ? t >= start : t > start;
                if (afterStart && t <= end)
                {
                    buffer[offset++] = new AnimMarkerHit(
                        marker.MarkerId,
                        clip.ClipId,
                        marker.TimeSeconds,
                        marker.FrameIndex,
                        marker.Payload);
                }
            }

            return offset;
        }

        public static double WrapTime(double time, double duration)
        {
            if (duration <= 0d)
            {
                return 0d;
            }

            double wrapped = time % duration;
            if (wrapped < 0d)
            {
                wrapped += duration;
            }

            // 防止极小负零归一化为 duration。
            return wrapped >= duration ? 0d : wrapped;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
