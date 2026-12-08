using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Device.Unity
{
    /// <summary>Reads the capabilities reported by the current Unity Player or Editor.</summary>
    public static class UnityDeviceCapabilities
    {
        public static DeviceCapabilities Capture()
        {
            var labels = new Dictionary<DeviceLabel, string>();
            var metrics = new Dictionary<DeviceMetric, int>();

            AddLabel(labels, DeviceLabel.Platform, Application.platform.ToString());
            AddLabel(labels, DeviceLabel.OperatingSystemFamily, SystemInfo.operatingSystemFamily.ToString());
            AddLabel(labels, DeviceLabel.FormFactor, SystemInfo.deviceType.ToString());
            AddLabel(labels, DeviceLabel.DeviceModel, SystemInfo.deviceModel);
            AddLabel(labels, DeviceLabel.CpuModel, SystemInfo.processorType);
            AddPositiveMetric(metrics, DeviceMetric.LogicalCpuCount, SystemInfo.processorCount);
            AddPositiveMetric(metrics, DeviceMetric.CpuFrequencyMhz, SystemInfo.processorFrequency);
            AddPositiveMetric(metrics, DeviceMetric.SystemMemoryMb, SystemInfo.systemMemorySize);

            var graphicsApi = SystemInfo.graphicsDeviceType;
            AddLabel(labels, DeviceLabel.GraphicsApi, graphicsApi.ToString());
            if (graphicsApi != GraphicsDeviceType.Null)
            {
                AddLabel(labels, DeviceLabel.GpuModel, SystemInfo.graphicsDeviceName);
                AddLabel(labels, DeviceLabel.GpuVendor, SystemInfo.graphicsDeviceVendor);
                AddPositiveMetric(metrics, DeviceMetric.GpuVendorId, SystemInfo.graphicsDeviceVendorID);
                AddPositiveMetric(metrics, DeviceMetric.GpuDeviceId, SystemInfo.graphicsDeviceID);
                AddPositiveMetric(metrics, DeviceMetric.GpuMemoryMb, SystemInfo.graphicsMemorySize);
                AddPositiveMetric(metrics, DeviceMetric.GraphicsShaderLevel, SystemInfo.graphicsShaderLevel);
                AddPositiveMetric(metrics, DeviceMetric.MaxTextureSize, SystemInfo.maxTextureSize);
                metrics.Add(DeviceMetric.ComputeShaders, SystemInfo.supportsComputeShaders ? 1 : 0);
                metrics.Add(DeviceMetric.Instancing, SystemInfo.supportsInstancing ? 1 : 0);
            }

            return new DeviceCapabilities(labels, metrics);
        }

        private static void AddLabel(Dictionary<DeviceLabel, string> labels, DeviceLabel key, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            string trimmed = value.Trim();
            if (!string.Equals(trimmed, SystemInfo.unsupportedIdentifier, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                labels.Add(key, trimmed);
            }
        }

        private static void AddPositiveMetric(Dictionary<DeviceMetric, int> metrics, DeviceMetric key, int value)
        {
            if (value > 0)
                metrics.Add(key, value);
        }
    }
}
