using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZGS.Analytics
{
    public readonly struct AnalyticsQueueSnapshot
    {
        public bool HasServerProvider { get; }
        public bool HasDurableEventStore { get; }
        public int PendingEvents { get; }
        public int PendingDiagnostics { get; }
        public int PendingFeedbackUploads { get; }
        public bool IsEventDeliveryEnabled { get; }
        public bool IsUploadConfigured { get; }
        public bool IsEffectiveUploadConfigured { get; }
        public TrafficClass TrafficClass { get; }
        public string ValidationRunId { get; }

        public AnalyticsQueueSnapshot(
            bool hasServerProvider,
            bool hasDurableEventStore,
            int pendingEvents,
            int pendingDiagnostics,
            int pendingFeedbackUploads,
            bool isEventDeliveryEnabled,
            bool isUploadConfigured,
            bool isEffectiveUploadConfigured,
            TrafficClass trafficClass,
            string validationRunId)
        {
            HasServerProvider = hasServerProvider;
            HasDurableEventStore = hasDurableEventStore;
            PendingEvents = pendingEvents;
            PendingDiagnostics = pendingDiagnostics;
            PendingFeedbackUploads = pendingFeedbackUploads;
            IsEventDeliveryEnabled = isEventDeliveryEnabled;
            IsUploadConfigured = isUploadConfigured;
            IsEffectiveUploadConfigured = isEffectiveUploadConfigured;
            TrafficClass = trafficClass;
            ValidationRunId = validationRunId ?? string.Empty;
        }
    }

    /// <summary>
    /// Reflection-free runtime diagnostics and flush/drain helpers for packaged validation runners.
    /// </summary>
    public static class AnalyticsDeliveryDiagnostics
    {
        public static AnalyticsQueueSnapshot CaptureSnapshot()
        {
            bool hasProvider = AnalyticsService.TryGetServerQueueCounts(out int pendingEvents, out int pendingDiagnostics);
            TrafficClassContext tc = TrafficClassRegistry.ResolveCurrent();
            int pendingFeedback = AnalyticsBootstrap.IsAutomationIsolated ? 0 : FeedbackUploadQueue.PendingCount;
            return new AnalyticsQueueSnapshot(
                hasServerProvider: hasProvider,
                hasDurableEventStore: AnalyticsService.HasDurableDefaultEventStore,
                pendingEvents: pendingEvents,
                pendingDiagnostics: pendingDiagnostics,
                pendingFeedbackUploads: pendingFeedback,
                isEventDeliveryEnabled: AnalyticsBootstrap.IsEventDeliveryEnabled,
                isUploadConfigured: AnalyticsConfig.IsUploadConfigured,
                isEffectiveUploadConfigured: AnalyticsConfig.IsEffectiveUploadConfigured,
                trafficClass: tc.TrafficClass,
                validationRunId: tc.ValidationRunId);
        }

        public static bool FlushPersistence(int timeoutMs = 500) =>
            AnalyticsService.TryFlushServerPersistence(timeoutMs);

        public static async Task<bool> FlushAndWaitForEventsDrainedAsync(
            TimeSpan timeout,
            int pollIntervalMs = 100,
            CancellationToken cancellationToken = default)
        {
            if (!AnalyticsService.TryGetServerQueueCounts(out _, out _))
                return false;

            int stepMs = Math.Max(20, pollIntervalMs);
            var sw = Stopwatch.StartNew();
            AnalyticsService.TryFlushServerPersistence(500);
            AnalyticsService.Flush();

            while (sw.Elapsed < timeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (AnalyticsService.TryGetServerQueueCounts(out int pending, out _) && pending == 0)
                    return true;
                await Task.Delay(stepMs, cancellationToken);
                AnalyticsService.Flush();
            }

            return AnalyticsService.TryGetServerQueueCounts(out int finalPending, out _) && finalPending == 0;
        }
    }
}
