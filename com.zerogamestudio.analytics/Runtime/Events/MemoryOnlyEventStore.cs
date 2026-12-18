using System;
using System.Collections.Generic;
using System.Text;

namespace ZGS.Analytics
{
    /// <summary>
    /// Explicit lossy in-memory fallback store for environments where local
    /// persistent cache writes are prohibited (for example console platforms
    /// without an approved platform cache adapter).
    /// WARNING: Unsent events in this store are lost on process termination.
    /// </summary>
    public sealed class MemoryOnlyEventStore : IAnalyticsEventStore
    {
        public const int DefaultMaxEvents = 2000;
        public const long DefaultMaxBytes = 8L * 1024L * 1024L;
        private const int MaxQuarantineRecords = 16;

        private readonly object _lock = new();
        private readonly List<EventQueueRecord> _items = new();
        private readonly List<string> _quarantine = new();
        private readonly int _maxEvents;
        private readonly long _maxBytes;

        private long _nextSeq = 1;
        private long _totalBytes;
        private long _droppedBuffered;
        private long _droppedDurable;
        private long _quarantinedPermanent;

        public MemoryOnlyEventStore(int maxEvents = DefaultMaxEvents, long maxBytes = DefaultMaxBytes)
        {
            if (maxEvents <= 0) throw new ArgumentOutOfRangeException(nameof(maxEvents));
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            _maxEvents = maxEvents;
            _maxBytes = maxBytes;
        }

        public bool IsLossyMemoryOnly => true;

        public int Count
        {
            get { lock (_lock) return _items.Count; }
        }

        public long TotalBytes
        {
            get { lock (_lock) return _totalBytes; }
        }

        public EventQueueDropStats Stats
        {
            get { lock (_lock) return new EventQueueDropStats(_droppedBuffered, _droppedDurable, _quarantinedPermanent, 0); }
        }

        public bool Enqueue(string eventId, string eventJson, bool durable)
        {
            if (string.IsNullOrEmpty(eventId) || string.IsNullOrEmpty(eventJson))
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

            lock (_lock)
            {
                // Pre-compute full eviction plan BEFORE mutating so failed durable
                // enqueue never partially evicts existing buffered events.
                List<int> evictIndices = null;
                int projectedCount = _items.Count;
                long projectedBytes = _totalBytes;

                if (projectedCount >= _maxEvents || projectedBytes + utf8Bytes > _maxBytes)
                {
                    if (!durable)
                    {
                        _droppedBuffered++;
                        return false;
                    }

                    evictIndices = new List<int>();
                    for (int i = 0; i < _items.Count && (projectedCount >= _maxEvents || projectedBytes + utf8Bytes > _maxBytes); i++)
                    {
                        if (_items[i].Durable) continue;
                        evictIndices.Add(i);
                        projectedCount--;
                        projectedBytes -= _items[i].Utf8Bytes;
                    }

                    if (projectedCount >= _maxEvents || projectedBytes + utf8Bytes > _maxBytes)
                    {
                        _droppedDurable++;
                        return false;
                    }

                    for (int i = evictIndices.Count - 1; i >= 0; i--)
                    {
                        int idx = evictIndices[i];
                        _totalBytes -= _items[idx].Utf8Bytes;
                        _items.RemoveAt(idx);
                        _droppedBuffered++;
                    }
                }

                var rec = new EventQueueRecord(_nextSeq++, eventId, eventJson, utf8Bytes, durable);
                _items.Add(rec);
                _totalBytes += utf8Bytes;
                return true;
            }
        }

        public IReadOnlyList<EventQueueRecord> PeekBatch(int maxItems, int maxUtf8Bytes)
        {
            if (maxItems <= 0 || maxUtf8Bytes <= 0) return Array.Empty<EventQueueRecord>();
            lock (_lock)
            {
                if (_items.Count == 0) return Array.Empty<EventQueueRecord>();
                var batch = new List<EventQueueRecord>(Math.Min(maxItems, _items.Count));
                long bytes = 0;
                for (int i = 0; i < _items.Count && batch.Count < maxItems; i++)
                {
                    EventQueueRecord item = _items[i];
                    if (batch.Count > 0 && bytes + item.Utf8Bytes > maxUtf8Bytes)
                        break;
                    batch.Add(item);
                    bytes += item.Utf8Bytes;
                }
                return batch;
            }
        }

        public void MarkAcknowledged(IReadOnlyList<long> sequenceIds)
        {
            if (sequenceIds == null || sequenceIds.Count == 0) return;
            var ackSet = new HashSet<long>(sequenceIds);
            lock (_lock)
            {
                for (int i = _items.Count - 1; i >= 0; i--)
                {
                    if (ackSet.Contains(_items[i].SequenceId))
                    {
                        _totalBytes -= _items[i].Utf8Bytes;
                        _items.RemoveAt(i);
                    }
                }
            }
        }

        public bool TryQuarantine(long sequenceId, long httpStatus, string reason) =>
            TryQuarantineBatch(new[] { new QuarantineRequest(sequenceId, httpStatus, reason) });

        public bool TryQuarantineBatch(IReadOnlyList<QuarantineRequest> requests)
        {
            if (requests == null || requests.Count == 0)
                return true;
            lock (_lock)
            {
                for (int r = 0; r < requests.Count; r++)
                {
                    QuarantineRequest req = requests[r];
                    for (int i = 0; i < _items.Count; i++)
                    {
                        if (_items[i].SequenceId != req.SequenceId) continue;
                        EventQueueRecord item = _items[i];
                        _totalBytes -= item.Utf8Bytes;
                        _items.RemoveAt(i);
                        _quarantinedPermanent++;
                        _quarantine.Add($"{req.HttpStatus}\t{item.EventId}\t{req.Reason ?? string.Empty}");
                        while (_quarantine.Count > MaxQuarantineRecords)
                            _quarantine.RemoveAt(0);
                        break;
                    }
                }
                return true;
            }
        }

        public void FlushPersistence(int timeoutMs = 2000) { }

        public void Clear()
        {
            lock (_lock)
            {
                _items.Clear();
                _totalBytes = 0;
            }
        }

        public string[] GetPendingJsonSnapshot()
        {
            lock (_lock)
            {
                var result = new string[_items.Count];
                for (int i = 0; i < _items.Count; i++)
                    result[i] = _items[i].EventJson;
                return result;
            }
        }

        public bool[] GetDurabilitySnapshot()
        {
            lock (_lock)
            {
                var result = new bool[_items.Count];
                for (int i = 0; i < _items.Count; i++)
                    result[i] = _items[i].Durable;
                return result;
            }
        }

        public string GetQuarantineSnapshot()
        {
            lock (_lock) return string.Join("\n", _quarantine);
        }

        public void Dispose() { }
    }
}
