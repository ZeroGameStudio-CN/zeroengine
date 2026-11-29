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
            if (!request.AllowProtectedSlotWrite && !_writeProtection.IsWriteAllowed(request.SlotId))
                return Failed(SlotTransactionStatus.ReadOnly, "The slot is protected read-only.");
            if (!_storage.Capabilities.TransactionWriterEnabled)
                return Failed(SlotTransactionStatus.Deferred, _storage.Capabilities.DisabledReason);

            object gate = GetGate(request.SlotId);
            if (!Monitor.TryEnter(gate))
                return Failed(SlotTransactionStatus.Busy, "Another slot transaction is active.");

            try
            {
                return ExecuteLocked(request);
            }
            finally
            {
                Monitor.Exit(gate);
            }
        }

        private SlotTransactionResult ExecuteLocked(SlotTransactionRequest request)
        {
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
                string mismatchReason = "Existing transaction journal does not match target SlotId.";
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    mismatchReason);
                return Failed(SlotTransactionStatus.ReadOnly, mismatchReason);
            }

            if (previous == null && _storage.EnumerateTransactionArtifacts(request.LivePath).Count > 0)
            {
                const string reason = "Transaction artifacts exist without a readable authoritative journal.";
                _writeProtection.Protect(
                    request.SlotId,
                    SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous,
                    reason);
                return Failed(SlotTransactionStatus.ReadOnly, reason);
            }

            if (previous != null && !IsTerminalState(previous.State))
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

            string transactionId = Guid.NewGuid().ToString("N");
            long sequence = Math.Max(
                Math.Max(request.MinimumTransactionSequence, previous?.SlotTransactionSequence ?? 0L),
                liveSequence) + 1L;
            string candidatePath = SlotTransactionPaths.Candidate(request.LivePath, transactionId);
            string rollbackPath = SlotTransactionPaths.Rollback(request.LivePath, transactionId);
            string baseSha = _storage.ComputeSha256(request.LivePath);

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
                if (!StringComparer.Ordinal.Equals(currentLiveSha, baseSha))
                    throw new IOException("Canonical live changed after candidate creation (stale writer conflict).");

                journal.RollbackSha256 = baseSha;
                journal.State = SlotTransactionState.Publishing;
                journal.LastDurableStep = "Publishing";
                journalStore.Write(journal);
                publishingStarted = true;

                request.BeforePublish?.Invoke(journal.Copy());

                _storage.ReplaceLiveWithBackup(candidatePath, request.LivePath, rollbackPath);
                SlotStorageOperationResult livePersisted = _storage.PersistFile(request.LivePath);
                if (!livePersisted.Success)
                {
                    throw new IOException(
                        $"Live durability barrier failed: {livePersisted.Error}",
                        livePersisted.Cause);
                }

                string publishedSha = _storage.ComputeSha256(request.LivePath);
                if (!StringComparer.Ordinal.Equals(publishedSha, journal.CandidateSha256) ||
                    !request.ValidateSlot(request.LivePath))
                {
                    throw new InvalidDataException("Published live failed digest or content validation.");
                }

                bool hasRollback = !StringComparer.Ordinal.Equals(
                    journal.RollbackSha256,
                    SlotTransactionPaths.MissingDigest);
                if (hasRollback &&
                    !StringComparer.Ordinal.Equals(
                        _storage.ComputeSha256(rollbackPath),
                        journal.RollbackSha256))
                {
                    throw new InvalidDataException("Published rollback does not match the previous slot.");
                }

                request.BeforeCommit?.Invoke(journal.Copy());

                journal.State = SlotTransactionState.Committed;
                journal.LastDurableStep = "Committed";
                journalStore.Write(journal);

                journal.State = SlotTransactionState.Cleaned;
                journal.LastDurableStep = "Cleaned";
                journalStore.Write(journal);

                CleanupSupersededArtifacts(request.LivePath, rollbackPath, hasRollback);
                _writeProtection.Clear(request.SlotId);

                return new SlotTransactionResult
                {
                    Status = SlotTransactionStatus.Committed,
                    Journal = journal.Copy()
                };
            }
            catch (Exception exception)
            {
                bool baseRestored = !publishingStarted || TryRestoreBase(
                    request,
                    journal,
                    rollbackPath,
                    transactionId);
                if (baseRestored)
                {
                    TryTerminate(
                        journalStore,
                        journal,
                        publishingStarted
                            ? SlotTransactionState.RolledBack
                            : SlotTransactionState.Aborted,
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

        private bool TryRestoreBase(
            SlotTransactionRequest request,
            SlotTransactionJournal journal,
            string rollbackPath,
            string transactionId)
        {
            try
            {
                if (StringComparer.Ordinal.Equals(
                        _storage.ComputeSha256(request.LivePath),
                        journal.BaseLiveSha256))
                {
                    return true;
                }

                if (StringComparer.Ordinal.Equals(
                        journal.BaseLiveSha256,
                        SlotTransactionPaths.MissingDigest))
                {
                    if (_storage.FileExists(request.LivePath))
                    {
                        _storage.Quarantine(request.LivePath, "failed-publish-" + transactionId);
                        _storage.DeleteFile(request.LivePath);
                    }

                    return StringComparer.Ordinal.Equals(
                        _storage.ComputeSha256(request.LivePath),
                        SlotTransactionPaths.MissingDigest);
                }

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

        private static void TryTerminate(
            SlotTransactionJournalStore store,
            SlotTransactionJournal journal,
            SlotTransactionState terminalState,
            string error)
        {
            try
            {
                journal.State = terminalState;
                journal.LastDurableStep = terminalState + ": " + error;
                store.Write(journal);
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
                foreach (string artifact in _storage.EnumerateTransactionArtifacts(livePath))
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(artifact, currentRollback))
                        continue;

                    if (artifact.EndsWith(".candidate", StringComparison.OrdinalIgnoreCase) ||
                        (hasVerifiedCurrentRollback &&
                         artifact.EndsWith(".rollback", StringComparison.OrdinalIgnoreCase)))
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

        private static bool IsTerminalState(SlotTransactionState state) =>
            state == SlotTransactionState.Cleaned ||
            state == SlotTransactionState.Aborted ||
            state == SlotTransactionState.RolledBack;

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
    }
}
