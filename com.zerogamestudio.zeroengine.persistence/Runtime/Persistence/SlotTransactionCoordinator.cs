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
            catch (Exception error) when (IsTransient(request, error))
            {
                return Failed(SlotTransactionStatus.Deferred, error.Message, cause: error);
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

            if (request.HasExpectedInitialProtectionState &&
                (isProtected != request.ExpectedInitialIsProtected ||
                 authorizedProtectionVersion != request.ExpectedInitialProtectionVersion))
            {
                error = "Slot write protection changed before transaction authorization.";
                return false;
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

            if (request.CancellationToken.IsCancellationRequested)
                return Failed(SlotTransactionStatus.Deferred, "Slot transaction was cancelled before preparation.");
            ISlotTransactionJournalStore journalStore = request.Profile ??
                (ISlotTransactionJournalStore)new SlotTransactionJournalStore(request.LivePath, _storage);
            SlotTransactionJournal previous;
            try
            {
                previous = journalStore.Read();
            }
            catch (Exception ex) when (IsTransient(request, ex))
            {
                return Failed(SlotTransactionStatus.Deferred, ex.Message, cause: ex);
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
            catch (Exception exception) when (IsTransient(request, exception))
            {
                return Failed(
                    SlotTransactionStatus.Deferred,
                    $"Transaction artifacts could not be enumerated: {exception.Message}",
                    cause: exception);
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

            if (previous != null && request.Profile != null)
            {
                string prevCand;
                string prevRb;
                try
                {
                    prevCand = SlotTransactionPaths.ResolveSibling(request.LivePath, previous.CandidateFileName);
                    prevRb = SlotTransactionPaths.ResolveSibling(request.LivePath, previous.RollbackFileName);
                }
                catch (Exception ex)
                {
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        $"Invalid previous journal artifact path: {ex.Message}");
                    return Failed(SlotTransactionStatus.ReadOnly, ex.Message, cause: ex);
                }

                if (request.Profile.HasUnexpectedArtifacts(existingArtifacts, prevCand, prevRb))
                {
                    const string unexpectedReason = "Unexpected unjournaled transaction artifacts exist for slot.";
                    _writeProtection.Protect(
                        request.SlotId,
                        SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                        unexpectedReason);
                    return Failed(SlotTransactionStatus.ReadOnly, unexpectedReason);
                }
            }
            else if (previous != null)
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
            catch (Exception ex) when (IsTransient(request, ex))
            {
                return Failed(SlotTransactionStatus.Deferred, ex.Message, cause: ex);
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
            catch (Exception ex) when (IsTransient(request, ex))
            {
                return Failed(SlotTransactionStatus.Deferred, ex.Message, cause: ex);
            }
            catch (Exception exception)
            {
                return Failed(
                    SlotTransactionStatus.Failed,
                    $"Canonical live slot digest could not be computed: {exception.Message}",
                    cause: exception);
            }

            if (!string.IsNullOrEmpty(request.ExpectedBaseLiveSha256) &&
                !SlotTransactionPaths.DigestEquals(baseSha, request.ExpectedBaseLiveSha256))
                return Failed(SlotTransactionStatus.Deferred,
                    "Canonical live slot changed between snapshot capture and transaction lock acquisition.");

            if (request.BeforeCandidateWrite != null)
            {
                if (request.CancellationToken.IsCancellationRequested)
                    return Failed(SlotTransactionStatus.Deferred, "Slot transaction was cancelled before cold persistence.");
                if (!ValidateWriteGuardStillAuthorized(request, hadAuthorizedProtection,
                        authorizedProtectionVersion, out string guardError))
                    return Failed(SlotTransactionStatus.ReadOnly, guardError);
                string preError = request.BeforeCandidateWrite();
                if (!string.IsNullOrEmpty(preError))
                    return Failed(SlotTransactionStatus.Deferred, preError);
            }
            var extendedStorage = _storage as IExtendedSlotTransactionStorage;
            bool useBoundedPosixRollback =
                extendedStorage != null && !extendedStorage.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename &&
                request.Profile?.PreserveAllRollbacks != true;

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
            if (request.Profile != null)
            {
                SlotTransactionResult rejection = request.Profile.PlanArtifacts(transactionId, baseSha,
                    rollbackPath, useBoundedPosixRollback, out expectedRotatedRollbackSha);
                if (rejection != null) return rejection;
            }
            else if (useBoundedPosixRollback)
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
            bool candidateOwnedByTransaction = false;
            bool hasOwnedCandidateIdentity = false;
            OsFileIdentity ownedCandidateIdentity = default;
            string postWriteExpectedCandidateSha = null;
            bool publishingWriteAttempted = false;
            bool publishingStarted = false;
            bool replaceAttempted = false;
            bool committedDurably = false;
            bool postCommitFinalized = false;

            try
            {
                journalStore.Write(journal);
                request.AfterPrepared?.Invoke(journal.Copy());
                if (_storage.FileExists(candidatePath))
                    throw new SlotForeignArtifactException($"Unexpected existing candidate artifact at '{candidatePath}'; preserving for arbitration.");

                if (request.SkipCopyLiveToCandidate)
                {
                    if (request.Profile != null && SlotTransactionPaths.IsMissingDigest(baseSha) && _storage.FileExists(request.LivePath))
                        throw new SlotConflictException("Unexpected existing live file while preparing an empty slot.");
                }
                else if (SlotTransactionPaths.IsMissingDigest(baseSha))
                {
                    if (request.Profile != null && _storage.FileExists(request.LivePath))
                        throw new SlotConflictException("Unexpected existing live file while preparing an empty slot.");
                    if (request.Profile == null)
                        _storage.CreateCandidateFromLive(request.LivePath, candidatePath);
                }
                else
                {
                    _storage.CreateCandidateFromLive(request.LivePath, candidatePath);
                    VerifyAndClaimCopiedCandidate(candidatePath, baseSha, out hasOwnedCandidateIdentity, out ownedCandidateIdentity);
                    candidateOwnedByTransaction = true;
                    journal.BaseCopyVerified = true;
                    journalStore.Write(journal);
                }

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
                if (!candidateOwnedByTransaction && _storage.FileExists(candidatePath))
                    throw new SlotForeignArtifactException($"Unexpected existing candidate artifact at '{candidatePath}'; preserving for arbitration.");
                request.WriteCandidate(candidatePath, marker);
                candidateOwnedByTransaction = true;
                if (!hasOwnedCandidateIdentity && _storage is FileSlotTransactionStorage &&
                    HandleBoundFileOps.TryGetFileIdentityNoFollow(candidatePath, out OsFileIdentity writtenId, out bool writtenMissing, out _) == VerifiedFileMutationStatus.Succeeded &&
                    !writtenMissing && writtenId.IsRegularFile)
                {
                    ownedCandidateIdentity = writtenId;
                    hasOwnedCandidateIdentity = true;
                }
                postWriteExpectedCandidateSha = request.GetExpectedCandidateSha256?.Invoke();
                if (!VerifiedFileIO.IsSha256Hex(postWriteExpectedCandidateSha))
                {
                    string postWriteSha = _storage.ComputeSha256(candidatePath);
                    if (VerifiedFileIO.IsSha256Hex(postWriteSha)) postWriteExpectedCandidateSha = postWriteSha;
                }

                SlotStorageOperationResult candidatePersisted = _storage.PersistFile(candidatePath);
                if (!candidatePersisted.Success)
                    throw new IOException($"Candidate durability barrier failed: {candidatePersisted.Error}", candidatePersisted.Cause);

                if (hasOwnedCandidateIdentity && _storage is FileSlotTransactionStorage)
                {
                    var preReadbackProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(candidatePath, out OsFileIdentity curCandId, out bool curCandMissing, out Exception preReadbackErr);
                    if (preReadbackProbe == VerifiedFileMutationStatus.TransientUnavailable)
                        throw preReadbackErr ?? new IOException($"Candidate '{candidatePath}' became temporarily unavailable before readback.");
                    if (curCandMissing || preReadbackProbe != VerifiedFileMutationStatus.Succeeded || !curCandId.IsRegularFile || !curCandId.Equals(ownedCandidateIdentity))
                        throw new SlotForeignArtifactException($"Candidate artifact at '{candidatePath}' was replaced before readback validation; preserving for arbitration.");
                }

                string validatedDigest = null;
                bool valid = request.ValidateCandidateWithSha == null ||
                             request.ValidateCandidateWithSha(candidatePath, out validatedDigest);
                string candidateDigest = VerifiedFileIO.IsSha256Hex(validatedDigest)
                    ? validatedDigest
                    : _storage.ComputeSha256(candidatePath);
                if (SlotTransactionPaths.IsMissingDigest(candidateDigest))
                    throw new InvalidDataException("Candidate artifact was not created by WriteCandidate.");
                string expectedCandSha = VerifiedFileIO.IsSha256Hex(postWriteExpectedCandidateSha)
                    ? postWriteExpectedCandidateSha
                    : request.GetExpectedCandidateSha256?.Invoke();
                if (!VerifiedFileIO.IsSha256Hex(expectedCandSha) || !SlotTransactionPaths.DigestEquals(candidateDigest, expectedCandSha))
                    throw new SlotForeignArtifactException($"Candidate artifact at '{candidatePath}' digest disagreed with expected written payload; preserving for arbitration.");
                journal.CandidateSha256 = candidateDigest;
                journal.State = SlotTransactionState.CandidateWritten;
                journal.LastDurableStep = "CandidateWritten";
                journalStore.Write(journal);

                if (!valid || (request.ValidateCandidateWithSha == null && !request.ValidateSlot(candidatePath)))
                    throw new InvalidDataException("Candidate readback validation failed.");

                bool directPublishFromWritten = request.Profile == null || request.Profile.SupportsDirectPublishFromWritten;
                if (!directPublishFromWritten)
                {
                    journal.State = SlotTransactionState.CandidateValidated;
                    journal.LastDurableStep = "CandidateValidated";
                    journalStore.Write(journal);
                }

                string currentLiveSha = _storage.ComputeSha256(request.LivePath);
                if (!SlotTransactionPaths.DigestEquals(currentLiveSha, baseSha))
                    throw new SlotConflictException("Canonical live changed after candidate creation (stale writer conflict).");

                using (request.CancellationToken.CanBeCanceled && _writeProtection is ISlotVersionedWriteProtection gate
                    ? request.CancellationToken.Register(() => gate.SynchronizeCancellationWithPublish(request.SlotId))
                    : default)
                {
                    request.CancellationToken.ThrowIfCancellationRequested();
                    EnterPublishingGuarded(request, journalStore, journal, baseSha,
                        hadAuthorizedProtection, authorizedProtectionVersion,
                        ref publishingWriteAttempted, ref publishingStarted);
                }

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
                    throw new SlotConflictException("Canonical live changed before atomic replacement (stale writer conflict).");

                bool baseMissing = SlotTransactionPaths.IsMissingDigest(baseSha);
                string publishRollbackPath = baseMissing ? null : rollbackPath;
                if (!(_storage is ISlotVerifiedSourcePublisher))
                {
                    // Custom storage adapters without built-in handle-bound source verification: re-verify candidate digest first.
                    if (extendedStorage != null && _storage.Capabilities.SupportsSingleHandleVerifyAndPersist)
                    {
                        var candVerify = extendedStorage.TryVerifyAndPersistFile(candidatePath, journal.CandidateSha256, out Exception candTransient);
                        if (candVerify == VerifiedFileMutationStatus.TransientUnavailable)
                            throw candTransient ?? new IOException("Candidate became temporarily unavailable before atomic replacement.");
                        if (candVerify != VerifiedFileMutationStatus.Succeeded)
                            throw new SlotForeignArtifactException("Candidate artifact changed after validation; refusing to publish.");
                    }
                    else if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(candidatePath), journal.CandidateSha256))
                    {
                        throw new SlotForeignArtifactException("Candidate artifact changed after validation; refusing to publish.");
                    }
                }
                replaceAttempted = true;
                PublishCandidateWithGuards(_storage, candidatePath, request.LivePath, publishRollbackPath,
                    baseMissing ? SlotPublishMode.CreateOnly : SlotPublishMode.ReplaceWithBoundedBackup,
                    baseMissing ? null : (expectedRotatedRollbackSha ?? SlotTransactionPaths.MissingDigest),
                    baseMissing ? null : baseSha, journal.CandidateSha256);

                bool hasRollback = !SlotTransactionPaths.IsMissingDigest(journal.RollbackSha256);
                bool verifiedInOnePass = extendedStorage != null && _storage.Capabilities.SupportsSingleHandleVerifyAndPersist;
                if (verifiedInOnePass)
                {
                    var verified = extendedStorage.TryVerifyAndPersistFile(request.LivePath, journal.CandidateSha256,
                        out Exception transient);
                    if (verified == VerifiedFileMutationStatus.TransientUnavailable)
                        throw transient ?? new IOException("Published live is temporarily unavailable.");
                    if (verified != VerifiedFileMutationStatus.Succeeded)
                        throw new InvalidDataException("Published live failed handle-bound digest or durability verification.");
                }
                else
                {
                    SlotStorageOperationResult livePersisted = _storage.PersistFile(request.LivePath);
                    if (!livePersisted.Success)
                        throw new IOException($"Live durability barrier failed: {livePersisted.Error}", livePersisted.Cause);
                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(request.LivePath), journal.CandidateSha256))
                        throw new InvalidDataException("Published live failed digest validation.");
                }
                if ((!verifiedInOnePass || request.Profile == null) &&
                    _storage.PersistDirectoryIfSupported(Path.GetDirectoryName(request.LivePath)).Status == SlotStorageOperationStatus.Failed)
                    throw new IOException("Live directory durability barrier failed.");
                if ((!verifiedInOnePass || !SlotTransactionPaths.DigestEquals(validatedDigest, journal.CandidateSha256)) &&
                    !request.ValidateSlot(request.LivePath))
                    throw new InvalidDataException("Published live failed content validation.");

                // A hook may legitimately open the rollback for reading. Do not hold an
                // exclusive handle across foreign code. Recheck both files afterwards.
                if (request.BeforeCommit != null)
                {
                    if (hasRollback)
                        HoldDurableRollback(_storage, rollbackPath, journal.RollbackSha256)?.Dispose();
                    request.BeforeCommit(journal.Copy());
                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(request.LivePath), journal.CandidateSha256))
                        throw new InvalidDataException("Live changed during the pre-commit hook.");
                }

                // Retirement needs the verified rollback handle. Consumers may then
                // reopen the file to prove which archived payloads must be retained.
                using (hasRollback ? HoldDurableRollback(_storage, rollbackPath, journal.RollbackSha256) : null)
                {
                    journal.State = SlotTransactionState.Committed;
                    journal.LastDurableStep = "Committed";
                    journalStore.Write(journal);
                    committedDurably = true;

                    // Clean proven-owned superseded artifacts BEFORE transitioning Committed -> Cleaned
                    // so a Cleaned journal never falsely claims cleanup completed when unexpected artifacts remain.
                    bool cleanedAll = request.Profile != null
                        ? request.Profile.CleanupArtifacts(journal.Copy(), candidatePath, rollbackPath)
                        : CleanupSupersededArtifacts(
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
                }

                return FinalizeCommittedResult(
                    request,
                    journal,
                    hadAuthorizedProtection,
                    authorizedProtectionVersion,
                    ref postCommitFinalized);
            }
            catch (SlotForeignArtifactException foreign)
            {
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    foreign.Message);
                return Failed(SlotTransactionStatus.ReadOnly, foreign.Message, journal, foreign);
            }
            catch (OperationCanceledException cancelled) when (!committedDurably && !replaceAttempted)
            {
                if (!candidateOwnedByTransaction && _storage.FileExists(candidatePath))
                    return ProtectForeignCandidate(request.SlotId, candidatePath, cancelled.Message, journal, cancelled);
                if (candidateOwnedByTransaction &&
                    !TryAbortAndRetireOwnedCandidate(request, journalStore, journal, candidatePath,
                        hasOwnedCandidateIdentity, ownedCandidateIdentity, postWriteExpectedCandidateSha, cancelled.Message, out bool foreignOnCancel))
                {
                    if (foreignOnCancel)
                        return ProtectForeignCandidate(request.SlotId, candidatePath, cancelled.Message, journal, cancelled);
                }
                return Failed(SlotTransactionStatus.Deferred, cancelled.Message, journal, cancelled);
            }
            catch (SlotProtectionBlockedException blocked)
            {
                if (candidateOwnedByTransaction)
                {
                    TryAbortAndRetireOwnedCandidate(request, journalStore, journal, candidatePath,
                        hasOwnedCandidateIdentity, ownedCandidateIdentity, postWriteExpectedCandidateSha, blocked.Message, out bool foreignOnBlock);
                    if (foreignOnBlock)
                        return ProtectForeignCandidate(request.SlotId, candidatePath, blocked.Message, journal, blocked);
                }
                return Failed(SlotTransactionStatus.ReadOnly, blocked.Message, journal, blocked);
            }
            catch (Exception exception)
            {
                if (committedDurably)
                    return FinalizeCommittedResult(request, journal, hadAuthorizedProtection, authorizedProtectionVersion, ref postCommitFinalized);

                if (AtomicFileOps.IsExchangeConflict(exception))
                {
                    _writeProtection.Protect(request.SlotId, SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous, exception.Message);
                    return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
                }

                if (!candidateOwnedByTransaction && _storage.FileExists(candidatePath))
                    return ProtectForeignCandidate(request.SlotId, candidatePath, exception.Message, journal, exception);

                if (publishingWriteAttempted && !publishingStarted)
                {
                    if (!TryReadDiskJournal(journalStore, out SlotTransactionJournal diskBeforeReplace, out Exception probeErr) ||
                        diskBeforeReplace == null ||
                        !StringComparer.Ordinal.Equals(diskBeforeReplace.TransactionId, journal.TransactionId))
                    {
                        _writeProtection.Protect(
                            request.SlotId,
                            SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                            $"Publishing journal state could not be confirmed after write error: {probeErr?.Message ?? exception.Message}");
                        return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
                    }

                    if (diskBeforeReplace.State >= SlotTransactionState.Publishing)
                    {
                        publishingStarted = true;
                        journal = diskBeforeReplace;
                    }
                    else
                    {
                        journal = diskBeforeReplace;
                    }
                }

                if (publishingStarted && IsTransient(request, exception))
                    return Failed(SlotTransactionStatus.Deferred, exception.Message, journal, exception);
                if (!publishingStarted || !replaceAttempted)
                {
                    string liveNow = SafeComputeSha256(request.LivePath);
                    if (SlotTransactionPaths.DigestEquals(liveNow, journal.BaseLiveSha256) || !publishingStarted)
                    {
                        if (!candidateOwnedByTransaction)
                        {
                            if (request.TryGetOwnedOrphanedStaging != null &&
                                request.TryGetOwnedOrphanedStaging(out string stageFile, out string stageSha) &&
                                !string.IsNullOrEmpty(stageFile) && VerifiedFileIO.IsSha256Hex(stageSha))
                            { journal.OrphanedStagingFileName = stageFile; journal.OrphanedStagingSha256 = stageSha; }
                            TryTerminate(journalStore, journal, SlotTransactionState.Aborted, exception.Message);
                        }
                        else if (!TryAbortAndRetireOwnedCandidate(request, journalStore, journal, candidatePath,
                                     hasOwnedCandidateIdentity, ownedCandidateIdentity, postWriteExpectedCandidateSha, exception.Message, out bool foreignDetected) &&
                                 foreignDetected)
                            return ProtectForeignCandidate(request.SlotId, candidatePath, exception.Message, journal, exception);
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
                            return FinalizeCommittedResult(
                                request,
                                diskJournal,
                                hadAuthorizedProtection,
                                authorizedProtectionVersion,
                                ref postCommitFinalized);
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
                    if (request.Profile == null)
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
            ISlotTransactionJournalStore journalStore,
            SlotTransactionJournal journal,
            string baseSha,
            bool hadAuthorizedProtection,
            long authorizedProtectionVersion,
            ref bool publishingWriteAttempted,
            ref bool publishingStarted)
        {
            if (_writeProtection is ISlotVersionedWriteProtection versioned)
            {
                string guardError = null;
                bool cancelledUnderLock = false;
                bool attempted = false;
                bool started = false;
                bool entered = false;
                try
                {
                    entered = versioned.TryExecutePublishTransition(
                        request.SlotId,
                        (isProtected, currentProtection, currentVersion) =>
                        {
                            if (request.CancellationToken.IsCancellationRequested)
                            {
                                cancelledUnderLock = true;
                                return false;
                            }
                            return ValidateVersionedGuardState(
                                request,
                                isProtected,
                                currentProtection,
                                currentVersion,
                                hadAuthorizedProtection,
                                authorizedProtectionVersion,
                                out guardError);
                        },
                        () =>
                        {
                            journal.RollbackSha256 = baseSha;
                            journal.State = SlotTransactionState.Publishing;
                            journal.LastDurableStep = "Publishing";
                            attempted = true;
                            journalStore.Write(journal);
                            started = true;
                        });
                }
                finally
                {
                    publishingWriteAttempted = attempted;
                    publishingStarted = started;
                }
                if (cancelledUnderLock)
                    throw new OperationCanceledException("Slot transaction was cancelled during publish authorization.", request.CancellationToken);
                if (!entered)
                    throw new SlotProtectionBlockedException(guardError ?? "Slot write protection blocked publish.");
                return;
            }

            request.CancellationToken.ThrowIfCancellationRequested();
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
            publishingWriteAttempted = true;
            journalStore.Write(journal);
            publishingStarted = true;
        }

        private SlotTransactionResult FinalizeCommittedResult(
            SlotTransactionRequest request,
            SlotTransactionJournal journal,
            bool hadAuthorizedProtection,
            long authorizedProtectionVersion,
            ref bool postCommitFinalized)
        {
            if (!postCommitFinalized)
            {
                postCommitFinalized = true;
                try { request.AfterCommitted?.Invoke(); }
                catch (Exception hookError)
                {
                    if (request.DiagnosticWarning != null)
                        request.DiagnosticWarning($"Post-commit callback failed: {hookError.Message}");
                    else
                        UnityEngine.Debug.LogWarning($"Post-commit callback failed: {hookError.Message}");
                }
                if (hadAuthorizedProtection)
                {
                    if (_writeProtection is ISlotVersionedWriteProtection versioned)
                        versioned.ClearIfVersionMatches(request.SlotId, authorizedProtectionVersion);
                    else
                        _writeProtection.Clear(request.SlotId);
                }
            }

            return new SlotTransactionResult
            {
                Status = SlotTransactionStatus.Committed,
                Journal = journal.Copy()
            };
        }

        private static bool TryReadDiskJournal(
            ISlotTransactionJournalStore store,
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

        internal static void PublishCandidateWithGuards(
            ISlotTransactionStorage storage, string candidatePath, string livePath, string rollbackPath,
            SlotPublishMode mode, string expectedExistingRollbackSha256, string expectedLiveSha256, string expectedCandidateSha256)
        {
            if (storage is ISlotVerifiedSourcePublisher verifiedPublisher)
            {
                verifiedPublisher.PublishCandidate(candidatePath, livePath, rollbackPath, mode,
                    expectedExistingRollbackSha256, expectedLiveSha256, expectedCandidateSha256);
                return;
            }
            if (storage is IExtendedSlotTransactionStorage ext)
            {
                ext.PublishCandidate(candidatePath, livePath, rollbackPath, mode, expectedExistingRollbackSha256, expectedLiveSha256);
                return;
            }
            storage.ReplaceLiveWithBackup(candidatePath, livePath, rollbackPath);
        }

        private SlotTransactionResult ProtectForeignCandidate(string slotId, string candidatePath, string error, SlotTransactionJournal journal, Exception cause)
        {
            _writeProtection.Protect(slotId, SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                $"Foreign or externally modified candidate artifact at '{candidatePath}'; preserving for arbitration.");
            return Failed(SlotTransactionStatus.ReadOnly, error, journal, cause);
        }

        private bool TryAbortAndRetireOwnedCandidate(
            SlotTransactionRequest request, ISlotTransactionJournalStore journalStore, SlotTransactionJournal journal,
            string candidatePath, bool hasOwnedIdentity, OsFileIdentity ownedIdentity, string postWriteExpectedCandidateSha,
            string reason, out bool foreignDetected)
        {
            foreignDetected = false;
            string expectedWrittenSha = VerifiedFileIO.IsSha256Hex(postWriteExpectedCandidateSha)
                ? postWriteExpectedCandidateSha
                : request.GetExpectedCandidateSha256?.Invoke();
            bool captured = TryCaptureAbortedCandidateState(
                journal, candidatePath, hasOwnedIdentity, ownedIdentity,
                expectedWrittenCandidateSha: expectedWrittenSha,
                recordDigestOnJournal: request.Profile == null, out foreignDetected);
            if (foreignDetected || !captured) return false;
            TryTerminate(journalStore, journal, SlotTransactionState.Aborted, reason);
            if (request.Profile == null)
                TryRetireOwnedCandidate(request.LivePath, candidatePath, journal.CandidateSha256,
                    hasOwnedIdentity ? ownedIdentity : (OsFileIdentity?)null);
            return true;
        }

        private void VerifyAndClaimCopiedCandidate(
            string candidatePath,
            string baseSha,
            out bool hasIdentity,
            out OsFileIdentity identity)
        {
            hasIdentity = false;
            identity = default;
            if (_storage is FileSlotTransactionStorage)
            {
                VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    candidatePath, out OsFileIdentity createdId, out bool createdMissing, out Exception probeErr);
                if (createdMissing)
                    throw new SlotConflictException("Candidate base copy was not created because live vanished.");
                if (probe == VerifiedFileMutationStatus.TransientUnavailable)
                    throw probeErr ?? new IOException($"Candidate '{candidatePath}' became temporarily unavailable after creation.");
                if (probe != VerifiedFileMutationStatus.Succeeded || !createdId.IsRegularFile)
                    throw new SlotForeignArtifactException($"Candidate artifact '{candidatePath}' is not a regular file after creation.");
                if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(candidatePath), baseSha))
                    throw new SlotForeignArtifactException("Candidate base copy digest mismatched canonical live SHA.");
                identity = createdId;
                hasIdentity = true;
                return;
            }

            if (!_storage.FileExists(candidatePath))
                throw new SlotConflictException("Candidate base copy was not created because live vanished.");
            if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(candidatePath), baseSha))
                throw new SlotForeignArtifactException("Candidate base copy digest mismatched canonical live SHA.");
        }

        private bool TryCaptureAbortedCandidateState(
            SlotTransactionJournal journal, string candidatePath, bool hasOwnedIdentity, OsFileIdentity ownedIdentity,
            string expectedWrittenCandidateSha, bool recordDigestOnJournal,
            out bool foreignCandidateDetected)
        {
            foreignCandidateDetected = false;
            if (journal == null || string.IsNullOrEmpty(candidatePath))
                return true;

            if (_storage is FileSlotTransactionStorage)
            {
                VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    candidatePath, out OsFileIdentity candId, out bool candMissing, out _);
                if (candMissing) return true;
                if (probe == VerifiedFileMutationStatus.TransientUnavailable) return false;
                if (probe != VerifiedFileMutationStatus.Succeeded || !candId.IsRegularFile ||
                    (hasOwnedIdentity && !candId.Equals(ownedIdentity)))
                { foreignCandidateDetected = true; return false; }
            }

            string authoritativeSha = VerifiedFileIO.IsSha256Hex(journal.CandidateSha256)
                ? journal.CandidateSha256
                : (VerifiedFileIO.IsSha256Hex(expectedWrittenCandidateSha) ? expectedWrittenCandidateSha : null);

            try
            {
                string abortedSha = _storage.ComputeSha256(candidatePath);
                if (SlotTransactionPaths.IsMissingDigest(abortedSha)) return true;
                if (authoritativeSha != null)
                {
                    if (!SlotTransactionPaths.DigestEquals(abortedSha, authoritativeSha))
                    { foreignCandidateDetected = true; return false; }
                    if (recordDigestOnJournal && !VerifiedFileIO.IsSha256Hex(journal.CandidateSha256))
                        journal.CandidateSha256 = authoritativeSha;
                    return true;
                }
                // Without a journaled or caller-supplied authoritative candidate SHA, ONLY an exact unmodified
                // BaseLiveSha256 copy can be proven owned; never adopt unproven content by path alone.
                if (VerifiedFileIO.IsSha256Hex(journal.BaseLiveSha256) && SlotTransactionPaths.DigestEquals(abortedSha, journal.BaseLiveSha256))
                {
                    if (recordDigestOnJournal) journal.CandidateSha256 = abortedSha;
                    return true;
                }
                foreignCandidateDetected = true;
                return false;
            }
            catch { return false; }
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

            if (AliasesAnyPath(prevCandidatePath, livePath, journalPath, prevRollbackPath, prevRetainedPath))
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
            ISlotTransactionJournalStore journalStore,
            SlotTransactionJournal journal,
            string rollbackPath,
            string transactionId)
        {
            try
            {
                string currentLiveSha = _storage.ComputeSha256(request.LivePath);
                if (SlotTransactionPaths.DigestEquals(currentLiveSha, journal.BaseLiveSha256))
                    return true;

                // Shared third-party guard for BOTH first-time creation and existing-slot updates:
                // never overwrite an unarbitrated third-party digest; latch hard unknown-schema if future schema.
                bool liveIsMissing = SlotTransactionPaths.IsMissingDigest(currentLiveSha);
                bool liveIsOurCandidate = SlotTransactionPaths.DigestEquals(currentLiveSha, journal.CandidateSha256);
                if (!liveIsMissing && !liveIsOurCandidate)
                {
                    if (InspectSlotForCompensation(request, request.LivePath) == SlotContentStatus.UnsupportedFutureSchema)
                    {
                        SlotWriteProtectionGate.ProtectUnknownSchema(
                            _writeProtection,
                            request.SlotId,
                            "Third-party future-schema slot detected during publish compensation.");
                    }
                    return false;
                }

                var extendedStorage = _storage as IExtendedSlotTransactionStorage;

                if (SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256))
                {
                    if (string.IsNullOrEmpty(journal.CandidateSha256) || !liveIsOurCandidate)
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

                if (liveIsOurCandidate &&
                    InspectSlotForCompensation(request, request.LivePath) == SlotContentStatus.TransientUnavailable)
                {
                    return false;
                }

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

                return SlotRestoreGuard.Restore(_storage, rollbackPath, request.LivePath,
                    journal.BaseLiveSha256, currentLiveSha);
            }
            catch
            {
                return false;
            }
        }

        private static SlotContentStatus InspectSlotForCompensation(SlotTransactionRequest request, string path)
        {
            try
            {
                if (request.InspectSlot != null)
                    return request.InspectSlot(path);
                return request.ValidateSlot(path) ? SlotContentStatus.Valid : SlotContentStatus.InvalidCorrupt;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                return SlotContentStatus.TransientUnavailable;
            }
            catch
            {
                return SlotContentStatus.InvalidCorrupt;
            }
        }

        private static void TryTerminate(
            ISlotTransactionJournalStore store,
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
                string currentRetainedPath = string.IsNullOrEmpty(current.RetainedRollbackFileName)
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, current.RetainedRollbackFileName);
                if (!string.IsNullOrEmpty(current.SupersededRollbackFileName) &&
                    SlotTransactionPaths.IsValidRollbackFileName(livePath, current.SupersededRollbackFileName) &&
                    VerifiedFileIO.IsSha256Hex(current.SupersededRollbackSha256))
                {
                    string supersededPath = SlotTransactionPaths.ResolveSibling(livePath, current.SupersededRollbackFileName);
                    if (!AliasesAnyPath(supersededPath, livePath, journalPath, currentCandidatePath, currentRollbackPath, currentRetainedPath))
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
                    if (!string.IsNullOrEmpty(previous.CandidateFileName) &&
                        VerifiedFileIO.IsSha256Hex(previous.CandidateSha256))
                    {
                        string prevCandidatePath = SlotTransactionPaths.ResolveSibling(livePath, previous.CandidateFileName);
                        if (!AliasesAnyPath(prevCandidatePath, livePath, journalPath, currentCandidatePath, currentRollbackPath, currentRetainedPath))
                            TryRetireOwnedCandidate(livePath, prevCandidatePath, previous.CandidateSha256);
                    }

                    if (!useBoundedPosixRollback &&
                        hasVerifiedCurrentRollback &&
                        !string.IsNullOrEmpty(previous.RollbackFileName))
                    {
                        string prevRollbackPath = SlotTransactionPaths.ResolveSibling(livePath, previous.RollbackFileName);
                        if (!AliasesAnyPath(prevRollbackPath, livePath, journalPath, currentCandidatePath, currentRollbackPath, currentRetainedPath))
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
                        string prevRetainedPath = SlotTransactionPaths.ResolveSibling(livePath, previous.RetainedRollbackFileName);
                        if (!AliasesAnyPath(prevRetainedPath, livePath, journalPath, currentCandidatePath, currentRollbackPath, currentRetainedPath))
                            TryDeleteVerifiedArtifact(prevRetainedPath, previous.RetainedRollbackSha256);
                    }
                }

                // Verify that only expected journaled artifacts remain before allowing Cleaned.
                IReadOnlyList<string> remaining = _storage.EnumerateTransactionArtifacts(livePath);
                return !SlotTransactionRecovery.HasUnexpectedArtifacts(
                    remaining,
                    journalPath,
                    hasVerifiedCurrentRollback ? currentRollbackPath : null,
                    currentRetainedPath);
            }
            catch
            {
                return false;
            }
        }

        internal static bool AliasesAnyPath(string target, params string[] activePaths)
        {
            if (string.IsNullOrEmpty(target) || activePaths == null) return false;
            for (int i = 0; i < activePaths.Length; i++)
            {
                if (!string.IsNullOrEmpty(activePaths[i]) &&
                    HandleBoundFileOps.AreSameCanonicalFile(target, activePaths[i]))
                    return true;
            }
            return false;
        }

        private bool TryRetireOwnedCandidate(
            string livePath,
            string candidatePath,
            string expectedSha256,
            OsFileIdentity? expectedIdentity = null) =>
            TryRetireOwnedCandidateCore(_storage, livePath, candidatePath, expectedSha256, out _, expectedIdentity) ==
            VerifiedFileMutationStatus.Succeeded;

        private VerifiedFileMutationStatus TryRetireOwnedCandidateDetailed(
            string livePath,
            string candidatePath,
            string expectedSha256,
            out Exception transientCause) =>
            TryRetireOwnedCandidateCore(_storage, livePath, candidatePath, expectedSha256, out transientCause, expectedIdentity: null);

        internal static VerifiedFileMutationStatus TryRetireOwnedCandidateCore(
            ISlotTransactionStorage storage,
            string livePath,
            string candidatePath,
            string expectedSha256,
            out Exception transientCause,
            OsFileIdentity? expectedIdentity = null)
        {
            transientCause = null;
            if (string.IsNullOrEmpty(candidatePath) || !VerifiedFileIO.IsSha256Hex(expectedSha256))
                return VerifiedFileMutationStatus.Failed;

            try
            {
                if (storage is FileSlotTransactionStorage fileStorage &&
                    fileStorage.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename)
                {
                    return fileStorage.TryDeleteVerifiedFile(candidatePath, expectedSha256, expectedIdentity, out transientCause);
                }

                if (storage is IExtendedSlotTransactionStorage ext)
                {
                    if (ext.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename)
                        return ext.TryDeleteVerifiedFile(candidatePath, expectedSha256, out transientCause);

                    return ext.TryRetireVerifiedCandidateBoundedPosix(
                        candidatePath,
                        expectedSha256,
                        SlotTransactionPaths.PosixRetiredCandidate(livePath),
                        out transientCause);
                }

                string actual = storage.ComputeSha256(candidatePath);
                if (SlotTransactionPaths.IsMissingDigest(actual))
                    return VerifiedFileMutationStatus.Succeeded;
                if (!SlotTransactionPaths.DigestEquals(actual, expectedSha256))
                    return VerifiedFileMutationStatus.Failed;

                storage.DeleteFile(candidatePath);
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

        internal static IDisposable HoldDurableRollback(ISlotTransactionStorage storage, string path, string digest)
        {
            if (storage is ISlotRollbackLeaseProvider leases)
                return leases.AcquireVerifiedRollback(path, digest);
            if (storage is IExtendedSlotTransactionStorage extended)
            {
                var verified = extended.TryVerifyAndPersistFile(path, digest, out Exception transient);
                if (verified == VerifiedFileMutationStatus.TransientUnavailable)
                    throw transient ?? new IOException("Published rollback is temporarily unavailable.");
                if (verified != VerifiedFileMutationStatus.Succeeded)
                    throw new InvalidDataException("Published rollback does not match the previous slot.");
            }
            else
            {
                PersistOrThrow(storage, path);
                if (!SlotTransactionPaths.DigestEquals(storage.ComputeSha256(path), digest))
                    throw new InvalidDataException("Published rollback does not match the previous slot.");
            }
            return null;
        }

        internal static void PersistOrThrow(ISlotTransactionStorage storage, string path)
        {
            var result = storage.PersistFile(path);
            if (!result.Success)
                throw result.Cause ?? new IOException($"Durability barrier failed: {result.Error}");
        }

        private static bool IsTransient(SlotTransactionRequest request, Exception exception) =>
            request.Profile != null
                ? request.Profile.IsTransient(exception)
                : request.DeferOnTransientIo && VerifiedFileIO.IsTransientStorageIoException(exception);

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
