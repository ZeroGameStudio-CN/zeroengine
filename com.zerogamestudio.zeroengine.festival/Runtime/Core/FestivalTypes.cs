using System;
using System.Collections.Generic;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Player-facing festival presentation preference.
    /// </summary>
    public enum FestivalPreferenceMode
    {
        /// <summary>Resolve festivals automatically from the active clock.</summary>
        Auto = 0,
        /// <summary>Disable all festive overrides and restore the default game presentation.</summary>
        Off = 1,
        /// <summary>Force a specific festival active regardless of calendar date.</summary>
        Force = 2
    }

    /// <summary>
    /// Reset policy for festival rewards / easter-egg claims.
    /// </summary>
    public enum FestivalClaimScope
    {
        /// <summary>Claimable once per festival occurrence year (e.g. Christmas 2026 vs Christmas 2027).</summary>
        PerFestivalYear = 0,
        /// <summary>Claimable once permanently per save/store.</summary>
        OnceEver = 1,
        /// <summary>Claimable once per calendar day within the festival.</summary>
        Daily = 2
    }

    /// <summary>
    /// Built-in calendar rule kinds supported by the pure C# engine.
    /// </summary>
    public enum FestivalDateRuleKind
    {
        FixedGregorian = 0,
        ChineseLunar = 1,
        NthWeekdayOfMonth = 2
    }

    /// <summary>
    /// Target boundary kind returned by festival countdown queries.
    /// </summary>
    public enum FestivalCountdownTargetKind
    {
        Start = 0,
        Peak = 1,
        End = 2
    }

    /// <summary>
    /// Resolved timezone-aware countdown toward a festival start, peak, or end boundary.
    /// </summary>
    public readonly struct FestivalCountdown
    {
        public string FestivalId { get; }
        public string DisplayName { get; }
        public int OccurrenceYear { get; }
        public FestivalCountdownTargetKind TargetKind { get; }
        public DateTimeOffset TargetTime { get; }
        public TimeSpan Remaining { get; }
        public bool IsClockVerified { get; }
        public bool IsDebugOverride { get; }

        public FestivalCountdown(
            string festivalId,
            string displayName,
            int occurrenceYear,
            FestivalCountdownTargetKind targetKind,
            DateTimeOffset targetTime,
            TimeSpan remaining,
            bool isClockVerified,
            bool isDebugOverride)
        {
            FestivalId = festivalId ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? FestivalId : displayName;
            OccurrenceYear = occurrenceYear;
            TargetKind = targetKind;
            TargetTime = targetTime;
            Remaining = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            IsClockVerified = isClockVerified;
            IsDebugOverride = isDebugOverride;
        }
    }

    /// <summary>
    /// Represents a Chinese lunar calendar date (1-based month and day).
    /// </summary>
    public readonly struct ChineseLunarDate : IEquatable<ChineseLunarDate>
    {
        public int Year { get; }
        public int Month { get; }
        public int Day { get; }
        public bool IsLeapMonth { get; }

        public ChineseLunarDate(int year, int month, int day, bool isLeapMonth = false)
        {
            Year = year;
            Month = month;
            Day = day;
            IsLeapMonth = isLeapMonth;
        }

        public bool Equals(ChineseLunarDate other) =>
            Year == other.Year && Month == other.Month && Day == other.Day && IsLeapMonth == other.IsLeapMonth;

        public override bool Equals(object obj) => obj is ChineseLunarDate other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Year;
                hash = (hash * 397) ^ Month;
                hash = (hash * 397) ^ Day;
                hash = (hash * 397) ^ (IsLeapMonth ? 1 : 0);
                return hash;
            }
        }

        public override string ToString() => IsLeapMonth
            ? $"{Year}-L{Month:00}-{Day:00}"
            : $"{Year}-{Month:00}-{Day:00}";
    }

    /// <summary>
    /// A resolved Gregorian date range for a single festival occurrence.
    /// Dates are date-only (00:00:00), inclusive on both ends.
    /// </summary>
    public readonly struct FestivalOccurrence
    {
        public int OccurrenceYear { get; }
        public DateTime StartDate { get; }
        public DateTime EndDate { get; }
        public DateTime? PeakDate { get; }

        public FestivalOccurrence(int occurrenceYear, DateTime startDate, DateTime endDate, DateTime? peakDate = null)
        {
            OccurrenceYear = occurrenceYear;
            StartDate = startDate.Date;
            EndDate = endDate.Date;
            PeakDate = peakDate?.Date;
        }

        public bool Contains(DateTime date)
        {
            DateTime d = date.Date;
            return d >= StartDate && d <= EndDate;
        }

        public bool IsPeak(DateTime date) => PeakDate.HasValue && date.Date == PeakDate.Value;
    }

    /// <summary>
    /// Describes one active festival inside a <see cref="FestivalSnapshot"/>.
    /// </summary>
    public sealed class FestivalActiveEntry
    {
        public string Id { get; }
        public string DisplayName { get; }
        public int Priority { get; }
        public bool ExclusivePrimary { get; }
        public int OccurrenceYear { get; }
        public DateTime StartDate { get; }
        public DateTime EndDate { get; }
        public DateTime? PeakDate { get; }
        public bool IsPeakDay { get; }
        public bool IsForced { get; }

        public FestivalActiveEntry(
            string id,
            string displayName,
            int priority,
            bool exclusivePrimary,
            int occurrenceYear,
            DateTime startDate,
            DateTime endDate,
            DateTime? peakDate,
            bool isPeakDay,
            bool isForced)
        {
            Id = id ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName;
            Priority = priority;
            ExclusivePrimary = exclusivePrimary;
            OccurrenceYear = occurrenceYear;
            StartDate = startDate.Date;
            EndDate = endDate.Date;
            PeakDate = peakDate?.Date;
            IsPeakDay = isPeakDay;
            IsForced = isForced;
        }
    }

    /// <summary>
    /// Immutable evaluation result for a given moment, preference, and debug override.
    /// </summary>
    public sealed class FestivalSnapshot
    {
        public static FestivalSnapshot Empty(
            DateTime evaluatedDate,
            FestivalPreferenceMode preferenceMode = FestivalPreferenceMode.Auto,
            FestivalClockSource clockSource = FestivalClockSource.OfflineLocal,
            FestivalClockTrust clockTrust = FestivalClockTrust.UnverifiedOffline) =>
            new FestivalSnapshot(
                evaluatedDate,
                preferenceMode,
                isDebugOverride: false,
                primaryFestival: null,
                activeFestivals: Array.Empty<FestivalActiveEntry>(),
                clockSource: clockSource,
                clockTrust: clockTrust);

        public DateTime EvaluatedDate { get; }
        public FestivalPreferenceMode PreferenceMode { get; }
        public bool IsDebugOverride { get; }
        public FestivalActiveEntry PrimaryFestival { get; }
        public IReadOnlyList<FestivalActiveEntry> ActiveFestivals { get; }
        public FestivalClockSource ClockSource { get; }
        public FestivalClockTrust ClockTrust { get; }
        internal bool IsForcedSnapshot { get; }

        public string PrimaryFestivalId => PrimaryFestival?.Id ?? string.Empty;
        public bool HasActiveFestival => ActiveFestivals.Count > 0;
        public bool IsClockVerified => ClockTrust == FestivalClockTrust.Verified;
        public bool IsClockTampered => ClockTrust == FestivalClockTrust.Tampered;

        public FestivalSnapshot(
            DateTime evaluatedDate,
            FestivalPreferenceMode preferenceMode,
            bool isDebugOverride,
            FestivalActiveEntry primaryFestival,
            IReadOnlyList<FestivalActiveEntry> activeFestivals,
            FestivalClockSource clockSource = FestivalClockSource.OfflineLocal,
            FestivalClockTrust clockTrust = FestivalClockTrust.UnverifiedOffline,
            bool isForcedSnapshot = false)
        {
            EvaluatedDate = evaluatedDate.Date;
            PreferenceMode = preferenceMode;
            IsDebugOverride = isDebugOverride;
            PrimaryFestival = primaryFestival;
            ActiveFestivals = activeFestivals ?? Array.Empty<FestivalActiveEntry>();
            ClockSource = clockSource;
            ClockTrust = clockTrust;
            IsForcedSnapshot = isForcedSnapshot || preferenceMode == FestivalPreferenceMode.Force;
        }

        public bool IsActive(string festivalId)
        {
            if (string.IsNullOrWhiteSpace(festivalId))
                return false;

            string target = festivalId.Trim();
            for (int i = 0; i < ActiveFestivals.Count; i++)
            {
                if (string.Equals(ActiveFestivals[i].Id.Trim(), target, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        public bool IsPrimary(string festivalId)
        {
            if (string.IsNullOrWhiteSpace(festivalId) || PrimaryFestival == null)
                return false;

            return string.Equals(PrimaryFestival.Id.Trim(), festivalId.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public bool TryGetActive(string festivalId, out FestivalActiveEntry entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(festivalId))
                return false;

            string target = festivalId.Trim();
            for (int i = 0; i < ActiveFestivals.Count; i++)
            {
                if (string.Equals(ActiveFestivals[i].Id.Trim(), target, StringComparison.OrdinalIgnoreCase))
                {
                    entry = ActiveFestivals[i];
                    return true;
                }
            }

            return false;
        }

        public bool IsPeakDay(string festivalId) => TryGetActive(festivalId, out var entry) && entry.IsPeakDay;

        public bool ContentEquals(FestivalSnapshot other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other == null)
                return false;
            if (EvaluatedDate != other.EvaluatedDate
                || PreferenceMode != other.PreferenceMode
                || IsDebugOverride != other.IsDebugOverride
                || ClockSource != other.ClockSource
                || ClockTrust != other.ClockTrust
                || !string.Equals(PrimaryFestivalId, other.PrimaryFestivalId, StringComparison.OrdinalIgnoreCase)
                || ActiveFestivals.Count != other.ActiveFestivals.Count)
            {
                return false;
            }

            for (int i = 0; i < ActiveFestivals.Count; i++)
            {
                var a = ActiveFestivals[i];
                var b = other.ActiveFestivals[i];
                if (!string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase)
                    || a.OccurrenceYear != b.OccurrenceYear
                    || a.IsPeakDay != b.IsPeakDay
                    || a.IsForced != b.IsForced)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// One resolved occurrence inside a year inspection report.
    /// </summary>
    public sealed class FestivalYearEntry
    {
        public string FestivalId { get; }
        public string DisplayName { get; }
        public int Priority { get; }
        public FestivalOccurrence Occurrence { get; }

        public FestivalYearEntry(string festivalId, string displayName, int priority, FestivalOccurrence occurrence)
        {
            FestivalId = festivalId;
            DisplayName = displayName;
            Priority = priority;
            Occurrence = occurrence;
        }
    }

    /// <summary>
    /// Describes an overlap between two festival occurrences in a year inspection report.
    /// </summary>
    public sealed class FestivalConflictEntry
    {
        public string WinnerId { get; }
        public string OtherId { get; }
        public DateTime OverlapStart { get; }
        public DateTime OverlapEnd { get; }

        public FestivalConflictEntry(string winnerId, string otherId, DateTime overlapStart, DateTime overlapEnd)
        {
            WinnerId = winnerId;
            OtherId = otherId;
            OverlapStart = overlapStart.Date;
            OverlapEnd = overlapEnd.Date;
        }
    }

    /// <summary>
    /// Full calendar schedule and overlap inspection result for a Gregorian year.
    /// </summary>
    public sealed class FestivalYearReport
    {
        public int Year { get; }
        public IReadOnlyList<FestivalYearEntry> Entries { get; }
        public IReadOnlyList<FestivalConflictEntry> Overlaps { get; }

        public FestivalYearReport(int year, IReadOnlyList<FestivalYearEntry> entries, IReadOnlyList<FestivalConflictEntry> overlaps)
        {
            Year = year;
            Entries = entries ?? Array.Empty<FestivalYearEntry>();
            Overlaps = overlaps ?? Array.Empty<FestivalConflictEntry>();
        }
    }
}
