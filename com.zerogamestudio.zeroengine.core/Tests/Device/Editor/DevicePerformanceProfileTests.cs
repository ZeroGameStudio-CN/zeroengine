using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Device.Unity;

namespace ZeroEngine.Device.Tests
{
    public class DevicePerformanceProfileTests
    {
        [Test]
        public void MatchingUsesExactIdentifiersAndAllConditionsBeforeFamilyFallback()
        {
            var profile = new DevicePerformanceProfile
            {
                Rules = new[]
                {
                    new DeviceScoreRule
                    {
                        Axis = DeviceScoreAxis.Gpu,
                        Labels = new[] { Exact(DeviceLabel.Platform, "WindowsPlayer") },
                        Metrics = new[] { Equal(DeviceMetric.GpuVendorId, 0x10DE), Equal(DeviceMetric.GpuDeviceId, 123) },
                        Score = 0.9f
                    },
                    new DeviceScoreRule
                    {
                        Axis = DeviceScoreAxis.Gpu,
                        Labels = new[]
                        {
                            new DeviceLabelCondition { Label = DeviceLabel.GpuModel, Match = DeviceLabelMatch.Prefix, Value = "Example Family" }
                        },
                        Score = 0.5f
                    }
                }
            };

            var labels = new Dictionary<DeviceLabel, string>
            {
                { DeviceLabel.Platform, " windowsplayer " },
                { DeviceLabel.GpuModel, "example family GPU" }
            };
            var metrics = new Dictionary<DeviceMetric, int>
            {
                { DeviceMetric.GpuVendorId, 0x10DE },
                { DeviceMetric.GpuDeviceId, 123 }
            };

            var desktop = new DeviceCapabilities(labels, metrics);
            metrics[DeviceMetric.GpuDeviceId] = 124;
            var sibling = new DeviceCapabilities(labels, metrics);
            labels[DeviceLabel.Platform] = "Android";
            metrics[DeviceMetric.GpuDeviceId] = 123;
            var phone = new DeviceCapabilities(labels, metrics);

            Assert.That(profile.Evaluate(desktop).GpuScore, Is.EqualTo(0.9f));
            Assert.That(profile.Evaluate(sibling).GpuScore, Is.EqualTo(0.5f));
            Assert.That(profile.Evaluate(phone).GpuScore, Is.EqualTo(0.5f));
        }

        [TestCase("iPhonePlayer", "Handheld", "Apple Device", 0.8f)]
        [TestCase("Android", "Handheld", "Android Device", 0.6f)]
        [TestCase("LinuxPlayer", "Desktop", "Handheld PC", 0.7f)]
        [TestCase("PS5", "Console", "Console", 0.9f)]
        [TestCase("WebGLPlayer", "Unknown", "Unclassified", 0f)]
        public void UsesPlatformAndFormFactorWithoutGpuIdentifiers(
            string platform, string formFactor, string model, float expected)
        {
            var profile = new DevicePerformanceProfile
            {
                GpuWeight = 0f,
                MemoryWeight = 0f,
                Rules = new[]
                {
                    ModelRule("iPhonePlayer", "Handheld", "Apple Device", 0.8f),
                    ModelRule("Android", "Handheld", "Android Device", 0.6f),
                    ModelRule("LinuxPlayer", "Desktop", "Handheld PC", 0.7f),
                    ModelRule("PS5", "Console", "Console", 0.9f)
                }
            };
            var capabilities = new DeviceCapabilities(new Dictionary<DeviceLabel, string>
            {
                { DeviceLabel.Platform, platform },
                { DeviceLabel.FormFactor, formFactor },
                { DeviceLabel.DeviceModel, model }
            });

            Assert.That(profile.Evaluate(capabilities).Score, Is.EqualTo(expected).Within(0.0001f));
        }

        [Test]
        public void MissingMetricDoesNotMatchUpperBoundAndKeepsItsConfiguredWeight()
        {
            var profile = new DevicePerformanceProfile
            {
                CpuWeight = 2f,
                GpuWeight = 1f,
                MemoryWeight = 1f,
                UnknownScore = 0.2f,
                Rules = new[]
                {
                    new DeviceScoreRule
                    {
                        Axis = DeviceScoreAxis.Cpu,
                        Metrics = new[] { Equal(DeviceMetric.LogicalCpuCount, 8) },
                        Score = 1f
                    },
                    new DeviceScoreRule
                    {
                        Axis = DeviceScoreAxis.Gpu,
                        Metrics = new[]
                        {
                            new DeviceMetricCondition { Metric = DeviceMetric.GpuMemoryMb, Comparison = DeviceMetricComparison.AtMost, Value = 1024 }
                        },
                        Score = 0.6f
                    },
                    new DeviceScoreRule
                    {
                        Axis = DeviceScoreAxis.Memory,
                        Metrics = new[] { Equal(DeviceMetric.SystemMemoryMb, 8192) },
                        Score = 0.6f
                    }
                }
            };

            var capabilities = new DeviceCapabilities(metrics: new Dictionary<DeviceMetric, int>
            {
                { DeviceMetric.LogicalCpuCount, 8 },
                { DeviceMetric.SystemMemoryMb, 8192 }
            });
            DevicePerformanceRating rating = profile.Evaluate(capabilities);

            Assert.That(rating.MatchedGpuScore, Is.Null);
            Assert.That(rating.GpuScore, Is.EqualTo(0.2f));
            Assert.That(rating.Score, Is.EqualTo(0.7f).Within(0.0001f));
            Assert.That(rating.Factor, Is.EqualTo(rating.Score));
        }

        [Test]
        public void TierUsesHighestReachedThresholdRegardlessOfOrder()
        {
            var profile = new DevicePerformanceProfile
            {
                UnknownScore = 0.75f,
                CpuWeight = float.NaN,
                GpuWeight = -1f,
                MemoryWeight = 0f,
                Tiers = new[]
                {
                    new DevicePerformanceTier { Id = "high", MinimumScore = 0.75f, Factor = 1f },
                    new DevicePerformanceTier { Id = "basic", MinimumScore = 0f, Factor = 0f },
                    new DevicePerformanceTier { Id = "standard", MinimumScore = 0.5f, Factor = 0.5f }
                }
            };

            DevicePerformanceRating rating = profile.Evaluate(new DeviceCapabilities());
            Assert.That(rating.Score, Is.EqualTo(0.75f));
            Assert.That(rating.TierId, Is.EqualTo("high"));
            Assert.That(rating.Factor, Is.EqualTo(1f));
        }

        [Test]
        public void UnityCaptureProvidesPlatformAndKeepsHeadlessGpuFactsUnavailable()
        {
            DeviceCapabilities capabilities = UnityDeviceCapabilities.Capture();
            Assert.That(capabilities.TryGetLabel(DeviceLabel.Platform, out var platform), Is.True);
            Assert.That(platform, Is.EqualTo(Application.platform.ToString()));
            Assert.That(capabilities.TryGetMetric(DeviceMetric.LogicalCpuCount, out var cpuCount),
                Is.EqualTo(SystemInfo.processorCount > 0));
            Assert.That(cpuCount, Is.EqualTo(SystemInfo.processorCount > 0 ? SystemInfo.processorCount : 0));
            Assert.That(capabilities.TryGetMetric(DeviceMetric.SystemMemoryMb, out var memoryMb),
                Is.EqualTo(SystemInfo.systemMemorySize > 0));
            Assert.That(memoryMb, Is.EqualTo(SystemInfo.systemMemorySize > 0 ? SystemInfo.systemMemorySize : 0));
            Assert.That(capabilities.TryGetLabel(DeviceLabel.GraphicsApi, out var graphicsApi), Is.True);
            Assert.That(graphicsApi, Is.EqualTo(SystemInfo.graphicsDeviceType.ToString()));

            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.That(capabilities.TryGetLabel(DeviceLabel.GpuModel, out _), Is.False);
                Assert.That(capabilities.TryGetMetric(DeviceMetric.GpuDeviceId, out _), Is.False);
                Assert.That(capabilities.TryGetMetric(DeviceMetric.ComputeShaders, out _), Is.False);
                return;
            }

            Assert.That(capabilities.TryGetMetric(DeviceMetric.ComputeShaders, out var computeShaders), Is.True);
            Assert.That(computeShaders, Is.EqualTo(SystemInfo.supportsComputeShaders ? 1 : 0));
            Assert.That(capabilities.TryGetMetric(DeviceMetric.GpuMemoryMb, out var gpuMemoryMb),
                Is.EqualTo(SystemInfo.graphicsMemorySize > 0));
            Assert.That(gpuMemoryMb, Is.EqualTo(SystemInfo.graphicsMemorySize > 0 ? SystemInfo.graphicsMemorySize : 0));
        }

        private static DeviceLabelCondition Exact(DeviceLabel label, string value)
            => new DeviceLabelCondition { Label = label, Value = value };

        private static DeviceMetricCondition Equal(DeviceMetric metric, int value)
            => new DeviceMetricCondition { Metric = metric, Comparison = DeviceMetricComparison.Equal, Value = value };

        private static DeviceScoreRule ModelRule(string platform, string formFactor, string model, float score)
            => new DeviceScoreRule
            {
                Axis = DeviceScoreAxis.Cpu,
                Labels = new[]
                {
                    Exact(DeviceLabel.Platform, platform),
                    Exact(DeviceLabel.FormFactor, formFactor),
                    Exact(DeviceLabel.DeviceModel, model)
                },
                Score = score
            };
    }
}
