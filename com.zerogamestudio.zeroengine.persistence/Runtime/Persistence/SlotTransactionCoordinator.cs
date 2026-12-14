using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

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

            string transactionId = Guid.NewGuid().ToString("N");
            long sequence = highestSequence + 1L;
            string candidatePath = SlotTransactionPaths.Candidate(request.LivePath, transactionId);
            string rollbackPath = SlotTransactionPaths.Rollback(request.LivePath, transactionId);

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
                RollbackFileName = Path.GetFileName(rollbackPath)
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

                string publishRollbackPath = SlotTransactionPaths.IsMissingDigest(baseSha) ? null : rollbackPath;
                replaceAttempted = true;
                _storage.ReplaceLiveWithBackup(candidatePath, request.LivePath, publishRollbackPath);

                SlotStorageOperationResult livePersisted = _storage.PersistFile(request.LivePath);
                if (!livePersisted.Success)
                {
                    throw new IOException(
                        $"Live durability barrier failed: {livePersisted.Error}",
                        livePersisted.Cause);
                }

                string publishedSha = _storage.ComputeSha256(request.LivePath);
                if (!SlotTransactionPaths.DigestEquals(publishedSha, journal.CandidateSha256) ||
                    !request.ValidateSlot(request.LivePath))
                {
                    throw new InvalidDataException("Published live failed digest or content validation.");
                }

                bool hasRollback = !SlotTransactionPaths.IsMissingDigest(journal.RollbackSha256);
                if (hasRollback &&
                    !SlotTransactionPaths.DigestEquals(
                        _storage.ComputeSha256(rollbackPath),
                        journal.RollbackSha256))
                {
                    throw new InvalidDataException("Published rollback does not match the previous slot.");
                }

                request.BeforeCommit?.Invoke(journal.Copy());

                journal.State = SlotTransactionState.Committed;
                journal.LastDurableStep = "Committed";
                journalStore.Write(journal);
                committedDurably = true;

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

                CleanupSupersededArtifacts(request.LivePath, rollbackPath, hasRollback);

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
                TryTerminate(
                    journalStore,
                    journal,
                    SlotTransactionState.Aborted,
                    blocked.Message);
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
                        TryTerminate(journalStore, journal, SlotTransactionState.Aborted, exception.Message);
                        return Failed(SlotTransactionStatus.Deferred, exception.Message, journal, exception);
                    }

                    if (!publishingStarted)
                    {
                        TryTerminate(journalStore, journal, SlotTransactionState.Aborted, exception.Message);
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

                bool baseRestored = TryRestoreBase(
                    request,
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
                    return Failed(SlotTransactionStatus.Deferred, exception.Message, journal, exception);
                }

                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    $"Transaction {transactionId} failed during publish: {exception.Message}");
                return Failed(SlotTransactionStatus.ReadOnly, exception.Message, journal, exception);
            }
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
            SlotTransactionJournal journal,
            string rollbackPath,
            string transactionId)
        {
            try
            {
                string currentLiveSha = _storage.ComputeSha256(request.LivePath);
                if (SlotTransactionPaths.DigestEquals(currentLiveSha, journal.BaseLiveSha256))
                    return true;

                if (SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256))
                {
                    if (string.IsNullOrEmpty(journal.CandidateSha256))
                        return false;

                    // Only quarantine and remove live if it provably matches this transaction's candidate;
                    // never delete a foreign file written by another actor.
                    if (!SlotTransactionPaths.DigestEquals(currentLiveSha, journal.CandidateSha256))
                        return false;

                    _storage.Quarantine(request.LivePath, "failed-publish-" + transactionId);
                    if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(request.LivePath), journal.CandidateSha256))
                        return false;
                    _storage.DeleteFile(request.LivePath);

                    return SlotTransactionPaths.IsMissingDigest(_storage.ComputeSha256(request.LivePath));
                }

                // For existing slots, only overwrite live with rollback if live is missing, matches our
                // candidate, or fails validation. Preserve valid third-party writes for arbitration.
                bool liveIsMissing = SlotTransactionPaths.IsMissingDigest(currentLiveSha);
                bool liveIsOurCandidate = SlotTransactionPaths.DigestEquals(currentLiveSha, journal.CandidateSha256);
                bool liveIsCorrupt = !liveIsMissing && !SafeValidate(request.ValidateSlot, request.LivePath);
                if (!liveIsMissing && !liveIsOurCandidate && !liveIsCorrupt)
                    return false;

                if (_storage.FileExists(request.LivePath))
                    _storage.Quarantine(request.LivePath, "failed-publish-" + transactionId);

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

        private static bool SafeValidate(Func<string, bool> validateSlot, string path)
        {
            try
            {
                return validateSlot(path);
            }
            catch
            {
                return false;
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

        private void CleanupSupersededArtifacts(
            string livePath,
            string currentRollback,
            bool hasVerifiedCurrentRollback)
        {
            try
            {
                StringComparer pathComparer = SlotTransactionPaths.PathComparer;
                foreach (string artifact in _storage.EnumerateTransactionArtifacts(livePath))
                {
                    if (pathComparer.Equals(artifact, currentRollback))
                        continue;

                    if (artifact.EndsWith(SlotTransactionPaths.CandidateSuffix, StringComparison.OrdinalIgnoreCase) ||
                        (hasVerifiedCurrentRollback &&
                         artifact.EndsWith(SlotTransactionPaths.RollbackSuffix, StringComparison.OrdinalIgnoreCase)))
                    {
                        _storage.DeleteFile(artifact);
                    }
                }
            }
            catch
            {
                // Cleanup is best effort. The current journal and rollback remain authoritative.
            }
        }

        private static bool MatchesJournalSlot(
            SlotTransactionJournal journal,
            string slotId,
            int legacySlotIndex)
        {
            if (!string.IsNullOrEmpty(journal.SlotId))
                return StringComparer.Ordinal.Equals(journal.SlotId, slotId);

            if (legacySlotIndex > 0 && journal.SlotIndex == legacySlotIndex)
                return true;

            return journal.SlotIndex > 0 &&
                   int.TryParse(slotId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                   parsed == journal.SlotIndex;
        }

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
