using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    public sealed class SlotTransactionRecovery
    {
        private readonly ISlotTransactionStorage _storage;
        private readonly ISlotWriteProtection _writeProtection;
        private readonly SlotRecoveryOptions _options;

        public SlotTransactionRecovery(
            ISlotTransactionStorage storage,
            ISlotWriteProtection writeProtection = null,
            SlotRecoveryOptions options = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _writeProtection = writeProtection ?? new SlotWriteProtectionGate();
            _options = options ?? new SlotRecoveryOptions();
        }

        public ISlotWriteProtection WriteProtection => _writeProtection;

        public SlotTransactionRecoveryResult Recover(
            string slotId,
            string livePath,
            Func<string, bool> validateSlot,
            Func<string, SlotTransactionMarker> readLiveTransactionMarker = null)
        {
            if (!SlotTransactionPaths.IsValidSlotId(slotId))
                throw new ArgumentException("Slot id is invalid.", nameof(slotId));
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));
            if (validateSlot == null)
                throw new ArgumentNullException(nameof(validateSlot));

            bool initiallyProtected;
            SlotWriteProtection initialProtection;
            long initialProtectionVersion = 0L;
            if (_writeProtection is ISlotVersionedWriteProtection versionedAtEntry)
            {
                initiallyProtected = versionedAtEntry.TryGetProtectionWithVersion(
                    slotId,
                    out initialProtection,
                    out initialProtectionVersion);
            }
            else
            {
                initiallyProtected = _writeProtection.TryGetProtection(slotId, out initialProtection);
            }
            bool canClearInitialTransactionGuard =
                initiallyProtected && initialProtection.Reason == SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous;

            ISlotTransactionJournalStore store = _options.Profile ??
                (ISlotTransactionJournalStore)new SlotTransactionJournalStore(livePath, _storage);
            SlotTransactionJournal journal;
            try
            {
                journal = store.Read();
            }
            catch (Exception exception)
            {
                if (IsTransient(exception))
                    return Retryable(exception.Message);
                return Protect(slotId, $"Unreadable transaction journal: {exception.Message}");
            }

            if (journal != null && !MatchesSlot(journal, slotId))
            {
                return Protect(
                    slotId,
                    journal.SlotIndex > 0 && string.IsNullOrEmpty(journal.SlotId)
                        ? $"Transaction journal belongs to Slot {journal.SlotIndex}, not Slot {slotId}."
                        : $"Transaction journal belongs to a different slot than '{slotId}'.");
            }

            if (journal != null &&
                !SlotTransactionJournalValidator.IsValidForRecovery(
                    journal,
                    requireIdentityAndSequence: true,
                    out string invalidJournalReason))
            {
                return Protect(slotId, invalidJournalReason);
            }

            if (journal != null &&
                !SlotTransactionJournalValidator.ValidateArtifactFileRoles(
                    livePath,
                    journal,
                    out string invalidRoleReason))
            {
                return Protect(slotId, invalidRoleReason);
            }

            try
            {
                // Clean ONLY proven-owned orphaned temps AFTER reading and validating the journal
                // so preserved exchange conflicts or distinct swapped journals are never deleted.
                ExecuteUnderNonHardProtection(slotId, null, () => store.CleanupOrphanedTemps(journal), out _);
            }
            catch (Exception exception)
            {
                if (IsTransient(exception))
                    return Retryable(exception.Message);
                return Protect(slotId, $"Orphaned temp cleanup failed: {exception.Message}");
            }

            IReadOnlyList<string> artifacts;
            string candidatePath;
            string rollbackPath;
            string retainedRollbackPath;
            string supersededRollbackPath;
            SlotRecoveryEvidence evidence;
            try
            {
                artifacts = _storage.EnumerateTransactionArtifacts(livePath);
                candidatePath = journal == null
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, journal.CandidateFileName);
                rollbackPath = journal == null
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, journal.RollbackFileName);
                retainedRollbackPath = journal == null
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, journal.RetainedRollbackFileName);
                supersededRollbackPath = journal == null
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, journal.SupersededRollbackFileName);

                bool allowSupersededDuringRecovery =
                    journal != null &&
                    journal.State != SlotTransactionState.Cleaned &&
                    !string.IsNullOrEmpty(supersededRollbackPath) &&
                    VerifiedFileIO.IsSha256Hex(journal.SupersededRollbackSha256);

                bool hasUnjournaled = _options.Profile != null
                    ? _options.Profile.HasUnexpectedArtifacts(artifacts, candidatePath, rollbackPath)
                    : HasUnexpectedArtifacts(
                    artifacts,
                    store.JournalPath,
                    candidatePath,
                    rollbackPath,
                    retainedRollbackPath,
                    allowSupersededDuringRecovery ? supersededRollbackPath : null);

                // Sample live digest BEFORE and AFTER content validation so LiveValid and LiveSha256
                // are provably from the same generation (never mixing old LiveValid=false with a new third-party hash).
                string liveShaBefore = _storage.ComputeSha256(livePath);
                bool liveExists = !SlotTransactionPaths.IsMissingDigest(liveShaBefore);
                bool liveValid;
                if (liveExists)
                {
                    SlotContentStatus liveStatus = InspectForRecovery(livePath, validateSlot, out Exception liveValEx);
                    if (liveStatus == SlotContentStatus.UnsupportedFutureSchema)
                        return ProtectUnknownSchema(slotId, "Live slot uses an unsupported future save schema.");
                    if (liveStatus == SlotContentStatus.TransientUnavailable)
                    {
                        if (ShouldDeferTransientIo) return Retryable(liveValEx?.Message ?? "Storage is busy.");
                        return Protect(slotId, $"Live validation transiently unavailable: {liveValEx?.Message ?? "I/O error"}");
                    }
                    if (liveStatus == SlotContentStatus.Unspecified)
                        return Protect(slotId, "Live slot inspection returned Unspecified status; refusing automatic rollback.");
                    liveValid = liveStatus == SlotContentStatus.Valid;
                }
                else
                {
                    liveValid = journal == null || SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256);
                }

                SlotTransactionMarker liveMarker = liveExists
                    ? SafeReadMarker(livePath, readLiveTransactionMarker)
                    : null;
                string liveShaAfter = _storage.ComputeSha256(livePath);
                if (!SlotTransactionPaths.DigestEquals(liveShaBefore, liveShaAfter))
                {
                    return Protect(
                        slotId,
                        "Live file changed during recovery evidence capture; re-arbitration required.");
                }

                string candidateSha = _storage.ComputeSha256(candidatePath);
                bool candidateValid = false;
                if (!SlotTransactionPaths.IsMissingDigest(candidateSha))
                {
                    SlotContentStatus candStatus = InspectForRecovery(candidatePath, validateSlot, out Exception candValEx);
                    if (candStatus == SlotContentStatus.TransientUnavailable)
                    {
                        if (ShouldDeferTransientIo) return Retryable(candValEx?.Message ?? "Storage is busy.");
                        return Protect(slotId, $"Candidate validation transiently unavailable: {candValEx?.Message ?? "I/O error"}");
                    }
                    if (candStatus == SlotContentStatus.Unspecified)
                        return Protect(slotId, "Candidate slot inspection returned Unspecified status; refusing automatic recovery.");
                    candidateValid = candStatus == SlotContentStatus.Valid;
                    if (!SlotTransactionPaths.DigestEquals(candidateSha, _storage.ComputeSha256(candidatePath)))
                        return Protect(slotId, "Candidate file changed during recovery evidence capture.");
                }

                string rollbackSha = _storage.ComputeSha256(rollbackPath);
                bool rollbackValid = false;
                if (!SlotTransactionPaths.IsMissingDigest(rollbackSha))
                {
                    SlotContentStatus rbStatus = InspectForRecovery(rollbackPath, validateSlot, out Exception rbValEx);
                    if (rbStatus == SlotContentStatus.TransientUnavailable)
                    {
                        if (ShouldDeferTransientIo) return Retryable(rbValEx?.Message ?? "Storage is busy.");
                        return Protect(slotId, $"Rollback validation transiently unavailable: {rbValEx?.Message ?? "I/O error"}");
                    }
                    if (rbStatus == SlotContentStatus.Unspecified)
                        return Protect(slotId, "Rollback slot inspection returned Unspecified status; refusing automatic recovery.");
                    rollbackValid = rbStatus == SlotContentStatus.Valid;
                    if (!SlotTransactionPaths.DigestEquals(rollbackSha, _storage.ComputeSha256(rollbackPath)))
                        return Protect(slotId, "Rollback file changed during recovery evidence capture.");
                }

                evidence = new SlotRecoveryEvidence
                {
                    Journal = journal,
                    HasUnjournaledArtifacts = hasUnjournaled,
                    LiveSha256 = liveShaAfter,
                    CandidateSha256 = candidateSha,
                    RollbackSha256 = rollbackSha,
                    LiveTransactionMarker = liveMarker,
                    LiveValid = liveValid,
                    CandidateValid = candidateValid,
                    RollbackValid = rollbackValid
                };
            }
            catch (Exception exception)
            {
                if (IsTransient(exception))
                    return Retryable(exception.Message);
                return Protect(slotId, $"Recovery evidence capture failed: {exception.Message}");
            }

            SlotRecoveryDecision decision = SlotTransactionRecoveryResolver.Resolve(evidence, _options);
            var extendedStorage = _storage as IExtendedSlotTransactionStorage;
            try
            {
                switch (decision.Action)
                {
                    case SlotRecoveryAction.AcceptLive:
                        if (journal != null)
                            ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.AbortCandidateKeepLive:
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () =>
                                {
                                    bool candidateBelongsToTransaction =
                                        !string.IsNullOrEmpty(candidatePath) &&
                                        SlotTransactionPaths.IsValidCandidateFileName(
                                            livePath,
                                            journal.CandidateFileName,
                                            journal.TransactionId) &&
                                        !SlotTransactionCoordinator.AliasesAnyPath(
                                            candidatePath, livePath, store.JournalPath, rollbackPath, retainedRollbackPath);
                                    if (!string.IsNullOrEmpty(candidatePath) && !candidateBelongsToTransaction)
                                    {
                                        throw new InvalidDataException(
                                            $"Candidate path '{candidatePath}' does not provably belong to transaction '{journal.TransactionId}'.");
                                    }

                                    bool candidatePresent = !SlotTransactionPaths.IsMissingDigest(evidence.CandidateSha256);
                                    if (candidatePresent)
                                    {
                                        bool provenByDigest =
                                            VerifiedFileIO.IsSha256Hex(journal.CandidateSha256) &&
                                            SlotTransactionPaths.DigestEquals(evidence.CandidateSha256, journal.CandidateSha256);
                                        bool provenByBaseCopy =
                                            journal.State == SlotTransactionState.Prepared &&
                                            journal.BaseCopyVerified &&
                                            VerifiedFileIO.IsSha256Hex(journal.BaseLiveSha256) &&
                                            SlotTransactionPaths.DigestEquals(evidence.CandidateSha256, journal.BaseLiveSha256);
                                        bool provenByMarker =
                                            journal.State == SlotTransactionState.Prepared &&
                                            IsCandidateOwnedByTransactionMarker(candidatePath, journal, readLiveTransactionMarker);
                                        if (!provenByDigest && !provenByBaseCopy && !provenByMarker)
                                        {
                                            throw new InvalidDataException(
                                                $"Candidate artifact '{journal.CandidateFileName}' exists without digest, base-copy, or transaction-marker ownership proof.");
                                        }
                                        if (_options.Profile == null && string.IsNullOrEmpty(journal.CandidateSha256))
                                            journal.CandidateSha256 = evidence.CandidateSha256;
                                    }

                                    journal.State = SlotTransactionState.Aborted;
                                    journal.LastDurableStep = "StartupAborted";
                                    store.Write(journal);
                                    if (_options.Profile == null && candidateBelongsToTransaction && candidatePresent)
                                        TryRetireOwnedCandidate(livePath, candidatePath, journal.CandidateSha256);
                                },
                                out SlotTransactionRecoveryResult abortBlocked))
                            return abortBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.FinalizePublishedLive:
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () => FinalizeToCleaned(
                                    store,
                                    livePath,
                                    journal,
                                    candidatePath,
                                    rollbackPath,
                                    retainedRollbackPath,
                                    supersededRollbackPath),
                                out SlotTransactionRecoveryResult finalizeBlocked))
                            return finalizeBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.RetryCandidatePublish:
                        bool baseMissing = SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256);
                        string retryRollbackPath = baseMissing ? null : rollbackPath;
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () =>
                                {
                                    // Re-verify live still matches the authorized BaseLiveSha256 before publishing.
                                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(candidatePath), journal.CandidateSha256))
                                        throw new InvalidDataException("Candidate changed after recovery arbitration.");
                                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.BaseLiveSha256))
                                        throw new SlotConflictException("Live file changed before retrying candidate publish.");

                                    if (extendedStorage != null)
                                    {
                                        if (baseMissing)
                                        {
                                            SlotTransactionCoordinator.PublishCandidateWithGuards(_storage, candidatePath, livePath, null,
                                                SlotPublishMode.CreateOnly, null, null, journal.CandidateSha256);
                                        }
                                        else
                                        {
                                            // Idempotent replay for interrupted POSIX 2-slot publish:
                                            // distinguish Succeeded, TransientUnavailable (defer!), and Failed/mismatch.
                                            bool rollbackAlreadyHasBase = false;
                                            if (!string.IsNullOrEmpty(retryRollbackPath))
                                            {
                                                VerifiedFileMutationStatus rbVerify = extendedStorage.TryVerifyAndPersistFile(
                                                    retryRollbackPath, journal.BaseLiveSha256, out Exception rbTransient);
                                                if (rbVerify == VerifiedFileMutationStatus.TransientUnavailable)
                                                    throw rbTransient ?? new IOException($"Existing rotated rollback '{retryRollbackPath}' is temporarily unavailable.");
                                                rollbackAlreadyHasBase = rbVerify == VerifiedFileMutationStatus.Succeeded;
                                            }

                                            if (rollbackAlreadyHasBase)
                                            {
                                                SlotStorageOperationResult rbDirBarrier = _storage.PersistDirectoryIfSupported(Path.GetDirectoryName(retryRollbackPath));
                                                if (rbDirBarrier.Status == SlotStorageOperationStatus.Failed)
                                                    throw new IOException($"Existing rotated rollback directory barrier failed: {rbDirBarrier.Error}", rbDirBarrier.Cause);

                                                SlotTransactionCoordinator.PublishCandidateWithGuards(_storage, candidatePath, livePath, null,
                                                    SlotPublishMode.ReplaceExisting, null, journal.BaseLiveSha256, journal.CandidateSha256);
                                            }
                                            else
                                            {
                                                SlotTransactionCoordinator.PublishCandidateWithGuards(_storage, candidatePath, livePath, retryRollbackPath,
                                                    SlotPublishMode.ReplaceWithBoundedBackup,
                                                    journal.ExpectedRotatedRollbackSha256 ?? SlotTransactionPaths.MissingDigest,
                                                    journal.BaseLiveSha256, journal.CandidateSha256);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        _storage.ReplaceLiveWithBackup(candidatePath, livePath, retryRollbackPath);
                                    }

                                    SlotTransactionCoordinator.PersistOrThrow(_storage, livePath);
                                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.CandidateSha256))
                                        throw new InvalidDataException("Retried candidate publish failed live digest verification.");
                                    ValidateAfterMutationOrThrow(livePath, validateSlot, "Retried candidate publish failed live validation.");

                                    if (!baseMissing)
                                    {
                                        SlotTransactionCoordinator.PersistOrThrow(_storage, retryRollbackPath);
                                        if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(retryRollbackPath), journal.BaseLiveSha256))
                                            throw new InvalidDataException("Retried candidate publish failed rollback digest verification.");
                                        ValidateAfterMutationOrThrow(retryRollbackPath, validateSlot, "Retried candidate publish failed rollback validation.");
                                    }

                                    FinalizeToCleaned(
                                        store,
                                        livePath,
                                        journal,
                                        candidatePath,
                                        rollbackPath,
                                        retainedRollbackPath,
                                        supersededRollbackPath);
                                },
                                out SlotTransactionRecoveryResult retryBlocked))
                            return retryBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.RestoreRollback:
                        bool alreadyRestoredBase =
                            evidence.LiveValid &&
                            SlotTransactionPaths.DigestEquals(evidence.LiveSha256, journal.BaseLiveSha256) &&
                            SlotTransactionPaths.DigestEquals(journal.RollbackIntentSha256, journal.BaseLiveSha256);

                        if (!alreadyRestoredBase)
                        {
                            if (!ExecuteUnderNonHardProtection(
                                    slotId,
                                    decision,
                                    () =>
                                    {
                                        if (string.IsNullOrEmpty(journal.RollbackIntentSha256))
                                        {
                                            journal.RollbackIntentSha256 = journal.BaseLiveSha256;
                                            journal.LastDurableStep = "StartupRollbackIntent";
                                            store.Write(journal);
                                        }

                                        string liveBeforeRestore = _storage.ComputeSha256(livePath);
                                        if (!SlotTransactionPaths.DigestEquals(liveBeforeRestore, journal.BaseLiveSha256))
                                        {
                                            // Strict C3 guard: NEVER re-authorize a changed/third-party live file.
                                            // Live must still match the exact evidence that drove arbitration.
                                            if (!SlotTransactionPaths.DigestEquals(liveBeforeRestore, evidence.LiveSha256))
                                            {
                                                throw new SlotConflictException(
                                                    "Live file changed after recovery arbitration; refusing rollback overwrite.");
                                            }

                                            VerifiedFileMutationStatus restoreStatus = SlotRestoreGuard.RestoreDetailed(_storage, rollbackPath,
                                                livePath, journal.BaseLiveSha256, evidence.LiveSha256, out Exception restoreTransient);
                                            if (restoreStatus == VerifiedFileMutationStatus.TransientUnavailable && ShouldDeferTransientIo)
                                                throw restoreTransient ?? new IOException("Rollback restore is temporarily unavailable.");
                                            if (restoreStatus != VerifiedFileMutationStatus.Succeeded)
                                                throw new InvalidDataException("Verified rollback restore failed.");
                                        }
                                    },
                                    out SlotTransactionRecoveryResult restoreBlocked))
                                return restoreBlocked;
                        }

                        if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.BaseLiveSha256))
                            throw new InvalidDataException("Verified rollback restore failed.");
                        ValidateAfterMutationOrThrow(livePath, validateSlot, "Verified rollback restore failed.");

                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () =>
                                {
                                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.BaseLiveSha256))
                                        throw new InvalidDataException("Restored slot changed before rollback finalization.");
                                    journal.State = SlotTransactionState.RolledBack;
                                    journal.LastDurableStep = "StartupRollbackRestored";
                                    store.Write(journal);
                                    if (_options.Profile == null)
                                        TryRetireOwnedCandidate(livePath, candidatePath, journal.CandidateSha256);
                                },
                                out SlotTransactionRecoveryResult rolledBackBlocked))
                            return rolledBackBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.RetireCompletedEvidence:
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () =>
                                {
                                    if (_options.Profile != null)
                                        _options.Profile.ArchiveCompletedEvidence(artifacts, evidence.LiveSha256);
                                    else
                                        ArchiveAndRetireCompletedEvidence(slotId, livePath, store.JournalPath,
                                            artifacts, evidence.LiveSha256);
                                },
                                out SlotTransactionRecoveryResult retireBlocked))
                            return retireBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    default:
                        return Protect(slotId, decision.Reason, decision);
                }
            }
            catch (SlotUnknownSchemaException unknownSchema)
            {
                return ProtectUnknownSchema(slotId, unknownSchema.Message, decision);
            }
            catch (Exception exception)
            {
                if (IsTransient(exception))
                    return Retryable(exception.Message, decision);
                return Protect(
                    slotId,
                    $"Startup recovery action {decision.Action} failed: {exception.Message}",
                    decision);
            }
        }

        private bool ShouldDeferTransientIo =>
            _options.Profile != null || _options.DeferOnTransientIo;

        private bool IsTransient(Exception exception) =>
            !AtomicFileOps.IsExchangeConflict(exception) &&
            (_options.Profile != null
                ? _options.Profile.IsTransient(exception)
                : _options.DeferOnTransientIo && VerifiedFileIO.IsTransientStorageIoException(exception));

        private static SlotTransactionRecoveryResult Retryable(string message, SlotRecoveryDecision decision = null) =>
            new SlotTransactionRecoveryResult
            {
                Decision = decision,
                IsTransient = true,
                Error = $"Slot storage is temporarily unavailable: {message}"
            };

        private bool ExecuteUnderNonHardProtection(
            string slotId,
            SlotRecoveryDecision decision,
            Action mutation,
            out SlotTransactionRecoveryResult blockedResult)
        {
            blockedResult = null;
            if (_writeProtection is ISlotVersionedWriteProtection versioned)
            {
                SlotWriteProtection blocking = default(SlotWriteProtection);
                bool executed = versioned.TryExecutePublishTransition(
                    slotId,
                    (isProtected, protection, _) =>
                    {
                        if (isProtected && SlotWriteProtectionGate.IsHardReadOnlyReason(protection.Reason))
                        {
                            blocking = protection;
                            return false;
                        }
                        return true;
                    },
                    mutation);
                if (!executed)
                {
                    blockedResult = new SlotTransactionRecoveryResult
                    {
                        Decision = decision,
                        Success = false,
                        IsReadOnly = true,
                        Error = $"Startup recovery mutation blocked by hard protection ({blocking.Reason}): {blocking.Details}"
                    };
                    return false;
                }
                return true;
            }

            if (_writeProtection.TryGetProtection(slotId, out SlotWriteProtection current) &&
                SlotWriteProtectionGate.IsHardReadOnlyReason(current.Reason))
            {
                blockedResult = new SlotTransactionRecoveryResult
                {
                    Decision = decision,
                    Success = false,
                    IsReadOnly = true,
                    Error = $"Startup recovery mutation blocked by hard protection ({current.Reason}): {current.Details}"
                };
                return false;
            }

            mutation();
            return true;
        }

        private void ClearResolvedProtectionIfUnchanged(
            string slotId,
            bool canClearInitialTransactionGuard,
            long initialProtectionVersion)
        {
            if (!canClearInitialTransactionGuard)
                return;

            if (_writeProtection is ISlotVersionedWriteProtection versioned)
                versioned.ClearIfVersionMatches(slotId, initialProtectionVersion);
            else
                _writeProtection.Clear(slotId);
        }

        public static bool HasUnexpectedArtifacts(
            IReadOnlyList<string> artifacts,
            params string[] knownPaths)
        {
            try
            {
                var known = new HashSet<string>(
                    knownPaths
                        .Where(path => !string.IsNullOrEmpty(path))
                        .Select(Path.GetFullPath),
                    SlotTransactionPaths.PathComparer);
                return artifacts.Any(path => !known.Contains(Path.GetFullPath(path)));
            }
            catch
            {
                return true;
            }
        }

        private bool MatchesSlot(SlotTransactionJournal journal, string slotId)
        {
            if (_options.MatchJournalSlot != null)
                return _options.MatchJournalSlot(journal, slotId);

            return SlotTransactionJournalValidator.MatchesSlotIdentity(journal, slotId);
        }

        private void FinalizeToCleaned(
            ISlotTransactionJournalStore store,
            string livePath,
            SlotTransactionJournal journal,
            string candidatePath,
            string rollbackPath,
            string retainedRollbackPath,
            string supersededRollbackPath)
        {
            bool pending = journal.State < SlotTransactionState.Cleaned;
            bool hasExpectedRollback = !SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256);
            if (pending)
            {
                if (_storage is IExtendedSlotTransactionStorage extended &&
                    _storage.Capabilities.SupportsSingleHandleVerifyAndPersist)
                {
                    var status = extended.TryVerifyAndPersistFile(livePath, journal.CandidateSha256, out Exception transient);
                    if (status == VerifiedFileMutationStatus.TransientUnavailable)
                        throw transient ?? new IOException("Recovered live is temporarily unavailable.");
                    if (status != VerifiedFileMutationStatus.Succeeded)
                        throw new InvalidDataException("Recovered live digest or durability mismatch.");
                }
                else
                {
                    SlotTransactionCoordinator.PersistOrThrow(_storage, livePath);
                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.CandidateSha256))
                        throw new InvalidDataException("Recovered live digest mismatch.");
                }
                if (_storage.PersistDirectoryIfSupported(Path.GetDirectoryName(livePath)).Status == SlotStorageOperationStatus.Failed)
                    throw new IOException("Recovered live directory durability barrier failed.");
            }
            using IDisposable rollbackLease = pending && hasExpectedRollback
                ? SlotTransactionCoordinator.HoldDurableRollback(_storage, rollbackPath, journal.BaseLiveSha256)
                : null;
            if (journal.State < SlotTransactionState.Committed)
            {
                journal.State = SlotTransactionState.Committed;
                journal.LastDurableStep = "StartupCommitted";
                store.Write(journal);
            }

            if (journal.State == SlotTransactionState.Committed)
            {
                if (_options.Profile != null)
                {
                    if (!_options.Profile.CleanupArtifacts(journal, candidatePath, rollbackPath))
                        throw new InvalidDataException("Unable to verify prior transaction artifacts. Cleanup deferred.");
                    journal.State = SlotTransactionState.Cleaned;
                    journal.LastDurableStep = "StartupCleaned";
                    store.Write(journal);
                    return;
                }
                bool hasRollback = !SlotTransactionPaths.IsMissingDigest(journal.RollbackSha256) &&
                                   !string.IsNullOrEmpty(journal.RollbackSha256);

                if (!TryRetireOwnedCandidate(livePath, candidatePath, journal.CandidateSha256) &&
                    !string.IsNullOrEmpty(candidatePath) &&
                    _storage.FileExists(candidatePath) &&
                    hasRollback &&
                    hasExpectedRollback &&
                    VerifiedFileIO.IsSha256Hex(journal.BaseLiveSha256) &&
                    SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.CandidateSha256))
                {
                    // POSIX RENAME_EXCHANGE / RENAME_SWAP crash-before-unlink residue:
                    // live is already verified as published candidate and rollback was durably verified
                    // above by HoldDurableRollback; verify exact BaseLiveSha256 on candidatePath before retiring.
                    TryRetireOwnedCandidate(livePath, candidatePath, journal.BaseLiveSha256);
                }

                // Clean any journaled superseded rollback (Windows prior rollback or POSIX legacy GUID rollback).
                if (!string.IsNullOrEmpty(supersededRollbackPath) &&
                    SlotTransactionPaths.IsValidRollbackFileName(livePath, journal.SupersededRollbackFileName) &&
                    VerifiedFileIO.IsSha256Hex(journal.SupersededRollbackSha256) &&
                    !SlotTransactionCoordinator.AliasesAnyPath(
                        supersededRollbackPath, livePath, store.JournalPath, candidatePath, rollbackPath, retainedRollbackPath))
                {
                    TryRetireOwnedCandidate(livePath, supersededRollbackPath, journal.SupersededRollbackSha256);
                }

                IReadOnlyList<string> remaining = _storage.EnumerateTransactionArtifacts(livePath);
                if (HasUnexpectedArtifacts(
                        remaining,
                        store.JournalPath,
                        hasRollback ? rollbackPath : null,
                        retainedRollbackPath))
                {
                    throw new IOException(
                        "Cannot finalize transaction to Cleaned while unjournaled or unverified artifacts remain.");
                }

                journal.State = SlotTransactionState.Cleaned;
                journal.LastDurableStep = "StartupCleaned";
                store.Write(journal);
            }
        }

        private bool TryRetireOwnedCandidate(string livePath, string candidatePath, string expectedSha256) =>
            SlotTransactionCoordinator.TryRetireOwnedCandidateCore(_storage, livePath, candidatePath, expectedSha256, out _) ==
            VerifiedFileMutationStatus.Succeeded;

        private bool IsCandidateOwnedByTransactionMarker(
            string candidatePath,
            SlotTransactionJournal journal,
            Func<string, SlotTransactionMarker> readMarker)
        {
            if (readMarker == null || string.IsNullOrEmpty(candidatePath))
                return false;
            SlotTransactionMarker marker = SafeReadMarker(candidatePath, readMarker);
            return marker != null &&
                   StringComparer.Ordinal.Equals(marker.TransactionId, journal.TransactionId) &&
                   marker.SlotTransactionSequence == journal.SlotTransactionSequence &&
                   (string.IsNullOrEmpty(marker.BaseLiveSha256) ||
                    SlotTransactionPaths.DigestEquals(marker.BaseLiveSha256, journal.BaseLiveSha256));
        }

        private SlotContentStatus InspectForRecovery(
            string path,
            Func<string, bool> validateSlot,
            out Exception transientCause)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(path))
                return SlotContentStatus.InvalidCorrupt;

            try
            {
                if (_options.InspectSlot != null)
                    return _options.InspectSlot(path);
                return validateSlot(path) ? SlotContentStatus.Valid : SlotContentStatus.InvalidCorrupt;
            }
            catch (Exception ex) when (ex is FileNotFoundException ||
                                       ex is DirectoryNotFoundException ||
                                       IsTransient(ex) ||
                                       VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return SlotContentStatus.TransientUnavailable;
            }
            catch
            {
                return SlotContentStatus.InvalidCorrupt;
            }
        }

        private void ValidateAfterMutationOrThrow(string path, Func<string, bool> validateSlot, string failureMessage)
        {
            SlotContentStatus status = InspectForRecovery(path, validateSlot, out Exception transientCause);
            if (status == SlotContentStatus.Valid)
                return;
            if (status == SlotContentStatus.UnsupportedFutureSchema)
                throw new SlotUnknownSchemaException("Future save schema encountered during recovery verification.");
            if (status == SlotContentStatus.TransientUnavailable && ShouldDeferTransientIo)
                throw transientCause ?? new IOException("Slot storage became temporarily unavailable during recovery validation.");
            throw new InvalidDataException(failureMessage);
        }

        private SlotTransactionMarker SafeReadMarker(
            string path,
            Func<string, SlotTransactionMarker> readMarker)
        {
            if (readMarker == null || string.IsNullOrEmpty(path))
                return null;

            try
            {
                return readMarker(path);
            }
            catch (Exception error) when (IsTransient(error))
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private void ArchiveAndRetireCompletedEvidence(
            string slotId,
            string livePath,
            string journalPath,
            IReadOnlyList<string> artifacts,
            string expectedLiveSha256)
        {
            if (!_storage.FileExists(livePath))
                throw new FileNotFoundException("Completed transaction live disappeared.", livePath);
            if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), expectedLiveSha256))
                throw new SlotConflictException("Completed transaction live changed before evidence archive.");

            string safeSlotToken = SlotTransactionPaths.SanitizeToken(slotId, nameof(slotId));
            string liveDirectory = Path.GetDirectoryName(livePath) ?? string.Empty;
            string recoveryRoot = Path.Combine(liveDirectory, SlotTransactionPaths.RecoveryDirectoryName);
            string evidenceDirectory = Path.Combine(
                recoveryRoot,
                $"{safeSlotToken}_CompletedTransaction_{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(SlotTransactionPaths.ToFileAccessPath(evidenceDirectory));

            StringComparer pathComparer = SlotTransactionPaths.PathComparer;
            string fullJournalPath = Path.GetFullPath(journalPath);
            var activeArtifacts = artifacts
                .Where(path => !string.IsNullOrEmpty(path))
                .Select(Path.GetFullPath)
                .Distinct(pathComparer)
                .ToList();
            if (!activeArtifacts.Contains(fullJournalPath, pathComparer))
                activeArtifacts.Add(fullJournalPath);

            var evidence = new List<string>(activeArtifacts.Count + 1) { livePath };
            evidence.AddRange(activeArtifacts);
            foreach (string sourcePath in evidence)
            {
                if (!_storage.FileExists(sourcePath))
                    throw new FileNotFoundException(
                        "Completed transaction evidence disappeared before archive.",
                        sourcePath);

                string destinationPath = Path.Combine(evidenceDirectory, Path.GetFileName(sourcePath));
                string accessSource = SlotTransactionPaths.ToFileAccessPath(sourcePath);
                string accessDest = SlotTransactionPaths.ToFileAccessPath(destinationPath);
                try
                {
                    File.Copy(accessSource, accessDest, overwrite: false);
                }
                catch (IOException exception) when (File.Exists(accessDest))
                {
                    if (!SlotTransactionPaths.DigestEquals(
                            _storage.ComputeSha256(sourcePath),
                            _storage.ComputeSha256(destinationPath)))
                    {
                        throw new IOException(
                            "Completed transaction evidence destination conflicts with the source.",
                            exception);
                    }
                }

                SlotStorageOperationResult persisted = _storage.PersistFile(destinationPath);
                if (!persisted.Success)
                {
                    throw new IOException(
                        $"Completed transaction evidence durability barrier failed: {persisted.Error}",
                        persisted.Cause);
                }

                if (!SlotTransactionPaths.DigestEquals(
                        _storage.ComputeSha256(sourcePath),
                        _storage.ComputeSha256(destinationPath)))
                {
                    throw new IOException("Completed transaction evidence digest verification failed.");
                }
            }

            SlotStorageOperationResult evidenceDirPersisted = _storage.PersistDirectoryIfSupported(evidenceDirectory);
            if (evidenceDirPersisted.Status == SlotStorageOperationStatus.Failed)
            {
                throw new IOException(
                    $"Completed transaction evidence directory barrier failed: {evidenceDirPersisted.Error}",
                    evidenceDirPersisted.Cause);
            }

            if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), expectedLiveSha256))
                throw new SlotConflictException("Completed transaction live changed during evidence archive.");

            foreach (string artifact in activeArtifacts.Where(path => !pathComparer.Equals(path, fullJournalPath)))
                _storage.DeleteFile(artifact);

            if (_storage.EnumerateTransactionArtifacts(livePath).Any(path =>
                    !pathComparer.Equals(Path.GetFullPath(path), fullJournalPath)))
            {
                throw new IOException("Completed transaction artifacts could not be retired before the journal.");
            }

            _storage.DeleteFile(fullJournalPath);
            if (_storage.EnumerateTransactionArtifacts(livePath).Count > 0)
                throw new IOException("Completed transaction evidence could not be retired after archive.");

            TryPruneCompletedEvidence(recoveryRoot, safeSlotToken);
        }

        private void TryPruneCompletedEvidence(string recoveryRoot, string safeSlotToken)
        {
            try
            {
                string accessRoot = SlotTransactionPaths.ToFileAccessPath(recoveryRoot);
                if (!Directory.Exists(accessRoot))
                    return;

                int keep = Math.Max(0, _options.CompletedEvidenceRetentionCount);
                DirectoryInfo[] directories = new DirectoryInfo(accessRoot)
                    .GetDirectories($"{safeSlotToken}_CompletedTransaction_*", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(directory => directory.LastWriteTimeUtc)
                    .ThenByDescending(directory => directory.Name, StringComparer.Ordinal)
                    .ToArray();

                foreach (DirectoryInfo directory in directories.Skip(keep))
                    directory.Delete(recursive: true);
            }
            catch
            {
                // Retention cleanup is best effort once active evidence is archived and retired.
            }
        }

        private static SlotTransactionRecoveryResult Success(SlotRecoveryDecision decision) =>
            new SlotTransactionRecoveryResult
            {
                Decision = decision,
                Success = true
            };

        private SlotTransactionRecoveryResult ProtectUnknownSchema(
            string slotId,
            string reason,
            SlotRecoveryDecision decision = null)
        {
            SlotWriteProtectionGate.ProtectUnknownSchema(_writeProtection, slotId, reason);
            return new SlotTransactionRecoveryResult
            {
                Decision = decision ?? new SlotRecoveryDecision
                {
                    Action = SlotRecoveryAction.ProtectReadOnly,
                    Reason = reason
                },
                IsReadOnly = true,
                Error = reason
            };
        }

        private SlotTransactionRecoveryResult Protect(
            string slotId,
            string reason,
            SlotRecoveryDecision decision = null)
        {
            _writeProtection.Protect(
                slotId,
                SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                reason);
            return new SlotTransactionRecoveryResult
            {
                Decision = decision ?? new SlotRecoveryDecision
                {
                    Action = SlotRecoveryAction.ProtectReadOnly,
                    Reason = reason
                },
                IsReadOnly = true,
                Error = reason
            };
        }
    }
}
