using System;

namespace ZeroEngine.Leaderboards.Delivery
{
    public readonly struct BatchDispatchDecision
    {
        public bool ShouldDispatchNow { get; }
        public TimeSpan WaitDuration { get; }
        public string Reason { get; }

        public BatchDispatchDecision(bool shouldDispatchNow, TimeSpan waitDuration, string reason)
        {
            ShouldDispatchNow = shouldDispatchNow;
            WaitDuration = waitDuration < TimeSpan.Zero ? TimeSpan.Zero : waitDuration;
            Reason = reason ?? string.Empty;
        }

        public static BatchDispatchDecision Immediate(string reason) => new(true, TimeSpan.Zero, reason);
        public static BatchDispatchDecision Defer(TimeSpan wait, string reason) => new(false, wait, reason);
    }

    /// <summary>
    /// Platform-neutral batching scheduler for trusted progress outboxes.
    /// Uses an unscaled monotonic clock and never resets the earliest queued deadline when
    /// subsequent events arrive. Terminal/frozen/start work always dispatches immediately.
    /// </summary>
    public sealed class LeaderboardDeliveryBatchScheduler
    {
        public const int DefaultMaxBatchEvents = 4;
        public const int DefaultMaxBatchBytes = 16 * 1024 - 256;
        public const double DefaultMaxWaitSeconds = 8.0;

        public bool Enabled { get; set; }
        public int TargetBatchEvents { get; }
        public int MaxBatchBytes { get; }
        public double MaxWaitSeconds { get; }

        public LeaderboardDeliveryBatchScheduler(
            bool enabled = true,
            int targetBatchEvents = DefaultMaxBatchEvents,
            int maxBatchBytes = DefaultMaxBatchBytes,
            double maxWaitSeconds = DefaultMaxWaitSeconds)
        {
            if (targetBatchEvents < 1 || targetBatchEvents > 16)
                throw new ArgumentOutOfRangeException(nameof(targetBatchEvents), "Must be within 1..16.");
            if (maxBatchBytes < 256)
                throw new ArgumentOutOfRangeException(nameof(maxBatchBytes), "Must be >= 256 bytes.");
            if (double.IsNaN(maxWaitSeconds) || double.IsInfinity(maxWaitSeconds) || maxWaitSeconds < 0 || maxWaitSeconds > 60)
                throw new ArgumentOutOfRangeException(nameof(maxWaitSeconds), "Must be within 0..60 seconds.");

            Enabled = enabled;
            TargetBatchEvents = targetBatchEvents;
            MaxBatchBytes = maxBatchBytes;
            MaxWaitSeconds = maxWaitSeconds;
        }

        public BatchDispatchDecision Evaluate(
            int pendingCount,
            int pendingBytes,
            double earliestPendingRealtime,
            double nowRealtime,
            bool hasPendingStart,
            bool hasFrozenInflight,
            bool hasUrgentTerminal,
            bool forceDrain = false)
        {
            if (pendingCount <= 0 && !hasPendingStart && !hasFrozenInflight)
                return BatchDispatchDecision.Defer(TimeSpan.Zero, "idle");
            if (!Enabled || MaxWaitSeconds <= 0 || TargetBatchEvents <= 1)
                return BatchDispatchDecision.Immediate("batching_disabled");
            if (forceDrain)
                return BatchDispatchDecision.Immediate("force_drain");
            if (hasPendingStart)
                return BatchDispatchDecision.Immediate("pending_start");
            if (hasFrozenInflight)
                return BatchDispatchDecision.Immediate("frozen_inflight");
            if (hasUrgentTerminal)
                return BatchDispatchDecision.Immediate("urgent_terminal");
            if (pendingCount >= TargetBatchEvents)
                return BatchDispatchDecision.Immediate("event_threshold");
            if (pendingBytes >= MaxBatchBytes)
                return BatchDispatchDecision.Immediate("byte_threshold");

            double elapsed = nowRealtime - earliestPendingRealtime;
            if (double.IsNaN(elapsed) || elapsed < 0) elapsed = 0;
            if (elapsed >= MaxWaitSeconds)
                return BatchDispatchDecision.Immediate("window_elapsed");

            return BatchDispatchDecision.Defer(TimeSpan.FromSeconds(MaxWaitSeconds - elapsed), "coalescing");
        }
    }
}
