using System;
using System.Collections.Generic;

namespace ZeroEngine.Persistence.Core
{
    public readonly struct ReceiptRecoveryStepResult
    {
        private ReceiptRecoveryStepResult(bool succeeded, string message)
        {
            Succeeded = succeeded;
            Message = message;
        }

        public bool Succeeded { get; }
        public string Message { get; }
        public static ReceiptRecoveryStepResult Complete() => new ReceiptRecoveryStepResult(true, string.Empty);
        public static ReceiptRecoveryStepResult Fail(string message) => new ReceiptRecoveryStepResult(false, message);
    }

    public readonly struct ReceiptRecoveryResult
    {
        internal ReceiptRecoveryResult(bool succeeded, int recoveredCount, ulong persistedRevision, string message)
        {
            Succeeded = succeeded;
            RecoveredCount = recoveredCount;
            PersistedRevision = persistedRevision;
            Message = message;
        }

        public bool Succeeded { get; }
        public int RecoveredCount { get; }
        public ulong PersistedRevision { get; }
        public string Message { get; }
    }

    /// <summary>
    /// Completes receipts in order. Commit must be idempotent because the game save can succeed
    /// before its corresponding inbox transition is persisted.
    /// </summary>
    public static class ReceiptRecoveryProcessor<TReceipt>
    {
        public static ReceiptRecoveryResult Recover(IReadOnlyList<TReceipt> pending, ulong persistedRevision,
            Func<TReceipt, ReceiptRecoveryStepResult> commit,
            Func<TReceipt, ulong, ReceiptRecoveryStepResult> persistTransition)
        {
            if (pending == null)
                throw new ArgumentNullException(nameof(pending));
            if (commit == null)
                throw new ArgumentNullException(nameof(commit));
            if (persistTransition == null)
                throw new ArgumentNullException(nameof(persistTransition));

            int count = pending.Count;
            for (int index = 0; index < count; index++)
            {
                if (persistedRevision == ulong.MaxValue)
                    return Failure(index, persistedRevision, "receipt_recovery.revision_exhausted");

                TReceipt receipt = pending[index];
                ReceiptRecoveryStepResult applied = commit(receipt);
                if (!applied.Succeeded)
                    return Failure(index, persistedRevision, applied.Message);

                ulong nextRevision = persistedRevision + 1;
                ReceiptRecoveryStepResult persisted = persistTransition(receipt, nextRevision);
                if (!persisted.Succeeded)
                    return Failure(index, persistedRevision, persisted.Message);

                persistedRevision = nextRevision;
            }

            return new ReceiptRecoveryResult(true, count, persistedRevision, string.Empty);
        }

        private static ReceiptRecoveryResult Failure(int count, ulong revision, string message) =>
            new ReceiptRecoveryResult(false, count, revision,
                string.IsNullOrWhiteSpace(message) ? "receipt_recovery.failed" : message);
    }
}
