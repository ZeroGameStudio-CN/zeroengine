using System;

namespace ZeroEngine.Wallpaper
{
    public enum WallpaperRenderTier
    {
        VisibleFullQuality = 0,
        OccludedLowRate = 1,
        InvisibleZeroScene = 2
    }

    public enum WallpaperOutputState
    {
        Visible = 0,
        Uncertain = 1,
        Occluded = 2,
        DisplayOff = 3,
        Minimized = 4
    }

    public enum WallpaperVisibilityReason
    {
        VisibleDefault = 0,
        SignalUnavailable = 1,
        SignalExpired = 2,
        GenerationMismatch = 3,
        FallbackModeUncertain = 4,
        TopologyChanged = 5,
        PartialOrTransparentVisible = 6,
        SecondaryOutputVisible = 7,
        PlatformOcclusionUnverified = 8,
        TransitionOrWakePending = 9,
        OccludedPendingDwell = 10,
        ProvablyOccluded = 11,
        SessionLocked = 12,
        DisplayPoweredOff = 13,
        WindowMinimized = 14
    }

    public readonly struct WallpaperOutputEvidence
    {
        public WallpaperOutputEvidence(
            string outputId,
            WallpaperOutputState state,
            bool isReliable,
            double timestampSeconds,
            int attachGeneration,
            WallpaperVisibilityReason sourceReason = WallpaperVisibilityReason.VisibleDefault)
        {
            OutputId = string.IsNullOrEmpty(outputId) ? "primary" : outputId;
            State = state;
            IsReliable = isReliable;
            TimestampSeconds = timestampSeconds;
            AttachGeneration = attachGeneration;
            SourceReason = sourceReason;
        }

        public string OutputId { get; }
        public WallpaperOutputState State { get; }
        public bool IsReliable { get; }
        public double TimestampSeconds { get; }
        public int AttachGeneration { get; }
        public WallpaperVisibilityReason SourceReason { get; }
    }

    public readonly struct WallpaperVisibilityPolicy
    {
        public WallpaperVisibilityPolicy(
            double occlusionDwellSeconds = 2.0d,
            double evidenceTtlSeconds = 10.0d,
            bool allowPlatformOcclusion = false,
            bool allowFallbackOcclusion = false,
            bool allowSessionLockSuspend = true,
            bool allowDisplayOffSuspend = true,
            bool allowMinimizedSuspend = true,
            double wakeHoldSeconds = 0.25d)
        {
            OcclusionDwellSeconds = occlusionDwellSeconds < 0.5d ? 0.5d : occlusionDwellSeconds;
            EvidenceTtlSeconds = evidenceTtlSeconds < 1.0d ? 1.0d : evidenceTtlSeconds;
            AllowPlatformOcclusion = allowPlatformOcclusion;
            AllowFallbackOcclusion = allowFallbackOcclusion;
            AllowSessionLockSuspend = allowSessionLockSuspend;
            AllowDisplayOffSuspend = allowDisplayOffSuspend;
            AllowMinimizedSuspend = allowMinimizedSuspend;
            WakeHoldSeconds = wakeHoldSeconds < 0d ? 0d : wakeHoldSeconds;
        }

        public double OcclusionDwellSeconds { get; }
        public double EvidenceTtlSeconds { get; }
        public bool AllowPlatformOcclusion { get; }
        public bool AllowFallbackOcclusion { get; }
        public bool AllowSessionLockSuspend { get; }
        public bool AllowDisplayOffSuspend { get; }
        public bool AllowMinimizedSuspend { get; }
        public double WakeHoldSeconds { get; }

        public static WallpaperVisibilityPolicy CreateDefault() => new(
            occlusionDwellSeconds: 2.0d,
            evidenceTtlSeconds: 10.0d,
            allowPlatformOcclusion: false,
            allowFallbackOcclusion: false,
            allowSessionLockSuspend: true,
            allowDisplayOffSuspend: true,
            allowMinimizedSuspend: true,
            wakeHoldSeconds: 0.25d);

        public static WallpaperVisibilityPolicy CreateWithPlatformOcclusion(double occlusionDwellSeconds = 2.0d) => new(
            occlusionDwellSeconds: occlusionDwellSeconds,
            evidenceTtlSeconds: 10.0d,
            allowPlatformOcclusion: true,
            allowFallbackOcclusion: false,
            allowSessionLockSuspend: true,
            allowDisplayOffSuspend: true,
            allowMinimizedSuspend: true,
            wakeHoldSeconds: 0.25d);
    }

    public readonly struct WallpaperVisibilitySnapshot : IEquatable<WallpaperVisibilitySnapshot>
    {
        public WallpaperVisibilitySnapshot(
            WallpaperRenderTier tier,
            WallpaperVisibilityReason reason,
            int attachGeneration,
            bool isSessionLocked,
            bool isAllDisplaysOff,
            bool isWindowMinimized,
            bool isAllOutputsOccluded,
            double occludedDwellElapsedSeconds,
            double evaluatedAtSeconds)
        {
            Tier = tier;
            Reason = reason;
            AttachGeneration = attachGeneration;
            IsSessionLocked = isSessionLocked;
            IsAllDisplaysOff = isAllDisplaysOff;
            IsWindowMinimized = isWindowMinimized;
            IsAllOutputsOccluded = isAllOutputsOccluded;
            OccludedDwellElapsedSeconds = occludedDwellElapsedSeconds < 0d ? 0d : occludedDwellElapsedSeconds;
            EvaluatedAtSeconds = evaluatedAtSeconds;
        }

        public WallpaperRenderTier Tier { get; }
        public WallpaperVisibilityReason Reason { get; }
        public int AttachGeneration { get; }
        public bool IsSessionLocked { get; }
        public bool IsAllDisplaysOff { get; }
        public bool IsWindowMinimized { get; }
        public bool IsAllOutputsOccluded { get; }
        public double OccludedDwellElapsedSeconds { get; }
        public double EvaluatedAtSeconds { get; }

        public bool IsVisible => Tier == WallpaperRenderTier.VisibleFullQuality;
        public bool IsThrottled => Tier != WallpaperRenderTier.VisibleFullQuality;

        public bool EqualsEffective(WallpaperVisibilitySnapshot other) =>
            Tier == other.Tier
            && Reason == other.Reason
            && AttachGeneration == other.AttachGeneration
            && IsSessionLocked == other.IsSessionLocked
            && IsAllDisplaysOff == other.IsAllDisplaysOff
            && IsWindowMinimized == other.IsWindowMinimized;

        public bool Equals(WallpaperVisibilitySnapshot other) => EqualsEffective(other);
        public override bool Equals(object obj) => obj is WallpaperVisibilitySnapshot other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(
            (int)Tier,
            (int)Reason,
            AttachGeneration,
            IsSessionLocked,
            IsAllDisplaysOff,
            IsWindowMinimized);

        public static WallpaperVisibilitySnapshot CreateDefaultVisible(int attachGeneration = 0, double nowSeconds = 0d) =>
            new(
                WallpaperRenderTier.VisibleFullQuality,
                WallpaperVisibilityReason.VisibleDefault,
                attachGeneration,
                isSessionLocked: false,
                isAllDisplaysOff: false,
                isWindowMinimized: false,
                isAllOutputsOccluded: false,
                occludedDwellElapsedSeconds: 0d,
                evaluatedAtSeconds: nowSeconds);

        public override string ToString() =>
            $"Tier={Tier}, Reason={Reason}, Gen={AttachGeneration}, Locked={IsSessionLocked}, DisplayOff={IsAllDisplaysOff}, Min={IsWindowMinimized}, Dwell={OccludedDwellElapsedSeconds:F2}s";
    }
}
