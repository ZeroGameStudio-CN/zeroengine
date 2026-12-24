using System;
using System.Globalization;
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
                if (!SlotTransactionPaths.IsValidTransactionId(journal.TransactionId))
                {
                    reason = "Transaction journal TransactionId is missing or invalid.";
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

            if (!string.IsNullOrEmpty(journal.ExpectedRotatedRollbackSha256) &&
                !IsValidBaseDigest(journal.ExpectedRotatedRollbackSha256))
            {
                reason = "Transaction journal ExpectedRotatedRollbackSha256 is malformed.";
                return false;
            }

            if (!string.IsNullOrEmpty(journal.RetainedRollbackFileName) != !string.IsNullOrEmpty(journal.RetainedRollbackSha256))
            {
                reason = "Transaction journal RetainedRollbackFileName and RetainedRollbackSha256 must be paired.";
                return false;
            }
            if (!string.IsNullOrEmpty(journal.RetainedRollbackSha256) &&
                !VerifiedFileIO.IsSha256Hex(journal.RetainedRollbackSha256))
            {
                reason = "Transaction journal RetainedRollbackSha256 is malformed.";
                return false;
            }

            if (!string.IsNullOrEmpty(journal.SupersededRollbackFileName) != !string.IsNullOrEmpty(journal.SupersededRollbackSha256))
            {
                reason = "Transaction journal SupersededRollbackFileName and SupersededRollbackSha256 must be paired.";
                return false;
            }
            if (!string.IsNullOrEmpty(journal.SupersededRollbackSha256) &&
                !VerifiedFileIO.IsSha256Hex(journal.SupersededRollbackSha256))
            {
                reason = "Transaction journal SupersededRollbackSha256 is malformed.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Validates that every artifact file name referenced by a journal belongs strictly
        /// to its expected slot role (candidate vs rollback) and never aliases live or journal.
        /// </summary>
        public static bool ValidateArtifactFileRoles(
            string livePath,
            SlotTransactionJournal journal,
            out string reason)
        {
            reason = null;
            if (journal == null)
                return true;

            if (!string.IsNullOrEmpty(journal.CandidateFileName) &&
                (!SlotTransactionPaths.IsValidTransactionId(journal.TransactionId) ||
                 !SlotTransactionPaths.IsValidCandidateFileName(livePath, journal.CandidateFileName, journal.TransactionId)))
            {
                reason = $"Journal CandidateFileName '{journal.CandidateFileName}' does not match TransactionId '{journal.TransactionId}' candidate role.";
                return false;
            }

            if (!string.IsNullOrEmpty(journal.RollbackFileName) &&
                !SlotTransactionPaths.IsValidRollbackFileName(livePath, journal.RollbackFileName))
            {
                reason = $"Journal RollbackFileName '{journal.RollbackFileName}' does not match slot rollback role.";
                return false;
            }

            if (!string.IsNullOrEmpty(journal.RetainedRollbackFileName) &&
                !SlotTransactionPaths.IsValidRollbackFileName(livePath, journal.RetainedRollbackFileName))
            {
                reason = $"Journal RetainedRollbackFileName '{journal.RetainedRollbackFileName}' does not match slot rollback role.";
                return false;
            }

            if (!string.IsNullOrEmpty(journal.SupersededRollbackFileName) &&
                !SlotTransactionPaths.IsValidRollbackFileName(livePath, journal.SupersededRollbackFileName))
            {
                reason = $"Journal SupersededRollbackFileName '{journal.SupersededRollbackFileName}' does not match slot rollback role.";
                return false;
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
                !SlotTransactionPaths.IsValidTransactionId(next.TransactionId) ||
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

            if (current.State == SlotTransactionState.CandidateWritten &&
                next.State == SlotTransactionState.Publishing)
            {
                if (!VerifiedFileIO.IsSha256Hex(current.CandidateSha256) ||
                    !VerifiedFileIO.DigestEquals(current.CandidateSha256, next.CandidateSha256))
                {
                    throw new InvalidOperationException("Direct transition from CandidateWritten to Publishing requires a matching recorded CandidateSha256.");
                }
                if (!string.IsNullOrEmpty(next.RollbackIntentSha256))
                    throw new InvalidOperationException("Direct transition from CandidateWritten to Publishing cannot introduce RollbackIntentSha256.");
                if (!SlotTransactionPaths.IsMissingDigest(current.BaseLiveSha256) &&
                    !VerifiedFileIO.DigestEquals(next.RollbackSha256, current.BaseLiveSha256))
                {
                    throw new InvalidOperationException("Direct transition from CandidateWritten to Publishing requires RollbackSha256 matching BaseLiveSha256.");
                }
            }
        }

        public static bool IsLegalStateTransition(SlotTransactionState current, SlotTransactionState next)
        {
            switch (current)
            {
                case SlotTransactionState.Prepared:
                    return next == SlotTransactionState.CandidateWritten || next == SlotTransactionState.Aborted;
                case SlotTransactionState.CandidateWritten:
                    return next == SlotTransactionState.CandidateValidated ||
                           next == SlotTransactionState.Publishing ||
                           next == SlotTransactionState.Aborted;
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

        public static bool MatchesSlotIdentity(
            SlotTransactionJournal journal,
            string slotId,
            int legacySlotIndex = 0)
        {
            if (journal == null)
                return false;

            if (!string.IsNullOrEmpty(journal.SlotId))
                return StringComparer.Ordinal.Equals(journal.SlotId, slotId);

            if (legacySlotIndex > 0 && journal.SlotIndex == legacySlotIndex)
                return true;

            return journal.SlotIndex > 0 &&
                   int.TryParse(slotId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                   parsed == journal.SlotIndex;
        }

        /// <summary>
        /// Returns true ONLY when <paramref name="temp"/> is provably a superseded historical
        /// snapshot (or byte-identical duplicate) of the exact same transaction and sequence as
        /// <paramref name="authoritative"/>, passing full structural validation, slot identity,
        /// immutable evidence consistency, rollback-intent monotonicity, and legal state-graph reachability.
        /// </summary>
        public static bool IsValidSameTransactionHistoryTemp(
            SlotTransactionJournal temp,
            SlotTransactionJournal authoritative,
            bool isByteIdenticalToAuthoritative)
        {
            if (temp == null || authoritative == null)
                return false;

            if (!IsValidForRecovery(temp, requireIdentityAndSequence: true, out _))
                return false;
            if (!IsValidForRecovery(authoritative, requireIdentityAndSequence: true, out _))
                return false;
            if (temp.State >= SlotTransactionState.CandidateWritten &&
                temp.State <= SlotTransactionState.Cleaned &&
                !VerifiedFileIO.IsSha256Hex(temp.CandidateSha256))
            {
                return false;
            }
            if (!SameSlotIdentity(temp, authoritative))
                return false;
            if (!StringComparer.Ordinal.Equals(temp.TransactionId, authoritative.TransactionId))
                return false;
            if (temp.SlotTransactionSequence != authoritative.SlotTransactionSequence)
                return false;

            try
            {
                ValidateImmutableEvidence(temp, authoritative);
            }
            catch
            {
                return false;
            }

            if (!string.IsNullOrEmpty(temp.RollbackIntentSha256) &&
                string.IsNullOrEmpty(authoritative.RollbackIntentSha256))
            {
                return false;
            }

            if (temp.State == authoritative.State)
                return isByteIdenticalToAuthoritative;

            return IsReachablePredecessorState(temp.State, authoritative.State);
        }

        private static bool IsReachablePredecessorState(SlotTransactionState earlier, SlotTransactionState later)
        {
            if (earlier == later || earlier == SlotTransactionState.None || later == SlotTransactionState.None)
                return false;

            // BFS over the 8-state transition graph defined by IsLegalStateTransition.
            const int maxState = (int)SlotTransactionState.RolledBack;
            bool[] visited = new bool[maxState + 1];
            var queue = new System.Collections.Generic.Queue<SlotTransactionState>();
            queue.Enqueue(earlier);
            visited[(int)earlier] = true;

            while (queue.Count > 0)
            {
                SlotTransactionState current = queue.Dequeue();
                for (int nextInt = (int)SlotTransactionState.Prepared; nextInt <= maxState; nextInt++)
                {
                    var next = (SlotTransactionState)nextInt;
                    if (!visited[nextInt] && IsLegalStateTransition(current, next))
                    {
                        if (next == later)
                            return true;
                        visited[nextInt] = true;
                        queue.Enqueue(next);
                    }
                }
            }

            return false;
        }

        private static bool SameSlotIdentity(SlotTransactionJournal current, SlotTransactionJournal next)
        {
            if (!string.IsNullOrEmpty(current.SlotId) && !string.IsNullOrEmpty(next.SlotId))
                return StringComparer.Ordinal.Equals(current.SlotId, next.SlotId) &&
                       current.SlotIndex == next.SlotIndex;

            // Allow verified legacy v1 upgrade where current had only SlotIndex > 0 and next introduces matching SlotId.
            if (string.IsNullOrEmpty(current.SlotId) && !string.IsNullOrEmpty(next.SlotId))
            {
                if (current.SlotIndex <= 0)
                    return false;
                if (next.SlotIndex > 0)
                    return next.SlotIndex == current.SlotIndex &&
                           MatchesSlotIdentity(current, next.SlotId, next.SlotIndex);
                return MatchesSlotIdentity(current, next.SlotId, 0);
            }

            if (!string.IsNullOrEmpty(current.SlotId) && string.IsNullOrEmpty(next.SlotId))
                return false;

            return current.SlotIndex > 0 && current.SlotIndex == next.SlotIndex;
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
            if (!SameOnceSetDigest(current.ExpectedRotatedRollbackSha256, next.ExpectedRotatedRollbackSha256))
                throw new InvalidOperationException("ExpectedRotatedRollbackSha256 cannot change once recorded.");
            if (!SameOnceSetOrdinal(current.RetainedRollbackFileName, next.RetainedRollbackFileName))
                throw new InvalidOperationException("RetainedRollbackFileName cannot change once recorded.");
            if (!SameOnceSetDigest(current.RetainedRollbackSha256, next.RetainedRollbackSha256))
                throw new InvalidOperationException("RetainedRollbackSha256 cannot change once recorded.");
            if (!SameOnceSetOrdinal(current.SupersededRollbackFileName, next.SupersededRollbackFileName))
                throw new InvalidOperationException("SupersededRollbackFileName cannot change once recorded.");
            if (!SameOnceSetDigest(current.SupersededRollbackSha256, next.SupersededRollbackSha256))
                throw new InvalidOperationException("SupersededRollbackSha256 cannot change once recorded.");
            if (!SameOptionalOrdinal(current.MetadataTag, next.MetadataTag))
                throw new InvalidOperationException("MetadataTag cannot change within a transaction.");
            if (current.BaseCopyVerified && !next.BaseCopyVerified)
                throw new InvalidOperationException("BaseCopyVerified cannot revert within a transaction.");
        }

        private static bool IsEquivalentTerminalSnapshot(SlotTransactionJournal current, SlotTransactionJournal next)
        {
            return current.BaseCopyVerified == next.BaseCopyVerified &&
                   SameOptionalDigest(current.CandidateSha256, next.CandidateSha256) &&
                   SameOptionalDigest(current.RollbackSha256, next.RollbackSha256) &&
                   SameOptionalDigest(current.RollbackIntentSha256, next.RollbackIntentSha256) &&
                   SameOptionalDigest(current.ExpectedRotatedRollbackSha256, next.ExpectedRotatedRollbackSha256) &&
                   SameOptionalOrdinal(current.RetainedRollbackFileName, next.RetainedRollbackFileName) &&
                   SameOptionalDigest(current.RetainedRollbackSha256, next.RetainedRollbackSha256) &&
                   SameOptionalOrdinal(current.SupersededRollbackFileName, next.SupersededRollbackFileName) &&
                   SameOptionalDigest(current.SupersededRollbackSha256, next.SupersededRollbackSha256) &&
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
