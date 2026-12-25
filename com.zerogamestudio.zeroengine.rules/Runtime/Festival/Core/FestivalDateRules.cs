using System;
using System.Collections.Generic;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Resolves calendar occurrences for a festival.
    /// Implementations must be pure and deterministic.
    /// </summary>
    public interface IFestivalDateRule
    {
        /// <summary>
        /// Enumerates occurrences anchored around <paramref name="gregorianYear"/>.
        /// </summary>
        void CollectOccurrencesForYear(int gregorianYear, List<FestivalOccurrence> results);
    }

    /// <summary>
    /// Fixed Gregorian range, supporting same-year ranges (e.g. Dec 20..Dec 26)
    /// and year-wrapping ranges (e.g. Dec 28..Jan 3).
    /// </summary>
    public sealed class FixedGregorianRule : IFestivalDateRule
    {
        public int StartMonth { get; }
        public int StartDay { get; }
        public int EndMonth { get; }
        public int EndDay { get; }
        public int PeakMonth { get; }
        public int PeakDay { get; }

        public FixedGregorianRule(
            int startMonth,
            int startDay,
            int endMonth,
            int endDay,
            int peakMonth = 0,
            int peakDay = 0)
        {
            StartMonth = ClampMonth(startMonth);
            StartDay = ClampDay(StartMonth, startDay);
            EndMonth = ClampMonth(endMonth);
            EndDay = ClampDay(EndMonth, endDay);
            PeakMonth = peakMonth > 0 ? ClampMonth(peakMonth) : 0;
            PeakDay = PeakMonth > 0 ? ClampDay(PeakMonth, peakDay) : 0;
        }

        public void CollectOccurrencesForYear(int gregorianYear, List<FestivalOccurrence> results)
        {
            if (results == null || gregorianYear < 1 || gregorianYear > 9998)
                return;

            DateTime start = SafeDate(gregorianYear, StartMonth, StartDay);
            bool wrapsYear = EndMonth < StartMonth || (EndMonth == StartMonth && EndDay < StartDay);
            int endYear = wrapsYear ? gregorianYear + 1 : gregorianYear;
            DateTime end = SafeDate(endYear, EndMonth, EndDay);

            DateTime? peak = null;
            if (PeakMonth > 0 && PeakDay > 0)
            {
                bool peakInNextYear = wrapsYear && (PeakMonth < StartMonth || (PeakMonth == StartMonth && PeakDay < StartDay));
                peak = SafeDate(peakInNextYear ? gregorianYear + 1 : gregorianYear, PeakMonth, PeakDay);
            }

            results.Add(new FestivalOccurrence(gregorianYear, start, end, peak));
        }

        private static int ClampMonth(int month) => month < 1 ? 1 : (month > 12 ? 12 : month);

        private static int ClampDay(int month, int day)
        {
            int max = DateTime.DaysInMonth(2024, month); // leap-year upper bound; SafeDate clamps to exact year
            return day < 1 ? 1 : (day > max ? max : day);
        }

        private static DateTime SafeDate(int year, int month, int day)
        {
            int maxDay = DateTime.DaysInMonth(year, month);
            int clampedDay = day > maxDay ? maxDay : (day < 1 ? 1 : day);
            return new DateTime(year, month, clampedDay);
        }
    }

    /// <summary>
    /// Chinese lunar anchor date (e.g. Month 1 Day 1 for Spring Festival, Month 8 Day 15 for Mid-Autumn)
    /// expanded by <see cref="DaysBefore"/> and <see cref="DaysAfter"/>.
    /// </summary>
    public sealed class ChineseLunarRule : IFestivalDateRule
    {
        public int LunarMonth { get; }
        public int LunarDay { get; }
        public int DaysBefore { get; }
        public int DaysAfter { get; }
        public bool IncludeLeapMonth { get; }

        public ChineseLunarRule(
            int lunarMonth,
            int lunarDay,
            int daysBefore = 0,
            int daysAfter = 0,
            bool includeLeapMonth = false)
        {
            LunarMonth = lunarMonth < 1 ? 1 : (lunarMonth > 12 ? 12 : lunarMonth);
            LunarDay = lunarDay < 1 ? 1 : (lunarDay > 30 ? 30 : lunarDay);
            DaysBefore = daysBefore < 0 ? 0 : daysBefore;
            DaysAfter = daysAfter < 0 ? 0 : daysAfter;
            IncludeLeapMonth = includeLeapMonth;
        }

        public void CollectOccurrencesForYear(int gregorianYear, List<FestivalOccurrence> results)
        {
            if (results == null)
                return;

            // Anchor on lunarYear == gregorianYear (and lunarYear - 1 for late-year 12th month falling in Jan/Feb).
            TryAddLunarYear(gregorianYear, results);
            if (LunarMonth >= 11)
                TryAddLunarYear(gregorianYear - 1, results);
        }

        private void TryAddLunarYear(int lunarYear, List<FestivalOccurrence> results)
        {
            if (!ChineseLunarCalendarTable.IsSupportedYear(lunarYear))
                return;

            if (ChineseLunarCalendarTable.TryToGregorian(
                    lunarYear,
                    LunarMonth,
                    LunarDay,
                    isLeapMonth: false,
                    out var anchor,
                    clampDayToMonthLength: true))
            {
                results.Add(new FestivalOccurrence(
                    lunarYear,
                    anchor.AddDays(-DaysBefore),
                    anchor.AddDays(DaysAfter),
                    anchor));
            }

            if (IncludeLeapMonth &&
                ChineseLunarCalendarTable.GetLeapMonth(lunarYear) == LunarMonth &&
                ChineseLunarCalendarTable.TryToGregorian(
                    lunarYear,
                    LunarMonth,
                    LunarDay,
                    isLeapMonth: true,
                    out var leapAnchor,
                    clampDayToMonthLength: true))
            {
                results.Add(new FestivalOccurrence(
                    lunarYear,
                    leapAnchor.AddDays(-DaysBefore),
                    leapAnchor.AddDays(DaysAfter),
                    leapAnchor));
            }
        }
    }

    /// <summary>
    /// Nth weekday of a Gregorian month (e.g. 4th Thursday of November for Thanksgiving, or -1 for last Monday of May).
    /// </summary>
    public sealed class NthWeekdayRule : IFestivalDateRule
    {
        public int Month { get; }
        public DayOfWeek DayOfWeek { get; }
        /// <summary>1..5 for Nth weekday from month start, or -1 for the last weekday of the month.</summary>
        public int OccurrenceIndex { get; }
        public int DaysBefore { get; }
        public int DaysAfter { get; }

        public NthWeekdayRule(int month, DayOfWeek dayOfWeek, int occurrenceIndex, int daysBefore = 0, int daysAfter = 0)
        {
            Month = month < 1 ? 1 : (month > 12 ? 12 : month);
            DayOfWeek = dayOfWeek;
            OccurrenceIndex = occurrenceIndex == 0 ? 1 : occurrenceIndex;
            DaysBefore = daysBefore < 0 ? 0 : daysBefore;
            DaysAfter = daysAfter < 0 ? 0 : daysAfter;
        }

        public void CollectOccurrencesForYear(int gregorianYear, List<FestivalOccurrence> results)
        {
            if (results == null || gregorianYear < 1 || gregorianYear > 9998)
                return;

            if (!TryResolveAnchor(gregorianYear, out var anchor))
                return;

            results.Add(new FestivalOccurrence(
                gregorianYear,
                anchor.AddDays(-DaysBefore),
                anchor.AddDays(DaysAfter),
                anchor));
        }

        private bool TryResolveAnchor(int year, out DateTime anchor)
        {
            anchor = default;
            int daysInMonth = DateTime.DaysInMonth(year, Month);

            if (OccurrenceIndex < 0)
            {
                DateTime last = new DateTime(year, Month, daysInMonth);
                int diff = ((int)last.DayOfWeek - (int)DayOfWeek + 7) % 7;
                int offsetWeeks = (-OccurrenceIndex - 1) * 7;
                int day = daysInMonth - diff - offsetWeeks;
                if (day < 1)
                    return false;
                anchor = new DateTime(year, Month, day);
                return true;
            }

            DateTime first = new DateTime(year, Month, 1);
            int delta = ((int)DayOfWeek - (int)first.DayOfWeek + 7) % 7;
            int resolvedDay = 1 + delta + (OccurrenceIndex - 1) * 7;
            if (resolvedDay > daysInMonth)
                return false;

            anchor = new DateTime(year, Month, resolvedDay);
            return true;
        }
    }
}
