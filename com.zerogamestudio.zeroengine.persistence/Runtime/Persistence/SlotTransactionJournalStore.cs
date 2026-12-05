using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Persistence
{
    public sealed class SlotTransactionJournalStore
    {
        private readonly string _journalPath;
        private readonly ISlotTransactionStorage _storage;

        public SlotTransactionJournalStore(string livePath, ISlotTransactionStorage storage)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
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
                journal.JournalSchemaVersion != 1 ||
                string.IsNullOrEmpty(journal.TransactionId) ||
                !HasSlotIdentity(journal))
            {
                throw new InvalidDataException("Slot transaction journal is invalid.");
            }

            return journal;
        }

        public void CleanupOrphanedTemps()
        {
            string directory = Path.GetDirectoryName(_journalPath) ?? string.Empty;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return;

            string pattern = Path.GetFileName(_journalPath) + ".tmp.*";
            foreach (string path in Directory.GetFiles(directory, pattern, SearchOption.TopDirectoryOnly))
                _storage.DeleteFile(path);
        }

        public void Write(SlotTransactionJournal journal)
        {
            if (journal == null)
                throw new ArgumentNullException(nameof(journal));

            ValidateTransition(Read(), journal);

            string tempPath = _journalPath + ".tmp." + Guid.NewGuid().ToString("N");
            string directory = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(journal));
                using (var stream = new FileStream(
                           tempPath,
                           FileMode.CreateNew,
                           FileAccess.Write,
                           FileShare.None,
                           4096,
                           FileOptions.WriteThrough))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(_journalPath))
                    File.Replace(tempPath, _journalPath, null, ignoreMetadataErrors: true);
                else
                    File.Move(tempPath, _journalPath);

                SlotStorageOperationResult persisted = _storage.PersistFile(_journalPath);
                if (!persisted.Success)
                    throw new IOException($"Journal durability barrier failed: {persisted.Error}", persisted.Cause);

                SlotStorageOperationResult directoryPersisted = _storage.PersistDirectoryIfSupported(directory);
                if (directoryPersisted.Status == SlotStorageOperationStatus.Failed)
                {
                    throw new IOException(
                        $"Journal directory durability barrier failed: {directoryPersisted.Error}",
                        directoryPersisted.Cause);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        public void Delete()
        {
            _storage.DeleteFile(_journalPath);
        }

        private static void ValidateTransition(
            SlotTransactionJournal current,
            SlotTransactionJournal next)
        {
            if (next.JournalSchemaVersion != 1 ||
                !HasSlotIdentity(next) ||
                string.IsNullOrEmpty(next.TransactionId) ||
                next.SlotTransactionSequence <= 0)
            {
                throw new InvalidDataException("Journal identity is incomplete.");
            }

            if (current == null)
            {
                if (next.State != SlotTransactionState.Prepared)
                    throw new InvalidOperationException("A transaction must begin at Prepared.");
                return;
            }

            if (!StringComparer.Ordinal.Equals(current.TransactionId, next.TransactionId))
            {
                if (current.State != SlotTransactionState.Cleaned &&
                    current.State != SlotTransactionState.Aborted &&
                    current.State != SlotTransactionState.RolledBack)
                {
                    throw new InvalidOperationException("A prior transaction is still active.");
                }

                if (next.State != SlotTransactionState.Prepared ||
                    next.SlotTransactionSequence <= current.SlotTransactionSequence)
                {
                    throw new InvalidOperationException("A new transaction requires a higher sequence.");
                }

                return;
            }

            if (next.SlotTransactionSequence != current.SlotTransactionSequence)
                throw new InvalidOperationException("A transaction sequence cannot change in place.");
            if (next.State == current.State)
                return;
            if (next.State == SlotTransactionState.Aborted &&
                (int)current.State < (int)SlotTransactionState.Committed)
                return;
            if (next.State == SlotTransactionState.RolledBack &&
                (int)current.State >= (int)SlotTransactionState.Publishing &&
                (int)current.State <= (int)SlotTransactionState.Cleaned)
                return;
            if ((int)next.State != (int)current.State + 1)
                throw new InvalidOperationException($"Illegal journal transition: {current.State} -> {next.State}.");
        }

        private static bool HasSlotIdentity(SlotTransactionJournal journal)
        {
            return !string.IsNullOrWhiteSpace(journal.SlotId) || journal.SlotIndex > 0;
        }
    }
}
