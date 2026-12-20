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
    }
}
