using System;
using ZeroEngine.Persistence.Core;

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
            SlotRecoveryStage stage = SlotRecoveryStage.NoJournal;
            if (journal != null)
            {
                if (!SlotTransactionJournalValidator.IsValidForRecovery(
                        journal,
                        requireIdentityAndSequence: false,
                        out string invalidJournalReason))
                {
                    return new SlotRecoveryDecision
                    {
                        Action = SlotRecoveryAction.ProtectReadOnly,
                        Reason = invalidJournalReason
                    };
                }

                stage = (SlotRecoveryStage)(int)journal.State;
            }

            bool liveIsBase = journal != null && SameDigest(evidence.LiveSha256, journal.BaseLiveSha256);
            bool liveIsCandidate = journal != null && SameDigest(evidence.LiveSha256, journal.CandidateSha256);
            bool candidateValidated = journal != null &&
                evidence.CandidateValid &&
                SameDigest(evidence.CandidateSha256, journal.CandidateSha256);
            bool rollbackValidated = journal != null &&
                evidence.RollbackValid &&
                SameDigest(evidence.RollbackSha256, journal.BaseLiveSha256);
            bool rollbackIntentConfirmed = journal != null &&
                !string.IsNullOrEmpty(journal.RollbackIntentSha256) &&
                !SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256) &&
                SameDigest(journal.RollbackIntentSha256, journal.BaseLiveSha256);

            SlotRecoveryOutcome outcome = SlotRecoveryPolicy.Resolve(
                stage: stage,
                liveValid: evidence.LiveValid,
                hasUnjournaledArtifacts: evidence.HasUnjournaledArtifacts,
                liveIsBase: liveIsBase,
                liveIsCandidate: liveIsCandidate,
                candidateValidated: candidateValidated,
                rollbackValidated: rollbackValidated,
                canRetireCompletedEvidence: () => MatchesCompletedTransaction(evidence, options)
                    || SupersedesCompletedTransaction(evidence, options),
                rollbackIntentConfirmed: rollbackIntentConfirmed);
            return new SlotRecoveryDecision { Action = (SlotRecoveryAction)(int)outcome.Action, Reason = outcome.Reason };
        }

        private static bool SameDigest(string left, string right) =>
            VerifiedFileIO.DigestEquals(left, right);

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

        private static bool HasValidCompletedEvidenceCommon(
            SlotRecoveryEvidence evidence,
            SlotRecoveryOptions options)
        {
            SlotTransactionJournal journal = evidence.Journal;
            SlotTransactionMarker marker = evidence.LiveTransactionMarker;
            Func<int, bool> isSchemaSupported = options?.IsSchemaVersionSupported ?? DefaultSchemaSupported;

            return marker != null &&
                journal != null &&
                marker.MarkerSchemaVersion == SlotTransactionPaths.CurrentMarkerSchemaVersion &&
                journal.JournalSchemaVersion == SlotTransactionPaths.CurrentJournalSchemaVersion &&
                MatchesSlotIdentity(marker, journal) &&
                journal.SlotTransactionSequence > 0 &&
                journal.TargetSaveSchemaVersion > 0 &&
                marker.SaveSchemaVersion > 0 &&
                isSchemaSupported(marker.SaveSchemaVersion) &&
                VerifiedFileIO.IsSha256Hex(journal.CandidateSha256) &&
                SlotTransactionJournalValidator.IsValidBaseDigest(journal.BaseLiveSha256) &&
                SlotTransactionJournalValidator.IsValidBaseDigest(marker.BaseLiveSha256) &&
                !evidence.HasUnjournaledArtifacts &&
                (string.IsNullOrEmpty(evidence.CandidateSha256) ||
                 SlotTransactionPaths.IsMissingDigest(evidence.CandidateSha256) ||
                 (evidence.CandidateValid && SameDigest(evidence.CandidateSha256, journal.CandidateSha256))) &&
                (string.IsNullOrEmpty(evidence.RollbackSha256) ||
                 SlotTransactionPaths.IsMissingDigest(evidence.RollbackSha256) ||
                 SameDigest(evidence.RollbackSha256, journal.BaseLiveSha256));
        }

        private static bool MatchesCompletedTransaction(
            SlotRecoveryEvidence evidence,
            SlotRecoveryOptions options)
        {
            SlotTransactionJournal journal = evidence.Journal;
            SlotTransactionMarker marker = evidence.LiveTransactionMarker;
            bool baseMatch =
                HasValidCompletedEvidenceCommon(evidence, options) &&
                marker.SlotTransactionSequence == journal.SlotTransactionSequence &&
                marker.SaveSchemaVersion == journal.TargetSaveSchemaVersion &&
                StringComparer.Ordinal.Equals(marker.TransactionId, journal.TransactionId) &&
                SameDigest(marker.BaseLiveSha256, journal.BaseLiveSha256) &&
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

            bool baseSupersedes =
                HasValidCompletedEvidenceCommon(evidence, options) &&
                marker.SlotTransactionSequence > journal.SlotTransactionSequence &&
                marker.SlotTransactionSequence < long.MaxValue &&
                !string.IsNullOrEmpty(marker.TransactionId) &&
                !StringComparer.Ordinal.Equals(marker.TransactionId, journal.TransactionId) &&
                marker.SaveSchemaVersion >= journal.TargetSaveSchemaVersion &&
                VerifiedFileIO.IsSha256Hex(marker.BaseLiveSha256);

            if (!baseSupersedes)
                return false;

            return options?.ValidateSupersedingMarker == null ||
                   options.ValidateSupersedingMarker(marker);
        }

        private static bool DefaultSchemaSupported(int schemaVersion) => schemaVersion > 0;

        private static bool SameOptional(string left, string right) =>
            string.IsNullOrEmpty(left)
                ? string.IsNullOrEmpty(right)
                : StringComparer.Ordinal.Equals(left, right);
    }
}
