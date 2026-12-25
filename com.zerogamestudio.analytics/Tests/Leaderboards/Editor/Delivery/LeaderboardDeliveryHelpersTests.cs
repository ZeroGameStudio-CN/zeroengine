using System;
using System.Threading;
using NUnit.Framework;
using ZeroEngine.Leaderboards.Delivery;

namespace ZeroEngine.Leaderboards.Tests.Delivery
{
    public sealed class LeaderboardDeliveryHelpersTests
    {
        [Test]
        public void BatchScheduler_CoalescesNormalEventsAndFlushesOnThresholdWindowOrTerminal()
        {
            var scheduler = new LeaderboardDeliveryBatchScheduler(enabled: true, targetBatchEvents: 4, maxBatchBytes: 16128, maxWaitSeconds: 8.0);

            var d1 = scheduler.Evaluate(1, 3300, earliestPendingRealtime: 100.0, nowRealtime: 102.0,
                hasPendingStart: false, hasFrozenInflight: false, hasUrgentTerminal: false);
            Assert.That(d1.ShouldDispatchNow, Is.False);
            Assert.That(d1.WaitDuration.TotalSeconds, Is.EqualTo(6.0).Within(0.001));

            // Event threshold triggers immediately.
            var d2 = scheduler.Evaluate(4, 13200, earliestPendingRealtime: 100.0, nowRealtime: 102.5,
                hasPendingStart: false, hasFrozenInflight: false, hasUrgentTerminal: false);
            Assert.That(d2.ShouldDispatchNow, Is.True);
            Assert.That(d2.Reason, Is.EqualTo("event_threshold"));

            // Window expiry triggers immediately without resetting earliest deadline.
            var d3 = scheduler.Evaluate(2, 6600, earliestPendingRealtime: 100.0, nowRealtime: 108.0,
                hasPendingStart: false, hasFrozenInflight: false, hasUrgentTerminal: false);
            Assert.That(d3.ShouldDispatchNow, Is.True);
            Assert.That(d3.Reason, Is.EqualTo("window_elapsed"));

            // Terminal / frozen inflight / start always bypass coalescing.
            Assert.That(scheduler.Evaluate(1, 500, 100.0, 100.1, false, false, hasUrgentTerminal: true).ShouldDispatchNow, Is.True);
            Assert.That(scheduler.Evaluate(1, 500, 100.0, 100.1, false, hasFrozenInflight: true, false).ShouldDispatchNow, Is.True);
            Assert.That(scheduler.Evaluate(1, 500, 100.0, 100.1, hasPendingStart: true, false, false).ShouldDispatchNow, Is.True);

            // Rollback switch disables coalescing immediately.
            scheduler.Enabled = false;
            Assert.That(scheduler.Evaluate(1, 500, 100.0, 100.1, false, false, false).Reason, Is.EqualTo("batching_disabled"));
        }

        [Test]
        public void RetryPolicy_DistinguishesInternalTimeoutFromOuterCancellationAndBacksOffPolls()
        {
            using var outer = new CancellationTokenSource();
            using var internalDeadline = new CancellationTokenSource();
            internalDeadline.Cancel();
            var internalEx = new OperationCanceledException(internalDeadline.Token);

            Assert.That(LeaderboardRetryPolicy.IsRecoverableInternalTimeout(internalEx, outer.Token), Is.True);
            outer.Cancel();
            Assert.That(LeaderboardRetryPolicy.IsRecoverableInternalTimeout(internalEx, outer.Token), Is.False);

            Assert.That(LeaderboardRetryPolicy.ComputeStatusPollDelay(0).TotalSeconds, Is.EqualTo(1.0));
            Assert.That(LeaderboardRetryPolicy.ComputeStatusPollDelay(1).TotalSeconds, Is.EqualTo(2.0));
            Assert.That(LeaderboardRetryPolicy.ComputeStatusPollDelay(2).TotalSeconds, Is.EqualTo(4.0));
            Assert.That(LeaderboardRetryPolicy.ComputeStatusPollDelay(3).TotalSeconds, Is.EqualTo(8.0));
            Assert.That(LeaderboardRetryPolicy.ComputeStatusPollDelay(10).TotalSeconds, Is.EqualTo(15.0));

            Assert.That(LeaderboardRetryPolicy.ComputeAuthTicketRetryDelay(0.0).TotalSeconds, Is.EqualTo(10.0));
            Assert.That(LeaderboardRetryPolicy.ComputeAuthTicketRetryDelay(1.0).TotalSeconds, Is.EqualTo(30.0));

            var hinted = LeaderboardRetryPolicy.ComputeFailureDelay(0, 0.0, TimeSpan.FromSeconds(45));
            Assert.That(hinted.TotalSeconds, Is.EqualTo(45.0));
        }

        [Test]
        public void CatalogEvidencePolicy_HonorsRemoteDisableLegacyFallbackAndClearOnlySampling()
        {
            Assert.That(LeaderboardCatalogEvidencePolicy.ResolveForRun(true, null), Is.True);
            Assert.That(LeaderboardCatalogEvidencePolicy.ResolveForRun(true, false), Is.False);
            Assert.That(LeaderboardCatalogEvidencePolicy.ResolveForRun(false, true), Is.False);

            Assert.That(LeaderboardCatalogEvidencePolicy.ShouldCaptureEvent(true, true, 0, "enter", LeaderboardEvidenceSamplingMode.AllProgress), Is.True);
            Assert.That(LeaderboardCatalogEvidencePolicy.ShouldCaptureEvent(true, true, 0, "enter", LeaderboardEvidenceSamplingMode.ClearOnly), Is.False);
            Assert.That(LeaderboardCatalogEvidencePolicy.ShouldCaptureEvent(true, true, 0, "clear", LeaderboardEvidenceSamplingMode.ClearOnly), Is.True);
            Assert.That(LeaderboardCatalogEvidencePolicy.ShouldCaptureEvent(true, true, 64, "clear", LeaderboardEvidenceSamplingMode.AllProgress), Is.False);
        }

        [Test]
        public void PageWindow_Slices1000EntriesCleanlyAndFindsSelfPage()
        {
            var first = LeaderboardPageWindow.Compute(1000, 0, 50);
            Assert.That(first.PageCount, Is.EqualTo(20));
            Assert.That(first.StartIndex, Is.EqualTo(0));
            Assert.That(first.Count, Is.EqualTo(50));
            Assert.That(first.HasPrevious, Is.False);
            Assert.That(first.HasNext, Is.True);

            var clamped = LeaderboardPageWindow.Compute(1000, 99, 50);
            Assert.That(clamped.PageIndex, Is.EqualTo(19));
            Assert.That(clamped.StartIndex, Is.EqualTo(950));
            Assert.That(clamped.Count, Is.EqualTo(50));
            Assert.That(clamped.HasNext, Is.False);

            var empty = LeaderboardPageWindow.Compute(0, 0, 50);
            Assert.That(empty.PageCount, Is.EqualTo(1));
            Assert.That(empty.Count, Is.EqualTo(0));

            Assert.That(LeaderboardPageWindow.FindPageIndex(new[] { 10, 20, 30, 40, 50, 60 }, x => x == 60, 2), Is.EqualTo(2));
        }
    }
}
