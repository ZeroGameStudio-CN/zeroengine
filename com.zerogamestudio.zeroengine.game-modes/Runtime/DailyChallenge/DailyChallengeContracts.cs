using System;
using System.Collections.Generic;
using System.Globalization;

#nullable enable

namespace ZeroEngine.DailyChallenge
{
    public enum DailyChallengeStatus : byte
    {
        None = 0,
        InProgress = 1,
        Completed = 2,
        Failed = 3,
        Abandoned = 4
    }

    public readonly struct DailyChallengeDateKey : IEquatable<DailyChallengeDateKey>, IComparable<DailyChallengeDateKey>
    {
        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public DailyChallengeDateKey(int year, int month, int day)
        {
            var dt = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
            Year = dt.Year;
            Month = dt.Month;
            Day = dt.Day;
            DayNumber = (int)(dt - UnixEpochUtc).TotalDays;
        }

        public int Year { get; }
        public int Month { get; }
        public int Day { get; }
        public int DayNumber { get; }

        public bool IsValid => Year >= 1970 && Month >= 1 && Month <= 12 && Day >= 1 && Day <= 31;

        public string IsoDate => IsValid
            ? string.Format(CultureInfo.InvariantCulture, "{0:D4}-{1:D2}-{2:D2}", Year, Month, Day)
            : string.Empty;

        public DateTime ToUtcMidnight() =>
            IsValid ? new DateTime(Year, Month, Day, 0, 0, 0, DateTimeKind.Utc) : UnixEpochUtc;

        public DailyChallengeDateKey AddDays(int deltaDays)
        {
            DateTime next = ToUtcMidnight().AddDays(deltaDays);
            return new DailyChallengeDateKey(next.Year, next.Month, next.Day);
        }

        public static DailyChallengeDateKey FromUtc(DateTime utcDateTime)
        {
            DateTime utc = utcDateTime.Kind == DateTimeKind.Utc
                ? utcDateTime
                : utcDateTime.ToUniversalTime();
            return new DailyChallengeDateKey(utc.Year, utc.Month, utc.Day);
        }

        public static DailyChallengeDateKey FromUnixSeconds(long unixSeconds)
        {
            DateTime utc = UnixEpochUtc.AddSeconds(unixSeconds);
            return new DailyChallengeDateKey(utc.Year, utc.Month, utc.Day);
        }

        public static bool TryParse(string? isoDate, out DailyChallengeDateKey key)
        {
            key = default;
            if (string.IsNullOrWhiteSpace(isoDate))
                return false;

            string trimmed = isoDate!.Trim();
            if (trimmed.Length != 10 || trimmed[4] != '-' || trimmed[7] != '-')
                return false;

            if (!DateTime.TryParseExact(
                    trimmed,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTime parsed))
            {
                return false;
            }

            if (parsed.Year < 1970)
                return false;

            key = new DailyChallengeDateKey(parsed.Year, parsed.Month, parsed.Day);
            return true;
        }

        public bool Equals(DailyChallengeDateKey other) =>
            Year == other.Year && Month == other.Month && Day == other.Day;

        public override bool Equals(object? obj) => obj is DailyChallengeDateKey other && Equals(other);

        public override int GetHashCode() => (Year * 10000) + (Month * 100) + Day;

        public int CompareTo(DailyChallengeDateKey other) => DayNumber.CompareTo(other.DayNumber);

        public override string ToString() => IsoDate;

        public static bool operator ==(DailyChallengeDateKey left, DailyChallengeDateKey right) => left.Equals(right);
        public static bool operator !=(DailyChallengeDateKey left, DailyChallengeDateKey right) => !left.Equals(right);
        public static bool operator <(DailyChallengeDateKey left, DailyChallengeDateKey right) => left.CompareTo(right) < 0;
        public static bool operator >(DailyChallengeDateKey left, DailyChallengeDateKey right) => left.CompareTo(right) > 0;
        public static bool operator <=(DailyChallengeDateKey left, DailyChallengeDateKey right) => left.CompareTo(right) <= 0;
        public static bool operator >=(DailyChallengeDateKey left, DailyChallengeDateKey right) => left.CompareTo(right) >= 0;
    }

    public readonly struct DailyChallengeAttempt
    {
        public DailyChallengeAttempt(
            DailyChallengeDateKey date,
            string rulesetId,
            ulong seed,
            int attemptNumber,
            long startedAtUnix)
        {
            Date = date;
            RulesetId = rulesetId ?? string.Empty;
            Seed = seed;
            AttemptNumber = attemptNumber;
            StartedAtUnix = startedAtUnix;
        }

        public DailyChallengeDateKey Date { get; }
        public string RulesetId { get; }
        public ulong Seed { get; }
        public int Seed32 => (int)(Seed & 0x7FFFFFFFul);
        public int AttemptNumber { get; }
        public long StartedAtUnix { get; }
    }

    public sealed class DailyChallengeRecord
    {
        public DailyChallengeRecord(
            DailyChallengeDateKey date,
            string rulesetId,
            ulong seed,
            DailyChallengeStatus status,
            int score,
            double durationSeconds,
            int attemptCount,
            long startedAtUnix,
            long finishedAtUnix)
        {
            Date = date;
            RulesetId = string.IsNullOrWhiteSpace(rulesetId) ? "default" : rulesetId.Trim();
            Seed = seed;
            Status = status;
            Score = score;
            DurationSeconds = double.IsNaN(durationSeconds) || double.IsInfinity(durationSeconds) || durationSeconds < 0d
                ? 0d
                : durationSeconds;
            AttemptCount = attemptCount < 0 ? 0 : attemptCount;
            StartedAtUnix = startedAtUnix;
            FinishedAtUnix = finishedAtUnix;
        }

        public DailyChallengeDateKey Date { get; }
        public string RulesetId { get; }
        public ulong Seed { get; }
        public DailyChallengeStatus Status { get; }
        public int Score { get; }
        public double DurationSeconds { get; }
        public int AttemptCount { get; }
        public long StartedAtUnix { get; }
        public long FinishedAtUnix { get; }
    }

    public sealed class DailyChallengeHistorySnapshot
    {
        public const int CurrentSchemaVersion = 1;

        public DailyChallengeHistorySnapshot(
            int schemaVersion,
            string rulesetId,
            IReadOnlyList<DailyChallengeRecord>? records)
        {
            SchemaVersion = schemaVersion;
            RulesetId = string.IsNullOrWhiteSpace(rulesetId) ? "default" : rulesetId.Trim();
            Records = records ?? Array.Empty<DailyChallengeRecord>();
        }

        public int SchemaVersion { get; }
        public string RulesetId { get; }
        public IReadOnlyList<DailyChallengeRecord> Records { get; }
    }
}
