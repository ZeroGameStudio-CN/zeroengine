using System;
using System.IO;
using System.Text;
using ZeroEngine.Persistence.Core;
using UnityEngine;

namespace ZeroEngine.Persistence
{
    public sealed class SlotTransactionJournalStore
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
                string.IsNullOrEmpty(journal.TransactionId) ||
                journal.SlotTransactionSequence <= 0 ||
                !SlotTransactionJournalValidator.HasSlotIdentity(journal))
            {
                throw new InvalidDataException("Slot transaction journal is invalid.");
            }

            return journal;
        }

        public void CleanupOrphanedTemps()
        {
            string directory = Path.GetDirectoryName(_journalPath) ?? string.Empty;
            string accessDirectory = SlotTransactionPaths.ToFileAccessPath(directory);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(accessDirectory))
                return;

            string pattern = SlotTransactionPaths.JournalTempPattern(_journalPath);
            foreach (string path in Directory.GetFiles(accessDirectory, pattern, SearchOption.TopDirectoryOnly))
                _storage.DeleteFile(path);

            string stagingPattern = SlotTransactionPaths.RollbackStagingPattern(_livePath);
            foreach (string path in Directory.GetFiles(accessDirectory, stagingPattern, SearchOption.TopDirectoryOnly))
            {
                if (SlotTransactionPaths.IsRollbackStaging(_livePath, path))
                    _storage.DeleteFile(path);
            }
        }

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
