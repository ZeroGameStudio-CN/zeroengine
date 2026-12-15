using System;

namespace ZeroEngine.Persistence.Core
{
    internal enum SlotRecoveryStage
    {
        Invalid = -2,
        NoJournal = -1,
        Prepared = 1,
        CandidateWritten = 2,
        CandidateValidated = 3,
        Publishing = 4,
        Committed = 5,
        Cleaned = 6,
        Aborted = 7,
        RolledBack = 8
    }

    internal enum SlotRecoveryInstruction
    {
        AcceptLive = 0,
        AbortCandidateKeepLive = 1,
        FinalizePublishedLive = 2,
        RetryCandidatePublish = 3,
        RestoreRollback = 4,
        ProtectReadOnly = 5,
        RetireCompletedEvidence = 6
    }

    internal readonly struct SlotRecoveryOutcome
    {
        internal SlotRecoveryOutcome(SlotRecoveryInstruction action, string reason)
        {
            Action = action;
            Reason = reason;
        }

        internal SlotRecoveryInstruction Action { get; }
        internal string Reason { get; }
    }

    internal static class SlotRecoveryPolicy
    {
        internal static SlotRecoveryOutcome Resolve(SlotRecoveryStage stage, bool liveValid,
            bool hasUnjournaledArtifacts, bool liveIsBase, bool liveIsCandidate, bool candidateValidated,
            bool rollbackValidated, Func<bool> canRetireCompletedEvidence,
            bool rollbackIntentConfirmed = false)
        {
            if (stage == SlotRecoveryStage.NoJournal && !liveValid)
                return new(SlotRecoveryInstruction.ProtectReadOnly, "The canonical slot is unreadable even though no transaction is pending.");

            if (hasUnjournaledArtifacts)
                return new(SlotRecoveryInstruction.ProtectReadOnly, "Transaction evidence is ambiguous or digest validation failed. Unexpected unjournaled or exchange-conflict transaction artifacts exist; preserving evidence for arbitration.");

            switch (stage)
            {
                case SlotRecoveryStage.NoJournal:
                    return new(SlotRecoveryInstruction.AcceptLive, "No transaction is pending.");

                case SlotRecoveryStage.Prepared:
                case SlotRecoveryStage.CandidateWritten:
                case SlotRecoveryStage.CandidateValidated:
                    if (liveIsBase && liveValid)
                        return new(SlotRecoveryInstruction.AbortCandidateKeepLive, "Publishing never began; canonical live still matches the base digest.");
                    break;

                case SlotRecoveryStage.Publishing:
                    if (liveIsCandidate && liveValid && !rollbackIntentConfirmed)
                        return new(SlotRecoveryInstruction.FinalizePublishedLive, "The candidate is already the validated canonical live.");
                    if (rollbackIntentConfirmed && liveIsBase && liveValid)
                        return new(SlotRecoveryInstruction.RestoreRollback, "An interrupted rollback already restored the verified base live; finalize RolledBack.");
                    if (rollbackIntentConfirmed && rollbackValidated && (liveIsCandidate || !liveValid))
                        return new(SlotRecoveryInstruction.RestoreRollback, "A durable rollback intent was recorded before base restoration completed; continue RestoreRollback.");
                    if (liveIsBase && liveValid && candidateValidated && !rollbackIntentConfirmed)
                        return new(SlotRecoveryInstruction.RetryCandidatePublish, "Live is unchanged and the validated candidate is available.");
                    if ((!liveValid || liveIsBase) && rollbackValidated)
                        return new(SlotRecoveryInstruction.RestoreRollback, "Publishing was interrupted and the verified base rollback is available.");
                    break;

                case SlotRecoveryStage.Committed:
                case SlotRecoveryStage.Cleaned:
                    if (stage == SlotRecoveryStage.Cleaned && hasUnjournaledArtifacts)
                        return new(SlotRecoveryInstruction.ProtectReadOnly, "Completed transaction has unexpected unjournaled artifacts.");
                    if (liveIsCandidate && liveValid && !rollbackIntentConfirmed)
                        return new(SlotRecoveryInstruction.FinalizePublishedLive, "Committed live matches the journal candidate digest.");
                    if (rollbackIntentConfirmed && liveIsBase && liveValid)
                        return new(SlotRecoveryInstruction.RestoreRollback, "An interrupted rollback already restored the verified base live; finalize RolledBack.");
                    if (rollbackIntentConfirmed && rollbackValidated && (liveIsCandidate || !liveValid))
                        return new(SlotRecoveryInstruction.RestoreRollback, "A durable rollback intent was recorded before base restoration completed; continue RestoreRollback.");
                    if (stage == SlotRecoveryStage.Cleaned && liveValid && !rollbackIntentConfirmed && canRetireCompletedEvidence())
                        return new(SlotRecoveryInstruction.RetireCompletedEvidence, "The readable canonical live retains or supersedes a completed transaction; archive obsolete evidence without rewriting live.");
                    if (!liveValid && rollbackValidated)
                        return new(SlotRecoveryInstruction.RestoreRollback, "Committed live failed validation; a verified rollback is available.");
                    break;

                case SlotRecoveryStage.Aborted:
                case SlotRecoveryStage.RolledBack:
                    if (liveIsBase && liveValid)
                        return new(SlotRecoveryInstruction.AcceptLive, "The terminated transaction preserved or restored its base live.");
                    break;
            }

            return new(SlotRecoveryInstruction.ProtectReadOnly, "Transaction evidence is ambiguous or digest validation failed.");
        }
    }
}
