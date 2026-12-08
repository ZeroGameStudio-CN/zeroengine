using System.Collections.Generic;

namespace ZeroEngine.Device
{
    public enum DeviceLabel
    {
        Platform,
        FormFactor,
        DeviceModel,
        CpuModel,
        GpuModel,
        GpuVendor,
        GraphicsApi,
        OperatingSystemFamily
    }

    public enum DeviceMetric
    {
        LogicalCpuCount,
        CpuFrequencyMhz,
        SystemMemoryMb,
        GpuVendorId,
        GpuDeviceId,
        GpuMemoryMb,
        GraphicsShaderLevel,
        MaxTextureSize,
        ComputeShaders,
        Instancing
    }

    /// <summary>A read-only set of reported capabilities. An absent entry means unavailable.</summary>
    public sealed class DeviceCapabilities
    {
        private readonly Dictionary<DeviceLabel, string> labels;
        private readonly Dictionary<DeviceMetric, int> metrics;

        public DeviceCapabilities(
            IDictionary<DeviceLabel, string> labels = null,
            IDictionary<DeviceMetric, int> metrics = null)
        {
            this.labels = new Dictionary<DeviceLabel, string>();
            this.metrics = metrics == null
                ? new Dictionary<DeviceMetric, int>()
                : new Dictionary<DeviceMetric, int>(metrics);

            if (labels == null)
                return;

            foreach (var pair in labels)
            {
                if (!string.IsNullOrWhiteSpace(pair.Value))
                    this.labels.Add(pair.Key, pair.Value.Trim());
            }
        }

        public bool TryGetLabel(DeviceLabel label, out string value) => labels.TryGetValue(label, out value);
        public bool TryGetMetric(DeviceMetric metric, out int value) => metrics.TryGetValue(metric, out value);
    }
}
