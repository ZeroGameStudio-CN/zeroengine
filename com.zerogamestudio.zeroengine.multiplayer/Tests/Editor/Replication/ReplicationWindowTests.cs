using System;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.Replication
{
    public sealed class ReplicationWindowTests
    {
        [Test]
        public void LedgerRetainsOutOfOrderPositionsThrough63AcrossWrap()
        {
            var ledger = new SlidingWindowEventLedger();
            Assert.That(ledger.TryAccept(uint.MaxValue - 1u, out _), Is.True);
            Assert.That(ledger.TryAccept(5u, out _), Is.True);
            Assert.That(ledger.TryAccept(unchecked(5u - 63u), out _), Is.True);
            Assert.That(ledger.TryAccept(unchecked(5u - 63u), out var repeated), Is.False);
            Assert.That(repeated, Is.EqualTo(EventLedgerRejection.Duplicate));
            Assert.That(ledger.TryAccept(unchecked(5u - 64u), out var expired), Is.False);
            Assert.That(expired, Is.EqualTo(EventLedgerRejection.TooOld));
            Assert.That(ledger.TryAccept(5u + 0x80000000u, out var halfRange), Is.False);
            Assert.That(halfRange, Is.EqualTo(EventLedgerRejection.Ambiguous));
            Assert.That(ledger.TryAccept(0u, out var skippedZero), Is.False);
            Assert.That(skippedZero, Is.EqualTo(EventLedgerRejection.InvalidEventId));

            ledger.Reset();
            Assert.That(ledger.NewestAcceptedEventId, Is.Zero);
            Assert.That(ledger.TryAccept(5u, out _), Is.True);
        }

        [Test]
        public void RecoveredWatermarkDoesNotReplayAlreadyDeliveredHistory()
        {
            var ledger = new SlidingWindowEventLedger();
            ledger.RestoreHighWatermark(100u);
            Assert.That(ledger.TryAccept(100u, out var current), Is.False);
            Assert.That(current, Is.EqualTo(EventLedgerRejection.Duplicate));
            Assert.That(ledger.TryAccept(37u, out var inWindow), Is.False);
            Assert.That(inWindow, Is.EqualTo(EventLedgerRejection.Duplicate));
            Assert.That(ledger.TryAccept(36u, out var expired), Is.False);
            Assert.That(expired, Is.EqualTo(EventLedgerRejection.TooOld));
            Assert.That(ledger.TryAccept(101u, out _), Is.True);
            ledger.RestoreHighWatermark(0u);
            Assert.That(ledger.HasAcceptedEvent, Is.False);
        }

        [Test]
        public void TrailingSequencePreservesValidationOrderAndLastAcceptedPosition()
        {
            var gate = new TrailingSequenceGate();
            Assert.That(gate.TryAccept(8u, 10u, false, 2u, out _), Is.True);
            Assert.That(gate.TryAccept(11u, 10u, false, 2u, out var future), Is.False);
            Assert.That(future, Is.EqualTo(TrailingSequenceRejection.Future));
            Assert.That(gate.TryAccept(7u, 10u, false, 2u, out var older), Is.False);
            Assert.That(older, Is.EqualTo(TrailingSequenceRejection.NotNewer));
            Assert.That(gate.TryAccept(9u, 12u, false, 2u, out var outside), Is.False);
            Assert.That(outside, Is.EqualTo(TrailingSequenceRejection.TooOld));
            Assert.That(gate.LastAcceptedSequence, Is.EqualTo(8u));
            Assert.Throws<ArgumentOutOfRangeException>(() => gate.TryAccept(10u, 10u, false, 0, out _));

            gate.Reset();
            Assert.That(gate.TryAccept(uint.MaxValue, 1u, false, 2u, out _), Is.False);
            Assert.That(gate.TryAccept(uint.MaxValue, 1u, true, 2u, out _), Is.True);
            Assert.That(gate.TryAccept(1u, 2u, true, 2u, out _), Is.True);
        }

        [TestCase(uint.MaxValue, 1u, 2u, 1u, TickWindowRejection.None)]
        [TestCase(uint.MaxValue - 1u, 1u, 2u, 1u, TickWindowRejection.TooOld)]
        [TestCase(0u, uint.MaxValue, 2u, 1u, TickWindowRejection.None)]
        [TestCase(1u, uint.MaxValue, 2u, 1u, TickWindowRejection.TooFarInFuture)]
        [TestCase(0x80000000u, 0u, 2u, 1u, TickWindowRejection.AmbiguousTickDistance)]
        [TestCase(0u, 0u, 0x80000000u, 1u, TickWindowRejection.InvalidWindow)]
        public void TickWindowUsesInclusiveBoundsAndRejectsHalfRange(uint input, uint current, uint past, uint future,
            TickWindowRejection expected)
        {
            Assert.That(TickWindowValidator.TryValidate(input, current, past, future, out var actual),
                Is.EqualTo(expected == TickWindowRejection.None));
            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void SessionEpochIsOwnedPerTracker()
        {
            var first = new SessionEpochTracker();
            var second = new SessionEpochTracker();
            Assert.That(first.BeginClientSession(), Is.EqualTo(1u));
            Assert.That(first.BeginClientSession(), Is.EqualTo(2u));
            Assert.That(second.Current, Is.Zero);
            Assert.That(second.BeginClientSession(), Is.EqualTo(1u));
            first.Reset();
            Assert.That(first.Current, Is.Zero);
            Assert.That(second.Current, Is.EqualTo(1u));
        }

        [Test]
        public void ClosedLifetimeCannotReviveAndRejectedUpdatesDoNotConsumeTheNextEvent()
        {
            var mirror = new EpochVersionedMirror<int>((left, right) => left == right);
            Assert.That(mirror.TryApply(1, uint.MaxValue, uint.MaxValue - 1u, uint.MaxValue - 1u,
                MirrorStateChange.Create, out _), Is.True);
            Assert.That(mirror.TryApply(1, uint.MaxValue, uint.MaxValue, uint.MaxValue, MirrorStateChange.Close, out _), Is.True);
            Assert.That(mirror.HasActiveState, Is.False);
            Assert.That(mirror.TryApply(1, uint.MaxValue, 1u, 1u, MirrorStateChange.Create, out var reopen), Is.False);
            Assert.That(reopen, Is.EqualTo(EpochMirrorRejection.TerminalAlreadyAccepted));
            Assert.That(mirror.TryApply(2, uint.MaxValue, 1u, 1u, MirrorStateChange.Create, out _), Is.True);

            Assert.That(mirror.TryApply(3, 1u, 1u, 1u, MirrorStateChange.Update, out _), Is.True);
            Assert.That(mirror.TryApply(2, uint.MaxValue, 2u, 2u, MirrorStateChange.Close, out var priorEpoch), Is.False);
            Assert.That(priorEpoch, Is.EqualTo(EpochMirrorRejection.StaleEpoch));
            Assert.That(mirror.Current, Is.EqualTo(3));
        }

        [Test]
        public void FinalActiveStatePermitsCloseAndSnapshotsPreserveTheirOwnLifetimeRules()
        {
            var lifetime = new EpochVersionedMirror<int>((a, b) => a == b);
            Assert.That(lifetime.TryApply(1, 1u, 1u, 1u, MirrorStateChange.FinalUpdate, out _), Is.True);
            Assert.That(lifetime.TryApply(1, 1u, 2u, 2u, MirrorStateChange.Update, out var frozen), Is.False);
            Assert.That(frozen, Is.EqualTo(EpochMirrorRejection.InvalidTransition));
            Assert.That(lifetime.TryApply(1, 1u, 2u, 2u, MirrorStateChange.Close, out _), Is.True);

            var snapshots = new EpochVersionedMirror<int>((a, b) => a == b, MirrorInstancePolicy.ReplaceFromSnapshot);
            Assert.That(snapshots.TryApply(1, 1u, 1u, 1u, MirrorStateChange.Close, out _), Is.True);
            Assert.That(snapshots.TryApply(1, 1u, 2u, 2u, MirrorStateChange.Create, out var duplicate), Is.False);
            Assert.That(duplicate, Is.EqualTo(EpochMirrorRejection.InvalidTransition));
            Assert.That(snapshots.TryApply(1, 1u, 2u, 2u, MirrorStateChange.Update, out _), Is.True);
            Assert.That(snapshots.TryApply(1, 1u, 3u, 2u, MirrorStateChange.Close, out var revision), Is.False);
            Assert.That(revision, Is.EqualTo(EpochMirrorRejection.StaleRevision));
            Assert.That(snapshots.TryApply(1, 1u, 3u, 3u, MirrorStateChange.Close, out _), Is.True);
            Assert.That(snapshots.TryApply(2, 1u, 4u, 4u, MirrorStateChange.Update, out _), Is.True);
        }
    }
}
