using System;

namespace ZeroEngine.Leaderboards.Delivery
{
    public enum LeaderboardEvidenceSamplingMode
    {
        AllProgress = 0,
        ClearOnly = 1,
        Disabled = 2
    }

    /// <summary>
    /// Resolves whether a progress event should capture optional evidence before
    /// any expensive gameplay reflection runs, honoring both local build config and
    /// server-curated public catalog controls.
    /// </summary>
    public static class LeaderboardCatalogEvidencePolicy
    {
        public const int DefaultMaxPendingWithEvidence = 64;

        /// <summary>
        /// Freezes the run-level evidence collection flag at run start.
        /// A missing/legacy catalog (null) falls back to localConfigEnabled; an explicit
        /// catalog value of false disables evidence remotely without a client update.
        /// </summary>
        public static bool ResolveForRun(bool localConfigEnabled, bool? catalogCollectEvidence)
        {
            if (!localConfigEnabled) return false;
            return catalogCollectEvidence ?? true;
        }

        public static bool ShouldCaptureEvent(
            bool runCollectEvidence,
            bool serverSupportsEvidence,
            int pendingEventCount,
            string eventKind,
            LeaderboardEvidenceSamplingMode samplingMode = LeaderboardEvidenceSamplingMode.AllProgress,
            int maxPendingWithEvidence = DefaultMaxPendingWithEvidence)
        {
            if (!runCollectEvidence || !serverSupportsEvidence)
                return false;
            if (samplingMode == LeaderboardEvidenceSamplingMode.Disabled)
                return false;
            if (pendingEventCount >= Math.Max(0, maxPendingWithEvidence))
                return false;
            if (string.Equals(eventKind, "clear", StringComparison.Ordinal))
                return true;
            if (string.Equals(eventKind, "enter", StringComparison.Ordinal))
                return samplingMode == LeaderboardEvidenceSamplingMode.AllProgress;
            return false;
        }
    }
}
