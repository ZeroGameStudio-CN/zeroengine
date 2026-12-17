using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Recovery
{
    public readonly struct SnapshotPumpPolicy
    {
        public SnapshotPumpPolicy(int maxBytesPerSecond = 32 * 1024, int maxConcurrentTransfers = 4)
        {
            if (maxBytesPerSecond < 1024)
                throw new ArgumentOutOfRangeException(nameof(maxBytesPerSecond));
            if (maxConcurrentTransfers < 1 || maxConcurrentTransfers > 32)
                throw new ArgumentOutOfRangeException(nameof(maxConcurrentTransfers));

            MaxBytesPerSecond = maxBytesPerSecond;
            MaxConcurrentTransfers = maxConcurrentTransfers;
        }

        public int MaxBytesPerSecond { get; }
        public int MaxConcurrentTransfers { get; }

        public static SnapshotPumpPolicy Default => new(32 * 1024, 4);
    }

    public readonly struct SnapshotPumpProgress
    {
        public SnapshotPumpProgress(int manifestsSent, int chunksSent, int completionsSent, int bytesSent)
        {
            ManifestsSent = manifestsSent;
            ChunksSent = chunksSent;
            CompletionsSent = completionsSent;
            BytesSent = bytesSent;
        }

        public int ManifestsSent { get; }
        public int ChunksSent { get; }
        public int CompletionsSent { get; }
        public int BytesSent { get; }
    }

    /// <summary>
    /// Byte-budgeted round-robin scheduler for <see cref="RecoverySnapshotPackage"/> transfers
    /// so reconnect snapshots never starve realtime gameplay bandwidth.
    /// </summary>
    public sealed class RateLimitedSnapshotPump
    {
        private sealed class TransferJob
        {
            public TransferJob(int connectionId, RecoverySnapshotPackage package)
            {
                ConnectionId = connectionId;
                Package = package;
            }

            public int ConnectionId { get; }
            public RecoverySnapshotPackage Package { get; }
            public bool ManifestSent { get; set; }
            public int NextChunkIndex { get; set; }
        }

        private readonly SnapshotPumpPolicy _policy;
        private readonly List<TransferJob> _activeJobs = new();
        private double _byteBudget;
        private int _roundRobinCursor;

        public RateLimitedSnapshotPump(SnapshotPumpPolicy policy)
        {
            _policy = policy.MaxBytesPerSecond >= 1024 ? policy : SnapshotPumpPolicy.Default;
        }

        public SnapshotPumpPolicy Policy => _policy;
        public int ActiveTransferCount => _activeJobs.Count;

        public bool TryEnqueue(int connectionId, RecoverySnapshotPackage package)
        {
            if (connectionId < 0 || package == null || package.Manifest == null ||
                package.Chunks == null || package.Chunks.Count == 0)
            {
                return false;
            }

            // Replace any superseded in-flight transfer for the same connection.
            CancelConnection(connectionId);
            if (_activeJobs.Count >= _policy.MaxConcurrentTransfers)
                return false;

            _activeJobs.Add(new TransferJob(connectionId, package));
            return true;
        }

        public bool CancelConnection(int connectionId)
        {
            for (int i = _activeJobs.Count - 1; i >= 0; i--)
            {
                if (_activeJobs[i].ConnectionId == connectionId)
                {
                    _activeJobs.RemoveAt(i);
                    if (_roundRobinCursor >= _activeJobs.Count)
                        _roundRobinCursor = 0;
                    return true;
                }
            }

            return false;
        }

        public void Clear()
        {
            _activeJobs.Clear();
            _roundRobinCursor = 0;
            _byteBudget = 0d;
        }

        public SnapshotPumpProgress Pump(
            double deltaSeconds,
            Action<int, RecoverySnapshotManifest> sendManifest,
            Action<int, RecoverySnapshotChunk> sendChunk,
            Action<int, RecoverySnapshotManifest> sendComplete)
        {
            if (sendManifest == null) throw new ArgumentNullException(nameof(sendManifest));
            if (sendChunk == null) throw new ArgumentNullException(nameof(sendChunk));
            if (sendComplete == null) throw new ArgumentNullException(nameof(sendComplete));

            if (deltaSeconds <= 0d || _activeJobs.Count == 0)
                return default;

            double maxBurst = Math.Max(_policy.MaxBytesPerSecond, RecoverySnapshotManifest.MaximumChunkBytes);
            _byteBudget = Math.Min(maxBurst, _byteBudget + deltaSeconds * _policy.MaxBytesPerSecond);

            int manifestsSent = 0;
            int chunksSent = 0;
            int completionsSent = 0;
            int bytesSent = 0;

            int idlePasses = 0;
            while (_activeJobs.Count > 0 && idlePasses < _activeJobs.Count)
            {
                if (_roundRobinCursor >= _activeJobs.Count)
                    _roundRobinCursor = 0;

                TransferJob job = _activeJobs[_roundRobinCursor];
                if (!job.ManifestSent)
                {
                    job.ManifestSent = true;
                    sendManifest(job.ConnectionId, job.Package.Manifest);
                    manifestsSent++;
                    idlePasses = 0;
                }

                if (job.NextChunkIndex < job.Package.Chunks.Count)
                {
                    RecoverySnapshotChunk chunk = job.Package.Chunks[job.NextChunkIndex];
                    int chunkBytes = chunk.Length;
                    if (_byteBudget < chunkBytes)
                    {
                        idlePasses++;
                        _roundRobinCursor = (_roundRobinCursor + 1) % _activeJobs.Count;
                        continue;
                    }

                    _byteBudget -= chunkBytes;
                    job.NextChunkIndex++;
                    sendChunk(job.ConnectionId, chunk);
                    chunksSent++;
                    bytesSent += chunkBytes;
                    idlePasses = 0;
                }

                if (job.NextChunkIndex >= job.Package.Chunks.Count)
                {
                    sendComplete(job.ConnectionId, job.Package.Manifest);
                    completionsSent++;
                    _activeJobs.RemoveAt(_roundRobinCursor);
                    if (_activeJobs.Count > 0)
                        _roundRobinCursor %= _activeJobs.Count;
                    idlePasses = 0;
                }
                else
                {
                    _roundRobinCursor = (_roundRobinCursor + 1) % _activeJobs.Count;
                }
            }

            return new SnapshotPumpProgress(manifestsSent, chunksSent, completionsSent, bytesSent);
        }
    }
}
