using System;

namespace ZeroEngine.Multiplayer.Presentation
{
    /// <summary>
    /// Fine-grained rejection reason separating gate drops, recipe misses, anchor misses,
    /// budget evictions, stale packets, and playback failures (never conflating them into one counter).
    /// </summary>
    public enum WorldPresentationRejectReason : byte
    {
        None = 0,
        GateDisabled = 1,
        NotAuthority = 2,
        InvalidPayload = 3,
        MissingRecipe = 4,
        InvalidAnchor = 5,
        BudgetExceeded = 6,
        StaleEpoch = 7,
        DuplicateOrStale = 8,
        UnsupportedMode = 9,
        PlaybackFailed = 10,
        WaitTimedOut = 11
    }

    /// <summary>
    /// Immutable telemetry snapshot for coverage, bandwidth, and correctness diagnostics.
    /// </summary>
    public readonly struct WorldPresentationDiagnosticsSnapshot
    {
        public WorldPresentationDiagnosticsSnapshot(
            int logicalCuesEmitted,
            int logicalLeasesBegun,
            int leaseChangesPublished,
            int leasesEnded,
            int batchesSentReliable,
            int batchesSentUnreliable,
            int baselinesSent,
            long estimatedBytesSent,
            int cuesReceived,
            int cuesPlayed,
            int leasesReceived,
            int activeLeases,
            int baselinesReceived,
            int predictionsStarted,
            int predictionsConfirmed,
            int predictionsCancelled,
            int predictionsExpired,
            int rejectedByGate,
            int rejectedByAuthority,
            int rejectedInvalidPayload,
            int rejectedMissingRecipe,
            int rejectedInvalidAnchor,
            int rejectedBudget,
            int rejectedStaleEpoch,
            int rejectedDuplicateOrStale,
            int rejectedUnsupportedMode,
            int rejectedPlaybackFailed,
            int rejectedWaitTimedOut,
            WorldPresentationRejectReason lastFailureReason,
            string lastFailureRecipe)
        {
            LogicalCuesEmitted = logicalCuesEmitted;
            LogicalLeasesBegun = logicalLeasesBegun;
            LeaseChangesPublished = leaseChangesPublished;
            LeasesEnded = leasesEnded;
            BatchesSentReliable = batchesSentReliable;
            BatchesSentUnreliable = batchesSentUnreliable;
            BaselinesSent = baselinesSent;
            EstimatedBytesSent = estimatedBytesSent;
            CuesReceived = cuesReceived;
            CuesPlayed = cuesPlayed;
            LeasesReceived = leasesReceived;
            ActiveLeases = activeLeases;
            BaselinesReceived = baselinesReceived;
            PredictionsStarted = predictionsStarted;
            PredictionsConfirmed = predictionsConfirmed;
            PredictionsCancelled = predictionsCancelled;
            PredictionsExpired = predictionsExpired;
            RejectedByGate = rejectedByGate;
            RejectedByAuthority = rejectedByAuthority;
            RejectedInvalidPayload = rejectedInvalidPayload;
            RejectedMissingRecipe = rejectedMissingRecipe;
            RejectedInvalidAnchor = rejectedInvalidAnchor;
            RejectedBudget = rejectedBudget;
            RejectedStaleEpoch = rejectedStaleEpoch;
            RejectedDuplicateOrStale = rejectedDuplicateOrStale;
            RejectedUnsupportedMode = rejectedUnsupportedMode;
            RejectedPlaybackFailed = rejectedPlaybackFailed;
            RejectedWaitTimedOut = rejectedWaitTimedOut;
            LastFailureReason = lastFailureReason;
            LastFailureRecipe = lastFailureRecipe ?? string.Empty;
        }

        public int LogicalCuesEmitted { get; }
        public int LogicalLeasesBegun { get; }
        public int LeaseChangesPublished { get; }
        public int LeasesEnded { get; }
        public int BatchesSentReliable { get; }
        public int BatchesSentUnreliable { get; }
        public int BaselinesSent { get; }
        public long EstimatedBytesSent { get; }
        public int CuesReceived { get; }
        public int CuesPlayed { get; }
        public int LeasesReceived { get; }
        public int ActiveLeases { get; }
        public int BaselinesReceived { get; }
        public int PredictionsStarted { get; }
        public int PredictionsConfirmed { get; }
        public int PredictionsCancelled { get; }
        public int PredictionsExpired { get; }
        public int RejectedByGate { get; }
        public int RejectedByAuthority { get; }
        public int RejectedInvalidPayload { get; }
        public int RejectedMissingRecipe { get; }
        public int RejectedInvalidAnchor { get; }
        public int RejectedBudget { get; }
        public int RejectedStaleEpoch { get; }
        public int RejectedDuplicateOrStale { get; }
        public int RejectedUnsupportedMode { get; }
        public int RejectedPlaybackFailed { get; }
        public int RejectedWaitTimedOut { get; }
        public WorldPresentationRejectReason LastFailureReason { get; }
        public string LastFailureRecipe { get; }

        public int TotalRejections =>
            RejectedByGate + RejectedByAuthority + RejectedInvalidPayload +
            RejectedMissingRecipe + RejectedInvalidAnchor + RejectedBudget +
            RejectedStaleEpoch + RejectedDuplicateOrStale + RejectedUnsupportedMode +
            RejectedPlaybackFailed + RejectedWaitTimedOut;
    }

    internal sealed class WorldPresentationCounters
    {
        public int LogicalCuesEmitted;
        public int LogicalLeasesBegun;
        public int LeaseChangesPublished;
        public int LeasesEnded;
        public int BatchesSentReliable;
        public int BatchesSentUnreliable;
        public int BaselinesSent;
        public long EstimatedBytesSent;
        public int CuesReceived;
        public int CuesPlayed;
        public int LeasesReceived;
        public int BaselinesReceived;
        public int PredictionsStarted;
        public int PredictionsConfirmed;
        public int PredictionsCancelled;
        public int PredictionsExpired;
        public int RejectedByGate;
        public int RejectedByAuthority;
        public int RejectedInvalidPayload;
        public int RejectedMissingRecipe;
        public int RejectedInvalidAnchor;
        public int RejectedBudget;
        public int RejectedStaleEpoch;
        public int RejectedDuplicateOrStale;
        public int RejectedUnsupportedMode;
        public int RejectedPlaybackFailed;
        public int RejectedWaitTimedOut;
        public WorldPresentationRejectReason LastFailureReason;
        public string LastFailureRecipe = string.Empty;

        public void RecordRejection(WorldPresentationRejectReason reason, string recipe = null)
        {
            if (reason == WorldPresentationRejectReason.None)
            {
                return;
            }

            switch (reason)
            {
                case WorldPresentationRejectReason.GateDisabled: RejectedByGate++; break;
                case WorldPresentationRejectReason.NotAuthority: RejectedByAuthority++; break;
                case WorldPresentationRejectReason.InvalidPayload: RejectedInvalidPayload++; break;
                case WorldPresentationRejectReason.MissingRecipe: RejectedMissingRecipe++; break;
                case WorldPresentationRejectReason.InvalidAnchor: RejectedInvalidAnchor++; break;
                case WorldPresentationRejectReason.BudgetExceeded: RejectedBudget++; break;
                case WorldPresentationRejectReason.StaleEpoch: RejectedStaleEpoch++; break;
                case WorldPresentationRejectReason.DuplicateOrStale: RejectedDuplicateOrStale++; break;
                case WorldPresentationRejectReason.UnsupportedMode: RejectedUnsupportedMode++; break;
                case WorldPresentationRejectReason.PlaybackFailed: RejectedPlaybackFailed++; break;
                case WorldPresentationRejectReason.WaitTimedOut: RejectedWaitTimedOut++; break;
            }

            LastFailureReason = reason;
            if (!string.IsNullOrEmpty(recipe))
            {
                LastFailureRecipe = recipe;
            }
        }

        public WorldPresentationDiagnosticsSnapshot Snapshot(int activeLeases) =>
            new WorldPresentationDiagnosticsSnapshot(
                LogicalCuesEmitted,
                LogicalLeasesBegun,
                LeaseChangesPublished,
                LeasesEnded,
                BatchesSentReliable,
                BatchesSentUnreliable,
                BaselinesSent,
                EstimatedBytesSent,
                CuesReceived,
                CuesPlayed,
                LeasesReceived,
                activeLeases,
                BaselinesReceived,
                PredictionsStarted,
                PredictionsConfirmed,
                PredictionsCancelled,
                PredictionsExpired,
                RejectedByGate,
                RejectedByAuthority,
                RejectedInvalidPayload,
                RejectedMissingRecipe,
                RejectedInvalidAnchor,
                RejectedBudget,
                RejectedStaleEpoch,
                RejectedDuplicateOrStale,
                RejectedUnsupportedMode,
                RejectedPlaybackFailed,
                RejectedWaitTimedOut,
                LastFailureReason,
                LastFailureRecipe);

        public void Reset()
        {
            LogicalCuesEmitted = 0;
            LogicalLeasesBegun = 0;
            LeaseChangesPublished = 0;
            LeasesEnded = 0;
            BatchesSentReliable = 0;
            BatchesSentUnreliable = 0;
            BaselinesSent = 0;
            EstimatedBytesSent = 0L;
            CuesReceived = 0;
            CuesPlayed = 0;
            LeasesReceived = 0;
            BaselinesReceived = 0;
            PredictionsStarted = 0;
            PredictionsConfirmed = 0;
            PredictionsCancelled = 0;
            PredictionsExpired = 0;
            RejectedByGate = 0;
            RejectedByAuthority = 0;
            RejectedInvalidPayload = 0;
            RejectedMissingRecipe = 0;
            RejectedInvalidAnchor = 0;
            RejectedBudget = 0;
            RejectedStaleEpoch = 0;
            RejectedDuplicateOrStale = 0;
            RejectedUnsupportedMode = 0;
            RejectedPlaybackFailed = 0;
            RejectedWaitTimedOut = 0;
            LastFailureReason = WorldPresentationRejectReason.None;
            LastFailureRecipe = string.Empty;
        }
    }
}
