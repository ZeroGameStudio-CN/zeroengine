using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace ZeroEngine.Leaderboards.Trusted
{
    /// <summary>
    /// Pure-C# atomic disk store for trusted leaderboard run journals.
    /// Preserves `.pending` terminal index markers written BEFORE `.next` atomic file replacement,
    /// coalesces latest full-outbox snapshots on a single background writer, and prunes only
    /// completed terminal journals older than retention while guarding against symlinks/reparse points.
    /// </summary>
    public sealed class AtomicLeaderboardRunFileStore : ITrustedLeaderboardAsyncRunStore
    {
        private readonly string path;
        private readonly object writeGate = new();
        private WriteSnapshot queuedWrite;
        private TaskCompletionSource<bool> writer;

        private sealed class WriteSnapshot
        {
            internal readonly byte[] Bytes;
            internal readonly bool PendingTerminal;

            internal WriteSnapshot(byte[] bytes, bool pendingTerminal)
            {
                Bytes = bytes;
                PendingTerminal = pendingTerminal;
            }
        }

        public string FilePath => path;

        public AtomicLeaderboardRunFileStore(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Journal path is required.", nameof(path));
            this.path = Path.GetFullPath(path);
        }

        public LeaderboardRunJournal Load()
        {
            if (!File.Exists(path))
                return null;
            if (new FileInfo(path).Length > TrustedLeaderboardJson.MaxJournalBytes)
                throw new InvalidDataException("Leaderboard journal exceeds the size limit.");
            return TrustedLeaderboardJson.DeserializeJournal(File.ReadAllText(path, Encoding.UTF8));
        }

        /// <summary>
        /// Prunes completed terminal journals (published/revoked/rejected) older than <paramref name="olderThanUtc"/>.
        /// Never removes pending, ambiguous, or review records, and never follows filesystem links.
        /// </summary>
        public static int PruneCompleted(string directory, DateTime olderThanUtc)
        {
            if (string.IsNullOrEmpty(directory) ||
                !Directory.Exists(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return 0;

            int inspected = 0, removed = 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (++inspected > 256 || removed >= 32)
                    break;
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) ||
                    File.Exists(file + ".pending") ||
                    File.GetLastWriteTimeUtc(file) >= olderThanUtc ||
                    (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                try
                {
                    var journal = new AtomicLeaderboardRunFileStore(file).Load();
                    if (journal?.receipt?.state is not ("published" or "revoked" or "rejected"))
                        continue;
                    File.Delete(file);
                    removed++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // An unavailable/malformed journal is preserved, never an eligibility failure.
                }
            }
            return removed;
        }

        public void Save(LeaderboardRunJournal journal) => SaveAsync(journal).GetAwaiter().GetResult();

        public Task SaveAsync(LeaderboardRunJournal journal)
        {
            if (journal == null)
                throw new ArgumentNullException(nameof(journal));

            int pendingCount = journal.pending?.Count ?? 0;
            bool pendingTerminal = (journal.receipt != null &&
                (journal.receipt.state is "writing" or "ready" ||
                 journal.receipt.state == "active" && (journal.finishQueued || journal.locallyRevoked) && pendingCount > 0)) ||
                (journal.receipt == null && !string.IsNullOrEmpty(journal.pendingStart?.clientRunId) &&
                 !journal.locallyRevoked && journal.finishQueued && pendingCount > 0);

            // Freeze mutable journal serialization on the caller. The writer only touches immutable bytes.
            var snapshot = new WriteSnapshot(
                Encoding.UTF8.GetBytes(TrustedLeaderboardJson.SerializeJournal(journal)),
                pendingTerminal);
            lock (writeGate)
            {
                // Each snapshot is the whole outbox. The latest pending one includes all retained work.
                queuedWrite = snapshot;
                return StartWriterLocked();
            }
        }

        public Task WaitForPendingWritesAsync()
        {
            lock (writeGate)
                return StartWriterLocked();
        }

        private Task StartWriterLocked()
        {
            if (writer != null)
                return writer.Task;
            if (queuedWrite == null)
                return Task.CompletedTask;

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            writer = completion;
            _ = Task.Run(() => WriteQueuedSnapshots(completion));
            return completion.Task;
        }

        private void WriteQueuedSnapshots(TaskCompletionSource<bool> completion)
        {
            while (true)
            {
                WriteSnapshot snapshot;
                lock (writeGate)
                {
                    snapshot = queuedWrite;
                    queuedWrite = null;
                    if (snapshot == null)
                        writer = null;
                }

                if (snapshot == null)
                {
                    completion.SetResult(true);
                    return;
                }

                try
                {
                    Write(snapshot);
                }
                catch (Exception error)
                {
                    lock (writeGate)
                    {
                        queuedWrite ??= snapshot;
                        writer = null;
                    }
                    completion.SetException(error);
                    // A caller may enqueue first and await the retry later through the sender.
                    _ = completion.Task.Exception;
                    return;
                }
            }
        }

        private void Write(WriteSnapshot snapshot)
        {
            string parentDir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            string marker = path + ".pending";
            // Index pending terminal records before data commit; clear only after a durable terminal receipt.
            if (snapshot.PendingTerminal)
            {
                using (var index = new FileStream(marker, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                    index.Flush(true);
            }

            string temporary = path + ".next";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(snapshot.Bytes, 0, snapshot.Bytes.Length);
                stream.Flush(true);
            }

            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);

            if (!snapshot.PendingTerminal && File.Exists(marker))
                File.Delete(marker);
        }
    }
}
