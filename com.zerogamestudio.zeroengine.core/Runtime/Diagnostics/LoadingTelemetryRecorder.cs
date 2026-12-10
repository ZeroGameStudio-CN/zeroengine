using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ZeroEngine.Core.Diagnostics
{
    public static class LoadingTelemetryRecorder
    {
        private static readonly List<LoadingTelemetrySample> Samples = new();

        public static long BeginPhase()
        {
            return Stopwatch.GetTimestamp();
        }

        public static void RecordPhase(string phaseName, long startTimestamp, bool succeeded)
        {
            RecordPhase(phaseName, startTimestamp, succeeded, null, null);
        }

        public static void RecordPhase(
            string phaseName,
            long startTimestamp,
            bool succeeded,
            string owner,
            string resourceKey)
        {
            var elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
            var elapsed = TimeSpan.FromSeconds((double)elapsedTicks / Stopwatch.Frequency);
            RecordPhase(phaseName, elapsed, succeeded, owner, resourceKey);
        }

        public static void RecordPhase(string phaseName, TimeSpan duration, bool succeeded)
        {
            RecordPhase(phaseName, duration, succeeded, null, null);
        }

        public static void RecordPhase(
            string phaseName,
            TimeSpan duration,
            bool succeeded,
            string owner,
            string resourceKey)
        {
            if (string.IsNullOrEmpty(phaseName))
            {
                return;
            }

            Samples.Add(new LoadingTelemetrySample(phaseName, duration, succeeded, DateTime.UtcNow, owner, resourceKey));
        }

        public static IReadOnlyList<LoadingTelemetrySample> GetSamples()
        {
            return Samples;
        }

        public static void Clear()
        {
            Samples.Clear();
        }
    }

    public readonly struct LoadingTelemetrySample
    {
        public LoadingTelemetrySample(
            string phaseName,
            TimeSpan duration,
            bool succeeded,
            DateTime recordedAtUtc,
            string owner = null,
            string resourceKey = null)
        {
            PhaseName = phaseName;
            Duration = duration;
            Succeeded = succeeded;
            RecordedAtUtc = recordedAtUtc;
            Owner = owner;
            ResourceKey = resourceKey;
        }

        public string PhaseName { get; }
        public TimeSpan Duration { get; }
        public bool Succeeded { get; }
        public DateTime RecordedAtUtc { get; }
        public string Owner { get; }
        public string ResourceKey { get; }
    }
}
