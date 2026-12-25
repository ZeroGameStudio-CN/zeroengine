using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ZeroEngine.Playtest
{
    /// <summary>
    /// Low-allocation telemetry recorder maintaining a pre/post ring buffer around critical
    /// gameplay events (room transitions, boss kills, player deaths, run restarts) so multi-second
    /// blocking callbacks are guaranteed to appear inside event windows.
    /// </summary>
    public sealed class PlaytestTelemetryRecorder
    {
        private readonly double[] preRingBuffer;
        private int preRingHead;
        private int preRingCount;
        private readonly int postWindowFrames;

        private readonly List<double> allFramesMs = new(4096);
        private readonly List<PendingPostWindow> pendingPostWindows = new();
        private readonly List<EventHitchWindow> completedWindows = new();
        private readonly List<ActiveEventWindow> activeEvents = new();
        private readonly List<ShortcutEvent> shortcuts = new();
        private readonly List<MetricSample> metrics = new();

        private long framesOver100Ms;
        private long framesOver250Ms;
        private long framesOver500Ms;
        private long framesOver1000Ms;
        private double maxFrameMs;
        private int nextEventSeq;

        private int totalSyncSaveFlushes;
        private double totalSyncSaveFlushMs;
        private double maxSyncSaveFlushMs;

        public string ActiveStepInstance { get; set; } = "bootstrap";
        public int ActiveRunIndex { get; set; }
        public string PlanFidelity { get; }

        public bool HasRealCoverageInvalidation =>
            string.Equals(PlanFidelity, ExecutionFidelities.Real, StringComparison.Ordinal) &&
            shortcuts.Any(s => s.InvalidatesRealCoverage);

        public int TotalSyncSaveFlushes => totalSyncSaveFlushes;
        public double TotalSyncSaveFlushMs => totalSyncSaveFlushMs;
        public double MaxSyncSaveFlushMs => maxSyncSaveFlushMs;

        internal sealed class ActiveEventWindow
        {
            public EventHitchWindow Window;
        }

        private sealed class PendingPostWindow
        {
            public EventHitchWindow Window;
            public int RemainingFrames;
        }

        public PlaytestTelemetryRecorder(
            string planFidelity,
            int preRingFrames = 15,
            int postRingFrames = 15)
        {
            PlanFidelity = string.IsNullOrWhiteSpace(planFidelity)
                ? ExecutionFidelities.Real
                : planFidelity;
            preRingBuffer = new double[Math.Max(1, preRingFrames)];
            postWindowFrames = Math.Max(1, postRingFrames);
        }

        public void TickFrame(double unscaledDeltaMs)
        {
            if (double.IsNaN(unscaledDeltaMs) || double.IsInfinity(unscaledDeltaMs) || unscaledDeltaMs < 0d)
                return;

            allFramesMs.Add(unscaledDeltaMs);
            if (unscaledDeltaMs > maxFrameMs) maxFrameMs = unscaledDeltaMs;
            if (unscaledDeltaMs > 100d) framesOver100Ms++;
            if (unscaledDeltaMs > 250d) framesOver250Ms++;
            if (unscaledDeltaMs > 500d) framesOver500Ms++;
            if (unscaledDeltaMs > 1000d) framesOver1000Ms++;

            for (int i = 0; i < activeEvents.Count; i++)
            {
                var window = activeEvents[i].Window;
                window.EventFramesMs.Add(unscaledDeltaMs);
                if (unscaledDeltaMs > window.MaxFrameMs)
                    window.MaxFrameMs = unscaledDeltaMs;
            }

            for (int i = pendingPostWindows.Count - 1; i >= 0; i--)
            {
                var pending = pendingPostWindows[i];
                pending.Window.PostFramesMs.Add(unscaledDeltaMs);
                if (unscaledDeltaMs > pending.Window.MaxFrameMs)
                    pending.Window.MaxFrameMs = unscaledDeltaMs;
                pending.RemainingFrames--;
                if (pending.RemainingFrames <= 0)
                {
                    completedWindows.Add(pending.Window);
                    pendingPostWindows.RemoveAt(i);
                }
            }

            preRingBuffer[preRingHead] = unscaledDeltaMs;
            preRingHead = (preRingHead + 1) % preRingBuffer.Length;
            if (preRingCount < preRingBuffer.Length) preRingCount++;
        }

        public EventWindowScope BeginEventWindow(string eventKind, string detail = null, double? immediateEventFrameMs = null)
        {
            var window = new EventHitchWindow
            {
                EventId = $"{eventKind}-{++nextEventSeq}",
                EventKind = string.IsNullOrWhiteSpace(eventKind) ? "event" : eventKind,
                RunIndex = ActiveRunIndex,
                StepInstance = ActiveStepInstance ?? "unknown",
                TimestampUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                PreFramesMs = SnapshotPreRing(),
                Detail = detail
            };

            for (int i = 0; i < window.PreFramesMs.Count; i++)
            {
                if (window.PreFramesMs[i] > window.MaxFrameMs)
                    window.MaxFrameMs = window.PreFramesMs[i];
            }

            if (immediateEventFrameMs.HasValue && immediateEventFrameMs.Value >= 0d)
            {
                window.EventFramesMs.Add(immediateEventFrameMs.Value);
                if (immediateEventFrameMs.Value > window.MaxFrameMs)
                    window.MaxFrameMs = immediateEventFrameMs.Value;
            }

            var active = new ActiveEventWindow { Window = window };
            activeEvents.Add(active);
            return new EventWindowScope(this, active);
        }

        public EventHitchWindow RecordPointEvent(string eventKind, double? observedBlockingFrameMs, string detail = null)
        {
            using var scope = BeginEventWindow(eventKind, detail, observedBlockingFrameMs);
            return scope.Window;
        }

        public void RecordSyncSaveFlush(double durationMs)
        {
            if (double.IsNaN(durationMs) || double.IsInfinity(durationMs) || durationMs < 0d)
                return;

            totalSyncSaveFlushes++;
            totalSyncSaveFlushMs += durationMs;
            if (durationMs > maxSyncSaveFlushMs)
                maxSyncSaveFlushMs = durationMs;

            for (int i = 0; i < activeEvents.Count; i++)
                ApplySaveFlush(activeEvents[i].Window, durationMs);

            for (int i = 0; i < pendingPostWindows.Count; i++)
                ApplySaveFlush(pendingPostWindows[i].Window, durationMs);
        }

        public void RecordShortcut(string kind, string reason, bool invalidatesRealCoverage = true)
        {
            shortcuts.Add(new ShortcutEvent
            {
                Kind = string.IsNullOrWhiteSpace(kind) ? "shortcut" : kind,
                Reason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason,
                TimestampUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                InvalidatesRealCoverage = invalidatesRealCoverage,
                RunIndex = ActiveRunIndex,
                StepInstance = ActiveStepInstance
            });
        }

        public void AddMetric(string id, string unit, string source, double? value, Dictionary<string, string> tags = null)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            metrics.Add(new MetricSample
            {
                Id = id,
                Unit = string.IsNullOrWhiteSpace(unit) ? "count" : unit,
                Source = string.IsNullOrWhiteSpace(source) ? "playtest.client" : source,
                Value = value,
                TimestampUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Tags = tags
            });
        }

        public void FlushOpenWindows()
        {
            for (int i = activeEvents.Count - 1; i >= 0; i--)
            {
                completedWindows.Add(activeEvents[i].Window);
                activeEvents.RemoveAt(i);
            }

            for (int i = pendingPostWindows.Count - 1; i >= 0; i--)
            {
                completedWindows.Add(pendingPostWindows[i].Window);
                pendingPostWindows.RemoveAt(i);
            }
        }

        public List<EventHitchWindow> SnapshotEventWindows()
        {
            var result = new List<EventHitchWindow>(completedWindows.Count + pendingPostWindows.Count + activeEvents.Count);
            result.AddRange(completedWindows);
            for (int i = 0; i < pendingPostWindows.Count; i++) result.Add(pendingPostWindows[i].Window);
            for (int i = 0; i < activeEvents.Count; i++) result.Add(activeEvents[i].Window);
            return result;
        }

        public List<ShortcutEvent> SnapshotShortcuts() => new(shortcuts);

        public List<MetricSample> BuildFinalMetrics()
        {
            var result = new List<MetricSample>(metrics);
            string nowUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            if (allFramesMs.Count > 0)
            {
                var sorted = new List<double>(allFramesMs);
                sorted.Sort();
                result.Add(new MetricSample { Id = "frame.count", Unit = "frames", Source = "playtest.frame_sampler", Value = sorted.Count, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.p50_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = Percentile(sorted, 0.50d), TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.p95_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = Percentile(sorted, 0.95d), TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.p99_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = Percentile(sorted, 0.99d), TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.max_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = maxFrameMs, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.over_100ms", Unit = "frames", Source = "playtest.frame_sampler", Value = framesOver100Ms, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.over_250ms", Unit = "frames", Source = "playtest.frame_sampler", Value = framesOver250Ms, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.over_500ms", Unit = "frames", Source = "playtest.frame_sampler", Value = framesOver500Ms, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.over_1000ms", Unit = "frames", Source = "playtest.frame_sampler", Value = framesOver1000Ms, TimestampUtc = nowUtc });
            }
            else
            {
                result.Add(new MetricSample { Id = "frame.p95_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = null, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.p99_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = null, TimestampUtc = nowUtc });
                result.Add(new MetricSample { Id = "frame.max_ms", Unit = "ms", Source = "playtest.frame_sampler", Value = null, TimestampUtc = nowUtc });
            }

            result.Add(new MetricSample { Id = "save.sync_flush_count", Unit = "count", Source = "playtest.save_observer", Value = totalSyncSaveFlushes, TimestampUtc = nowUtc });
            result.Add(new MetricSample { Id = "save.sync_flush_total_ms", Unit = "ms", Source = "playtest.save_observer", Value = totalSyncSaveFlushMs, TimestampUtc = nowUtc });
            result.Add(new MetricSample { Id = "save.sync_flush_max_ms", Unit = "ms", Source = "playtest.save_observer", Value = totalSyncSaveFlushes > 0 ? maxSyncSaveFlushMs : (double?)null, TimestampUtc = nowUtc });
            return result;
        }

        private void CompleteActiveEvent(ActiveEventWindow active)
        {
            if (active == null) return;
            if (!activeEvents.Remove(active)) return;
            pendingPostWindows.Add(new PendingPostWindow
            {
                Window = active.Window,
                RemainingFrames = postWindowFrames
            });
        }

        private static void ApplySaveFlush(EventHitchWindow window, double durationMs)
        {
            window.SyncSaveFlushCount++;
            window.SyncSaveFlushTotalMs += durationMs;
            if (durationMs > window.SyncSaveFlushMaxMs)
                window.SyncSaveFlushMaxMs = durationMs;
        }

        private List<double> SnapshotPreRing()
        {
            var list = new List<double>(preRingCount);
            int start = preRingCount == preRingBuffer.Length ? preRingHead : 0;
            for (int i = 0; i < preRingCount; i++)
                list.Add(preRingBuffer[(start + i) % preRingBuffer.Length]);
            return list;
        }

        private static double Percentile(List<double> sorted, double quantile)
        {
            if (sorted.Count == 0) return 0d;
            int idx = (int)Math.Ceiling(quantile * sorted.Count) - 1;
            if (idx < 0) idx = 0;
            if (idx >= sorted.Count) idx = sorted.Count - 1;
            return sorted[idx];
        }

        public readonly struct EventWindowScope : IDisposable
        {
            private readonly PlaytestTelemetryRecorder owner;
            private readonly ActiveEventWindow active;

            internal EventWindowScope(PlaytestTelemetryRecorder owner, ActiveEventWindow active)
            {
                this.owner = owner;
                this.active = active;
            }

            public EventHitchWindow Window => active?.Window;

            public void Dispose()
            {
                owner?.CompleteActiveEvent(active);
            }
        }
    }
}
