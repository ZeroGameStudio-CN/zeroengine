using System;
using System.Threading;

namespace ZeroEngine.Leaderboards.Delivery
{
    /// <summary>
    /// Reusable retry backoff and cancellation classifier for unattended leaderboard delivery.
    /// </summary>
    public static class LeaderboardRetryPolicy
    {
        private static readonly double[] StatusPollSeconds = { 1.0, 2.0, 4.0, 8.0, 15.0 };

        public static TimeSpan ComputeFailureDelay(
            int consecutiveFailures,
            double jitterUnit,
            TimeSpan? retryAfter = null,
            double maxBackoffSeconds = 120.0)
        {
            double clampedJitter = Math.Max(0.0, Math.Min(1.0, double.IsNaN(jitterUnit) ? 0.5 : jitterUnit));
            int clampedFailures = Math.Max(0, Math.Min(consecutiveFailures, 10));
            double cap = Math.Max(1.0, maxBackoffSeconds);
            double rawSeconds = Math.Min(cap, Math.Pow(2.0, clampedFailures)) * (0.5 + clampedJitter * 0.5);
            if (retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero)
            {
                double serverHint = Math.Min(cap, retryAfter.Value.TotalSeconds);
                if (serverHint > rawSeconds) rawSeconds = serverHint;
            }
            return TimeSpan.FromSeconds(rawSeconds);
        }

        public static TimeSpan ComputeStatusPollDelay(int consecutiveUnchangedPolls)
        {
            int index = Math.Max(0, Math.Min(consecutiveUnchangedPolls, StatusPollSeconds.Length - 1));
            return TimeSpan.FromSeconds(StatusPollSeconds[index]);
        }

        /// <summary>
        /// Jittered 10..30s cooldown before requesting a replacement auth ticket after a 401.
        /// </summary>
        public static TimeSpan ComputeAuthTicketRetryDelay(double jitterUnit)
        {
            double clampedJitter = Math.Max(0.0, Math.Min(1.0, double.IsNaN(jitterUnit) ? 0.5 : jitterUnit));
            return TimeSpan.FromSeconds(10.0 + clampedJitter * 20.0);
        }

        /// <summary>
        /// Distinguishes an internal per-request deadline cancellation (recoverable timeout)
        /// from an outer lifecycle/exit cancellation (must exit the delivery loop).
        /// </summary>
        public static bool IsRecoverableInternalTimeout(
            OperationCanceledException exception,
            CancellationToken outerCancellation)
        {
            return exception != null && !outerCancellation.IsCancellationRequested;
        }
    }
}
