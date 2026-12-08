using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace ZeroEngine.Multiplayer.Recovery
{
    public readonly struct RecoverySnapshotId : IEquatable<RecoverySnapshotId>
    {
        public RecoverySnapshotId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Snapshot id is required.", nameof(value));
            Value = value.Trim();
        }

        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);
        public bool Equals(RecoverySnapshotId other) =>
            string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is RecoverySnapshotId other && Equals(other);
        public override int GetHashCode() =>
            Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;
        public static bool operator ==(RecoverySnapshotId left, RecoverySnapshotId right) => left.Equals(right);
        public static bool operator !=(RecoverySnapshotId left, RecoverySnapshotId right) => !left.Equals(right);
    }

    public sealed class RecoverySnapshotManifest
    {
        public const int MaximumPayloadBytes = 4 * 1024 * 1024;
        public const int MaximumChunkBytes = 32 * 1024;
        public const int MaximumChunkCount = 256;

        public RecoverySnapshotManifest(
            SessionId sessionId,
            uint stateEpoch,
            RecoverySnapshotId snapshotId,
            string playerId,
            int seatIndex,
            ulong snapshotSequence,
            ulong barrierSequence,
            int payloadLength,
            int chunkSize,
            int chunkCount,
            string payloadSha256)
        {
            if (string.IsNullOrWhiteSpace(sessionId.Value) || !snapshotId.IsValid || string.IsNullOrWhiteSpace(playerId))
                throw new ArgumentException("Recovery snapshot identity is invalid.");
            if (stateEpoch == 0u || snapshotSequence == 0ul)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));
            if (payloadLength <= 0 || payloadLength > MaximumPayloadBytes)
                throw new ArgumentOutOfRangeException(nameof(payloadLength));
            if (chunkSize <= 0 || chunkSize > MaximumChunkBytes)
                throw new ArgumentOutOfRangeException(nameof(chunkSize));
            int expectedChunkCount = checked((payloadLength + chunkSize - 1) / chunkSize);
            if (chunkCount != expectedChunkCount || chunkCount > MaximumChunkCount)
                throw new ArgumentOutOfRangeException(nameof(chunkCount));
            if (!IsSha256(payloadSha256))
                throw new ArgumentException("Recovery payload checksum is invalid.", nameof(payloadSha256));

            SessionId = sessionId;
            StateEpoch = stateEpoch;
            SnapshotId = snapshotId;
            PlayerId = playerId;
            SeatIndex = seatIndex;
            SnapshotSequence = snapshotSequence;
            BarrierSequence = barrierSequence;
            PayloadLength = payloadLength;
            ChunkSize = chunkSize;
            ChunkCount = chunkCount;
            PayloadSha256 = payloadSha256.ToLowerInvariant();
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public RecoverySnapshotId SnapshotId { get; }
        public string PlayerId { get; }
        public int SeatIndex { get; }
        public ulong SnapshotSequence { get; }
        public ulong BarrierSequence { get; }
        public int PayloadLength { get; }
        public int ChunkSize { get; }
        public int ChunkCount { get; }
        public string PayloadSha256 { get; }

        private static bool IsSha256(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 64)
                return false;
            for (int i = 0; i < value.Length; i++)
            {
                char character = value[i];
                if (!((character >= '0' && character <= '9') ||
                      (character >= 'a' && character <= 'f') ||
                      (character >= 'A' && character <= 'F')))
                {
                    return false;
                }
            }
            return true;
        }
    }

    public sealed class RecoverySnapshotChunk
    {
        private readonly byte[] payload;

        public RecoverySnapshotChunk(RecoverySnapshotId snapshotId, int index, byte[] payload)
        {
            if (!snapshotId.IsValid)
                throw new ArgumentException("Snapshot id is required.", nameof(snapshotId));
            if (index < 0)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (payload == null || payload.Length == 0 ||
                payload.Length > RecoverySnapshotManifest.MaximumChunkBytes)
            {
                throw new ArgumentException("Snapshot chunk payload is invalid.", nameof(payload));
            }

            SnapshotId = snapshotId;
            Index = index;
            this.payload = Copy(payload);
        }

        public RecoverySnapshotId SnapshotId { get; }
        public int Index { get; }
        public int Length => payload.Length;
        public byte[] CopyPayload() => Copy(payload);

        internal bool HasSamePayload(byte[] other) => CryptographicOperations.FixedTimeEquals(payload, other);

        private static byte[] Copy(byte[] value)
        {
            var copy = new byte[value.Length];
            Buffer.BlockCopy(value, 0, copy, 0, value.Length);
            return copy;
        }
    }

    public sealed class RecoverySnapshotPackage
    {
        private RecoverySnapshotPackage(
            RecoverySnapshotManifest manifest,
            RecoverySnapshotChunk[] chunks)
        {
            Manifest = manifest;
            Chunks = Array.AsReadOnly(chunks);
        }

        public RecoverySnapshotManifest Manifest { get; }
        public IReadOnlyList<RecoverySnapshotChunk> Chunks { get; }

        public static RecoverySnapshotPackage Create(
            SessionId sessionId,
            uint stateEpoch,
            RecoverySnapshotId snapshotId,
            string playerId,
            int seatIndex,
            ulong snapshotSequence,
            ulong barrierSequence,
            byte[] payload,
            int chunkSize = 24 * 1024)
        {
            if (payload == null || payload.Length == 0 ||
                payload.Length > RecoverySnapshotManifest.MaximumPayloadBytes)
            {
                throw new ArgumentException("Recovery snapshot payload is invalid.", nameof(payload));
            }
            if (chunkSize <= 0 || chunkSize > RecoverySnapshotManifest.MaximumChunkBytes)
                throw new ArgumentOutOfRangeException(nameof(chunkSize));

            int chunkCount = checked((payload.Length + chunkSize - 1) / chunkSize);
            string checksum = ComputeSha256(payload);
            var manifest = new RecoverySnapshotManifest(
                sessionId,
                stateEpoch,
                snapshotId,
                playerId,
                seatIndex,
                snapshotSequence,
                barrierSequence,
                payload.Length,
                chunkSize,
                chunkCount,
                checksum);
            var chunks = new RecoverySnapshotChunk[chunkCount];
            for (int i = 0; i < chunks.Length; i++)
            {
                int offset = i * chunkSize;
                int count = Math.Min(chunkSize, payload.Length - offset);
                var chunkPayload = new byte[count];
                Buffer.BlockCopy(payload, offset, chunkPayload, 0, count);
                chunks[i] = new RecoverySnapshotChunk(snapshotId, i, chunkPayload);
            }
            return new RecoverySnapshotPackage(manifest, chunks);
        }

        internal static string ComputeSha256(byte[] payload)
        {
            using SHA256 sha256 = SHA256.Create();
            byte[] hash = sha256.ComputeHash(payload);
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    public enum RecoverySnapshotAssemblyError
    {
        None = 0,
        WrongSnapshot = 1,
        InvalidChunk = 2,
        ConflictingDuplicate = 3,
        Incomplete = 4,
        ChecksumMismatch = 5,
        Discarded = 6
    }

    public sealed class RecoverySnapshotAssembler
    {
        private readonly RecoverySnapshotManifest manifest;
        private readonly byte[][] chunks;
        private int acceptedChunkCount;
        private bool discarded;

        public RecoverySnapshotAssembler(RecoverySnapshotManifest manifest)
        {
            this.manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
            chunks = new byte[manifest.ChunkCount][];
        }

        public RecoverySnapshotManifest Manifest => manifest;
        public bool IsComplete => !discarded && acceptedChunkCount == chunks.Length;

        public bool TryAddChunk(
            RecoverySnapshotChunk chunk,
            out RecoverySnapshotAssemblyError error)
        {
            if (discarded)
            {
                error = RecoverySnapshotAssemblyError.Discarded;
                return false;
            }
            if (chunk == null || chunk.SnapshotId != manifest.SnapshotId)
            {
                error = RecoverySnapshotAssemblyError.WrongSnapshot;
                return false;
            }
            if (chunk.Index < 0 || chunk.Index >= chunks.Length ||
                chunk.Length != GetExpectedChunkLength(chunk.Index))
            {
                Discard();
                error = RecoverySnapshotAssemblyError.InvalidChunk;
                return false;
            }

            if (chunks[chunk.Index] != null)
            {
                if (chunk.HasSamePayload(chunks[chunk.Index]))
                {
                    error = RecoverySnapshotAssemblyError.None;
                    return true;
                }

                Discard();
                error = RecoverySnapshotAssemblyError.ConflictingDuplicate;
                return false;
            }

            chunks[chunk.Index] = chunk.CopyPayload();
            acceptedChunkCount++;
            error = RecoverySnapshotAssemblyError.None;
            return true;
        }

        public bool TryBuild(
            out byte[] payload,
            out RecoverySnapshotAssemblyError error)
        {
            payload = null;
            if (discarded)
            {
                error = RecoverySnapshotAssemblyError.Discarded;
                return false;
            }
            if (!IsComplete)
            {
                error = RecoverySnapshotAssemblyError.Incomplete;
                return false;
            }

            payload = new byte[manifest.PayloadLength];
            int offset = 0;
            for (int i = 0; i < chunks.Length; i++)
            {
                Buffer.BlockCopy(chunks[i], 0, payload, offset, chunks[i].Length);
                offset += chunks[i].Length;
            }
            if (!string.Equals(
                    RecoverySnapshotPackage.ComputeSha256(payload),
                    manifest.PayloadSha256,
                    StringComparison.Ordinal))
            {
                payload = null;
                Discard();
                error = RecoverySnapshotAssemblyError.ChecksumMismatch;
                return false;
            }

            error = RecoverySnapshotAssemblyError.None;
            return true;
        }

        public void Discard()
        {
            discarded = true;
            acceptedChunkCount = 0;
            for (int i = 0; i < chunks.Length; i++)
                chunks[i] = null;
        }

        private int GetExpectedChunkLength(int index)
        {
            if (index < chunks.Length - 1)
                return manifest.ChunkSize;
            return manifest.PayloadLength - (manifest.ChunkSize * index);
        }
    }
}
