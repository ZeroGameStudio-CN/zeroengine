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
                stage = journal.JournalSchemaVersion == 1 && (int)journal.State >= 0
                    ? (SlotRecoveryStage)(int)journal.State
                    : SlotRecoveryStage.Invalid;
            }

            bool liveIsBase = journal != null && Same(evidence.LiveSha256, journal.BaseLiveSha256);
            bool liveIsCandidate = journal != null && Same(evidence.LiveSha256, journal.CandidateSha256);
            bool candidateValidated = journal != null && evidence.CandidateValid && Same(evidence.CandidateSha256, journal.CandidateSha256);
            bool rollbackValidated = journal != null && evidence.RollbackValid && Same(evidence.RollbackSha256, journal.BaseLiveSha256);

            SlotRecoveryOutcome outcome = SlotRecoveryPolicy.Resolve(
                stage: stage,
                liveValid: evidence.LiveValid,
                hasUnjournaledArtifacts: evidence.HasUnjournaledArtifacts,
                liveIsBase: liveIsBase,
                liveIsCandidate: liveIsCandidate,
                candidateValidated: candidateValidated,
                rollbackValidated: rollbackValidated,
                canRetireCompletedEvidence: () => MatchesCompletedTransaction(evidence.LiveTransactionMarker, journal, options)
                    || SupersedesCompletedTransaction(evidence, options));
            return new SlotRecoveryDecision { Action = (SlotRecoveryAction)(int)outcome.Action, Reason = outcome.Reason };
        }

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
