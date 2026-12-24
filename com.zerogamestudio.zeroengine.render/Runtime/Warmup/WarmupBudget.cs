using System;

namespace ZeroEngine.Render.Warmup
{
    /// <summary>
    /// Frame-budget configuration governing runtime shader and variant-collection warmup dispatch.
    /// The budget gates dispatch of new work items; it cannot interrupt an already-submitted GPU driver compile.
    /// </summary>
    public readonly struct WarmupBudget
    {
        public static readonly WarmupBudget DefaultDesktop = new WarmupBudget(
            frameBudgetMs: 4.0,
            maxJobsPerFrame: 1,
            svcVariantsPerFrame: 8,
            minFlushIntervalMs: 12.0,
            maxPendingJobs: 128);

        public static readonly WarmupBudget DefaultMobile = new WarmupBudget(
            frameBudgetMs: 2.0,
            maxJobsPerFrame: 1,
            svcVariantsPerFrame: 2,
            minFlushIntervalMs: 12.0,
            maxPendingJobs: 128);

        public WarmupBudget(
            double frameBudgetMs,
            int maxJobsPerFrame,
            int svcVariantsPerFrame,
            double minFlushIntervalMs,
            int maxPendingJobs = 128)
        {
            if (frameBudgetMs <= 0d || double.IsNaN(frameBudgetMs) || double.IsInfinity(frameBudgetMs))
                throw new ArgumentOutOfRangeException(nameof(frameBudgetMs));
            if (maxJobsPerFrame <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxJobsPerFrame));
            if (svcVariantsPerFrame <= 0)
                throw new ArgumentOutOfRangeException(nameof(svcVariantsPerFrame));
            if (minFlushIntervalMs < 0d || double.IsNaN(minFlushIntervalMs) || double.IsInfinity(minFlushIntervalMs))
                throw new ArgumentOutOfRangeException(nameof(minFlushIntervalMs));
            if (maxPendingJobs <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxPendingJobs));

            FrameBudgetMs = frameBudgetMs;
            MaxJobsPerFrame = maxJobsPerFrame;
            SvcVariantsPerFrame = svcVariantsPerFrame;
            MinFlushIntervalMs = minFlushIntervalMs;
            MaxPendingJobs = maxPendingJobs;
        }

        public double FrameBudgetMs { get; }
        public int MaxJobsPerFrame { get; }
        public int SvcVariantsPerFrame { get; }
        public double MinFlushIntervalMs { get; }
        public int MaxPendingJobs { get; }

        public static WarmupBudget ForPlatform(bool isMobilePlatform) =>
            isMobilePlatform ? DefaultMobile : DefaultDesktop;
    }
}
