using System;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Pure C# Chinese lunar calendar lookup table (lunar years 2020..2060).
    /// Avoids System.Globalization.ChineseLunisolarCalendar so IL2CPP stripping and
    /// cross-platform globalization differences never affect festival date resolution.
    /// </summary>
    public static class ChineseLunarCalendarTable
    {
        public const int MinLunarYear = 2020;
        public const int MaxLunarYear = 2060;

        // Bit layout per lunar year:
        // bits  0..12 : 13-month length flags (bit i == 1 -> 30 days, 0 -> 29 days)
        // bits 13..16 : leap month number (0 = no leap month, 1..12 = leap month N)
        // bits 17..23 : Gregorian day offset of Lunar New Year (Month 1, Day 1) from Jan 1 of the same year
        private static readonly uint[] PackedYears =
        {
            0x0030952Eu, // 2020: CNY=2020-01-25, MidAutumn=2020-10-01, Leap=4,  Eve=2021-02-11
            0x00540556u, // 2021: CNY=2021-02-12, MidAutumn=2021-09-21, Leap=0,  Eve=2022-01-31
            0x003E0AB5u, // 2022: CNY=2022-02-01, MidAutumn=2022-09-10, Leap=0,  Eve=2023-01-21
            0x002A55B2u, // 2023: CNY=2023-01-22, MidAutumn=2023-09-29, Leap=2,  Eve=2024-02-09
            0x005006D2u, // 2024: CNY=2024-02-10, MidAutumn=2024-09-17, Leap=0,  Eve=2025-01-28
            0x0038CEA5u, // 2025: CNY=2025-01-29, MidAutumn=2025-10-06, Leap=6,  Eve=2026-02-16
            0x005E0725u, // 2026: CNY=2026-02-17, MidAutumn=2026-09-25, Leap=0,  Eve=2027-02-05
            0x0048064Bu, // 2027: CNY=2027-02-06, MidAutumn=2027-09-15, Leap=0,  Eve=2028-01-25
            0x0032AC97u, // 2028: CNY=2028-01-26, MidAutumn=2028-10-03, Leap=5,  Eve=2029-02-12
            0x00560CABu, // 2029: CNY=2029-02-13, MidAutumn=2029-09-22, Leap=0,  Eve=2030-02-02
            0x0042055Au, // 2030: CNY=2030-02-03, MidAutumn=2030-09-12, Leap=0,  Eve=2031-01-22
            0x002C6AD6u, // 2031: CNY=2031-01-23, MidAutumn=2031-10-01, Leap=3,  Eve=2032-02-10
            0x00520B69u, // 2032: CNY=2032-02-11, MidAutumn=2032-09-19, Leap=0,  Eve=2033-01-30
            0x003D7752u, // 2033: CNY=2033-01-31, MidAutumn=2033-09-08, Leap=11, Eve=2034-02-18
            0x00620B52u, // 2034: CNY=2034-02-19, MidAutumn=2034-09-27, Leap=0,  Eve=2035-02-07
            0x004C0B25u, // 2035: CNY=2035-02-08, MidAutumn=2035-09-16, Leap=0,  Eve=2036-01-27
            0x0036DA4Bu, // 2036: CNY=2036-01-28, MidAutumn=2036-10-04, Leap=6,  Eve=2037-02-14
            0x005A0A4Bu, // 2037: CNY=2037-02-15, MidAutumn=2037-09-24, Leap=0,  Eve=2038-02-03
            0x004404ABu, // 2038: CNY=2038-02-04, MidAutumn=2038-09-13, Leap=0,  Eve=2039-01-23
            0x002EA55Bu, // 2039: CNY=2039-01-24, MidAutumn=2039-10-02, Leap=5,  Eve=2040-02-11
            0x005405ADu, // 2040: CNY=2040-02-12, MidAutumn=2040-09-20, Leap=0,  Eve=2041-01-31
            0x003E0B6Au, // 2041: CNY=2041-02-01, MidAutumn=2041-09-10, Leap=0,  Eve=2042-01-21
            0x002A5B52u, // 2042: CNY=2042-01-22, MidAutumn=2042-09-28, Leap=2,  Eve=2043-02-09
            0x00500D92u, // 2043: CNY=2043-02-10, MidAutumn=2043-09-17, Leap=0,  Eve=2044-01-29
            0x003AFD25u, // 2044: CNY=2044-01-30, MidAutumn=2044-10-05, Leap=7,  Eve=2045-02-16
            0x005E0D25u, // 2045: CNY=2045-02-17, MidAutumn=2045-09-25, Leap=0,  Eve=2046-02-05
            0x00480A55u, // 2046: CNY=2046-02-06, MidAutumn=2046-09-15, Leap=0,  Eve=2047-01-25
            0x0032B4ADu, // 2047: CNY=2047-01-26, MidAutumn=2047-10-04, Leap=5,  Eve=2048-02-13
            0x005804B6u, // 2048: CNY=2048-02-14, MidAutumn=2048-09-22, Leap=0,  Eve=2049-02-01
            0x004005B5u, // 2049: CNY=2049-02-02, MidAutumn=2049-09-11, Leap=0,  Eve=2050-01-22
            0x002C6DAAu, // 2050: CNY=2050-01-23, MidAutumn=2050-09-30, Leap=3,  Eve=2051-02-10
            0x00520EC9u, // 2051: CNY=2051-02-11, MidAutumn=2051-09-19, Leap=0,  Eve=2052-01-31
            0x003F1E92u, // 2052: CNY=2052-02-01, MidAutumn=2052-09-07, Leap=8,  Eve=2053-02-18
            0x00620E92u, // 2053: CNY=2053-02-19, MidAutumn=2053-09-26, Leap=0,  Eve=2054-02-07
            0x004C0D26u, // 2054: CNY=2054-02-08, MidAutumn=2054-09-16, Leap=0,  Eve=2055-01-27
            0x0036CA56u, // 2055: CNY=2055-01-28, MidAutumn=2055-10-05, Leap=6,  Eve=2056-02-14
            0x005A0A57u, // 2056: CNY=2056-02-15, MidAutumn=2056-09-24, Leap=0,  Eve=2057-02-03
            0x004404D6u, // 2057: CNY=2057-02-04, MidAutumn=2057-09-13, Leap=0,  Eve=2058-01-23
            0x002E86D5u, // 2058: CNY=2058-01-24, MidAutumn=2058-10-02, Leap=4,  Eve=2059-02-11
            0x00540755u, // 2059: CNY=2059-02-12, MidAutumn=2059-09-21, Leap=0,  Eve=2060-02-01
            0x00400749u  // 2060: CNY=2060-02-02, MidAutumn=2060-09-09, Leap=0,  Eve=2061-01-20
        };

        public static bool IsSupportedYear(int lunarYear) =>
            lunarYear >= MinLunarYear && lunarYear <= MaxLunarYear;

        public static int GetLeapMonth(int lunarYear)
        {
            if (!IsSupportedYear(lunarYear))
                return 0;

            uint packed = PackedYears[lunarYear - MinLunarYear];
            return (int)((packed >> 13) & 0xFu);
        }

        public static int GetMonthsInYear(int lunarYear) =>
            GetLeapMonth(lunarYear) > 0 ? 13 : 12;

        public static DateTime GetLunarNewYearDate(int lunarYear)
        {
            if (!TryGetLunarNewYearDate(lunarYear, out var date))
                throw new ArgumentOutOfRangeException(nameof(lunarYear), $"Supported range is {MinLunarYear}..{MaxLunarYear}.");
            return date;
        }

        public static bool TryGetLunarNewYearDate(int lunarYear, out DateTime gregorianDate)
        {
            gregorianDate = default;
            if (!IsSupportedYear(lunarYear))
                return false;

            uint packed = PackedYears[lunarYear - MinLunarYear];
            int offset = (int)((packed >> 17) & 0x7Fu);
            gregorianDate = new DateTime(lunarYear, 1, 1).AddDays(offset);
            return true;
        }

        public static int GetDaysInLunarMonth(int lunarYear, int lunarMonth, bool isLeapMonth = false)
        {
            if (!IsSupportedYear(lunarYear) || lunarMonth < 1 || lunarMonth > 12)
                return 0;

            int leapMonth = GetLeapMonth(lunarYear);
            if (isLeapMonth && leapMonth != lunarMonth)
                return 0;

            int monthIndex = ToZeroBasedMonthIndex(lunarMonth, isLeapMonth, leapMonth);
            uint packed = PackedYears[lunarYear - MinLunarYear];
            return ((packed >> monthIndex) & 1u) != 0 ? 30 : 29;
        }

        /// <summary>
        /// Converts a Chinese lunar date to a Gregorian date (date-only).
        /// If <paramref name="clampDayToMonthLength"/> is true, day 30 in a 29-day month
        /// clamps cleanly to day 29 (useful for New Year's Eve, 12/30 vs 12/29).
        /// </summary>
        public static bool TryToGregorian(
            int lunarYear,
            int lunarMonth,
            int lunarDay,
            bool isLeapMonth,
            out DateTime gregorianDate,
            bool clampDayToMonthLength = false)
        {
            gregorianDate = default;
            if (!IsSupportedYear(lunarYear) || lunarMonth < 1 || lunarMonth > 12 || lunarDay < 1 || lunarDay > 30)
                return false;

            int leapMonth = GetLeapMonth(lunarYear);
            if (isLeapMonth && leapMonth != lunarMonth)
                return false;

            int targetIndex = ToZeroBasedMonthIndex(lunarMonth, isLeapMonth, leapMonth);
            uint packed = PackedYears[lunarYear - MinLunarYear];
            int daysInTargetMonth = ((packed >> targetIndex) & 1u) != 0 ? 30 : 29;

            int resolvedDay = lunarDay;
            if (resolvedDay > daysInTargetMonth)
            {
                if (!clampDayToMonthLength)
                    return false;
                resolvedDay = daysInTargetMonth;
            }

            int dayOffset = (int)((packed >> 17) & 0x7Fu);
            for (int i = 0; i < targetIndex; i++)
                dayOffset += ((packed >> i) & 1u) != 0 ? 30 : 29;

            dayOffset += resolvedDay - 1;
            gregorianDate = new DateTime(lunarYear, 1, 1).AddDays(dayOffset);
            return true;
        }

        /// <summary>
        /// Returns New Year's Eve (the last day of the given lunar year, i.e., one day before the next CNY).
        /// </summary>
        public static bool TryGetNewYearsEve(int lunarYear, out DateTime gregorianDate) =>
            TryToGregorian(lunarYear, 12, 30, isLeapMonth: false, out gregorianDate, clampDayToMonthLength: true);

        /// <summary>
        /// Converts a Gregorian date within the supported table range to a Chinese lunar date.
        /// </summary>
        public static bool TryFromGregorian(DateTime gregorianDate, out ChineseLunarDate lunarDate)
        {
            lunarDate = default;
            DateTime d = gregorianDate.Date;

            int candidateYear = d.Year;
            if (candidateYear < MinLunarYear)
                return false;
            if (candidateYear > MaxLunarYear)
                candidateYear = MaxLunarYear;

            if (!TryGetLunarNewYearDate(candidateYear, out var cny))
                return false;

            if (d < cny)
            {
                candidateYear--;
                if (!TryGetLunarNewYearDate(candidateYear, out cny))
                    return false;
            }

            int remainingDays = (d - cny).Days;
            if (remainingDays < 0)
                return false;

            uint packed = PackedYears[candidateYear - MinLunarYear];
            int leapMonth = (int)((packed >> 13) & 0xFu);
            int totalMonths = leapMonth > 0 ? 13 : 12;

            for (int idx = 0; idx < totalMonths; idx++)
            {
                int monthDays = ((packed >> idx) & 1u) != 0 ? 30 : 29;
                if (remainingDays < monthDays)
                {
                    int lunarMonth;
                    bool isLeap = false;
                    if (leapMonth == 0 || idx < leapMonth)
                    {
                        lunarMonth = idx + 1;
                    }
                    else if (idx == leapMonth)
                    {
                        lunarMonth = leapMonth;
                        isLeap = true;
                    }
                    else
                    {
                        lunarMonth = idx;
                    }

                    lunarDate = new ChineseLunarDate(candidateYear, lunarMonth, remainingDays + 1, isLeap);
                    return true;
                }

                remainingDays -= monthDays;
            }

            return false;
        }

        private static int ToZeroBasedMonthIndex(int lunarMonth, bool isLeapMonth, int leapMonth)
        {
            if (leapMonth == 0)
                return lunarMonth - 1;
            if (isLeapMonth)
                return leapMonth; // immediately after regular month == leapMonth (which is at index leapMonth - 1)
            return lunarMonth > leapMonth ? lunarMonth : lunarMonth - 1;
        }
    }
}
