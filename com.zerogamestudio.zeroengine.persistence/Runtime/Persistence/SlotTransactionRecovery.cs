using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ZeroEngine.Persistence
{
    public sealed class SlotTransactionRecovery
    {
        private const string RecoveryDirectoryName = "SaveRecovery";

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

            var store = new SlotTransactionJournalStore(livePath, _storage);
            SlotTransactionJournal journal;
            try
            {
                store.CleanupOrphanedTemps();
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
                    : journal == null || StringComparer.Ordinal.Equals(
                        journal.BaseLiveSha256,
                        SlotTransactionPaths.MissingDigest),
                CandidateValid = _storage.FileExists(candidatePath) && SafeValidate(candidatePath, validateSlot),
                RollbackValid = _storage.FileExists(rollbackPath) && SafeValidate(rollbackPath, validateSlot)
            };

            SlotRecoveryDecision decision = SlotTransactionRecoveryResolver.Resolve(evidence, _options);
            try
            {
                switch (decision.Action)
                {
                    case SlotRecoveryAction.AcceptLive:
                        _writeProtection.Clear(slotId);
                        return Success(decision);

                    case SlotRecoveryAction.AbortCandidateKeepLive:
                        journal.State = SlotTransactionState.Aborted;
                        journal.LastDurableStep = "StartupAborted";
                        store.Write(journal);
                        _writeProtection.Clear(slotId);
                        return Success(decision);

                    case SlotRecoveryAction.FinalizePublishedLive:
                        FinalizeToCleaned(store, journal);
                        _writeProtection.Clear(slotId);
                        return Success(decision);

                    case SlotRecoveryAction.RetryCandidatePublish:
                        _storage.ReplaceLiveWithBackup(candidatePath, livePath, rollbackPath);
                        if (!_storage.PersistFile(livePath).Success ||
                            !StringComparer.Ordinal.Equals(
                                _storage.ComputeSha256(livePath),
                                journal.CandidateSha256) ||
                            !SafeValidate(livePath, validateSlot))
                        {
                            throw new InvalidDataException("Retried candidate publish failed validation.");
                        }

                        FinalizeToCleaned(store, journal);
                        _writeProtection.Clear(slotId);
                        return Success(decision);

                    case SlotRecoveryAction.RestoreRollback:
                        if (!_storage.RestoreVerifiedRollback(
                                rollbackPath,
                                livePath,
                                journal.BaseLiveSha256) ||
                            !SafeValidate(livePath, validateSlot))
                        {
                            throw new InvalidDataException("Verified rollback restore failed.");
                        }

                        journal.State = SlotTransactionState.RolledBack;
                        journal.LastDurableStep = "StartupRollbackRestored";
                        store.Write(journal);
                        _writeProtection.Clear(slotId);
                        return Success(decision);

                    case SlotRecoveryAction.RetireCompletedEvidence:
                        ArchiveAndRetireCompletedEvidence(
                            slotId,
                            livePath,
                            store.JournalPath,
                            artifacts,
                            evidence.LiveSha256);
                        _writeProtection.Clear(slotId);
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

        internal static bool HasUnexpectedArtifacts(
            IReadOnlyList<string> artifacts,
            params string[] knownPaths)
        {
            try
            {
                StringComparer comparer = Path.DirectorySeparatorChar == '\\'
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                var known = new HashSet<string>(
                    knownPaths
                        .Where(path => !string.IsNullOrEmpty(path))
                        .Select(Path.GetFullPath),
                    comparer);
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
            if (!StringComparer.Ordinal.Equals(_storage.ComputeSha256(livePath), expectedLiveSha256))
                throw new IOException("Completed transaction live changed before evidence archive.");

            string safeSlotToken = SlotTransactionPaths.SanitizeToken(slotId, nameof(slotId));
            string liveDirectory = Path.GetDirectoryName(livePath) ?? string.Empty;
            string recoveryRoot = Path.Combine(liveDirectory, RecoveryDirectoryName);
            string evidenceDirectory = Path.Combine(
                recoveryRoot,
                $"{safeSlotToken}_CompletedTransaction_{DateTime.UtcNow:yyyyMMddTHHmmssfffZ}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(evidenceDirectory);

            StringComparer pathComparer = Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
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
                try
                {
                    File.Copy(sourcePath, destinationPath, overwrite: false);
                }
                catch (IOException exception) when (File.Exists(destinationPath))
                {
                    if (!StringComparer.Ordinal.Equals(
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

                if (!StringComparer.Ordinal.Equals(
                        _storage.ComputeSha256(sourcePath),
                        _storage.ComputeSha256(destinationPath)))
                {
                    throw new IOException("Completed transaction evidence digest verification failed.");
                }
            }

            if (!StringComparer.Ordinal.Equals(_storage.ComputeSha256(livePath), expectedLiveSha256))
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
                if (!Directory.Exists(recoveryRoot))
                    return;

                int keep = Math.Max(0, _options.CompletedEvidenceRetentionCount);
                DirectoryInfo[] directories = new DirectoryInfo(recoveryRoot)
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
