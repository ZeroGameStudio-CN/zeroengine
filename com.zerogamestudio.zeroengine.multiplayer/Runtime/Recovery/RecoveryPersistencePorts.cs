using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Recovery
{
    public enum CheckpointStoreStatus : byte
    {
        Missing = 0,
        Valid = 1,
        RecoveredPrevious = 2,
        Corrupt = 3,
        UnsupportedSchema = 4,
        RejectedStaleSequence = 5,
        IoFailure = 6
    }

    /// <summary>Single-version structured checkpoint envelope without multi-generation legacy migration baggage.</summary>
    public sealed class CheckpointEnvelope<TState>
    {
        public CheckpointEnvelope(
            int schemaVersion,
            SessionId sessionId,
            uint stateEpoch,
            ulong checkpointSequence,
            string contentFingerprint,
            string savedUtcIso8601,
            TState payload)
        {
            if (schemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(schemaVersion));
            if (string.IsNullOrWhiteSpace(sessionId.Value))
                throw new ArgumentException("Session id is required.", nameof(sessionId));
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (checkpointSequence == 0ul)
                throw new ArgumentOutOfRangeException(nameof(checkpointSequence));

            SchemaVersion = schemaVersion;
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            CheckpointSequence = checkpointSequence;
            ContentFingerprint = contentFingerprint?.Trim() ?? string.Empty;
            SavedUtcIso8601 = savedUtcIso8601?.Trim() ?? string.Empty;
            Payload = payload;
        }

        public int SchemaVersion { get; }
        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public ulong CheckpointSequence { get; }
        public string ContentFingerprint { get; }
        public string SavedUtcIso8601 { get; }
        public TState Payload { get; }

        public bool IsNewerThan(CheckpointEnvelope<TState> current)
        {
            if (current == null)
                return true;
            if (StateEpoch != current.StateEpoch)
                return StateEpoch > current.StateEpoch;
            return CheckpointSequence > current.CheckpointSequence;
        }
    }

    public readonly struct CheckpointStoreResult<TState>
    {
        public CheckpointStoreResult(
            CheckpointStoreStatus status,
            CheckpointEnvelope<TState> envelope = null,
            string sha256 = null,
            string diagnostic = null)
        {
            Status = status;
            Envelope = envelope;
            Sha256 = sha256 ?? string.Empty;
            Diagnostic = diagnostic ?? string.Empty;
        }

        public CheckpointStoreStatus Status { get; }
        public CheckpointEnvelope<TState> Envelope { get; }
        public string Sha256 { get; }
        public string Diagnostic { get; }
        public bool Succeeded => Status == CheckpointStoreStatus.Valid || Status == CheckpointStoreStatus.RecoveredPrevious;
    }

    /// <summary>SDK-neutral checkpoint storage port implemented by ZeroEngine.Multiplayer.Persistence or custom stores.</summary>
    public interface ICheckpointEnvelopeStore<TState>
    {
        CheckpointStoreResult<TState> Read();
        CheckpointStoreResult<TState> SaveAtomic(CheckpointEnvelope<TState> envelope);
    }

    public sealed class ReceiptInboxSnapshot<TReceipt> where TReceipt : class
    {
        public ReceiptInboxSnapshot(
            int schemaVersion,
            SessionId sessionId,
            ulong revision,
            TReceipt[] pending,
            IReadOnlyDictionary<string, ulong> applied,
            string[] acknowledged)
        {
            if (schemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(schemaVersion));
            if (string.IsNullOrWhiteSpace(sessionId.Value))
                throw new ArgumentException("Session id is required.", nameof(sessionId));

            SchemaVersion = schemaVersion;
            SessionId = sessionId;
            Revision = revision;
            Pending = pending ?? Array.Empty<TReceipt>();
            Applied = applied ?? new Dictionary<string, ulong>(StringComparer.Ordinal);
            Acknowledged = acknowledged ?? Array.Empty<string>();
        }

        public int SchemaVersion { get; }
        public SessionId SessionId { get; }
        public ulong Revision { get; }
        public TReceipt[] Pending { get; }
        public IReadOnlyDictionary<string, ulong> Applied { get; }
        public string[] Acknowledged { get; }

        public static ReceiptInboxSnapshot<TReceipt> CaptureFromLedger(
            int schemaVersion,
            SessionId sessionId,
            ulong revision,
            IdempotentReceiptLedger<TReceipt> ledger)
        {
            if (ledger == null)
                throw new ArgumentNullException(nameof(ledger));

            ledger.CopyState(out TReceipt[] pending, out IReadOnlyDictionary<string, ulong> applied, out string[] acknowledged);
            return new ReceiptInboxSnapshot<TReceipt>(schemaVersion, sessionId, revision, pending, applied, acknowledged);
        }
    }

    public interface IReceiptInboxStore<TReceipt> where TReceipt : class
    {
        bool TryRead(out ReceiptInboxSnapshot<TReceipt> snapshot, out CheckpointStoreStatus status, out string diagnostic);
        bool TrySaveAtomic(ReceiptInboxSnapshot<TReceipt> snapshot, out CheckpointStoreStatus status, out string diagnostic);
    }
}
