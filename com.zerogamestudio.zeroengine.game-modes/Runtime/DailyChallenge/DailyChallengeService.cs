using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

#nullable enable

namespace ZeroEngine.DailyChallenge
{
    /// <summary>
    /// Stateful UTC daily challenge manager providing deterministic daily seeds,
    /// configurable once-per-day anti-replay locks, bounded 30-day rolling history,
    /// and zero-dependency AOT-safe serialization.
    /// </summary>
    public sealed class DailyChallengeService
    {
        public const int DefaultMaxHistoryDays = 30;
        public const int MaxAllowedHistoryDays = 365;

        private static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly Func<DateTime> _utcNowProvider;
        private readonly string _rulesetId;
        private readonly string _salt;
        private readonly int _maxHistoryDays;
        private readonly int _maxAttemptsPerDay;
        private readonly Dictionary<DailyChallengeDateKey, DailyChallengeRecord> _history =
            new Dictionary<DailyChallengeDateKey, DailyChallengeRecord>();

        public DailyChallengeService(
            string rulesetId = "default",
            string salt = "",
            int maxHistoryDays = DefaultMaxHistoryDays,
            int maxAttemptsPerDay = 1,
            Func<DateTime>? utcNowProvider = null)
        {
            if (maxHistoryDays < 1 || maxHistoryDays > MaxAllowedHistoryDays)
                throw new ArgumentOutOfRangeException(nameof(maxHistoryDays));
            if (maxAttemptsPerDay < 1 || maxAttemptsPerDay > 100)
                throw new ArgumentOutOfRangeException(nameof(maxAttemptsPerDay));

            _rulesetId = string.IsNullOrWhiteSpace(rulesetId) ? "default" : rulesetId.Trim();
            _salt = salt != null ? salt.Trim() : string.Empty;
            _maxHistoryDays = maxHistoryDays;
            _maxAttemptsPerDay = maxAttemptsPerDay;
            _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
        }

        public string RulesetId => _rulesetId;
        public int MaxHistoryDays => _maxHistoryDays;
        public int MaxAttemptsPerDay => _maxAttemptsPerDay;
        public int HistoryCount => _history.Count;

        public DailyChallengeDateKey GetCurrentDateUtc()
        {
            return DailyChallengeDateKey.FromUtc(GetUtcNow());
        }

        public TimeSpan GetTimeUntilNextUtcReset()
        {
            DateTime now = GetUtcNow();
            DateTime nextMidnight = new DateTime(now.Year, now.Month, now.Day, 0, 0, 0, DateTimeKind.Utc).AddDays(1);
            TimeSpan remaining = nextMidnight - now;
            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }

        public ulong GetSeedForDate(DailyChallengeDateKey date)
        {
            return DailyChallengeSeedGenerator.ComputeSeed(date, _rulesetId, _salt);
        }

        public ulong GetTodaySeed()
        {
            return GetSeedForDate(GetCurrentDateUtc());
        }

        public bool TryGetRecord(DailyChallengeDateKey date, out DailyChallengeRecord? record)
        {
            return _history.TryGetValue(date, out record);
        }

        public bool CanStartTodayAttempt(out string reason)
        {
            DailyChallengeDateKey today = GetCurrentDateUtc();
            if (!_history.TryGetValue(today, out DailyChallengeRecord? existing))
            {
                reason = string.Empty;
                return true;
            }

            if (existing.Status == DailyChallengeStatus.InProgress)
            {
                reason = "A daily challenge attempt for today is already in progress.";
                return false;
            }

            if (existing.AttemptCount >= _maxAttemptsPerDay)
            {
                reason = "Daily challenge attempt limit reached for today.";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        public bool TryBeginTodayAttempt(out DailyChallengeAttempt attempt, out string reason)
        {
            attempt = default;
            if (!CanStartTodayAttempt(out reason))
                return false;

            DateTime now = GetUtcNow();
            DailyChallengeDateKey today = DailyChallengeDateKey.FromUtc(now);
            long nowUnix = ToUnixSeconds(now);
            ulong seed = GetSeedForDate(today);

            int nextAttemptNumber = _history.TryGetValue(today, out DailyChallengeRecord? existing)
                ? existing.AttemptCount + 1
                : 1;

            _history[today] = new DailyChallengeRecord(
                today,
                _rulesetId,
                seed,
                DailyChallengeStatus.InProgress,
                score: existing != null ? existing.Score : 0,
                durationSeconds: 0d,
                attemptCount: nextAttemptNumber,
                startedAtUnix: nowUnix,
                finishedAtUnix: 0L);

            PruneHistoryToBound();
            attempt = new DailyChallengeAttempt(today, _rulesetId, seed, nextAttemptNumber, nowUnix);
            reason = string.Empty;
            return true;
        }

        public bool TryCompleteAttempt(DailyChallengeDateKey date, int score, double durationSeconds, bool victory)
        {
            if (!_history.TryGetValue(date, out DailyChallengeRecord? existing)
                || existing.Status != DailyChallengeStatus.InProgress)
            {
                return false;
            }

            long finishedUnix = ToUnixSeconds(GetUtcNow());
            int bestScore = existing.AttemptCount > 1 ? Math.Max(existing.Score, score) : score;
            _history[date] = new DailyChallengeRecord(
                date,
                existing.RulesetId,
                existing.Seed,
                victory ? DailyChallengeStatus.Completed : DailyChallengeStatus.Failed,
                bestScore,
                durationSeconds,
                existing.AttemptCount,
                existing.StartedAtUnix,
                finishedUnix);
            return true;
        }

        public bool TryAbandonAttempt(DailyChallengeDateKey date)
        {
            if (!_history.TryGetValue(date, out DailyChallengeRecord? existing)
                || existing.Status != DailyChallengeStatus.InProgress)
            {
                return false;
            }

            long finishedUnix = ToUnixSeconds(GetUtcNow());
            _history[date] = new DailyChallengeRecord(
                date,
                existing.RulesetId,
                existing.Seed,
                DailyChallengeStatus.Abandoned,
                existing.Score,
                existing.DurationSeconds,
                existing.AttemptCount,
                existing.StartedAtUnix,
                finishedUnix);
            return true;
        }

        public DailyChallengeHistorySnapshot ExportSnapshot()
        {
            var sorted = new List<DailyChallengeRecord>(_history.Values);
            sorted.Sort((a, b) => b.Date.CompareTo(a.Date));
            return new DailyChallengeHistorySnapshot(
                DailyChallengeHistorySnapshot.CurrentSchemaVersion,
                _rulesetId,
                sorted.AsReadOnly());
        }

        public void ImportSnapshot(DailyChallengeHistorySnapshot? snapshot)
        {
            _history.Clear();
            if (snapshot == null || snapshot.Records == null)
                return;

            for (int i = 0; i < snapshot.Records.Count; i++)
            {
                DailyChallengeRecord rec = snapshot.Records[i];
                if (rec == null || !rec.Date.IsValid)
                    continue;
                if (!string.Equals(rec.RulesetId, _rulesetId, StringComparison.Ordinal))
                    continue;

                _history[rec.Date] = rec;
            }

            PruneHistoryToBound();
        }

        public string SerializeHistoryLines()
        {
            DailyChallengeHistorySnapshot snap = ExportSnapshot();
            var sb = new StringBuilder();
            sb.Append("ZEDC1|").Append(EscapeToken(snap.RulesetId)).Append('\n');
            for (int i = 0; i < snap.Records.Count; i++)
            {
                DailyChallengeRecord r = snap.Records[i];
                sb.Append(r.Date.IsoDate).Append('|')
                  .Append(r.Seed.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(((byte)r.Status).ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(r.Score.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(r.DurationSeconds.ToString("R", CultureInfo.InvariantCulture)).Append('|')
                  .Append(r.AttemptCount.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(r.StartedAtUnix.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(r.FinishedAtUnix.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
            return sb.ToString();
        }

        public bool TryImportHistoryLines(string? payload, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(payload))
            {
                error = "Daily challenge history payload is empty.";
                return false;
            }

            string[] lines = payload!.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0 || !lines[0].StartsWith("ZEDC1|", StringComparison.Ordinal))
            {
                error = "Unrecognized daily challenge history header.";
                return false;
            }

            string payloadRuleset = UnescapeToken(lines[0].Substring("ZEDC1|".Length));
            if (!string.Equals(payloadRuleset, _rulesetId, StringComparison.Ordinal))
            {
                error = $"Ruleset mismatch: expected '{_rulesetId}', got '{payloadRuleset}'.";
                return false;
            }

            var parsed = new List<DailyChallengeRecord>();
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0)
                    continue;

                string[] cols = line.Split('|');
                if (cols.Length != 8)
                {
                    error = $"Malformed history line {i + 1}.";
                    return false;
                }

                if (!DailyChallengeDateKey.TryParse(cols[0], out DailyChallengeDateKey date)
                    || !ulong.TryParse(cols[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed)
                    || !byte.TryParse(cols[2], NumberStyles.None, CultureInfo.InvariantCulture, out byte statusByte)
                    || !Enum.IsDefined(typeof(DailyChallengeStatus), statusByte)
                    || !int.TryParse(cols[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int score)
                    || !double.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double duration)
                    || !int.TryParse(cols[5], NumberStyles.None, CultureInfo.InvariantCulture, out int attempts)
                    || !long.TryParse(cols[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out long startedAt)
                    || !long.TryParse(cols[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out long finishedAt))
                {
                    error = $"Invalid field value on history line {i + 1}.";
                    return false;
                }

                parsed.Add(new DailyChallengeRecord(
                    date,
                    _rulesetId,
                    seed,
                    (DailyChallengeStatus)statusByte,
                    score,
                    duration,
                    attempts,
                    startedAt,
                    finishedAt));
            }

            ImportSnapshot(new DailyChallengeHistorySnapshot(
                DailyChallengeHistorySnapshot.CurrentSchemaVersion,
                _rulesetId,
                parsed));
            return true;
        }

        private void PruneHistoryToBound()
        {
            if (_history.Count <= _maxHistoryDays)
                return;

            var keys = new List<DailyChallengeDateKey>(_history.Keys);
            keys.Sort(); // Ascending oldest first.
            int toRemove = keys.Count - _maxHistoryDays;
            for (int i = 0; i < toRemove; i++)
                _history.Remove(keys[i]);
        }

        private DateTime GetUtcNow()
        {
            DateTime dt = _utcNowProvider();
            return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
        }

        private static long ToUnixSeconds(DateTime utc)
        {
            return (long)(utc - UnixEpochUtc).TotalSeconds;
        }

        private static string EscapeToken(string value)
        {
            return (value ?? string.Empty).Replace("%", "%25").Replace("|", "%7C").Replace("\r", "").Replace("\n", "");
        }

        private static string UnescapeToken(string value)
        {
            return (value ?? string.Empty).Replace("%7C", "|").Replace("%25", "%");
        }
    }
}
