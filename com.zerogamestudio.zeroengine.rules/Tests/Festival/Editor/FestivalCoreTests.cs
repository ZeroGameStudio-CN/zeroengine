using System;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using ZeroEngine.Clock;

namespace ZeroEngine.Festival.Tests
{
    public sealed class FestivalCoreTests
    {
        [Test]
        public void ChineseLunarTable_MatchesKnownSpringFestivalMidAutumnAndEveDates()
        {
            Assert.That(ChineseLunarCalendarTable.GetLunarNewYearDate(2025), Is.EqualTo(new DateTime(2025, 1, 29)));
            Assert.That(ChineseLunarCalendarTable.GetLunarNewYearDate(2026), Is.EqualTo(new DateTime(2026, 2, 17)));
            Assert.That(ChineseLunarCalendarTable.GetLunarNewYearDate(2027), Is.EqualTo(new DateTime(2027, 2, 6)));
            Assert.That(ChineseLunarCalendarTable.GetLunarNewYearDate(2028), Is.EqualTo(new DateTime(2028, 1, 26)));
            Assert.That(ChineseLunarCalendarTable.GetLunarNewYearDate(2033), Is.EqualTo(new DateTime(2033, 1, 31)));
            Assert.That(ChineseLunarCalendarTable.GetLeapMonth(2033), Is.EqualTo(11));

            Assert.IsTrue(ChineseLunarCalendarTable.TryToGregorian(2026, 8, 15, false, out var mid2026));
            Assert.That(mid2026, Is.EqualTo(new DateTime(2026, 9, 25)));

            Assert.IsTrue(ChineseLunarCalendarTable.TryToGregorian(2027, 8, 15, false, out var mid2027));
            Assert.That(mid2027, Is.EqualTo(new DateTime(2027, 9, 15)));

            Assert.IsTrue(ChineseLunarCalendarTable.TryGetNewYearsEve(2026, out var eve2027));
            Assert.That(eve2027, Is.EqualTo(new DateTime(2027, 2, 5)));
        }

        [Test]
        public void ChineseLunarTable_RoundTripsGregorianDatesAcrossLeapYears()
        {
            DateTime start = new DateTime(2025, 1, 29);
            DateTime end = new DateTime(2034, 2, 18);
            for (DateTime d = start; d <= end; d = d.AddDays(1))
            {
                Assert.IsTrue(ChineseLunarCalendarTable.TryFromGregorian(d, out var lunar), $"Failed FromGregorian on {d:yyyy-MM-dd}");
                Assert.IsTrue(
                    ChineseLunarCalendarTable.TryToGregorian(lunar.Year, lunar.Month, lunar.Day, lunar.IsLeapMonth, out var roundTripped),
                    $"Failed ToGregorian for {lunar}");
                Assert.That(roundTripped, Is.EqualTo(d), $"Mismatch for {d:yyyy-MM-dd} -> {lunar}");
            }
        }

        [Test]
        public void FixedGregorianRule_HandlesYearWrappingRangesAndPeakDay()
        {
            var newYear = new FestivalRuleDefinition(
                "new_year",
                "元旦",
                priority: 80,
                exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 28, 1, 3, peakMonth: 1, peakDay: 1) });

            var service = new FestivalService(new[] { newYear });

            var dec31 = service.EvaluateDate(new DateTime(2026, 12, 31));
            Assert.IsTrue(dec31.IsActive("new_year"));
            Assert.That(dec31.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));
            Assert.IsFalse(dec31.IsPeakDay("new_year"));

            var jan1 = service.EvaluateDate(new DateTime(2027, 1, 1));
            Assert.IsTrue(jan1.IsActive("new_year"));
            Assert.That(jan1.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));
            Assert.IsTrue(jan1.IsPeakDay("new_year"));

            var jan4 = service.EvaluateDate(new DateTime(2027, 1, 4));
            Assert.IsFalse(jan4.IsActive("new_year"));
        }

        [Test]
        public void NthWeekdayRule_ResolvesFourthThursdayAndLastMonday()
        {
            var thanksgiving = new FestivalRuleDefinition(
                "thanksgiving",
                "感恩节",
                50,
                true,
                new IFestivalDateRule[] { new NthWeekdayRule(11, DayOfWeek.Thursday, 4, daysBefore: 1, daysAfter: 1) });

            var memorial = new FestivalRuleDefinition(
                "memorial",
                "最后周一",
                40,
                true,
                new IFestivalDateRule[] { new NthWeekdayRule(5, DayOfWeek.Monday, -1) });

            var service = new FestivalService(new[] { thanksgiving, memorial });

            // 2026 Thanksgiving is Nov 26 (4th Thursday of Nov 2026)
            var tg = service.EvaluateDate(new DateTime(2026, 11, 26));
            Assert.IsTrue(tg.IsActive("thanksgiving"));
            Assert.IsTrue(tg.IsPeakDay("thanksgiving"));

            // 2026 Last Monday of May is May 25
            var mem = service.EvaluateDate(new DateTime(2026, 5, 25));
            Assert.IsTrue(mem.IsActive("memorial"));
        }

        [Test]
        public void PriorityArbitration_HandlesExclusiveAndCoexistingFestivalsAndReportsConflicts()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas",
                "圣诞节",
                priority: 100,
                exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 26, 12, 25) });

            var winterSale = new FestivalRuleDefinition(
                "winter_bonus",
                "冬日彩蛋",
                priority: 50,
                exclusivePrimary: false,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 24, 12, 30) });

            var competingMajor = new FestivalRuleDefinition(
                "minor_exclusive",
                "次要独占节",
                priority: 60,
                exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 24, 12, 26) });

            var service = new FestivalService(new[] { winterSale, competingMajor, christmas });
            var snap = service.EvaluateDate(new DateTime(2026, 12, 25));

            Assert.That(snap.PrimaryFestivalId, Is.EqualTo("christmas"));
            Assert.IsTrue(snap.IsActive("christmas"));
            Assert.IsTrue(snap.IsActive("winter_bonus"), "Non-exclusive festival should coexist.");
            Assert.IsFalse(snap.IsActive("minor_exclusive"), "Lower-priority exclusive festival should be suppressed.");

            var report = service.InspectYear(2026);
            Assert.That(report.Entries.Count, Is.EqualTo(3));
            Assert.That(report.Overlaps.Count, Is.GreaterThanOrEqualTo(2));
            Assert.That(report.Overlaps[0].WinnerId, Is.EqualTo("christmas"));
        }

        [Test]
        public void PreferenceModesAndDebugOverride_RemainIsolated()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas",
                "圣诞节",
                100,
                true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 26, 12, 25) });

            var spring = new FestivalRuleDefinition(
                "spring_festival",
                "春节",
                110,
                true,
                new IFestivalDateRule[] { new ChineseLunarRule(1, 1, daysBefore: 5, daysAfter: 7) });

            var clock = new FixedFestivalClock(new DateTime(2026, 12, 25));
            var prefStore = new InMemoryFestivalPreferenceStore(FestivalPreferenceState.Auto);
            var service = new FestivalService(new[] { christmas, spring }, clock, prefStore);

            int changeCount = 0;
            service.OnChanged += _ => changeCount++;

            Assert.That(service.Current.PrimaryFestivalId, Is.EqualTo("christmas"));

            // Player disables festivals.
            service.SetPreference(FestivalPreferenceState.Off);
            Assert.IsFalse(service.Current.HasActiveFestival);
            Assert.That(prefStore.Load().Mode, Is.EqualTo(FestivalPreferenceMode.Off));

            // Debug override should work even while player preference is Off, without overwriting preference store.
            service.SetDebugFestivalOverride("spring_festival");
            Assert.That(service.Current.PrimaryFestivalId, Is.EqualTo("spring_festival"));
            Assert.IsTrue(service.Current.IsDebugOverride);
            Assert.That(prefStore.Load().Mode, Is.EqualTo(FestivalPreferenceMode.Off));

            // Clearing debug override restores player preference (Off).
            service.ClearDebugOverride();
            Assert.IsFalse(service.Current.HasActiveFestival);
            Assert.IsFalse(service.Current.IsDebugOverride);

            // Player forces Spring Festival regardless of date.
            service.SetPreference(FestivalPreferenceState.Force("spring_festival"));
            Assert.That(service.Current.PrimaryFestivalId, Is.EqualTo("spring_festival"));
            Assert.That(changeCount, Is.EqualTo(4));
        }

        [Test]
        public void ClaimLedger_EnforcesPerFestivalYearOnceEverAndDailyScopes()
        {
            var spring = new FestivalRuleDefinition(
                "spring_festival",
                "春节",
                110,
                true,
                new IFestivalDateRule[] { new ChineseLunarRule(1, 1, daysBefore: 5, daysAfter: 7) });

            var store = new InMemoryFestivalClaimStore();
            var service = new FestivalService(new[] { spring }, claimStore: store);

            var cny2026 = service.EvaluateDate(new DateTime(2026, 2, 17));
            var cny2026NextDay = service.EvaluateDate(new DateTime(2026, 2, 18));
            var cny2027 = service.EvaluateDate(new DateTime(2027, 2, 6));
            var normalDay = service.EvaluateDate(new DateTime(2026, 6, 1));

            Assert.IsFalse(service.Claims.TryClaim(normalDay, "spring_festival", "red_packet"), "Inactive festival must reject claims.");

            // PerFestivalYear: once in 2026, allowed again in 2027.
            Assert.IsTrue(service.Claims.TryClaim(cny2026, "spring_festival", "red_packet", FestivalClaimScope.PerFestivalYear));
            Assert.IsFalse(service.Claims.TryClaim(cny2026NextDay, "spring_festival", "red_packet", FestivalClaimScope.PerFestivalYear));
            Assert.IsTrue(service.Claims.TryClaim(cny2027, "spring_festival", "red_packet", FestivalClaimScope.PerFestivalYear));

            // OnceEver: cannot reclaim in 2027.
            Assert.IsTrue(service.Claims.TryClaim(cny2026, "spring_festival", "badge", FestivalClaimScope.OnceEver));
            Assert.IsFalse(service.Claims.TryClaim(cny2027, "spring_festival", "badge", FestivalClaimScope.OnceEver));

            // Daily: once per day.
            Assert.IsTrue(service.Claims.TryClaim(cny2026, "spring_festival", "daily_gift", FestivalClaimScope.Daily));
            Assert.IsFalse(service.Claims.TryClaim(cny2026, "spring_festival", "daily_gift", FestivalClaimScope.Daily));
            Assert.IsTrue(service.Claims.TryClaim(cny2026NextDay, "spring_festival", "daily_gift", FestivalClaimScope.Daily));
        }

        private sealed class SilentDropClaimStore : IFestivalClaimStore
        {
            public bool HasClaim(string claimKey) => false;
            public void SetClaim(string claimKey) { }
            public void ClearClaim(string claimKey) { }
        }

        private sealed class CheckedClaimStore : IFestivalCheckedClaimStore
        {
            private readonly HashSet<string> _claims = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public bool AllowWrites = true;
            public bool HasClaim(string claimKey) => _claims.Contains(claimKey);
            public void SetClaim(string claimKey) => TrySetClaim(claimKey);
            public bool TrySetClaim(string claimKey)
            {
                if (!AllowWrites || string.IsNullOrWhiteSpace(claimKey))
                    return false;
                _claims.Add(claimKey);
                return true;
            }
            public void ClearClaim(string claimKey) => _claims.Remove(claimKey);
        }

        private sealed class LegacyDateOnlyClock : IFestivalClock
        {
            public DateTime Date;
            public LegacyDateOnlyClock(DateTime date) => Date = date.Date;
            public DateTime GetCurrentLocalDate() => Date;
        }

        private static FestivalRuleDefinition CreateNewYearRule(int priority = 105, bool exclusive = true, bool requireVerified = false) =>
            new FestivalRuleDefinition(
                "new_year",
                "元旦",
                priority,
                exclusive,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) },
                requireVerifiedClock: requireVerified);

        [Test]
        public void ForcedSnapshot_YearWrappingFestival_SelectsContainingOrCurrentYearOccurrence()
        {
            var service = new FestivalService(new[] { CreateNewYearRule() });

            var dec31 = service.BuildForcedSnapshot(new DateTime(2026, 12, 31), "new_year");
            Assert.That(dec31.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));
            Assert.That(dec31.PrimaryFestival.StartDate, Is.EqualTo(new DateTime(2026, 12, 31)));
            Assert.That(dec31.PrimaryFestival.EndDate, Is.EqualTo(new DateTime(2027, 1, 6)));
            Assert.IsTrue(dec31.PrimaryFestival.IsPeakDay);

            var jan2 = service.BuildForcedSnapshot(new DateTime(2027, 1, 2), "new_year");
            Assert.That(jan2.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));
            Assert.That(jan2.PrimaryFestival.StartDate, Is.EqualTo(new DateTime(2026, 12, 31)));

            // Outside the window in 2026, prefer occurrence anchored in 2026 rather than 2025's tail.
            var midYear = service.BuildForcedSnapshot(new DateTime(2026, 6, 15), "new_year");
            Assert.That(midYear.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));
            Assert.That(midYear.PrimaryFestival.StartDate, Is.EqualTo(new DateTime(2026, 12, 31)));
        }

        [Test]
        public void ClaimLedger_DailyKeyUsesInvariantCulture_AndReadsClearsLegacyNonGregorianKey()
        {
            var previousCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("th-TH");
                var store = new InMemoryFestivalClaimStore();
                var service = new FestivalService(new[] { CreateNewYearRule() }, claimStore: store);
                var dec31 = service.EvaluateDate(new DateTime(2026, 12, 31));

                string key = service.Claims.BuildKey(dec31, "new_year", "daily_gift", FestivalClaimScope.Daily);
                Assert.That(key, Is.EqualTo("festival.claim.new_year.20261231.daily_gift"));

                // Simulate a legacy key saved under Thai Buddhist calendar (2569) prior to 0.3.0.
                const string legacyThaiKey = "festival.claim.new_year.25691231.daily_gift";
                store.SetClaim(legacyThaiKey);
                Assert.IsTrue(service.Claims.IsClaimed(dec31, "new_year", "daily_gift", FestivalClaimScope.Daily));
                Assert.IsFalse(service.Claims.TryClaim(dec31, "new_year", "daily_gift", FestivalClaimScope.Daily));

                // ResetClaim clears both invariant and legacy keys.
                service.Claims.ResetClaim(dec31, "new_year", "daily_gift", FestivalClaimScope.Daily);
                Assert.IsFalse(store.HasClaim(legacyThaiKey));
                Assert.IsTrue(service.Claims.TryClaim(dec31, "new_year", "daily_gift", FestivalClaimScope.Daily));
                Assert.IsTrue(store.HasClaim(key));
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
            }
        }

        [Test]
        public void ClaimLedger_RejectsSilentDropsCheckedRejectionsAndPreviewOrForcedSnapshots()
        {
            var xmas = new FestivalRuleDefinition(
                "christmas", "圣诞节", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, 12, 25) });

            var silentSvc = new FestivalService(new[] { xmas }, claimStore: new SilentDropClaimStore());
            var xmasSnap = silentSvc.EvaluateDate(new DateTime(2026, 12, 25));
            Assert.IsFalse(silentSvc.Claims.TryClaim(xmasSnap, "christmas", "gift"));

            var checkedStore = new CheckedClaimStore { AllowWrites = false };
            var checkedSvc = new FestivalService(new[] { xmas }, claimStore: checkedStore);
            Assert.IsFalse(checkedSvc.Claims.TryClaim(xmasSnap, "christmas", "gift"));
            Assert.IsFalse(checkedSvc.Claims.IsClaimed(xmasSnap, "christmas", "gift"));

            checkedStore.AllowWrites = true;
            Assert.IsTrue(checkedSvc.Claims.TryClaim(xmasSnap, "christmas", "gift"));

            // Debug and forced snapshots cannot write or reset real claims even with requireActiveFestival:false.
            var debugSnap = checkedSvc.EvaluateDate(new DateTime(2026, 12, 25), isDebugOverride: true);
            var forcedSnap = checkedSvc.BuildForcedSnapshot(new DateTime(2026, 12, 25), "christmas", isDebugOverride: false);
            Assert.IsFalse(checkedSvc.Claims.TryClaim(debugSnap, "christmas", "other_gift", requireActiveFestival: false));
            Assert.IsFalse(checkedSvc.Claims.TryClaim(forcedSnap, "christmas", "other_gift", requireActiveFestival: false));

            checkedSvc.Claims.ResetClaim(debugSnap, "christmas", "gift");
            checkedSvc.Claims.ResetClaim(forcedSnap, "christmas", "gift");
            Assert.IsTrue(checkedSvc.Claims.IsClaimed(xmasSnap, "christmas", "gift"));
        }

        [Test]
        public void Countdown_NewYearGoldenRollover_FixedUtc8AndSecondLevelDebugOverride()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas", "圣诞节", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, 12, 25) });
            var newYear = CreateNewYearRule();
            var spring = new FestivalRuleDefinition(
                "spring_festival", "春节", 110, true,
                new IFestivalDateRule[] { new ChineseLunarRule(1, 1, daysBefore: 5, daysAfter: 7) });

            DateTime realUtc = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
            var shared = new TrustedUtcClock(platformUtc: () => realUtc, deviceUtc: () => realUtc, elapsed: () => TimeSpan.Zero);
            var calClock = TrustedFestivalClock.FromShared(shared, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                FixedUtcOffsetMinutes = 480
            });
            var service = new FestivalService(new[] { christmas, newYear, spring }, calClock);

            // Advance a simulated New Year's Eve clock from 23:59:50 +08:00 across midnight to 00:00:01 +08:00.
            TimeSpan simElapsed = TimeSpan.Zero;
            var eveStart = new DateTimeOffset(2026, 12, 31, 23, 59, 50, TimeSpan.FromHours(8));
            int scheduleSignals = 0;
            service.OnScheduleInputChanged += () => scheduleSignals++;

            service.SetDebugTimeOverride(eveStart, () => simElapsed);
            Assert.That(scheduleSignals, Is.EqualTo(1));
            Assert.IsTrue(service.Current.IsDebugOverride);
            Assert.IsFalse(service.Current.IsClockVerified, "Simulated time must never claim verified trust.");
            Assert.IsTrue(service.IsPrimary("new_year"));
            Assert.IsFalse(service.IsPeakDay("new_year"));
            Assert.That(service.Current.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));

            Assert.IsTrue(service.TryGetPeakCountdown("new_year", out var peakCountdown));
            Assert.That(peakCountdown.OccurrenceYear, Is.EqualTo(2026));
            Assert.That(peakCountdown.TargetKind, Is.EqualTo(FestivalCountdownTargetKind.Peak));
            Assert.That(peakCountdown.TargetTime, Is.EqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(8))));
            Assert.That(peakCountdown.Remaining, Is.EqualTo(TimeSpan.FromSeconds(10)));
            Assert.IsFalse(peakCountdown.IsClockVerified);
            Assert.IsTrue(peakCountdown.IsDebugOverride);

            Assert.IsTrue(service.TryGetEndCountdown("new_year", out var endCountdown));
            Assert.That(endCountdown.TargetTime, Is.EqualTo(new DateTimeOffset(2027, 1, 7, 0, 0, 0, TimeSpan.FromHours(8))));
            Assert.That(endCountdown.OccurrenceYear, Is.EqualTo(2026));

            // Lock target for 10..1..0 display as time advances second by second.
            DateTimeOffset lockedTarget = peakCountdown.TargetTime;
            for (int step = 0; step <= 10; step++)
            {
                simElapsed = TimeSpan.FromSeconds(step);
                long displaySeconds = Math.Max(0L, (long)Math.Ceiling((lockedTarget - service.GetResolvedNow()).TotalSeconds));
                Assert.That(displaySeconds, Is.EqualTo(10 - step));
            }

            // At 2027-01-01 00:00:00 +08:00, Refresh flips to peak day and active peak countdown returns false.
            service.Refresh();
            Assert.IsTrue(service.IsPrimary("new_year"));
            Assert.IsTrue(service.IsPeakDay("new_year"));
            Assert.That(service.Current.PrimaryFestival.OccurrenceYear, Is.EqualTo(2026));
            Assert.IsFalse(service.TryGetPeakCountdown("new_year", out _));

            // Next start strictly in the future is 2027 Spring Festival (Feb 1, 2027).
            Assert.IsTrue(service.TryGetNextStartCountdown(out var nextStart));
            Assert.That(nextStart.FestivalId, Is.EqualTo("spring_festival"));
            Assert.That(nextStart.TargetTime, Is.EqualTo(new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.FromHours(8))));

            // Shared UTC clock remained untouched by debug time override.
            Assert.That(shared.UtcNow, Is.EqualTo(realUtc));

            // Clearing debug time override restores real clock.
            service.ClearDebugOverride();
            Assert.IsFalse(service.Current.IsDebugOverride);
            Assert.That(service.GetResolvedNow(), Is.EqualTo(new DateTimeOffset(2026, 6, 15, 20, 0, 0, TimeSpan.FromHours(8))));
        }

        [Test]
        public void Countdown_DstTransitions_Handles23Hour25HourAndSkippedMidnight()
        {
            // Custom timezone with spring-forward at 02:00 (23h day on 2026-03-08) and fall-back at 02:00 (25h day on 2026-11-01).
            var rule2am = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                new DateTime(2020, 1, 1),
                new DateTime(2030, 12, 31),
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 8),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1));
            var dstZone = TimeZoneInfo.CreateCustomTimeZone("TestDst2AM", TimeSpan.FromHours(-5), "TestDst2AM", "Std", "Dst", new[] { rule2am });

            DateTime utcNow = new DateTime(2026, 3, 8, 5, 0, 0, DateTimeKind.Utc); // 2026-03-08 00:00 -05:00
            var shared = new TrustedUtcClock(platformUtc: () => utcNow, deviceUtc: () => utcNow, elapsed: () => TimeSpan.Zero);
            var clock = TrustedFestivalClock.FromShared(shared, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.LocalTime,
                LocalTimeZone = dstZone
            });
            var service = new FestivalService(Array.Empty<FestivalRuleDefinition>(), clock);

            Assert.That(service.GetTimeUntilNextCalendarDay(), Is.EqualTo(TimeSpan.FromHours(23)));

            utcNow = new DateTime(2026, 11, 1, 4, 0, 0, DateTimeKind.Utc); // 2026-11-01 00:00 -04:00
            shared.RefreshPlatform();
            Assert.That(service.GetTimeUntilNextCalendarDay(), Is.EqualTo(TimeSpan.FromHours(25)));

            // Custom timezone where spring-forward skips midnight (00:00..00:59 invalid on Oct 4; clocks jump to 01:00)
            // and fall-back at 01:00 makes 00:00..00:59 ambiguous on Feb 15 (occurs twice: -03:00 then -04:00).
            var ruleMidnight = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                new DateTime(2020, 1, 1),
                new DateTime(2030, 12, 31),
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 10, 4),
                TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 2, 15));
            var midnightDstZone = TimeZoneInfo.CreateCustomTimeZone("TestDstMidnight", TimeSpan.FromHours(-4), "TestDstMidnight", "Std", "Dst", new[] { ruleMidnight });
            Assert.IsTrue(midnightDstZone.IsInvalidTime(new DateTime(2026, 10, 4, 0, 0, 0)));
            Assert.IsTrue(midnightDstZone.IsAmbiguousTime(new DateTime(2026, 2, 15, 0, 0, 0)));

            // On 2026-10-03 23:00 -04:00 (2026-10-04 03:00 UTC), next calendar day Oct 4 starts at 01:00 -03:00 (04:00 UTC) -> 1h away.
            DateTime utcBeforeSkippedMidnight = new DateTime(2026, 10, 4, 3, 0, 0, DateTimeKind.Utc);
            var sharedSkipped = new TrustedUtcClock(platformUtc: () => utcBeforeSkippedMidnight, deviceUtc: () => utcBeforeSkippedMidnight, elapsed: () => TimeSpan.Zero);
            var oct4Festival = new FestivalRuleDefinition(
                "oct4", "Oct4", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(10, 4, 10, 4) });
            var feb15Festival = new FestivalRuleDefinition(
                "feb15", "Feb15", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(2, 15, 2, 15) });
            var midnightClock = TrustedFestivalClock.FromShared(sharedSkipped, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.LocalTime,
                LocalTimeZone = midnightDstZone
            });
            var midnightService = new FestivalService(new[] { oct4Festival, feb15Festival }, midnightClock);

            Assert.IsTrue(midnightService.TryGetNextStartCountdown(out var skippedStart, "oct4"));
            Assert.That(skippedStart.TargetTime, Is.EqualTo(new DateTimeOffset(2026, 10, 4, 1, 0, 0, TimeSpan.FromHours(-3))));
            Assert.That(skippedStart.Remaining, Is.EqualTo(TimeSpan.FromHours(1)));

            // Fall-back at midnight (ambiguous 00:00 on Feb 15): picks earlier instant (-03:00 before -04:00).
            utcBeforeSkippedMidnight = new DateTime(2026, 2, 15, 2, 0, 0, DateTimeKind.Utc); // 2026-02-14 23:00 -03:00
            sharedSkipped.RefreshPlatform();
            Assert.IsTrue(midnightService.TryGetNextStartCountdown(out var ambiguousStart, "feb15"));
            Assert.That(ambiguousStart.TargetTime, Is.EqualTo(new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.FromHours(-3))));
            Assert.That(ambiguousStart.Remaining, Is.EqualTo(TimeSpan.FromHours(1)));
        }

        [Test]
        public void Countdown_RespectsNoPeakExclusiveArbitrationPolicyAndLegacyClockLimitations()
        {
            var major = new FestivalRuleDefinition(
                "major", "主节", priority: 100, exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 26) }); // no peak
            var suppressed = new FestivalRuleDefinition(
                "minor", "被压制独占节", priority: 50, exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 26, 12, 25) });
            var tieB = new FestivalRuleDefinition(
                "b_event", "B", priority: 80, exclusivePrimary: false,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(5, 1, 5, 2) });
            var tieA = new FestivalRuleDefinition(
                "a_event", "A", priority: 80, exclusivePrimary: false,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(5, 1, 5, 2) });

            DateTime utcNow = new DateTime(2026, 4, 30, 12, 0, 0, DateTimeKind.Utc);
            var shared = new TrustedUtcClock(platformUtc: () => utcNow, deviceUtc: () => utcNow, elapsed: () => TimeSpan.Zero);
            var clock = TrustedFestivalClock.FromShared(shared, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                FixedUtcOffsetMinutes = 0
            });
            var service = new FestivalService(new[] { major, suppressed, tieB, tieA }, clock);

            // Simultaneous starts tie-break by priority then ID OrdinalIgnoreCase.
            Assert.IsTrue(service.TryGetNextStartCountdown(out var tieWinner));
            Assert.That(tieWinner.FestivalId, Is.EqualTo("a_event"));
            Assert.IsTrue(tieWinner.IsClockVerified);

            // Suppressed exclusive festival produces no valid start or peak countdown.
            Assert.IsFalse(service.TryGetNextStartCountdown(out _, "minor"));
            Assert.IsFalse(service.TryGetPeakCountdown("minor", out _));
            // Festival without peak returns false for peak countdown.
            Assert.IsFalse(service.TryGetPeakCountdown("major", out _));

            // Off and Force suppress calendar countdowns.
            service.SetPreference(FestivalPreferenceState.Off);
            Assert.IsFalse(service.TryGetNextStartCountdown(out _));
            service.SetPreference(FestivalPreferenceState.Force("major"));
            Assert.IsFalse(service.TryGetEndCountdown("major", out _));
            Assert.IsFalse(service.TryGetNextStartCountdown(out _));

            // Legacy date-only clock supports calendar evaluation but rejects full-timestamp/countdown queries.
            var legacyService = new FestivalService(new[] { major }, new LegacyDateOnlyClock(new DateTime(2026, 12, 22)));
            Assert.IsTrue(legacyService.IsActive("major"));
            Assert.IsFalse(legacyService.TryGetTimeUntilNextCalendarDay(out _));
            Assert.IsFalse(legacyService.TryGetEndCountdown("major", out _));
            Assert.Throws<InvalidOperationException>(() => legacyService.GetResolvedNow());
            Assert.Throws<InvalidOperationException>(() => legacyService.GetTimeUntilNextCalendarDay());
        }

        private sealed class DelayedVisibilityCheckedClaimStore : IFestivalCheckedClaimStore
        {
            public bool HasClaim(string claimKey) => false;
            public void SetClaim(string claimKey) { }
            public bool TrySetClaim(string claimKey) => true;
            public void ClearClaim(string claimKey) { }
        }

        private sealed class CountingAnchorStore : IUtcAnchorStore
        {
            public int Saves;
            private bool _has;
            private UtcAnchor _anchor;
            public bool TryLoad(out UtcAnchor value) { value = _anchor; return _has; }
            public void Save(UtcAnchor value) { Saves++; _anchor = value; _has = true; }
        }

        [Test]
        public void ClaimSafety_EnforcesCheckedVisibility_AndBlocksForcedAutoSnapshotWithWhitespaceId()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas", "圣诞节", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, peakMonth: 12, peakDay: 25) });

            // Delayed-visibility checked store returning true without HasClaim visibility must fail TryClaim.
            var delayedLedger = new FestivalClaimLedger(new DelayedVisibilityCheckedClaimStore());
            var activeService = new FestivalService(new[] { christmas }, new FixedFestivalClock(new DateTime(2026, 12, 25)));
            Assert.IsFalse(delayedLedger.TryClaim(activeService.Current, "christmas", "gift", FestivalClaimScope.OnceEver));

            // Real claim followed by BuildForcedSnapshot(Auto, isDebugOverride: false) with padded festival ID
            // must neither clear the real claim nor write a new claim even with requireActiveFestival: false.
            var realStore = new InMemoryFestivalClaimStore();
            var realLedger = new FestivalClaimLedger(realStore);
            Assert.IsTrue(realLedger.TryClaim(activeService.Current, "christmas", "real_gift", FestivalClaimScope.OnceEver));
            Assert.IsTrue(realLedger.IsClaimed(activeService.Current, "christmas", "real_gift", FestivalClaimScope.OnceEver));

            var forcedAutoSnap = activeService.BuildForcedSnapshot(
                new DateTime(2026, 6, 1),
                "christmas",
                FestivalPreferenceMode.Auto,
                isDebugOverride: false);

            realLedger.ResetClaim(forcedAutoSnap, " christmas ", "real_gift", FestivalClaimScope.OnceEver);
            Assert.IsTrue(realLedger.IsClaimed(activeService.Current, "christmas", "real_gift", FestivalClaimScope.OnceEver));
            Assert.IsFalse(realLedger.TryClaim(
                forcedAutoSnap, " christmas ", "forced_gift", FestivalClaimScope.OnceEver, requireActiveFestival: false));
            Assert.IsFalse(realLedger.IsClaimed(activeService.Current, "christmas", "forced_gift", FestivalClaimScope.OnceEver));
        }

        [Test]
        public void SetDebugTimeOverride_DoesNotPollSharedClockOrWriteAnchors_AndHandlesMaxDate()
        {
            var newYear = new FestivalRuleDefinition(
                "new_year", "元旦", 105, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) });

            DateTime baseUtc = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            TimeSpan realElapsed = TimeSpan.Zero;
            int polls = 0;
            var anchorStore = new CountingAnchorStore();
            var sharedUtc = new TrustedUtcClock(
                platformUtc: () => { polls++; return baseUtc + realElapsed; },
                store: anchorStore,
                deviceUtc: () => baseUtc + realElapsed,
                elapsed: () => realElapsed);
            var clock = TrustedFestivalClock.FromShared(sharedUtc, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                FixedUtcOffsetMinutes = 0
            });
            var service = new FestivalService(new[] { newYear }, clock);

            // Advance real clock past both platform poll (1 min) and anchor persist (10 min) intervals.
            realElapsed = TimeSpan.FromMinutes(15);
            polls = 0;
            anchorStore.Saves = 0;

            service.SetDebugTimeOverride(new DateTimeOffset(2026, 12, 31, 23, 59, 50, TimeSpan.Zero));
            Assert.That(service.GetResolvedNow(), Is.EqualTo(new DateTimeOffset(2026, 12, 31, 23, 59, 50, TimeSpan.Zero)));
            Assert.IsTrue(service.TryGetTimeUntilNextCalendarDay(out _));
            Assert.IsTrue(service.TryGetEndCountdown("new_year", out _));
            Assert.IsTrue(service.TryGetPeakCountdown("new_year", out _));
            Assert.IsTrue(service.TryGetNextStartCountdown(out _));

            Assert.That(polls, Is.EqualTo(0), "Debug time override must not poll the shared platform clock.");
            Assert.That(anchorStore.Saves, Is.EqualTo(0), "Debug time override must not persist shared clock anchors.");

            // DateTimeOffset.MaxValue must return false from TryGetTimeUntilNextCalendarDay without overflowing,
            // both when frozen and when advancing monotonically.
            TimeSpan maxElapsed = TimeSpan.Zero;
            service.SetDebugTimeOverride(DateTimeOffset.MaxValue, () => maxElapsed);
            Assert.IsFalse(service.TryGetTimeUntilNextCalendarDay(out _));
            maxElapsed = TimeSpan.FromSeconds(5);
            Assert.That(service.GetResolvedNow(), Is.EqualTo(DateTimeOffset.MaxValue));
            Assert.IsFalse(service.TryGetTimeUntilNextCalendarDay(out _));
            Assert.That(polls, Is.EqualTo(0));
            Assert.That(anchorStore.Saves, Is.EqualTo(0));
        }

        [Test]
        public void ActivePeakCountdown_RespectsExclusivePriorityArbitrationOnPeakDate()
        {
            var lowPrio = new FestivalRuleDefinition(
                "low_event", "低优活动", priority: 50, exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 26, peakMonth: 12, peakDay: 25) });
            var highOverride = new FestivalRuleDefinition(
                "high_event", "高优独占", priority: 100, exclusivePrimary: true,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 25, 12, 25, peakMonth: 12, peakDay: 25) });

            DateTime utcNow = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
            var shared = new TrustedUtcClock(platformUtc: () => utcNow, deviceUtc: () => utcNow, elapsed: () => TimeSpan.Zero);
            var clock = TrustedFestivalClock.FromShared(shared, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset,
                FixedUtcOffsetMinutes = 0
            });
            var service = new FestivalService(new[] { lowPrio, highOverride }, clock);

            Assert.IsTrue(service.IsActive("low_event"));
            Assert.IsFalse(service.TryGetPeakCountdown("low_event", out _),
                "Active festival whose peak day is masked by a higher-priority exclusive festival must not emit a peak countdown.");
            Assert.IsTrue(service.TryGetPeakCountdown("high_event", out var highPeak));
            Assert.That(highPeak.Remaining, Is.EqualTo(TimeSpan.FromHours(12)));
        }

        [Test]
        public void WholeDayBaseOffsetSkip_RoundTripsMidnightAndSkipsNonexistentSingleDayFestival()
        {
            // Simulate Samoa-style whole-day skip: UTC-12 jumps +24h to UTC+12 starting 2026-12-31, skipping Dec 31 entirely.
            // Use reflection for the .NET 6+ 6-arg CreateAdjustmentRule overload (and FromSerializedString fallback)
            // so the test compiles cleanly under both .NET Standard 2.1 (Unity Mono) and .NET 10 (PortableTests).
            TimeZoneInfo skipTz = TryCreateWholeDaySkipTimeZone();
            if (skipTz == null)
                return;

            var oneDayOnSkipped = new FestivalRuleDefinition(
                "skipped_eve", "Skipped Eve", priority: 100, exclusivePrimary: false,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 12, 31, peakMonth: 12, peakDay: 31) });
            var multiDay = new FestivalRuleDefinition(
                "new_year", "New Year", priority: 90, exclusivePrimary: false,
                rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 31, 1, 6, peakMonth: 1, peakDay: 1) });

            // 2026-12-30 23:00 -12:00 == 2026-12-31 11:00 UTC (1 hour before 2027-01-01 00:00 +12:00).
            DateTime utcNow = new DateTime(2026, 12, 31, 11, 0, 0, DateTimeKind.Utc);
            var shared = new TrustedUtcClock(platformUtc: () => utcNow, deviceUtc: () => utcNow, elapsed: () => TimeSpan.Zero);
            var clock = TrustedFestivalClock.FromShared(shared, new FestivalClockOptions
            {
                TimezonePolicy = FestivalTimezonePolicy.LocalTime,
                LocalTimeZone = skipTz
            });
            var service = new FestivalService(new[] { oneDayOnSkipped, multiDay }, clock);

            // Next calendar day after Dec 30 23:00 -12:00 is Jan 1 00:00 +12:00 (1 hour away, round-tripping to Jan 1).
            TimeSpan untilNextDay = service.GetTimeUntilNextCalendarDay();
            Assert.That(untilNextDay, Is.EqualTo(TimeSpan.FromHours(1)));

            // Single-day festival on skipped 2026-12-31 must skip 2026 and resolve to 2027-12-31 instead of bogus 2026-12-30.
            Assert.IsTrue(service.TryGetNextStartCountdown(out var eveNext, "skipped_eve"));
            Assert.That(eveNext.TargetTime.Date, Is.EqualTo(new DateTime(2027, 12, 31)));

            // Multi-day New Year (Dec 31..Jan 6) starts at reachable 2027-01-01 00:00 +12:00 (1 hour away).
            Assert.IsTrue(service.TryGetNextStartCountdown(out var nyNext, "new_year"));
            Assert.That(nyNext.TargetTime, Is.EqualTo(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(12))));
            Assert.That(nyNext.Remaining, Is.EqualTo(TimeSpan.FromHours(1)));
        }

        private static TimeZoneInfo TryCreateWholeDaySkipTimeZone()
        {
            var sixArg = typeof(TimeZoneInfo.AdjustmentRule).GetMethod(
                "CreateAdjustmentRule",
                new[]
                {
                    typeof(DateTime), typeof(DateTime), typeof(TimeSpan),
                    typeof(TimeZoneInfo.TransitionTime), typeof(TimeZoneInfo.TransitionTime), typeof(TimeSpan)
                });
            if (sixArg != null)
            {
                var rule = (TimeZoneInfo.AdjustmentRule)sixArg.Invoke(null, new object[]
                {
                    new DateTime(2026, 12, 31),
                    new DateTime(2030, 12, 31),
                    TimeSpan.Zero,
                    TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 1, 1),
                    TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 12, 31),
                    TimeSpan.FromHours(24)
                });
                return TimeZoneInfo.CreateCustomTimeZone(
                    "TestWholeDaySkip", TimeSpan.FromHours(-12), "TestWholeDaySkip", "Std", "Std", new[] { rule });
            }

            try
            {
                var deserialized = TimeZoneInfo.FromSerializedString(
                    "TestSkip;-720;TestSkip;Std;Std;[12:31:2026;12:31:2030;0;[1;00:00:00;1;1;];[1;00:00:00;12;31;];1440;];");
                var probe = TimeZoneInfo.ConvertTime(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), deserialized);
                if (probe.Date == new DateTime(2027, 1, 1) && probe.Offset == TimeSpan.FromHours(12))
                    return deserialized;
            }
            catch (Exception)
            {
            }

            return null;
        }

        [Test]
        public void LegacyDateInputs_LocalDateAndDateOnlyConverter_DoNotThrow()
        {
            // DateTime.Today has DateTimeKind.Local; FixedFestivalClock must not throw on non-UTC machines.
            var fixedLocal = new FixedFestivalClock(DateTime.Today);
            FestivalClockReading fixedReading = fixedLocal.GetReading();
            Assert.That(fixedReading.ResolvedDate, Is.EqualTo(DateTime.Today));
            Assert.IsTrue(fixedReading.HasResolvedNow);

            // Legacy localTimeConverter returning date-only (t => t.Date) must consistently report
            // HasResolvedNow == false on both exact-minute (12:00:00) and non-minute (12:00:01) UTC timestamps.
            DateTime utcNow = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
            var legacyConverterClock = new TrustedFestivalClock(
                platformTime: null,
                anchorStore: null,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.LocalTime },
                systemUtcProvider: () => utcNow,
                monotonicClock: null,
                localTimeConverter: t => t.Date);
            FestivalClockReading exactMinReading = legacyConverterClock.GetReading();
            Assert.That(exactMinReading.ResolvedDate, Is.EqualTo(new DateTime(2026, 12, 25)));
            Assert.IsFalse(exactMinReading.HasResolvedNow);

            utcNow = new DateTime(2026, 12, 25, 12, 0, 1, DateTimeKind.Utc);
            FestivalClockReading convReading = legacyConverterClock.GetReading();
            Assert.That(convReading.ResolvedDate, Is.EqualTo(new DateTime(2026, 12, 25)));
            Assert.IsFalse(convReading.HasResolvedNow);

            // Externally constructed FestivalActiveEntry with padded ID must still match itself and preserve OccurrenceYear.
            var paddedEntry = new FestivalActiveEntry(
                " new_year ", "元旦", 105, true,
                occurrenceYear: 2025,
                startDate: new DateTime(2025, 12, 31),
                endDate: new DateTime(2026, 1, 6),
                peakDate: new DateTime(2026, 1, 1),
                isPeakDay: true,
                isForced: false);
            var paddedSnapshot = new FestivalSnapshot(
                new DateTime(2026, 1, 1),
                FestivalPreferenceMode.Auto,
                isDebugOverride: false,
                primaryFestival: paddedEntry,
                activeFestivals: new[] { paddedEntry });

            Assert.IsTrue(paddedSnapshot.IsActive(" new_year "));
            Assert.IsTrue(paddedSnapshot.IsPrimary(" new_year "));
            Assert.IsTrue(paddedSnapshot.TryGetActive(" new_year ", out var matched));
            Assert.That(matched.OccurrenceYear, Is.EqualTo(2025));

            var claimStore = new InMemoryFestivalClaimStore();
            claimStore.SetClaim("festival.claim.new_year.2025.gift");
            var ledger = new FestivalClaimLedger(claimStore);
            Assert.IsTrue(ledger.IsClaimed(paddedSnapshot, " new_year ", "gift", FestivalClaimScope.PerFestivalYear));
            Assert.IsFalse(ledger.TryClaim(paddedSnapshot, " new_year ", "gift", FestivalClaimScope.PerFestivalYear, requireActiveFestival: false));
        }

        [Test]
        public void BuildForcedSnapshot_MissingDefinitionWithAutoAndNonDebug_BlocksClaimWriteAndReset()
        {
            var store = new InMemoryFestivalClaimStore();
            store.SetClaim("festival.claim.retired.once.saved");
            var emptyService = new FestivalService(Array.Empty<FestivalRuleDefinition>(), new FixedFestivalClock(new DateTime(2026, 6, 1)), claimStore: store);

            var missingForced = emptyService.BuildForcedSnapshot(
                new DateTime(2026, 6, 1),
                "retired",
                FestivalPreferenceMode.Auto,
                isDebugOverride: false);

            emptyService.Claims.ResetClaim(missingForced, "retired", "saved", FestivalClaimScope.OnceEver);
            Assert.IsTrue(store.HasClaim("festival.claim.retired.once.saved"),
                "Missing-definition forced snapshot must not clear persisted claims.");

            Assert.IsFalse(emptyService.Claims.TryClaim(
                missingForced, "retired", "new_gift", FestivalClaimScope.OnceEver, requireActiveFestival: false));
            Assert.IsFalse(store.HasClaim("festival.claim.retired.once.new_gift"));
        }

        private sealed class CountingMonotonicClock : IFestivalMonotonicClock
        {
            public int Reads;
            public TimeSpan Value;
            public TimeSpan Elapsed { get { Reads++; return Value; } }
        }

        [Test]
        public void LegacyTimeConverter_SingleReadAndPositiveOffsetMinValueDebugDate_AreSafe()
        {
            // Legacy time-preserving converter must not re-read clock during day-boundary resolution.
            DateTime utc = new DateTime(2026, 12, 31, 15, 59, 59, DateTimeKind.Utc);
            var mono = new CountingMonotonicClock();
            var convClock = new TrustedFestivalClock(
                platformTime: null,
                anchorStore: null,
                options: new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.LocalTime },
                systemUtcProvider: () => utc,
                monotonicClock: mono,
                localTimeConverter: t => t.AddHours(8));
            var service = new FestivalService(Array.Empty<FestivalRuleDefinition>(), convClock);

            mono.Reads = 0;
            Assert.IsTrue(service.TryGetTimeUntilNextCalendarDay(out var untilMidnight));
            Assert.That(untilMidnight, Is.EqualTo(TimeSpan.FromSeconds(1)));
            Assert.That(mono.Reads, Is.EqualTo(1), "Boundary resolution must reuse the offset captured in CalendarContext.");

            // Positive UTC offset + SetDebugDateOverride(DateTime.MinValue) must not throw on Set or Refresh.
            var posClock = TrustedFestivalClock.FromShared(
                new TrustedUtcClock(platformUtc: () => utc, deviceUtc: () => utc, elapsed: () => TimeSpan.Zero),
                new FestivalClockOptions { TimezonePolicy = FestivalTimezonePolicy.FixedUtcOffset, FixedUtcOffsetMinutes = 480 });
            var posService = new FestivalService(Array.Empty<FestivalRuleDefinition>(), posClock);

            Assert.DoesNotThrow(() => posService.SetDebugDateOverride(DateTime.MinValue));
            Assert.DoesNotThrow(() => posService.Refresh(forceNotify: true));
            Assert.That(posService.Current.EvaluatedDate, Is.EqualTo(DateTime.MinValue.Date));
            Assert.IsFalse(posService.TryGetTimeUntilNextCalendarDay(out _));
        }

        [Test]
        public void RemoteAuthoritySnapshot_OverridesLocalEvaluationRespectsLocalOffAndRestoresCleanly()
        {
            var christmas = new FestivalRuleDefinition(
                "christmas", "圣诞节", 100, true,
                new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, peakMonth: 12, peakDay: 25) });
            var spring = new FestivalRuleDefinition(
                "spring_festival", "春节", 110, true,
                new IFestivalDateRule[] { new ChineseLunarRule(1, 1, daysBefore: 5, daysAfter: 7) });

            var localClock = new FixedFestivalClock(new DateTime(2026, 6, 15));
            var prefStore = new InMemoryFestivalPreferenceStore(FestivalPreferenceState.Auto);
            var clientService = new FestivalService(new[] { christmas, spring }, localClock, prefStore);
            var hostService = new FestivalService(new[] { christmas, spring }, new FixedFestivalClock(new DateTime(2026, 12, 25)));

            int changes = 0;
            clientService.OnChanged += _ => changes++;

            Assert.IsFalse(clientService.Current.HasActiveFestival);
            Assert.IsFalse(clientService.IsRemoteAuthorityActive);
            Assert.IsTrue(clientService.TryGetNextStartCountdown(out _));

            // Host's Christmas snapshot overrides Client's summer clock and pauses local countdowns.
            FestivalSnapshot hostXmas = hostService.Current;
            clientService.SetRemoteAuthoritySnapshot(hostXmas);
            Assert.IsTrue(clientService.IsRemoteAuthorityActive);
            Assert.IsTrue(clientService.IsPrimary("christmas"));
            Assert.IsTrue(clientService.IsPeakDay("christmas"));
            Assert.IsFalse(clientService.TryGetNextStartCountdown(out _));
            Assert.That(changes, Is.EqualTo(1));

            // Re-applying identical snapshot does not emit redundant OnChanged events.
            clientService.SetRemoteAuthoritySnapshot(hostXmas);
            Assert.That(changes, Is.EqualTo(1));

            // Local Force preference and debug overrides do not override active remote authority, nor corrupt saved preferences.
            clientService.SetDebugFestivalOverride("spring_festival");
            Assert.IsTrue(clientService.IsPrimary("christmas"));

            // Local Off preference is respected when respectLocalOffPreference == true.
            clientService.SetPreference(FestivalPreferenceState.Off);
            Assert.IsFalse(clientService.Current.HasActiveFestival);
            Assert.IsTrue(clientService.IsRemoteAuthorityActive);
            Assert.That(prefStore.Load().Mode, Is.EqualTo(FestivalPreferenceMode.Off));

            // Opting back in immediately restores the active remote snapshot.
            clientService.SetPreference(FestivalPreferenceState.Auto);
            Assert.IsTrue(clientService.IsPrimary("christmas"));

            // When respectLocalOffPreference == false, remote snapshot applies even if local preference is Off.
            clientService.SetPreference(FestivalPreferenceState.Off);
            clientService.SetRemoteAuthoritySnapshot(hostXmas, respectLocalOffPreference: false);
            Assert.IsTrue(clientService.IsPrimary("christmas"));

            // Clearing remote authority restores local evaluation (which still has debug override spring_festival).
            clientService.ClearRemoteAuthoritySnapshot();
            Assert.IsFalse(clientService.IsRemoteAuthorityActive);
            Assert.IsTrue(clientService.IsPrimary("spring_festival"));

            clientService.ClearDebugOverride();
            Assert.IsFalse(clientService.Current.HasActiveFestival);
            clientService.SetPreference(FestivalPreferenceState.Auto);
            Assert.IsTrue(clientService.TryGetNextStartCountdown(out _));
        }
    }
}
