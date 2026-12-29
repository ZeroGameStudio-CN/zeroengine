using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presence;

namespace ZeroEngine.Multiplayer.Tests.Presence
{
    public sealed class SeatFocusAndDiagnosticsTests
    {
        private static readonly SessionId TestSession = new SessionId("sess-focus-01");

        [Test]
        public void SeatFocusRegistry_MultiWatcherCountsAndBidirectionalCleanupOnObserverTargetAndSeatReuse()
        {
            PresenceDiagnostics diagnostics = new PresenceDiagnostics();
            SeatFocusRegistry registry = new SeatFocusRegistry(allowSelfFocus: false, diagnostics: diagnostics);
            registry.BeginSession(TestSession, 1u);

            registry.OnSeatBound(0, 10ul);
            registry.OnSeatBound(1, 11ul);
            registry.OnSeatBound(2, 12ul);
            registry.OnSeatBound(3, 13ul);

            // Self-focus and stale occupancy rejected.
            Assert.That(registry.TrySetFocus(0, 10ul, 0, 10ul, out _), Is.False);
            Assert.That(registry.TrySetFocus(0, 999ul, 2, 12ul, out _), Is.False);
            Assert.That(registry.TrySetFocus(0, 10ul, 2, 999ul, out _), Is.False);

            // Seat 0 and Seat 1 both watch Seat 2 -> WatcherCount == 2 (not single bool!).
            Assert.That(registry.TrySetFocus(0, 10ul, 2, 12ul, out SeatFocusLink link02), Is.True);
            Assert.That(registry.TrySetFocus(1, 11ul, 2, 12ul, out SeatFocusLink link12), Is.True);
            Assert.That(registry.GetWatcherCount(2), Is.EqualTo(2));
            Assert.That(registry.HasWatchers(2), Is.True);
            Assert.That(registry.IsWatching(0, 2), Is.True);
            Assert.That(registry.GetTargetSeatOf(0), Is.EqualTo(2));
            Assert.That(registry.GetWatchersOf(2), Is.EqualTo(new[] { link02, link12 }));

            // When observer 0 leaves/revoked, Seat 2 STILL has WatcherCount == 1 (observer 1).
            IReadOnlyList<SeatFocusLink> removedOnObsLeave = registry.OnSeatRevoked(0, 10ul);
            Assert.That(removedOnObsLeave.Count, Is.EqualTo(1));
            Assert.That(registry.GetWatcherCount(2), Is.EqualTo(1));
            Assert.That(registry.HasWatchers(2), Is.True);
            Assert.That(registry.GetTargetSeatOf(0), Is.EqualTo(-1));

            // Seat 3 also watches Seat 2, and Seat 2 watches Seat 3.
            Assert.That(registry.TrySetFocus(3, 13ul, 2, 12ul, out _), Is.True);
            Assert.That(registry.TrySetFocus(2, 12ul, 3, 13ul, out _), Is.True);
            Assert.That(registry.GetWatcherCount(2), Is.EqualTo(2)); // seats 1 & 3
            Assert.That(registry.GetWatcherCount(3), Is.EqualTo(1)); // seat 2

            // TARGET Seat 2 leaves/grace-expires -> BIDIRECTIONAL cleanup removes BOTH its outgoing link (2->3)
            // AND every incoming link pointing to Seat 2 (1->2, 3->2)!
            IReadOnlyList<SeatFocusLink> removedOnTargetLeave = registry.OnSeatRevoked(2, 12ul);
            Assert.That(removedOnTargetLeave.Count, Is.EqualTo(3));
            Assert.That(registry.GetTargetSeatOf(1), Is.EqualTo(-1));
            Assert.That(registry.GetTargetSeatOf(3), Is.EqualTo(-1));
            Assert.That(registry.GetTargetSeatOf(2), Is.EqualTo(-1));
            Assert.That(registry.GetWatcherCount(2), Is.EqualTo(0));
            Assert.That(registry.GetWatcherCount(3), Is.EqualTo(0));
            Assert.That(registry.ActiveLinkCount, Is.EqualTo(0));

            // Seat reuse (OnSeatBound on already-bound seat with higher OccGen) purges old occupancy links.
            Assert.That(registry.TrySetFocus(1, 11ul, 3, 13ul, out _), Is.True);
            Assert.That(registry.GetWatcherCount(3, 13ul), Is.EqualTo(1));

            IReadOnlyList<SeatFocusLink> removedOnReuse = registry.OnSeatBound(3, 14ul);
            Assert.That(removedOnReuse.Count, Is.EqualTo(1));
            Assert.That(registry.GetTargetSeatOf(1), Is.EqualTo(-1));
            Assert.That(registry.GetWatcherCount(3, 14ul), Is.EqualTo(0));
            Assert.That(diagnostics.CaptureSnapshot().ActiveFocusLinks, Is.EqualTo(0));
        }

        [Test]
        public void SeatFocusRegistry_VisibilityFilterAndLateJoinBaselineRoundTrip()
        {
            // Team visibility filter: seats 0 & 1 are Team A (even/odd check: < 2), seats 2 & 3 are Team B (>= 2).
            SeatFocusRegistry server = new SeatFocusRegistry(
                allowSelfFocus: false,
                visibilityFilter: (recipientSeat, link) =>
                {
                    bool recipientTeamA = recipientSeat < 2;
                    bool observerTeamA = link.ObserverSeatIndex < 2;
                    return recipientTeamA == observerTeamA;
                });

            server.BeginSession(TestSession, 5u);
            server.OnSeatBound(0, 1ul);
            server.OnSeatBound(1, 2ul);
            server.OnSeatBound(2, 3ul);
            server.OnSeatBound(3, 4ul);

            Assert.That(server.TrySetFocus(0, 1ul, 1, 2ul, out SeatFocusLink teamALink), Is.True);
            Assert.That(server.TrySetFocus(2, 3ul, 3, 4ul, out SeatFocusLink teamBLink), Is.True);

            Assert.That(server.GetVisibleRecipients(in teamALink), Is.EquivalentTo(new[] { 0, 1 }));
            Assert.That(server.GetVisibleRecipients(in teamBLink), Is.EquivalentTo(new[] { 2, 3 }));

            // Late-join baseline filtered for Team A recipient (seat 1) includes only Team A link.
            SeatFocusBaselineSnapshot teamABaseline = server.BuildBaselineSnapshot(recipientSeatIndex: 1);
            Assert.That(teamABaseline.Links.Count, Is.EqualTo(1));
            Assert.That(teamABaseline.Links[0], Is.EqualTo(teamALink));

            SeatFocusRegistry clientMirror = new SeatFocusRegistry();
            Assert.That(clientMirror.ApplyBaselineSnapshot(in teamABaseline), Is.True);
            Assert.That(clientMirror.GetTargetSeatOf(0), Is.EqualTo(1));
            Assert.That(clientMirror.GetWatcherCount(1), Is.EqualTo(1));
            Assert.That(clientMirror.GetTargetSeatOf(2), Is.EqualTo(-1));

            // Stale baseline (older StateEpoch or older/equal Revision) MUST NOT wipe live links!
            SeatFocusBaselineSnapshot olderEpochBaseline = new SeatFocusBaselineSnapshot(
                TestSession, stateEpoch: 4u, revision: 99u, links: Array.Empty<SeatFocusLink>());
            Assert.That(clientMirror.ApplyBaselineSnapshot(in olderEpochBaseline), Is.False);
            Assert.That(clientMirror.GetTargetSeatOf(0), Is.EqualTo(1));

            SeatFocusBaselineSnapshot olderRevBaseline = new SeatFocusBaselineSnapshot(
                TestSession, stateEpoch: 5u, revision: teamABaseline.Revision - 1u, links: Array.Empty<SeatFocusLink>());
            Assert.That(clientMirror.ApplyBaselineSnapshot(in olderRevBaseline), Is.False);
            Assert.That(clientMirror.ApplyBaselineSnapshot(in teamABaseline), Is.False, "Equal revision must not clobber live state.");
            Assert.That(clientMirror.GetTargetSeatOf(0), Is.EqualTo(1));

            // Server revoking seat 1 bumps Revision so the newer empty baseline IS accepted by clientMirror.
            uint revBeforeRevoke = server.Revision;
            Assert.That(server.OnSeatRevoked(1, 2ul).Count, Is.EqualTo(1));
            Assert.That(server.Revision, Is.Not.EqualTo(revBeforeRevoke));

            SeatFocusBaselineSnapshot newerBaseline = server.BuildBaselineSnapshot(recipientSeatIndex: 0);
            Assert.That(clientMirror.ApplyBaselineSnapshot(in newerBaseline), Is.True);
            Assert.That(clientMirror.ActiveLinkCount, Is.EqualTo(0));
        }

        [Test]
        public void PresenceDiagnostics_RedactedMetricsAvoidRestrictedFieldNamesAndResetCleanly()
        {
            PresenceDiagnostics diagnostics = new PresenceDiagnostics();
            diagnostics.RecordPointerPoseAccepted();
            diagnostics.RecordPointerRateLimitDrop();
            diagnostics.RecordPointerStaleSequenceDrop();
            diagnostics.RecordPointerInvalidPayloadDrop();
            diagnostics.RecordPointerPumpBatch(posesSent: 4, bytesSent: 128);
            diagnostics.SetActivePointerSeats(4);
            diagnostics.RecordChatMessageAccepted();
            diagnostics.RecordChatModerationTimeout();
            diagnostics.RecordFocusUpdateAccepted();
            diagnostics.SetActiveFocusLinks(2);

            PresenceDiagnosticsSnapshot snap = diagnostics.CaptureSnapshot();
            IReadOnlyList<KeyValuePair<string, long>> metrics = snap.ToRedactedMetrics();
            Assert.That(metrics.Count, Is.GreaterThanOrEqualTo(20));

            for (int i = 0; i < metrics.Count; i++)
            {
                string key = metrics[i].Key;
                Assert.That(key.EndsWith("id", StringComparison.OrdinalIgnoreCase), Is.False, $"Metric '{key}' must not trigger SessionSupportField identifier guard.");
                Assert.That(key.IndexOf("password", StringComparison.OrdinalIgnoreCase), Is.LessThan(0));
                Assert.That(key.IndexOf("token", StringComparison.OrdinalIgnoreCase), Is.LessThan(0));
                Assert.That(key.IndexOf("ticket", StringComparison.OrdinalIgnoreCase), Is.LessThan(0));
                Assert.That(key.IndexOf("secret", StringComparison.OrdinalIgnoreCase), Is.LessThan(0));
                Assert.That(key.IndexOf("credential", StringComparison.OrdinalIgnoreCase), Is.LessThan(0));
                Assert.That(metrics[i].Value, Is.GreaterThanOrEqualTo(0L));
            }

            diagnostics.Reset();
            PresenceDiagnosticsSnapshot resetSnap = diagnostics.CaptureSnapshot();
            Assert.That(resetSnap.PointerPosesAccepted, Is.EqualTo(0L));
            Assert.That(resetSnap.PointerPumpBytesSent, Is.EqualTo(0L));
            Assert.That(resetSnap.ChatModerationTimeouts, Is.EqualTo(0L));
            Assert.That(resetSnap.ActivePointerSeats, Is.EqualTo(0));
            Assert.That(resetSnap.ActiveFocusLinks, Is.EqualTo(0));
        }
    }
}
