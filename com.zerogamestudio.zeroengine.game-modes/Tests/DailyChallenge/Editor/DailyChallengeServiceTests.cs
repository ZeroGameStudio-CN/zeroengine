using System;
using NUnit.Framework;
using ZeroEngine.DailyChallenge;

#nullable enable

namespace ZeroEngine.Tests.DailyChallenge
{
    public sealed class DailyChallengeServiceTests
    {
        [Test]
        public void SeedGenerator_IsCrossPlatformDeterministicAndSeparatesDatesRulesetsAndStreams()
        {
            var day1 = new DailyChallengeDateKey(2026, 12, 30);
            var day2 = new DailyChallengeDateKey(2026, 12, 31);

            ulong s1a = DailyChallengeSeedGenerator.ComputeSeed(day1, "pob_daily");
            ulong s1b = DailyChallengeSeedGenerator.ComputeSeed(day1, "pob_daily");
            ulong s2 = DailyChallengeSeedGenerator.ComputeSeed(day2, "pob_daily");
            ulong sOtherRule = DailyChallengeSeedGenerator.ComputeSeed(day1, "p5_daily");
            ulong sSalted = DailyChallengeSeedGenerator.ComputeSeed(day1, "pob_daily", "season2");

            Assert.That(s1a, Is.EqualTo(s1b));
            Assert.That(s1a, Is.Not.EqualTo(s2));
            Assert.That(s1a, Is.Not.EqualTo(sOtherRule));
            Assert.That(s1a, Is.Not.EqualTo(sSalted));

            ulong mapStream = DailyChallengeSeedGenerator.ComputeSubSeed(s1a, "map");
            ulong shopStream = DailyChallengeSeedGenerator.ComputeSubSeed(s1a, "shop");
            Assert.That(mapStream, Is.Not.EqualTo(shopStream));
            Assert.That(DailyChallengeSeedGenerator.ComputeSeed32(day1, "pob_daily"), Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void Service_EnforcesSingleAttemptPerUtcDayAndUnlocksAfterMidnightRollover()
        {
            DateTime clock = new DateTime(2026, 12, 30, 23, 50, 0, DateTimeKind.Utc);
            var service = new DailyChallengeService("pob_daily", maxHistoryDays: 30, maxAttemptsPerDay: 1, utcNowProvider: () => clock);

            Assert.That(service.GetTimeUntilNextUtcReset(), Is.EqualTo(TimeSpan.FromMinutes(10)));
            Assert.That(service.TryBeginTodayAttempt(out DailyChallengeAttempt attempt1, out string err1), Is.True, err1);
            Assert.That(attempt1.Date.IsoDate, Is.EqualTo("2026-12-30"));
            Assert.That(attempt1.AttemptNumber, Is.EqualTo(1));

            // Cannot begin a second attempt while one is already in progress.
            Assert.That(service.TryBeginTodayAttempt(out _, out string activeErr), Is.False);
            Assert.That(activeErr, Does.Contain("already in progress"));

            // Complete attempt; still locked for the rest of the same UTC day.
            Assert.That(service.TryCompleteAttempt(attempt1.Date, score: 4250, durationSeconds: 185.5, victory: true), Is.True);
            Assert.That(service.TryBeginTodayAttempt(out _, out string limitErr), Is.False);
            Assert.That(limitErr, Does.Contain("limit reached"));

            // Advance past UTC midnight -> new day unlocks cleanly with a distinct seed.
            clock = new DateTime(2026, 12, 31, 0, 1, 0, DateTimeKind.Utc);
            Assert.That(service.TryBeginTodayAttempt(out DailyChallengeAttempt attempt2, out string err2), Is.True, err2);
            Assert.That(attempt2.Date.IsoDate, Is.EqualTo("2026-12-31"));
            Assert.That(attempt2.Seed, Is.Not.EqualTo(attempt1.Seed));
        }

        [Test]
        public void Service_PrunesRolling30DayHistoryAndRoundTripsSerializedHistory()
        {
            DateTime clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var service = new DailyChallengeService("daily_v1", maxHistoryDays: 30, maxAttemptsPerDay: 1, utcNowProvider: () => clock);

            for (int day = 0; day < 35; day++)
            {
                clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);
                Assert.That(service.TryBeginTodayAttempt(out DailyChallengeAttempt att, out _), Is.True);
                Assert.That(service.TryCompleteAttempt(att.Date, score: 1000 + day, durationSeconds: 60.0 + day, victory: true), Is.True);
            }

            Assert.That(service.HistoryCount, Is.EqualTo(30));
            Assert.That(service.TryGetRecord(new DailyChallengeDateKey(2026, 1, 1), out _), Is.False, "Oldest dates beyond 30 days must be pruned.");
            Assert.That(service.TryGetRecord(new DailyChallengeDateKey(2026, 2, 4), out DailyChallengeRecord? latest), Is.True);
            Assert.That(latest!.Score, Is.EqualTo(1034));

            string serialized = service.SerializeHistoryLines();
            var restored = new DailyChallengeService("daily_v1", maxHistoryDays: 30, maxAttemptsPerDay: 1, utcNowProvider: () => clock);
            Assert.That(restored.TryImportHistoryLines(serialized, out string importErr), Is.True, importErr);
            Assert.That(restored.HistoryCount, Is.EqualTo(30));
            Assert.That(restored.TryGetRecord(new DailyChallengeDateKey(2026, 2, 4), out DailyChallengeRecord? restoredLatest), Is.True);
            Assert.That(restoredLatest!.Score, Is.EqualTo(1034));
            Assert.That(restoredLatest.Seed, Is.EqualTo(latest.Seed));

            // Reject mismatched ruleset or corrupt lines.
            var wrongRuleset = new DailyChallengeService("other_mode");
            Assert.That(wrongRuleset.TryImportHistoryLines(serialized, out _), Is.False);
            Assert.That(restored.TryImportHistoryLines("ZEDC1|daily_v1\nbad-line", out _), Is.False);
        }
    }
}
