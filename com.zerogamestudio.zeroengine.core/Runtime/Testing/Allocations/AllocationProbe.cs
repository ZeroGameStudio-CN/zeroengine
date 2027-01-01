using System;
using System.Globalization;
using System.Text;
using Unity.Profiling;

namespace ZeroEngine.Testing.Allocations
{
    public enum AllocationCalibrationStatus : byte
    {
        Unverified = 0,
        Calibrated = 1,
        Failed = 2
    }

    public readonly struct AllocationCalibration
    {
        public AllocationCalibration(
            AllocationCalibrationStatus status,
            bool usedProfilerRecorder,
            long baselineNoiseBytes,
            long positiveSingleBytes,
            long positiveDoubleBytes,
            long negativeControlBytes,
            string failureReason)
        {
            Status = status;
            UsedProfilerRecorder = usedProfilerRecorder;
            BaselineNoiseBytes = baselineNoiseBytes;
            PositiveSingleBytes = positiveSingleBytes;
            PositiveDoubleBytes = positiveDoubleBytes;
            NegativeControlBytes = negativeControlBytes;
            FailureReason = failureReason ?? string.Empty;
        }

        public AllocationCalibrationStatus Status { get; }
        public bool UsedProfilerRecorder { get; }
        public long BaselineNoiseBytes { get; }
        public long PositiveSingleBytes { get; }
        public long PositiveDoubleBytes { get; }
        public long NegativeControlBytes { get; }
        public string FailureReason { get; }
        public bool IsValid => Status == AllocationCalibrationStatus.Calibrated;
    }

    public readonly struct AllocationMeasurement
    {
        public AllocationMeasurement(
            long bytes,
            int operations,
            int warmupIterations,
            AllocationCalibration calibration)
        {
            Bytes = bytes;
            Operations = operations > 0 ? operations : 1;
            WarmupIterations = warmupIterations < 0 ? 0 : warmupIterations;
            Calibration = calibration;
        }

        public long Bytes { get; }
        public int Operations { get; }
        public int WarmupIterations { get; }
        public AllocationCalibration Calibration { get; }
        public double BytesPerOperation => Bytes / (double)Operations;
    }

    public sealed class AllocationCalibrationException : InvalidOperationException
    {
        public AllocationCalibration Calibration { get; }

        public AllocationCalibrationException(string message, AllocationCalibration calibration)
            : base(message)
        {
            Calibration = calibration;
        }
    }

    public sealed class AllocationAssertionException : Exception
    {
        public AllocationMeasurement Measurement { get; }

        public AllocationAssertionException(string message, AllocationMeasurement measurement)
            : base(message)
        {
            Measurement = measurement;
        }
    }

    /// <summary>
    /// Calibrated synchronous managed-allocation probe for Unity Mono/IL2CPP and .NET test runners.
    /// Uses <see cref="ProfilerRecorder"/> ("GC Allocated In Frame") with mandatory positive (N &amp; 2N)
    /// and negative calibration controls so broken counters (e.g., Unity 6 Mono's
    /// <see cref="GC.GetAllocatedBytesForCurrentThread"/> returning 0) fail loudly instead of producing
    /// false-green zero-allocation tests.
    /// </summary>
    public static class AllocationProbe
    {
        private const int CalibrationChunkSize = 256;
        private const int CalibrationSingleCount = 64;
        private const int CalibrationDoubleCount = 128;
        private const long MinSingleExpectedBytes = CalibrationChunkSize * CalibrationSingleCount;
        private const long MinDoubleExpectedBytes = CalibrationChunkSize * CalibrationDoubleCount;

        private static byte[] calibrationSink;
        private static int negativeControlSink;
        private static bool hasCachedCalibration;
        private static AllocationCalibration cachedCalibration;

        private static readonly Action NoOpAction = static () => { };
        private static readonly Action PositiveSingleAction = static () => AllocateCalibrationChunks(CalibrationSingleCount);
        private static readonly Action PositiveDoubleAction = static () => AllocateCalibrationChunks(CalibrationDoubleCount);
        private static readonly Action NegativeControlAction = static () => RunZeroAllocControlLoop();

        public static void ResetCalibrationCache()
        {
            hasCachedCalibration = false;
            cachedCalibration = default;
            calibrationSink = null;
        }

        public static AllocationCalibration VerifyCalibration(bool forceRecalibrate = false)
        {
            if (!forceRecalibrate && hasCachedCalibration && cachedCalibration.IsValid)
                return cachedCalibration;

            var profilerResult = CalibrateWithProfilerRecorder();
            if (profilerResult.IsValid)
            {
                cachedCalibration = profilerResult;
                hasCachedCalibration = true;
                return profilerResult;
            }

            var threadResult = CalibrateWithThreadCounter();
            if (threadResult.IsValid)
            {
                cachedCalibration = threadResult;
                hasCachedCalibration = true;
                return threadResult;
            }

            string reason = $"ProfilerRecorder failed ({profilerResult.FailureReason}); ThreadCounter failed ({threadResult.FailureReason}).";
            var failed = new AllocationCalibration(
                AllocationCalibrationStatus.Failed,
                usedProfilerRecorder: false,
                baselineNoiseBytes: profilerResult.BaselineNoiseBytes,
                positiveSingleBytes: profilerResult.PositiveSingleBytes,
                positiveDoubleBytes: profilerResult.PositiveDoubleBytes,
                negativeControlBytes: profilerResult.NegativeControlBytes,
                failureReason: reason);
            cachedCalibration = failed;
            hasCachedCalibration = false;
            throw new AllocationCalibrationException(
                "AllocationProbe calibration failed: runtime cannot reliably distinguish allocating vs zero-alloc code. " + reason,
                failed);
        }

        public static AllocationMeasurement Measure(
            Action action,
            int operations = 1,
            int warmupIterations = 4,
            bool verifyCalibration = true)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (operations <= 0) throw new ArgumentOutOfRangeException(nameof(operations));
            if (warmupIterations < 0) throw new ArgumentOutOfRangeException(nameof(warmupIterations));

            AllocationCalibration calibration = verifyCalibration
                ? VerifyCalibration()
                : (hasCachedCalibration ? cachedCalibration : VerifyCalibration());

            for (int i = 0; i < warmupIterations; i++)
                action();

            long delta = calibration.UsedProfilerRecorder
                ? MeasureWithProfilerRecorder(action)
                : MeasureWithThreadCounter(action);

            return new AllocationMeasurement(delta, operations, warmupIterations, calibration);
        }

        private static AllocationCalibration CalibrateWithProfilerRecorder()
        {
            var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            try
            {
                if (!recorder.Valid)
                {
                    return new AllocationCalibration(
                        AllocationCalibrationStatus.Failed,
                        usedProfilerRecorder: true,
                        0, 0, 0, 0,
                        "ProfilerRecorder(\"GC Allocated In Frame\") is not valid in this runtime.");
                }

                // Warm up calibration delegates before sampling.
                NoOpAction();
                PositiveSingleAction();
                PositiveDoubleAction();
                NegativeControlAction();

                long baseline = SampleRecorderDelta(ref recorder, NoOpAction);
                long single = SampleRecorderDelta(ref recorder, PositiveSingleAction);
                long doubled = SampleRecorderDelta(ref recorder, PositiveDoubleAction);
                long negative = SampleRecorderDelta(ref recorder, NegativeControlAction);

                return EvaluateCalibration(true, baseline, single, doubled, negative);
            }
            finally
            {
                recorder.Dispose();
            }
        }

        private static AllocationCalibration CalibrateWithThreadCounter()
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            return new AllocationCalibration(
                AllocationCalibrationStatus.Failed,
                usedProfilerRecorder: false,
                0, 0, 0, 0,
                "GC.GetAllocatedBytesForCurrentThread() is not implemented on IL2CPP.");
#else
            NoOpAction();
            PositiveSingleAction();
            PositiveDoubleAction();
            NegativeControlAction();

            long baseline = MeasureWithThreadCounter(NoOpAction);
            long single = MeasureWithThreadCounter(PositiveSingleAction);
            long doubled = MeasureWithThreadCounter(PositiveDoubleAction);
            long negative = MeasureWithThreadCounter(NegativeControlAction);

            return EvaluateCalibration(false, baseline, single, doubled, negative);
#endif
        }

        private static AllocationCalibration EvaluateCalibration(
            bool usedProfilerRecorder,
            long baseline,
            long single,
            long doubled,
            long negative)
        {
            if (baseline != 0)
            {
                return new AllocationCalibration(
                    AllocationCalibrationStatus.Failed, usedProfilerRecorder, baseline, single, doubled, negative,
                    $"Empty no-op baseline allocated {baseline} B (expected 0 B).");
            }
            if (negative != 0)
            {
                return new AllocationCalibration(
                    AllocationCalibrationStatus.Failed, usedProfilerRecorder, baseline, single, doubled, negative,
                    $"Negative zero-alloc control allocated {negative} B (expected 0 B).");
            }
            if (single < MinSingleExpectedBytes)
            {
                return new AllocationCalibration(
                    AllocationCalibrationStatus.Failed, usedProfilerRecorder, baseline, single, doubled, negative,
                    $"Positive N control measured {single} B (expected >= {MinSingleExpectedBytes} B).");
            }
            if (doubled < MinDoubleExpectedBytes || doubled <= single)
            {
                return new AllocationCalibration(
                    AllocationCalibrationStatus.Failed, usedProfilerRecorder, baseline, single, doubled, negative,
                    $"Positive 2N control measured {doubled} B vs N={single} B (expected >= {MinDoubleExpectedBytes} B and > N).");
            }

            return new AllocationCalibration(
                AllocationCalibrationStatus.Calibrated,
                usedProfilerRecorder,
                baseline,
                single,
                doubled,
                negative,
                string.Empty);
        }

        private static long MeasureWithProfilerRecorder(Action action)
        {
            var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            try
            {
                if (!recorder.Valid)
                    throw new InvalidOperationException("ProfilerRecorder(\"GC Allocated In Frame\") became invalid.");
                return SampleRecorderDelta(ref recorder, action);
            }
            finally
            {
                recorder.Dispose();
            }
        }

        private const ProfilerRecorderOptions CurrentThreadGcAllocOptions =
            ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread;

        private static long SampleRecorderDelta(ref ProfilerRecorder recorder, Action action)
        {
            using var gcAlloc = new ProfilerRecorder("GC.Alloc", 1, CurrentThreadGcAllocOptions);
            bool trackThreadAllocs = gcAlloc.Valid;
            if (trackThreadAllocs)
                gcAlloc.Start();

            long before = recorder.CurrentValue;
            try
            {
                action();
            }
            finally
            {
                if (trackThreadAllocs)
                    gcAlloc.Stop();
            }

            long after = recorder.CurrentValue;
            long delta = after - before;
            if (trackThreadAllocs)
            {
                long threadAllocCount = gcAlloc.Count == 1 ? gcAlloc.GetSample(0).Count : 0;
                if (threadAllocCount == 0)
                    return 0;
                if (delta <= 0)
                    return threadAllocCount;
            }
            return delta;
        }

        private static long MeasureWithThreadCounter(Action action)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            throw new NotSupportedException("GC.GetAllocatedBytesForCurrentThread() is not implemented on IL2CPP.");
#else
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            long after = GC.GetAllocatedBytesForCurrentThread();
            return after - before;
#endif
        }

        private static void AllocateCalibrationChunks(int count)
        {
            byte[] last = null;
            for (int i = 0; i < count; i++)
                last = new byte[CalibrationChunkSize];
            calibrationSink = last;
        }

        private static void RunZeroAllocControlLoop()
        {
            int acc = negativeControlSink;
            for (int i = 0; i < 512; i++)
                acc = unchecked((acc * 31) ^ i);
            negativeControlSink = acc;
        }
    }

    public static class AllocationAssert
    {
        public static AllocationMeasurement Zero(
            Action action,
            int operations = 1,
            int warmupIterations = 4,
            string message = null)
        {
            var measurement = AllocationProbe.Measure(action, operations, warmupIterations, verifyCalibration: true);
            if (measurement.Bytes != 0)
            {
                string detail = AllocationReport.Format("ZeroAllocCheck", measurement);
                string full = string.IsNullOrEmpty(message)
                    ? $"Expected 0 managed bytes allocated, but measured {measurement.Bytes} B.\n{detail}"
                    : $"{message}\nExpected 0 managed bytes allocated, but measured {measurement.Bytes} B.\n{detail}";
                throw new AllocationAssertionException(full, measurement);
            }
            return measurement;
        }

        public static AllocationMeasurement AtMost(
            Action action,
            long maxBytes,
            int operations = 1,
            int warmupIterations = 4,
            string message = null)
        {
            if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            var measurement = AllocationProbe.Measure(action, operations, warmupIterations, verifyCalibration: true);
            if (measurement.Bytes > maxBytes)
            {
                string detail = AllocationReport.Format("BudgetAllocCheck", measurement);
                string full = string.IsNullOrEmpty(message)
                    ? $"Expected at most {maxBytes} B allocated, but measured {measurement.Bytes} B.\n{detail}"
                    : $"{message}\nExpected at most {maxBytes} B allocated, but measured {measurement.Bytes} B.\n{detail}";
                throw new AllocationAssertionException(full, measurement);
            }
            return measurement;
        }
    }

    public static class AllocationReport
    {
        public static string Format(string label, AllocationMeasurement measurement)
        {
            var inv = CultureInfo.InvariantCulture;
            var cal = measurement.Calibration;
            var sb = new StringBuilder(256);
            sb.Append('[').Append(string.IsNullOrEmpty(label) ? "Allocation" : label).Append("] ");
            sb.Append("Bytes=").Append(measurement.Bytes.ToString(inv));
            sb.Append(" | Ops=").Append(measurement.Operations.ToString(inv));
            sb.Append(" | B/op=").Append(measurement.BytesPerOperation.ToString("F2", inv));
            sb.Append(" | Warmup=").Append(measurement.WarmupIterations.ToString(inv));
            sb.Append(" | Calibration=").Append(cal.Status);
            sb.Append(" (source=").Append(cal.UsedProfilerRecorder ? "ProfilerRecorder" : "ThreadCounter");
            sb.Append(", N=").Append(cal.PositiveSingleBytes.ToString(inv));
            sb.Append(", 2N=").Append(cal.PositiveDoubleBytes.ToString(inv));
            sb.Append(", neg=").Append(cal.NegativeControlBytes.ToString(inv)).Append(')');
            return sb.ToString();
        }
    }
}
