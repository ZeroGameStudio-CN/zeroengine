using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZGS.Analytics.Tests.Editor
{
    public sealed class GameplayTelemetryTests
    {
        [Test]
        public void Milestones_OnlyRecordAcceptedAllowlistedStepsOncePerSession()
        {
            var tracker = new StartupMilestones("menu", "play");
            var attempts = new List<Dictionary<string, object>>();
            bool Enqueue(string name, Dictionary<string, object> data, AnalyticsEventOptions options)
            {
                Assert.That(name, Is.EqualTo("startup_milestone"));
                Assert.That(options.Durable, Is.False);
                attempts.Add(data);
                return attempts.Count != 1;
            }

            Assert.That(tracker.TryRecord("a", "menu", 1f, false, false, Enqueue), Is.False);
            Assert.That(tracker.TryRecord("a", "menu", 2f, true, true, Enqueue), Is.True);
            Assert.That(tracker.TryRecord("a", "menu", 3f, false, false, Enqueue), Is.False);
            Assert.That(tracker.TryRecord("a", "email@example.org", 4f, false, false, Enqueue), Is.False);
            Assert.That(tracker.TryRecord("a", "play", float.NaN, false, false, Enqueue), Is.False);
            Assert.That(tracker.TryRecord("b", "menu", 1f, false, false, Enqueue), Is.True);
            Assert.That(attempts.Count, Is.EqualTo(3));
            Assert.That(attempts[1]["step"], Is.EqualTo("menu"));
            Assert.That(attempts[1]["startup_seconds"], Is.EqualTo(2f));
            Assert.That(attempts[1]["is_debug_run"], Is.True);
            Assert.That(attempts[1]["is_modded"], Is.True);
            Assert.That(attempts[1].ContainsKey("session_id"), Is.False);
        }

        [Test]
        public void Milestones_RejectBadDefinitionsAndIsolateFailedOrRecursiveCalls()
        {
            Assert.Throws<ArgumentException>(() => new StartupMilestones("a", "a"));
            Assert.Throws<ArgumentException>(() => new StartupMilestones("user/path"));
            Assert.Throws<ArgumentException>(() => new StartupMilestones(new string('s', 49)));
            var tracker = new StartupMilestones("resume");
            Assert.That(tracker.TryRecord("resume"), Is.False, "The public API cannot send Editor traffic.");
            Assert.That(tracker.TryRecord("s", "resume", 1, false, false,
                (_, _, _) => throw new InvalidOperationException()), Is.False);
            bool reentered = true;
            Assert.That(tracker.TryRecord("s", "resume", 2, false, false, (_, _, _) =>
            {
                reentered = tracker.TryRecord("s", "resume", 2, false, false, (_, _, _) => true);
                return true;
            }), Is.True);
            Assert.That(reentered, Is.False);
        }

        [Test]
        public void Context_SeparatesReportedVersionFromOpeningVersionAndRejectsMixedRuns()
        {
            var context = new AnalyticsRunContext("run-01", "EA 1.0");
            var data = new Dictionary<string, object> { ["app_version"] = "EA 1.1" };
            Assert.That(context.TryApplyTo(data), Is.True);
            Assert.That(context.TryApplyTo(data), Is.True);
            Assert.That(data["run_start_version"], Is.EqualTo("EA 1.0"));
            Assert.That(data["app_version"], Is.EqualTo("EA 1.1"));
            Assert.That(new AnalyticsRunContext("run-02", "EA 1.1").TryApplyTo(data), Is.False);
            Assert.That(data["run_id"], Is.EqualTo("run-01"));
            var conflicting = new Dictionary<string, object> { ["run_start_version"] = "EA 2" };
            Assert.That(context.TryApplyTo(conflicting), Is.False);
            Assert.That(conflicting.ContainsKey("run_id"), Is.False);
            var old = new Dictionary<string, object>();
            Assert.That(new AnalyticsRunContext("old", null).TryApplyTo(old), Is.True);
            Assert.That(old.ContainsKey("run_start_version"), Is.False);
            Assert.That(default(AnalyticsRunContext).TryApplyTo(old), Is.False);
            Assert.Throws<ArgumentException>(() => new AnalyticsRunContext("mail@example.org", "1"));
            Assert.Throws<ArgumentException>(() => new AnalyticsRunContext("run", "C:/dir/file"));
        }

        [Test]
        public void Observation_UsesRealQueueAndUniqueEnvelopesWithoutFlushing()
        {
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "analytics-observations-" + Guid.NewGuid().ToString("N"));
            var queue = new FileEventQueueStore(tempDir, maxEvents: 4, minFreeDiskBytes: 0);
            try
            {
                var provider = new ZGSServerProvider("https://example.invalid", "fixture", "FIXTURE", queue);
                var milestones = new StartupMilestones("ready");
                Assert.That(milestones.TryRecord("session", "ready", 2.5f, false, false, provider.TryLogEvent), Is.True);
                var run = new AnalyticsRunContext("attempt-07", "EA 1.0");
                var frames = new GameplayFrameTimes();
                frames.Record(0.018f);
                var props = new Dictionary<string, object>();
                Assert.That(run.TryApplyTo(props) && frames.TryWriteTo(props), Is.True);
                for (int i = 0; i < 2; i++)
                    Assert.That(provider.TryLogEvent("run_progress", props, default), Is.True);

                var rows = queue.GetPendingJsonSnapshot();
                Assert.That(rows, Has.Length.EqualTo(3));
                StringAssert.Contains("\"event\":\"startup_milestone\"", rows[0]);
                StringAssert.Contains("\"step\":\"ready\"", rows[0]);
                StringAssert.Contains("\"run_start_version\":\"EA 1.0\"", rows[1]);
                StringAssert.Contains("\"sampled_frame_count\":1", rows[1]);
                StringAssert.Contains("\"run_id\":\"attempt-07\"", rows[2]);
                string EventId(string row) => row.Substring(0, row.IndexOf(",", StringComparison.Ordinal));
                Assert.That(EventId(rows[1]), Is.Not.EqualTo(EventId(rows[2])));
            }
            finally
            {
                queue.Dispose();
                try { if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Test]
        public void Frames_SnapshotsUseBoundedNearestRanksAndStrictHitchThresholds()
        {
            var stats = new GameplayFrameTimes();
            var results = new Dictionary<string, object>();
            foreach (float dt in new[] { 0f, -1f, float.NaN, float.PositiveInfinity }) stats.Record(dt);
            Assert.That(stats.TryWriteTo(results), Is.False);
            Assert.That(results.Count, Is.Zero);
            for (int i = 0; i < 95; i++) stats.Record(0.016f);
            foreach (float dt in new[] { 0.05f, 0.051f, 0.1f, 0.2f, 0.5f }) stats.Record(dt);
            Assert.That(stats.TryWriteTo(results), Is.True);
            Assert.That(results["sampled_frame_count"], Is.EqualTo(100));
            Assert.That(results["frame_time_p95_ms"], Is.EqualTo(16));
            Assert.That(results["frame_time_p99_ms"], Is.EqualTo(200));
            Assert.That(results["fps_1pct_low"], Is.EqualTo(5f));
            Assert.That(results["long_frame_50ms_count"], Is.EqualTo(4));
            Assert.That(results["hitch_count_100ms"], Is.EqualTo(2));
            Assert.That(results["frame_time_over_200ms_count"], Is.EqualTo(1));
            stats.Record(0.016f);
            var next = new Dictionary<string, object>();
            Assert.That(stats.TryWriteTo(next), Is.True);
            Assert.That(next["sampled_frame_count"], Is.EqualTo(101));
            Assert.That(results["sampled_frame_count"], Is.EqualTo(100));
            stats.Reset();
            Assert.That(stats.TryWriteTo(new Dictionary<string, object>()), Is.False);
        }
    }
}
