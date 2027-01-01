using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.Timing.Tests
{
    public sealed class ManagedTimerSchedulerTests
    {
        [SetUp]
        public void SetUp()
        {
            ManagedTimerScheduler.ResetAll();
        }

        [TearDown]
        public void TearDown()
        {
            ManagedTimerScheduler.ResetAll();
        }

        [Test]
        public void OneShot_FiresOnce_TracksRemainingTime_AndInvokesOnStop()
        {
            int notified = 0;
            int stopped = 0;

            var handle = ManagedTimerScheduler.Start(
                duration: 1.0f,
                onNotify: () => notified++,
                loop: false,
                unscaled: false,
                onStop: () => stopped++);

            Assert.That(ManagedTimerScheduler.IsActive(handle), Is.True);
            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.EqualTo(1.0f).Within(0.0001f));

            ManagedTimerScheduler.Tick(0.4f, 0.4f);
            Assert.That(notified, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.EqualTo(0.6f).Within(0.0001f));

            ManagedTimerScheduler.Tick(0.6f, 0.6f);
            Assert.That(notified, Is.EqualTo(1));
            Assert.That(stopped, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(handle), Is.False);
            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.Null);
        }

        [Test]
        public void UnscaledTimer_IgnoresScaledDeltaTime()
        {
            int notified = 0;
            var handle = ManagedTimerScheduler.Start(0.5f, () => notified++, unscaled: true);

            ManagedTimerScheduler.Tick(scaledDeltaTime: 0f, unscaledDeltaTime: 0.25f);
            Assert.That(notified, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.EqualTo(0.25f).Within(0.0001f));

            ManagedTimerScheduler.Tick(scaledDeltaTime: 0f, unscaledDeltaTime: 0.25f);
            Assert.That(notified, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(handle), Is.False);
        }

        [Test]
        public void LoopTimer_LongFrame_FiresMultipleStepsAndPreservesRemainder()
        {
            int notified = 0;
            var handle = ManagedTimerScheduler.Start(0.25f, () => notified++, loop: true);

            ManagedTimerScheduler.Tick(0.6f, 0.6f);
            Assert.That(notified, Is.EqualTo(2));
            Assert.That(ManagedTimerScheduler.IsActive(handle), Is.True);
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.EqualTo(0.15f).Within(0.001f));

            ManagedTimerScheduler.Tick(0.15f, 0.15f);
            Assert.That(notified, Is.EqualTo(3));
        }

        [Test]
        public void PauseResumeAndSetTimeScale_ControlAdvancementIndependently()
        {
            int notified = 0;
            var handle = ManagedTimerScheduler.Start(1.0f, () => notified++);

            ManagedTimerScheduler.Pause(handle);
            Assert.That(ManagedTimerScheduler.IsActive(handle), Is.True);
            Assert.That(ManagedTimerScheduler.IsPlaying(handle), Is.False);
            ManagedTimerScheduler.SetTimeScale(handle, 0.5f);
            Assert.That(ManagedTimerScheduler.IsPlaying(handle), Is.False);
            ManagedTimerScheduler.Tick(2.0f, 2.0f);
            Assert.That(notified, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.EqualTo(1.0f).Within(0.0001f));

            ManagedTimerScheduler.Resume(handle);
            Assert.That(ManagedTimerScheduler.IsPlaying(handle), Is.True);
            ManagedTimerScheduler.SetTimeScale(handle, 0.5f);
            ManagedTimerScheduler.Tick(1.0f, 1.0f);
            Assert.That(notified, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(handle), Is.EqualTo(0.5f).Within(0.0001f));

            ManagedTimerScheduler.SetTimeScale(handle, 0f);
            ManagedTimerScheduler.Tick(5.0f, 5.0f);
            Assert.That(notified, Is.EqualTo(0));

            ManagedTimerScheduler.SetTimeScale(handle, 2f);
            ManagedTimerScheduler.Tick(0.25f, 0.25f);
            Assert.That(notified, Is.EqualTo(1));
        }

        [Test]
        public void ReentrantRestartInsideOnNotify_DoesNotCancelNewTimerOrDoubleFireSameTick()
        {
            var events = new List<string>();
            ManagedTimerHandle current = ManagedTimerHandle.None;

            current = ManagedTimerScheduler.Start(
                duration: 0.5f,
                onNotify: () =>
                {
                    events.Add("notify1");
                    // Mirrors TimerNotifier.Start(): stops old handle, starts replacement.
                    ManagedTimerScheduler.Stop(current);
                    current = ManagedTimerScheduler.Start(
                        duration: 0.2f,
                        onNotify: () => events.Add("notify2"),
                        onStop: () => events.Add("stop2"));
                },
                onStop: () => events.Add("stop1"));

            ManagedTimerScheduler.Tick(0.5f, 0.5f);

            Assert.That(events, Is.EqualTo(new[] { "notify1", "stop1" }));
            Assert.That(ManagedTimerScheduler.IsActive(current), Is.True);
            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.GetRemainingTime(current), Is.EqualTo(0.2f).Within(0.0001f));

            ManagedTimerScheduler.Tick(0.2f, 0.2f);
            Assert.That(events, Is.EqualTo(new[] { "notify1", "stop1", "notify2", "stop2" }));
            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void ZeroDuration_OneShotAndLoop_FireNextTickSafely()
        {
            int oneShotCount = 0;
            int loopCount = 0;

            var h1 = ManagedTimerScheduler.Start(0f, () => oneShotCount++, loop: false);
            var h2 = ManagedTimerScheduler.Start(0f, () => loopCount++, loop: true);

            ManagedTimerScheduler.Tick(0.016f, 0.016f);
            Assert.That(oneShotCount, Is.EqualTo(1));
            Assert.That(loopCount, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(h1), Is.False);
            Assert.That(ManagedTimerScheduler.IsActive(h2), Is.True);

            ManagedTimerScheduler.Tick(0.016f, 0.016f);
            Assert.That(oneShotCount, Is.EqualTo(1));
            Assert.That(loopCount, Is.EqualTo(2));
        }

        [Test]
        public void StaleHandle_CannotMutateReusedSlot()
        {
            int secondFired = 0;
            var first = ManagedTimerScheduler.Start(1f, () => { });
            ManagedTimerScheduler.Stop(first);
            ManagedTimerScheduler.Tick(0.016f, 0.016f);

            var second = ManagedTimerScheduler.Start(0.5f, () => secondFired++);

            // Operations on stale handle must be completely ignored.
            Assert.That(ManagedTimerScheduler.IsActive(first), Is.False);
            Assert.That(ManagedTimerScheduler.GetRemainingTime(first), Is.Null);
            ManagedTimerScheduler.Pause(first);
            ManagedTimerScheduler.SetTimeScale(first, 0f);
            Assert.That(ManagedTimerScheduler.Stop(first), Is.False);

            ManagedTimerScheduler.Tick(0.5f, 0.5f);
            Assert.That(secondFired, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(second), Is.False);
        }

        [Test]
        public void FifoOrder_PreservedAcrossActiveTimers()
        {
            var order = new List<int>();
            ManagedTimerScheduler.Start(0.5f, () => order.Add(1));
            ManagedTimerScheduler.Start(0.5f, () => order.Add(2));
            ManagedTimerScheduler.Start(0.5f, () => order.Add(3));

            ManagedTimerScheduler.Tick(0.5f, 0.5f);
            Assert.That(order, Is.EqualTo(new[] { 1, 2, 3 }));
        }

        [Test]
        public void StopWithoutTick_ReusesSlotsWithoutUnboundedGrowth()
        {
            for (int i = 0; i < 2000; i++)
            {
                var h = ManagedTimerScheduler.Start(1f, () => { });
                ManagedTimerScheduler.Stop(h);
            }

            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(0));
            int fired = 0;
            ManagedTimerScheduler.Start(0.1f, () => fired++);
            ManagedTimerScheduler.Tick(0.1f, 0.1f);
            Assert.That(fired, Is.EqualTo(1));
        }

        [Test]
        public void ResetAll_InvokesOnStopCallbacksForActiveTimers()
        {
            int stopCount = 0;
            var h = ManagedTimerScheduler.Start(1f, () => { }, onStop: () => stopCount++);
            Assert.That(ManagedTimerScheduler.IsActive(h), Is.True);

            ManagedTimerScheduler.ResetAll();
            Assert.That(stopCount, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(h), Is.False);
            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void ReentrantTickAndResetAllInsideCallback_DoNotDoubleFireOrThrow()
        {
            int reentrantFires = 0;
            ManagedTimerScheduler.Start(0.1f, () =>
            {
                reentrantFires++;
                ManagedTimerScheduler.Tick(0.1f, 0.1f);
            });
            ManagedTimerScheduler.Tick(0.1f, 0.1f);
            Assert.That(reentrantFires, Is.EqualTo(1));

            int secondCallbackFires = 0;
            ManagedTimerScheduler.Start(0.1f, () => ManagedTimerScheduler.ResetAll());
            ManagedTimerScheduler.Start(0.1f, () => secondCallbackFires++);
            Assert.DoesNotThrow(() => ManagedTimerScheduler.Tick(0.1f, 0.1f));
            Assert.That(secondCallbackFires, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void Advance_PartialAndCompletion_PreservesPauseAndFiresPausedOnCompletion()
        {
            int fired = 0;
            int stopped = 0;
            var h = ManagedTimerScheduler.Start(5f, () => fired++, loop: false, onStop: () => stopped++);
            ManagedTimerScheduler.Pause(h);
            ManagedTimerScheduler.SetTimeScale(h, 0f);

            // Partial advance while paused keeps timer paused and does not fire.
            Assert.That(ManagedTimerScheduler.Advance(h, 2f), Is.True);
            Assert.That(fired, Is.EqualTo(0));
            Assert.That(ManagedTimerScheduler.IsActive(h), Is.True);
            Assert.That(ManagedTimerScheduler.GetRemainingTime(h), Is.EqualTo(3f).Within(0.0001f));
            ManagedTimerScheduler.Tick(10f, 10f);
            Assert.That(fired, Is.EqualTo(0), "Paused timer must stay paused after partial Advance.");

            // Completion advance while paused fires immediately and synchronously (DOTween.Goto parity).
            Assert.That(ManagedTimerScheduler.Advance(h, 3f), Is.True);
            Assert.That(fired, Is.EqualTo(1));
            Assert.That(stopped, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(h), Is.False);
            Assert.That(ManagedTimerScheduler.Advance(h, 1f), Is.False);
        }

        [Test]
        public void Advance_RejectsInvalidLoopAndNonFinite_AndPreventsReentrantDoubleFire()
        {
            int loopHits = 0;
            var loopH = ManagedTimerScheduler.Start(1f, () => loopHits++, loop: true);
            Assert.That(ManagedTimerScheduler.Advance(loopH, 2f), Is.False);
            Assert.That(loopHits, Is.EqualTo(0));

            int hits = 0;
            ManagedTimerHandle h = ManagedTimerHandle.None;
            ManagedTimerHandle spawned = ManagedTimerHandle.None;
            h = ManagedTimerScheduler.Start(5f, () =>
            {
                hits++;
                // Re-entrant advance on self must return false; newly scheduled timer must not inherit excess.
                Assert.That(ManagedTimerScheduler.Advance(h, 10f), Is.False);
                if (hits == 1)
                    spawned = ManagedTimerScheduler.Start(5f, () => hits++);
            });

            Assert.That(ManagedTimerScheduler.Advance(h, 0f), Is.False);
            Assert.That(ManagedTimerScheduler.Advance(h, -1f), Is.False);
            Assert.That(ManagedTimerScheduler.Advance(h, float.NaN), Is.False);
            Assert.That(ManagedTimerScheduler.Advance(h, float.PositiveInfinity), Is.False);

            Assert.That(ManagedTimerScheduler.Advance(h, 100f), Is.True);
            Assert.That(hits, Is.EqualTo(1));
            Assert.That(ManagedTimerScheduler.IsActive(spawned), Is.True);
            Assert.That(ManagedTimerScheduler.GetRemainingTime(spawned), Is.EqualTo(5f).Within(0.0001f));
        }

        [Test]
        public void OrphanDriver_UpdateDoesNotTickAndSelfDestructs_AndResetAllPurgesStrays()
        {
            var driverType = typeof(ManagedTimerScheduler).GetNestedType("ManagedTimerDriver", System.Reflection.BindingFlags.NonPublic);
            Assert.That(driverType, Is.Not.Null);
            var updateMethod = driverType.GetMethod("Update", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(updateMethod, Is.Not.Null);

            int fired = 0;
            // Use 0f duration so even Time.deltaTime == 0f in EditMode would fire if Tick() ran unguarded.
            var handle = ManagedTimerScheduler.Start(0f, () => fired++);
            var orphanGo = new UnityEngine.GameObject("OrphanTimerDriverTest");
            try
            {
                var orphan = orphanGo.AddComponent(driverType);
                // Active static driver is null (simulating Domain Reload); orphan Update must self-destruct without ticking.
                updateMethod.Invoke(orphan, null);
                Assert.That(fired, Is.EqualTo(0));
                Assert.That(ManagedTimerScheduler.IsActive(handle), Is.True);
                Assert.That(orphanGo == null, Is.True);
            }
            finally
            {
                if (orphanGo != null)
                    UnityEngine.Object.DestroyImmediate(orphanGo);
            }

            // ResetAll(destroyDriver: true) must also sweep any stray ManagedTimerDriver left without static reference.
            var strayGo = new UnityEngine.GameObject("StrayTimerDriverTest");
            try
            {
                strayGo.AddComponent(driverType);
                ManagedTimerScheduler.ResetAll(destroyDriver: true);
                Assert.That(strayGo == null, Is.True);
            }
            finally
            {
                if (strayGo != null)
                    UnityEngine.Object.DestroyImmediate(strayGo);
            }
        }
    }
}
