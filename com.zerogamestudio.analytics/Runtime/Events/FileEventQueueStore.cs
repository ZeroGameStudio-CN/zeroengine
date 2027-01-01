using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ZGS.Analytics
{
    /// <summary>
    /// Single-writer, CRC32-checked segmented JSONL event store replacing PlayerPrefs.
    /// Hardened invariants:
    ///   - Directory-level exclusivity (in-process registry + OS exclusive `.store.lock`).
    ///   - Persisted monotonic sequence/segment high-watermark (`seq_hwm.txt`) so stale ACKs
    ///     can never collide with newly written records after last-segment deletion.
    ///   - CRC32-checked and tail-truncated `acked.log` and segment files (`seg_*.jsonl`).
    ///   - Partial append rollback (`SetLength` + fresh segment roll) on I/O exceptions.
    ///   - Atomic pre-computed durable eviction: eviction ACKs only persist AFTER the
    ///     replacement durable record succeeds on disk; `Clear()` epoch prevents rollback
    ///     resurrection.
    ///   - Safe shutdown & timeout cancellation: writer thread owns `_writerWake` and
    ///     directory lock disposal; timed-out callers cancel pending ops atomically and
    ///     never leave unowned barriers or resurrected records.
    /// </summary>
    public sealed class FileEventQueueStore : IAnalyticsEventStore
    {
        public const int DefaultMaxEvents = 2000;
        public const long DefaultMaxBytes = 8L * 1024L * 1024L;
        public const int DefaultMaxSegmentBytes = 256 * 1024;
        public const long DefaultMinFreeDiskBytes = 32L * 1024L * 1024L;
        private const int BufferedFlushDelayMs = 1000;
        private const int BufferedFlushCountThreshold = 16;
        private const int MaxQuarantineRecords = 16;
        private const int MaxQuarantineBytes = 64 * 1024;
        private const string SegmentPrefix = "seg_";
        private const string SegmentSuffix = ".jsonl";
        private const string AckLogFileName = "acked.log";
        private const string SeqHwmFileName = "seq_hwm.txt";
        private const string QuarantineFileName = "quarantine.jsonl";
        private const string LockFileName = ".store.lock";

        private static readonly uint[] Crc32Table = BuildCrc32Table();
        private static readonly object ActiveDirGate = new();
        private static readonly HashSet<string> ActiveDirectories = new(
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        private readonly string _rootDir;
        private readonly int _maxEvents;
        private readonly long _maxBytes;
        private readonly int _maxSegmentBytes;
        private readonly long _minFreeDiskBytes;
        private readonly Func<string, long> _freeDiskBytesProvider;

        private readonly object _lock = new();
        private readonly List<PendingEntry> _pending = new();
        private readonly List<WriteOp> _writeQueue = new();
        private readonly Dictionary<long, SegmentTracker> _segments = new();
        private readonly HashSet<long> _ackedInActiveSegments = new();
        private readonly ManualResetEventSlim _writerWake = new(false);

        private FileStream _dirLockStream;
        private Thread _writerThread;
        private bool _disposed;
        private bool _writerExited;
        private bool _writerBusy;
        private long _clearEpoch;
        private long _nextSeq = 1;
        private long _persistedHwmSeq;
        private long _persistedHwmSegId;
        private long _activeSegmentId = 1;
        private long _activeSegmentBytes;
        private long _totalBytes;
        private long _droppedBuffered;
        private long _droppedDurable;
        private long _quarantinedPermanent;
        private long _corruptRecovered;
        private int _bufferedPendingWriteCount;

        // Internal deterministic fault-injection hook for unit tests only.
        internal Action<FileStream, byte[]> TestSegmentWriteHook { get; set; }
        internal int DurableWaitTimeoutMs { get; set; } = 5000;
        [ThreadStatic]
        internal static long ReplayDeadlineStopwatchTicks;

        public string RootDirectory => _rootDir;
        public bool IsLossyMemoryOnly => false;

        public FileEventQueueStore(
            string rootDirectory,
            int maxEvents = DefaultMaxEvents,
            long maxBytes = DefaultMaxBytes,
            int maxSegmentBytes = DefaultMaxSegmentBytes,
            long minFreeDiskBytes = DefaultMinFreeDiskBytes,
            Func<string, long> freeDiskBytesProvider = null)
            : this(rootDirectory, maxEvents, maxBytes, false, maxSegmentBytes, minFreeDiskBytes, freeDiskBytesProvider)
        {
        }

        internal FileEventQueueStore(
            string rootDirectory, int maxEvents, long maxBytes, bool preserveEditorRows,
            int maxSegmentBytes = DefaultMaxSegmentBytes,
            long minFreeDiskBytes = DefaultMinFreeDiskBytes,
            Func<string, long> freeDiskBytesProvider = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("rootDirectory is required", nameof(rootDirectory));
            if (maxEvents <= 0) throw new ArgumentOutOfRangeException(nameof(maxEvents));
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            if (maxSegmentBytes < 4096) throw new ArgumentOutOfRangeException(nameof(maxSegmentBytes));

            _rootDir = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _maxEvents = maxEvents;
            _maxBytes = maxBytes;
            _maxSegmentBytes = maxSegmentBytes;
            _minFreeDiskBytes = Math.Max(0, minFreeDiskBytes);
            _freeDiskBytesProvider = freeDiskBytesProvider ?? DefaultFreeDiskBytes;

            Directory.CreateDirectory(_rootDir);
            AcquireDirectoryLock();
            try
            {
                LoadExistingFromDisk(preserveEditorRows);
                StartWriterThread();
            }
            catch
            {
                ReleaseDirectoryLock();
                _writerWake.Dispose();
                throw;
            }
        }

        public int Count
        {
            get { lock (_lock) return _pending.Count; }
        }

        public long TotalBytes
        {
            get { lock (_lock) return _totalBytes; }
        }

        public EventQueueDropStats Stats
        {
            get
            {
                lock (_lock)
                {
                    return new EventQueueDropStats(
                        _droppedBuffered,
                        _droppedDurable,
                        _quarantinedPermanent,
                        _corruptRecovered);
                }
            }
        }

        public bool Enqueue(string eventId, string eventJson, bool durable)
        {
            if (string.IsNullOrEmpty(eventId) || string.IsNullOrEmpty(eventJson))
                return false;
            if (eventId.IndexOf('\t') >= 0 || eventId.IndexOf('\n') >= 0 || eventId.IndexOf('\r') >= 0)
                return false;
            if (eventJson.IndexOf('\n') >= 0 || eventJson.IndexOf('\r') >= 0)
                return false;

            int utf8Bytes = Encoding.UTF8.GetByteCount(eventJson);
            if (utf8Bytes > _maxBytes)
            {
                lock (_lock)
                {
                    if (durable) _droppedDurable++;
                    else _droppedBuffered++;
                }
                return false;
            }

            if (_minFreeDiskBytes > 0 && SafeFreeDiskBytes() < _minFreeDiskBytes)
            {
                lock (_lock)
                {
                    if (durable) _droppedDurable++;
                    else _droppedBuffered++;
                }
                AnalyticsLog.LogWarning("[ZGS.Analytics] Event rejected due to low disk space guard.");
                return false;
            }

            ManualResetEventSlim barrier = null;
            WriteOp appendOp = null;
            List<PendingEntry> evictedSnapshot = null;
            long seqId;
            long capturedClearEpoch;

            lock (_lock)
            {
                if (_disposed || _writerExited)
                    return false;

                // Pre-compute full eviction plan BEFORE mutating so we never partially evict
                // buffered records only to fail the durable enqueue.
                int projectedCount = _pending.Count;
                long projectedBytes = _totalBytes;
                List<int> evictIndices = null;

                if (projectedCount >= _maxEvents || projectedBytes + utf8Bytes > _maxBytes)
                {
                    if (!durable)
                    {
                        _droppedBuffered++;
                        return false;
                    }

                    evictIndices = new List<int>();
                    for (int i = 0; i < _pending.Count && (projectedCount >= _maxEvents || projectedBytes + utf8Bytes > _maxBytes); i++)
                    {
                        if (_pending[i].Record.Durable) continue;
                        evictIndices.Add(i);
                        projectedCount--;
                        projectedBytes -= _pending[i].Record.Utf8Bytes;
                    }

                    if (projectedCount >= _maxEvents || projectedBytes + utf8Bytes > _maxBytes)
                    {
                        _droppedDurable++;
                        return false;
                    }

                    evictedSnapshot = new List<PendingEntry>(evictIndices.Count);
                    for (int i = 0; i < evictIndices.Count; i++)
                        evictedSnapshot.Add(_pending[evictIndices[i]]);

                    for (int i = evictIndices.Count - 1; i >= 0; i--)
                    {
                        int idx = evictIndices[i];
                        _totalBytes -= _pending[idx].Record.Utf8Bytes;
                        _pending.RemoveAt(idx);
                        _droppedBuffered++;
                    }
                }

                capturedClearEpoch = _clearEpoch;
                seqId = _nextSeq++;
                var record = new EventQueueRecord(seqId, eventId, eventJson, utf8Bytes, durable);
                var entry = new PendingEntry(record);
                _pending.Add(entry);
                _totalBytes += utf8Bytes;

                long[] evictedSeqs = null;
                if (evictedSnapshot != null)
                {
                    evictedSeqs = new long[evictedSnapshot.Count];
                    for (int i = 0; i < evictedSnapshot.Count; i++)
                        evictedSeqs[i] = evictedSnapshot[i].Record.SequenceId;
                }

                if (durable)
                {
                    barrier = new ManualResetEventSlim(false);
                    // Eviction ACKs are attached to appendOp and ONLY persisted AFTER
                    // the durable append succeeds on disk.
                    appendOp = WriteOp.Append(record, barrier, capturedClearEpoch, evictedSeqs);
                    _writeQueue.Add(appendOp);
                    _bufferedPendingWriteCount = 0;
                    WakeWriterLocked();
                }
                else
                {
                    _writeQueue.Add(WriteOp.Append(record, null, capturedClearEpoch, null));
                    _bufferedPendingWriteCount++;
                    if (_bufferedPendingWriteCount >= BufferedFlushCountThreshold)
                    {
                        _bufferedPendingWriteCount = 0;
                        WakeWriterLocked();
                    }
                }
            }

            if (barrier != null)
            {
                int waitMs;
                if (ReplayDeadlineStopwatchTicks > 0)
                {
                    long remainingTicks = ReplayDeadlineStopwatchTicks - System.Diagnostics.Stopwatch.GetTimestamp();
                    double remainingMsDouble = remainingTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    waitMs = remainingMsDouble <= 0.0
                        ? 0
                        : Math.Min(DurableWaitTimeoutMs, (int)Math.Floor(remainingMsDouble));
                }
                else
                {
                    waitMs = Math.Max(50, DurableWaitTimeoutMs);
                }

                if (waitMs > 0)
                    barrier.Wait(waitMs);
                bool persisted;
                lock (_lock)
                {
                    appendOp.BarrierDisposed = true;
                    barrier.Dispose();

                    if (appendOp.State == OpState.Completed)
                    {
                        persisted = appendOp.Succeeded && _clearEpoch == capturedClearEpoch;
                    }
                    else if (appendOp.State == OpState.Pending)
                    {
                        appendOp.State = OpState.Cancelled;
                        _writeQueue.Remove(appendOp);
                        persisted = false;
                    }
                    else if (appendOp.State == OpState.InProgress)
                    {
                        // Writer is mid-I/O: mark timed-out so WriterLoop compensates by
                        // ACKing the disk record if the write actually completes.
                        appendOp.TimedOutWhileInProgress = true;
                        persisted = false;
                    }
                    else
                    {
                        persisted = false;
                    }

                    if (!persisted)
                    {
                        // Only roll back memory if Clear() did NOT advance _clearEpoch!
                        if (_clearEpoch == capturedClearEpoch)
                        {
                            for (int i = _pending.Count - 1; i >= 0; i--)
                            {
                                if (_pending[i].Record.SequenceId == seqId)
                                {
                                    _totalBytes -= _pending[i].Record.Utf8Bytes;
                                    _pending.RemoveAt(i);
                                    break;
                                }
                            }
                            if (evictedSnapshot != null)
                            {
                                RestoreEvictedEntriesLocked(evictedSnapshot);
                                _droppedBuffered = Math.Max(0, _droppedBuffered - evictedSnapshot.Count);
                            }
                        }
                        _droppedDurable++;
                    }
                }
                return persisted;
            }

            return true;
        }

        public IReadOnlyList<EventQueueRecord> PeekBatch(int maxItems, int maxUtf8Bytes)
        {
            if (maxItems <= 0 || maxUtf8Bytes <= 0)
                return Array.Empty<EventQueueRecord>();

            lock (_lock)
            {
                if (_disposed || _writerExited || _pending.Count == 0)
                    return Array.Empty<EventQueueRecord>();

                var batch = new List<EventQueueRecord>(Math.Min(maxItems, _pending.Count));
                long bytes = 0;
                for (int i = 0; i < _pending.Count && batch.Count < maxItems; i++)
                {
                    EventQueueRecord rec = _pending[i].Record;
                    if (batch.Count > 0 && bytes + rec.Utf8Bytes > maxUtf8Bytes)
                        break;
                    batch.Add(rec);
                    bytes += rec.Utf8Bytes;
                }
                return batch;
            }
        }

        public void MarkAcknowledged(IReadOnlyList<long> sequenceIds)
        {
            if (sequenceIds == null || sequenceIds.Count == 0)
                return;

            var ackSet = new HashSet<long>(sequenceIds);
            var matched = new List<long>(sequenceIds.Count);
            lock (_lock)
            {
                if (_disposed || _writerExited) return;
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    long seq = _pending[i].Record.SequenceId;
                    if (!ackSet.Contains(seq)) continue;
                    _totalBytes -= _pending[i].Record.Utf8Bytes;
                    _pending.RemoveAt(i);
                    matched.Add(seq);
                }

                if (matched.Count > 0)
                {
                    _writeQueue.Add(WriteOp.Ack(matched.ToArray(), _clearEpoch));
                    WakeWriterLocked();
                }
            }
        }

        public bool TryQuarantine(long sequenceId, long httpStatus, string reason) =>
            TryQuarantineBatch(new[] { new QuarantineRequest(sequenceId, httpStatus, reason) });

        public bool TryQuarantineBatch(IReadOnlyList<QuarantineRequest> requests)
        {
            if (requests == null || requests.Count == 0)
                return true;

            var items = new List<QuarantineWorkItem>(requests.Count);
            long capturedClearEpoch;
            ManualResetEventSlim barrier;
            WriteOp op;

            lock (_lock)
            {
                if (_disposed || _writerExited) return false;
                capturedClearEpoch = _clearEpoch;
                for (int r = 0; r < requests.Count; r++)
                {
                    QuarantineRequest req = requests[r];
                    for (int i = 0; i < _pending.Count; i++)
                    {
                        if (_pending[i].Record.SequenceId == req.SequenceId)
                        {
                            items.Add(new QuarantineWorkItem(_pending[i].Record, req.HttpStatus, req.Reason ?? string.Empty));
                            break;
                        }
                    }
                }
                if (items.Count == 0) return true;

                barrier = new ManualResetEventSlim(false);
                op = WriteOp.QuarantineBatch(items, barrier, capturedClearEpoch);
                _writeQueue.Add(op);
                WakeWriterLocked();
            }

            barrier.Wait(Math.Max(50, DurableWaitTimeoutMs));

            lock (_lock)
            {
                op.BarrierDisposed = true;
                barrier.Dispose();

                if (op.State == OpState.Completed)
                {
                    return op.Succeeded;
                }
                if (op.State == OpState.Pending)
                {
                    op.State = OpState.Cancelled;
                    _writeQueue.Remove(op);
                    return false;
                }
                if (op.State == OpState.InProgress)
                {
                    op.TimedOutWhileInProgress = true;
                    return false;
                }
                return false;
            }
        }

        public void FlushPersistence(int timeoutMs = 2000)
        {
            ManualResetEventSlim barrier;
            WriteOp op;
            lock (_lock)
            {
                if (_disposed || _writerExited) return;
                if (_writeQueue.Count == 0 && !_writerBusy)
                    return;
                barrier = new ManualResetEventSlim(false);
                op = WriteOp.FlushBarrier(barrier, _clearEpoch);
                _writeQueue.Add(op);
                _bufferedPendingWriteCount = 0;
                WakeWriterLocked();
            }
            barrier.Wait(Math.Max(20, timeoutMs));
            lock (_lock)
            {
                op.BarrierDisposed = true;
                if (op.State == OpState.Pending)
                {
                    op.State = OpState.Cancelled;
                    _writeQueue.Remove(op);
                }
                barrier.Dispose();
            }
        }

        public void Clear()
        {
            ManualResetEventSlim barrier;
            WriteOp op;
            lock (_lock)
            {
                _clearEpoch++;
                _pending.Clear();
                _totalBytes = 0;
                if (_disposed || _writerExited) return;

                // Cancel and immediately wake every queued barrier so concurrent durable/quarantine
                // callers never block for 5s or resurrect cleared events.
                for (int i = 0; i < _writeQueue.Count; i++)
                {
                    WriteOp queued = _writeQueue[i];
                    queued.State = OpState.Cancelled;
                    queued.Succeeded = false;
                    SignalBarrierLocked(queued);
                }
                _writeQueue.Clear();
                _bufferedPendingWriteCount = 0;

                barrier = new ManualResetEventSlim(false);
                op = WriteOp.ClearAll(barrier, _clearEpoch);
                _writeQueue.Add(op);
                WakeWriterLocked();
            }
            barrier.Wait(Math.Max(50, DurableWaitTimeoutMs));
            lock (_lock)
            {
                op.BarrierDisposed = true;
                barrier.Dispose();
            }
        }

        public string[] GetPendingJsonSnapshot()
        {
            lock (_lock)
            {
                var result = new string[_pending.Count];
                for (int i = 0; i < _pending.Count; i++)
                    result[i] = _pending[i].Record.EventJson;
                return result;
            }
        }

        public bool[] GetDurabilitySnapshot()
        {
            lock (_lock)
            {
                var result = new bool[_pending.Count];
                for (int i = 0; i < _pending.Count; i++)
                    result[i] = _pending[i].Record.Durable;
                return result;
            }
        }

        public string GetQuarantineSnapshot()
        {
            FlushPersistence();
            string path = Path.Combine(_rootDir, QuarantineFileName);
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty; }
            catch { return string.Empty; }
        }

        public void Dispose()
        {
            Thread thread;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                thread = _writerThread;
                WakeWriterLocked();
            }
            // Wait up to 3s for graceful drain. Never dispose `_writerWake` or directory
            // lock here — `WriterLoop`'s `finally` owns their disposal once the thread exits!
            if (thread != null && thread.IsAlive)
                thread.Join(3000);
        }

        private void WakeWriterLocked()
        {
            if (!_writerExited)
                _writerWake.Set();
        }

        private static void SignalBarrierLocked(WriteOp op)
        {
            if (!op.BarrierDisposed)
                op.Barrier?.Set();
        }

        private void RestoreEvictedEntriesLocked(List<PendingEntry> evictedSnapshot)
        {
            for (int i = 0; i < evictedSnapshot.Count; i++)
            {
                PendingEntry item = evictedSnapshot[i];
                int insertAt = 0;
                while (insertAt < _pending.Count && _pending[insertAt].Record.SequenceId < item.Record.SequenceId)
                    insertAt++;
                _pending.Insert(insertAt, item);
                _totalBytes += item.Record.Utf8Bytes;
            }
        }

        private void AcquireDirectoryLock()
        {
            bool registeredInProcess = false;
            lock (ActiveDirGate)
            {
                if (!ActiveDirectories.Add(_rootDir))
                {
                    throw new IOException(
                        $"Analytics FileEventQueueStore directory '{_rootDir}' is already open by another active instance.");
                }
                registeredInProcess = true;
            }

            try
            {
                string lockPath = Path.Combine(_rootDir, LockFileName);
                _dirLockStream = new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch
            {
                if (registeredInProcess)
                {
                    lock (ActiveDirGate)
                        ActiveDirectories.Remove(_rootDir);
                }
                throw;
            }
        }

        private void ReleaseDirectoryLock()
        {
            try { _dirLockStream?.Dispose(); } catch { }
            _dirLockStream = null;
            lock (ActiveDirGate)
                ActiveDirectories.Remove(_rootDir);
        }

        private void StartWriterThread()
        {
            _writerThread = new Thread(WriterLoop)
            {
                Name = "ZGS.Analytics.FileEventStore",
                IsBackground = true
            };
            _writerThread.Start();
        }

        private void WriterLoop()
        {
            try
            {
                // Keep the idle/empty batch path out of this try/finally. In IL2CPP an
                // early continue across the nested lock could run shutdown cleanup
                // while this thread was still polling the queue.
                while (ProcessNextBatch()) { }
            }
            finally
            {
                lock (_lock)
                {
                    _writerBusy = false;
                    _writerExited = true;
                    for (int i = 0; i < _writeQueue.Count; i++)
                    {
                        WriteOp op = _writeQueue[i];
                        op.State = OpState.Cancelled;
                        op.Succeeded = false;
                        SignalBarrierLocked(op);
                    }
                    _writeQueue.Clear();
                }
                try { _writerWake.Dispose(); } catch { }
                ReleaseDirectoryLock();
            }
        }

        private bool ProcessNextBatch()
        {
            _writerWake.Wait(BufferedFlushDelayMs);
            _writerWake.Reset();

            List<WriteOp> batch;
            lock (_lock)
            {
                if (_writeQueue.Count == 0)
                    return !_disposed;

                batch = new List<WriteOp>(_writeQueue.Count);
                for (int i = 0; i < _writeQueue.Count; i++)
                {
                    WriteOp op = _writeQueue[i];
                    if (op.State == OpState.Cancelled) continue;
                    op.State = OpState.InProgress;
                    batch.Add(op);
                }
                _writeQueue.Clear();
                _bufferedPendingWriteCount = 0;
                if (batch.Count == 0)
                    return !_disposed;
                _writerBusy = true;
            }

            ProcessWriteBatch(batch);

            lock (_lock)
            {
                _writerBusy = false;
                return !_disposed || _writeQueue.Count != 0;
            }
        }

        private void ProcessWriteBatch(List<WriteOp> ops)
        {
            var pendingAppends = new List<WriteOp>();
            var pendingAcks = new List<long>();

            void FlushAppends()
            {
                if (pendingAppends.Count == 0) return;

                // Filter out ops that already timed out or were cleared before disk write.
                var activeAppends = new List<WriteOp>(pendingAppends.Count);
                lock (_lock)
                {
                    for (int i = 0; i < pendingAppends.Count; i++)
                    {
                        WriteOp op = pendingAppends[i];
                        if (op.State == OpState.Cancelled || op.TimedOutWhileInProgress || op.ClearEpoch != _clearEpoch)
                        {
                            op.State = OpState.Completed;
                            op.Succeeded = false;
                            SignalBarrierLocked(op);
                        }
                        else
                        {
                            activeAppends.Add(op);
                        }
                    }
                }
                pendingAppends.Clear();
                if (activeAppends.Count == 0) return;

                bool ok = WriteAppendGroupToDisk(activeAppends);
                var postAppendAcks = new List<long>();

                lock (_lock)
                {
                    for (int i = 0; i < activeAppends.Count; i++)
                    {
                        WriteOp op = activeAppends[i];
                        bool callerStillActive = !op.TimedOutWhileInProgress && op.ClearEpoch == _clearEpoch;
                        op.Succeeded = ok && callerStillActive;
                        op.State = OpState.Completed;
                        SignalBarrierLocked(op);

                        if (ok)
                        {
                            if (callerStillActive)
                            {
                                // Durable append succeeded: NOW commit its deferred eviction ACKs!
                                if (op.EvictedSeqsOnSuccess != null && op.EvictedSeqsOnSuccess.Length > 0)
                                    postAppendAcks.AddRange(op.EvictedSeqsOnSuccess);
                            }
                            else
                            {
                                // Caller timed out or Clear() ran while write was in progress:
                                // ACK the just-written sequence so it never resurrects on restart!
                                postAppendAcks.Add(op.Record.SequenceId);
                            }
                        }
                    }
                }

                if (postAppendAcks.Count > 0)
                    WriteAcksAndReclaimSegments(postAppendAcks);
            }

            void FlushAcks()
            {
                if (pendingAcks.Count == 0) return;
                WriteAcksAndReclaimSegments(pendingAcks);
                pendingAcks.Clear();
            }

            for (int i = 0; i < ops.Count; i++)
            {
                WriteOp op = ops[i];
                switch (op.Kind)
                {
                    case WriteOpKind.Append:
                        FlushAcks();
                        pendingAppends.Add(op);
                        break;
                    case WriteOpKind.Ack:
                        FlushAppends();
                        if (op.AckSeqs != null) pendingAcks.AddRange(op.AckSeqs);
                        break;
                    case WriteOpKind.QuarantineBatch:
                        FlushAppends();
                        FlushAcks();
                        ExecuteQuarantineBatch(op);
                        break;
                    case WriteOpKind.FlushBarrier:
                        FlushAppends();
                        FlushAcks();
                        lock (_lock)
                        {
                            op.Succeeded = true;
                            op.State = OpState.Completed;
                            SignalBarrierLocked(op);
                        }
                        break;
                    case WriteOpKind.ClearAll:
                        // Abandon unexecuted appends in the batch prior to ClearAll.
                        lock (_lock)
                        {
                            for (int a = 0; a < pendingAppends.Count; a++)
                            {
                                pendingAppends[a].State = OpState.Cancelled;
                                pendingAppends[a].Succeeded = false;
                                SignalBarrierLocked(pendingAppends[a]);
                            }
                        }
                        pendingAppends.Clear();
                        pendingAcks.Clear();
                        ClearDiskFiles();
                        lock (_lock)
                        {
                            op.Succeeded = true;
                            op.State = OpState.Completed;
                            SignalBarrierLocked(op);
                        }
                        break;
                }
            }

            FlushAppends();
            FlushAcks();
        }

        private void ExecuteQuarantineBatch(WriteOp op)
        {
            bool shouldRun;
            lock (_lock)
            {
                shouldRun = op.State != OpState.Cancelled &&
                            !op.TimedOutWhileInProgress &&
                            op.ClearEpoch == _clearEpoch;
            }
            if (!shouldRun)
            {
                lock (_lock)
                {
                    op.Succeeded = false;
                    op.State = OpState.Completed;
                    SignalBarrierLocked(op);
                }
                return;
            }

            bool qOk = PersistQuarantineRecords(op.QuarantineItems);
            long[] ackSeqs = null;

            lock (_lock)
            {
                bool commit = qOk && !op.TimedOutWhileInProgress && op.ClearEpoch == _clearEpoch;
                if (commit)
                {
                    var seqSet = new HashSet<long>();
                    for (int i = 0; i < op.QuarantineItems.Count; i++)
                        seqSet.Add(op.QuarantineItems[i].Record.SequenceId);

                    var removed = new List<long>(seqSet.Count);
                    for (int i = _pending.Count - 1; i >= 0; i--)
                    {
                        long s = _pending[i].Record.SequenceId;
                        if (!seqSet.Contains(s)) continue;
                        _totalBytes -= _pending[i].Record.Utf8Bytes;
                        _pending.RemoveAt(i);
                        _quarantinedPermanent++;
                        removed.Add(s);
                    }
                    ackSeqs = removed.Count > 0 ? removed.ToArray() : null;
                }
                op.Succeeded = commit;
                op.State = OpState.Completed;
                SignalBarrierLocked(op);
            }

            if (ackSeqs != null && ackSeqs.Length > 0)
                WriteAcksAndReclaimSegments(ackSeqs);
        }

        private bool WriteAppendGroupToDisk(List<WriteOp> appends)
        {
            FileStream fs = null;
            long originalLength = 0;
            bool opened = false;
            try
            {
                Directory.CreateDirectory(_rootDir);
                if (_activeSegmentBytes >= _maxSegmentBytes && _segments.ContainsKey(_activeSegmentId))
                {
                    _activeSegmentId++;
                    _activeSegmentBytes = 0;
                }

                string segPath = SegmentPath(_activeSegmentId);
                if (!_segments.TryGetValue(_activeSegmentId, out SegmentTracker tracker))
                {
                    tracker = new SegmentTracker(_activeSegmentId, segPath);
                    _segments[_activeSegmentId] = tracker;
                }

                var sb = new StringBuilder(appends.Count * 256);
                long maxBatchSeq = _persistedHwmSeq;
                for (int i = 0; i < appends.Count; i++)
                {
                    EventQueueRecord r = appends[i].Record;
                    sb.Append(FormatSegmentLine(r));
                    sb.Append('\n');
                    if (r.SequenceId > maxBatchSeq) maxBatchSeq = r.SequenceId;
                }

                byte[] payload = Encoding.UTF8.GetBytes(sb.ToString());
                fs = new FileStream(segPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough);
                opened = true;
                originalLength = fs.Length;
                fs.Seek(originalLength, SeekOrigin.Begin);

                if (TestSegmentWriteHook != null)
                {
                    TestSegmentWriteHook(fs, payload);
                }
                else
                {
                    fs.Write(payload, 0, payload.Length);
                    fs.Flush(true);
                }

                fs.Dispose();
                fs = null;

                _activeSegmentBytes = originalLength + payload.Length;
                for (int i = 0; i < appends.Count; i++)
                    tracker.RecordSeqs.Add(appends[i].Record.SequenceId);
                if (maxBatchSeq > _persistedHwmSeq)
                    _persistedHwmSeq = maxBatchSeq;
                return true;
            }
            catch (Exception ex)
            {
                if (fs != null)
                {
                    try
                    {
                        if (opened)
                        {
                            fs.SetLength(originalLength);
                            fs.Flush(true);
                        }
                    }
                    catch { }
                    finally
                    {
                        try { fs.Dispose(); } catch { }
                    }
                }
                // Always roll to a fresh segment after an append I/O failure so the next
                // durable event can never concatenate onto an unclean tail.
                if (_segments.TryGetValue(_activeSegmentId, out SegmentTracker emptyTracker) && emptyTracker.RecordSeqs.Count == 0)
                    _segments.Remove(_activeSegmentId);
                _activeSegmentId++;
                _activeSegmentBytes = 0;

                AnalyticsLog.LogWarning($"[ZGS.Analytics] FileEventQueueStore append failed: {ex.Message}");
                return false;
            }
        }

        private void WriteAcksAndReclaimSegments(IReadOnlyList<long> seqs)
        {
            if (seqs == null || seqs.Count == 0) return;
            FileStream fs = null;
            long originalLength = 0;
            bool opened = false;
            try
            {
                string ackPath = Path.Combine(_rootDir, AckLogFileName);
                var sb = new StringBuilder(seqs.Count * 24);
                long maxAckSeq = _persistedHwmSeq;
                for (int i = 0; i < seqs.Count; i++)
                {
                    long seq = seqs[i];
                    sb.Append(FormatAckLine(seq));
                    if (seq > maxAckSeq) maxAckSeq = seq;
                }
                byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
                fs = new FileStream(ackPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough);
                opened = true;
                originalLength = fs.Length;
                fs.Seek(originalLength, SeekOrigin.Begin);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
                fs.Dispose();
                fs = null;

                for (int i = 0; i < seqs.Count; i++)
                    _ackedInActiveSegments.Add(seqs[i]);
                if (maxAckSeq > _persistedHwmSeq)
                    _persistedHwmSeq = maxAckSeq;

                // Identify fully acknowledged segments eligible for reclamation.
                var reclaimable = new List<SegmentTracker>();
                var segIds = new List<long>(_segments.Keys);
                segIds.Sort();
                long maxReclaimedSeq = _persistedHwmSeq;
                for (int i = 0; i < segIds.Count; i++)
                {
                    SegmentTracker tracker = _segments[segIds[i]];
                    bool allAcked = true;
                    foreach (long s in tracker.RecordSeqs)
                    {
                        if (s > maxReclaimedSeq) maxReclaimedSeq = s;
                        if (!_ackedInActiveSegments.Contains(s))
                        {
                            allAcked = false;
                            break;
                        }
                    }
                    if (allAcked) reclaimable.Add(tracker);
                }

                if (reclaimable.Count == 0) return;

                // Persist monotonic sequence/segment HWM BEFORE deleting any segment so
                // a crash before acked.log compaction can NEVER reuse sequence IDs.
                long nextSegHwm = Math.Max(_persistedHwmSegId, _activeSegmentId);
                for (int i = 0; i < reclaimable.Count; i++)
                {
                    if (reclaimable[i].SegmentId >= nextSegHwm)
                        nextSegHwm = reclaimable[i].SegmentId + 1;
                }
                if (!TryPersistSeqHwm(maxReclaimedSeq, nextSegHwm))
                    return;

                bool reclaimedAny = false;
                for (int i = 0; i < reclaimable.Count; i++)
                {
                    SegmentTracker tracker = reclaimable[i];
                    // Only remove segment tracking and its ACKs when File.Delete actually succeeded!
                    if (!TryDeleteFile(tracker.Path))
                        continue;

                    foreach (long s in tracker.RecordSeqs)
                        _ackedInActiveSegments.Remove(s);
                    _segments.Remove(tracker.SegmentId);
                    if (tracker.SegmentId == _activeSegmentId)
                    {
                        _activeSegmentId++;
                        _activeSegmentBytes = 0;
                    }
                    reclaimedAny = true;
                }

                if (reclaimedAny)
                    CompactAckLogAtomically();
            }
            catch (Exception ex)
            {
                if (fs != null)
                {
                    try
                    {
                        if (opened)
                        {
                            fs.SetLength(originalLength);
                            fs.Flush(true);
                        }
                    }
                    catch { }
                    finally
                    {
                        try { fs.Dispose(); } catch { }
                    }
                }
                AnalyticsLog.LogWarning($"[ZGS.Analytics] FileEventQueueStore ack persist failed: {ex.Message}");
            }
        }

        private bool TryPersistSeqHwm(long seqHwm, long segIdHwm)
        {
            try
            {
                long targetSeq = Math.Max(_persistedHwmSeq, seqHwm);
                long targetSeg = Math.Max(_persistedHwmSegId, segIdHwm);
                string payload = $"{targetSeq.ToString(CultureInfo.InvariantCulture)}\t{targetSeg.ToString(CultureInfo.InvariantCulture)}";
                uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(payload));
                string line = $"{crc:x8}\t{payload}\n";
                string path = Path.Combine(_rootDir, SeqHwmFileName);
                WriteAllBytesAtomic(path + ".tmp", path, Encoding.UTF8.GetBytes(line));
                _persistedHwmSeq = targetSeq;
                _persistedHwmSegId = targetSeg;
                return true;
            }
            catch (Exception ex)
            {
                AnalyticsLog.LogWarning($"[ZGS.Analytics] FileEventQueueStore HWM persist failed: {ex.Message}");
                return false;
            }
        }

        private void CompactAckLogAtomically()
        {
            try
            {
                string ackPath = Path.Combine(_rootDir, AckLogFileName);
                if (_ackedInActiveSegments.Count == 0)
                {
                    TryDeleteFile(ackPath);
                    return;
                }
                string tmpPath = ackPath + ".tmp";
                var sb = new StringBuilder(_ackedInActiveSegments.Count * 24);
                foreach (long seq in _ackedInActiveSegments)
                    sb.Append(FormatAckLine(seq));
                WriteAllBytesAtomic(tmpPath, ackPath, Encoding.UTF8.GetBytes(sb.ToString()));
            }
            catch (Exception ex)
            {
                AnalyticsLog.LogWarning($"[ZGS.Analytics] FileEventQueueStore ack compaction failed: {ex.Message}");
            }
        }

        private bool PersistQuarantineRecords(IReadOnlyList<QuarantineWorkItem> items)
        {
            try
            {
                string path = Path.Combine(_rootDir, QuarantineFileName);
                var lines = new List<string>();
                if (File.Exists(path))
                {
                    foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (!string.IsNullOrEmpty(line)) lines.Add(line);
                    }
                }

                for (int i = 0; i < items.Count; i++)
                {
                    QuarantineWorkItem item = items[i];
                    EventQueueRecord record = item.Record;
                    string sha;
                    using (var hasher = SHA256.Create())
                    {
                        byte[] h = hasher.ComputeHash(Encoding.UTF8.GetBytes(record.EventJson));
                        sha = BitConverter.ToString(h).Replace("-", "").ToLowerInvariant();
                    }

                    string BuildEntry(bool omit)
                    {
                        var entry = new StringBuilder(256);
                        entry.Append("{\"http_status\":").Append(item.HttpStatus.ToString(CultureInfo.InvariantCulture));
                        entry.Append(",\"event_id\":\"");
                        AnalyticsJsonWriter.AppendEscaped(entry, record.EventId);
                        entry.Append("\",\"sha256\":\"").Append(sha);
                        entry.Append("\",\"reason\":\"");
                        AnalyticsJsonWriter.AppendEscaped(entry, item.Reason ?? string.Empty);
                        entry.Append("\",\"payload_omitted\":").Append(omit ? "true" : "false");
                        if (!omit)
                        {
                            entry.Append(",\"json\":\"");
                            AnalyticsJsonWriter.AppendEscaped(entry, record.EventJson);
                            entry.Append('"');
                        }
                        entry.Append('}');
                        return entry.ToString();
                    }

                    bool omitPayload = record.Utf8Bytes > MaxQuarantineBytes / 2;
                    string serializedEntry = BuildEntry(omitPayload);
                    if (!omitPayload && Encoding.UTF8.GetByteCount(serializedEntry) > MaxQuarantineBytes)
                        serializedEntry = BuildEntry(true);
                    lines.Add(serializedEntry);
                }

                while (lines.Count > MaxQuarantineRecords ||
                       Encoding.UTF8.GetByteCount(string.Join("\n", lines)) > MaxQuarantineBytes)
                {
                    if (lines.Count == 1) break;
                    lines.RemoveAt(0);
                }

                string tmpPath = path + ".tmp";
                WriteAllBytesAtomic(tmpPath, path, Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));
                return true;
            }
            catch (Exception ex)
            {
                AnalyticsLog.LogWarning($"[ZGS.Analytics] Quarantine write failed: {ex.Message}");
                return false;
            }
        }

        private void ClearDiskFiles()
        {
            try
            {
                long maxSeq;
                lock (_lock)
                    maxSeq = Math.Max(_persistedHwmSeq, _nextSeq - 1);
                TryPersistSeqHwm(maxSeq, _activeSegmentId + 1);

                var remaining = new Dictionary<long, SegmentTracker>();
                foreach (var kv in _segments)
                {
                    if (!TryDeleteFile(kv.Value.Path))
                        remaining[kv.Key] = kv.Value;
                }
                _segments.Clear();
                foreach (var kv in remaining)
                    _segments[kv.Key] = kv.Value;

                _ackedInActiveSegments.Clear();
                _activeSegmentBytes = 0;
                _activeSegmentId++;
                if (_segments.Count == 0)
                    TryDeleteFile(Path.Combine(_rootDir, AckLogFileName));
            }
            catch { }
        }

        private void LoadExistingFromDisk(bool preserveEditorRows)
        {
            string ackPath = Path.Combine(_rootDir, AckLogFileName);
            string hwmPath = Path.Combine(_rootDir, SeqHwmFileName);
            string quarantinePath = Path.Combine(_rootDir, QuarantineFileName);

            RecoverBackupIfMissing(ackPath);
            RecoverBackupIfMissing(hwmPath);
            RecoverBackupIfMissing(quarantinePath);

            long hwmSeq = 0;
            long hwmSegId = 0;
            if (File.Exists(hwmPath))
            {
                try
                {
                    byte[] hwmBytes = File.ReadAllBytes(hwmPath);
                    int bom = StripUtf8BomOffset(hwmBytes);
                    string text = hwmBytes.Length > bom
                        ? Encoding.UTF8.GetString(hwmBytes, bom, hwmBytes.Length - bom)
                        : string.Empty;
                    foreach (string line in text.Split('\n'))
                    {
                        if (TryParseHwmLine(line.TrimEnd('\r'), out long s, out long seg))
                        {
                            hwmSeq = Math.Max(hwmSeq, s);
                            hwmSegId = Math.Max(hwmSegId, seg);
                        }
                    }
                }
                catch { }
            }

            var acked = new HashSet<long>();
            long maxAckedSeq = 0;
            if (File.Exists(ackPath))
            {
                byte[] ackBytes = File.ReadAllBytes(ackPath);
                int validEnd = ackBytes.Length;
                // Truncate incomplete trailing line left by a mid-write crash on acked.log!
                if (ackBytes.Length > 0 && ackBytes[ackBytes.Length - 1] != (byte)'\n')
                {
                    int lastNl = Array.LastIndexOf(ackBytes, (byte)'\n');
                    validEnd = lastNl >= 0 ? lastNl + 1 : 0;
                    try
                    {
                        using var fs = new FileStream(ackPath, FileMode.Open, FileAccess.Write, FileShare.Read);
                        fs.SetLength(validEnd);
                        fs.Flush(true);
                    }
                    catch { }
                    _corruptRecovered++;
                }

                int bom = StripUtf8BomOffset(ackBytes);
                string ackContent = validEnd > bom
                    ? Encoding.UTF8.GetString(ackBytes, bom, validEnd - bom)
                    : string.Empty;
                foreach (string rawLine in ackContent.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r');
                    if (string.IsNullOrEmpty(line)) continue;
                    if (TryParseAckLine(line, out long seq))
                    {
                        acked.Add(seq);
                        if (seq > maxAckedSeq) maxAckedSeq = seq;
                    }
                    else
                    {
                        _corruptRecovered++;
                    }
                }
            }

            var segmentFiles = new List<(long SegId, string Path)>();
            foreach (string file in Directory.GetFiles(_rootDir, SegmentPrefix + "*" + SegmentSuffix))
            {
                string name = Path.GetFileName(file);
                string numStr = name.Substring(SegmentPrefix.Length, name.Length - SegmentPrefix.Length - SegmentSuffix.Length);
                if (long.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long segId))
                    segmentFiles.Add((segId, file));
            }
            segmentFiles.Sort((a, b) => a.SegId.CompareTo(b.SegId));

            long maxSegSeq = 0;
            long maxSegId = 0;
            long lastPreservedSegment = 0;
            var emptyOrDoneSegments = new List<SegmentTracker>();

            for (int i = 0; i < segmentFiles.Count; i++)
            {
                long segId = segmentFiles[i].SegId;
                string segPath = segmentFiles[i].Path;
                maxSegId = Math.Max(maxSegId, segId);

                byte[] rawBytes = File.ReadAllBytes(segPath);
                int validEnd = rawBytes.Length;
                // Truncate incomplete trailing line left by a mid-write crash.
                if (rawBytes.Length > 0 && rawBytes[rawBytes.Length - 1] != (byte)'\n')
                {
                    int lastNl = Array.LastIndexOf(rawBytes, (byte)'\n');
                    validEnd = lastNl >= 0 ? lastNl + 1 : 0;
                    using (var fs = new FileStream(segPath, FileMode.Open, FileAccess.Write, FileShare.Read))
                    {
                        fs.SetLength(validEnd);
                        fs.Flush(true);
                    }
                    _corruptRecovered++;
                }

                int bomOffset = StripUtf8BomOffset(rawBytes);
                string content = validEnd > bomOffset ? Encoding.UTF8.GetString(rawBytes, bomOffset, validEnd - bomOffset) : string.Empty;
                var tracker = new SegmentTracker(segId, segPath);
                bool hasUnacked = false;

                foreach (string rawLine in content.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r');
                    if (string.IsNullOrEmpty(line)) continue;
                    if (!TryParseSegmentLine(line, out EventQueueRecord rec))
                    {
                        _corruptRecovered++;
                        continue;
                    }
                    maxSegSeq = Math.Max(maxSegSeq, rec.SequenceId);
                    tracker.RecordSeqs.Add(rec.SequenceId);
                    if (acked.Contains(rec.SequenceId))
                    {
                        _ackedInActiveSegments.Add(rec.SequenceId);
                        continue;
                    }
                    hasUnacked = true;
                    // Older versions mixed Editor and Player data. Keep the segment and sequence
                    // alive without acknowledging or uploading Editor records as player traffic.
                    if (preserveEditorRows && rec.EventJson.IndexOf("\"is_editor\":true", StringComparison.Ordinal) >= 0 &&
                        AnalyticsJsonWriter.HasRootField(rec.EventJson, "is_editor", true))
                    {
                        lastPreservedSegment = segId;
                        continue;
                    }
                    _pending.Add(new PendingEntry(rec));
                    _totalBytes += rec.Utf8Bytes;
                }

                if (!hasUnacked)
                {
                    emptyOrDoneSegments.Add(tracker);
                }
                else
                {
                    _segments[segId] = tracker;
                    _activeSegmentBytes = validEnd;
                }
            }

            long combinedMaxSeq = Math.Max(hwmSeq, Math.Max(maxAckedSeq, maxSegSeq));
            long combinedMaxSegId = Math.Max(hwmSegId, maxSegId);
            _persistedHwmSeq = combinedMaxSeq;
            _persistedHwmSegId = combinedMaxSegId;
            _nextSeq = Math.Max(1, combinedMaxSeq + 1);
            _activeSegmentId = combinedMaxSegId > 0 ? combinedMaxSegId : 1;
            // Do not pin new player ACKs to a segment retained for the Editor.
            if (_activeSegmentId == lastPreservedSegment)
            {
                _activeSegmentId++;
                _activeSegmentBytes = 0;
            }

            bool needCompactAck = false;
            if (emptyOrDoneSegments.Count > 0)
            {
                long nextSeg = Math.Max(_activeSegmentId, combinedMaxSegId + 1);
                if (TryPersistSeqHwm(combinedMaxSeq, nextSeg))
                {
                    for (int i = 0; i < emptyOrDoneSegments.Count; i++)
                    {
                        SegmentTracker tracker = emptyOrDoneSegments[i];
                        if (TryDeleteFile(tracker.Path))
                        {
                            foreach (long s in tracker.RecordSeqs)
                                _ackedInActiveSegments.Remove(s);
                            needCompactAck = true;
                        }
                        else
                        {
                            _segments[tracker.SegmentId] = tracker;
                        }
                    }
                    if (!_segments.ContainsKey(_activeSegmentId))
                    {
                        _activeSegmentId = nextSeg;
                        _activeSegmentBytes = 0;
                    }
                }
                else
                {
                    for (int i = 0; i < emptyOrDoneSegments.Count; i++)
                        _segments[emptyOrDoneSegments[i].SegmentId] = emptyOrDoneSegments[i];
                }
            }

            // Also persist HWM & clean stale acked.log entries when no segments remain on disk.
            if (_segments.Count == 0 && acked.Count > 0)
            {
                if (TryPersistSeqHwm(combinedMaxSeq, Math.Max(_activeSegmentId, 1)))
                    needCompactAck = true;
            }

            if (needCompactAck)
                CompactAckLogAtomically();
        }

        internal static string FormatAckLine(long seq)
        {
            string payload = seq.ToString(CultureInfo.InvariantCulture);
            uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(payload));
            return $"{crc:x8}\t{payload}\n";
        }

        internal static bool TryParseAckLine(string line, out long seq)
        {
            seq = 0;
            if (string.IsNullOrEmpty(line)) return false;
            int tab = line.IndexOf('\t');
            if (tab != 8) return false;
            if (!uint.TryParse(line.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint expectedCrc))
                return false;
            string payload = line.Substring(9);
            if (ComputeCrc32(Encoding.UTF8.GetBytes(payload)) != expectedCrc)
                return false;
            return long.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out seq) && seq > 0;
        }

        internal static bool TryParseHwmLine(string line, out long seq, out long segId)
        {
            seq = 0;
            segId = 0;
            if (string.IsNullOrEmpty(line)) return false;
            int tab0 = line.IndexOf('\t');
            if (tab0 != 8) return false;
            if (!uint.TryParse(line.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint expectedCrc))
                return false;
            string payload = line.Substring(9);
            if (ComputeCrc32(Encoding.UTF8.GetBytes(payload)) != expectedCrc)
                return false;
            int tab1 = payload.IndexOf('\t');
            if (tab1 <= 0) return false;
            return long.TryParse(payload.Substring(0, tab1), NumberStyles.Integer, CultureInfo.InvariantCulture, out seq)
                   && seq >= 0
                   && long.TryParse(payload.Substring(tab1 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out segId)
                   && segId >= 0;
        }

        internal static string FormatSegmentLine(EventQueueRecord record)
        {
            string kind = record.Durable ? "D" : "B";
            string payload = $"{record.SequenceId.ToString(CultureInfo.InvariantCulture)}\t{kind}\t{record.EventId}\t{record.EventJson}";
            uint crc = ComputeCrc32(Encoding.UTF8.GetBytes(payload));
            return $"{crc:x8}\t{payload}";
        }

        internal static bool TryParseSegmentLine(string line, out EventQueueRecord record)
        {
            record = default;
            if (string.IsNullOrEmpty(line)) return false;
            int tab0 = line.IndexOf('\t');
            if (tab0 != 8) return false;
            string crcHex = line.Substring(0, 8);
            if (!uint.TryParse(crcHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint expectedCrc))
                return false;

            string payload = line.Substring(9);
            uint actualCrc = ComputeCrc32(Encoding.UTF8.GetBytes(payload));
            if (actualCrc != expectedCrc) return false;

            int tab1 = payload.IndexOf('\t');
            if (tab1 <= 0) return false;
            int tab2 = payload.IndexOf('\t', tab1 + 1);
            if (tab2 <= tab1 + 1) return false;
            int tab3 = payload.IndexOf('\t', tab2 + 1);
            if (tab3 <= tab2 + 1) return false;

            if (!long.TryParse(payload.Substring(0, tab1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long seq) || seq <= 0)
                return false;
            string kind = payload.Substring(tab1 + 1, tab2 - tab1 - 1);
            if (kind != "D" && kind != "B") return false;
            string eventId = payload.Substring(tab2 + 1, tab3 - tab2 - 1);
            string json = payload.Substring(tab3 + 1);
            if (string.IsNullOrEmpty(eventId) || string.IsNullOrEmpty(json)) return false;

            record = new EventQueueRecord(seq, eventId, json, Encoding.UTF8.GetByteCount(json), kind == "D");
            return true;
        }

        private static int StripUtf8BomOffset(byte[] rawBytes) =>
            rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF ? 3 : 0;

        private string SegmentPath(long segId) =>
            Path.Combine(_rootDir, $"{SegmentPrefix}{segId.ToString("D6", CultureInfo.InvariantCulture)}{SegmentSuffix}");

        private long SafeFreeDiskBytes()
        {
            try { return _freeDiskBytesProvider(_rootDir); }
            catch { return long.MaxValue; }
        }

        private static long DefaultFreeDiskBytes(string dir)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            // DriveInfo.AvailableFreeSpace is NOT_SUPPORTED_IL2CPP; avoid throwing NotSupportedException per event.
            return long.MaxValue;
#else
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(dir));
                return string.IsNullOrEmpty(root) ? long.MaxValue : new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return long.MaxValue; }
#endif
        }

        private static void RecoverBackupIfMissing(string targetPath)
        {
            string bakPath = targetPath + ".bak";
            string tmpPath = targetPath + ".tmp";
            try
            {
                if (!File.Exists(targetPath) && File.Exists(bakPath))
                    File.Move(bakPath, targetPath);
                else if (File.Exists(targetPath) && File.Exists(bakPath))
                    TryDeleteFile(bakPath);
                if (File.Exists(tmpPath))
                    TryDeleteFile(tmpPath);
            }
            catch { }
        }

        private static void WriteAllBytesAtomic(string tmpPath, string targetPath, byte[] data)
        {
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }

            if (!File.Exists(targetPath))
            {
                File.Move(tmpPath, targetPath);
                return;
            }

            string bakPath = targetPath + ".bak";
            try
            {
                File.Replace(tmpPath, targetPath, bakPath);
                TryDeleteFile(bakPath);
            }
            catch (Exception replaceEx) when (replaceEx is PlatformNotSupportedException || replaceEx is IOException || replaceEx is UnauthorizedAccessException)
            {
                // Cross-platform fallback keeping a recoverable `.bak` copy until Move succeeds.
                File.Copy(targetPath, bakPath, overwrite: true);
                File.Delete(targetPath);
                File.Move(tmpPath, targetPath);
                TryDeleteFile(bakPath);
            }
        }

        private static bool TryDeleteFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return true;
                File.Delete(path);
                return !File.Exists(path);
            }
            catch (Exception ex)
            {
                AnalyticsLog.LogWarning($"[ZGS.Analytics] File delete failed for '{path}': {ex.Message}");
                return false;
            }
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        private static uint ComputeCrc32(byte[] bytes)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < bytes.Length; i++)
                crc = Crc32Table[(crc ^ bytes[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        private sealed class PendingEntry
        {
            public EventQueueRecord Record { get; }
            public PendingEntry(EventQueueRecord record) => Record = record;
        }

        private sealed class SegmentTracker
        {
            public long SegmentId { get; }
            public string Path { get; }
            public HashSet<long> RecordSeqs { get; } = new();
            public SegmentTracker(long segmentId, string path) { SegmentId = segmentId; Path = path; }
        }

        private readonly struct QuarantineWorkItem
        {
            public EventQueueRecord Record { get; }
            public long HttpStatus { get; }
            public string Reason { get; }

            public QuarantineWorkItem(EventQueueRecord record, long httpStatus, string reason)
            {
                Record = record;
                HttpStatus = httpStatus;
                Reason = reason;
            }
        }

        private enum WriteOpKind { Append, Ack, QuarantineBatch, FlushBarrier, ClearAll }
        private enum OpState { Pending, InProgress, Completed, Cancelled }

        private sealed class WriteOp
        {
            public WriteOpKind Kind { get; private set; }
            public OpState State { get; set; } = OpState.Pending;
            public long ClearEpoch { get; private set; }
            public EventQueueRecord Record { get; private set; }
            public long[] EvictedSeqsOnSuccess { get; private set; }
            public long[] AckSeqs { get; private set; }
            public List<QuarantineWorkItem> QuarantineItems { get; private set; }
            public ManualResetEventSlim Barrier { get; private set; }
            public bool BarrierDisposed { get; set; }
            public bool TimedOutWhileInProgress { get; set; }
            public bool Succeeded { get; set; }

            public static WriteOp Append(EventQueueRecord rec, ManualResetEventSlim barrier, long clearEpoch, long[] evictedSeqsOnSuccess) =>
                new() { Kind = WriteOpKind.Append, Record = rec, Barrier = barrier, ClearEpoch = clearEpoch, EvictedSeqsOnSuccess = evictedSeqsOnSuccess };
            public static WriteOp Ack(long[] seqs, long clearEpoch) =>
                new() { Kind = WriteOpKind.Ack, AckSeqs = seqs, ClearEpoch = clearEpoch };
            public static WriteOp QuarantineBatch(List<QuarantineWorkItem> items, ManualResetEventSlim barrier, long clearEpoch) =>
                new() { Kind = WriteOpKind.QuarantineBatch, QuarantineItems = items, Barrier = barrier, ClearEpoch = clearEpoch };
            public static WriteOp FlushBarrier(ManualResetEventSlim barrier, long clearEpoch) =>
                new() { Kind = WriteOpKind.FlushBarrier, Barrier = barrier, ClearEpoch = clearEpoch };
            public static WriteOp ClearAll(ManualResetEventSlim barrier, long clearEpoch) =>
                new() { Kind = WriteOpKind.ClearAll, Barrier = barrier, ClearEpoch = clearEpoch };
        }
    }
}
