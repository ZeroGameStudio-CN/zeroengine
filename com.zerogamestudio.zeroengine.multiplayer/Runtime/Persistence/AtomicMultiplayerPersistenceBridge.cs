#if ZE_MULTIPLAYER_HAS_PERSISTENCE
using System;
using System.IO;
using ZeroEngine.Multiplayer.Recovery;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Multiplayer.Persistence
{
    public delegate bool CheckpointEnvelopeDecoder<TState>(
        Stream source,
        out CheckpointEnvelope<TState> envelope,
        out CheckpointStoreStatus status,
        out string diagnostic);

    /// <summary>
    /// Atomic, monotonic-epoch checkpoint store bridging <see cref="ICheckpointEnvelopeStore{TState}"/>
    /// onto <see cref="AtomicVerifiedFileStore{TPayload}"/>. Rejects stale hosts or regressive sequences.
    /// </summary>
    public sealed class AtomicCheckpointEnvelopeStore<TState> : ICheckpointEnvelopeStore<TState>
    {
        private readonly int _expectedSchemaVersion;
        private readonly AtomicVerifiedFileStore<CheckpointEnvelope<TState>> _store;

        public AtomicCheckpointEnvelopeStore(
            string pathStem,
            int expectedSchemaVersion,
            Func<CheckpointEnvelope<TState>, byte[]> encode,
            CheckpointEnvelopeDecoder<TState> decode)
        {
            if (expectedSchemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(expectedSchemaVersion));
            if (encode == null)
                throw new ArgumentNullException(nameof(encode));
            if (decode == null)
                throw new ArgumentNullException(nameof(decode));

            _expectedSchemaVersion = expectedSchemaVersion;
            _store = new AtomicVerifiedFileStore<CheckpointEnvelope<TState>>(
                pathStem,
                encode,
                (Stream stream, out CheckpointEnvelope<TState> payload, out string diagnostic) =>
                {
                    if (!decode(stream, out payload, out CheckpointStoreStatus status, out diagnostic))
                        return MapToVerifiedStatus(status);
                    if (payload == null)
                    {
                        diagnostic = "checkpoint.null_envelope";
                        return VerifiedFileStatus.Corrupt;
                    }
                    if (payload.SchemaVersion != _expectedSchemaVersion)
                    {
                        diagnostic = $"checkpoint.unsupported_schema:{payload.SchemaVersion}";
                        return VerifiedFileStatus.UnsupportedSchema;
                    }
                    return VerifiedFileStatus.Valid;
                });
        }

        public string CurrentPath => _store.CurrentPath;
        public string PreviousPath => _store.PreviousPath;

        public CheckpointStoreResult<TState> Read() => MapResult(_store.Read());

        public CheckpointStoreResult<TState> SaveAtomic(CheckpointEnvelope<TState> envelope)
        {
            if (envelope == null)
                throw new ArgumentNullException(nameof(envelope));
            if (envelope.SchemaVersion != _expectedSchemaVersion)
                return new CheckpointStoreResult<TState>(CheckpointStoreStatus.UnsupportedSchema, diagnostic: $"checkpoint.unsupported_schema:{envelope.SchemaVersion}");

            VerifiedFileResult<CheckpointEnvelope<TState>> writeResult = _store.Write(
                envelope,
                (current, candidate) =>
                {
                    if (candidate.Payload == null)
                        return VerifiedFileWriteDecision.Reject;
                    if (!current.Succeeded || current.Payload == null)
                        return VerifiedFileWriteDecision.Publish;

                    // Reject stale epochs or non-advancing checkpoint sequences for the same session.
                    if (current.Payload.SessionId == candidate.Payload.SessionId &&
                        !candidate.Payload.IsNewerThan(current.Payload))
                    {
                        return VerifiedFileWriteDecision.Reject;
                    }

                    return VerifiedFileWriteDecision.Publish;
                });

            if (writeResult.Status == VerifiedFileStatus.Rejected)
            {
                return new CheckpointStoreResult<TState>(
                    CheckpointStoreStatus.RejectedStaleSequence,
                    writeResult.Payload,
                    writeResult.Sha256,
                    "checkpoint.stale_epoch_or_sequence");
            }

            return MapResult(writeResult);
        }

        private static CheckpointStoreResult<TState> MapResult(VerifiedFileResult<CheckpointEnvelope<TState>> result)
        {
            CheckpointStoreStatus status = result.Status switch
            {
                VerifiedFileStatus.Missing => CheckpointStoreStatus.Missing,
                VerifiedFileStatus.Valid => CheckpointStoreStatus.Valid,
                VerifiedFileStatus.RecoveredBackup => CheckpointStoreStatus.RecoveredPrevious,
                VerifiedFileStatus.Corrupt => CheckpointStoreStatus.Corrupt,
                VerifiedFileStatus.UnsupportedSchema => CheckpointStoreStatus.UnsupportedSchema,
                VerifiedFileStatus.Rejected => CheckpointStoreStatus.RejectedStaleSequence,
                _ => CheckpointStoreStatus.IoFailure
            };
            return new CheckpointStoreResult<TState>(status, result.Payload, result.Sha256, result.Diagnostic ?? result.Cause?.Message);
        }

        private static VerifiedFileStatus MapToVerifiedStatus(CheckpointStoreStatus status) => status switch
        {
            CheckpointStoreStatus.Valid => VerifiedFileStatus.Valid,
            CheckpointStoreStatus.UnsupportedSchema => VerifiedFileStatus.UnsupportedSchema,
            CheckpointStoreStatus.IoFailure => VerifiedFileStatus.IoFailure,
            _ => VerifiedFileStatus.Corrupt
        };
    }

    public delegate bool ReceiptInboxDecoder<TReceipt>(
        Stream source,
        out ReceiptInboxSnapshot<TReceipt> snapshot,
        out CheckpointStoreStatus status,
        out string diagnostic) where TReceipt : class;

    /// <summary>
    /// Atomic durable inbox store and ordered crash-recovery runner pairing
    /// <see cref="IdempotentReceiptLedger{TReceipt}"/> with <see cref="AtomicVerifiedFileStore{TPayload}"/>
    /// and <see cref="ReceiptRecoveryProcessor{TReceipt}"/>.
    /// </summary>
    public sealed class AtomicReceiptInboxStore<TReceipt> : IReceiptInboxStore<TReceipt> where TReceipt : class
    {
        private readonly int _expectedSchemaVersion;
        private readonly AtomicVerifiedFileStore<ReceiptInboxSnapshot<TReceipt>> _store;

        public AtomicReceiptInboxStore(
            string pathStem,
            int expectedSchemaVersion,
            Func<ReceiptInboxSnapshot<TReceipt>, byte[]> encode,
            ReceiptInboxDecoder<TReceipt> decode)
        {
            if (expectedSchemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(expectedSchemaVersion));
            if (encode == null)
                throw new ArgumentNullException(nameof(encode));
            if (decode == null)
                throw new ArgumentNullException(nameof(decode));

            _expectedSchemaVersion = expectedSchemaVersion;
            _store = new AtomicVerifiedFileStore<ReceiptInboxSnapshot<TReceipt>>(
                pathStem,
                encode,
                (Stream stream, out ReceiptInboxSnapshot<TReceipt> payload, out string diagnostic) =>
                {
                    if (!decode(stream, out payload, out CheckpointStoreStatus status, out diagnostic))
                    {
                        return status == CheckpointStoreStatus.UnsupportedSchema
                            ? VerifiedFileStatus.UnsupportedSchema
                            : VerifiedFileStatus.Corrupt;
                    }
                    if (payload == null)
                    {
                        diagnostic = "receipt_inbox.null";
                        return VerifiedFileStatus.Corrupt;
                    }
                    if (payload.SchemaVersion != _expectedSchemaVersion)
                    {
                        diagnostic = $"receipt_inbox.unsupported_schema:{payload.SchemaVersion}";
                        return VerifiedFileStatus.UnsupportedSchema;
                    }
                    return VerifiedFileStatus.Valid;
                });
        }

        public bool TryRead(out ReceiptInboxSnapshot<TReceipt> snapshot, out CheckpointStoreStatus status, out string diagnostic)
        {
            VerifiedFileResult<ReceiptInboxSnapshot<TReceipt>> result = _store.Read();
            snapshot = result.Payload;
            status = MapStatus(result.Status);
            diagnostic = result.Diagnostic ?? result.Cause?.Message ?? string.Empty;
            return result.Succeeded;
        }

        public bool TrySaveAtomic(ReceiptInboxSnapshot<TReceipt> snapshot, out CheckpointStoreStatus status, out string diagnostic)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            if (snapshot.SchemaVersion != _expectedSchemaVersion)
            {
                status = CheckpointStoreStatus.UnsupportedSchema;
                diagnostic = $"receipt_inbox.unsupported_schema:{snapshot.SchemaVersion}";
                return false;
            }

            VerifiedFileResult<ReceiptInboxSnapshot<TReceipt>> result = _store.Write(
                snapshot,
                (current, candidate) =>
                {
                    if (candidate.Payload == null)
                        return VerifiedFileWriteDecision.Reject;
                    if (!current.Succeeded || current.Payload == null)
                        return VerifiedFileWriteDecision.Publish;
                    if (current.Payload.SessionId == candidate.Payload.SessionId &&
                        candidate.Payload.Revision < current.Payload.Revision)
                    {
                        return VerifiedFileWriteDecision.Reject;
                    }

                    return VerifiedFileWriteDecision.Publish;
                });

            status = MapStatus(result.Status);
            diagnostic = result.Diagnostic ?? result.Cause?.Message ?? string.Empty;
            return result.Succeeded;
        }

        /// <summary>
        /// Recovers all pending receipts in order: commits each via <paramref name="commitReceipt"/>,
        /// marks it applied in <paramref name="ledger"/>, and atomically persists the updated inbox revision.
        /// </summary>
        public ReceiptRecoveryResult RecoverPending(
            SessionId sessionId,
            IdempotentReceiptLedger<TReceipt> ledger,
            ulong persistedRevision,
            Func<TReceipt, string> getReceiptId,
            Func<TReceipt, ulong> getFingerprint,
            Func<TReceipt, ReceiptRecoveryStepResult> commitReceipt)
        {
            if (ledger == null) throw new ArgumentNullException(nameof(ledger));
            if (getReceiptId == null) throw new ArgumentNullException(nameof(getReceiptId));
            if (getFingerprint == null) throw new ArgumentNullException(nameof(getFingerprint));
            if (commitReceipt == null) throw new ArgumentNullException(nameof(commitReceipt));

            TReceipt[] pending = ledger.CopyPending();
            return ReceiptRecoveryProcessor<TReceipt>.Recover(
                pending,
                persistedRevision,
                commitReceipt,
                (receipt, nextRevision) =>
                {
                    ReceiptLedgerError markErr = ledger.MarkApplied(getReceiptId(receipt), getFingerprint(receipt));
                    if (markErr != ReceiptLedgerError.None)
                        return ReceiptRecoveryStepResult.Fail($"receipt_ledger.{markErr}");

                    var nextSnapshot = ReceiptInboxSnapshot<TReceipt>.CaptureFromLedger(
                        _expectedSchemaVersion,
                        sessionId,
                        nextRevision,
                        ledger);
                    return TrySaveAtomic(nextSnapshot, out _, out string diag)
                        ? ReceiptRecoveryStepResult.Complete()
                        : ReceiptRecoveryStepResult.Fail(diag);
                });
        }

        private static CheckpointStoreStatus MapStatus(VerifiedFileStatus status) => status switch
        {
            VerifiedFileStatus.Missing => CheckpointStoreStatus.Missing,
            VerifiedFileStatus.Valid => CheckpointStoreStatus.Valid,
            VerifiedFileStatus.RecoveredBackup => CheckpointStoreStatus.RecoveredPrevious,
            VerifiedFileStatus.Corrupt => CheckpointStoreStatus.Corrupt,
            VerifiedFileStatus.UnsupportedSchema => CheckpointStoreStatus.UnsupportedSchema,
            VerifiedFileStatus.Rejected => CheckpointStoreStatus.RejectedStaleSequence,
            _ => CheckpointStoreStatus.IoFailure
        };
    }
}
#endif
