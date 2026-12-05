using System;
using System.Collections.Generic;
using System.IO;

namespace ZeroEngine.Persistence
{
    /// <summary>
    /// Durable lifecycle states persisted in <see cref="SlotTransactionJournal"/>.
    /// Integer values 0..8 are frozen for wire compatibility across upgrades.
    /// </summary>
    public enum SlotTransactionState
    {
        None = 0,
        Prepared = 1,
        CandidateWritten = 2,
        CandidateValidated = 3,
        Publishing = 4,
        Committed = 5,
        Cleaned = 6,
        Aborted = 7,
        RolledBack = 8
    }

    public enum SlotTransactionStatus
    {
        Committed = 0,
        Busy = 1,
        Deferred = 2,
        ReadOnly = 3,
        Failed = 4
    }

    public enum SlotRecoveryAction
    {
        AcceptLive = 0,
        AbortCandidateKeepLive = 1,
        FinalizePublishedLive = 2,
        RetryCandidatePublish = 3,
        RestoreRollback = 4,
        ProtectReadOnly = 5,
        RetireCompletedEvidence = 6
    }

    public enum SlotStorageOperationStatus
    {
        Supported = 0,
        Unsupported = 1,
        Failed = 2
    }

    public readonly struct SlotStorageOperationResult
    {
        public SlotStorageOperationResult(
            SlotStorageOperationStatus status,
            string error = null,
            Exception cause = null)
        {
            Status = status;
            Error = error;
            Cause = cause;
        }

        public SlotStorageOperationStatus Status { get; }
        public string Error { get; }
        public Exception Cause { get; }
        public bool Success => Status == SlotStorageOperationStatus.Supported;
    }

    public sealed class SlotStorageCapabilities
    {
        public bool SupportsAtomicReplace;
        public bool SupportsFileDurabilityBarrier;
        public bool SupportsDirectoryDurabilityBarrier;
        public bool TransactionWriterEnabled;
        public string DisabledReason;
    }

    public enum SlotWriteBlockReason
    {
        None = 0,
        ReadOnlyUnknownSchema = 1,
        ReadOnlyIntegrityFailure = 2,
        ReadOnlyRecoveryAmbiguous = 3,
        ReadOnlyDeletionPending = 4
    }

    public readonly struct SlotWriteProtection
    {
        public SlotWriteProtection(SlotWriteBlockReason reason, string details, DateTime protectedAtUtc)
        {
            Reason = reason;
            Details = details ?? string.Empty;
            ProtectedAtUtc = protectedAtUtc;
        }

        public SlotWriteBlockReason Reason { get; }
        public string Details { get; }
        public DateTime ProtectedAtUtc { get; }
    }

    /// <summary>
    /// Fail-closed write/delete guard for slots whose persisted transaction state is untrusted.
    /// </summary>
    public interface ISlotWriteProtection
    {
        void Protect(string slotId, SlotWriteBlockReason reason, string details);
        bool IsWriteAllowed(string slotId);
        bool TryGetProtection(string slotId, out SlotWriteProtection protection);
        void Clear(string slotId);
    }

    /// <summary>
    /// Thread-safe, per-slot fail-closed protection map that also adapts directly to
    /// <see cref="ISaveSlotOperationGate"/> (blocking Save/Delete while allowing Load recovery).
    /// </summary>
    public sealed class SlotWriteProtectionGate : ISlotWriteProtection, ISaveSlotOperationGate
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, SlotWriteProtection> _protectedSlots =
            new Dictionary<string, SlotWriteProtection>(StringComparer.Ordinal);

        public void Protect(string slotId, SlotWriteBlockReason reason, string details)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                throw new ArgumentException("Slot id cannot be empty.", nameof(slotId));
            if (reason == SlotWriteBlockReason.None)
                throw new ArgumentOutOfRangeException(nameof(reason));

            lock (_sync)
            {
                _protectedSlots[slotId] = new SlotWriteProtection(reason, details, DateTime.UtcNow);
            }
        }

        public bool IsWriteAllowed(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                return false;

            lock (_sync)
                return !_protectedSlots.ContainsKey(slotId);
        }

        public bool TryGetProtection(string slotId, out SlotWriteProtection protection)
        {
            if (string.IsNullOrWhiteSpace(slotId))
            {
                protection = default(SlotWriteProtection);
                return false;
            }

            lock (_sync)
                return _protectedSlots.TryGetValue(slotId, out protection);
        }

        public void Clear(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                return;

            lock (_sync)
                _protectedSlots.Remove(slotId);
        }

        public void ClearAll()
        {
            lock (_sync)
                _protectedSlots.Clear();
        }

        public SaveSlotGateDecision Evaluate(string slotId, SaveSlotOperation operation)
        {
            if (operation == SaveSlotOperation.Load)
                return SaveSlotGateDecision.Allow();
            if (string.IsNullOrWhiteSpace(slotId))
                return SaveSlotGateDecision.Block("slot-id-empty");

            if (TryGetProtection(slotId, out SlotWriteProtection protection))
            {
                string reason = string.IsNullOrWhiteSpace(protection.Details)
                    ? protection.Reason.ToString()
                    : $"{protection.Reason}: {protection.Details}";
                return SaveSlotGateDecision.Block(reason);
            }

            return SaveSlotGateDecision.Allow();
        }
    }

    [Serializable]
    public sealed class SlotTransactionJournal
    {
        public int JournalSchemaVersion = 1;
        public string SlotId;
        public int SlotIndex;
        public string TransactionId;
        public long SlotTransactionSequence;
        public SlotTransactionState State;
        public string BaseLiveSha256;
        public string CandidateSha256;
        public string RollbackSha256;
        public int TargetSaveSchemaVersion;
        public string MetadataTag;
        public string LastDurableStep;
        public string CandidateFileName;
        public string RollbackFileName;

        public SlotTransactionJournal Copy() => (SlotTransactionJournal)MemberwiseClone();
    }

    [Serializable]
    public sealed class SlotTransactionMarker
    {
        public int MarkerSchemaVersion = 1;
        public string SlotId;
        public int SlotIndex;
        public string TransactionId;
        public long SlotTransactionSequence;
        public string BaseLiveSha256;
        public int SaveSchemaVersion;
        public string MetadataTag;
    }

    public sealed class SlotTransactionRequest
    {
        public string SlotId;
        public int LegacySlotIndex;
        public string LivePath;
        public int TargetSaveSchemaVersion = 1;
        public long MinimumTransactionSequence;
        public Func<string, long> ReadLiveTransactionSequence;
        public string MetadataTag;
        public Action<string, SlotTransactionMarker> WriteCandidate;
        public Func<string, bool> ValidateSlot;
        public Action<SlotTransactionJournal> AfterPrepared;
        public Action<SlotTransactionJournal> BeforePublish;
        public Action<SlotTransactionJournal> BeforeCommit;
        public bool AllowProtectedSlotWrite;
    }

    public sealed class SlotTransactionResult
    {
        public SlotTransactionStatus Status;
        public SlotTransactionJournal Journal;
        public string Error;
        public Exception Cause;
        public bool Success => Status == SlotTransactionStatus.Committed;
    }

    public sealed class SlotRecoveryEvidence
    {
        public SlotTransactionJournal Journal;
        public bool HasUnjournaledArtifacts;
        public string LiveSha256;
        public string CandidateSha256;
        public string RollbackSha256;
        public SlotTransactionMarker LiveTransactionMarker;
        public bool LiveValid;
        public bool CandidateValid;
        public bool RollbackValid;
    }

    public sealed class SlotRecoveryDecision
    {
        public SlotRecoveryAction Action;
        public string Reason;
    }

    public sealed class SlotRecoveryOptions
    {
        public Func<int, bool> IsSchemaVersionSupported { get; set; }
        public Func<SlotTransactionMarker, SlotTransactionJournal, bool> ValidateCompletedMarker { get; set; }
        public Func<SlotTransactionMarker, bool> ValidateSupersedingMarker { get; set; }
        public Func<SlotTransactionJournal, string, bool> MatchJournalSlot { get; set; }
        public int CompletedEvidenceRetentionCount { get; set; } = 2;
    }

    public sealed class SlotTransactionRecoveryResult
    {
        public SlotRecoveryDecision Decision;
        public bool Success;
        public bool IsReadOnly;
        public string Error;
    }

    public interface ISlotTransactionStorage
    {
        SlotStorageCapabilities Capabilities { get; }
        void CreateCandidateFromLive(string livePath, string candidatePath);
        SlotStorageOperationResult PersistFile(string path);
        SlotStorageOperationResult PersistDirectoryIfSupported(string directoryPath);
        string CreateVerifiedRollback(string livePath, string rollbackPath);
        void ReplaceLiveWithBackup(string candidatePath, string livePath, string rollbackPath);
        bool RestoreVerifiedRollback(string rollbackPath, string livePath, string expectedSha256);
        string ComputeSha256(string path);
        Stream OpenReadback(string path);
        string Quarantine(string path, string reason);
        IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath);
        bool FileExists(string path);
        void DeleteFile(string path);
    }
}
