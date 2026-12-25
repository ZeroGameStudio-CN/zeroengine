using System;
using NUnit.Framework;
using ZeroEngine.Clock.Unity;

namespace ZeroEngine.Clock.Tests
{
    public sealed class TrustedUtcClockTests
    {
        private static readonly DateTime Epoch = new DateTime(2026, 12, 31, 23, 59, 59, DateTimeKind.Utc);
        private DateTime device;
        private TimeSpan elapsed;
        private Store store;

        [SetUp]
        public void SetUp()
        {
            device = Epoch;
            elapsed = TimeSpan.Zero;
            store = new Store();
        }

        private sealed class Store : IUtcAnchorStore
        {
            internal UtcAnchor Value;
            internal int Saves;
            internal bool Fail;
            public bool TryLoad(out UtcAnchor value)
            {
                value = Value;
                return Saves > 0;
            }
            public void Save(UtcAnchor value)
            {
                Saves++;
                if (Fail) throw new InvalidOperationException();
                Value = value;
            }
        }

        private TrustedUtcClock Clock(Func<DateTime?> platform = null) =>
            new TrustedUtcClock(platform, store, deviceUtc: () => device, elapsed: () => elapsed);

        [Test]
        public void HotReadsReusePlatformSampleAndDoNotTouchPersistence()
        {
            int polls = 0;
            var clock = Clock(() => { polls++; return Epoch; });
            Assert.AreEqual(Epoch, clock.UtcNow);
            elapsed += TimeSpan.FromSeconds(2);
            for (int i = 0; i < 10000; i++) clock.GetReading();
            Assert.AreEqual(1, polls);
            Assert.AreEqual(1, store.Saves);
            Assert.AreEqual(Epoch.AddSeconds(2), clock.UtcNow);
            Assert.IsFalse(clock.ApplyNetworkUtcCalibration(Epoch.AddDays(1)));
        }

        [Test]
        public void DisconnectUsesElapsedTimeThenExpiresAndCanRecover()
        {
            DateTime? platform = Epoch;
            var clock = Clock(() => platform);
            Assert.IsTrue(clock.TryGetVerifiedUtc(out var start));
            platform = null;
            device = Epoch.AddYears(4);
            elapsed = TimeSpan.FromHours(2);
            Assert.AreEqual(start.AddHours(2), clock.UtcNow);
            elapsed = TimeSpan.FromHours(25);
            Assert.IsFalse(clock.TryGetVerifiedUtc(out var expired));
            Assert.AreEqual(default(DateTime), expired);
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(Epoch.AddHours(25)));
            Assert.AreEqual(UtcSource.Https, clock.GetReading().Source);
            platform = Epoch.AddHours(26);
            Assert.IsTrue(clock.RefreshPlatform());
            Assert.AreEqual(UtcSource.Platform, clock.GetReading().Source);
        }

        [Test]
        public void PlatformErrorAndColdOfflineBootNeverBecomeVerified()
        {
            var clock = Clock(() => throw new InvalidOperationException());
            Assert.IsFalse(clock.TryGetVerifiedUtc(out _));
            Assert.AreEqual(UtcSource.Device, clock.GetReading().Source);
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(Epoch));
            Assert.IsTrue(clock.TryGetVerifiedUtc(out _));
            Assert.IsFalse(Clock(() => DateTime.MinValue).TryGetVerifiedUtc(out _));
            Assert.IsFalse(default(UtcReading).IsVerified);
        }

        [Test]
        public void RealSyncCanRepairFutureWatermarkAcrossRestarts()
        {
            device = Epoch.AddYears(5);
            Clock().GetReading();
            device = Epoch;
            var clock = Clock();
            Assert.AreEqual(UtcTrust.Suspicious, clock.GetReading().Trust);
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(Epoch));
            Assert.AreEqual(UtcTrust.Unverified, Clock().GetReading().Trust);
            Assert.AreEqual(Epoch.Ticks, store.Value.HighWaterUtcTicks);
        }

        [Test]
        public void DriftToleranceIsInclusiveAndBadStoreIsRateLimited()
        {
            store.Fail = true;
            var clock = Clock();
            device = Epoch.AddMinutes(10);
            Assert.AreEqual(UtcTrust.Unverified, clock.GetReading().Trust);
            device = device.AddTicks(1);
            Assert.AreEqual(UtcTrust.Suspicious, clock.GetReading().Trust);
            device = Epoch;
            for (int i = 0; i < 100; i++) clock.GetReading();
            Assert.AreEqual(1, store.Saves);
        }

        [TestCase("http://time.invalid/", false)]
        [TestCase("https://user@time.invalid/", false)]
        [TestCase("https://time.invalid/status", true)]
        public void OnlyHttpsEndpoints(string address, bool valid) =>
            Assert.AreEqual(valid, UtcHttpDate.IsEndpoint(address));

        [TestCase(200, null, 1, true)]
        [TestCase(204, "0", 3, true)]
        [TestCase(301, null, 1, false)]
        [TestCase(404, null, 1, false)]
        [TestCase(503, null, 1, false)]
        [TestCase(200, "1", 1, false)]
        [TestCase(200, "invalid", 1, false)]
        [TestCase(200, null, 6, false)]
        public void RejectErrorsCachedDatesAndSlowResponses(int status, string age, int seconds, bool valid)
        {
            Assert.AreEqual(valid, UtcHttpDate.TryRead(status, Epoch.ToString("R"), age,
                TimeSpan.FromSeconds(seconds), out var utc));
            Assert.AreEqual(valid ? Epoch : default, utc);
            Assert.IsFalse(TrustedUtcClock.TryParseHttpDate("2026-12-31", out _));
        }

        [Test]
        public void ResetOfMonotonicSourceDoesNotRenewTrust()
        {
            elapsed = TimeSpan.FromMinutes(2);
            var clock = Clock();
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(Epoch));
            Assert.IsTrue(clock.HasFreshAnchor);
            elapsed = TimeSpan.Zero;
            Assert.IsFalse(clock.HasFreshAnchor);
            Assert.IsFalse(clock.TryGetVerifiedUtc(out _));
        }

        [Test]
        public void CorruptWatermarkRecoversOnGoodPlatformSampleAndStaysOfflineOnNextBoot()
        {
            store.Saves = 1;
            store.Value = new UtcAnchor(Epoch.Ticks, Epoch.Ticks, "broken");
            DateTime? platform = null;
            var clock = Clock(() => platform);
            Assert.AreEqual(UtcTrust.Suspicious, clock.GetReading().Trust);
            platform = Epoch;
            Assert.IsTrue(clock.RefreshPlatform());
            Assert.IsTrue(clock.TryGetVerifiedUtc(out _));
            Assert.AreEqual(UtcTrust.Unverified, Clock().GetReading().Trust);
        }

        [Test]
        public void InvalidLocalClockCanRecoverWithoutOverflow()
        {
            device = DateTime.MaxValue;
            var clock = Clock();
            elapsed = TimeSpan.FromHours(2);
            device = Epoch;
            Assert.AreEqual(UtcTrust.Suspicious, clock.GetReading().Trust);
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(Epoch));
            Assert.AreEqual(Epoch, clock.UtcNow);
        }

        [TestCase(200, "no-store", null, true)]
        [TestCase(200, "private, NO-STORE", "0", true)]
        [TestCase(200, null, "0", false)]
        [TestCase(200, "public, max-age=60", null, false)]
        [TestCase(200, "x-no-store", null, false)]
        [TestCase(200, "no-store", "1", false)]
        [TestCase(204, "no-store", null, false)]
        [TestCase(404, "no-store", null, false)]
        public void StrictDatePolicyRequiresUncachedOk(int status, string cache, string age, bool valid)
        {
            Assert.AreEqual(valid, UtcHttpDate.TryReadUncached(status, Epoch.ToString("R"), age,
                cache, TimeSpan.FromMilliseconds(250), out var utc));
            Assert.AreEqual(valid ? Epoch : default, utc);
        }

        [Test]
        public void ReadsReuseOneSampleAndResumeRecoversWithoutDeviceTime()
        {
            int polls = 0;
            DateTime? sample = null;
            var core = Clock(() => { polls++; return sample; });
            using var session = new UnityUtcSynchronizer(core, null, realtime: () => elapsed.TotalSeconds);
            for (int i = 0; i < 200; i++) Assert.IsFalse(session.TryGetVerifiedUtc(out _));
            Assert.AreEqual(1, polls);
            int updates = 0;
            session.Calibrated += () => updates++;
            sample = Epoch;
            session.Resume();
            sample = null;
            elapsed = TimeSpan.FromSeconds(2);
            device = Epoch.AddDays(-1);
            Assert.AreEqual(Epoch.AddSeconds(2), session.UtcNow);
            Assert.AreEqual(new DateTimeOffset(Epoch.AddSeconds(2)).ToUnixTimeSeconds(), session.UnixSeconds);
            Assert.AreEqual(1, updates);
            Assert.AreEqual(2, polls);
            elapsed = TimeSpan.FromHours(25);
            Assert.IsFalse(session.TryGetVerifiedUtc(out _));
            session.Dispose();
            Assert.IsFalse(session.TryGetVerifiedUtc(out _));
        }

        [Test]
        public void VerifiedPlatformSkipsNetworkEvenWhenUrlsWereConfigured()
        {
            using var session = new UnityUtcSynchronizer(Clock(() => Epoch), new[] { "https://time.invalid/" });
            session.Tick();
            Assert.IsFalse(session.IsInFlight);
            Assert.IsTrue(session.TryGetVerifiedUtc(out _));
            Assert.IsFalse(session.TryStart());
        }

        [Test]
        public void NoEndpointsOrDisposedTransportNeverStarts()
        {
            using var transport = new UnityUtcSynchronizer(Clock(), new[] { "", "http://test.invalid/" });
            Assert.IsFalse(transport.TryStart());
            transport.Tick();
            transport.Resume();
            Assert.IsFalse(transport.IsInFlight);
            transport.Dispose();
            Assert.IsFalse(transport.TryStart());
        }

        [Test]
        public void UnixMillisecondsParserCompensatesHalfRttAndRejectsInvalidOrOutOfRange()
        {
            long epochMs = new DateTimeOffset(Epoch).ToUnixTimeMilliseconds();
            Assert.IsTrue(UtcHttpDate.TryReadUnixMilliseconds(epochMs.ToString(), TimeSpan.FromMilliseconds(400), out var utc));
            Assert.AreEqual(Epoch.AddMilliseconds(200), utc);
            Assert.AreEqual(DateTimeKind.Utc, utc.Kind);

            Assert.IsTrue(UtcHttpDate.TryReadUnixMilliseconds($"  {epochMs}  ", TimeSpan.Zero, out var zeroRtt));
            Assert.AreEqual(Epoch, zeroRtt);

            // Reject negative RTT, RTT > 5s, non-integer, and out-of-range years (including post-compensation overflow past 2099).
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds(epochMs.ToString(), TimeSpan.FromMilliseconds(-1), out _));
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds(epochMs.ToString(), TimeSpan.FromMilliseconds(5001), out _));
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds("not-a-number", TimeSpan.Zero, out _));
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds("1700000000000.5", TimeSpan.Zero, out _));
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds("", TimeSpan.Zero, out _));

            long pre2020 = new DateTimeOffset(new DateTime(2019, 12, 31, 23, 59, 59, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds(pre2020.ToString(), TimeSpan.FromSeconds(2), out _));

            long end2099 = new DateTimeOffset(new DateTime(2099, 12, 31, 23, 59, 59, 500, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
            Assert.IsFalse(UtcHttpDate.TryReadUnixMilliseconds(end2099.ToString(), TimeSpan.FromSeconds(2), out _));
        }

        [Test]
        public void OptionalHttpDateRttCompensationAppliesExactlyOnce()
        {
            var rtt = TimeSpan.FromMilliseconds(600);
            Assert.IsTrue(UnityUtcSynchronizer.ResolveHttpDateResponse(
                200, Epoch.ToString("R"), "0", "no-store",
                requireNoStore: true, compensateHttpDateRtt: false, rtt, out var rawUtc));
            Assert.AreEqual(Epoch, rawUtc);

            Assert.IsTrue(UnityUtcSynchronizer.ResolveHttpDateResponse(
                200, Epoch.ToString("R"), "0", "no-store",
                requireNoStore: true, compensateHttpDateRtt: true, rtt, out var adjustedUtc));
            Assert.AreEqual(Epoch.AddMilliseconds(300), adjustedUtc);

            // Compensation pushing past 2099 must fail closed.
            var maxBoundary = new DateTime(2099, 12, 31, 23, 59, 59, DateTimeKind.Utc);
            Assert.IsFalse(UnityUtcSynchronizer.ResolveHttpDateResponse(
                200, maxBoundary.ToString("R"), "0", "no-store",
                requireNoStore: true, compensateHttpDateRtt: true, TimeSpan.FromSeconds(4), out _));
        }

        [Test]
        public void MonotonicTimerFaultPreservesBaselineContinuityAndInvalidatesVerifiedAnchor()
        {
            double native = 180000.0; // Simulate OS uptime offset far larger than Unity startup time.
            double fallback = 5.0;
            bool failNative = false;
            DateTime? platform = Epoch;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => platform,
                store: store,
                endpoints: null,
                options: null,
                deviceUtc: () => device,
                nativeSource: () => failNative ? throw new InvalidOperationException("timer fault") : native,
                fallbackSource: () => fallback);

            Assert.IsTrue(sync.TryGetVerifiedUtc(out var verifiedStart));
            Assert.AreEqual(Epoch, verifiedStart);

            // Advance normally including simulated suspend time (e.g. 2h sleep where OS timer kept advancing).
            platform = null;
            native += 7200.0;
            fallback += 10.0;
            device = Epoch.AddHours(2);
            Assert.IsTrue(sync.TryGetVerifiedUtc(out var afterSleep));
            Assert.AreEqual(Epoch.AddHours(2), afterSleep);

            // Native timer suddenly fails mid-session: fallback must remain continuous (no jump to 15s)
            // and invalidate the previously verified anchor until fresh calibration succeeds.
            failNative = true;
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
            var afterFaultReading = sync.GetReading();
            Assert.AreEqual(UtcSource.Device, afterFaultReading.Source);
            Assert.AreEqual(UtcTrust.Unverified, afterFaultReading.Trust);

            // Fallback keeps advancing continuously without falsely triggering rollback/drift.
            fallback += 30.0;
            device = device.AddSeconds(30);
            var continued = sync.GetReading();
            Assert.AreEqual(UtcSource.Device, continued.Source);
            Assert.AreEqual(UtcTrust.Unverified, continued.Trust);

            // Fresh platform sample re-establishes Verified trust on the continuous fallback timeline.
            platform = device;
            sync.OnApplicationPause(false);
            Assert.IsTrue(sync.TryGetVerifiedUtc(out var recovered));
            Assert.AreEqual(device, recovered);
        }

        [Test]
        public void MonotonicTimerBackwardDropTriggersFaultAndInvalidatesAnchor()
        {
            double native = 500.0;
            double fallback = 10.0;
            DateTime? platform = Epoch;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => platform,
                store: store,
                endpoints: null,
                options: null,
                deviceUtc: () => device,
                nativeSource: () => native,
                fallbackSource: () => fallback);

            Assert.IsTrue(sync.TryGetVerifiedUtc(out _));

            // Simulate backward jump in native timer while platform is absent.
            platform = null;
            native = 100.0;
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
            Assert.AreEqual(UtcTrust.Unverified, sync.GetReading().Trust);
        }

        [Test]
        public void LongSleepBeyondMaxVerifiedAgeExpiresGracefullyAndPauseResumeRecovers()
        {
            double native = 1000.0;
            double fallback = 0.0;
            DateTime? platform = Epoch;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => platform,
                store: store,
                endpoints: null,
                options: null,
                deviceUtc: () => device,
                nativeSource: () => native,
                fallbackSource: () => fallback);

            Assert.IsTrue(sync.TryGetVerifiedUtc(out _));
            platform = null;
            native += TimeSpan.FromHours(25).TotalSeconds;
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
            Assert.AreEqual("AnchorExpired", sync.GetReading().Reason);

            // Pause=true is a no-op; Pause=false forwards to Resume() and re-verifies via platform.
            platform = Epoch.AddHours(25);
            sync.OnApplicationPause(true);
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
            sync.OnApplicationPause(false);
            Assert.IsTrue(sync.TryGetVerifiedUtc(out var resumed));
            Assert.AreEqual(Epoch.AddHours(25), resumed);
        }

        [Test]
        public void HttpCompletionAcrossNativeFault_RejectsCalibrationWithoutPersistOrEvent()
        {
            double native = 100.0;
            double fallback = 10.0;
            bool failOnNextRead = false;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: null,
                store: store,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: () => failOnNextRead ? throw new InvalidOperationException("completion fault") : native,
                fallbackSource: () => fallback);

            int events = 0;
            sync.Calibrated += () => events++;
            int savesBefore = store.Saves;

            double sent = sync.ReadSecondsForTesting();
            int sentFault = sync.CurrentTimerFaultCount;
            native += 0.2;
            failOnNextRead = true;

            bool accepted = sync.CompleteHttpSampleForTesting(
                sent, sentFault, 200, Epoch.ToString("R"), "0", "no-store");

            Assert.IsFalse(accepted);
            Assert.AreEqual(0, events);
            Assert.AreEqual(savesBefore, store.Saves);
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
        }

        [Test]
        public void FallbackTimerBackwardDropAndDelayedOrigin_InvalidatesAnchorAndPreservesContinuousBaseline()
        {
            // Case A: Fallback-only mode drops backward (700 -> 5): must increment fault generation,
            // invalidate anchor, reject cross-fault HTTP, and keep advancing continuously without freezing.
            double fb = 700.0;
            DateTime? platform = Epoch;
            using var fallbackSync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => platform,
                store: store,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: null,
                fallbackSource: () => fb);

            Assert.IsTrue(fallbackSync.TryGetVerifiedUtc(out _));
            platform = null;
            double sent = fallbackSync.ReadSecondsForTesting();
            int sentFault = fallbackSync.CurrentTimerFaultCount;

            fb = 5.0;
            Assert.IsFalse(fallbackSync.CompleteHttpSampleForTesting(
                sent, sentFault, 200, Epoch.ToString("R"), "0", "no-store"));
            Assert.IsFalse(fallbackSync.TryGetVerifiedUtc(out _));
            Assert.AreEqual(700.0, fallbackSync.ReadSecondsForTesting(), 0.001);

            fb = 10.0;
            Assert.AreEqual(705.0, fallbackSync.ReadSecondsForTesting(), 0.001);

            // Case B: Native timer at 100000 faults while first fallback read returns NaN, then 1200, then 1205.
            double native = 100000.0;
            bool failNative = false;
            double delayedFb = double.NaN;
            using var delayedOriginSync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: null,
                store: null,
                endpoints: null,
                options: null,
                deviceUtc: () => device,
                nativeSource: () => failNative ? throw new InvalidOperationException() : native,
                fallbackSource: () => delayedFb);

            Assert.AreEqual(100000.0, delayedOriginSync.ReadSecondsForTesting(), 0.001);
            failNative = true;
            Assert.AreEqual(100000.0, delayedOriginSync.ReadSecondsForTesting(), 0.001);

            delayedFb = 1200.0;
            Assert.AreEqual(100000.0, delayedOriginSync.ReadSecondsForTesting(), 0.001);

            delayedFb = 1205.0;
            Assert.AreEqual(100005.0, delayedOriginSync.ReadSecondsForTesting(), 0.001);
        }

        [Test]
        public void RapidFocusAndPauseResume_DeduplicatesPlatformPollAndCalibrationEvent()
        {
            double native = 50.0;
            int polls = 0;
            int events = 0;
            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => { polls++; return Epoch; },
                store: store,
                endpoints: null,
                options: null,
                deviceUtc: () => device,
                nativeSource: () => native,
                fallbackSource: () => native);

            sync.Calibrated += () => events++;
            sync.Resume();
            sync.OnApplicationPause(false);

            Assert.AreEqual(1, polls);
            Assert.AreEqual(1, events);

            // After the foreground deduplication window elapses, a new resume polls again.
            native += 2.0;
            sync.OnApplicationPause(false);
            Assert.AreEqual(2, polls);
            Assert.AreEqual(2, events);

            // Failed/null platform polls are also deduplicated within the 1s foreground window and reset on timer fault.
            double failNative = 50.0;
            double failFb = 50.0;
            int failPolls = 0;
            using var failSync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => { failPolls++; return null; },
                store: null,
                endpoints: null,
                options: null,
                deviceUtc: () => device,
                nativeSource: () => failNative,
                fallbackSource: () => failFb);

            failSync.Resume();
            failNative += 0.15;
            failSync.OnApplicationPause(false);
            Assert.AreEqual(1, failPolls);

            // Native backward drop resets deduplication window immediately.
            failNative = 10.0;
            failSync.OnApplicationPause(false);
            Assert.AreEqual(2, failPolls);
        }

        [Test]
        public void GetReadingWithNetworkEndpoints_SamplesOwnedTimerOnceAndNeverReturnsStaleVerified()
        {
            double native = 100.0;
            double fallback = 5.0;
            int nativeReads = 0;
            DateTime? platform = Epoch;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => platform,
                store: store,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: () => { nativeReads++; return native; },
                fallbackSource: () => fallback);

            Assert.IsTrue(sync.TryGetVerifiedUtc(out _));

            // Advance past 60s platform poll interval with platform offline so GetReading hits network scheduling.
            platform = null;
            native = 161.0;
            nativeReads = 0;
            sync.GetReading();
            Assert.AreEqual(1, nativeReads, "GetReading must sample ownedTimer at most once even when starting HTTP.");

            // Non-200 HTTP completion backoff also samples ownedTimer at most once.
            native = 161.2;
            nativeReads = 0;
            Assert.IsFalse(sync.CompleteHttpSampleForTesting(161.0, sync.CurrentTimerFaultCount, 503, null, null, null));
            Assert.AreEqual(1, nativeReads, "HTTP error/backoff path must sample ownedTimer at most once.");
        }

        [Test]
        public void UnhealthyTimerOutage_BlocksVerifiedAnchorsAndPreventsHttpStormUntilRecovery()
        {
            double native = 100000.0;
            double fallback = double.NaN;
            bool failNative = false;
            DateTime? platform = Epoch;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => platform,
                store: store,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: () => failNative ? throw new InvalidOperationException("native dead") : native,
                fallbackSource: () => fallback);

            Assert.IsTrue(sync.TryGetVerifiedUtc(out _));

            // Both native and fallback fail -> timer has no valid baseline.
            failNative = true;
            sync.Resume(); // Platform is still non-null, but must NOT establish a Verified holdover without a timer baseline.
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
            Assert.IsFalse(sync.IsInFlight);

            // Repeated reads during continuous NaN outage must not increment FaultCount repeatedly or spawn HTTP storms.
            int faultCountAfterOutage = sync.CurrentTimerFaultCount;
            for (int i = 0; i < 10; i++)
            {
                var r = sync.GetReading();
                Assert.IsFalse(r.IsVerified);
                Assert.IsFalse(sync.IsInFlight);
            }
            Assert.AreEqual(faultCountAfterOutage, sync.CurrentTimerFaultCount);

            // 25 hours later, platform is offline and fallback recovers: clock must remain Unverified (no stale Verified anchor).
            platform = null;
            device = Epoch.AddHours(25);
            fallback = 5000.0;
            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));

            // Once platform becomes available again on the recovered valid baseline, Resume re-verifies cleanly.
            platform = device;
            sync.Resume();
            Assert.IsTrue(sync.TryGetVerifiedUtc(out var recovered));
            Assert.AreEqual(device, recovered);
        }

        [Test]
        public void ColdStartWithoutValidTimerBaseline_NeverPollsPlatformOrPersistsVerifiedAnchor()
        {
            int polls = 0;
            double fb = double.NaN;
            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: () => { polls++; return Epoch; },
                store: store,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: null,
                fallbackSource: () => fb);

            Assert.IsFalse(sync.TryGetVerifiedUtc(out _));
            Assert.AreEqual(0, polls);
            Assert.IsFalse(store.Value.HasVerified);
            Assert.IsFalse(sync.IsInFlight);

            // Once fallback delivers a valid baseline, calibration resumes cleanly.
            fb = 12.0;
            Assert.IsTrue(sync.TryGetVerifiedUtc(out var verified));
            Assert.AreEqual(Epoch, verified);
            Assert.AreEqual(1, polls);
        }

        [Test]
        public void ConsecutiveFallbackRollbacks_ThrottleFaultAndHttpStormUntilMonotonicRecovery()
        {
            double fb = 100.0;
            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: null,
                store: null,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: null,
                fallbackSource: () => fb);

            sync.GetReading();
            Assert.IsTrue(sync.IsInFlight);

            // 10 consecutive backward drops must trigger only 1 fault transition and stop starting new HTTP requests.
            for (int v = 99; v >= 90; v--)
            {
                fb = v;
                sync.GetReading();
                Assert.IsFalse(sync.IsInFlight);
            }
            Assert.AreEqual(1, sync.CurrentTimerFaultCount);

            // Monotonic recovery (90 -> 95) advances continuously from 100 to 105 and restores scheduling.
            fb = 95.0;
            Assert.AreEqual(105.0, sync.ReadSecondsForTesting(), 0.001);
            Assert.AreEqual(2, sync.CurrentTimerFaultCount);
        }

        [Test]
        public void ShortPlatformPollInterval_StillDeduplicatesRapidResumeAttempts()
        {
            foreach (int intervalMs in new[] { 100, 0 })
            {
                double native = 100.0;
                int polls = 0;
                var opts = new UtcClockOptions { PlatformPollInterval = TimeSpan.FromMilliseconds(intervalMs) };
                using var sync = UnityUtcSynchronizer.CreateForTesting(
                    platformUtc: () => { polls++; throw new InvalidOperationException("sdk down"); },
                    store: null,
                    endpoints: null,
                    options: opts,
                    deviceUtc: () => device,
                    nativeSource: () => native,
                    fallbackSource: () => native);

                sync.Resume();
                native += 0.15;
                sync.OnApplicationPause(false);
                Assert.AreEqual(1, polls, $"PlatformPollInterval={intervalMs}ms must not bypass 1s Resume deduplication.");
            }
        }

        [Test]
        public void SuccessfulCalibration_ReusesSingleTimerSampleAcrossSynchronousCalibratedSubscribers()
        {
            double native = 100.0;
            int reads = 0;
            bool failSecondRead = false;

            using var sync = UnityUtcSynchronizer.CreateForTesting(
                platformUtc: null,
                store: store,
                endpoints: new[] { "https://time.invalid/" },
                options: null,
                deviceUtc: () => device,
                nativeSource: () =>
                {
                    reads++;
                    if (failSecondRead && reads > 1)
                        return double.NaN;
                    return native;
                },
                fallbackSource: () => double.NaN);

            bool subscriberSawVerified = false;
            sync.Calibrated += () =>
            {
                subscriberSawVerified = sync.GetReading().IsVerified;
            };

            double sent = sync.ReadSecondsForTesting();
            int sentFault = sync.CurrentTimerFaultCount;
            native = 100.2;
            reads = 0;
            failSecondRead = true;

            bool accepted = sync.CompleteHttpSampleForTesting(
                sent, sentFault, 200, Epoch.ToString("R"), "0", "no-store");

            Assert.IsTrue(accepted);
            Assert.AreEqual(1, reads, "Synchronous Calibrated subscribers must reuse the calibration sample.");
            Assert.IsTrue(subscriberSawVerified);
        }
    }
}
