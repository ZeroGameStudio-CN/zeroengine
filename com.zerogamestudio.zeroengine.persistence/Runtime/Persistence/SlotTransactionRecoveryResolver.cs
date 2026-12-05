using System;

namespace ZeroEngine.Persistence
{
    public static class SlotTransactionRecoveryResolver
    {
        public static SlotRecoveryDecision Resolve(
            SlotRecoveryEvidence evidence,
            SlotRecoveryOptions options = null)
        {
            if (evidence == null)
                throw new ArgumentNullException(nameof(evidence));

            SlotTransactionJournal journal = evidence.Journal;
            if (journal == null)
            {
                if (!evidence.LiveValid)
                    return Protect("The canonical slot is unreadable even though no transaction is pending.");

                return evidence.HasUnjournaledArtifacts
                    ? Protect("Transaction artifacts exist without a readable journal.")
                    : new SlotRecoveryDecision
                    {
                        Action = SlotRecoveryAction.AcceptLive,
                        Reason = "No transaction is pending."
                    };
            }

            bool liveIsBase = Same(evidence.LiveSha256, journal.BaseLiveSha256);
            bool liveIsCandidate = Same(evidence.LiveSha256, journal.CandidateSha256);
            bool candidateMatches = Same(evidence.CandidateSha256, journal.CandidateSha256);
            bool rollbackIsBase = Same(evidence.RollbackSha256, journal.BaseLiveSha256);

            switch (journal.State)
            {
                case SlotTransactionState.Prepared:
                case SlotTransactionState.CandidateWritten:
                case SlotTransactionState.CandidateValidated:
                    if (liveIsBase && evidence.LiveValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.AbortCandidateKeepLive,
                            Reason = "Publishing never began; canonical live still matches the base digest."
                        };
                    }
                    break;

                case SlotTransactionState.Publishing:
                    if (liveIsCandidate && evidence.LiveValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.FinalizePublishedLive,
                            Reason = "The candidate is already the validated canonical live."
                        };
                    }

                    if (liveIsBase && evidence.LiveValid && candidateMatches && evidence.CandidateValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.RetryCandidatePublish,
                            Reason = "Live is unchanged and the validated candidate is available."
                        };
                    }

                    if ((!evidence.LiveValid || liveIsBase) &&
                        rollbackIsBase && evidence.RollbackValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.RestoreRollback,
                            Reason = "Publishing was interrupted and the verified base rollback is available."
                        };
                    }
                    break;

                case SlotTransactionState.Committed:
                case SlotTransactionState.Cleaned:
                    if (liveIsCandidate && evidence.LiveValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.FinalizePublishedLive,
                            Reason = "Committed live matches the journal candidate digest."
                        };
                    }

                    if (journal.State == SlotTransactionState.Cleaned &&
                        evidence.LiveValid &&
                        (MatchesCompletedTransaction(evidence.LiveTransactionMarker, journal, options) ||
                         SupersedesCompletedTransaction(evidence, options)))
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.RetireCompletedEvidence,
                            Reason = "The readable canonical live retains or supersedes a completed transaction; archive obsolete evidence without rewriting live."
                        };
                    }

                    if (!evidence.LiveValid && rollbackIsBase && evidence.RollbackValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.RestoreRollback,
                            Reason = "Committed live failed validation; a verified rollback is available."
                        };
                    }
                    break;

                case SlotTransactionState.Aborted:
                case SlotTransactionState.RolledBack:
                    if (liveIsBase && evidence.LiveValid)
                    {
                        return new SlotRecoveryDecision
                        {
                            Action = SlotRecoveryAction.AcceptLive,
                            Reason = "The terminated transaction preserved or restored its base live."
                        };
                    }
                    break;
            }

            return Protect("Transaction evidence is ambiguous or digest validation failed.");
        }

        private static SlotRecoveryDecision Protect(string reason) =>
            new SlotRecoveryDecision
            {
                Action = SlotRecoveryAction.ProtectReadOnly,
                Reason = reason
            };

        private static bool Same(string left, string right) =>
            !string.IsNullOrEmpty(left) && StringComparer.Ordinal.Equals(left, right);

        private static bool MatchesSlotIdentity(
            SlotTransactionMarker marker,
            SlotTransactionJournal journal)
        {
            if (marker == null || journal == null)
                return false;

            if (!string.IsNullOrEmpty(journal.SlotId))
                return StringComparer.Ordinal.Equals(marker.SlotId, journal.SlotId);

            return journal.SlotIndex > 0 && marker.SlotIndex == journal.SlotIndex;
        }

        private static bool MatchesCompletedTransaction(
            SlotTransactionMarker marker,
            SlotTransactionJournal journal,
            SlotRecoveryOptions options)
        {
            bool baseMatch =
                marker != null &&
                marker.MarkerSchemaVersion == 1 &&
                journal.JournalSchemaVersion == 1 &&
                MatchesSlotIdentity(marker, journal) &&
                journal.SlotTransactionSequence > 0 &&
                journal.TargetSaveSchemaVersion > 0 &&
                !string.IsNullOrEmpty(journal.BaseLiveSha256) &&
                !string.IsNullOrEmpty(journal.CandidateSha256) &&
                marker.SlotTransactionSequence == journal.SlotTransactionSequence &&
                marker.SaveSchemaVersion == journal.TargetSaveSchemaVersion &&
                StringComparer.Ordinal.Equals(marker.TransactionId, journal.TransactionId) &&
                StringComparer.Ordinal.Equals(marker.BaseLiveSha256, journal.BaseLiveSha256) &&
                SameOptional(marker.MetadataTag, journal.MetadataTag);

            if (!baseMatch)
                return false;

            return options?.ValidateCompletedMarker == null ||
                   options.ValidateCompletedMarker(marker, journal);
        }

        private static bool SupersedesCompletedTransaction(
            SlotRecoveryEvidence evidence,
            SlotRecoveryOptions options)
        {
            SlotTransactionJournal journal = evidence.Journal;
            SlotTransactionMarker marker = evidence.LiveTransactionMarker;
            Func<int, bool> isSchemaSupported = options?.IsSchemaVersionSupported ?? DefaultSchemaSupported;

            bool baseSupersedes =
                marker != null &&
                marker.MarkerSchemaVersion == 1 &&
                journal.JournalSchemaVersion == 1 &&
                MatchesSlotIdentity(marker, journal) &&
                journal.SlotTransactionSequence > 0 &&
                marker.SlotTransactionSequence > journal.SlotTransactionSequence &&
                marker.SlotTransactionSequence < long.MaxValue &&
                !string.IsNullOrEmpty(marker.TransactionId) &&
                !StringComparer.Ordinal.Equals(marker.TransactionId, journal.TransactionId) &&
                marker.SaveSchemaVersion == journal.TargetSaveSchemaVersion &&
                isSchemaSupported(marker.SaveSchemaVersion) &&
                IsSha256(marker.BaseLiveSha256) &&
                IsSha256(journal.CandidateSha256) &&
                (IsSha256(journal.BaseLiveSha256) ||
                 StringComparer.Ordinal.Equals(journal.BaseLiveSha256, SlotTransactionPaths.MissingDigest)) &&
                !evidence.HasUnjournaledArtifacts &&
                (StringComparer.Ordinal.Equals(evidence.CandidateSha256, SlotTransactionPaths.MissingDigest) ||
                 (evidence.CandidateValid && Same(evidence.CandidateSha256, journal.CandidateSha256))) &&
                (StringComparer.Ordinal.Equals(evidence.RollbackSha256, SlotTransactionPaths.MissingDigest) ||
                 Same(evidence.RollbackSha256, journal.BaseLiveSha256));

            if (!baseSupersedes)
                return false;

            return options?.ValidateSupersedingMarker == null ||
                   options.ValidateSupersedingMarker(marker);
        }

        private static bool DefaultSchemaSupported(int schemaVersion) => schemaVersion > 0;

        private static bool IsSha256(string value)
        {
            if (value == null || value.Length != 64)
                return false;

            foreach (char digit in value)
            {
                bool isHex = (digit >= '0' && digit <= '9') ||
                             (digit >= 'a' && digit <= 'f') ||
                             (digit >= 'A' && digit <= 'F');
                if (!isHex)
                    return false;
            }

            return true;
        }

        private static bool SameOptional(string left, string right) =>
            string.IsNullOrEmpty(left)
                ? string.IsNullOrEmpty(right)
                : StringComparer.Ordinal.Equals(left, right);
    }
}
