using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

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

            var store = new SlotTransactionJournalStore(livePath, _storage);
            SlotTransactionJournal journal;
            try
            {
                ExecuteUnderNonHardProtection(slotId, null, () => store.CleanupOrphanedTemps(), out _);
                journal = store.Read();
            }
            catch (Exception exception)
            {
                return Protect(slotId, $"Unreadable transaction journal: {exception.Message}");
            }

            if (journal != null && !MatchesSlot(journal, slotId))
            {
                return Protect(
                    slotId,
                    $"Transaction journal belongs to a different slot than '{slotId}'.");
            }

            if (journal != null &&
                !SlotTransactionJournalValidator.IsValidForRecovery(
                    journal,
                    requireIdentityAndSequence: true,
                    out string invalidJournalReason))
            {
                return Protect(slotId, invalidJournalReason);
            }

            IReadOnlyList<string> artifacts = _storage.EnumerateTransactionArtifacts(livePath);
            string candidatePath;
            string rollbackPath;
            try
            {
                candidatePath = journal == null
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, journal.CandidateFileName);
                rollbackPath = journal == null
                    ? null
                    : SlotTransactionPaths.ResolveSibling(livePath, journal.RollbackFileName);
            }
            catch (Exception exception)
            {
                return Protect(slotId, $"Invalid transaction artifact path: {exception.Message}");
            }

            bool hasUnjournaled = HasUnexpectedArtifacts(
                artifacts,
                store.JournalPath,
                candidatePath,
                rollbackPath);
            bool liveExists = _storage.FileExists(livePath);

            var evidence = new SlotRecoveryEvidence
            {
                Journal = journal,
                HasUnjournaledArtifacts = hasUnjournaled,
                LiveSha256 = _storage.ComputeSha256(livePath),
                CandidateSha256 = _storage.ComputeSha256(candidatePath),
                RollbackSha256 = _storage.ComputeSha256(rollbackPath),
                LiveTransactionMarker = SafeReadMarker(livePath, readLiveTransactionMarker),
                LiveValid = liveExists
                    ? SafeValidate(livePath, validateSlot)
                    : journal == null || SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256),
                CandidateValid = _storage.FileExists(candidatePath) && SafeValidate(candidatePath, validateSlot),
                RollbackValid = _storage.FileExists(rollbackPath) && SafeValidate(rollbackPath, validateSlot)
            };

            SlotRecoveryDecision decision = SlotTransactionRecoveryResolver.Resolve(evidence, _options);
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
                                    journal.State = SlotTransactionState.Aborted;
                                    journal.LastDurableStep = "StartupAborted";
                                    store.Write(journal);
                                },
                                out SlotTransactionRecoveryResult abortBlocked))
                            return abortBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.FinalizePublishedLive:
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () => FinalizeToCleaned(store, journal),
                                out SlotTransactionRecoveryResult finalizeBlocked))
                            return finalizeBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.RetryCandidatePublish:
                        string retryRollbackPath = SlotTransactionPaths.IsMissingDigest(journal.BaseLiveSha256)
                            ? null
                            : rollbackPath;
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () =>
                                {
                                    _storage.ReplaceLiveWithBackup(candidatePath, livePath, retryRollbackPath);
                                    if (!_storage.PersistFile(livePath).Success ||
                                        !SlotTransactionPaths.DigestEquals(
                                            _storage.ComputeSha256(livePath),
                                            journal.CandidateSha256) ||
                                        !SafeValidate(livePath, validateSlot))
                                    {
                                        throw new InvalidDataException("Retried candidate publish failed validation.");
                                    }

                                    FinalizeToCleaned(store, journal);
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

                                        if (!SlotTransactionPaths.DigestEquals(
                                                _storage.ComputeSha256(livePath),
                                                journal.BaseLiveSha256) &&
                                            !_storage.RestoreVerifiedRollback(
                                                rollbackPath,
                                                livePath,
                                                journal.BaseLiveSha256))
                                        {
                                            throw new InvalidDataException("Verified rollback restore failed.");
                                        }
                                    },
                                    out SlotTransactionRecoveryResult restoreBlocked))
                                return restoreBlocked;
                        }

                        if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), journal.BaseLiveSha256) ||
                            !SafeValidate(livePath, validateSlot))
                        {
                            throw new InvalidDataException("Verified rollback restore failed.");
                        }

                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () =>
                                {
                                    journal.State = SlotTransactionState.RolledBack;
                                    journal.LastDurableStep = "StartupRollbackRestored";
                                    store.Write(journal);
                                },
                                out SlotTransactionRecoveryResult rolledBackBlocked))
                            return rolledBackBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    case SlotRecoveryAction.RetireCompletedEvidence:
                        if (!ExecuteUnderNonHardProtection(
                                slotId,
                                decision,
                                () => ArchiveAndRetireCompletedEvidence(
                                    slotId,
                                    livePath,
                                    store.JournalPath,
                                    artifacts,
                                    evidence.LiveSha256),
                                out SlotTransactionRecoveryResult retireBlocked))
                            return retireBlocked;
                        ClearResolvedProtectionIfUnchanged(slotId, canClearInitialTransactionGuard, initialProtectionVersion);
                        return Success(decision);

                    default:
                        return Protect(slotId, decision.Reason, decision);
                }
            }
            catch (Exception exception)
            {
                return Protect(
                    slotId,
                    $"Startup recovery action {decision.Action} failed: {exception.Message}",
                    decision);
            }
        }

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

        internal static bool HasUnexpectedArtifacts(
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

            if (!string.IsNullOrEmpty(journal.SlotId))
                return StringComparer.Ordinal.Equals(journal.SlotId, slotId);

            return journal.SlotIndex > 0 &&
                   int.TryParse(slotId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                   parsed == journal.SlotIndex;
        }

        private static void FinalizeToCleaned(
            SlotTransactionJournalStore store,
            SlotTransactionJournal journal)
        {
            if (journal.State < SlotTransactionState.Committed)
            {
                journal.State = SlotTransactionState.Committed;
                journal.LastDurableStep = "StartupCommitted";
                store.Write(journal);
            }

            if (journal.State == SlotTransactionState.Committed)
            {
                journal.State = SlotTransactionState.Cleaned;
                journal.LastDurableStep = "StartupCleaned";
                store.Write(journal);
            }
        }

        private bool SafeValidate(string path, Func<string, bool> validateSlot)
        {
            if (!_storage.FileExists(path))
                return false;

            try
            {
                return validateSlot(path);
            }
            catch
            {
                return false;
            }
        }

        private SlotTransactionMarker SafeReadMarker(
            string path,
            Func<string, SlotTransactionMarker> readMarker)
        {
            if (readMarker == null || !_storage.FileExists(path))
                return null;

            try
            {
                return readMarker(path);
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
                throw new IOException("Completed transaction live changed before evidence archive.");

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

            if (!SlotTransactionPaths.DigestEquals(_storage.ComputeSha256(livePath), expectedLiveSha256))
                throw new IOException("Completed transaction live changed during evidence archive.");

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
