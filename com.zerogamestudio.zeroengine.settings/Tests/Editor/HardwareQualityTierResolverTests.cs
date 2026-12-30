using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.PlayerSettings.Tests
{
    [TestFixture]
    public sealed class HardwareQualityTierResolverTests
    {
        [TestCase("Intel(R) UHD Graphics 730 (ADL-S GT1)", 12288, HardwareQualityTier.Low)]
        [TestCase("Intel(R) Iris(R) Xe Graphics", 8192, HardwareQualityTier.Low)]
        [TestCase("AMD Radeon(TM) Graphics", 8192, HardwareQualityTier.Low)]
        [TestCase("llvmpipe (LLVM 15.0.7, 256 bits)", 16384, HardwareQualityTier.Low)]
        [TestCase("NVIDIA GeForce MX350", 4096, HardwareQualityTier.Low)]
        [TestCase("NVIDIA GeForce GTX 1050 Ti", 4096, HardwareQualityTier.Medium)]
        [TestCase("NVIDIA GeForce GTX 1650", 4096, HardwareQualityTier.Medium)]
        [TestCase("AMD Radeon RX 580 Series", 8192, HardwareQualityTier.Medium)]
        [TestCase("NVIDIA GeForce RTX 3080", 10240, HardwareQualityTier.High)]
        [TestCase("AMD Radeon RX 6700 XT", 12288, HardwareQualityTier.High)]
        [TestCase("Unknown Discrete GPU", 2048, HardwareQualityTier.Low)]
        [TestCase("Unknown Discrete GPU", 4096, HardwareQualityTier.Medium)]
        [TestCase("Unknown Discrete GPU", 8192, HardwareQualityTier.High)]
        public void ResolveDesktopTier_ClassifiesIgpusEntryAndMainstreamGpus(
            string gpuName,
            int vramMb,
            HardwareQualityTier expected)
        {
            HardwareQualityTier actual = HardwareQualityTierResolver.ResolveDesktopTier(gpuName, vramMb);
            Assert.That(actual, Is.EqualTo(expected));
        }

        [TestCase("Adreno (TM) 750", 4096, HardwareQualityTier.Low, 30, true)]
        [TestCase("Adreno (TM) 619", 8192, HardwareQualityTier.Low, 30, false)]
        [TestCase("Mali-G57 MC2", 6144, HardwareQualityTier.Low, 30, false)]
        [TestCase("Adreno (TM) 710", 8192, HardwareQualityTier.Medium, 60, false)]
        [TestCase("Adreno (TM) 750", 12288, HardwareQualityTier.High, 60, false)]
        [TestCase("Apple A17 Pro GPU", 8192, HardwareQualityTier.High, 60, false)]
        [TestCase("Apple M2 GPU", 16384, HardwareQualityTier.High, 60, false)]
        public void Resolve_MobileProfile_ClassifiesGpuAndCompactRamAndFrameRate(
            string gpuName,
            int systemRamMb,
            HardwareQualityTier expectedTier,
            int expectedFps,
            bool expectedCompact)
        {
            var profile = new HardwareQualityProfile(RuntimePlatform.Android, gpuName, 0, systemRamMb);
            HardwareQualityRecommendation rec = HardwareQualityTierResolver.Resolve(profile);

            Assert.That(rec.IsMobilePlatform, Is.True);
            Assert.That(rec.Tier, Is.EqualTo(expectedTier));
            Assert.That(rec.RecommendedTargetFrameRate, Is.EqualTo(expectedFps));
            Assert.That(rec.IsCompactMemoryTier, Is.EqualTo(expectedCompact));
            Assert.That(rec.Reason, Is.Not.Empty);
        }

        [Test]
        public void Resolve_DesktopProfile_LeavesTargetFrameRateUnconstrained()
        {
            var profile = new HardwareQualityProfile(RuntimePlatform.WindowsPlayer, "NVIDIA GeForce RTX 4080", 16384, 32768);
            HardwareQualityRecommendation rec = HardwareQualityTierResolver.Resolve(profile);

            Assert.That(rec.IsMobilePlatform, Is.False);
            Assert.That(rec.Tier, Is.EqualTo(HardwareQualityTier.High));
            Assert.That(rec.RecommendedTargetFrameRate, Is.EqualTo(0));
        }
    }
}
