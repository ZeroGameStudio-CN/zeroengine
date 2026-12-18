using System;
using System.Collections.Generic;

namespace ZGS.Analytics
{
    public readonly struct EventQueueRecord
    {
        public long SequenceId { get; }
        public string EventId { get; }
        public string EventJson { get; }
        public int Utf8Bytes { get; }
        public bool Durable { get; }

        public EventQueueRecord(long sequenceId, string eventId, string eventJson, int utf8Bytes, bool durable)
        {
            SequenceId = sequenceId;
            EventId = eventId;
            EventJson = eventJson;
            Utf8Bytes = utf8Bytes;
            Durable = durable;
        }
    }

    public readonly struct QuarantineRequest
    {
        public long SequenceId { get; }
        public long HttpStatus { get; }
        public string Reason { get; }

        public QuarantineRequest(long sequenceId, long httpStatus, string reason)
        {
            SequenceId = sequenceId;
            HttpStatus = httpStatus;
            Reason = reason ?? string.Empty;
        }
    }

    public readonly struct EventQueueDropStats
    {
        public long DroppedBuffered { get; }
        public long DroppedDurable { get; }
        public long QuarantinedPermanent { get; }
        public long CorruptRecordsRecovered { get; }

        public EventQueueDropStats(
            long droppedBuffered,
            long droppedDurable,
            long quarantinedPermanent,
            long corruptRecordsRecovered)
        {
            DroppedBuffered = droppedBuffered;
            DroppedDurable = droppedDurable;
            QuarantinedPermanent = quarantinedPermanent;
            CorruptRecordsRecovered = corruptRecordsRecovered;
        }
    }

    /// <summary>
    /// Pluggable event persistence contract for multi-platform analytics.
    /// Desktop/Mobile use <see cref="FileEventQueueStore"/> (segmented append-only
    /// CRC-checked files with single background writer). Console targets with
    /// restricted local save quotas may supply a platform-approved cache adapter
    /// or explicitly opt into <see cref="MemoryOnlyEventStore"/> (lossy on kill).
    /// </summary>
    public interface IAnalyticsEventStore : IDisposable
    {
        int Count { get; }
        long TotalBytes { get; }
        bool IsLossyMemoryOnly { get; }
        EventQueueDropStats Stats { get; }

        bool Enqueue(string eventId, string eventJson, bool durable);
        IReadOnlyList<EventQueueRecord> PeekBatch(int maxItems, int maxUtf8Bytes);
        void MarkAcknowledged(IReadOnlyList<long> sequenceIds);
        bool TryQuarantine(long sequenceId, long httpStatus, string reason);
        bool TryQuarantineBatch(IReadOnlyList<QuarantineRequest> requests);
        void FlushPersistence(int timeoutMs = 2000);
        void Clear();

        string[] GetPendingJsonSnapshot();
        bool[] GetDurabilitySnapshot();
        string GetQuarantineSnapshot();
    }
}
