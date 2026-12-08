using System;

namespace ZeroEngine.Device
{
    public enum DeviceScoreAxis
    {
        Cpu,
        Gpu,
        Memory
    }

    public enum DeviceLabelMatch
    {
        Exact,
        Prefix
    }

    public enum DeviceMetricComparison
    {
        AtLeast,
        AtMost,
        Equal
    }

    [Serializable]
    public struct DeviceLabelCondition
    {
        public DeviceLabel Label;
        public DeviceLabelMatch Match;
        public string Value;

        internal bool Matches(DeviceCapabilities capabilities)
        {
            if (string.IsNullOrWhiteSpace(Value) || !capabilities.TryGetLabel(Label, out var reported))
                return false;

            string expected = Value.Trim();
            return Match switch
            {
                DeviceLabelMatch.Exact => string.Equals(reported, expected, StringComparison.OrdinalIgnoreCase),
                DeviceLabelMatch.Prefix => reported.StartsWith(expected, StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }
    }

    [Serializable]
    public struct DeviceMetricCondition
    {
        public DeviceMetric Metric;
        public DeviceMetricComparison Comparison;
        public int Value;

        internal bool Matches(DeviceCapabilities capabilities)
        {
            if (!capabilities.TryGetMetric(Metric, out int reported))
                return false;

            return Comparison switch
            {
                DeviceMetricComparison.AtLeast => reported >= Value,
                DeviceMetricComparison.AtMost => reported <= Value,
                DeviceMetricComparison.Equal => reported == Value,
                _ => false
            };
        }
    }

    [Serializable]
    public sealed class DeviceScoreRule
    {
        public DeviceScoreAxis Axis;
        public DeviceLabelCondition[] Labels = Array.Empty<DeviceLabelCondition>();
        public DeviceMetricCondition[] Metrics = Array.Empty<DeviceMetricCondition>();
        public float Score;

        internal bool Matches(DeviceCapabilities capabilities)
        {
            if (Labels != null)
            {
                foreach (var condition in Labels)
                {
                    if (!condition.Matches(capabilities))
                        return false;
                }
            }

            if (Metrics != null)
            {
                foreach (var condition in Metrics)
                {
                    if (!condition.Matches(capabilities))
                        return false;
                }
            }

            return true;
        }
    }

    [Serializable]
    public struct DevicePerformanceTier
    {
        public string Id;
        public float MinimumScore;
        public float Factor;
    }

    public sealed class DevicePerformanceRating
    {
        internal DevicePerformanceRating(
            float? cpu, float? gpu, float? memory, float fallback, float score, DevicePerformanceTier? tier)
        {
            MatchedCpuScore = cpu;
            MatchedGpuScore = gpu;
            MatchedMemoryScore = memory;
            CpuScore = cpu ?? fallback;
            GpuScore = gpu ?? fallback;
            MemoryScore = memory ?? fallback;
            Score = score;
            TierId = tier?.Id;
            Factor = tier?.Factor ?? score;
        }

        public float? MatchedCpuScore { get; }
        public float? MatchedGpuScore { get; }
        public float? MatchedMemoryScore { get; }
        public float CpuScore { get; }
        public float GpuScore { get; }
        public float MemoryScore { get; }
        public float Score { get; }
        public string TierId { get; }
        public float Factor { get; }
    }

    /// <summary>Ordered scoring rules and weights supplied by the consuming project.</summary>
    [Serializable]
    public sealed class DevicePerformanceProfile
    {
        public DeviceScoreRule[] Rules = Array.Empty<DeviceScoreRule>();
        public float CpuWeight = 1f;
        public float GpuWeight = 1f;
        public float MemoryWeight = 1f;
        public float UnknownScore;
        public DevicePerformanceTier[] Tiers = Array.Empty<DevicePerformanceTier>();

        public DevicePerformanceRating Evaluate(DeviceCapabilities capabilities)
        {
            if (capabilities == null)
                throw new ArgumentNullException(nameof(capabilities));

            float fallback = IsNormalized(UnknownScore) ? UnknownScore : 0f;
            float? cpuScore = FindScore(DeviceScoreAxis.Cpu, capabilities);
            float? gpuScore = FindScore(DeviceScoreAxis.Gpu, capabilities);
            float? memoryScore = FindScore(DeviceScoreAxis.Memory, capabilities);

            double cpuWeight = ValidWeight(CpuWeight);
            double gpuWeight = ValidWeight(GpuWeight);
            double memoryWeight = ValidWeight(MemoryWeight);
            double totalWeight = cpuWeight + gpuWeight + memoryWeight;
            float score = totalWeight > 0
                ? (float)(((cpuScore ?? fallback) * cpuWeight +
                           (gpuScore ?? fallback) * gpuWeight +
                           (memoryScore ?? fallback) * memoryWeight) / totalWeight)
                : fallback;

            return new DevicePerformanceRating(cpuScore, gpuScore, memoryScore, fallback, score, FindTier(score));
        }

        private float? FindScore(DeviceScoreAxis axis, DeviceCapabilities capabilities)
        {
            if (Rules != null)
            {
                foreach (var rule in Rules)
                {
                    if (rule != null && rule.Axis == axis && IsNormalized(rule.Score) && rule.Matches(capabilities))
                        return rule.Score;
                }
            }

            return null;
        }

        private DevicePerformanceTier? FindTier(float score)
        {
            DevicePerformanceTier? selected = null;
            if (Tiers == null)
                return selected;

            foreach (var tier in Tiers)
            {
                if (!string.IsNullOrWhiteSpace(tier.Id) && IsNormalized(tier.MinimumScore) &&
                    IsNormalized(tier.Factor) && tier.MinimumScore <= score &&
                    (!selected.HasValue || tier.MinimumScore > selected.Value.MinimumScore))
                {
                    selected = tier;
                }
            }

            return selected;
        }

        private static bool IsNormalized(float value) => value >= 0f && value <= 1f;

        private static double ValidWeight(float value) => value > 0f && !float.IsInfinity(value) ? value : 0d;
    }
}
