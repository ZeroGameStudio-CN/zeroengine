using System;
using NUnit.Framework;

namespace ZeroEngine.Festival.Tests
{
    public sealed class FestivalTrustedClockTests
    {
        [Test]
        public void SharedUtcRetainsCalendarPolicyAndDoesNotOwnTheHostClock()
        {
            DateTime now = new DateTime(2026, 12, 24, 18, 0, 0, DateTimeKind.Utc);
            var shared = new ZeroEngine.Clock.TrustedUtcClock(deviceUtc: () => now);
            var options = new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                FixedUtcOffsetMinutes = 480
            };
            var calendar = TrustedFestivalClock.FromShared(shared, options);
            int changes = 0;
            calendar.OnClockUpdated += () => changes++;
            Assert.AreSame(shared, calendar.UtcClock);
            Assert.IsTrue(calendar.UsesSharedClock);
            Assert.IsFalse(calendar.ApplyNetworkUtcCalibration(now.AddDays(7)));
            Assert.IsFalse(calendar.GetReading().IsVerified);
            Assert.IsTrue(shared.ApplyNetworkUtcCalibration(now));
            Assert.IsTrue(calendar.GetReading().IsVerified);
            Assert.AreEqual(new DateTime(2026, 12, 25), calendar.GetCurrentLocalDate());
            Assert.AreEqual(24, shared.UtcNow.Day);
            Assert.AreEqual(1, changes);
        }

        [Test]
        public void LegacySaltAndKeysKeepTheExistingHighWaterMark()
        {
            var utc = new DateTime(2026, 12, 24, 18, 0, 0, DateTimeKind.Utc);
            const string salt = "ZeroEngine.Festival.Clock.v1";
            var old = FestivalTimeAnchorRecord.CreateSigned(utc, utc, salt);
            var persisted = new ZeroEngine.Clock.UtcAnchor(old.HighWaterUtcTicks, old.LastVerifiedUtcTicks, old.Signature);
            Assert.IsTrue(persisted.VerifySignature(salt));
            var store = new InMemoryFestivalTimeAnchorStore();
            store.Save(old);
            var view = new TrustedFestivalClock(anchorStore: store, systemUtcProvider: () => utc.AddDays(-2));
            Assert.IsTrue(view.GetReading().IsTampered);
        }

        private sealed class FakePlatformTime : IFestivalPlatformTimeProvider
        {
            public bool Available;
            public DateTime UtcNow;

            public bool TryGetServerUtcNow(out DateTime utcNow)
            {
                utcNow = UtcNow;
                return Available;
            }
        }

        private sealed class FakeMonotonicClock : IFestivalMonotonicClock
        {
            public TimeSpan Elapsed { get; set; }
        }

        private static FestivalRuleDefinition CreateChristmas(bool requireVerified = false) =>
            new FestivalRuleDefinition(
                "christmas",
                "圣诞节",
                100,
                true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 26, 12, 25) },
                requireVerifiedClock: requireVerified);

        private static FestivalRuleDefinition CreateSpring(bool requireVerified = false) =>
            new FestivalRuleDefinition(
                "spring_festival",
                "春节",
                110,
                true,
                new IFestivalDateRule[] { new ChineseLunarRule(1, 1, daysBefore: 5, daysAfter: 7) },
                requireVerifiedClock: requireVerified);

        [Test]
        public void PlatformServerTime_IgnoresTamperedOsClock_AndHoldsMonotonicAnchorWhenPlatformDrops()
        {
            var platform = new FakePlatformTime { Available = true, UtcNow = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc) };
            var mono = new FakeMonotonicClock { Elapsed = TimeSpan.Zero };
            var store = new InMemoryFestivalTimeAnchorStore();
            DateTime osUtc = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc); // Tampered OS date -> Christmas

            var clock = new TrustedFestivalClock(
                platformTime: platform,
                anchorStore: store,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 0 },
                systemUtcProvider: () => osUtc,
                monotonicClock: mono);

            var service = new FestivalService(new[] { CreateChristmas() }, clock);

            Assert.That(service.Current.ClockSource, Is.EqualTo(FestivalClockSource.PlatformServer));
            Assert.That(service.Current.ClockTrust, Is.EqualTo(FestivalClockTrust.Verified));
            Assert.IsFalse(service.Current.IsActive("christmas"), "OS Christmas date must be ignored when platform server says Dec 8.");

            // Platform disconnects mid-session; monotonic anchor continues advancing without falling back to tampered OS clock.
            platform.Available = false;
            mono.Elapsed = TimeSpan.FromHours(2);
            osUtc = new DateTime(2027, 2, 6, 12, 0, 0, DateTimeKind.Utc);

            var reading = clock.GetReading();
            Assert.That(reading.Trust, Is.EqualTo(FestivalClockTrust.Verified));
            Assert.That(reading.ResolvedDate, Is.EqualTo(new DateTime(2026, 12, 8)));
            Assert.That(reading.UtcNow, Is.EqualTo(new DateTime(2026, 12, 8, 14, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void HttpDateCalibration_ParsesHeader_NotifiesService_AndBlocksSubsequentOsTampering()
        {
            Assert.IsTrue(TrustedFestivalClock.TryParseHttpDateHeader("Fri, 25 Dec 2026 08:30:00 GMT", out DateTime parsed));
            Assert.That(parsed, Is.EqualTo(new DateTime(2026, 12, 25, 8, 30, 0, DateTimeKind.Utc)));
            Assert.IsFalse(TrustedFestivalClock.TryParseHttpDateHeader("not-a-date", out _));
            Assert.IsFalse(TrustedFestivalClock.TryParseHttpDateHeader("Tue, 01 Jan 1999 00:00:00 GMT", out _));

            var mono = new FakeMonotonicClock { Elapsed = TimeSpan.Zero };
            var store = new InMemoryFestivalTimeAnchorStore();
            DateTime osUtc = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);

            var clock = new TrustedFestivalClock(
                platformTime: null,
                anchorStore: store,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 0 },
                systemUtcProvider: () => osUtc,
                monotonicClock: mono);

            var service = new FestivalService(new[] { CreateChristmas(), CreateSpring() }, clock);
            int changes = 0;
            service.OnChanged += _ => changes++;

            Assert.IsFalse(service.Current.IsActive("christmas"));
            Assert.That(service.Current.ClockTrust, Is.EqualTo(FestivalClockTrust.UnverifiedOffline));

            // Async HTTP Date calibration lands with Christmas UTC -> service hot-refreshes automatically.
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(parsed));
            Assert.That(changes, Is.EqualTo(1));
            Assert.IsTrue(service.Current.IsPrimary("christmas"));
            Assert.That(service.Current.ClockSource, Is.EqualTo(FestivalClockSource.NetworkHttp));
            Assert.That(service.Current.ClockTrust, Is.EqualTo(FestivalClockTrust.Verified));

            // Player edits OS clock to Spring Festival mid-session -> monotonic anchor stays immune.
            osUtc = new DateTime(2027, 2, 6, 10, 0, 0, DateTimeKind.Utc);
            mono.Elapsed = TimeSpan.FromMinutes(30);
            service.Refresh();
            Assert.IsTrue(service.Current.IsPrimary("christmas"));
            Assert.IsFalse(service.Current.IsActive("spring_festival"));
        }

        [Test]
        public void OfflineRollbackAcrossSessions_AndInSessionOsJump_AreDetectedAsTampered()
        {
            var store = new InMemoryFestivalTimeAnchorStore();
            var mono1 = new FakeMonotonicClock { Elapsed = TimeSpan.Zero };
            DateTime session1Utc = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

            // Session 1 establishes a signed high-water mark at 2026-12-30.
            var clock1 = new TrustedFestivalClock(
                anchorStore: store,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 0 },
                systemUtcProvider: () => session1Utc,
                monotonicClock: mono1);
            Assert.That(clock1.GetReading().Trust, Is.EqualTo(FestivalClockTrust.UnverifiedOffline));

            // Session 2 launches offline with OS clock rolled back to 2026-12-25 (Christmas) -> blocked!
            var mono2 = new FakeMonotonicClock { Elapsed = TimeSpan.Zero };
            DateTime rolledBackOsUtc = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
            var clock2 = new TrustedFestivalClock(
                anchorStore: store,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 0 },
                systemUtcProvider: () => rolledBackOsUtc,
                monotonicClock: mono2);

            var svc2 = new FestivalService(new[] { CreateChristmas() }, clock2);
            Assert.That(svc2.Current.ClockSource, Is.EqualTo(FestivalClockSource.OfflineClamped));
            Assert.That(svc2.Current.ClockTrust, Is.EqualTo(FestivalClockTrust.Tampered));
            Assert.IsFalse(svc2.Current.HasActiveFestival, "Tampered rollback clock must not activate Christmas.");

            // QA Debug override still works even when clock is flagged Tampered.
            svc2.SetDebugDateOverride(new DateTime(2026, 12, 25));
            Assert.IsTrue(svc2.Current.IsPrimary("christmas"));
            svc2.ClearDebugOverride();
            Assert.IsFalse(svc2.Current.HasActiveFestival);

            // Session 3 starts offline on 2026-12-08 (fresh store), then player jumps OS clock forward to 2026-12-25 while running.
            var freshStore = new InMemoryFestivalTimeAnchorStore();
            var mono3 = new FakeMonotonicClock { Elapsed = TimeSpan.Zero };
            DateTime session3OsUtc = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            var clock3 = new TrustedFestivalClock(
                anchorStore: freshStore,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 0 },
                systemUtcProvider: () => session3OsUtc,
                monotonicClock: mono3);
            var svc3 = new FestivalService(new[] { CreateChristmas() }, clock3);
            Assert.IsFalse(svc3.Current.IsClockTampered);

            mono3.Elapsed = TimeSpan.FromSeconds(15);
            session3OsUtc = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
            svc3.Refresh();
            Assert.IsTrue(svc3.Current.IsClockTampered);
            Assert.IsFalse(svc3.Current.HasActiveFestival, "In-session forward OS jump must be blocked.");
        }

        [Test]
        public void TamperedAnchorSignature_BlocksOfflineFestivals_UntilOnlineCalibrationRestoresTrust()
        {
            var store = new InMemoryFestivalTimeAnchorStore();
            // Save a forged record with invalid signature.
            store.Save(new FestivalTimeAnchorRecord(
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks,
                0L,
                "forged-signature"));

            var clock = new TrustedFestivalClock(
                anchorStore: store,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 0 },
                systemUtcProvider: () => new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc),
                monotonicClock: new FakeMonotonicClock());

            var service = new FestivalService(new[] { CreateChristmas() }, clock);
            Assert.IsTrue(service.Current.IsClockTampered);
            Assert.IsFalse(service.Current.HasActiveFestival);

            // Once real server calibration succeeds, trust is restored and signature is re-signed.
            Assert.IsTrue(clock.ApplyNetworkUtcCalibration(new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc)));
            Assert.IsTrue(service.Current.IsClockVerified);
            Assert.IsTrue(service.Current.IsPrimary("christmas"));
        }

        [Test]
        public void RequireVerifiedPolicies_AndFixedUtcOffset_EnforceStrictRules()
        {
            var store = new InMemoryFestivalTimeAnchorStore();
            // 2026-12-24 18:00 UTC is 2026-12-25 02:00 at UTC+8, even if OS local converter says Dec 24.
            var clock = new TrustedFestivalClock(
                anchorStore: store,
                options: new FestivalClockOptions
                {
                    TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                    FixedUtcOffsetMinutes = 480,
                    OfflinePolicy = FestivalOfflinePolicy.AllowOfflineWithAntiTamper
                },
                systemUtcProvider: () => new DateTime(2026, 12, 24, 18, 0, 0, DateTimeKind.Utc),
                monotonicClock: new FakeMonotonicClock(),
                localTimeConverter: utc => utc.AddHours(-5)); // Simulated US timezone (-5)

            var normalXmas = CreateChristmas(requireVerified: false);
            var strictBonus = new FestivalRuleDefinition(
                "strict_gift",
                "联网限定礼",
                priority: 120,
                exclusivePrimary: false,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 25, 12, 25, 12, 25) },
                requireVerifiedClock: true);

            var service = new FestivalService(new[] { normalXmas, strictBonus }, clock);

            // Fixed UTC+8 date resolves to Dec 25 (ignores OS -5 timezone).
            Assert.That(service.Current.EvaluatedDate, Is.EqualTo(new DateTime(2026, 12, 25)));
            // Offline unverified: normal festival activates, strict festival waits for verification.
            Assert.IsTrue(service.Current.IsActive("christmas"));
            Assert.IsFalse(service.Current.IsActive("strict_gift"));

            // Global RequireVerifiedOnly blocks even normal festival while unverified.
            service.SetOfflinePolicy(FestivalOfflinePolicy.RequireVerifiedOnly);
            Assert.IsFalse(service.Current.HasActiveFestival);

            // Online calibration unlocks both!
            clock.ApplyNetworkUtcCalibration(new DateTime(2026, 12, 24, 18, 0, 0, DateTimeKind.Utc));
            Assert.IsTrue(service.Current.IsActive("strict_gift"));
            Assert.IsTrue(service.Current.IsActive("christmas"));
            Assert.That(service.Current.PrimaryFestivalId, Is.EqualTo("strict_gift"));
        }
    }
}
