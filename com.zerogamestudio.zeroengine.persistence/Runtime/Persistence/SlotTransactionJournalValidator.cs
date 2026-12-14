using System;
using System.IO;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    /// <summary>
    /// Canonical validation rules for v1 slot transaction journals: state transitions,
    /// immutable evidence, durable rollback-intent transitions, and pre-recovery structural checks.
    /// </summary>
    public static class SlotTransactionJournalValidator
    {
        public static bool HasSlotIdentity(SlotTransactionJournal journal) =>
            journal != null && (!string.IsNullOrWhiteSpace(journal.SlotId) || journal.SlotIndex > 0);

        public static bool IsTerminalState(SlotTransactionState state) =>
            state == SlotTransactionState.Cleaned ||
            state == SlotTransactionState.Aborted ||
            state == SlotTransactionState.RolledBack;

        public static bool IsValidBaseDigest(string value) =>
            VerifiedFileIO.IsSha256Hex(value) || SlotTransactionPaths.IsMissingDigest(value);

        /// <summary>
        /// Validates a journal's structural and digest invariants prior to recovery decision or file mutation.
        /// </summary>
        public static bool IsValidForRecovery(SlotTransactionJournal journal, bool requireIdentityAndSequence, out string reason)
        {
            reason = null;
            if (journal == null)
                return true;

            if (journal.JournalSchemaVersion != SlotTransactionPaths.CurrentJournalSchemaVersion)
            {
                reason = $"Unsupported transaction journal schema version {journal.JournalSchemaVersion}.";
                return false;
            }

            if ((int)journal.State < (int)SlotTransactionState.Prepared ||
                (int)journal.State > (int)SlotTransactionState.RolledBack)
            {
                reason = $"Invalid transaction journal state {(int)journal.State}.";
                return false;
            }

            if (journal.SlotTransactionSequence < 0)
            {
                reason = "Transaction sequence cannot be negative.";
                return false;
            }

            if (requireIdentityAndSequence || !string.IsNullOrEmpty(journal.TransactionId))
            {
                if (string.IsNullOrEmpty(journal.TransactionId))
                {
                    reason = "Transaction journal is missing TransactionId.";
                    return false;
                }

                if (!HasSlotIdentity(journal))
                {
                    reason = "Transaction journal is missing slot identity.";
                    return false;
                }

                if (journal.SlotTransactionSequence <= 0)
                {
                    reason = "Transaction journal requires a positive transaction sequence.";
                    return false;
                }
            }

            if (!IsValidBaseDigest(journal.BaseLiveSha256))
            {
                reason = "Transaction journal BaseLiveSha256 is missing or malformed.";
                return false;
            }

            if (journal.State >= SlotTransactionState.Publishing &&
                journal.State <= SlotTransactionState.Cleaned)
            {
                if (!VerifiedFileIO.IsSha256Hex(journal.CandidateSha256))
                {
                    reason = $"Transaction journal in {journal.State} is missing a valid CandidateSha256.";
                    return false;
                }

                bool hasRollbackDigest = !string.IsNullOrEmpty(journal.RollbackSha256);
                if (hasRollbackDigest)
                {
                    if (!VerifiedFileIO.DigestEquals(journal.RollbackSha256, journal.BaseLiveSha256))
                    {
                        reason = "Transaction journal RollbackSha256 contradicts BaseLiveSha256.";
                        return false;
                    }
                }
                else if (requireIdentityAndSequence &&
                         (journal.State == SlotTransactionState.Publishing ||
                          journal.State == SlotTransactionState.Committed) &&
                         !SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256))
                {
                    reason = $"Transaction journal in {journal.State} is missing RollbackSha256 for an existing base slot.";
                    return false;
                }
            }
            else if (!string.IsNullOrEmpty(journal.RollbackSha256) &&
                     !VerifiedFileIO.DigestEquals(journal.RollbackSha256, journal.BaseLiveSha256))
            {
                reason = "Transaction journal RollbackSha256 contradicts BaseLiveSha256.";
                return false;
            }

            if (!string.IsNullOrEmpty(journal.RollbackIntentSha256))
            {
                if (SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256) ||
                    !VerifiedFileIO.IsSha256Hex(journal.RollbackIntentSha256) ||
                    !VerifiedFileIO.DigestEquals(journal.RollbackIntentSha256, journal.BaseLiveSha256))
                {
                    reason = "Transaction journal RollbackIntentSha256 is invalid or contradicts BaseLiveSha256.";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Validates a journal state transition and immutable evidence fields on disk write.
        /// </summary>
        public static void ValidateTransition(
            SlotTransactionJournal current,
            SlotTransactionJournal next,
            Func<SlotTransactionJournal, SlotTransactionJournal, bool> isExtraTerminalEquivalent = null)
        {
            if (next == null)
                throw new ArgumentNullException(nameof(next));

            if (next.JournalSchemaVersion != SlotTransactionPaths.CurrentJournalSchemaVersion ||
                !HasSlotIdentity(next) ||
                string.IsNullOrEmpty(next.TransactionId) ||
                next.SlotTransactionSequence <= 0)
            {
                throw new InvalidDataException("Journal identity is incomplete.");
            }

            if (!string.IsNullOrEmpty(next.RollbackIntentSha256))
            {
                if (string.IsNullOrEmpty(next.BaseLiveSha256) ||
                    SlotTransactionPaths.IsMissingDigest(next.BaseLiveSha256) ||
                    !VerifiedFileIO.IsSha256Hex(next.RollbackIntentSha256) ||
                    !VerifiedFileIO.DigestEquals(next.RollbackIntentSha256, next.BaseLiveSha256))
                {
                    throw new InvalidOperationException("RollbackIntentSha256 must match a valid non-missing BaseLiveSha256.");
                }
            }

            if (current == null)
            {
                if (next.State != SlotTransactionState.Prepared)
                    throw new InvalidOperationException("A transaction must begin at Prepared.");
                return;
            }

            if (!SameSlotIdentity(current, next))
                throw new InvalidOperationException("A transaction slot identity cannot change in place.");

            if (!StringComparer.Ordinal.Equals(current.TransactionId, next.TransactionId))
            {
                if (!IsTerminalState(current.State))
                    throw new InvalidOperationException("A prior transaction is still active.");
                if (next.State != SlotTransactionState.Prepared ||
                    next.SlotTransactionSequence <= current.SlotTransactionSequence)
                {
                    throw new InvalidOperationException("A new transaction requires a higher sequence.");
                }
                return;
            }

            if (next.SlotTransactionSequence != current.SlotTransactionSequence)
                throw new InvalidOperationException("A transaction sequence cannot change in place.");

            ValidateImmutableEvidence(current, next);

            if (next.State == current.State)
            {
                bool settingRollbackIntent =
                    string.IsNullOrEmpty(current.RollbackIntentSha256) &&
                    !string.IsNullOrEmpty(next.RollbackIntentSha256) &&
                    (current.State == SlotTransactionState.Publishing ||
                     current.State == SlotTransactionState.Committed ||
                     current.State == SlotTransactionState.Cleaned) &&
                    SameOptionalDigest(current.CandidateSha256, next.CandidateSha256) &&
                    SameOptionalDigest(current.RollbackSha256, next.RollbackSha256) &&
                    SameOptionalOrdinal(current.CandidateFileName, next.CandidateFileName) &&
                    SameOptionalOrdinal(current.RollbackFileName, next.RollbackFileName);

                if (IsTerminalState(current.State) &&
                    !settingRollbackIntent &&
                    (!IsEquivalentTerminalSnapshot(current, next) ||
                     (isExtraTerminalEquivalent != null && !isExtraTerminalEquivalent(current, next))))
                {
                    throw new InvalidOperationException(
                        $"Terminal journal state {current.State} cannot be mutated in place.");
                }
                return;
            }

            if (!IsLegalStateTransition(current.State, next.State))
            {
                throw new InvalidOperationException(
                    $"Illegal journal transition: {current.State} -> {next.State}.");
            }
        }

        public static bool IsLegalStateTransition(SlotTransactionState current, SlotTransactionState next)
        {
            switch (current)
            {
                case SlotTransactionState.Prepared:
                    return next == SlotTransactionState.CandidateWritten || next == SlotTransactionState.Aborted;
                case SlotTransactionState.CandidateWritten:
                    return next == SlotTransactionState.CandidateValidated || next == SlotTransactionState.Aborted;
                case SlotTransactionState.CandidateValidated:
                    return next == SlotTransactionState.Publishing || next == SlotTransactionState.Aborted;
                case SlotTransactionState.Publishing:
                    return next == SlotTransactionState.Committed ||
                           next == SlotTransactionState.Aborted ||
                           next == SlotTransactionState.RolledBack;
                case SlotTransactionState.Committed:
                    return next == SlotTransactionState.Cleaned || next == SlotTransactionState.RolledBack;
                case SlotTransactionState.Cleaned:
                    return next == SlotTransactionState.RolledBack;
                default:
                    return false;
            }
        }

        private static bool SameSlotIdentity(SlotTransactionJournal current, SlotTransactionJournal next)
        {
            if (!string.IsNullOrEmpty(current.SlotId) || !string.IsNullOrEmpty(next.SlotId))
                return StringComparer.Ordinal.Equals(current.SlotId, next.SlotId) &&
                       current.SlotIndex == next.SlotIndex;

            return current.SlotIndex == next.SlotIndex;
        }

        private static void ValidateImmutableEvidence(SlotTransactionJournal current, SlotTransactionJournal next)
        {
            if (next.TargetSaveSchemaVersion != current.TargetSaveSchemaVersion)
                throw new InvalidOperationException("TargetSaveSchemaVersion cannot change within a transaction.");
            if (!SameOptionalDigest(current.BaseLiveSha256, next.BaseLiveSha256))
                throw new InvalidOperationException("BaseLiveSha256 cannot change within a transaction.");
            if (!SameOnceSetDigest(current.CandidateSha256, next.CandidateSha256))
                throw new InvalidOperationException("CandidateSha256 cannot change once recorded.");
            if (!SameOnceSetDigest(current.RollbackSha256, next.RollbackSha256))
                throw new InvalidOperationException("RollbackSha256 cannot change once recorded.");
            if (!SameOnceSetDigest(current.RollbackIntentSha256, next.RollbackIntentSha256))
                throw new InvalidOperationException("RollbackIntentSha256 cannot change once recorded.");
            if (!SameOnceSetOrdinal(current.CandidateFileName, next.CandidateFileName))
                throw new InvalidOperationException("CandidateFileName cannot change once recorded.");
            if (!SameOnceSetOrdinal(current.RollbackFileName, next.RollbackFileName))
                throw new InvalidOperationException("RollbackFileName cannot change once recorded.");
            if (!SameOptionalOrdinal(current.MetadataTag, next.MetadataTag))
                throw new InvalidOperationException("MetadataTag cannot change within a transaction.");
        }

        private static bool IsEquivalentTerminalSnapshot(SlotTransactionJournal current, SlotTransactionJournal next)
        {
            return SameOptionalDigest(current.CandidateSha256, next.CandidateSha256) &&
                   SameOptionalDigest(current.RollbackSha256, next.RollbackSha256) &&
                   SameOptionalDigest(current.RollbackIntentSha256, next.RollbackIntentSha256) &&
                   SameOptionalOrdinal(current.CandidateFileName, next.CandidateFileName) &&
                   SameOptionalOrdinal(current.RollbackFileName, next.RollbackFileName) &&
                   SameOptionalOrdinal(current.LastDurableStep, next.LastDurableStep);
        }

        private static bool SameOnceSetDigest(string current, string next)
        {
            if (string.IsNullOrEmpty(current))
                return true;
            return VerifiedFileIO.DigestEquals(current, next);
        }

        private static bool SameOptionalDigest(string left, string right)
        {
            if (string.IsNullOrEmpty(left))
                return string.IsNullOrEmpty(right);
            return VerifiedFileIO.DigestEquals(left, right);
        }

        private static bool SameOnceSetOrdinal(string current, string next)
        {
            if (string.IsNullOrEmpty(current))
                return true;
            return !string.IsNullOrEmpty(next) && StringComparer.Ordinal.Equals(current, next);
        }

        private static bool SameOptionalOrdinal(string left, string right)
        {
            if (string.IsNullOrEmpty(left))
                return string.IsNullOrEmpty(right);
            return !string.IsNullOrEmpty(right) && StringComparer.Ordinal.Equals(left, right);
        }
    }
}
