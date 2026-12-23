using System;

namespace ZeroEngine.Wallpaper
{
    public enum WallpaperVramBudgetStatus
    {
        WithinBudget = 0,
        StaticCacheDisabledForBudget = 1,
        SafeTierRecommended = 2
    }

    public readonly struct WallpaperVramBudgetPolicy
    {
        public WallpaperVramBudgetPolicy(
            long maxStaticCacheBytes = 128L * 1024L * 1024L,
            float softRtBudgetFraction = 0.18f,
            float hardRtBudgetFraction = 0.30f,
            long minimumSoftBudgetBytes = 192L * 1024L * 1024L,
            long minimumHardBudgetBytes = 256L * 1024L * 1024L,
            float safeTierRenderScale = 0.75f)
        {
            MaxStaticCacheBytes = maxStaticCacheBytes < 16L * 1024L * 1024L ? 16L * 1024L * 1024L : maxStaticCacheBytes;
            SoftRtBudgetFraction = softRtBudgetFraction <= 0.05f ? 0.18f : softRtBudgetFraction;
            HardRtBudgetFraction = hardRtBudgetFraction <= SoftRtBudgetFraction ? SoftRtBudgetFraction + 0.10f : hardRtBudgetFraction;
            MinimumSoftBudgetBytes = minimumSoftBudgetBytes < 64L * 1024L * 1024L ? 64L * 1024L * 1024L : minimumSoftBudgetBytes;
            MinimumHardBudgetBytes = minimumHardBudgetBytes < MinimumSoftBudgetBytes ? MinimumSoftBudgetBytes : minimumHardBudgetBytes;
            SafeTierRenderScale = safeTierRenderScale is < 0.5f or > 1.0f ? 0.75f : safeTierRenderScale;
        }

        public long MaxStaticCacheBytes { get; }
        public float SoftRtBudgetFraction { get; }
        public float HardRtBudgetFraction { get; }
        public long MinimumSoftBudgetBytes { get; }
        public long MinimumHardBudgetBytes { get; }
        public float SafeTierRenderScale { get; }

        public static WallpaperVramBudgetPolicy CreateDefault() => new(
            maxStaticCacheBytes: 128L * 1024L * 1024L,
            softRtBudgetFraction: 0.18f,
            hardRtBudgetFraction: 0.30f,
            minimumSoftBudgetBytes: 192L * 1024L * 1024L,
            minimumHardBudgetBytes: 256L * 1024L * 1024L,
            safeTierRenderScale: 0.75f);
    }

    public readonly struct WallpaperVramBudgetRequest
    {
        public WallpaperVramBudgetRequest(
            int outputWidth,
            int outputHeight,
            int msaaSamples = 1,
            bool hdrEnabled = true,
            bool requiresDepthTexture = false,
            bool requiresOpaqueTexture = false,
            bool postProcessingEnabled = true,
            bool wantsStaticBackdropCache = true,
            int graphicsMemorySizeMb = 4096,
            long extraKnownRenderTargetBytes = 0L)
        {
            OutputWidth = outputWidth < 1 ? 1 : outputWidth;
            OutputHeight = outputHeight < 1 ? 1 : outputHeight;
            MsaaSamples = msaaSamples <= 1 ? 1 : (msaaSamples <= 2 ? 2 : (msaaSamples <= 4 ? 4 : 8));
            HdrEnabled = hdrEnabled;
            RequiresDepthTexture = requiresDepthTexture;
            RequiresOpaqueTexture = requiresOpaqueTexture;
            PostProcessingEnabled = postProcessingEnabled;
            WantsStaticBackdropCache = wantsStaticBackdropCache;
            GraphicsMemorySizeMb = graphicsMemorySizeMb;
            ExtraKnownRenderTargetBytes = extraKnownRenderTargetBytes < 0L ? 0L : extraKnownRenderTargetBytes;
        }

        public int OutputWidth { get; }
        public int OutputHeight { get; }
        public int MsaaSamples { get; }
        public bool HdrEnabled { get; }
        public bool RequiresDepthTexture { get; }
        public bool RequiresOpaqueTexture { get; }
        public bool PostProcessingEnabled { get; }
        public bool WantsStaticBackdropCache { get; }
        public int GraphicsMemorySizeMb { get; }
        public long ExtraKnownRenderTargetBytes { get; }
    }

    public readonly struct WallpaperVramBudgetReport
    {
        public WallpaperVramBudgetReport(
            long basePipelineRtBytes,
            long staticCacheRtBytes,
            long estimatedPeakRtBytes,
            long softBudgetBytes,
            long hardBudgetBytes,
            bool allowStaticBackdropCache,
            bool recommendSafeTier,
            float suggestedSafeRenderScale,
            WallpaperVramBudgetStatus status,
            string diagnosticSummary)
        {
            BasePipelineRtBytes = basePipelineRtBytes;
            StaticCacheRtBytes = staticCacheRtBytes;
            EstimatedPeakRtBytes = estimatedPeakRtBytes;
            SoftBudgetBytes = softBudgetBytes;
            HardBudgetBytes = hardBudgetBytes;
            AllowStaticBackdropCache = allowStaticBackdropCache;
            RecommendSafeTier = recommendSafeTier;
            SuggestedSafeRenderScale = suggestedSafeRenderScale;
            Status = status;
            DiagnosticSummary = diagnosticSummary ?? string.Empty;
        }

        public long BasePipelineRtBytes { get; }
        public long StaticCacheRtBytes { get; }
        public long EstimatedPeakRtBytes { get; }
        public long SoftBudgetBytes { get; }
        public long HardBudgetBytes { get; }
        public bool AllowStaticBackdropCache { get; }
        public bool RecommendSafeTier { get; }
        public float SuggestedSafeRenderScale { get; }
        public WallpaperVramBudgetStatus Status { get; }
        public string DiagnosticSummary { get; }
    }

    /// <summary>
    /// Pre-allocation RT peak memory estimator and 4K/5K/low-VRAM safety valve.
    /// First disables optional static backdrop cache (zero visual loss); never silently degrades renderScale.
    /// </summary>
    public static class WallpaperVramBudgetEvaluator
    {
        public static WallpaperVramBudgetReport Evaluate(
            WallpaperVramBudgetRequest request,
            WallpaperVramBudgetPolicy? policyOverride = null)
        {
            WallpaperVramBudgetPolicy policy = policyOverride ?? WallpaperVramBudgetPolicy.CreateDefault();

            long pixels = (long)request.OutputWidth * request.OutputHeight;
            int colorBytesPerPixel = request.HdrEnabled ? 8 : 4; // RGBA16F (8B) vs RGBA8 (4B)
            const int depthBytesPerPixel = 4; // D24S8 / D32F

            // Active color + depth (with MSAA multiplier) + resolved color buffer when MSAA > 1.
            long primaryColorBytes = pixels * colorBytesPerPixel * request.MsaaSamples;
            long primaryDepthBytes = pixels * depthBytesPerPixel * request.MsaaSamples;
            long resolveBytes = request.MsaaSamples > 1 ? pixels * colorBytesPerPixel : 0L;

            long copyDepthBytes = request.RequiresDepthTexture ? pixels * depthBytesPerPixel : 0L;
            long copyOpaqueBytes = request.RequiresOpaqueTexture ? pixels * colorBytesPerPixel : 0L;
            // Post-processing typically needs 1 full-res ping-pong + ~0.5x mip pyramid for Bloom/DoF.
            long postProcessBytes = request.PostProcessingEnabled ? (pixels * colorBytesPerPixel * 3L) / 2L : 0L;

            long baseBytes = primaryColorBytes + primaryDepthBytes + resolveBytes
                + copyDepthBytes + copyOpaqueBytes + postProcessBytes
                + request.ExtraKnownRenderTargetBytes;

            // Static backdrop cache stores 1x non-MSAA native color + 1x depth.
            long staticCacheBytes = pixels * (colorBytesPerPixel + depthBytesPerPixel);

            long vramBytes = request.GraphicsMemorySizeMb > 0
                ? (long)request.GraphicsMemorySizeMb * 1024L * 1024L
                : 2048L * 1024L * 1024L;

            long softBudget = Math.Max(policy.MinimumSoftBudgetBytes, (long)(vramBytes * policy.SoftRtBudgetFraction));
            long hardBudget = Math.Max(policy.MinimumHardBudgetBytes, (long)(vramBytes * policy.HardRtBudgetFraction));

            bool allowStaticCache = request.WantsStaticBackdropCache
                && staticCacheBytes <= policy.MaxStaticCacheBytes
                && (baseBytes + staticCacheBytes) <= softBudget;

            long effectivePeak = allowStaticCache ? (baseBytes + staticCacheBytes) : baseBytes;
            bool recommendSafeTier = baseBytes > hardBudget;

            WallpaperVramBudgetStatus status;
            if (recommendSafeTier)
                status = WallpaperVramBudgetStatus.SafeTierRecommended;
            else if (request.WantsStaticBackdropCache && !allowStaticCache)
                status = WallpaperVramBudgetStatus.StaticCacheDisabledForBudget;
            else
                status = WallpaperVramBudgetStatus.WithinBudget;

            float suggestedScale = recommendSafeTier ? policy.SafeTierRenderScale : 1.0f;
            string summary =
                $"{request.OutputWidth}x{request.OutputHeight} MSAA={request.MsaaSamples} HDR={request.HdrEnabled} " +
                $"VRAM={request.GraphicsMemorySizeMb}MiB BaseRT={ToMiB(baseBytes):F1}MiB StaticCache={ToMiB(staticCacheBytes):F1}MiB " +
                $"Peak={ToMiB(effectivePeak):F1}MiB Soft={ToMiB(softBudget):F1}MiB Hard={ToMiB(hardBudget):F1}MiB Status={status}";

            return new WallpaperVramBudgetReport(
                baseBytes,
                staticCacheBytes,
                effectivePeak,
                softBudget,
                hardBudget,
                allowStaticCache,
                recommendSafeTier,
                suggestedScale,
                status,
                summary);
        }

        private static double ToMiB(long bytes) => bytes / (1024.0 * 1024.0);
    }
}
