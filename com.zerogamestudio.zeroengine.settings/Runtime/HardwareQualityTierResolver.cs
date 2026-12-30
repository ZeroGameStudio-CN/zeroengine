using System;
using UnityEngine;

namespace ZeroEngine.PlayerSettings
{
    /// <summary>
    /// Project-agnostic hardware quality tier derived from GPU and memory capabilities.
    /// Games map these canonical tiers onto their own quality preset IDs and URP pipelines.
    /// </summary>
    public enum HardwareQualityTier
    {
        Low = 0,
        Medium = 1,
        High = 2,
        Ultra = 3
    }

    /// <summary>
    /// Snapshot of runtime hardware capabilities used by <see cref="HardwareQualityTierResolver"/>.
    /// </summary>
    public readonly struct HardwareQualityProfile
    {
        public RuntimePlatform Platform { get; }
        public string GraphicsDeviceName { get; }
        public int GraphicsMemorySizeMb { get; }
        public int SystemMemorySizeMb { get; }

        public HardwareQualityProfile(
            RuntimePlatform platform,
            string graphicsDeviceName,
            int graphicsMemorySizeMb,
            int systemMemorySizeMb)
        {
            Platform = platform;
            GraphicsDeviceName = graphicsDeviceName ?? string.Empty;
            GraphicsMemorySizeMb = graphicsMemorySizeMb;
            SystemMemorySizeMb = systemMemorySizeMb;
        }

        public static HardwareQualityProfile FromCurrentSystem() =>
            new(Application.platform, SystemInfo.graphicsDeviceName, SystemInfo.graphicsMemorySize, SystemInfo.systemMemorySize);
    }

    /// <summary>
    /// Result of hardware quality tier classification.
    /// </summary>
    public readonly struct HardwareQualityRecommendation
    {
        public HardwareQualityTier Tier { get; }
        public bool IsMobilePlatform { get; }
        public bool IsCompactMemoryTier { get; }
        public int RecommendedTargetFrameRate { get; }
        public string Reason { get; }

        public HardwareQualityRecommendation(
            HardwareQualityTier tier,
            bool isMobilePlatform,
            bool isCompactMemoryTier,
            int recommendedTargetFrameRate,
            string reason)
        {
            Tier = tier;
            IsMobilePlatform = isMobilePlatform;
            IsCompactMemoryTier = isCompactMemoryTier;
            RecommendedTargetFrameRate = recommendedTargetFrameRate;
            Reason = reason ?? string.Empty;
        }
    }

    /// <summary>
    /// Cross-platform GPU/RAM hardware quality classifier for ZeroEngine games.
    /// Checks software renderers and integrated GPUs before VRAM size to avoid the DXVK/UMA trap
    /// where shared system memory inflates <see cref="SystemInfo.graphicsMemorySize"/>.
    /// </summary>
    public static class HardwareQualityTierResolver
    {
        public const int CompactMobileSystemMemoryMb = 4200;
        public const int DesktopLowVramThresholdMb = 3200;
        public const int DesktopMediumVramThresholdMb = 4600;

        private static readonly string[] SoftwareRendererTokens = { "llvmpipe", "swiftshader", "basic render", "warp" };
        private static readonly string[] IntelIgpuTokens = { "uhd", "hd graphics", "iris", "integrated", "gma" };
        private static readonly string[] AmdIgpuTokens = { "radeon(tm) graphics", "radeon graphics", "vega" };
        private static readonly string[] DiscreteExclusionTokens = { "rx ", "pro ", "rtx", "gtx" };
        private static readonly string[] EntryLowDiscreteTokens = { "mx1", "mx2", "mx3", "mx4", "gt 7", "gt 1030" };
        private static readonly string[] EntryMediumDiscreteTokens =
        {
            "gtx 950", "gtx 960", "gtx 970", "gtx 1050", "gtx 1060", "gtx 1650",
            "rtx 2050", "rtx 3050",
            "rx 460", "rx 470", "rx 480", "rx 550", "rx 560", "rx 570", "rx 580", "rx 6400", "rx 6500"
        };

        private static readonly string[] MobileLowAdrenoTokens = { " 5", " 61", " 62", " 63" };
        private static readonly string[] MobileLowOtherTokens = { "mali-g5", "mali-g68", "powervr" };
        private static readonly string[] MobileHighAdrenoTokens = { " 74", " 75", " 8" };
        private static readonly string[] MobileHighOtherTokens =
        {
            "apple a14", "apple a15", "apple a16", "apple a17", "apple a18", "apple a19", "apple m", "immortalis"
        };

        public static bool IsMobilePlatform(RuntimePlatform platform) =>
            platform == RuntimePlatform.Android || platform == RuntimePlatform.IPhonePlayer;

        public static HardwareQualityRecommendation ResolveCurrentSystem(
            HardwareQualityTier desktopDefaultTier = HardwareQualityTier.High) =>
            Resolve(HardwareQualityProfile.FromCurrentSystem(), desktopDefaultTier);

        public static HardwareQualityRecommendation Resolve(
            in HardwareQualityProfile profile,
            HardwareQualityTier desktopDefaultTier = HardwareQualityTier.High)
        {
            if (IsMobilePlatform(profile.Platform))
            {
                bool compactRam = profile.SystemMemorySizeMb > 0 && profile.SystemMemorySizeMb <= CompactMobileSystemMemoryMb;
                HardwareQualityTier tier = ResolveMobileTier(profile.GraphicsDeviceName, profile.SystemMemorySizeMb, out string reason);
                return new HardwareQualityRecommendation(tier, true, compactRam, ResolveRecommendedTargetFrameRate(tier, true), reason);
            }

            HardwareQualityTier desktopTier = ResolveDesktopTier(
                profile.GraphicsDeviceName,
                profile.GraphicsMemorySizeMb,
                desktopDefaultTier,
                out string desktopReason);
            return new HardwareQualityRecommendation(
                desktopTier,
                false,
                false,
                ResolveRecommendedTargetFrameRate(desktopTier, false),
                desktopReason);
        }

        public static HardwareQualityTier ResolveDesktopTier(
            string graphicsDeviceName,
            int graphicsMemorySizeMb,
            HardwareQualityTier defaultTier = HardwareQualityTier.High) =>
            ResolveDesktopTier(graphicsDeviceName, graphicsMemorySizeMb, defaultTier, out _);

        public static HardwareQualityTier ResolveMobileTier(
            string graphicsDeviceName,
            int systemMemorySizeMb) =>
            ResolveMobileTier(graphicsDeviceName, systemMemorySizeMb, out _);

        public static int ResolveRecommendedTargetFrameRate(HardwareQualityTier tier, bool isMobilePlatform)
        {
            if (!isMobilePlatform)
                return 0;

            return tier == HardwareQualityTier.Low ? 30 : 60;
        }

        private static HardwareQualityTier ResolveDesktopTier(
            string graphicsDeviceName,
            int graphicsMemorySizeMb,
            HardwareQualityTier defaultTier,
            out string reason)
        {
            string gpu = (graphicsDeviceName ?? string.Empty).Trim().ToLowerInvariant();
            if (TryClassifyDesktopGpuName(gpu, out HardwareQualityTier nameTier, out reason))
                return nameTier;

            if (graphicsMemorySizeMb > 0)
            {
                if (graphicsMemorySizeMb < DesktopLowVramThresholdMb)
                {
                    reason = "desktop-low-vram";
                    return HardwareQualityTier.Low;
                }

                if (graphicsMemorySizeMb <= DesktopMediumVramThresholdMb)
                {
                    reason = "desktop-medium-vram";
                    return HardwareQualityTier.Medium;
                }
            }

            reason = "desktop-default";
            return defaultTier;
        }

        private static bool TryClassifyDesktopGpuName(string gpu, out HardwareQualityTier tier, out string reason)
        {
            tier = HardwareQualityTier.High;
            reason = string.Empty;
            if (string.IsNullOrEmpty(gpu))
                return false;

            if (ContainsAny(gpu, SoftwareRendererTokens))
            {
                tier = HardwareQualityTier.Low;
                reason = "desktop-software-renderer";
                return true;
            }

            // Check integrated GPU names before VRAM: DXVK/UMA iGPUs report shared system RAM as VRAM.
            if (gpu.Contains("intel", StringComparison.Ordinal) && ContainsAny(gpu, IntelIgpuTokens))
            {
                tier = HardwareQualityTier.Low;
                reason = "desktop-intel-igpu";
                return true;
            }

            if (ContainsAny(gpu, AmdIgpuTokens) && !ContainsAny(gpu, DiscreteExclusionTokens))
            {
                tier = HardwareQualityTier.Low;
                reason = "desktop-amd-igpu";
                return true;
            }

            if (ContainsAny(gpu, EntryLowDiscreteTokens))
            {
                tier = HardwareQualityTier.Low;
                reason = "desktop-entry-low-dgpu";
                return true;
            }

            if (ContainsAny(gpu, EntryMediumDiscreteTokens))
            {
                tier = HardwareQualityTier.Medium;
                reason = "desktop-entry-medium-dgpu";
                return true;
            }

            return false;
        }

        private static HardwareQualityTier ResolveMobileTier(
            string graphicsDeviceName,
            int systemMemorySizeMb,
            out string reason)
        {
            if (systemMemorySizeMb > 0 && systemMemorySizeMb <= CompactMobileSystemMemoryMb)
            {
                reason = "mobile-compact-ram";
                return HardwareQualityTier.Low;
            }

            string gpu = (graphicsDeviceName ?? string.Empty).Trim().ToLowerInvariant();
            if (TryClassifyMobileGpuName(gpu, out HardwareQualityTier tier, out reason))
                return tier;

            reason = "mobile-midrange-default";
            return HardwareQualityTier.Medium;
        }

        private static bool TryClassifyMobileGpuName(string gpu, out HardwareQualityTier tier, out string reason)
        {
            tier = HardwareQualityTier.Medium;
            reason = string.Empty;
            if (string.IsNullOrEmpty(gpu))
                return false;

            bool isAdreno = gpu.Contains("adreno", StringComparison.Ordinal);
            if (isAdreno && ContainsAny(gpu, MobileLowAdrenoTokens))
            {
                tier = HardwareQualityTier.Low;
                reason = "mobile-entry-adreno";
                return true;
            }

            if (ContainsAny(gpu, MobileLowOtherTokens))
            {
                tier = HardwareQualityTier.Low;
                reason = "mobile-entry-mali-powervr";
                return true;
            }

            if ((isAdreno && ContainsAny(gpu, MobileHighAdrenoTokens)) || ContainsAny(gpu, MobileHighOtherTokens))
            {
                tier = HardwareQualityTier.High;
                reason = "mobile-flagship-gpu";
                return true;
            }

            return false;
        }

        private static bool ContainsAny(string haystack, string[] needles)
        {
            for (int i = 0; i < needles.Length; i++)
            {
                if (haystack.Contains(needles[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
