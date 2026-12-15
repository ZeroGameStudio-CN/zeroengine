using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    public sealed class SlotTransactionCoordinator
    {
        private readonly object _gatesLock = new object();
        private readonly Dictionary<string, object> _slotGates =
            new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly ISlotTransactionStorage _storage;
        private readonly ISlotWriteProtection _writeProtection;

        public SlotTransactionCoordinator(
            ISlotTransactionStorage storage,
            ISlotWriteProtection writeProtection = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _writeProtection = writeProtection ?? new SlotWriteProtectionGate();
        }

        public ISlotWriteProtection WriteProtection => _writeProtection;

        public SlotTransactionResult Execute(SlotTransactionRequest request)
        {
            string requestError = ValidateRequest(request);
            if (requestError != null)
                return Failed(SlotTransactionStatus.Failed, requestError);
            if (!TryAuthorizeWriteGuard(
                    request,
                    out bool hadAuthorizedProtection,
                    out long authorizedProtectionVersion,
                    out string guardError))
            {
                return Failed(SlotTransactionStatus.ReadOnly, guardError);
            }
            if (!_storage.Capabilities.TransactionWriterEnabled)
                return Failed(SlotTransactionStatus.Deferred, _storage.Capabilities.DisabledReason);

            object gate = GetGate(request.SlotId);
            if (!Monitor.TryEnter(gate))
                return Failed(SlotTransactionStatus.Busy, "Another slot transaction is active.");

            try
            {
                return ExecuteLocked(request, hadAuthorizedProtection, authorizedProtectionVersion);
            }
            finally
            {
                Monitor.Exit(gate);
            }
        }

        private bool TryAuthorizeWriteGuard(
            SlotTransactionRequest request,
            out bool hadAuthorizedProtection,
            out long authorizedProtectionVersion,
            out string error)
        {
            hadAuthorizedProtection = false;
            authorizedProtectionVersion = 0L;
            error = null;

            bool isProtected;
            SlotWriteProtection protection;
            if (_writeProtection is ISlotVersionedWriteProtection versioned)
            {
                isProtected = versioned.TryGetProtectionWithVersion(
                    request.SlotId,
                    out protection,
                    out authorizedProtectionVersion);
            }
            else
            {
                isProtected = _writeProtection.TryGetProtection(request.SlotId, out protection);
            }

            if (!isProtected)
                return true;

            if (SlotWriteProtectionGate.IsHardReadOnlyReason(protection.Reason))
            {
                error = $"The slot is hard-protected ({protection.Reason}): {protection.Details}";
                return false;
            }

            if (!request.AllowProtectedSlotWrite)
            {
                error = "The slot is protected read-only.";
                return false;
            }

            hadAuthorizedProtection = true;
            return true;
        }

        private bool ValidateWriteGuardStillAuthorized(
            SlotTransactionRequest request,
            bool hadAuthorizedProtection,
            long authorizedProtectionVersion,
            out string error)
        {
            error = null;
            if (_writeProtection is ISlotVersionedWriteProtection versioned)
            {
                bool isProtected = versioned.TryGetProtectionWithVersion(
                    request.SlotId,
                    out SlotWriteProtection current,
                    out long currentVersion);
                return ValidateVersionedGuardState(
                    request,
                    isProtected,
                    current,
                    currentVersion,
                    hadAuthorizedProtection,
                    authorizedProtectionVersion,
                    out error);
            }

            if (_writeProtection.TryGetProtection(request.SlotId, out SlotWriteProtection unversioned))
            {
                if (SlotWriteProtectionGate.IsHardReadOnlyReason(unversioned.Reason))
                {
                    error = $"The slot became hard-protected ({unversioned.Reason}) before publish.";
                    return false;
                }
                if (!request.AllowProtectedSlotWrite)
                {
                    error = $"The slot became protected ({unversioned.Reason}) before publish.";
                    return false;
                }
            }

            return true;
        }

        private static bool ValidateVersionedGuardState(
            SlotTransactionRequest request,
            bool isProtected,
            SlotWriteProtection current,
            long currentVersion,
            bool hadAuthorizedProtection,
            long authorizedProtectionVersion,
            out string error)
        {
            error = null;
            if (currentVersion != authorizedProtectionVersion || isProtected != hadAuthorizedProtection)
            {
                error = isProtected
                    ? $"Slot write protection changed ({current.Reason}) after transaction authorization."
                    : "Slot write protection state changed (Protect->Clear ABA) after transaction authorization.";
                return false;
            }

            if (!isProtected)
                return true;

            if (SlotWriteProtectionGate.IsHardReadOnlyReason(current.Reason))
            {
                error = $"The slot became hard-protected ({current.Reason}) before publish.";
                return false;
            }

            if (!request.AllowProtectedSlotWrite)
            {
                error = $"The slot became protected ({current.Reason}) before publish.";
                return false;
            }

            return true;
        }

        private SlotTransactionResult ExecuteLocked(
            SlotTransactionRequest request,
            bool hadAuthorizedProtection,
            long authorizedProtectionVersion)
        {
            if (!ValidateWriteGuardStillAuthorized(
                    request,
                    hadAuthorizedProtection,
                    authorizedProtectionVersion,
                    out string lockedGuardError))
            {
                return Failed(SlotTransactionStatus.ReadOnly, lockedGuardError);
            }

            var journalStore = new SlotTransactionJournalStore(request.LivePath, _storage);
            SlotTransactionJournal previous;
            try
            {
                previous = journalStore.Read();
            }
            catch (Exception exception)
            {
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    $"Transaction journal is unreadable: {exception.Message}");
                return Failed(SlotTransactionStatus.ReadOnly, exception.Message, cause: exception);
            }

            if (previous != null && !MatchesJournalSlot(previous, request.SlotId, request.LegacySlotIndex))
            {
                const string mismatchReason = "Existing transaction journal does not match target SlotId.";
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    mismatchReason);
                return Failed(SlotTransactionStatus.ReadOnly, mismatchReason);
            }

            if (previous != null &&
                !SlotTransactionJournalValidator.IsValidForRecovery(
                    previous,
                    requireIdentityAndSequence: true,
                    out string invalidPrevReason))
            {
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    invalidPrevReason);
                return Failed(SlotTransactionStatus.ReadOnly, invalidPrevReason);
            }

            if (previous != null &&
                !SlotTransactionJournalValidator.ValidateArtifactFileRoles(
                    request.LivePath,
                    previous,
                    out string invalidPrevRole))
            {
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    invalidPrevRole);
                return Failed(SlotTransactionStatus.ReadOnly, invalidPrevRole);
            }

            IReadOnlyList<string> existingArtifacts;
            try
            {
                existingArtifacts = _storage.EnumerateTransactionArtifacts(request.LivePath);
            }
            catch (Exception exception)
            {
                return Failed(
                    SlotTransactionStatus.Failed,
                    $"Transaction artifacts could not be enumerated: {exception.Message}",
                    cause: exception);
            }

            if (previous == null && existingArtifacts.Count > 0)
            {
                const string reason = "Transaction artifacts exist without a readable authoritative journal.";
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    reason);
                return Failed(SlotTransactionStatus.ReadOnly, reason);
            }

            if (previous != null && !SlotTransactionJournalValidator.IsTerminalState(previous.State))
            {
                return Failed(
                    SlotTransactionStatus.Deferred,
                    $"Transaction {previous.TransactionId} is still {previous.State}; startup recovery is required.");
            }

            if (previous != null)
            {
                string prevCandidateKnown = null;
                string prevRollbackKnown = null;
                string prevRetainedKnown = null;
                string prevSupersededKnown = null;
                try
                {
                    if (previous.State == SlotTransactionState.Aborted ||
                        previous.State == SlotTransactionState.RolledBack)
                    {
                        prevCandidateKnown = SlotTransactionPaths.ResolveSibling(request.LivePath, previous.CandidateFileName);
                    }
                    prevRollbackKnown = SlotTransactionPaths.ResolveSibling(request.LivePath, previous.RollbackFileName);
                    prevRetainedKnown = SlotTransactionPaths.ResolveSibling(request.LivePath, previous.RetainedRollbackFileName);
                    if (previous.State != SlotTransactionState.Cleaned)
                        prevSupersededKnown = SlotTransactionPaths.ResolveSibling(request.LivePath, previous.SupersededRollbackFileName);
                }
                catch (Exception ex)
                {
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"Invalid previous journal artifact path: {ex.Message}");
                    return Failed(SlotTransactionStatus.ReadOnly, ex.Message, cause: ex);
                }

                if (SlotTransactionRecovery.HasUnexpectedArtifacts(
                        existingArtifacts,
                        journalStore.JournalPath,
                        prevCandidateKnown,
                        prevRollbackKnown,
                        prevRetainedKnown,
                        prevSupersededKnown))
                {
                    const string unexpectedReason = "Unexpected unjournaled transaction artifacts exist for slot.";
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        unexpectedReason);
                    return Failed(SlotTransactionStatus.ReadOnly, unexpectedReason);
                }

                // Never overwrite the last journal describing a prior aborted/rolled-back candidate
                // while that candidate still exists on disk: either retire it with a proven digest now,
                // defer if transiently unavailable, or protect ReadOnly if digest evidence is missing.
                if (!string.IsNullOrEmpty(prevCandidateKnown) &&
                    !TryEnsurePriorTerminalCandidateRetired(
                        request.LivePath,
                        journalStore.JournalPath,
                        previous,
                        prevCandidateKnown,
                        prevRollbackKnown,
                        prevRetainedKnown,
                        out SlotTransactionStatus prevCandBlockStatus,
                        out string prevCandBlockError,
                        out Exception prevCandBlockCause))
                {
                    if (prevCandBlockStatus == SlotTransactionStatus.ReadOnly)
                    {
                        _writeProtection.Protect(
                            request.SlotId,
                            SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                            prevCandBlockError);
                    }
                    return Failed(prevCandBlockStatus, prevCandBlockError, cause: prevCandBlockCause);
                }
            }

            long liveSequence;
            try
            {
                liveSequence = request.ReadLiveTransactionSequence?.Invoke(request.LivePath) ?? 0L;
            }
            catch (Exception exception)
            {
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    $"Live transaction marker is unreadable: {exception.Message}");
                return Failed(SlotTransactionStatus.ReadOnly, exception.Message, cause: exception);
            }

            long highestSequence = Math.Max(
                Math.Max(request.MinimumTransactionSequence, previous?.SlotTransactionSequence ?? 0L),
                liveSequence);
            if (highestSequence < 0L || highestSequence == long.MaxValue)
            {
                return Failed(
                    SlotTransactionStatus.Failed,
                    $"Transaction sequence cannot advance safely from {highestSequence}.");
            }

            string baseSha;
            try
            {
                baseSha = _storage.ComputeSha256(request.LivePath);
            }
            catch (Exception exception)
            {
                return Failed(
                    SlotTransactionStatus.Failed,
                    $"Canonical live slot digest could not be computed: {exception.Message}",
                    cause: exception);
            }

            var extendedStorage = _storage as IExtendedSlotTransactionStorage;
            bool useBoundedPosixRollback =
                extendedStorage != null && !extendedStorage.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename;

            string transactionId = Guid.NewGuid().ToString("N");
            long sequence = highestSequence + 1L;
            string candidatePath = SlotTransactionPaths.Candidate(request.LivePath, transactionId);
            string rollbackPath = useBoundedPosixRollback
                ? SlotTransactionPaths.Rollback(request.LivePath, SlotTransactionPaths.PosixRollbackSlotToken(sequence))
                : SlotTransactionPaths.Rollback(request.LivePath, transactionId);

            string expectedRotatedRollbackSha = null;
            string retainedRollbackFileName = null;
            string retainedRollbackSha = null;
            string supersededRollbackFileName = null;
            string supersededRollbackSha = null;
            if (useBoundedPosixRollback)
            {
                if (!TryResolveBoundedPosixRollbackPlan(
                        request.LivePath,
                        previous,
                        rollbackPath,
                        out expectedRotatedRollbackSha,
                        out retainedRollbackFileName,
                        out retainedRollbackSha,
                        out supersededRollbackFileName,
                        out supersededRollbackSha,
                        out bool isTransientRollbackFailure,
                        out string rollbackPlanError,
                        out Exception rollbackPlanCause))
                {
                    if (isTransientRollbackFailure)
                    {
                        return Failed(SlotTransactionStatus.Deferred, rollbackPlanError, cause: rollbackPlanCause);
                    }

                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        rollbackPlanError);
                    return Failed(SlotTransactionStatus.ReadOnly, rollbackPlanError, cause: rollbackPlanCause);
                }
            }
            else if (previous != null && !SlotTransactionPaths.IsMissingDigest(baseSha))
            {
                if (!TryResolveWindowsSupersededRollback(
                        request.LivePath,
                        previous,
                        rollbackPath,
                        out supersededRollbackFileName,
                        out supersededRollbackSha,
                        out bool isTransientWinRbFailure,
                        out string winRbError,
                        out Exception winRbCause))
                {
                    if (isTransientWinRbFailure)
                        return Failed(SlotTransactionStatus.Deferred, winRbError, cause: winRbCause);

                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        winRbError);
                    return Failed(SlotTransactionStatus.ReadOnly, winRbError, cause: winRbCause);
                }
            }

            var journal = new SlotTransactionJournal
            {
                SlotId = request.SlotId,
                SlotIndex = request.LegacySlotIndex,
                TransactionId = transactionId,
                SlotTransactionSequence = sequence,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = request.TargetSaveSchemaVersion,
                MetadataTag = request.MetadataTag,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candidatePath),
                RollbackFileName = Path.GetFileName(rollbackPath),
                ExpectedRotatedRollbackSha256 = expectedRotatedRollbackSha,
                RetainedRollbackFileName = retainedRollbackFileName,
                RetainedRollbackSha256 = retainedRollbackSha,
                SupersededRollbackFileName = supersededRollbackFileName,
                SupersededRollbackSha256 = supersededRollbackSha
            };
            bool publishingStarted = false;
            bool replaceAttempted = false;
            bool committedDurably = false;

            try
            {
                journalStore.Write(journal);
                request.AfterPrepared?.Invoke(journal.Copy());
                _storage.CreateCandidateFromLive(request.LivePath, candidatePath);

                var marker = new SlotTransactionMarker
                {
                    SlotId = request.SlotId,
                    SlotIndex = request.LegacySlotIndex,
                    TransactionId = transactionId,
                    SlotTransactionSequence = sequence,
                    BaseLiveSha256 = baseSha,
                    SaveSchemaVersion = request.TargetSaveSchemaVersion,
                    MetadataTag = request.MetadataTag
                };
                request.WriteCandidate(candidatePath, marker);

                SlotStorageOperationResult candidatePersisted = _storage.PersistFile(candidatePath);
                if (!candidatePersisted.Success)
                {
                    throw new IOException(
                        $"Candidate durability barrier failed: {candidatePersisted.Error}",
                        candidatePersisted.Cause);
                }

                journal.CandidateSha256 = _storage.ComputeSha256(candidatePath);
                journal.State = SlotTransactionState.CandidateWritten;
                journal.LastDurableStep = "CandidateWritten";
                journalStore.Write(journal);

                if (!request.ValidateSlot(candidatePath))
                    throw new InvalidDataException("Candidate readback validation failed.");

                journal.State = SlotTransactionState.CandidateValidated;
                journal.LastDurableStep = "CandidateValidated";
                journalStore.Write(journal);

                string currentLiveSha = _storage.ComputeSha256(request.LivePath);
                if (!SlotTransactionPaths.DigestEquals(currentLiveSha, baseSha))
                    throw new IOException("Canonical live changed after candidate creation (stale writer conflict).");

                EnterPublishingGuarded(
                    request,
                    journalStore,
                    journal,
                    baseSha,
                    hadAuthorizedProtection,
                    authorizedProtectionVersion,
                    ref publishingStarted);

                request.BeforePublish?.Invoke(journal.Copy());

                // Re-verify write protection and canonical live after BeforePublish so an external
                // write or newly raised protection cannot be overwritten or deleted by compensation.
                if (!ValidateWriteGuardStillAuthorized(
                        request,
                        hadAuthorizedProtection,
                        authorizedProtectionVersion,
                        out string postHookGuardError))
                {
                    throw new SlotProtectionBlockedException(postHookGuardError);
                }

                string preReplaceLiveSha = _storage.ComputeSha256(request.LivePath);
                if (!SlotTransactionPaths.DigestEquals(preReplaceLiveSha, baseSha))
                    throw new IOException("Canonical live changed before atomic replacement (stale writer conflict).");

                bool baseMissing = SlotTransactionPaths.IsMissingDigest(baseSha);
                string publishRollbackPath = baseMissing ? null : rollbackPath;
                replaceAttempted = true;
                if (extendedStorage != null)
                {
                    if (baseMissing)
                    {
                        extendedStorage.PublishCandidate(
                            candidatePath,
                            request.LivePath,
                            null,
                            SlotPublishMode.CreateOnly);
                    }
                    else
                    {
                        extendedStorage.PublishCandidate(
                            candidatePath,
                            request.LivePath,
                            publishRollbackPath,
                            SlotPublishMode.ReplaceWithBoundedBackup,
                            expectedExistingRollbackSha256: expectedRotatedRollbackSha,
                            expectedLiveSha256: baseSha);
                    }
                }
                else
                {
                    _storage.ReplaceLiveWithBackup(candidatePath, request.LivePath, publishRollbackPath);
                }

                SlotStorageOperationResult livePersisted = _storage.PersistFile(request.LivePath);
                if (!livePersisted.Success)
                {
                    throw new IOException(
                        $"Live durability barrier failed: {livePersisted.Error}",
                        livePersisted.Cause);
                }

                SlotStorageOperationResult dirPersisted =
                    _storage.PersistDirectoryIfSupported(Path.GetDirectoryName(request.LivePath));
                if (dirPersisted.Status == SlotStorageOperationStatus.Failed)
                {
                    throw new IOException(
                        $"Live directory durability barrier failed: {dirPersisted.Error}",
                        dirPersisted.Cause);
                }

                string publishedSha = _storage.ComputeSha256(request.LivePath);
                if (!SlotTransactionPaths.DigestEquals(publishedSha, journal.CandidateSha256) ||
                    !request.ValidateSlot(request.LivePath))
                {
                    throw new InvalidDataException("Published live failed digest or content validation.");
                }

                bool hasRollback = !SlotTransactionPaths.IsMissingDigest(journal.RollbackSha256);
                if (hasRollback)
                {
                    if (extendedStorage != null)
                    {
                        VerifiedFileMutationStatus rbVerify = extendedStorage.TryVerifyAndPersistFile(
                            rollbackPath,
                            journal.RollbackSha256,
                            out Exception rbTransient);
                        if (rbVerify == VerifiedFileMutationStatus.TransientUnavailable)
                            throw rbTransient ?? new IOException("Published rollback verification transiently unavailable.");
                        if (rbVerify != VerifiedFileMutationStatus.Succeeded)
                            throw new InvalidDataException("Published rollback does not match the previous slot.");
                    }
                    else if (!SlotTransactionPaths.DigestEquals(
                                 _storage.ComputeSha256(rollbackPath),
                                 journal.RollbackSha256))
                    {
                        throw new InvalidDataException("Published rollback does not match the previous slot.");
                    }
                }

                request.BeforeCommit?.Invoke(journal.Copy());

                journal.State = SlotTransactionState.Committed;
                journal.LastDurableStep = "Committed";
                journalStore.Write(journal);
                committedDurably = true;

                // Clean proven-owned superseded artifacts BEFORE transitioning Committed -> Cleaned
                // so a Cleaned journal never falsely claims cleanup completed when unexpected artifacts remain.
                bool cleanedAll = CleanupSupersededArtifacts(
                    request.LivePath,
                    journalStore.JournalPath,
                    journal,
                    previous,
                    candidatePath,
                    rollbackPath,
                    hasRollback,
                    useBoundedPosixRollback);

                if (cleanedAll)
                {
                    try
                    {
                        var cleanedJournal = journal.Copy();
                        cleanedJournal.State = SlotTransactionState.Cleaned;
                        cleanedJournal.LastDurableStep = "Cleaned";
                        journalStore.Write(cleanedJournal);
                        journal = cleanedJournal;
                    }
                    catch
                    {
                        // Live is durably committed; retain Committed journal for startup cleanup replay.
                    }
                }

                if (hadAuthorizedProtection)
                {
                    if (_writeProtection is ISlotVersionedWriteProtection versioned)
                        versioned.ClearIfVersionMatches(request.SlotId, authorizedProtectionVersion);
                    else
                        _writeProtection.Clear(request.SlotId);
                }

                return new SlotTransactionResult
                {
                    Status = SlotTransactionStatus.Committed,
                    Journal = journal.Copy()
                };
            }
            catch (SlotProtectionBlockedException blocked)
            {
                if (TryCaptureAbortedCandidateState(journal, candidatePath))
                {
                    TryTerminate(
                        journalStore,
                        journal,
                        SlotTransactionState.Aborted,
                        blocked.Message);
                    TryRetireOwnedCandidate(request.LivePath, candidatePath, journal.CandidateSha256);
                }
                return Failed(SlotTransactionStatus.ReadOnly, blocked.Message, journal, blocked);
            }
            catch (Exception exception)
            {
                if (committedDurably)
                {
                    return new SlotTransactionResult
                    {
                        Status = SlotTransactionStatus.Committed,
                        Journal = journal.Copy()
                    };
                }

                if (!publishingStarted || !replaceAttempted)
                {
                    string liveNow = SafeComputeSha256(request.LivePath);
                    if (SlotTransactionPaths.DigestEquals(liveNow, journal.BaseLiveSha256))
                    {
                        if (TryCaptureAbortedCandidateState(journal, candidatePath))
                        {
                            TryTerminate(journalStore, journal, SlotTransactionState.Aborted, exception.Message);
                            TryRetireOwnedCandidate(request.LivePath, candidatePath, journal.CandidateSha256);
                        }
                        return Failed(SlotTransactionStatus.Deferred, exception.Message, journal, exception);
                    }

                    if (!publishingStarted)
                    {
                        if (TryCaptureAbortedCandidateState(journal, candidatePath))
                        {
                            TryTerminate(journalStore, journal, SlotTransactionState.Aborted, exception.Message);
                            TryRetireOwnedCandidate(request.LivePath, candidatePath, journal.CandidateSha256);
                        }
                        return Failed(SlotTransactionStatus.Deferred, exception.Message, journal, exception);
                    }

                    // Publishing journal was written before replacement ran, and an external writer
                    // replaced live. Do NOT delete or roll back foreign data; protect for arbitration.
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"External live change detected during Publishing before replacement: {exception.Message}");
                    return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
                }

                // Re-read authoritative disk state (journal + live + rollback) before deciding
                // between returning Committed, compensating to base, or protecting ReadOnly.
                if (!TryReadDiskJournal(journalStore, out SlotTransactionJournal diskJournal, out Exception journalReadEx))
                {
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"Transaction journal became unreadable after publish failure: {journalReadEx?.Message ?? exception.Message}");
                    return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
                }

                // After replaceAttempted=true, authoritative journal MUST exist and match this transaction.
                // Missing journal or mismatched TransactionId forbids automatic rollback/compensation.
                if (diskJournal == null)
                {
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"Authoritative transaction journal disappeared after publish attempt ({journal.TransactionId}); refusing automatic compensation.");
                    return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
                }

                if (!StringComparer.Ordinal.Equals(diskJournal.TransactionId, journal.TransactionId))
                {
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"Disk journal TransactionId changed during publish (expected {journal.TransactionId}, observed {diskJournal.TransactionId}).");
                    return Failed(SlotTransactionStatus.ReadOnly, exception.Message, diskJournal, exception);
                }

                string diskLiveSha = SafeComputeSha256(request.LivePath);
                if (diskJournal != null &&
                    (diskJournal.State == SlotTransactionState.Committed ||
                     diskJournal.State == SlotTransactionState.Cleaned))
                {
                    if (!string.IsNullOrEmpty(diskLiveSha) &&
                        SlotTransactionPaths.DigestEquals(diskLiveSha, journal.CandidateSha256))
                    {
                        bool barriersConfirmed =
                            _storage.PersistFile(request.LivePath).Success &&
                            _storage.PersistDirectoryIfSupported(Path.GetDirectoryName(request.LivePath)).Status != SlotStorageOperationStatus.Failed &&
                            _storage.PersistFile(journalStore.JournalPath).Success;
                        if (barriersConfirmed)
                        {
                            return new SlotTransactionResult
                            {
                                Status = SlotTransactionStatus.Committed,
                                Journal = diskJournal.Copy()
                            };
                        }

                        // Live is committed on disk but durability barrier could not be re-confirmed;
                        // do NOT roll back committed live and do NOT falsely report success.
                        return Failed(
                            SlotTransactionStatus.Deferred,
                            $"Commit durability barrier could not be confirmed: {exception.Message}",
                            diskJournal,
                            exception);
                    }

                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"Disk journal already reached {diskJournal.State} but live no longer matches candidate: {exception.Message}");
                    return Failed(SlotTransactionStatus.ReadOnly, exception.Message, diskJournal, exception);
                }

                bool baseRestored = TryRestoreBase(
                    request,
                    journalStore,
                    journal,
                    rollbackPath,
                    transactionId);
                if (baseRestored)
                {
                    TryTerminate(
                        journalStore,
                        journal,
                        SlotTransactionState.RolledBack,
                        exception.Message);
                    TryRetireOwnedCandidate(request.LivePath, candidatePath, journal.CandidateSha256);
                    return Failed(SlotTransactionStatus.Deferred, exception.Message, journal, exception);
                }

                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    $"Transaction {transactionId} failed during publish: {exception.Message}");
                return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
            }
        }

        private bool TryResolveWindowsSupersededRollback(
            string livePath,
            SlotTransactionJournal previous,
            string currentRollbackPath,
            out string supersededRollbackFileName,
            out string supersededRollbackSha,
            out bool isTransientFailure,
            out string error,
            out Exception cause)
        {
            supersededRollbackFileName = null;
            supersededRollbackSha = null;
            isTransientFailure = false;
            error = null;
            cause = null;

            var trustedByName = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!TryValidatePriorTrustedRollback(
                    livePath,
                    previous.RollbackFileName,
                    previous.RollbackSha256,
                    previous.BaseLiveSha256,
                    previous.ExpectedRotatedRollbackSha256,
                    previous.State,
                    trustedByName,
                    out isTransientFailure,
                    out error,
                    out cause))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(previous.RetainedRollbackFileName) &&
                !trustedByName.ContainsKey(previous.RetainedRollbackFileName))
            {
                if (!TryValidateSingleRetainedRollback(
                        livePath,
                        previous.RetainedRollbackFileName,
                        previous.RetainedRollbackSha256,
                        trustedByName,
                        out isTransientFailure,
                        out error,
                        out cause))
                {
                    return false;
                }
            }

            // Inherit any still-present superseded rollback from an earlier Aborted/RolledBack transaction
            // so overwriting the previous journal never strands cleanup evidence.
            if (!string.IsNullOrEmpty(previous.SupersededRollbackFileName) &&
                !trustedByName.ContainsKey(previous.SupersededRollbackFileName))
            {
                if (!TryValidateSingleRetainedRollback(
                        livePath,
                        previous.SupersededRollbackFileName,
                        previous.SupersededRollbackSha256,
                        trustedByName,
                        out isTransientFailure,
                        out error,
                        out cause))
                {
                    return false;
                }
            }

            string currentName = Path.GetFileName(currentRollbackPath);
            trustedByName.Remove(currentName);

            if (trustedByName.Count > 1)
            {
                // Retire extra retained rollback cleanly if possible before overwriting previous journal.
                var entries = new List<KeyValuePair<string, string>>(trustedByName);
                for (int i = 1; i < entries.Count; i++)
                {
                    string extraPath = SlotTransactionPaths.ResolveSibling(livePath, entries[i].Key);
                    if (!TryDeleteVerifiedArtifact(extraPath, entries[i].Value))
                    {
                        error = $"Multiple prior rollback files exist and extra rollback '{entries[i].Key}' could not be retired.";
                        return false;
                    }
                    trustedByName.Remove(entries[i].Key);
                }
            }

            foreach (KeyValuePair<string, string> entry in trustedByName)
            {
                supersededRollbackFileName = entry.Key;
                supersededRollbackSha = entry.Value;
                break;
            }

            return true;
        }

        private bool TryValidateSingleRetainedRollback(
            string livePath,
            string fileName,
            string expectedSha,
            Dictionary<string, string> trustedByName,
            out bool isTransientFailure,
            out string error,
            out Exception cause)
        {
            isTransientFailure = false;
            error = null;
            cause = null;

            if (!SlotTransactionPaths.IsValidRollbackFileName(livePath, fileName))
            {
                error = $"Prior rollback file name '{fileName}' does not match slot rollback role.";
                return false;
            }

            if (!VerifiedFileIO.IsSha256Hex(expectedSha))
            {
                error = $"Prior retained rollback '{fileName}' lacks a valid journaled SHA-256.";
                return false;
            }

            string path = SlotTransactionPaths.ResolveSibling(livePath, fileName);
            try
            {
                string actualSha = _storage.ComputeSha256(path);
                if (!SlotTransactionPaths.IsMissingDigest(actualSha))
                {
                    if (!SlotTransactionPaths.DigestEquals(actualSha, expectedSha))
                    {
                        error = $"Prior retained rollback '{fileName}' digest mismatched journaled SHA.";
                        return false;
                    }
                    trustedByName[fileName] = expectedSha;
                }
                return true;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                isTransientFailure = true;
                error = $"Prior retained rollback '{fileName}' is transiently unavailable: {ex.Message}";
                cause = ex;
                return false;
            }
        }

        private bool TryResolveBoundedPosixRollbackPlan(
            string livePath,
            SlotTransactionJournal previous,
            string targetRollbackPath,
            out string expectedRotatedRollbackSha,
            out string retainedRollbackFileName,
            out string retainedRollbackSha,
            out string supersededRollbackFileName,
            out string supersededRollbackSha,
            out bool isTransientFailure,
            out string error,
            out Exception cause)
        {
            expectedRotatedRollbackSha = null;
            retainedRollbackFileName = null;
            retainedRollbackSha = null;
            supersededRollbackFileName = null;
            supersededRollbackSha = null;
            isTransientFailure = false;
            error = null;
            cause = null;

            var trustedByName = new Dictionary<string, string>(StringComparer.Ordinal);
            if (previous != null)
            {
                if (!TryValidatePriorTrustedRollback(
                        livePath,
                        previous.RollbackFileName,
                        previous.RollbackSha256,
                        previous.BaseLiveSha256,
                        previous.ExpectedRotatedRollbackSha256,
                        previous.State,
                        trustedByName,
                        out isTransientFailure,
                        out error,
                        out cause))
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(previous.RetainedRollbackFileName))
                {
                    if (!TryValidateSingleRetainedRollback(
                            livePath,
                            previous.RetainedRollbackFileName,
                            previous.RetainedRollbackSha256,
                            trustedByName,
                            out isTransientFailure,
                            out error,
                            out cause))
                    {
                        return false;
                    }
                }

                // Inherit any still-present superseded legacy rollback if prior transaction aborted before retiring it.
                if (!string.IsNullOrEmpty(previous.SupersededRollbackFileName) &&
                    !trustedByName.ContainsKey(previous.SupersededRollbackFileName))
                {
                    if (!TryValidateSingleRetainedRollback(
                            livePath,
                            previous.SupersededRollbackFileName,
                            previous.SupersededRollbackSha256,
                            trustedByName,
                            out isTransientFailure,
                            out error,
                            out cause))
                    {
                        return false;
                    }
                }
            }

            string targetName = Path.GetFileName(targetRollbackPath);
            if (trustedByName.TryGetValue(targetName, out string trustedTargetSha))
            {
                expectedRotatedRollbackSha = trustedTargetSha;
                trustedByName.Remove(targetName);
            }
            else
            {
                try
                {
                    string actualTargetSha = _storage.ComputeSha256(targetRollbackPath);
                    if (!SlotTransactionPaths.IsMissingDigest(actualTargetSha))
                    {
                        error = $"Bounded rollback slot '{targetName}' is occupied without a trusted journaled digest.";
                        return false;
                    }
                }
                catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
                {
                    isTransientFailure = true;
                    error = $"Bounded rollback slot '{targetName}' is transiently unavailable: {ex.Message}";
                    cause = ex;
                    return false;
                }
                expectedRotatedRollbackSha = SlotTransactionPaths.MissingDigest;
            }

            // Separate remaining bounded 2-slot rollback (keep in RetainedRollbackFileName)
            // from any legacy GUID-named rollback (schedule in SupersededRollbackFileName so post-Commit cleanup retires it).
            foreach (KeyValuePair<string, string> entry in trustedByName)
            {
                string fullEntryPath = SlotTransactionPaths.ResolveSibling(livePath, entry.Key);
                if (SlotTransactionPaths.IsBoundedPosixRollbackPath(fullEntryPath) &&
                    string.IsNullOrEmpty(retainedRollbackFileName))
                {
                    retainedRollbackFileName = entry.Key;
                    retainedRollbackSha = entry.Value;
                }
                else if (string.IsNullOrEmpty(supersededRollbackFileName))
                {
                    supersededRollbackFileName = entry.Key;
                    supersededRollbackSha = entry.Value;
                }
                else
                {
                    error = $"Too many prior rollback files exist to track safely during bounded POSIX transition ('{entry.Key}').";
                    return false;
                }
            }

            return true;
        }

        private bool TryValidatePriorTrustedRollback(
            string livePath,
            string rollbackFileName,
            string rollbackSha,
            string baseSha,
            string expectedRotatedSha,
            SlotTransactionState previousState,
            Dictionary<string, string> trustedByName,
            out bool isTransientFailure,
            out string error,
            out Exception cause)
        {
            isTransientFailure = false;
            error = null;
            cause = null;

            if (string.IsNullOrEmpty(rollbackFileName))
                return true;

            string rollbackPath = SlotTransactionPaths.ResolveSibling(livePath, rollbackFileName);
            string actualSha;
            try
            {
                actualSha = _storage.ComputeSha256(rollbackPath);
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                isTransientFailure = true;
                error = $"Prior rollback '{rollbackFileName}' is transiently unavailable: {ex.Message}";
                cause = ex;
                return false;
            }

            if (SlotTransactionPaths.IsMissingDigest(actualSha))
                return true;

            if (previousState != SlotTransactionState.Aborted)
            {
                if (VerifiedFileIO.IsSha256Hex(rollbackSha) &&
                    SlotTransactionPaths.DigestEquals(actualSha, rollbackSha))
                {
                    trustedByName[rollbackFileName] = rollbackSha;
                    return true;
                }
                if (VerifiedFileIO.IsSha256Hex(baseSha) &&
                    SlotTransactionPaths.DigestEquals(actualSha, baseSha))
                {
                    trustedByName[rollbackFileName] = baseSha;
                    return true;
                }
            }

            if (VerifiedFileIO.IsSha256Hex(expectedRotatedSha) &&
                SlotTransactionPaths.DigestEquals(actualSha, expectedRotatedSha))
            {
                trustedByName[rollbackFileName] = expectedRotatedSha;
                return true;
            }

            error = $"Prior rollback slot '{rollbackFileName}' digest mismatched journaled SHA.";
            return false;
        }

        private void EnterPublishingGuarded(
            SlotTransactionRequest request,
            SlotTransactionJournalStore journalStore,
            SlotTransactionJournal journal,
            string baseSha,
            bool hadAuthorizedProtection,
            long authorizedProtectionVersion,
            ref bool publishingStarted)
        {
            if (_writeProtection is ISlotVersionedWriteProtection versioned)
            {
                string guardError = null;
                bool entered = false;
                bool started = false;
                entered = versioned.TryExecutePublishTransition(
                    request.SlotId,
                    (isProtected, currentProtection, currentVersion) =>
                        ValidateVersionedGuardState(
                            request,
                            isProtected,
                            currentProtection,
                            currentVersion,
                            hadAuthorizedProtection,
                            authorizedProtectionVersion,
                            out guardError),
                    () =>
                    {
                        journal.RollbackSha256 = baseSha;
                        journal.State = SlotTransactionState.Publishing;
                        journal.LastDurableStep = "Publishing";
                        journalStore.Write(journal);
                        started = true;
                    });
                publishingStarted = started;
                if (!entered)
                    throw new SlotProtectionBlockedException(guardError ?? "Slot write protection blocked publish.");
                return;
            }

            if (!ValidateWriteGuardStillAuthorized(
                    request,
                    hadAuthorizedProtection,
                    authorizedProtectionVersion,
                    out string fallbackGuardError))
            {
                throw new SlotProtectionBlockedException(fallbackGuardError);
            }

            journal.RollbackSha256 = baseSha;
            journal.State = SlotTransactionState.Publishing;
            journal.LastDurableStep = "Publishing";
            journalStore.Write(journal);
            publishingStarted = true;
        }

        private static bool TryReadDiskJournal(
            SlotTransactionJournalStore store,
            out SlotTransactionJournal journal,
            out Exception readError)
        {
            journal = null;
            readError = null;
            try
            {
                journal = store.Read();
                return true;
            }
            catch (Exception ex)
            {
                readError = ex;
                return false;
            }
        }

        private bool TryCaptureAbortedCandidateState(SlotTransactionJournal journal, string candidatePath)
        {
            if (journal == null || string.IsNullOrEmpty(candidatePath))
                return true;

            if (VerifiedFileIO.IsSha256Hex(journal.CandidateSha256))
                return true;

            if (_storage is FileSlotTransactionStorage)
            {
                VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    candidatePath,
                    out OsFileIdentity candId,
                    out bool candMissing,
                    out _);
                if (candMissing)
                    return true;
                if (probe != VerifiedFileMutationStatus.Succeeded || !candId.IsRegularFile)
                    return false;
            }

            try
            {
                string abortedSha = _storage.ComputeSha256(candidatePath);
                if (SlotTransactionPaths.IsMissingDigest(abortedSha))
                    return true;
                if (VerifiedFileIO.IsSha256Hex(abortedSha))
                {
                    journal.CandidateSha256 = abortedSha;
                    return true;
                }
                return false;
            }
            catch
            {
                // Candidate exists or is transiently locked/unreadable: do NOT transition
                // to Aborted without CandidateSha256; keep journal Prepared so startup
                // recovery retries cleanly instead of stranding an unretirable artifact.
                return false;
            }
        }

        private bool TryEnsurePriorTerminalCandidateRetired(
            string livePath,
            string journalPath,
            SlotTransactionJournal previous,
            string prevCandidatePath,
            string prevRollbackPath,
            string prevRetainedPath,
            out SlotTransactionStatus blockStatus,
            out string blockError,
            out Exception blockCause)
        {
            blockStatus = SlotTransactionStatus.Committed;
            blockError = null;
            blockCause = null;

            bool aliasesProtected =
                HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, livePath) ||
                HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, journalPath) ||
                HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, prevRollbackPath) ||
                HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, prevRetainedPath);
            if (aliasesProtected)
            {
                blockStatus = SlotTransactionStatus.ReadOnly;
                blockError = $"Previous candidate path '{prevCandidatePath}' aliases an active slot file.";
                return false;
            }

            if (_storage is FileSlotTransactionStorage)
            {
                VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    prevCandidatePath,
                    out OsFileIdentity candId,
                    out bool candMissing,
                    out Exception probeTransient);
                if (candMissing)
                    return true;
                if (probe == VerifiedFileMutationStatus.TransientUnavailable)
                {
                    blockStatus = SlotTransactionStatus.Deferred;
                    blockError = $"Previous transaction candidate '{previous.CandidateFileName}' is temporarily unavailable.";
                    blockCause = probeTransient;
                    return false;
                }
                if (probe != VerifiedFileMutationStatus.Succeeded || !candId.IsRegularFile)
                {
                    blockStatus = SlotTransactionStatus.ReadOnly;
                    blockError = $"Previous transaction candidate '{previous.CandidateFileName}' is not a regular file.";
                    return false;
                }
            }
            else
            {
                try
                {
                    string observed = _storage.ComputeSha256(prevCandidatePath);
                    if (SlotTransactionPaths.IsMissingDigest(observed))
                        return true;
                }
                catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
                {
                    blockStatus = SlotTransactionStatus.Deferred;
                    blockError = $"Previous transaction candidate '{previous.CandidateFileName}' is temporarily unavailable: {ex.Message}";
                    blockCause = ex;
                    return false;
                }
                catch (Exception ex)
                {
                    blockStatus = SlotTransactionStatus.ReadOnly;
                    blockError = $"Previous transaction candidate '{previous.CandidateFileName}' could not be inspected: {ex.Message}";
                    blockCause = ex;
                    return false;
                }
            }

            if (!VerifiedFileIO.IsSha256Hex(previous.CandidateSha256))
            {
                blockStatus = SlotTransactionStatus.ReadOnly;
                blockError =
                    $"Previous {previous.State} candidate '{previous.CandidateFileName}' still exists on disk without a recorded SHA-256 digest; preserving previous journal.";
                return false;
            }

            VerifiedFileMutationStatus retireStatus = TryRetireOwnedCandidateDetailed(
                livePath,
                prevCandidatePath,
                previous.CandidateSha256,
                out Exception retireTransient);
            if (retireStatus == VerifiedFileMutationStatus.TransientUnavailable)
            {
                blockStatus = SlotTransactionStatus.Deferred;
                blockError = $"Retiring previous candidate '{previous.CandidateFileName}' was transiently unavailable.";
                blockCause = retireTransient;
                return false;
            }
            if (retireStatus != VerifiedFileMutationStatus.Succeeded)
            {
                blockStatus = SlotTransactionStatus.ReadOnly;
                blockError = $"Previous candidate '{previous.CandidateFileName}' failed verified retirement; preserving previous journal.";
                return false;
            }

            // Confirm the previous candidate is genuinely absent before permitting journal overwrite.
            if (_storage is FileSlotTransactionStorage)
            {
                VerifiedFileMutationStatus postProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    prevCandidatePath,
                    out _,
                    out bool postMissing,
                    out Exception postTransient);
                if (postMissing)
                    return true;
                if (postProbe == VerifiedFileMutationStatus.TransientUnavailable)
                {
                    blockStatus = SlotTransactionStatus.Deferred;
                    blockError = $"Post-retirement check for '{previous.CandidateFileName}' was transiently unavailable.";
                    blockCause = postTransient;
                    return false;
                }
                blockStatus = SlotTransactionStatus.ReadOnly;
                blockError = $"Previous candidate '{previous.CandidateFileName}' remained present after retirement.";
                return false;
            }

            try
            {
                if (SlotTransactionPaths.IsMissingDigest(_storage.ComputeSha256(prevCandidatePath)))
                    return true;
                blockStatus = SlotTransactionStatus.ReadOnly;
                blockError = $"Previous candidate '{previous.CandidateFileName}' remained present after retirement.";
                return false;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                blockStatus = SlotTransactionStatus.Deferred;
                blockError = $"Post-retirement check for '{previous.CandidateFileName}' was transiently unavailable: {ex.Message}";
                blockCause = ex;
                return false;
            }
            catch (Exception ex)
            {
                blockStatus = SlotTransactionStatus.ReadOnly;
                blockError = $"Post-retirement check for '{previous.CandidateFileName}' failed: {ex.Message}";
                blockCause = ex;
                return false;
            }
        }

        private string SafeComputeSha256(string path)
        {
            try
            {
                return _storage.ComputeSha256(path);
            }
            catch
            {
                return null;
            }
        }

        private bool TryRestoreBase(
            SlotTransactionRequest request,
            SlotTransactionJournalStore journalStore,
            SlotTransactionJournal journal,
            string rollbackPath,
            string transactionId)
        {
            try
            {
                string currentLiveSha = _storage.ComputeSha256(request.LivePath);
                if (SlotTransactionPaths.DigestEquals(currentLiveSha, journal.BaseLiveSha256))
                    return true;

                var extendedStorage = _storage as IExtendedSlotTransactionStorage;

                if (SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256))
                {
                    if (string.IsNullOrEmpty(journal.CandidateSha256))
                        return false;

                    // Only quarantine and remove live if it provably matches this transaction's candidate;
                    // never delete a foreign file written by another actor.
                    if (!SlotTransactionPaths.DigestEquals(currentLiveSha, journal.CandidateSha256))
                        return false;

                    if (extendedStorage != null &&
                        !extendedStorage.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename)
                    {
                        // Fail closed on POSIX where exclusive handle-bound unlink of live is unavailable.
                        return false;
                    }

                    _storage.Quarantine(request.LivePath, "failed-publish-" + transactionId);
                    if (extendedStorage != null)
                    {
                        if (extendedStorage.TryDeleteVerifiedFile(
                                request.LivePath,
                                journal.CandidateSha256,
                                out _) != VerifiedFileMutationStatus.Succeeded)
                        {
                            return false;
                        }
                    }
                    else
                    {
                        if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(request.LivePath), journal.CandidateSha256))
                            return false;
                        _storage.DeleteFile(request.LivePath);
                    }

                    return SlotTransactionPaths.IsMissingDigest(_storage.ComputeSha256(request.LivePath));
                }

                // For existing slots, only overwrite live with rollback if live is missing, matches our
                // candidate, or definitively fails content validation. Transient I/O unavailability and
                // valid third-party writes must be preserved for arbitration.
                bool liveIsMissing = SlotTransactionPaths.IsMissingDigest(currentLiveSha);
                bool liveIsOurCandidate = SlotTransactionPaths.DigestEquals(currentLiveSha, journal.CandidateSha256);
                SlotValidationOutcome liveValidation = liveIsMissing
                    ? SlotValidationOutcome.InvalidContent
                    : SafeValidate(request.ValidateSlot, request.LivePath);
                if (liveValidation == SlotValidationOutcome.TransientUnavailable)
                    return false;
                bool liveIsCorrupt = !liveIsMissing && liveValidation == SlotValidationOutcome.InvalidContent;
                if (!liveIsMissing && !liveIsOurCandidate && !liveIsCorrupt)
                    return false;

                // Record durable rollback intent before replacing live so a mid-compensation crash
                // preserves rollback direction during startup recovery.
                if (string.IsNullOrEmpty(journal.RollbackIntentSha256))
                {
                    var intentJournal = journal.Copy();
                    intentJournal.RollbackIntentSha256 = journal.BaseLiveSha256;
                    intentJournal.LastDurableStep = "PublishRollbackIntent";
                    journalStore.Write(intentJournal);
                    journal.RollbackIntentSha256 = intentJournal.RollbackIntentSha256;
                    journal.LastDurableStep = intentJournal.LastDurableStep;
                }

                if (!liveIsMissing)
                    _storage.Quarantine(request.LivePath, "failed-publish-" + transactionId);

                if (extendedStorage != null)
                {
                    return extendedStorage.RestoreVerifiedRollback(
                        rollbackPath,
                        request.LivePath,
                        expectedRollbackSha256: journal.BaseLiveSha256,
                        expectedLiveSha256: liveIsMissing ? null : currentLiveSha,
                        allowMissingLive: liveIsMissing);
                }

                return _storage.RestoreVerifiedRollback(
                    rollbackPath,
                    request.LivePath,
                    journal.BaseLiveSha256);
            }
            catch
            {
                return false;
            }
        }

        private enum SlotValidationOutcome
        {
            Valid = 0,
            InvalidContent = 1,
            TransientUnavailable = 2
        }

        private static SlotValidationOutcome SafeValidate(Func<string, bool> validateSlot, string path)
        {
            try
            {
                return validateSlot(path) ? SlotValidationOutcome.Valid : SlotValidationOutcome.InvalidContent;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                return SlotValidationOutcome.TransientUnavailable;
            }
            catch
            {
                return SlotValidationOutcome.InvalidContent;
            }
        }

        private static void TryTerminate(
            SlotTransactionJournalStore store,
            SlotTransactionJournal journal,
            SlotTransactionState terminalState,
            string error)
        {
            try
            {
                var copy = journal.Copy();
                copy.State = terminalState;
                copy.LastDurableStep = terminalState + ": " + error;
                store.Write(copy);
                journal.State = copy.State;
                journal.LastDurableStep = copy.LastDurableStep;
            }
            catch
            {
                // Startup recovery will arbitrate the retained evidence.
            }
        }

        private bool CleanupSupersededArtifacts(
            string livePath,
            string journalPath,
            SlotTransactionJournal current,
            SlotTransactionJournal previous,
            string currentCandidatePath,
            string currentRollbackPath,
            bool hasVerifiedCurrentRollback,
            bool useBoundedPosixRollback)
        {
            try
            {
                // 1. Retire/delete current transaction's own verified candidate if still present.
                if (!string.IsNullOrEmpty(currentCandidatePath) &&
                    VerifiedFileIO.IsSha256Hex(current.CandidateSha256))
                {
                    TryRetireOwnedCandidate(livePath, currentCandidatePath, current.CandidateSha256);
                }

                // 2. Retire/delete journaled superseded rollback (persisted in current journal so crash recovery sees it too).
                if (!string.IsNullOrEmpty(current.SupersededRollbackFileName) &&
                    SlotTransactionPaths.IsValidRollbackFileName(livePath, current.SupersededRollbackFileName) &&
                    VerifiedFileIO.IsSha256Hex(current.SupersededRollbackSha256))
                {
                    string supersededPath = SlotTransactionPaths.ResolveSibling(livePath, current.SupersededRollbackFileName);
                    string retainedPathCheck = string.IsNullOrEmpty(current.RetainedRollbackFileName)
                        ? null
                        : SlotTransactionPaths.ResolveSibling(livePath, current.RetainedRollbackFileName);
                    bool aliasesActive =
                        HandleBoundFileOps.AreSameCanonicalFile(supersededPath, livePath) ||
                        HandleBoundFileOps.AreSameCanonicalFile(supersededPath, journalPath) ||
                        HandleBoundFileOps.AreSameCanonicalFile(supersededPath, currentCandidatePath) ||
                        HandleBoundFileOps.AreSameCanonicalFile(supersededPath, currentRollbackPath) ||
                        HandleBoundFileOps.AreSameCanonicalFile(supersededPath, retainedPathCheck);
                    if (!aliasesActive)
                    {
                        if (useBoundedPosixRollback)
                            TryRetireOwnedCandidate(livePath, supersededPath, current.SupersededRollbackSha256);
                        else if (hasVerifiedCurrentRollback)
                            TryDeleteVerifiedArtifact(supersededPath, current.SupersededRollbackSha256);
                    }
                }

                // 3. Retire/delete prior terminal transaction's proven-owned candidate/rollback if not already covered.
                if (previous != null)
                {
                    string currentRetainedPath = string.IsNullOrEmpty(current.RetainedRollbackFileName)
                        ? null
                        : SlotTransactionPaths.ResolveSibling(livePath, current.RetainedRollbackFileName);

                    if (!string.IsNullOrEmpty(previous.CandidateFileName) &&
                        VerifiedFileIO.IsSha256Hex(previous.CandidateSha256))
                    {
                        string prevCandidatePath = SlotTransactionPaths.ResolveSibling(livePath, previous.CandidateFileName);
                        bool aliasesActive =
                            HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, livePath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, journalPath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, currentCandidatePath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, currentRollbackPath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevCandidatePath, currentRetainedPath);
                        if (!aliasesActive)
                            TryRetireOwnedCandidate(livePath, prevCandidatePath, previous.CandidateSha256);
                    }

                    if (!useBoundedPosixRollback &&
                        hasVerifiedCurrentRollback &&
                        !string.IsNullOrEmpty(previous.RollbackFileName))
                    {
                        string prevRollbackPath = SlotTransactionPaths.ResolveSibling(livePath, previous.RollbackFileName);
                        bool aliasesActive =
                            HandleBoundFileOps.AreSameCanonicalFile(prevRollbackPath, livePath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRollbackPath, journalPath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRollbackPath, currentCandidatePath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRollbackPath, currentRollbackPath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRollbackPath, currentRetainedPath);
                        if (!aliasesActive)
                        {
                            string expectedPrevRbSha = VerifiedFileIO.IsSha256Hex(previous.RollbackSha256)
                                ? previous.RollbackSha256
                                : previous.BaseLiveSha256;
                            if (VerifiedFileIO.IsSha256Hex(expectedPrevRbSha))
                                TryDeleteVerifiedArtifact(prevRollbackPath, expectedPrevRbSha);
                        }
                    }

                    if (!useBoundedPosixRollback &&
                        hasVerifiedCurrentRollback &&
                        !string.IsNullOrEmpty(previous.RetainedRollbackFileName) &&
                        VerifiedFileIO.IsSha256Hex(previous.RetainedRollbackSha256))
                    {
                        string prevRetainedPath = SlotTransactionPaths.ResolveSibling(
                            livePath,
                            previous.RetainedRollbackFileName);
                        bool aliasesActive =
                            HandleBoundFileOps.AreSameCanonicalFile(prevRetainedPath, livePath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRetainedPath, journalPath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRetainedPath, currentCandidatePath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRetainedPath, currentRollbackPath) ||
                            HandleBoundFileOps.AreSameCanonicalFile(prevRetainedPath, currentRetainedPath);
                        if (!aliasesActive)
                            TryDeleteVerifiedArtifact(prevRetainedPath, previous.RetainedRollbackSha256);
                    }
                }

                // Verify that only expected journaled artifacts remain before allowing Cleaned.
                string retainedRollbackPath = string.IsNullOrEmpty(current.RetainedRollbackFileName)
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, current.RetainedRollbackFileName);
                IReadOnlyList<string> remaining = _storage.EnumerateTransactionArtifacts(livePath);
                return !SlotTransactionRecovery.HasUnexpectedArtifacts(
                    remaining,
                    journalPath,
                    hasVerifiedCurrentRollback ? currentRollbackPath : null,
                    retainedRollbackPath);
            }
            catch
            {
                return false;
            }
        }

        private bool TryRetireOwnedCandidate(string livePath, string candidatePath, string expectedSha256) =>
            TryRetireOwnedCandidateDetailed(livePath, candidatePath, expectedSha256, out _) ==
            VerifiedFileMutationStatus.Succeeded;

        private VerifiedFileMutationStatus TryRetireOwnedCandidateDetailed(
            string livePath,
            string candidatePath,
            string expectedSha256,
            out Exception transientCause)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(candidatePath) || !VerifiedFileIO.IsSha256Hex(expectedSha256))
                return VerifiedFileMutationStatus.Failed;

            try
            {
                if (_storage is IExtendedSlotTransactionStorage ext)
                {
                    if (ext.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename)
                    {
                        return ext.TryDeleteVerifiedFile(candidatePath, expectedSha256, out transientCause);
                    }

                    string retiredPath = SlotTransactionPaths.PosixRetiredCandidate(livePath);
                    return ext.TryRetireVerifiedCandidateBoundedPosix(
                        candidatePath,
                        expectedSha256,
                        retiredPath,
                        out transientCause);
                }

                string actual = _storage.ComputeSha256(candidatePath);
                if (SlotTransactionPaths.IsMissingDigest(actual))
                    return VerifiedFileMutationStatus.Succeeded;
                if (!SlotTransactionPaths.DigestEquals(actual, expectedSha256))
                    return VerifiedFileMutationStatus.Failed;

                _storage.DeleteFile(candidatePath);
                return VerifiedFileMutationStatus.Succeeded;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                return VerifiedFileMutationStatus.Failed;
            }
        }

        private bool TryDeleteVerifiedArtifact(string artifactPath, string expectedSha256)
        {
            if (string.IsNullOrEmpty(artifactPath) || !VerifiedFileIO.IsSha256Hex(expectedSha256))
                return false;

            try
            {
                if (_storage is IExtendedSlotTransactionStorage ext)
                {
                    return ext.TryDeleteVerifiedFile(artifactPath, expectedSha256, out _) ==
                           VerifiedFileMutationStatus.Succeeded;
                }

                string actual = _storage.ComputeSha256(artifactPath);
                if (SlotTransactionPaths.IsMissingDigest(actual))
                    return true;
                if (!SlotTransactionPaths.DigestEquals(actual, expectedSha256))
                    return false;

                _storage.DeleteFile(artifactPath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool MatchesJournalSlot(
            SlotTransactionJournal journal,
            string slotId,
            int legacySlotIndex) =>
            SlotTransactionJournalValidator.MatchesSlotIdentity(journal, slotId, legacySlotIndex);

        private static string ValidateRequest(SlotTransactionRequest request)
        {
            if (request == null) return "Transaction request is required.";
            if (!SlotTransactionPaths.IsValidSlotId(request.SlotId)) return "SlotId is invalid.";
            if (string.IsNullOrEmpty(request.LivePath)) return "LivePath is required.";
            if (request.TargetSaveSchemaVersion <= 0) return "TargetSaveSchemaVersion must be positive.";
            if (request.WriteCandidate == null) return "WriteCandidate callback is required.";
            if (request.ValidateSlot == null) return "ValidateSlot callback is required.";
            return null;
        }

        private object GetGate(string slotId)
        {
            lock (_gatesLock)
            {
                if (!_slotGates.TryGetValue(slotId, out object gate))
                {
                    gate = new object();
                    _slotGates[slotId] = gate;
                }

                return gate;
            }
        }

        private static SlotTransactionResult Failed(
            SlotTransactionStatus status,
            string error,
            SlotTransactionJournal journal = null,
            Exception cause = null) =>
            new SlotTransactionResult
            {
                Status = status,
                Error = error,
                Cause = cause,
                Journal = journal?.Copy()
            };

        private sealed class SlotProtectionBlockedException : Exception
        {
            public SlotProtectionBlockedException(string message) : base(message) { }
        }
    }
}
