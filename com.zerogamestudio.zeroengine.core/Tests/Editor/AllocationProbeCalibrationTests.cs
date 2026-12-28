using System;
using NUnit.Framework;
using ZeroEngine.Testing.Allocations;
using ZeroEngine.Timing;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class AllocationProbeCalibrationTests
    {
        [TearDown]
        public void TearDown()
        {
            ManagedTimerScheduler.ResetAll();
        }

        [Test]
        public void Calibration_VerifiesPositiveSingleDoubleScalingAndNegativeZeroControl()
        {
            AllocationProbe.ResetCalibrationCache();
            var calibration = AllocationProbe.VerifyCalibration(forceRecalibrate: true);

            Assert.That(calibration.IsValid, Is.True, calibration.FailureReason);
            Assert.That(calibration.BaselineNoiseBytes, Is.Zero);
            Assert.That(calibration.NegativeControlBytes, Is.Zero);
            Assert.That(calibration.PositiveSingleBytes, Is.GreaterThanOrEqualTo(64 * 256));
            Assert.That(calibration.PositiveDoubleBytes, Is.GreaterThanOrEqualTo(128 * 256));
            Assert.That(calibration.PositiveDoubleBytes, Is.GreaterThan(calibration.PositiveSingleBytes));
        }

        [Test]
        public void AllocationAssert_Zero_DetectsRealAllocationAndPassesOnZeroAllocLoop()
        {
            byte[] sink = null;
            Assert.Throws<AllocationAssertionException>(() =>
                AllocationAssert.Zero(() => { sink = new byte[512]; }, operations: 1, warmupIterations: 2));
            Assert.That(sink, Is.Not.Null);

            int sum = 0;
            var measurement = AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 256; i++)
                    sum += i;
            }, operations: 256, warmupIterations: 4);

            Assert.That(sum, Is.GreaterThan(0));
            Assert.That(measurement.Bytes, Is.Zero);
            Assert.That(AllocationReport.Format("Sanity", measurement), Does.Contain("Calibration=Calibrated"));
        }

        [Test]
        public void ManagedTimerScheduler_SteadyStateActiveTick_AndCachedCallbackCompletion_AllocateZero()
        {
            ManagedTimerScheduler.ResetAll();
            ManagedTimerScheduler.EnsureCapacity(128);

            int fired = 0;
            Action cachedNotify = () => fired++;

            // 1) Active non-expiring timers tick at 0 B
            for (int i = 0; i < 64; i++)
                ManagedTimerScheduler.Start(100f, cachedNotify, loop: true);

            AllocationAssert.Zero(() =>
            {
                for (int f = 0; f < 64; f++)
                    ManagedTimerScheduler.Tick(0.016f, 0.016f);
            }, operations: 64, warmupIterations: 4, message: "ManagedTimerScheduler active non-expiring tick must allocate 0 B.");

            // 2) Expiring & re-starting with cached delegate within capacity allocates 0 B
            ManagedTimerScheduler.ResetAll();
            ManagedTimerScheduler.EnsureCapacity(128);

            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 64; i++)
                {
                    ManagedTimerScheduler.Start(0.01f, cachedNotify);
                    ManagedTimerScheduler.Tick(0.02f, 0.02f);
                }
            }, operations: 64, warmupIterations: 4, message: "ManagedTimerScheduler start+expire with cached Action within capacity must allocate 0 B.");

            Assert.That(fired, Is.GreaterThanOrEqualTo(64));
        }

        private sealed class StatefulTimerBox
        {
            public int Count;
            public int StopCount;
        }

        [Test]
        public void ManagedTimerScheduler_StartWithState_InvokesWithoutClosureAllocation_AndHonorsStopAndReentrantSafety()
        {
            ManagedTimerScheduler.ResetAll();
            ManagedTimerScheduler.EnsureCapacity(128);

            var box = new StatefulTimerBox();
            Action<StatefulTimerBox> onNotify = static state => state.Count++;
            Action<StatefulTimerBox> onStop = static state => state.StopCount++;

            var h1 = ManagedTimerScheduler.Start(0.01f, box, onNotify, onStop: onStop);
            Assert.That(ManagedTimerScheduler.IsActive(h1), Is.True);
            ManagedTimerScheduler.Tick(0.02f, 0.02f);
            Assert.That(box.Count, Is.EqualTo(1));
            Assert.That(box.StopCount, Is.EqualTo(1));

            // Manual stop invokes onStop with state without onNotify
            var h2 = ManagedTimerScheduler.Start(5f, box, onNotify, onStop: onStop);
            Assert.That(ManagedTimerScheduler.Stop(h2), Is.True);
            Assert.That(box.Count, Is.EqualTo(1));
            Assert.That(box.StopCount, Is.EqualTo(2));

            // Steady-state Start<TState> + expire allocates 0 B
            int before = box.Count;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 64; i++)
                {
                    ManagedTimerScheduler.Start(0.01f, box, onNotify, onStop: onStop);
                    ManagedTimerScheduler.Tick(0.02f, 0.02f);
                }
            }, operations: 64, warmupIterations: 4, message: "ManagedTimerScheduler.Start<TState> steady-state must allocate 0 B.");

            Assert.That(box.Count - before, Is.EqualTo(5 * 64));
        }
    }
}
