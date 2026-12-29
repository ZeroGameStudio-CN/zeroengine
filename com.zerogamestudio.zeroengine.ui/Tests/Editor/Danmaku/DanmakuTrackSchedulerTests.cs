using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.UI.Danmaku;

namespace ZeroEngine.UI.Tests.Editor.Danmaku
{
    public sealed class DanmakuTrackSchedulerTests
    {
        private static DanmakuSettings CreateBaseSettings()
        {
            return new DanmakuSettings
            {
                MaxScrollTracks = 4,
                MaxTopFixedTracks = 2,
                MaxBottomFixedTracks = 2,
                TrackHeight = 40f,
                TopPadding = 10f,
                BottomPadding = 10f,
                HorizontalSpawnMargin = 20f,
                BaseScrollDurationSeconds = 8f,
                MinDurationMultiplier = 0.6f,
                MaxDurationMultiplier = 1.8f,
                WidthForMaxDuration = 600f,
                FixedDurationSeconds = 4f,
                MinHorizontalGap = 50f,
                PlaybackSpeed = 1f,
                OverflowPolicy = DanmakuOverflowPolicy.QueueThenDropOldest,
                MaxPendingQueue = 4,
                MaxPendingWaitSeconds = 2f,
                MaxActiveItems = 64
            };
        }

        [Test]
        public void WidthAdaptiveDuration_ShortIsFasterAndLongIsSlower()
        {
            var scheduler = new DanmakuTrackScheduler(CreateBaseSettings());
            scheduler.UpdateViewport(1000f, 400f);

            float shortDur = scheduler.ComputeScrollDuration(60f);
            float longDur = scheduler.ComputeScrollDuration(600f);
            float shortSpeed = scheduler.ComputeScrollSpeed(60f, shortDur);
            float longSpeed = scheduler.ComputeScrollSpeed(600f, longDur);

            Assert.That(shortDur, Is.LessThan(longDur));
            Assert.That(shortSpeed, Is.GreaterThan(longSpeed));
            Assert.That(scheduler.ComputeScrollDuration(100f, durationOverrideSeconds: 3.5f), Is.EqualTo(3.5f).Within(0.001f));
        }

        [Test]
        public void AntiCatchup_LongSlowFollowedByShortFast_RoutesToNextTrackAtExactMinGapBoundary()
        {
            var settings = CreateBaseSettings();
            settings.MaxScrollTracks = 2;
            settings.MinHorizontalGap = 50f;
            var scheduler = new DanmakuTrackScheduler(settings);
            scheduler.UpdateViewport(1000f, 400f);

            // Spawn long slow item on track 0.
            var longMsg = new DanmakuMessage("Long slow message", Color.white);
            Assert.That(scheduler.TrySubmit(in longMsg, 600f, out DanmakuPlacement slow, out _), Is.True);
            Assert.That(slow.TrackIndex, Is.EqualTo(0));

            // Compute exact closing distance for a fast short item (width 60).
            float fastDur = scheduler.ComputeScrollDuration(60f);
            float fastSpeed = scheduler.ComputeScrollSpeed(60f, fastDur);
            Assert.That(fastSpeed, Is.GreaterThan(slow.Speed));

            // Advance so initial gap exceeds MinHorizontalGap (50), yet closing distance still violates anti-catchup.
            // Required time for tail clearance + 100px gap (still far below closingDistance):
            float advanceJustPastGap = (600f + 100f) / slow.Speed;
            var completed = new List<int>();
            var spawned = new List<DanmakuPlacement>();
            scheduler.Step(advanceJustPastGap, completed, spawned);

            var fastMsg1 = new DanmakuMessage("Fast 1", Color.cyan);
            Assert.That(scheduler.TrySubmit(in fastMsg1, 60f, out DanmakuPlacement fast1, out _), Is.True);
            Assert.That(fast1.TrackIndex, Is.EqualTo(1),
                "Fast item must NOT enter track 0 while (gap - closingDistance) < MinHorizontalGap.");

            // Compute exact remaining time where track 0 becomes safe:
            // At t from spawn: gap = v_slow * t - w_slow, remTime = (T_slow - t),
            // safe iff (v_slow * t - w_slow) - (v_fast - v_slow) * (T_slow - t) >= minGap
            // => v_fast * t >= minGap + w_slow + (v_fast - v_slow) * T_slow.
            float exactSafeElapsed = (settings.MinHorizontalGap + slow.MeasuredWidth + (fastSpeed - slow.Speed) * slow.DurationSeconds) / fastSpeed;
            float dtToJustBefore = (exactSafeElapsed - 0.02f) - advanceJustPastGap;
            Assert.That(dtToJustBefore, Is.GreaterThan(0f));

            // Clear track 1 by filling track 1 only temporarily? Instead test with a fresh 1-track scheduler at exact boundary!
            var singleSettings = CreateBaseSettings();
            singleSettings.MaxScrollTracks = 1;
            singleSettings.MinHorizontalGap = 50f;
            var boundary = new DanmakuTrackScheduler(singleSettings);
            boundary.UpdateViewport(1000f, 400f);

            Assert.That(boundary.TrySubmit(in longMsg, 600f, out DanmakuPlacement s0, out _), Is.True);
            boundary.Step(exactSafeElapsed - 0.02f, completed, spawned);

            // Just BEFORE boundary -> must NOT be admitted immediately (queued).
            Assert.That(boundary.TrySubmit(in fastMsg1, 60f, out _, out bool queuedBefore), Is.False);
            Assert.That(queuedBefore, Is.True);

            // Step 0.04s across exact safe boundary -> queued fast item drains immediately onto track 0!
            spawned.Clear();
            boundary.Step(0.04f, completed, spawned);
            Assert.That(spawned.Count, Is.EqualTo(1));
            Assert.That(spawned[0].TrackIndex, Is.EqualTo(0));
            Assert.That(boundary.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void InvalidInputs_ZeroNegativeNaNWidthOrEmptyText_AreRejectedSafely()
        {
            var scheduler = new DanmakuTrackScheduler(CreateBaseSettings());
            scheduler.UpdateViewport(1000f, 400f);

            var msg = new DanmakuMessage("Hello");
            var empty = new DanmakuMessage(string.Empty);

            Assert.That(scheduler.TrySubmit(in empty, 100f, out _, out bool q0), Is.False);
            Assert.That(q0, Is.False);
            Assert.That(scheduler.TrySubmit(in msg, 0f, out _, out bool q1), Is.False);
            Assert.That(q1, Is.False);
            Assert.That(scheduler.TrySubmit(in msg, -50f, out _, out bool q2), Is.False);
            Assert.That(q2, Is.False);
            Assert.That(scheduler.TrySubmit(in msg, float.NaN, out _, out bool q3), Is.False);
            Assert.That(q3, Is.False);
            Assert.That(scheduler.TrySubmit(in msg, float.PositiveInfinity, out _, out bool q4), Is.False);
            Assert.That(q4, Is.False);

            Assert.That(scheduler.RejectedCount, Is.EqualTo(5));
            Assert.That(scheduler.ActiveCount, Is.EqualTo(0));
            Assert.That(scheduler.PendingCount, Is.EqualTo(0));

            // Negative / NaN playback speed clamps cleanly to 0 (paused).
            scheduler.SetPlaybackSpeed(-2f);
            Assert.That(scheduler.Settings.PlaybackSpeed, Is.EqualTo(0f));
            scheduler.SetPlaybackSpeed(float.NaN);
            Assert.That(scheduler.Settings.PlaybackSpeed, Is.EqualTo(0f));
        }

        [Test]
        public void TopFixedBottomFixedAndScroll_AreStrictlyIsolated()
        {
            var settings = CreateBaseSettings();
            settings.MaxScrollTracks = 1;
            settings.MaxTopFixedTracks = 1;
            settings.MaxBottomFixedTracks = 1;
            var scheduler = new DanmakuTrackScheduler(settings);
            scheduler.UpdateViewport(1000f, 400f);

            var scrollMsg = new DanmakuMessage("Scroll", Color.white, DanmakuTrackMode.ScrollRightToLeft);
            var topMsg = new DanmakuMessage("Top", Color.yellow, DanmakuTrackMode.TopFixed);
            var bottomMsg = new DanmakuMessage("Bottom", Color.green, DanmakuTrackMode.BottomFixed);

            Assert.That(scheduler.TrySubmit(in scrollMsg, 200f, out DanmakuPlacement pScroll, out _), Is.True);
            Assert.That(scheduler.TrySubmit(in topMsg, 200f, out DanmakuPlacement pTop, out _), Is.True);
            Assert.That(scheduler.TrySubmit(in bottomMsg, 200f, out DanmakuPlacement pBottom, out _), Is.True);

            Assert.That(pScroll.TrackMode, Is.EqualTo(DanmakuTrackMode.ScrollRightToLeft));
            Assert.That(pTop.TrackMode, Is.EqualTo(DanmakuTrackMode.TopFixed));
            Assert.That(pBottom.TrackMode, Is.EqualTo(DanmakuTrackMode.BottomFixed));
            Assert.That(pTop.Y, Is.GreaterThan(pScroll.Y));
            Assert.That(pScroll.Y, Is.GreaterThan(pBottom.Y));
            Assert.That(Mathf.Abs(pTop.Y - pScroll.Y), Is.GreaterThanOrEqualTo(settings.TrackHeight - 0.001f),
                "TopFixed and Scroll bands must be vertically disjoint.");
            Assert.That(Mathf.Abs(pScroll.Y - pBottom.Y), Is.GreaterThanOrEqualTo(settings.TrackHeight - 0.001f),
                "Scroll and BottomFixed bands must be vertically disjoint.");
            Assert.That(Mathf.Abs(pTop.Y - pBottom.Y), Is.GreaterThanOrEqualTo(settings.TrackHeight * 2f - 0.001f),
                "TopFixed and BottomFixed bands must be vertically disjoint.");
            Assert.That(pTop.Speed, Is.EqualTo(0f));
            Assert.That(pBottom.Speed, Is.EqualTo(0f));

            // Second TopFixed must queue without affecting BottomFixed or Scroll.
            Assert.That(scheduler.TrySubmit(in topMsg, 200f, out _, out bool queuedTop), Is.False);
            Assert.That(queuedTop, Is.True);
            Assert.That(scheduler.ActiveCount, Is.EqualTo(3));
        }

        [Test]
        public void TightViewport_PartitionsDisjointVerticalBandsAndReservesScrollRow()
        {
            var settings = CreateBaseSettings();
            settings.MaxScrollTracks = 4;
            settings.MaxTopFixedTracks = 2;
            settings.MaxBottomFixedTracks = 2;
            settings.TrackHeight = 40f;
            settings.TopPadding = 0f;
            settings.BottomPadding = 0f;
            var scheduler = new DanmakuTrackScheduler(settings);

            // 1-row viewport: Scroll reserves the sole row (Top=0, Bottom=0, Scroll=1).
            scheduler.UpdateViewport(1000f, 40f);
            Assert.That(scheduler.ActiveScrollTrackCount, Is.EqualTo(1));
            Assert.That(scheduler.ActiveTopFixedTrackCount, Is.EqualTo(0));
            Assert.That(scheduler.ActiveBottomFixedTrackCount, Is.EqualTo(0));

            // 2-row viewport: Top=1, Bottom=0, Scroll=1 (total 2 <= 2, disjoint Y).
            scheduler.UpdateViewport(1000f, 80f);
            Assert.That(scheduler.ActiveTopFixedTrackCount + scheduler.ActiveScrollTrackCount + scheduler.ActiveBottomFixedTrackCount, Is.EqualTo(2));
            Assert.That(scheduler.ActiveScrollTrackCount, Is.GreaterThanOrEqualTo(1));

            var topMsg = new DanmakuMessage("Top", Color.yellow, DanmakuTrackMode.TopFixed);
            var scrollMsg = new DanmakuMessage("Scroll", Color.white, DanmakuTrackMode.ScrollRightToLeft);
            Assert.That(scheduler.TrySubmit(in topMsg, 120f, out DanmakuPlacement t0, out _), Is.True);
            Assert.That(scheduler.TrySubmit(in scrollMsg, 120f, out DanmakuPlacement s0, out _), Is.True);
            Assert.That(Mathf.Abs(t0.Y - s0.Y), Is.GreaterThanOrEqualTo(settings.TrackHeight - 0.001f));

            // 3-row viewport: Top=2? No, with MaxTop=1, MaxBottom=1: all 3 modes get 1 disjoint row each.
            scheduler.ClearAll();
            settings.MaxTopFixedTracks = 1;
            settings.MaxBottomFixedTracks = 1;
            scheduler.ApplySettings(settings);
            scheduler.UpdateViewport(1000f, 120f);
            Assert.That(scheduler.ActiveTopFixedTrackCount, Is.EqualTo(1));
            Assert.That(scheduler.ActiveScrollTrackCount, Is.EqualTo(1));
            Assert.That(scheduler.ActiveBottomFixedTrackCount, Is.EqualTo(1));

            var bottomMsg = new DanmakuMessage("Bottom", Color.green, DanmakuTrackMode.BottomFixed);
            Assert.That(scheduler.TrySubmit(in topMsg, 100f, out DanmakuPlacement pT, out _), Is.True);
            Assert.That(scheduler.TrySubmit(in scrollMsg, 100f, out DanmakuPlacement pS, out _), Is.True);
            Assert.That(scheduler.TrySubmit(in bottomMsg, 100f, out DanmakuPlacement pB, out _), Is.True);
            Assert.That(pT.Y - pS.Y, Is.GreaterThanOrEqualTo(settings.TrackHeight - 0.001f));
            Assert.That(pS.Y - pB.Y, Is.GreaterThanOrEqualTo(settings.TrackHeight - 0.001f));
        }

        [Test]
        public void ViewportWidthGrowth_ExtendsActiveScrollEndXAndDurationProportionally()
        {
            var settings = CreateBaseSettings();
            settings.MaxTopFixedTracks = 0;
            settings.MaxBottomFixedTracks = 0;
            var scheduler = new DanmakuTrackScheduler(settings);
            scheduler.UpdateViewport(800f, 400f);

            var msg = new DanmakuMessage("WideResize");
            Assert.That(scheduler.TrySubmit(in msg, 120f, out DanmakuPlacement initial, out _), Is.True);
            float originalDuration = initial.DurationSeconds;

            // Widen viewport from 800 -> 1600 (left edge shifts left by 400px).
            scheduler.UpdateViewport(1600f, 400f);

            // Step through the original duration -> item must STILL be active because EndX & Duration extended.
            var completed = new List<int>();
            var spawned = new List<DanmakuPlacement>();
            scheduler.Step(originalDuration, completed, spawned);
            Assert.That(scheduler.ActiveCount, Is.EqualTo(1),
                "Active item must not vanish mid-screen when viewport widens.");
            Assert.That(scheduler.GetActiveStateAt(0).DurationSeconds, Is.GreaterThan(originalDuration));

            // Stepping the remaining extended travel time completes it cleanly.
            float extraTime = (400f / initial.Speed) + 0.1f;
            scheduler.Step(extraTime, completed, spawned);
            Assert.That(scheduler.ActiveCount, Is.EqualTo(0));
            Assert.That(completed, Does.Contain(initial.ItemId));
        }

        [Test]
        public void SafeAreaAndViewportShrink_RetiresOverflowTracksImmediately()
        {
            var settings = CreateBaseSettings();
            settings.MaxScrollTracks = 6;
            settings.MaxTopFixedTracks = 0;
            settings.MaxBottomFixedTracks = 0;
            settings.TrackHeight = 40f;
            settings.TopPadding = 0f;
            settings.BottomPadding = 0f;

            var scheduler = new DanmakuTrackScheduler(settings);
            scheduler.UpdateViewport(1000f, 240f); // 6 fittable tracks
            Assert.That(scheduler.ActiveScrollTrackCount, Is.EqualTo(6));

            var ids = new List<int>();
            for (int i = 0; i < 6; i++)
            {
                var msg = new DanmakuMessage("Line " + i);
                Assert.That(scheduler.TrySubmit(in msg, 150f, out DanmakuPlacement p, out _), Is.True);
                Assert.That(p.TrackIndex, Is.EqualTo(i));
                ids.Add(p.ItemId);
            }

            // Apply SafeArea insets reducing usable height from 240 -> 80 (only 2 tracks fit: indices 0 and 1).
            var retired = new List<int>();
            scheduler.UpdateViewport(1000f, 240f, insetTop: 80f, insetBottom: 80f, retiredItemIds: retired);

            Assert.That(scheduler.ActiveScrollTrackCount, Is.EqualTo(2));
            Assert.That(scheduler.ActiveCount, Is.EqualTo(2));
            Assert.That(retired.Count, Is.EqualTo(4));
            Assert.That(retired, Does.Contain(ids[2]));
            Assert.That(retired, Does.Contain(ids[3]));
            Assert.That(retired, Does.Contain(ids[4]));
            Assert.That(retired, Does.Contain(ids[5]));
        }

        [Test]
        public void ZeroTracksAndPausedPlayback_BoundPendingQueueAndExpireByMaxWaitSeconds()
        {
            var settings = CreateBaseSettings();
            settings.MaxPendingQueue = 3;
            settings.MaxPendingWaitSeconds = 1.5f;
            var scheduler = new DanmakuTrackScheduler(settings);

            // Collapse viewport to 0 tracks.
            scheduler.UpdateViewport(1000f, 0f);
            Assert.That(scheduler.ActiveScrollTrackCount, Is.EqualTo(0));

            for (int i = 0; i < 5; i++)
            {
                var msg = new DanmakuMessage("ZeroTrack " + i);
                Assert.That(scheduler.TrySubmit(in msg, 100f, out _, out bool queued), Is.False);
                Assert.That(queued, Is.True);
            }

            Assert.That(scheduler.PendingCount, Is.EqualTo(3), "Pending queue must stay bounded to MaxPendingQueue.");
            Assert.That(scheduler.DroppedCount, Is.EqualTo(2));

            // Advance wall clock beyond MaxPendingWaitSeconds while still at 0 tracks -> all expire cleanly.
            var completed = new List<int>();
            var spawned = new List<DanmakuPlacement>();
            scheduler.Step(2.0f, completed, spawned);
            Assert.That(scheduler.PendingCount, Is.EqualTo(0));
            Assert.That(scheduler.ExpiredPendingCount, Is.EqualTo(3));

            // Restore viewport, pause playback (speed == 0), enqueue and verify motion freezes while queue still expires.
            scheduler.UpdateViewport(1000f, 400f);
            var activeMsg = new DanmakuMessage("ActiveBeforePause");
            Assert.That(scheduler.TrySubmit(in activeMsg, 100f, out DanmakuPlacement active, out _), Is.True);
            float xBeforePause = active.CurrentX;

            scheduler.SetPlaybackSpeed(0f);
            var pausedMsg = new DanmakuMessage("QueuedWhilePaused");
            Assert.That(scheduler.TrySubmit(in pausedMsg, 100f, out _, out bool queuedPaused), Is.False);
            Assert.That(queuedPaused, Is.True);

            scheduler.Step(2.0f, completed, spawned);
            Assert.That(scheduler.ActiveCount, Is.EqualTo(1));
            Assert.That(scheduler.GetActiveStateAt(0).CurrentX, Is.EqualTo(xBeforePause).Within(0.0001f),
                "Active item must not move while PlaybackSpeed == 0.");
            Assert.That(scheduler.PendingCount, Is.EqualTo(0),
                "Queued item must expire after MaxPendingWaitSeconds even while paused.");
        }

        [Test]
        public void FallbackOldestTrackPolicy_DisplacesOldestFixedItemAndReportsDisplacedId()
        {
            var settings = CreateBaseSettings();
            settings.MaxTopFixedTracks = 1;
            settings.OverflowPolicy = DanmakuOverflowPolicy.FallbackOldestTrack;
            var scheduler = new DanmakuTrackScheduler(settings);
            scheduler.UpdateViewport(1000f, 400f);

            var first = new DanmakuMessage("First", Color.white, DanmakuTrackMode.TopFixed);
            var second = new DanmakuMessage("Second", Color.red, DanmakuTrackMode.TopFixed);

            Assert.That(scheduler.TrySubmit(in first, 120f, out DanmakuPlacement p1, out _, out int d1), Is.True);
            Assert.That(d1, Is.EqualTo(0));

            Assert.That(scheduler.TrySubmit(in second, 120f, out DanmakuPlacement p2, out _, out int d2), Is.True);
            Assert.That(d2, Is.EqualTo(p1.ItemId));
            Assert.That(p2.TrackIndex, Is.EqualTo(0));
            Assert.That(scheduler.ActiveCount, Is.EqualTo(1));
        }
    }
}
