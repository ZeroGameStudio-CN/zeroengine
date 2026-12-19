using System;
using System.IO;
using System.Text;
using ZeroEngine.Persistence.Core;
using UnityEngine;

namespace ZeroEngine.Persistence
{
    public sealed class SlotTransactionJournalStore : ISlotTransactionJournalStore
    {
        private readonly string _journalPath;
        private readonly string _livePath;
        private readonly ISlotTransactionStorage _storage;

        public SlotTransactionJournalStore(string livePath, ISlotTransactionStorage storage)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _livePath = livePath;
            _journalPath = SlotTransactionPaths.Journal(livePath);
        }

        public string JournalPath => _journalPath;

        public SlotTransactionJournal Read()
        {
            if (!_storage.FileExists(_journalPath))
                return null;

            string json;
            using (Stream stream = _storage.OpenReadback(_journalPath))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                json = reader.ReadToEnd();
            }

            SlotTransactionJournal journal;
            try
            {
                journal = JsonUtility.FromJson<SlotTransactionJournal>(json);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException("Slot transaction journal is malformed.", exception);
            }

            if (journal == null ||
                journal.JournalSchemaVersion != SlotTransactionPaths.CurrentJournalSchemaVersion ||
                !SlotTransactionPaths.IsValidTransactionId(journal.TransactionId) ||
                journal.SlotTransactionSequence <= 0 ||
                !SlotTransactionJournalValidator.HasSlotIdentity(journal))
            {
                throw new InvalidDataException("Slot transaction journal is invalid.");
            }

            return journal;
        }

        public void CleanupOrphanedTemps(SlotTransactionJournal authoritativeJournal = null)
        {
            string directory = Path.GetDirectoryName(_journalPath) ?? string.Empty;
            string accessDirectory = SlotTransactionPaths.ToFileAccessPath(directory);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(accessDirectory))
                return;

            string pattern = SlotTransactionPaths.JournalTempPattern(_journalPath);
            foreach (string rawPath in Directory.GetFiles(accessDirectory, pattern, SearchOption.TopDirectoryOnly))
            {
                string path = VerifiedFileIO.StripExtendedPathPrefix(rawPath);
                if (CanSafelyDeleteOrphanedJournalTemp(path, authoritativeJournal))
                    _storage.DeleteFile(path);
            }

            string liveSha = null;
            string stagingPattern = SlotTransactionPaths.RollbackStagingPattern(_livePath);
            foreach (string rawPath in Directory.GetFiles(accessDirectory, stagingPattern, SearchOption.TopDirectoryOnly))
            {
                string path = VerifiedFileIO.StripExtendedPathPrefix(rawPath);
                if (!SlotTransactionPaths.IsRollbackStaging(_livePath, path))
                    continue;
                if (liveSha == null)
                {
                    try { liveSha = _storage.ComputeSha256(_livePath); }
                    catch { liveSha = string.Empty; }
                }
                if (CanSafelyDeleteOrphanedRollbackStaging(path, authoritativeJournal, liveSha))
                    _storage.DeleteFile(path);
            }
        }

        private bool CanSafelyDeleteOrphanedJournalTemp(string path, SlotTransactionJournal authoritativeJournal)
        {
            if (string.IsNullOrEmpty(path) ||
                path.IndexOf(AtomicFileOps.ExchangeConflictInfix, StringComparison.Ordinal) >= 0)
                return false;

            if (HandleBoundFileOps.AreSameCanonicalFile(path, _livePath) ||
                HandleBoundFileOps.AreSameCanonicalFile(path, _journalPath))
                return false;

            VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                path, out OsFileIdentity id, out bool missing, out _);
            if (missing || probe != VerifiedFileMutationStatus.Succeeded || !id.IsRegularFile)
                return false;

            try
            {
                using Stream stream = _storage.OpenReadback(path);
                if (stream.Length == 0)
                    return true;
                if (authoritativeJournal == null || stream.Length > 1024 * 1024)
                    return false;

                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string json = reader.ReadToEnd();
                SlotTransactionJournal parsed = JsonUtility.FromJson<SlotTransactionJournal>(json);
                if (parsed == null)
                    return false;

                bool isByteIdentical = false;
                if (parsed.State == authoritativeJournal.State)
                {
                    string tempSha = _storage.ComputeSha256(path);
                    string authSha = _storage.ComputeSha256(_journalPath);
                    isByteIdentical = VerifiedFileIO.IsSha256Hex(tempSha) &&
                                      VerifiedFileIO.IsSha256Hex(authSha) &&
                                      SlotTransactionPaths.DigestEquals(tempSha, authSha);
                }

                return SlotTransactionJournalValidator.IsValidSameTransactionHistoryTemp(
                    parsed,
                    authoritativeJournal,
                    isByteIdentical);
            }
            catch
            {
                return false;
            }
        }

        private bool CanSafelyDeleteOrphanedRollbackStaging(
            string path,
            SlotTransactionJournal authoritativeJournal,
            string liveSha)
        {
            if (string.IsNullOrEmpty(path) ||
                path.IndexOf(AtomicFileOps.ExchangeConflictInfix, StringComparison.Ordinal) >= 0)
                return false;

            if (HandleBoundFileOps.AreSameCanonicalFile(path, _livePath) ||
                HandleBoundFileOps.AreSameCanonicalFile(path, _journalPath))
                return false;

            VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                path, out OsFileIdentity id, out bool missing, out _);
            if (missing || probe != VerifiedFileMutationStatus.Succeeded || !id.IsRegularFile)
                return false;

            try
            {
                using (Stream s = _storage.OpenReadback(path))
                {
                    if (s.Length == 0)
                        return true;
                }

                string stagingSha = _storage.ComputeSha256(path);
                if (!VerifiedFileIO.IsSha256Hex(stagingSha))
                    return false;

                if (MatchesOwnedSlotDigest(stagingSha, liveSha))
                    return true;
                if (authoritativeJournal != null &&
                    (MatchesOwnedSlotDigest(stagingSha, authoritativeJournal.BaseLiveSha256) ||
                     MatchesOwnedSlotDigest(stagingSha, authoritativeJournal.RollbackSha256) ||
                     MatchesOwnedSlotDigest(stagingSha, authoritativeJournal.ExpectedRotatedRollbackSha256) ||
                     MatchesOwnedSlotDigest(stagingSha, authoritativeJournal.RetainedRollbackSha256) ||
                     MatchesOwnedSlotDigest(stagingSha, authoritativeJournal.SupersededRollbackSha256)))
                {
                    return true;
                }

                // Unrecognized non-empty content may be a swapped-out third-party rollback file;
                // preserve it so recovery arbitration protects the slot.
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool MatchesOwnedSlotDigest(string actualSha, string expectedSha) =>
            !string.IsNullOrEmpty(expectedSha) &&
            VerifiedFileIO.IsSha256Hex(expectedSha) &&
            SlotTransactionPaths.DigestEquals(actualSha, expectedSha);

        public void Write(SlotTransactionJournal journal)
        {
            if (journal == null)
                throw new ArgumentNullException(nameof(journal));

            SlotTransactionJournalValidator.ValidateTransition(Read(), journal);

            byte[] bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(journal));
            AtomicSlotJournalFile.Publish(_journalPath, bytes);

            SlotStorageOperationResult persisted = _storage.PersistFile(_journalPath);
            if (!persisted.Success)
                throw new IOException($"Journal durability barrier failed: {persisted.Error}", persisted.Cause);

            string directory = Path.GetDirectoryName(_journalPath);
            SlotStorageOperationResult directoryPersisted = _storage.PersistDirectoryIfSupported(directory);
            if (directoryPersisted.Status == SlotStorageOperationStatus.Failed)
            {
                throw new IOException(
                    $"Journal directory durability barrier failed: {directoryPersisted.Error}", directoryPersisted.Cause);
            }
        }

        public void Delete()
        {
            _storage.DeleteFile(_journalPath);
        }
    }
}
