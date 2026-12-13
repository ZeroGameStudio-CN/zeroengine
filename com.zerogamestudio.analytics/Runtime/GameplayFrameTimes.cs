using System;
using System.Collections.Generic;

namespace ZGS.Analytics
{
    /// <summary>Bounded cumulative gameplay samples. The caller decides which frames are gameplay.</summary>
    public sealed class GameplayFrameTimes
    {
        private const int MaxMs = 200;
        private readonly int[] histogram = new int[MaxMs + 1];
        private int count;
        private int over50;
        private int over100;
        private int over200;

        public void Reset()
        {
            Array.Clear(histogram, 0, histogram.Length);
            count = over50 = over100 = over200 = 0;
        }

        public void Record(float unscaledDeltaSeconds)
        {
            if (unscaledDeltaSeconds <= 0 || float.IsNaN(unscaledDeltaSeconds) ||
                float.IsInfinity(unscaledDeltaSeconds) || count == int.MaxValue)
                return;
            float ms = unscaledDeltaSeconds * 1000f;
            int bucket = ms >= MaxMs ? MaxMs : Math.Max(1, (int)Math.Ceiling(ms));
            histogram[bucket]++;
            count++;
            if (ms > 50f) over50++;
            if (ms > 100f) over100++;
            if (ms > MaxMs) over200++;
        }

        /// <summary>Snapshot the cumulative histogram without flushing it. No fields if no frames were sampled.</summary>
        public bool TryWriteTo(Dictionary<string, object> properties)
        {
            if (count == 0 || properties == null) return false;
            int p99 = Percentile(99);
            properties["sampled_frame_count"] = count;
            properties["frame_time_p95_ms"] = Percentile(95);
            properties["frame_time_p99_ms"] = p99;
            properties["fps_1pct_low"] = 1000f / p99;
            properties["long_frame_50ms_count"] = over50;
            properties["hitch_count_100ms"] = over100;
            properties["frame_time_over_200ms_count"] = over200;
            return true;
        }

        private int Percentile(int percent)
        {
            int target = (int)(((long)count * percent + 99) / 100);
            int cumulative = 0;
            for (int i = 1; i < histogram.Length; i++)
                if ((cumulative += histogram[i]) >= target) return i;
            return MaxMs;
        }
    }
}
