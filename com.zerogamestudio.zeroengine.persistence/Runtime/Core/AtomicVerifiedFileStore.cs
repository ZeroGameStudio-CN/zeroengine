using System;
using System.IO;

namespace ZeroEngine.Persistence.Core
{
    public enum VerifiedFileStatus
    {
        Missing,
        Valid,
        RecoveredBackup,
        Corrupt,
        UnsupportedSchema,
        IoFailure,
        Rejected
    }

    public enum VerifiedFileWriteDecision
    {
        Publish,
        KeepCurrent,
        Reject
    }

    /// <summary>Validates the envelope and schema while decoding a file. Returns Valid, Corrupt or UnsupportedSchema.</summary>
    public delegate VerifiedFileStatus VerifiedFileDecoder<TPayload>(
        Stream source, out TPayload payload, out string diagnostic);

    public readonly struct VerifiedFileResult<TPayload>
    {
        internal VerifiedFileResult(VerifiedFileStatus status, string path, TPayload payload = default,
            string sha256 = null, Exception cause = null, string diagnostic = null)
        {
            Status = status;
            Path = path;
            Payload = payload;
            Sha256 = sha256;
            Cause = cause;
            Diagnostic = diagnostic;
        }

        public VerifiedFileStatus Status { get; }
        public string Path { get; }
        public TPayload Payload { get; }
        /// <summary>SHA-256 of the entire verified file, including its envelope.</summary>
        public string Sha256 { get; }
        public Exception Cause { get; }
        public string Diagnostic { get; }
        public bool Succeeded => Status == VerifiedFileStatus.Valid || Status == VerifiedFileStatus.RecoveredBackup;
    }

    /// <summary>
    /// Publishes one verified file and retains one previous valid generation.
    /// The consumer owns its serialization, validation and revision policy.
    /// </summary>
    public sealed class AtomicVerifiedFileStore<TPayload>
    {
        private readonly string _writerLockPath;
        private readonly Func<TPayload, byte[]> _encode;
        private readonly VerifiedFileDecoder<TPayload> _decode;

        public AtomicVerifiedFileStore(string pathStem, Func<TPayload, byte[]> encode,
            VerifiedFileDecoder<TPayload> decode)
        {
            if (string.IsNullOrWhiteSpace(pathStem))
                throw new ArgumentException("A path stem is required.", nameof(pathStem));

            string stem = Path.GetFullPath(pathStem);
            CurrentPath = stem + ".current";
            PreviousPath = stem + ".previous";
            PendingPath = stem + ".pending";
            _writerLockPath = stem + ".writer.lock";
            _encode = encode ?? throw new ArgumentNullException(nameof(encode));
            _decode = decode ?? throw new ArgumentNullException(nameof(decode));
        }

        public string CurrentPath { get; }
        public string PreviousPath { get; }
        public string PendingPath { get; }

        public VerifiedFileResult<TPayload> Read() => ReadBaseline(ReadFile(CurrentPath));

        /// <summary>
        /// Runs the optional policy against the current readable generation and the verified candidate
        /// under the writer lock. Return KeepCurrent when the valid primary already satisfies the consumer's write policy.
        /// </summary>
        public VerifiedFileResult<TPayload> Write(TPayload payload,
            Func<VerifiedFileResult<TPayload>, VerifiedFileResult<TPayload>, VerifiedFileWriteDecision> chooseWrite = null)
        {
            try
            {
                Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(Path.GetDirectoryName(CurrentPath)));
                // Retain the lock file. Deleting it on close can give two writers different lock handles.
                using var writer = new FileStream(VerifiedFileIO.ToFileAccessPath(_writerLockPath), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);

                VerifiedFileResult<TPayload> current = ReadFile(CurrentPath);
                VerifiedFileResult<TPayload> baseline = ReadBaseline(current);
                if (baseline.Status == VerifiedFileStatus.UnsupportedSchema || baseline.Status == VerifiedFileStatus.IoFailure)
                    return baseline;

                byte[] bytes = _encode(payload);
                if (bytes == null)
                    return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Rejected, PendingPath);

                using var expected = new MemoryStream(bytes, writable: false);
                string expectedSha256 = VerifiedFileIO.ComputeSha256(expected);
                try
                {
                    VerifiedFileIO.WriteDurable(PendingPath, bytes, FileMode.Create);
                    VerifiedFileResult<TPayload> pending = ReadFile(PendingPath);
                    if (pending.Status != VerifiedFileStatus.Valid)
                        return pending;
                    if (!VerifiedFileIO.DigestEquals(pending.Sha256, expectedSha256))
                        return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Corrupt, PendingPath);

                    switch (chooseWrite?.Invoke(baseline, pending) ?? VerifiedFileWriteDecision.Publish)
                    {
                        case VerifiedFileWriteDecision.Publish:
                            if (current.Status == VerifiedFileStatus.Missing)
                                File.Move(
                                    VerifiedFileIO.ToFileAccessPath(PendingPath),
                                    VerifiedFileIO.ToFileAccessPath(CurrentPath));
                            else
                                File.Replace(
                                    VerifiedFileIO.ToFileAccessPath(PendingPath),
                                    VerifiedFileIO.ToFileAccessPath(CurrentPath),
                                    current.Succeeded ? VerifiedFileIO.ToFileAccessPath(PreviousPath) : null,
                                    ignoreMetadataErrors: true);
                            return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Valid, CurrentPath,
                                pending.Payload, pending.Sha256);
                        case VerifiedFileWriteDecision.KeepCurrent when current.Succeeded:
                            return current;
                        default:
                            return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Rejected, CurrentPath);
                    }
                }
                finally
                {
                    RemovePending();
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                return new VerifiedFileResult<TPayload>(VerifiedFileStatus.IoFailure, CurrentPath, cause: exception);
            }
        }

        private VerifiedFileResult<TPayload> ReadBaseline(VerifiedFileResult<TPayload> current)
        {
            if (current.Status != VerifiedFileStatus.Missing && current.Status != VerifiedFileStatus.Corrupt)
                return current;

            VerifiedFileResult<TPayload> previous = ReadFile(PreviousPath);
            if (previous.Status == VerifiedFileStatus.Valid)
                return new VerifiedFileResult<TPayload>(VerifiedFileStatus.RecoveredBackup, previous.Path,
                    previous.Payload, previous.Sha256, diagnostic: current.Diagnostic);
            if (previous.Status == VerifiedFileStatus.UnsupportedSchema || previous.Status == VerifiedFileStatus.IoFailure)
                return previous;
            return current.Status == VerifiedFileStatus.Missing ? previous : current;
        }

        private VerifiedFileResult<TPayload> ReadFile(string path)
        {
            try
            {
                using var stream = new FileStream(VerifiedFileIO.ToFileAccessPath(path), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                string hash = VerifiedFileIO.ComputeSha256(stream);
                stream.Position = 0;
                switch (_decode(stream, out TPayload payload, out string diagnostic))
                {
                    case VerifiedFileStatus.Valid:
                        return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Valid, path, payload, hash,
                            diagnostic: diagnostic);
                    case VerifiedFileStatus.UnsupportedSchema:
                        return new VerifiedFileResult<TPayload>(VerifiedFileStatus.UnsupportedSchema, path,
                            payload, diagnostic: diagnostic);
                    default:
                        return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Corrupt, path, diagnostic: diagnostic);
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException || exception is DirectoryNotFoundException)
            {
                return new VerifiedFileResult<TPayload>(VerifiedFileStatus.Missing, path);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                return new VerifiedFileResult<TPayload>(VerifiedFileStatus.IoFailure, path, cause: exception);
            }
        }

        private void RemovePending()
        {
            try
            {
                File.Delete(VerifiedFileIO.ToFileAccessPath(PendingPath));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // Readers ignore pending writes. A later writer may replace this abandoned candidate.
            }
        }
    }
}
