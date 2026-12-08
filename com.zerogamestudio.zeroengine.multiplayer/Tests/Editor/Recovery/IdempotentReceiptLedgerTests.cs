using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class IdempotentReceiptLedgerTests
    {
        private sealed class Receipt
        {
            internal readonly string Id;
            internal readonly ulong Fingerprint;
            internal readonly int Amount;

            internal Receipt(string id, ulong fingerprint, int amount = 1)
            {
                Id = id;
                Fingerprint = fingerprint;
                Amount = amount;
            }
        }

        private static IdempotentReceiptLedger<Receipt> Create() => new(
            item => item.Id, item => item.Fingerprint,
            (left, right) => left.Fingerprint == right.Fingerprint && left.Amount == right.Amount,
            id => !string.IsNullOrWhiteSpace(id));

        [Test]
        public void ReplayedReceiptsApplyAndAcknowledgeOnlyOnce()
        {
            var ledger = Create();
            var receipt = new Receipt("first", 41);
            Assert.That(ledger.Stage(receipt), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.Stage(new Receipt("first", 41)), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.Stage(new Receipt("first", 41, 2)), Is.EqualTo(ReceiptLedgerError.ConflictingDuplicate));
            Assert.That(ledger.PendingCount, Is.EqualTo(1));
            Assert.That(ledger.Acknowledge("first", 41), Is.EqualTo(ReceiptLedgerError.MissingReceipt));
            Assert.That(ledger.MarkApplied("first", 42), Is.EqualTo(ReceiptLedgerError.FingerprintMismatch));
            Assert.That(ledger.MarkApplied("first", 41), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.MarkApplied("first", 41), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.MarkApplied("first", 42), Is.EqualTo(ReceiptLedgerError.ConflictingDuplicate));
            Assert.That(ledger.Stage(receipt), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.Stage(new Receipt("first", 42)), Is.EqualTo(ReceiptLedgerError.ConflictingDuplicate));
            Assert.That(ledger.Acknowledge("first", 42), Is.EqualTo(ReceiptLedgerError.FingerprintMismatch));
            Assert.That(ledger.Acknowledge("first", 41), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.Acknowledge("first", 41), Is.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.PendingCount, Is.Zero);
            Assert.That(ledger.AppliedCount, Is.EqualTo(1));
            Assert.That(ledger.AcknowledgedCount, Is.EqualTo(1));
        }

        [Test]
        public void RestoreChecksConflictsAndDomainBeforeReplacingThePreviousState()
        {
            var ledger = Create();
            ledger.Stage(new Receipt("paid", 2));
            ledger.MarkApplied("paid", 2);
            ledger.Acknowledge("paid", 2);
            var receipt = new Receipt("next", 3);
            var empty = new Dictionary<string, ulong>();
            Assert.That(ledger.Restore(new[] { receipt, new Receipt("next", 3, 2) }, empty, Array.Empty<string>()),
                Is.EqualTo(ReceiptLedgerError.ConflictingDuplicate));
            Assert.That(ledger.Restore(new[] { receipt }, new Dictionary<string, ulong> { ["next"] = 3 }, Array.Empty<string>()),
                Is.EqualTo(ReceiptLedgerError.ConflictingDuplicate));
            Assert.That(ledger.Restore(new[] { receipt }, empty, new[] { "missing" }),
                Is.EqualTo(ReceiptLedgerError.MissingReceipt));
            Assert.That(ledger.Restore(new[] { receipt }, empty, Array.Empty<string>(), _ => false),
                Is.EqualTo(ReceiptLedgerError.InvalidReceipt));
            Assert.That(ledger.Restore(null, empty, Array.Empty<string>()), Is.EqualTo(ReceiptLedgerError.InvalidReceipt));
            Assert.That(ledger.IsApplied("paid", 2), Is.True);
            Assert.That(ledger.CopyAcknowledged(), Is.EqualTo(new[] { "paid" }));
            Assert.That(ledger.PendingCount, Is.Zero);
        }

        [Test]
        public void RestoredSnapshotsKeepOrdinalIdsAndDoNotExposeLiveCollections()
        {
            var ledger = Create();
            var first = new Receipt("A", 10);
            var second = new Receipt("a", 11);
            var markers = new Dictionary<string, ulong> { ["b"] = 13, ["B"] = 14 };
            Assert.That(ledger.Restore(new[] { second, first, second }, markers, new[] { "b", "B", "b" }),
                Is.EqualTo(ReceiptLedgerError.None));
            markers.Clear();
            var pending = ledger.CopyPending();
            Assert.That(pending, Is.EqualTo(new[] { first, second }));
            pending[0] = null;
            string[] acknowledged = ledger.CopyAcknowledged();
            Assert.That(acknowledged, Is.EqualTo(new[] { "B", "b" }));
            acknowledged[0] = "changed";
            Assert.That(ledger.CopyPending()[0], Is.SameAs(first));
            Assert.That(ledger.CopyAcknowledged()[0], Is.EqualTo("B"));
            Assert.That(ledger.CopyApplied().Count, Is.EqualTo(2));
        }

        [Test]
        public void MissingAndMalformedMarkersLeaveTheLedgerEmpty()
        {
            var ledger = Create();
            Assert.That(ledger.Stage(null), Is.EqualTo(ReceiptLedgerError.InvalidReceipt));
            Assert.That(ledger.Stage(new Receipt(" ", 5)), Is.EqualTo(ReceiptLedgerError.InvalidReceipt));
            Assert.That(ledger.MarkApplied("unknown", 0), Is.EqualTo(ReceiptLedgerError.InvalidReceipt));
            Assert.That(ledger.MarkApplied("unknown", 5), Is.EqualTo(ReceiptLedgerError.MissingReceipt));
            Assert.That(ledger.Restore(Array.Empty<Receipt>(), new Dictionary<string, ulong> { ["bad"] = 0 },
                Array.Empty<string>()), Is.EqualTo(ReceiptLedgerError.InvalidReceipt));
            Assert.That(ledger.Restore(Array.Empty<Receipt>(), new Dictionary<string, ulong>(), new string[] { null }),
                Is.EqualTo(ReceiptLedgerError.MissingReceipt));
            Assert.That(ledger.AppliedCount, Is.Zero);
            Assert.That(ledger.AcknowledgedCount, Is.Zero);
        }

        [Test]
        public void EachSnapshotDuringConcurrentApplicationCanBeRestored()
        {
            const int count = 32;
            var ledger = Create();
            for (int i = 0; i < count; ++i)
                ledger.Stage(new Receipt("receipt-" + i, (ulong)i + 1));

            var valid = new bool[count];
            Parallel.For(0, count, i =>
            {
                string id = "receipt-" + i;
                ulong fingerprint = (ulong)i + 1;
                if (ledger.MarkApplied(id, fingerprint) != ReceiptLedgerError.None)
                    return;
                ledger.CopyState(out var pending, out var applied, out var acknowledged);
                var reopened = Create();
                valid[i] = reopened.Restore(pending, applied, acknowledged) == ReceiptLedgerError.None
                    && reopened.PendingCount + reopened.AppliedCount == count
                    && reopened.IsApplied(id, fingerprint);
                ledger.Acknowledge(id, fingerprint);
            });

            Assert.That(valid, Is.All.True);
            ledger.CopyState(out var finalPending, out var finalApplied, out var finalAcknowledged);
            Assert.That(finalPending, Is.Empty);
            Assert.That(finalApplied.Count, Is.EqualTo(count));
            Assert.That(finalAcknowledged.Length, Is.EqualTo(count));
        }

        [Test]
        public void ConcurrentDuplicateDeliveriesShareOneFingerprintAndAcknowledgement()
        {
            var ledger = Create();
            var receipt = new Receipt("shared", 1);
            var errors = new ReceiptLedgerError[24];
            Parallel.For(0, errors.Length, i =>
            {
                errors[i] = ledger.Stage(receipt);
                if (errors[i] == ReceiptLedgerError.None)
                    errors[i] = ledger.MarkApplied(receipt.Id, receipt.Fingerprint);
                if (errors[i] == ReceiptLedgerError.None)
                    errors[i] = ledger.Acknowledge(receipt.Id, receipt.Fingerprint);
            });
            Assert.That(errors, Is.All.EqualTo(ReceiptLedgerError.None));
            Assert.That(ledger.PendingCount, Is.Zero);
            Assert.That(ledger.AppliedCount, Is.EqualTo(1));
            Assert.That(ledger.AcknowledgedCount, Is.EqualTo(1));
        }
    }
}
