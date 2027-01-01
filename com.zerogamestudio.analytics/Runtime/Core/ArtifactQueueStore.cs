using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// Dual-durable file-backed artifact upload queue store (v13 §5.2):
    ///   - Dual quota pools: 20 items / 150 MiB total split into feedback
    ///     guaranteed pool (10 items / 100 MiB) + flexible pool (10 items / 50 MiB),
    ///     plus >= 200 MiB free disk guard.
    ///   - Windows mode: pre-allocated 20 fixed payload slots (`slot_00.dat`..`slot_19.dat`),
    ///     dual CRC32-protected journals (`queue_journal_a.jsonl`, `queue_journal_b.jsonl`),
    ///     `tombstone_log.jsonl`, `journal_epoch.txt`, and `bootstrap_ready.flag`
    ///     pre-allocation barrier (zero new directory entries on steady-state enqueue;
    ///     WriteThrough + Flush(true) before returning confirmation; tombstone flushed
    ///     FIRST before zeroing slot on delete; compacts at > 256 KiB).
    ///   - POSIX mode: safe filenames `[a-z0-9_-]`, atomic `.tmp` + Flush(true) +
    ///     replace + `fsync(dir)`; tombstone flushed + `fsync(dir)` FIRST on delete.
    ///   - Exclusive startup scan lock runs strictly before any enqueue or scheduler;
    ///     reconciles tombstones (no resurrection) and purges crash_dumps past 7d cutoff.
    /// </summary>
    public sealed class ArtifactQueueStore
    {
        public const int TotalMaxItems = 20;
        public const int FeedbackGuaranteedItems = 10;
        public const int FlexiblePoolItems = 10;
        public const long TotalMaxBytes = 150L * 1024L * 1024L;
        public const long FeedbackGuaranteedBytes = 100L * 1024L * 1024L;
        public const long FlexiblePoolBytes = 50L * 1024L * 1024L;
        public const long MinFreeDiskBytes = 200L * 1024L * 1024L;
        public const long JournalCompactionThresholdBytes = 256L * 1024L;

        private const string JournalAName = "queue_journal_a.jsonl";
        private const string JournalBName = "queue_journal_b.jsonl";
        private const string TombstoneLogName = "tombstone_log.jsonl";
        private const string JournalEpochName = "journal_epoch.txt";
        private const string BootstrapReadyFlagName = "bootstrap_ready.flag";
        private const string PosixQueueFileName = "queue.json";
        private const string LockFileName = ".queue.lock";

        private readonly string _rootDir;
        private readonly bool _useWindowsSlotMode;
        private readonly Func<string, long> _freeDiskBytesProvider;
        private readonly Func<long> _utcNowSecondsProvider;
        private readonly Action<string> _tombstoneFlushHook;
        private readonly object _mutex = new object();

        private readonly List<ArtifactUploadItem> _items = new List<ArtifactUploadItem>();
        private readonly HashSet<string> _tombstones = new HashSet<string>(StringComparer.Ordinal);
        private int _journalEpoch;
        private bool _epochPublishUncertain;
        private bool _initialized;
        private bool _bootstrapBarrierVerified;
        internal Action<string> _epochWriteHook;
        internal Action<string> _afterEpochWriteBeforeFlushHook;

        public bool IsBootstrapBarrierVerified => _bootstrapBarrierVerified;
        public bool IsWindowsSlotMode => _useWindowsSlotMode;
        public string RootDirectory => _rootDir;

        public ArtifactQueueStore(
            string rootDirectory,
            bool? forceWindowsSlotMode = null,
            Func<string, long> freeDiskBytesProvider = null,
            Func<long> utcNowSecondsProvider = null,
            Action<string> tombstoneFlushHook = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("rootDirectory is required", nameof(rootDirectory));
            _rootDir = Path.GetFullPath(rootDirectory);
            _useWindowsSlotMode = forceWindowsSlotMode ?? IsWindowsRuntime();
            _freeDiskBytesProvider = freeDiskBytesProvider ?? DefaultFreeDiskBytes;
            _utcNowSecondsProvider = utcNowSecondsProvider ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _tombstoneFlushHook = tombstoneFlushHook;
        }

        public void Initialize()
        {
            lock (_mutex)
            {
                if (_initialized) return;
                Directory.CreateDirectory(_rootDir);
                using (AcquireExclusiveStartupLock())
                {
                    if (_useWindowsSlotMode)
                        EnsureWindowsPreallocatedSlots();
                    else
                        EnsurePosixBaseFiles();

                    LoadTombstonesLocked();
                    if (_useWindowsSlotMode)
                        LoadWindowsJournalLocked();
                    else
                        LoadPosixQueueLocked();

                    PurgeExpiredCrashDumpsLocked(_utcNowSecondsProvider());
                    _initialized = true;
                }
            }
        }

        public IReadOnlyList<ArtifactUploadItem> GetSnapshot()
        {
            lock (_mutex)
            {
                EnsureInitializedLocked();
                var copy = new List<ArtifactUploadItem>(_items.Count);
                foreach (ArtifactUploadItem item in _items)
                    copy.Add(item.Copy());
                return copy;
            }
        }

        public int Count
        {
            get
            {
                lock (_mutex)
                {
                    EnsureInitializedLocked();
                    return _items.Count;
                }
            }
        }

        public bool TryEnqueueFromFile(
            string sourceFilePath,
            ArtifactUploadItem metadata,
            out string failureCode,
            out string failureReason)
        {
            failureCode = string.Empty;
            failureReason = string.Empty;

            if (metadata == null || string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            {
                failureCode = FeedbackFailureCodes.FileRead;
                failureReason = "source_file_missing";
                return false;
            }
            if (!ArtifactCategories.IsValid(metadata.category))
            {
                failureCode = FeedbackFailureCodes.InvalidRequest;
                failureReason = "invalid_category";
                return false;
            }

            lock (_mutex)
            {
                EnsureInitializedLocked();
                long now = _utcNowSecondsProvider();
                PurgeExpiredCrashDumpsLocked(now);

                string generatedLegacyId = null;
                string key = ItemIdentityKey(metadata);
                if (string.IsNullOrEmpty(key))
                {
                    if (!metadata.isLegacyNoId)
                    {
                        failureCode = FeedbackFailureCodes.InvalidRequest;
                        failureReason = "missing_identity";
                        return false;
                    }

                    generatedLegacyId = Guid.NewGuid().ToString("N");
                    key = (metadata.category ?? ArtifactCategories.Feedback) + ":" + generatedLegacyId;
                }
                if (_tombstones.Contains(key))
                {
                    failureCode = FeedbackFailureCodes.InvalidRequest;
                    failureReason = "already_tombstoned";
                    return false;
                }
                if (_items.Exists(i => ItemIdentityKey(i) == key))
                    return true;

                long fileSize;
                string sha256;
                string md5Base64;
                try
                {
                    ComputeDigests(sourceFilePath, out fileSize, out sha256, out md5Base64);
                }
                catch (Exception exc)
                {
                    failureCode = FeedbackFailureCodes.FileRead;
                    failureReason = exc.GetType().Name;
                    return false;
                }
                if (fileSize <= 0)
                {
                    failureCode = FeedbackFailureCodes.FileRead;
                    failureReason = "file_empty";
                    return false;
                }

                // Check free disk >= 200 MiB and dual quota pools
                long freeBytes = _freeDiskBytesProvider(_rootDir);
                if (freeBytes >= 0 && freeBytes - fileSize < MinFreeDiskBytes)
                {
                    failureCode = FeedbackFailureCodes.QueueFull;
                    failureReason = "insufficient_disk_space";
                    return false;
                }
                if (!CheckDualPoolQuotaLocked(metadata.category, fileSize, out failureReason))
                {
                    failureCode = FeedbackFailureCodes.QueueFull;
                    return false;
                }

                ArtifactUploadItem item = metadata.Copy();
                if (!string.IsNullOrEmpty(generatedLegacyId))
                    item.idempotencyKey = generatedLegacyId;
                item.fileSize = fileSize;
                item.fileSha256 = sha256;
                item.contentMd5Base64 = md5Base64;
                if (item.createdAtUtc <= 0) item.createdAtUtc = now;
                item.updatedAtUtc = now;
                if (item.category == ArtifactCategories.CrashDump && item.localMaxRetentionUtc <= 0)
                    item.localMaxRetentionUtc = item.createdAtUtc + ArtifactTransportPolicy.CrashDumpLocalRetentionSeconds;

                try
                {
                    if (_useWindowsSlotMode)
                    {
                        EnsureEpochSyncedBeforeMutationLocked();
                        int slotIndex = FindFreeSlotIndexLocked();
                        if (slotIndex < 0)
                        {
                            failureCode = FeedbackFailureCodes.QueueFull;
                            failureReason = "no_free_slot";
                            return false;
                        }
                        string slotPath = GetSlotPath(slotIndex);
                        CopyFileWriteThrough(sourceFilePath, slotPath);
                        item.slotIndex = slotIndex;
                        item.payloadPath = slotPath;
                        AppendWindowsJournalRecordLocked("UPSERT", item);
                        _items.Add(item);
                        MaybeCompactWindowsJournalBestEffortLocked();
                    }
                    else
                    {
                        string safeId = SanitizeSafeId(ItemIdentityKey(item));
                        string binPath = Path.Combine(_rootDir, safeId + ".bin");
                        string metaPath = Path.Combine(_rootDir, safeId + ".meta.json");
                        WriteFileAtomicPosix(sourceFilePath, binPath);
                        item.slotIndex = -1;
                        item.payloadPath = binPath;
                        WriteTextAtomicPosix(JsonUtility.ToJson(item), metaPath);
                        var next = new List<ArtifactUploadItem>(_items) { item };
                        WritePosixQueueIndexLocked(next);
                        _items.Add(item);
                    }

                    return true;
                }
                catch (Exception exc)
                {
                    failureCode = FeedbackFailureCodes.QueuePersistence;
                    failureReason = exc.GetType().Name;
                    return false;
                }
            }
        }

        public bool TryUpdateItem(ArtifactUploadItem updated)
        {
            if (updated == null) return false;
            lock (_mutex)
            {
                EnsureInitializedLocked();
                string key = ItemIdentityKey(updated);
                int idx = _items.FindIndex(i => ItemIdentityKey(i) == key);
                if (idx < 0) return false;

                ArtifactUploadItem copy = updated.Copy();
                copy.updatedAtUtc = _utcNowSecondsProvider();
                try
                {
                    if (_useWindowsSlotMode)
                    {
                        EnsureEpochSyncedBeforeMutationLocked();
                        AppendWindowsJournalRecordLocked("UPSERT", copy);
                        _items[idx] = copy;
                        MaybeCompactWindowsJournalBestEffortLocked();
                    }
                    else
                    {
                        string safeId = SanitizeSafeId(key);
                        WriteTextAtomicPosix(JsonUtility.ToJson(copy), Path.Combine(_rootDir, safeId + ".meta.json"));
                        var next = new List<ArtifactUploadItem>(_items);
                        next[idx] = copy;
                        WritePosixQueueIndexLocked(next);
                        _items[idx] = copy;
                    }
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Terminal delete: ALWAYS flushes tombstone_log.jsonl FIRST (hard-aborts on failure!)
        /// before zeroing slot / removing payload so power loss can NEVER resurrect deleted items.
        /// </summary>
        public bool TryRemoveTerminal(string identityKey, string reason)
        {
            if (string.IsNullOrWhiteSpace(identityKey)) return false;
            lock (_mutex)
            {
                EnsureInitializedLocked();
                return TryRemoveTerminalLocked(identityKey, reason);
            }
        }

        private bool TryRemoveTerminalLocked(string identityKey, string reason)
        {
            int idx = _items.FindIndex(i => ItemIdentityKey(i) == identityKey);
            if (idx < 0) return false;
            ArtifactUploadItem target = _items[idx];

            // Step 1: Flush durable tombstone FIRST; abort on ANY failure!
            try
            {
                AppendTombstoneLocked(identityKey, reason);
            }
            catch (Exception)
            {
                return false;
            }

            // Step 2: Remove from active in-memory queue and clean payload
            _tombstones.Add(identityKey);
            _items.RemoveAt(idx);

            try
            {
                if (_useWindowsSlotMode)
                {
                    if (target.slotIndex >= 0 && target.slotIndex < TotalMaxItems)
                        TruncateFileWriteThrough(GetSlotPath(target.slotIndex));
                    AppendWindowsJournalRecordLocked("DELETE", target);
                    MaybeCompactWindowsJournalBestEffortLocked();
                }
                else
                {
                    WritePosixQueueIndexLocked(_items);
                    string safeId = SanitizeSafeId(identityKey);
                    DeleteBestEffort(Path.Combine(_rootDir, safeId + ".meta.json"));
                    DeleteBestEffort(target.payloadPath);
                    TryFsyncDirectoryPosix(_rootDir);
                }
            }
            catch (Exception)
            {
                // Tombstone is already durably flushed; startup scan will finish cleanup.
            }
            return true;
        }

        /// <summary>
        /// Unlocks legacy 6h F203 lock on migrated items whose failure was transient TLS handshake.
        /// </summary>
        public static bool UnlockLegacyTransientTlsLock(ArtifactUploadItem item)
        {
            if (item == null || !item.blocked) return false;
            if (!string.Equals(item.lastFailureCode, FeedbackFailureCodes.Certificate, StringComparison.Ordinal))
                return false;
            bool wasTransient = string.Equals(item.lastFailureReason, "tls_handshake_failed", StringComparison.Ordinal) ||
                                string.Equals(item.lastFailureReason, "certificate_tls", StringComparison.Ordinal);
            if (!wasTransient) return false;
            item.blocked = false;
            item.blockedUntil = 0;
            item.nextAttemptAt = 0;
            item.lastFailureCode = FeedbackFailureCodes.TransientTlsHandshake;
            if (item.deliveryState == FeedbackDeliveryState.NeedsAction)
                item.deliveryState = FeedbackDeliveryState.Retrying;
            return true;
        }

        private bool CheckDualPoolQuotaLocked(string category, long addBytes, out string reason)
        {
            reason = string.Empty;
            int totalCount = _items.Count;
            long totalBytes = 0;
            int nonFeedbackCount = 0;
            long nonFeedbackBytes = 0;
            foreach (ArtifactUploadItem existing in _items)
            {
                totalBytes += Math.Max(0L, existing.fileSize);
                if (!string.Equals(existing.category, ArtifactCategories.Feedback, StringComparison.Ordinal))
                {
                    nonFeedbackCount++;
                    nonFeedbackBytes += Math.Max(0L, existing.fileSize);
                }
            }

            if (totalCount + 1 > TotalMaxItems)
            {
                reason = "total_item_quota_exceeded";
                return false;
            }
            if (totalBytes + addBytes > TotalMaxBytes)
            {
                reason = "total_byte_quota_exceeded";
                return false;
            }
            if (!string.Equals(category, ArtifactCategories.Feedback, StringComparison.Ordinal))
            {
                // Non-feedback artifacts can ONLY use the flexible pool (10 items / 50 MiB),
                // leaving 10 items / 100 MiB guaranteed for user feedback.
                if (nonFeedbackCount + 1 > FlexiblePoolItems)
                {
                    reason = "flexible_item_quota_exceeded";
                    return false;
                }
                if (nonFeedbackBytes + addBytes > FlexiblePoolBytes)
                {
                    reason = "flexible_byte_quota_exceeded";
                    return false;
                }
            }
            return true;
        }

        private void EnsureWindowsPreallocatedSlots()
        {
            string flagPath = Path.Combine(_rootDir, BootstrapReadyFlagName);
            for (int i = 0; i < TotalMaxItems; i++)
                EnsurePreallocatedFile(GetSlotPath(i));
            EnsurePreallocatedFile(Path.Combine(_rootDir, JournalAName));
            EnsurePreallocatedFile(Path.Combine(_rootDir, JournalBName));
            EnsurePreallocatedFile(Path.Combine(_rootDir, TombstoneLogName));
            string epochPath = Path.Combine(_rootDir, JournalEpochName);
            if (!File.Exists(epochPath))
                WriteTextWriteThrough(epochPath, "0\n");

            if (!File.Exists(flagPath))
                WriteTextWriteThrough(flagPath, "ready_v1\n");
            TryFsyncDirectoryPosix(_rootDir);
            _bootstrapBarrierVerified = File.Exists(flagPath);
        }

        private void EnsurePosixBaseFiles()
        {
            string tombPath = Path.Combine(_rootDir, TombstoneLogName);
            if (!File.Exists(tombPath))
            {
                EnsurePreallocatedFile(tombPath);
                TryFsyncDirectoryPosix(_rootDir);
            }
            _bootstrapBarrierVerified = true;
        }

        private void LoadTombstonesLocked()
        {
            _tombstones.Clear();
            string path = Path.Combine(_rootDir, TombstoneLogName);
            if (!File.Exists(path)) return;
            foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (!TryVerifyCrcLine(rawLine, out string json)) continue;
                try
                {
                    TombstoneEntry entry = JsonUtility.FromJson<TombstoneEntry>(json);
                    if (entry != null && !string.IsNullOrEmpty(entry.key))
                        _tombstones.Add(entry.key);
                }
                catch (ArgumentException) { }
            }
        }

        private void AppendTombstoneLocked(string key, string reason)
        {
            _tombstoneFlushHook?.Invoke(key);
            var entry = new TombstoneEntry
            {
                key = key,
                reason = reason ?? string.Empty,
                ts = _utcNowSecondsProvider()
            };
            string line = FormatCrcLine(JsonUtility.ToJson(entry));
            string path = Path.Combine(_rootDir, TombstoneLogName);
            AppendLineWriteThrough(path, line);
            if (!_useWindowsSlotMode)
                TryFsyncDirectoryPosix(_rootDir);
        }

        private void LoadWindowsJournalLocked()
        {
            _items.Clear();
            string epochPath = Path.Combine(_rootDir, JournalEpochName);
            _journalEpoch = 0;
            if (File.Exists(epochPath) && int.TryParse(File.ReadAllText(epochPath, Encoding.ASCII).Trim(), out int parsed))
                _journalEpoch = Math.Max(0, parsed);

            string activeJournal = GetActiveJournalPath();
            if (!File.Exists(activeJournal)) return;

            var byKey = new Dictionary<string, ArtifactUploadItem>(StringComparer.Ordinal);
            foreach (string rawLine in File.ReadAllLines(activeJournal, Encoding.UTF8))
            {
                if (!TryVerifyCrcLine(rawLine, out string json))
                    continue; // Ignore torn/unflushed tail line safely
                try
                {
                    JournalRecord rec = JsonUtility.FromJson<JournalRecord>(json);
                    if (rec == null || string.IsNullOrEmpty(rec.key)) continue;
                    if (rec.op == "DELETE")
                    {
                        byKey.Remove(rec.key);
                    }
                    else if (rec.op == "UPSERT" && rec.item != null)
                    {
                        if (_tombstones.Contains(rec.key)) continue;
                        UnlockLegacyTransientTlsLock(rec.item);
                        byKey[rec.key] = rec.item;
                    }
                }
                catch (ArgumentException) { }
            }

            foreach (ArtifactUploadItem item in byKey.Values)
            {
                if (!_tombstones.Contains(ItemIdentityKey(item)))
                    _items.Add(item);
            }
        }

        private void AppendWindowsJournalRecordLocked(string op, ArtifactUploadItem item)
        {
            var rec = new JournalRecord
            {
                op = op,
                key = ItemIdentityKey(item),
                epoch = _journalEpoch,
                item = op == "UPSERT" ? item : null
            };
            string line = FormatCrcLine(JsonUtility.ToJson(rec));
            AppendLineWriteThrough(GetActiveJournalPath(), line);
        }

        private void MaybeCompactWindowsJournalBestEffortLocked()
        {
            try
            {
                MaybeCompactWindowsJournalLocked();
            }
            catch (Exception)
            {
                // The triggering record is already durably flushed to the active journal;
                // retry compaction on a later mutation rather than reporting a false failure.
            }
        }

        private void EnsureEpochSyncedBeforeMutationLocked()
        {
            if (!_epochPublishUncertain)
                return;

            // A prior epoch publish threw mid-flight (potentially after bytes hit disk but before Flush completed).
            // Durably re-anchor journal_epoch.txt to the authoritative in-memory _journalEpoch BEFORE accepting
            // any new mutation, so no caller ever receives true for a write that reload could miss.
            string epochPath = Path.Combine(_rootDir, JournalEpochName);
            WriteEpochWriteThrough(epochPath, _journalEpoch);
            _epochPublishUncertain = false;
        }

        private void MaybeCompactWindowsJournalLocked()
        {
            string epochPath = Path.Combine(_rootDir, JournalEpochName);
            if (_epochPublishUncertain)
            {
                WriteEpochWriteThrough(epochPath, _journalEpoch);
                _epochPublishUncertain = false;
            }

            string active = GetActiveJournalPath();
            var info = new FileInfo(active);
            if (!info.Exists || info.Length <= JournalCompactionThresholdBytes)
                return;

            int nextEpoch = _journalEpoch + 1;
            string nextJournal = Path.Combine(_rootDir, (nextEpoch % 2 == 0) ? JournalAName : JournalBName);
            var sb = new StringBuilder();
            foreach (ArtifactUploadItem item in _items)
            {
                var rec = new JournalRecord { op = "UPSERT", key = ItemIdentityKey(item), epoch = nextEpoch, item = item };
                sb.Append(FormatCrcLine(JsonUtility.ToJson(rec)));
            }
            WriteTextWriteThrough(nextJournal, sb.ToString());
            _epochPublishUncertain = true;
            WriteEpochWriteThrough(epochPath, nextEpoch);
            _journalEpoch = nextEpoch;
            _epochPublishUncertain = false;
            try
            {
                TruncateFileWriteThrough(active);
            }
            catch (Exception)
            {
                // Epoch switch is already committed; the superseded journal will be overwritten next cycle.
            }
        }

        private void LoadPosixQueueLocked()
        {
            _items.Clear();
            string path = Path.Combine(_rootDir, PosixQueueFileName);
            if (!File.Exists(path)) return;
            try
            {
                PosixQueueWrapper wrapped = JsonUtility.FromJson<PosixQueueWrapper>(File.ReadAllText(path, Encoding.UTF8));
                if (wrapped?.items == null) return;
                foreach (ArtifactUploadItem item in wrapped.items)
                {
                    if (item == null || _tombstones.Contains(ItemIdentityKey(item))) continue;
                    UnlockLegacyTransientTlsLock(item);
                    _items.Add(item);
                }
            }
            catch (Exception) { }
        }

        private void WritePosixQueueIndexLocked(List<ArtifactUploadItem> items)
        {
            string json = JsonUtility.ToJson(new PosixQueueWrapper { items = items });
            WriteTextAtomicPosix(json, Path.Combine(_rootDir, PosixQueueFileName));
        }

        private void PurgeExpiredCrashDumpsLocked(long nowUtc)
        {
            var expired = _items.FindAll(i =>
                i.category == ArtifactCategories.CrashDump &&
                i.localMaxRetentionUtc > 0 &&
                nowUtc > i.localMaxRetentionUtc);
            foreach (ArtifactUploadItem item in expired)
                TryRemoveTerminalLocked(ItemIdentityKey(item), "crash_dump_7d_retention_expired");
        }

        private int FindFreeSlotIndexLocked()
        {
            var used = new HashSet<int>();
            foreach (ArtifactUploadItem item in _items)
                if (item.slotIndex >= 0) used.Add(item.slotIndex);
            for (int i = 0; i < TotalMaxItems; i++)
                if (!used.Contains(i)) return i;
            return -1;
        }

        private string GetSlotPath(int slotIndex) =>
            Path.Combine(_rootDir, $"slot_{slotIndex:D2}.dat");

        private string GetActiveJournalPath() =>
            Path.Combine(_rootDir, (_journalEpoch % 2 == 0) ? JournalAName : JournalBName);

        private void EnsureInitializedLocked()
        {
            if (!_initialized) Initialize();
        }

        private FileStream AcquireExclusiveStartupLock()
        {
            string lockPath = Path.Combine(_rootDir, LockFileName);
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        public static string ItemIdentityKey(ArtifactUploadItem item)
        {
            if (item == null) return string.Empty;
            if (!string.IsNullOrEmpty(item.submissionId))
                return $"{item.category}:{item.submissionId}";
            if (!string.IsNullOrEmpty(item.idempotencyKey))
                return $"legacy:{item.idempotencyKey}";
            return string.Empty;
        }

        private static string SanitizeSafeId(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (char c in value.ToLowerInvariant())
                sb.Append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "item";
        }

        private static void ComputeDigests(string path, out long size, out string sha256Hex, out string md5Base64)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            using (var md5 = MD5.Create())
            {
                size = stream.Length;
                byte[] buffer = new byte[65536];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    md5.TransformBlock(buffer, 0, read, null, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sha256Hex = ToLowerHex(sha.Hash);
                md5Base64 = Convert.ToBase64String(md5.Hash);
            }
        }

        private static string ToLowerHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static void EnsurePreallocatedFile(string path)
        {
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough))
            {
                fs.Flush(true);
            }
        }

        private static void CopyFileWriteThrough(string srcPath, string dstPath)
        {
            using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var dst = new FileStream(dstPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                dst.SetLength(0);
                src.CopyTo(dst, 65536);
                dst.Flush(true);
            }
        }

        private static void TruncateFileWriteThrough(string path)
        {
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.SetLength(0);
                fs.Flush(true);
            }
        }

        private void WriteEpochWriteThrough(string path, int epoch)
        {
            _epochWriteHook?.Invoke(path);
            byte[] bytes = Encoding.ASCII.GetBytes(epoch + "\n");
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                // Overwrite bytes from offset 0 BEFORE adjusting length so the epoch marker is never truncated to empty first.
                fs.Seek(0, SeekOrigin.Begin);
                fs.Write(bytes, 0, bytes.Length);
                if (fs.Length != bytes.Length)
                    fs.SetLength(bytes.Length);
                _afterEpochWriteBeforeFlushHook?.Invoke(path);
                fs.Flush(true);
            }
        }

        private static void WriteTextWriteThrough(string path, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.SetLength(0);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        private static void AppendLineWriteThrough(string path, string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                if (fs.Length > 0)
                {
                    // Guard against a torn previous tail lacking a trailing newline so the new CRC line starts cleanly.
                    fs.Seek(-1, SeekOrigin.End);
                    if (fs.ReadByte() != '\n')
                        fs.WriteByte((byte)'\n');
                }
                fs.Seek(0, SeekOrigin.End);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        private static void WriteFileAtomicPosix(string srcPath, string dstPath)
        {
            string tmp = dstPath + ".tmp";
            CopyFileWriteThrough(srcPath, tmp);
            ReplaceFile(tmp, dstPath);
            TryFsyncDirectoryPosix(Path.GetDirectoryName(dstPath));
        }

        private static void WriteTextAtomicPosix(string text, string dstPath)
        {
            string tmp = dstPath + ".tmp";
            WriteTextWriteThrough(tmp, text);
            ReplaceFile(tmp, dstPath);
            TryFsyncDirectoryPosix(Path.GetDirectoryName(dstPath));
        }

        private static void ReplaceFile(string tmpPath, string dstPath)
        {
            if (File.Exists(dstPath))
                File.Replace(tmpPath, dstPath, null);
            else
                File.Move(tmpPath, dstPath);
        }

        private static void DeleteBestEffort(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }

        private static bool IsWindowsRuntime()
        {
            return Application.platform == RuntimePlatform.WindowsEditor ||
                   Application.platform == RuntimePlatform.WindowsPlayer ||
                   Environment.OSVersion.Platform == PlatformID.Win32NT;
        }

        private static long DefaultFreeDiskBytes(string dirPath)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            // DriveInfo.AvailableFreeSpace is NOT_SUPPORTED_IL2CPP; avoid throwing NotSupportedException per enqueue.
            return -1L;
#else
            try
            {
                string root = Path.GetPathRoot(dirPath);
                if (string.IsNullOrEmpty(root)) return -1L;
                var drive = new DriveInfo(root);
                return drive.AvailableFreeSpace;
            }
            catch
            {
                return -1L;
            }
#endif
        }

        private static void TryFsyncDirectoryPosix(string dirPath)
        {
            if (IsWindowsRuntime() || string.IsNullOrEmpty(dirPath)) return;
            try
            {
                int fd = posix_open(dirPath, 0 /* O_RDONLY */);
                if (fd >= 0)
                {
                    try { posix_fsync(fd); }
                    finally { posix_close(fd); }
                }
            }
            catch { }
        }

#if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_IOS
        private const string PosixLibName = "/usr/lib/libSystem.dylib";
#else
        private const string PosixLibName = "libc";
#endif

        [DllImport(PosixLibName, EntryPoint = "open", SetLastError = true)]
        private static extern int posix_open(string pathname, int flags);

        [DllImport(PosixLibName, EntryPoint = "fsync", SetLastError = true)]
        private static extern int posix_fsync(int fd);

        [DllImport(PosixLibName, EntryPoint = "close", SetLastError = true)]
        private static extern int posix_close(int fd);

        private static string FormatCrcLine(string json)
        {
            uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(json));
            return $"{crc:x8}|{json}\n";
        }

        private static bool TryVerifyCrcLine(string line, out string json)
        {
            json = null;
            if (string.IsNullOrWhiteSpace(line)) return false;
            int sep = line.IndexOf('|');
            if (sep != 8) return false;
            string hex = line.Substring(0, 8);
            string payload = line.Substring(9);
            if (!uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint expected))
                return false;
            uint actual = ComputeCrc32(Encoding.UTF8.GetBytes(payload));
            if (actual != expected) return false;
            json = payload;
            return true;
        }

        private static readonly uint[] Crc32Table = BuildCrc32Table();

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        private static uint ComputeCrc32(byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
                crc = Crc32Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        [Serializable]
        private sealed class JournalRecord
        {
            public string op;
            public string key;
            public int epoch;
            public ArtifactUploadItem item;
        }

        [Serializable]
        private sealed class TombstoneEntry
        {
            public string key;
            public string reason;
            public long ts;
        }

        [Serializable]
        private sealed class PosixQueueWrapper
        {
            public List<ArtifactUploadItem> items = new List<ArtifactUploadItem>();
        }
    }
}
