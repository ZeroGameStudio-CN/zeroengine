using System;
using System.Collections.Generic;
using System.IO;
using ZeroEngine.Persistence.Core;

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

    public enum SlotPublishMode
    {
        CreateOnly = 0,
        ReplaceExisting = 1,
        ReplaceWithBoundedBackup = 2
    }

    public sealed class SlotStorageCapabilities
    {
        public bool SupportsAtomicReplace;
        public bool SupportsFileDurabilityBarrier;
        public bool SupportsDirectoryDurabilityBarrier;
        public bool SupportsSingleHandleVerifyAndPersist;
        public bool SupportsExclusiveHandleBoundDeleteAndRename;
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

    public enum SlotContentStatus
    {
        Unspecified = 0,
        Valid = 1,
        InvalidCorrupt = 2,
        UnsupportedFutureSchema = 3,
        TransientUnavailable = 4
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

    public interface ISlotVersionedWriteProtection : ISlotWriteProtection
    {
        bool TryGetProtectionWithVersion(string slotId, out SlotWriteProtection protection, out long version);
        bool ClearIfVersionMatches(string slotId, long expectedVersion);
        bool TryExecutePublishTransition(
            string slotId,
            Func<bool, SlotWriteProtection, long, bool> authorizeUnderLock,
            Action enterPublishing);
        void SynchronizeCancellationWithPublish(string slotId);
    }

    /// <summary>
    /// Thread-safe, per-slot fail-closed protection map with monotonic ABA versions,
    /// hard read-only non-downgrade semantics, and linearizable publish transitions.
    /// Adapts directly to <see cref="ISaveSlotOperationGate"/> (blocking Save/Delete while allowing Load recovery).
    /// </summary>
    public sealed class SlotWriteProtectionGate : ISlotVersionedWriteProtection, ISaveSlotOperationGate
    {
        private sealed class ProtectionSnapshot
        {
            public readonly bool IsProtected;
            public readonly SlotWriteProtection Protection;
            public readonly long Version;

            public ProtectionSnapshot(bool isProtected, SlotWriteProtection protection, long version)
            {
                IsProtected = isProtected;
                Protection = protection;
                Version = version;
            }
        }

        private sealed class SlotGuardState
        {
            public volatile ProtectionSnapshot Snapshot;

            public SlotGuardState(long initialVersion)
            {
                Snapshot = new ProtectionSnapshot(false, default(SlotWriteProtection), initialVersion);
            }
        }

        private readonly object _mapSync = new object();
        private readonly Dictionary<string, SlotGuardState> _states =
            new Dictionary<string, SlotGuardState>(StringComparer.Ordinal);
        private long _nextVersion;

        public static bool IsHardReadOnlyReason(SlotWriteBlockReason reason) =>
            reason == SlotWriteBlockReason.ReadOnlyUnknownSchema ||
            reason == SlotWriteBlockReason.ReadOnlyDeletionPending;

        private SlotGuardState GetOrCreateState(string slotId)
        {
            lock (_mapSync)
            {
                if (!_states.TryGetValue(slotId, out SlotGuardState state))
                {
                    state = new SlotGuardState(System.Threading.Interlocked.Increment(ref _nextVersion));
                    _states[slotId] = state;
                }
                return state;
            }
        }

        public static void ProtectUnknownSchema(ISlotWriteProtection writeProtection, string slotId, string details)
        {
            if (writeProtection is SlotWriteProtectionGate gate)
                gate.ProtectUnknownSchemaPreservingDeletionPending(slotId, details);
            else
                writeProtection?.Protect(slotId, SlotWriteBlockReason.ReadOnlyUnknownSchema, details);
        }

        public void Protect(string slotId, SlotWriteBlockReason reason, string details)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                throw new ArgumentException("Slot id cannot be empty.", nameof(slotId));
            if (reason == SlotWriteBlockReason.None)
                throw new ArgumentOutOfRangeException(nameof(reason));

            ApplyProtection(slotId, reason, details, preserveDeletionPendingOnly: false);
        }

        /// <summary>
        /// Atomically latches <see cref="SlotWriteBlockReason.ReadOnlyUnknownSchema"/> without ever
        /// overwriting an existing <see cref="SlotWriteBlockReason.ReadOnlyDeletionPending"/> guard.
        /// </summary>
        public void ProtectUnknownSchemaPreservingDeletionPending(string slotId, string details)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                throw new ArgumentException("Slot id cannot be empty.", nameof(slotId));

            ApplyProtection(slotId, SlotWriteBlockReason.ReadOnlyUnknownSchema, details, preserveDeletionPendingOnly: true);
        }

        private void ApplyProtection(string slotId, SlotWriteBlockReason reason, string details, bool preserveDeletionPendingOnly)
        {
            SlotGuardState state = GetOrCreateState(slotId);
            lock (state)
            {
                ProtectionSnapshot current = state.Snapshot;
                bool keepExisting = current.IsProtected && (preserveDeletionPendingOnly
                    ? current.Protection.Reason == SlotWriteBlockReason.ReadOnlyDeletionPending
                    : ((IsHardReadOnlyReason(current.Protection.Reason) && !IsHardReadOnlyReason(reason)) ||
                       (current.Protection.Reason == SlotWriteBlockReason.ReadOnlyIntegrityFailure &&
                        reason == SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous)));

                state.Snapshot = new ProtectionSnapshot(
                    true,
                    keepExisting ? current.Protection : new SlotWriteProtection(reason, details, DateTime.UtcNow),
                    System.Threading.Interlocked.Increment(ref _nextVersion));
            }
        }

        public bool IsWriteAllowed(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                return false;

            return !GetOrCreateState(slotId).Snapshot.IsProtected;
        }

        public bool TryGetProtection(string slotId, out SlotWriteProtection protection)
        {
            if (string.IsNullOrWhiteSpace(slotId))
            {
                protection = default(SlotWriteProtection);
                return false;
            }

            ProtectionSnapshot snapshot = GetOrCreateState(slotId).Snapshot;
            if (snapshot.IsProtected)
            {
                protection = snapshot.Protection;
                return true;
            }
            protection = default(SlotWriteProtection);
            return false;
        }

        public bool TryGetProtectionWithVersion(string slotId, out SlotWriteProtection protection, out long version)
        {
            if (string.IsNullOrWhiteSpace(slotId))
            {
                protection = default(SlotWriteProtection);
                version = 0L;
                return false;
            }

            ProtectionSnapshot snapshot = GetOrCreateState(slotId).Snapshot;
            version = snapshot.Version;
            if (snapshot.IsProtected)
            {
                protection = snapshot.Protection;
                return true;
            }
            protection = default(SlotWriteProtection);
            return false;
        }

        public void SynchronizeCancellationWithPublish(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                return;

            SlotGuardState state = GetOrCreateState(slotId);
            lock (state)
            {
                // Linearizes external cancellation strictly before or after TryExecutePublishTransition.
            }
        }

        public bool TryExecutePublishTransition(
            string slotId,
            Func<bool, SlotWriteProtection, long, bool> authorizeUnderLock,
            Action enterPublishing)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                throw new ArgumentException("Slot id cannot be empty.", nameof(slotId));
            if (authorizeUnderLock == null)
                throw new ArgumentNullException(nameof(authorizeUnderLock));
            if (enterPublishing == null)
                throw new ArgumentNullException(nameof(enterPublishing));

            SlotGuardState state = GetOrCreateState(slotId);
            lock (state)
            {
                ProtectionSnapshot current = state.Snapshot;
                if (!authorizeUnderLock(current.IsProtected, current.Protection, current.Version))
                    return false;
                enterPublishing();
                return true;
            }
        }

        public void Clear(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                return;

            SlotGuardState state = GetOrCreateState(slotId);
            lock (state)
            {
                state.Snapshot = new ProtectionSnapshot(
                    false,
                    default(SlotWriteProtection),
                    System.Threading.Interlocked.Increment(ref _nextVersion));
            }
        }

        public bool ClearIfVersionMatches(string slotId, long expectedVersion)
        {
            if (string.IsNullOrWhiteSpace(slotId))
                return false;

            SlotGuardState state = GetOrCreateState(slotId);
            lock (state)
            {
                ProtectionSnapshot current = state.Snapshot;
                if (!current.IsProtected || current.Version != expectedVersion)
                    return false;
                state.Snapshot = new ProtectionSnapshot(
                    false,
                    default(SlotWriteProtection),
                    System.Threading.Interlocked.Increment(ref _nextVersion));
                return true;
            }
        }

        public void ClearAll()
        {
            SlotGuardState[] snapshot;
            lock (_mapSync)
            {
                snapshot = new SlotGuardState[_states.Count];
                _states.Values.CopyTo(snapshot, 0);
                _states.Clear();
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                lock (snapshot[i])
                {
                    snapshot[i].Snapshot = new ProtectionSnapshot(
                        false,
                        default(SlotWriteProtection),
                        System.Threading.Interlocked.Increment(ref _nextVersion));
                }
            }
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
        public string RollbackIntentSha256;
        public int TargetSaveSchemaVersion;
        public string MetadataTag;
        public string LastDurableStep;
        public string CandidateFileName;
        public string RollbackFileName;
        public string ExpectedRotatedRollbackSha256;
        public string RetainedRollbackFileName;
        public string RetainedRollbackSha256;
        public string SupersededRollbackFileName;
        public string SupersededRollbackSha256;
        public string OrphanedStagingFileName;
        public string OrphanedStagingSha256;

        // Durable proof that the base-derived candidate copy was verified as owned by this transaction.
        public bool BaseCopyVerified;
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

        public SlotTransactionMetadata ToCoreMetadata() =>
            new SlotTransactionMetadata
            {
                MarkerSchemaVersion = MarkerSchemaVersion,
                SlotId = SlotId,
                LegacySlotIndex = SlotIndex,
                TransactionId = TransactionId,
                SlotTransactionSequence = SlotTransactionSequence,
                BaseLiveSha256 = BaseLiveSha256,
                SaveSchemaVersion = SaveSchemaVersion,
                MetadataTag = MetadataTag
            };

        public static SlotTransactionMarker FromCoreMetadata(SlotTransactionMetadata meta, int fallbackSchemaVersion = 0)
        {
            if (meta == null) return null;
            return new SlotTransactionMarker
            {
                MarkerSchemaVersion = meta.MarkerSchemaVersion,
                SlotId = meta.SlotId,
                SlotIndex = meta.LegacySlotIndex,
                TransactionId = meta.TransactionId,
                SlotTransactionSequence = meta.SlotTransactionSequence,
                BaseLiveSha256 = meta.BaseLiveSha256,
                SaveSchemaVersion = meta.SaveSchemaVersion > 0 ? meta.SaveSchemaVersion : fallbackSchemaVersion,
                MetadataTag = meta.MetadataTag
            };
        }
    }

    internal sealed class SlotConflictException : Exception
    {
        public SlotConflictException(string message) : base(message) { }
    }

    /// <summary>
    /// Signals that an unowned foreign artifact was detected at a transaction candidate path.
    /// Throw this from a custom <see cref="SlotTransactionRequest.WriteCandidate"/> callback
    /// if an exclusive create collides with an existing file.
    /// </summary>
    public sealed class SlotForeignArtifactException : Exception
    {
        public SlotForeignArtifactException(string message, Exception inner = null) : base(message, inner) { }
    }

    internal sealed class SlotUnknownSchemaException : Exception
    {
        public SlotUnknownSchemaException(string message) : base(message) { }
    }

    /// <summary>Consumer-owned wire format. Transitions and write ordering are owned by the coordinator.</summary>
    public interface ISlotTransactionJournalStore
    {
        string JournalPath { get; }
        SlotTransactionJournal Read();
        void Write(SlotTransactionJournal journal);
        void CleanupOrphanedTemps(SlotTransactionJournal authoritativeJournal);
    }

    /// <summary>
    /// Per-operation compatibility policy for an existing journal with custom artifact ownership.
    /// Bind one instance to a single locked slot. Never reuse across slots or concurrent operations.
    /// No callback may publish the canonical save or advance the transaction state.
    /// </summary>
    public abstract class SlotTransactionProfile : ISlotTransactionJournalStore
    {
        public abstract string JournalPath { get; }
        public abstract SlotTransactionJournal Read();
        public abstract void Write(SlotTransactionJournal journal);
        public abstract void CleanupOrphanedTemps(SlotTransactionJournal authoritativeJournal);
        public abstract bool HasUnexpectedArtifacts(IReadOnlyList<string> artifacts, string candidate, string rollback);
        public virtual bool PreserveAllRollbacks => false;
        /// <summary>
        /// When true, the coordinator transitions directly from <see cref="SlotTransactionState.CandidateWritten"/>
        /// to <see cref="SlotTransactionState.Publishing"/> after in-memory candidate validation succeeds,
        /// eliminating the redundant durable <see cref="SlotTransactionState.CandidateValidated"/> journal write.
        /// Defaults to false for custom profiles until their journal codecs/tests opt in.
        /// </summary>
        public virtual bool SupportsDirectPublishFromWritten => false;
        // A non-null result stops preparation before the first journal write.
        public abstract SlotTransactionResult PlanArtifacts(string transactionId, string baseSha256,
            string rollbackPath, bool boundedRotation, out string expectedRotatedSha256);
        public abstract bool CleanupArtifacts(SlotTransactionJournal journal, string candidate, string rollback);
        public abstract void ArchiveCompletedEvidence(IReadOnlyList<string> artifacts, string liveSha256);
        public virtual bool IsTransient(Exception error) => VerifiedFileIO.IsTransientStorageIoException(error);
    }

    /// <summary>Optional handle kept through durable commit and retirement of previous backups.</summary>
    public interface ISlotRollbackLeaseProvider
    {
        IDisposable AcquireVerifiedRollback(string path, string sha256);
    }

    /// <summary>Optional publish contract binding source SHA-256 verification directly into atomic publication.</summary>
    public interface ISlotVerifiedSourcePublisher : IExtendedSlotTransactionStorage
    {
        void PublishCandidate(string candidatePath, string livePath, string rollbackPath, SlotPublishMode mode,
            string expectedExistingRollbackSha256, string expectedLiveSha256, string expectedCandidateSha256);
    }

    internal static class SlotRestoreGuard
    {
        // MissingDigest is an explicit create-only precondition. Never pass null as a
        // wildcard and never fall back to an adapter that cannot enforce the expectation.
        public static bool Restore(ISlotTransactionStorage storage, string rollback, string live,
            string baseSha, string observedLiveSha) =>
            RestoreDetailed(storage, rollback, live, baseSha, observedLiveSha, out _) == VerifiedFileMutationStatus.Succeeded;

        public static VerifiedFileMutationStatus RestoreDetailed(ISlotTransactionStorage storage, string rollback, string live,
            string baseSha, string observedLiveSha, out Exception transientCause)
        {
            transientCause = null;
            bool missing = SlotTransactionPaths.IsMissingDigest(observedLiveSha);
            if (!(storage is IExtendedSlotTransactionStorage guarded) ||
                (!missing && !VerifiedFileIO.IsSha256Hex(observedLiveSha)) ||
                !VerifiedFileIO.IsSha256Hex(baseSha))
                return VerifiedFileMutationStatus.Failed;

            string liveNow;
            try { liveNow = storage.ComputeSha256(live); }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            if (!SlotTransactionPaths.DigestEquals(liveNow, observedLiveSha))
                return VerifiedFileMutationStatus.Failed;

            if (storage is FileSlotTransactionStorage fileStorage)
            {
                return fileStorage.TryRestoreVerifiedRollbackDetailed(
                    rollback, live, baseSha, observedLiveSha, missing, fileStorage.PersistFile, out transientCause);
            }

            bool restored = guarded.RestoreVerifiedRollback(rollback, live, baseSha, observedLiveSha, missing) &&
                            SlotTransactionPaths.DigestEquals(storage.ComputeSha256(live), baseSha);
            return restored ? VerifiedFileMutationStatus.Succeeded : VerifiedFileMutationStatus.Failed;
        }
    }

    public delegate bool SlotCandidateValidator(string path, out string validatedSha256);

    public delegate bool SlotOrphanedStagingReader(out string fileName, out string sha256);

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
        public SlotTransactionProfile Profile;
        public string ExpectedBaseLiveSha256;
        public bool HasExpectedInitialProtectionState;
        public bool ExpectedInitialIsProtected;
        public long ExpectedInitialProtectionVersion;
        public System.Threading.CancellationToken CancellationToken;
        public Func<string> BeforeCandidateWrite;
        public Action AfterCommitted;
        public SlotCandidateValidator ValidateCandidateWithSha;
        public Func<string> GetExpectedCandidateSha256;
        public SlotOrphanedStagingReader TryGetOwnedOrphanedStaging;
        public Func<string, SlotContentStatus> InspectSlot;
        public bool SkipCopyLiveToCandidate;
        public bool DeferOnTransientIo;
        /// <summary>Optional diagnostic sink for non-fatal post-commit hook warnings (avoids UnityEngine logger coupling in pure L0 hosts).</summary>
        public Action<string> DiagnosticWarning;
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
        public SlotTransactionProfile Profile { get; set; }
        public bool DeferOnTransientIo { get; set; }
        public Func<string, SlotContentStatus> InspectSlot { get; set; }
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
        public bool IsTransient;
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

    /// <summary>
    /// Optional extended storage contract providing explicit publish semantics, live-guarded
    /// rollback restoration, single-handle verify+persist, and bounded POSIX candidate retirement.
    /// </summary>
    public interface IExtendedSlotTransactionStorage : ISlotTransactionStorage
    {
        void PublishCandidate(
            string candidatePath,
            string livePath,
            string rollbackPath,
            SlotPublishMode mode,
            string expectedExistingRollbackSha256 = null,
            string expectedLiveSha256 = null);

        bool RestoreVerifiedRollback(
            string rollbackPath,
            string livePath,
            string expectedRollbackSha256,
            string expectedLiveSha256,
            bool allowMissingLive = false);

        VerifiedFileMutationStatus TryVerifyAndPersistFile(
            string path,
            string expectedSha256,
            out Exception transientCause);

        VerifiedFileMutationStatus TryDeleteVerifiedFile(
            string path,
            string expectedSha256,
            out Exception transientCause);

        VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(
            string sourcePath,
            string expectedSha256,
            string retiredPath,
            out Exception transientCause);
    }
}
