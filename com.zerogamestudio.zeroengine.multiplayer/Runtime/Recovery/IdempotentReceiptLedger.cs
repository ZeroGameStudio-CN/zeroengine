using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Recovery
{
    public enum ReceiptLedgerError
    {
        None,
        InvalidReceipt,
        ConflictingDuplicate,
        FingerprintMismatch,
        MissingReceipt
    }

    /// <summary>Retains pending payloads until application succeeds and keeps their fingerprints for replay.</summary>
    public sealed class IdempotentReceiptLedger<TReceipt> where TReceipt : class
    {
        private readonly Func<TReceipt, string> getId;
        private readonly Func<TReceipt, ulong> getFingerprint;
        private readonly Func<TReceipt, TReceipt, bool> samePayload;
        private readonly Predicate<string> validId;
        private readonly object sync = new();
        private Dictionary<string, TReceipt> pending = new(StringComparer.Ordinal);
        private Dictionary<string, ulong> applied = new(StringComparer.Ordinal);
        private HashSet<string> acknowledged = new(StringComparer.Ordinal);

        /// <summary>Selectors must describe immutable payloads and use stable, ordinal receipt IDs.</summary>
        public IdempotentReceiptLedger(Func<TReceipt, string> getId, Func<TReceipt, ulong> getFingerprint,
            Func<TReceipt, TReceipt, bool> samePayload, Predicate<string> validId)
        {
            this.getId = getId ?? throw new ArgumentNullException(nameof(getId));
            this.getFingerprint = getFingerprint ?? throw new ArgumentNullException(nameof(getFingerprint));
            this.samePayload = samePayload ?? throw new ArgumentNullException(nameof(samePayload));
            this.validId = validId ?? throw new ArgumentNullException(nameof(validId));
        }

        public int PendingCount { get { lock (sync) return pending.Count; } }
        public int AppliedCount { get { lock (sync) return applied.Count; } }
        public int AcknowledgedCount { get { lock (sync) return acknowledged.Count; } }

        public ReceiptLedgerError Stage(TReceipt receipt)
        {
            if (receipt == null)
                return ReceiptLedgerError.InvalidReceipt;
            string id = getId(receipt);
            ulong fingerprint = getFingerprint(receipt);
            if (id == null || !validId(id) || fingerprint == 0)
                return ReceiptLedgerError.InvalidReceipt;

            lock (sync)
            {
                if (applied.TryGetValue(id, out ulong previous))
                    return previous == fingerprint ? ReceiptLedgerError.None : ReceiptLedgerError.ConflictingDuplicate;
                return AddPending(pending, id, receipt);
            }
        }

        public ReceiptLedgerError MarkApplied(string id, ulong fingerprint)
        {
            if (id == null || !validId(id) || fingerprint == 0)
                return ReceiptLedgerError.InvalidReceipt;
            lock (sync)
            {
                if (applied.TryGetValue(id, out ulong previous))
                    return previous == fingerprint ? ReceiptLedgerError.None : ReceiptLedgerError.ConflictingDuplicate;
                if (!pending.TryGetValue(id, out TReceipt receipt))
                    return ReceiptLedgerError.MissingReceipt;
                if (getFingerprint(receipt) != fingerprint)
                    return ReceiptLedgerError.FingerprintMismatch;

                applied.Add(id, fingerprint);
                pending.Remove(id);
                return ReceiptLedgerError.None;
            }
        }

        public ReceiptLedgerError Acknowledge(string id, ulong fingerprint)
        {
            lock (sync)
            {
                if (id == null || !applied.TryGetValue(id, out ulong previous))
                    return ReceiptLedgerError.MissingReceipt;
                if (previous != fingerprint)
                    return ReceiptLedgerError.FingerprintMismatch;

                acknowledged.Add(id);
                return ReceiptLedgerError.None;
            }
        }

        public bool IsApplied(string id, ulong fingerprint)
        {
            lock (sync)
                return id != null && applied.TryGetValue(id, out ulong previous) && previous == fingerprint;
        }

        /// <summary>Replaces all three collections together after validating the whole persisted state.</summary>
        public ReceiptLedgerError Restore(IReadOnlyList<TReceipt> pendingReceipts,
            IReadOnlyDictionary<string, ulong> appliedReceipts, IReadOnlyList<string> acknowledgedIds,
            Predicate<TReceipt> validatePending = null)
        {
            if (pendingReceipts == null || appliedReceipts == null || acknowledgedIds == null)
                return ReceiptLedgerError.InvalidReceipt;

            var nextPending = new Dictionary<string, TReceipt>(StringComparer.Ordinal);
            foreach (TReceipt receipt in pendingReceipts)
            {
                if (receipt == null || (validatePending != null && !validatePending(receipt)))
                    return ReceiptLedgerError.InvalidReceipt;
                string id = getId(receipt);
                if (id == null || !validId(id) || getFingerprint(receipt) == 0)
                    return ReceiptLedgerError.InvalidReceipt;
                ReceiptLedgerError error = AddPending(nextPending, id, receipt);
                if (error != ReceiptLedgerError.None)
                    return error;
            }

            var nextApplied = new Dictionary<string, ulong>(StringComparer.Ordinal);
            foreach (var pair in appliedReceipts)
            {
                if (pair.Key == null || !validId(pair.Key) || pair.Value == 0)
                    return ReceiptLedgerError.InvalidReceipt;
                if (nextPending.ContainsKey(pair.Key))
                    return ReceiptLedgerError.ConflictingDuplicate;
                nextApplied.Add(pair.Key, pair.Value);
            }

            var nextAcknowledged = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in acknowledgedIds)
            {
                if (id == null || !nextApplied.ContainsKey(id))
                    return ReceiptLedgerError.MissingReceipt;
                nextAcknowledged.Add(id);
            }

            lock (sync)
            {
                pending = nextPending;
                applied = nextApplied;
                acknowledged = nextAcknowledged;
            }
            return ReceiptLedgerError.None;
        }

        /// <summary>Captures one restorable state even when another delivery is being applied or acknowledged.</summary>
        public void CopyState(out TReceipt[] pendingReceipts, out IReadOnlyDictionary<string, ulong> appliedReceipts,
            out string[] acknowledgedIds)
        {
            lock (sync)
            {
                pendingReceipts = CopyItems(pending.Values);
                appliedReceipts = new Dictionary<string, ulong>(applied, StringComparer.Ordinal);
                acknowledgedIds = CopyItems(acknowledged);
            }
            SortPending(pendingReceipts);
            Array.Sort(acknowledgedIds, StringComparer.Ordinal);
        }

        public TReceipt[] CopyPending()
        {
            TReceipt[] copy;
            lock (sync)
                copy = CopyItems(pending.Values);
            SortPending(copy);
            return copy;
        }

        public IReadOnlyDictionary<string, ulong> CopyApplied()
        {
            lock (sync)
                return new Dictionary<string, ulong>(applied, StringComparer.Ordinal);
        }

        public string[] CopyAcknowledged()
        {
            string[] copy;
            lock (sync)
                copy = CopyItems(acknowledged);
            Array.Sort(copy, StringComparer.Ordinal);
            return copy;
        }

        private static T[] CopyItems<T>(ICollection<T> items)
        {
            var result = new T[items.Count];
            items.CopyTo(result, 0);
            return result;
        }

        private void SortPending(TReceipt[] receipts) =>
            Array.Sort(receipts, (left, right) => StringComparer.Ordinal.Compare(getId(left), getId(right)));

        private ReceiptLedgerError AddPending(Dictionary<string, TReceipt> destination, string id, TReceipt receipt)
        {
            if (destination.TryGetValue(id, out TReceipt existing))
                return samePayload(existing, receipt) ? ReceiptLedgerError.None : ReceiptLedgerError.ConflictingDuplicate;
            destination.Add(id, receipt);
            return ReceiptLedgerError.None;
        }
    }
}
