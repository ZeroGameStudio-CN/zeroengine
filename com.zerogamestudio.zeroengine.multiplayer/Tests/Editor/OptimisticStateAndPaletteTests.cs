using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presentation;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class OptimisticStateAndPaletteTests
    {
        [Test]
        public void SeatVisualPalette_Provides32UniqueColorsAndNonColorBadges()
        {
            var seenColors = new HashSet<SeatColorRgba>();
            SeatVisualStyle previous = default;
            for (int seat = 0; seat < SeatVisualPalette.MaxSupportedSeats; seat++)
            {
                SeatVisualStyle style = SeatVisualPalette.GetStyle(seat);
                Assert.That(style.SeatIndex, Is.EqualTo(seat));
                Assert.That(style.ShortBadge, Is.EqualTo("P" + (seat + 1)));
                Assert.That(string.IsNullOrEmpty(style.SymbolGlyph), Is.False);
                Assert.That(seenColors.Add(style.PrimaryColor), Is.True, $"Duplicate color at seat {seat}");
                if (seat > 0)
                {
                    Assert.That(style.Shape, Is.Not.EqualTo(previous.Shape));
                }

                previous = style;
            }

            Assert.That(seenColors.Count, Is.EqualTo(32));

            // Negative seat returns safe fallback without throwing.
            SeatVisualStyle invalid = SeatVisualPalette.GetStyle(-1);
            Assert.That(invalid.ShortBadge, Is.EqualTo("?"));
            // Out-of-range wraps deterministically.
            Assert.That(SeatVisualPalette.GetStyle(32).PrimaryColor, Is.EqualTo(SeatVisualPalette.GetStyle(0).PrimaryColor));
        }

        [Test]
        public void OptimisticValueState_ModeA_HandlesOutOfOrderAcksRejectsAndSessionReset()
        {
            var session1 = new SessionId("sess-1");
            var state = new OptimisticValueState<bool>(OptimisticConfirmMode.AckSequence, initialValue: false, sessionId: session1);

            Assert.That(state.TryPredict(true, nowMonotonicSeconds: 10d, timeoutSeconds: 5d, out ulong seqA), Is.True);
            Assert.That(state.DisplayValue, Is.True);
            Assert.That(state.TryPredict(false, nowMonotonicSeconds: 10.1d, timeoutSeconds: 5d, out ulong seqB), Is.True);
            Assert.That(seqB, Is.GreaterThan(seqA));
            Assert.That(state.DisplayValue, Is.False);

            // Stale rejection for A must NOT roll back newer prediction B.
            Assert.That(state.ApplyReject(session1, seqA, "stale.a"), Is.False);
            Assert.That(state.Status, Is.EqualTo(OptimisticResolutionStatus.Pending));
            Assert.That(state.DisplayValue, Is.False);

            // Stale ack for A advances confirmed baseline without cancelling B.
            Assert.That(state.ApplyAck(session1, seqA, authoritativeRevision: 1ul, authoritativeValue: true), Is.False);
            Assert.That(state.ConfirmedValue, Is.True);
            Assert.That(state.DisplayValue, Is.False);

            // Matching ack for B confirms cleanly.
            Assert.That(state.ApplyAck(session1, seqB, authoritativeRevision: 2ul, authoritativeValue: false), Is.True);
            Assert.That(state.Status, Is.EqualTo(OptimisticResolutionStatus.Confirmed));
            Assert.That(state.ConfirmedValue, Is.False);

            // Session reset rejects late acks from session1.
            var session2 = new SessionId("sess-2");
            state.ResetForSession(session2, initialConfirmedValue: true);
            Assert.That(state.ApplyAck(session1, 99ul, 99ul, false), Is.False);
            Assert.That(state.ConfirmedValue, Is.True);
        }

        [Test]
        public void OptimisticValueState_ModeB_EnforcesSingleInFlightMonotonicTimeoutAndExplicitUnknown()
        {
            var session = new SessionId("sess-b");
            var state = new OptimisticValueState<bool>(OptimisticConfirmMode.SingleInFlightRefresh, initialValue: false, sessionId: session);

            Assert.That(state.TryPredict(true, nowMonotonicSeconds: 100d, timeoutSeconds: 3d, out ulong seq1), Is.True);
            // Second concurrent prediction blocked while in flight.
            Assert.That(state.TryPredict(false, nowMonotonicSeconds: 101d, timeoutSeconds: 3d, out _), Is.False);

            Assert.That(state.Tick(102.5d), Is.False);
            Assert.That(state.Tick(103.0d), Is.True);
            Assert.That(state.NeedsAuthoritativeRefresh, Is.True);
            Assert.That(state.Status, Is.EqualTo(OptimisticResolutionStatus.Unknown));

            // If authoritative refresh fails, state MUST stay Unknown (never fabricate Confirmed).
            state.MarkRefreshFailed(session, "refresh.timeout");
            Assert.That(state.Status, Is.EqualTo(OptimisticResolutionStatus.Unknown));

            // Subsequent successful authoritative readback confirms.
            Assert.That(state.ApplyAuthoritativeRefresh(session, authoritativeValue: true), Is.True);
            Assert.That(state.Status, Is.EqualTo(OptimisticResolutionStatus.Confirmed));
            Assert.That(state.DisplayValue, Is.True);
            Assert.That(seq1, Is.GreaterThan(0ul));
        }

        [Test]
        public void OptimisticPendingSet_EnforcesKeyCapTokenValidationExpiryAndSessionReset()
        {
            var session1 = new SessionId("sess-set-1");
            var set = new OptimisticPendingSet<string>(maxKeys: 2, sessionId: session1);

            Assert.That(set.TryMarkPending("k1", 10d, 5d, out ulong t1), Is.True);
            Assert.That(set.TryMarkPending("k2", 10d, 5d, out ulong t2), Is.True);
            // Cap enforced.
            Assert.That(set.TryMarkPending("k3", 10d, 5d, out _), Is.False);

            // Re-marking k1 bumps token so stale t1 cannot clear k1.
            Assert.That(set.TryMarkPending("k1", 11d, 5d, out ulong t1New), Is.True);
            Assert.That(set.Confirm(session1, "k1", t1), Is.False);
            Assert.That(set.IsPending("k1", 12d), Is.True);
            Assert.That(set.Confirm(session1, "k1", t1New), Is.True);
            Assert.That(set.IsPending("k1", 12d), Is.False);

            // Expiry sweep returns k2 past deadline.
            var expired = new List<string>();
            Assert.That(set.SweepExpired(15.1d, expired), Is.EqualTo(1));
            Assert.That(expired, Is.EqualTo(new[] { "k2" }));

            // Session reset clears entries and rejects old session tokens.
            Assert.That(set.TryMarkPending("k4", 20d, 5d, out ulong t4), Is.True);
            set.ResetForSession(new SessionId("sess-set-2"));
            Assert.That(set.Count, Is.EqualTo(0));
            Assert.That(set.Confirm(session1, "k4", t4), Is.False);
            Assert.That(t2, Is.GreaterThan(0ul));
        }
    }
}
