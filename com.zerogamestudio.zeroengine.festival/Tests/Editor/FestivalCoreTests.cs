using System;
using System.Collections.Generic;
using NUnit.Framework;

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
    }
}
