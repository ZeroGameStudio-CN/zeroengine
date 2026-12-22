using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace ZeroEngine.Persistence.Core
{
    public enum SnapshotRevisionKind
    {
        Unknown = 0,
        MissingClean = 1,
        Present = 2
    }

    public readonly struct SnapshotRevision : IEquatable<SnapshotRevision>
    {
        public SnapshotRevision(string storeIdentity, SnapshotRevisionKind kind, string sha256 = null)
        {
            StoreIdentity = storeIdentity ?? string.Empty;
            Kind = kind;
            Sha256 = kind == SnapshotRevisionKind.Present ? (sha256 ?? string.Empty) : string.Empty;
        }

        public static SnapshotRevision Any => default;

        public static SnapshotRevision Missing(string storeIdentity) =>
            new SnapshotRevision(storeIdentity, SnapshotRevisionKind.MissingClean);

        public static SnapshotRevision ForPresent(string storeIdentity, string sha256) =>
            new SnapshotRevision(storeIdentity, SnapshotRevisionKind.Present, sha256);

        public string StoreIdentity { get; }
        public SnapshotRevisionKind Kind { get; }
        public string Sha256 { get; }
        public bool IsConditional => Kind != SnapshotRevisionKind.Unknown;

        public bool Matches(SnapshotRevision actual)
        {
            if (!IsConditional)
                return true;
            if (!string.IsNullOrEmpty(StoreIdentity) &&
                !StringComparer.OrdinalIgnoreCase.Equals(StoreIdentity, actual.StoreIdentity))
            {
                return false;
            }
            if (Kind != actual.Kind)
                return false;
            return Kind != SnapshotRevisionKind.Present || VerifiedFileIO.DigestEquals(Sha256, actual.Sha256);
        }

        public bool Equals(SnapshotRevision other) =>
            Kind == other.Kind &&
            StringComparer.OrdinalIgnoreCase.Equals(StoreIdentity, other.StoreIdentity) &&
            (Kind != SnapshotRevisionKind.Present || VerifiedFileIO.DigestEquals(Sha256, other.Sha256));

        public override bool Equals(object obj) => obj is SnapshotRevision other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(
                (int)Kind,
                StringComparer.OrdinalIgnoreCase.GetHashCode(StoreIdentity ?? string.Empty),
                (Sha256 ?? string.Empty).ToLowerInvariant());
    }

    public enum SnapshotReadStatus
    {
        Present = 0,
        MissingClean = 1,
        MissingWithPriorEvidence = 2,
        Corrupt = 3,
        Busy = 4,
        Unavailable = 5
    }

    public readonly struct SnapshotResult<T>
    {
        public SnapshotResult(
            SnapshotReadStatus status,
            SnapshotRevision revision,
            T value = default,
            bool usedVerifiedBackup = false,
            string diagnostic = null,
            Exception cause = null)
        {
            Status = status;
            Revision = revision;
            Value = value;
            UsedVerifiedBackup = usedVerifiedBackup;
            Diagnostic = diagnostic;
            Cause = cause;
        }

        public SnapshotReadStatus Status { get; }
        public SnapshotRevision Revision { get; }
        public T Value { get; }
        public bool UsedVerifiedBackup { get; }
        public string Diagnostic { get; }
        public Exception Cause { get; }
        public bool Succeeded => Status == SnapshotReadStatus.Present || Status == SnapshotReadStatus.MissingClean;
    }

    public enum SnapshotPublishStatus
    {
        Committed = 0,
        NoChange = 1,
        Conflict = 2,
        Busy = 3,
        ReadOnly = 4,
        Rejected = 5,
        Uncertain = 6,
        Failed = 7
    }

    public readonly struct SnapshotPublishResult
    {
        public SnapshotPublishResult(
            SnapshotPublishStatus status,
            SnapshotRevision revision,
            string diagnostic = null,
            Exception cause = null)
        {
            Status = status;
            Revision = revision;
            Diagnostic = diagnostic;
            Cause = cause;
        }

        public SnapshotPublishStatus Status { get; }
        public SnapshotRevision Revision { get; }
        public string Diagnostic { get; }
        public Exception Cause { get; }
        public bool Succeeded => Status == SnapshotPublishStatus.Committed || Status == SnapshotPublishStatus.NoChange;
    }

    public interface ISnapshotDocumentCodec<TView, TEdit>
    {
        bool TryParseView(string filePath, out TView view, out string diagnostic, out Exception cause);
        bool TryBeginEdit(string baseFilePathOrNull, bool baseExists, out TEdit editSession, out string diagnostic, out Exception cause);
        bool TryWriteCandidate(TEdit editSession, string candidatePath, out bool hasChanges, out string diagnostic, out Exception cause);
        bool ValidateCandidate(string candidatePath, string baseFilePathOrNull, bool baseExists, out string diagnostic);
        bool ValidateFinal(string primaryPath, out string diagnostic);
    }

    public sealed class SnapshotBatchStoreOptions
    {
        public string BackupPath { get; set; }
        public string WriterLockPath { get; set; }
        public bool TrackPublishedHistoryInLockFile { get; set; } = true;
        public bool AllowReadOnlyBackupFallback { get; set; }
        public bool EnforceBackupCas { get; set; }
        public Func<bool> IsReadOnly { get; set; }
        public int LockAcquireTimeoutMs { get; set; } = 0;
    }

    /// <summary>
    /// File-level single-snapshot read and atomic batch commit store.
    /// Consumers inject their own document codec, validation, ledger monotonicity, and key policy.
    /// </summary>
    public sealed class SnapshotBatchStore<TView, TEdit>
    {
        private static readonly ConcurrentDictionary<string, object> ProcessLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private static readonly ThreadLocal<bool> InWriteSection = new ThreadLocal<bool>();

        private readonly ISnapshotDocumentCodec<TView, TEdit> _codec;
        private readonly SnapshotBatchStoreOptions _options;
        private readonly object _processSync;

        public SnapshotBatchStore(
            string primaryPath,
            ISnapshotDocumentCodec<TView, TEdit> codec,
            SnapshotBatchStoreOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(primaryPath))
                throw new ArgumentException("Primary path is required.", nameof(primaryPath));

            PrimaryPath = Path.GetFullPath(primaryPath);
            _codec = codec ?? throw new ArgumentNullException(nameof(codec));
            _options = options ?? new SnapshotBatchStoreOptions();
            BackupPath = string.IsNullOrWhiteSpace(_options.BackupPath)
                ? PrimaryPath + ".bak"
                : Path.GetFullPath(_options.BackupPath);
            WriterLockPath = string.IsNullOrWhiteSpace(_options.WriterLockPath)
                ? PrimaryPath + ".writer.lock"
                : Path.GetFullPath(_options.WriterLockPath);
            _processSync = ProcessLocks.GetOrAdd(PrimaryPath, _ => new object());
        }

        public string PrimaryPath { get; }
        public string BackupPath { get; }
        public string WriterLockPath { get; }

        public SnapshotResult<T> Read<T>(Func<TView, T> project)
        {
            if (project == null)
                throw new ArgumentNullException(nameof(project));

            lock (_processSync)
            {
                if (HandleBoundFileOps.IsDirectoryOrReparsePoint(PrimaryPath, out Exception probeErr))
                {
                    return new SnapshotResult<T>(
                        SnapshotReadStatus.Unavailable,
                        SnapshotRevision.Any,
                        diagnostic: $"Primary path is a directory or reparse point: '{PrimaryPath}'.",
                        cause: probeErr);
                }

                string primaryAccess = VerifiedFileIO.ToFileAccessPath(PrimaryPath);
                bool primaryExists = File.Exists(primaryAccess);
                if (!primaryExists)
                {
                    bool priorHistory = HasPriorPublishedHistoryOnDisk();
                    if (priorHistory)
                    {
                        if (_options.AllowReadOnlyBackupFallback &&
                            TryReadFromVerifiedBackup(project, out T backupVal))
                        {
                            return new SnapshotResult<T>(
                                SnapshotReadStatus.MissingWithPriorEvidence,
                                SnapshotRevision.Any,
                                value: backupVal,
                                usedVerifiedBackup: true,
                                diagnostic: "Primary file is missing while published history exists; read-only backup projected.");
                        }
                        return new SnapshotResult<T>(
                            SnapshotReadStatus.MissingWithPriorEvidence,
                            SnapshotRevision.Any,
                            diagnostic: "Primary file is missing while published history exists.");
                    }

                    return new SnapshotResult<T>(
                        SnapshotReadStatus.MissingClean,
                        SnapshotRevision.Missing(PrimaryPath));
                }

                string sha;
                try
                {
                    sha = ComputeFileSha256(PrimaryPath);
                }
                catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
                {
                    return new SnapshotResult<T>(
                        SnapshotReadStatus.Busy,
                        SnapshotRevision.Any,
                        diagnostic: ex.Message,
                        cause: ex);
                }
                catch (Exception ex)
                {
                    return new SnapshotResult<T>(
                        SnapshotReadStatus.Unavailable,
                        SnapshotRevision.Any,
                        diagnostic: ex.Message,
                        cause: ex);
                }

                if (!_codec.TryParseView(PrimaryPath, out TView view, out string parseErr, out Exception parseCause))
                {
                    if (parseCause != null && VerifiedFileIO.IsTransientStorageIoException(parseCause))
                    {
                        return new SnapshotResult<T>(
                            SnapshotReadStatus.Busy,
                            SnapshotRevision.Any,
                            diagnostic: parseErr ?? parseCause.Message,
                            cause: parseCause);
                    }

                    if (_options.AllowReadOnlyBackupFallback &&
                        TryReadFromVerifiedBackup(project, out T backupVal))
                    {
                        return new SnapshotResult<T>(
                            SnapshotReadStatus.Corrupt,
                            SnapshotRevision.Any,
                            value: backupVal,
                            usedVerifiedBackup: true,
                            diagnostic: parseErr ?? "Primary file is corrupt; read-only backup projected.",
                            cause: parseCause);
                    }

                    return new SnapshotResult<T>(
                        SnapshotReadStatus.Corrupt,
                        SnapshotRevision.Any,
                        diagnostic: parseErr ?? "Primary file failed document validation.",
                        cause: parseCause);
                }

                try
                {
                    T projected = project(view);
                    return new SnapshotResult<T>(
                        SnapshotReadStatus.Present,
                        SnapshotRevision.ForPresent(PrimaryPath, sha),
                        value: projected);
                }
                catch (Exception ex)
                {
                    return new SnapshotResult<T>(
                        SnapshotReadStatus.Unavailable,
                        SnapshotRevision.ForPresent(PrimaryPath, sha),
                        diagnostic: ex.Message,
                        cause: ex);
                }
            }
        }

        public SnapshotPublishResult Commit(SnapshotRevision expected, Action<TEdit> edit)
        {
            if (edit == null)
                throw new ArgumentNullException(nameof(edit));

            if (InWriteSection.Value)
            {
                return new SnapshotPublishResult(
                    SnapshotPublishStatus.Rejected,
                    SnapshotRevision.Any,
                    diagnostic: $"Recursive write rejected for '{PrimaryPath}'.");
            }

            if (_options.IsReadOnly != null && _options.IsReadOnly())
            {
                return new SnapshotPublishResult(
                    SnapshotPublishStatus.ReadOnly,
                    SnapshotRevision.Any,
                    diagnostic: $"Store '{PrimaryPath}' is read-only.");
            }

            lock (_processSync)
            {
                if (InWriteSection.Value)
                {
                    return new SnapshotPublishResult(
                        SnapshotPublishStatus.Rejected,
                        SnapshotRevision.Any,
                        diagnostic: $"Recursive write rejected for '{PrimaryPath}'.");
                }

                InWriteSection.Value = true;
                FileStream crossProcessLock = null;
                string tempPath = null;
                bool publishAttempted = false;
                string candidateSha = null;
                try
                {
                    if (_options.IsReadOnly != null && _options.IsReadOnly())
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.ReadOnly,
                            SnapshotRevision.Any,
                            diagnostic: $"Store '{PrimaryPath}' is read-only.");
                    }

                    string dir = Path.GetDirectoryName(PrimaryPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(dir));

                    crossProcessLock = AcquireCrossProcessLock(out bool busyLock, out Exception lockCause);
                    if (crossProcessLock == null)
                    {
                        return new SnapshotPublishResult(
                            busyLock ? SnapshotPublishStatus.Busy : SnapshotPublishStatus.Failed,
                            SnapshotRevision.Any,
                            diagnostic: lockCause?.Message ?? "Failed to acquire writer lock.",
                            cause: lockCause);
                    }

                    if (HandleBoundFileOps.IsDirectoryOrReparsePoint(PrimaryPath, out Exception primaryProbeErr))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Failed,
                            SnapshotRevision.Any,
                            diagnostic: $"Primary path is a directory or reparse point: '{PrimaryPath}'.",
                            cause: primaryProbeErr);
                    }
                    if (!string.IsNullOrEmpty(BackupPath) &&
                        HandleBoundFileOps.IsDirectoryOrReparsePoint(BackupPath, out Exception backupProbeErr))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Failed,
                            SnapshotRevision.Any,
                            diagnostic: $"Backup path is a directory or reparse point: '{BackupPath}'.",
                            cause: backupProbeErr);
                    }

                    bool lockHadHistory = _options.TrackPublishedHistoryInLockFile && crossProcessLock.Length > 0;
                    string primaryAccess = VerifiedFileIO.ToFileAccessPath(PrimaryPath);
                    bool primaryExists = File.Exists(primaryAccess);
                    if (!primaryExists && lockHadHistory)
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.ReadOnly,
                            SnapshotRevision.Any,
                            diagnostic: "Primary file is missing while published writer history exists; refusing overwrite.");
                    }

                    SnapshotRevision actualRevision;
                    if (!primaryExists)
                    {
                        actualRevision = SnapshotRevision.Missing(PrimaryPath);
                    }
                    else
                    {
                        string currentSha = ComputeFileSha256(PrimaryPath);
                        if (!_codec.TryParseView(PrimaryPath, out _, out string parseDiag, out Exception parseCause))
                        {
                            return new SnapshotPublishResult(
                                parseCause != null && VerifiedFileIO.IsTransientStorageIoException(parseCause)
                                    ? SnapshotPublishStatus.Busy
                                    : SnapshotPublishStatus.ReadOnly,
                                SnapshotRevision.Any,
                                diagnostic: parseDiag ?? "Primary file is corrupt; refusing overwrite.",
                                cause: parseCause);
                        }
                        actualRevision = SnapshotRevision.ForPresent(PrimaryPath, currentSha);
                        if (_options.TrackPublishedHistoryInLockFile && !lockHadHistory)
                            EnsurePublishedHistoryMarker(crossProcessLock);
                    }

                    if (expected.IsConditional && !expected.Matches(actualRevision))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Conflict,
                            actualRevision,
                            diagnostic: "Expected snapshot revision does not match current store revision.");
                    }

                    if (!_codec.TryBeginEdit(
                            primaryExists ? PrimaryPath : null,
                            primaryExists,
                            out TEdit editSession,
                            out string editDiag,
                            out Exception editCause))
                    {
                        return new SnapshotPublishResult(
                            editCause != null && VerifiedFileIO.IsTransientStorageIoException(editCause)
                                ? SnapshotPublishStatus.Busy
                                : SnapshotPublishStatus.Failed,
                            actualRevision,
                            diagnostic: editDiag ?? "Failed to initialize edit session.",
                            cause: editCause);
                    }

                    try
                    {
                        edit(editSession);
                    }
                    catch (Exception ex)
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Rejected,
                            actualRevision,
                            diagnostic: ex.Message,
                            cause: ex);
                    }

                    tempPath = PrimaryPath + ".batch." + Guid.NewGuid().ToString("N") + ".tmp";
                    if (!_codec.TryWriteCandidate(
                            editSession,
                            tempPath,
                            out bool hasChanges,
                            out string writeDiag,
                            out Exception writeCause))
                    {
                        return new SnapshotPublishResult(
                            writeCause != null && VerifiedFileIO.IsTransientStorageIoException(writeCause)
                                ? SnapshotPublishStatus.Busy
                                : SnapshotPublishStatus.Failed,
                            actualRevision,
                            diagnostic: writeDiag ?? "Failed to write batch candidate.",
                            cause: writeCause);
                    }

                    if (!hasChanges)
                        return new SnapshotPublishResult(SnapshotPublishStatus.NoChange, actualRevision);

                    if (!File.Exists(VerifiedFileIO.ToFileAccessPath(tempPath)))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Failed,
                            actualRevision,
                            diagnostic: "Codec reported changes without producing a candidate file.");
                    }

                    candidateSha = ComputeFileSha256(tempPath);
                    VerifiedFileMutationStatus persistStatus = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                        tempPath,
                        candidateSha,
                        out Exception persistTransient);
                    if (persistStatus != VerifiedFileMutationStatus.Succeeded)
                    {
                        return new SnapshotPublishResult(
                            persistStatus == VerifiedFileMutationStatus.TransientUnavailable
                                ? SnapshotPublishStatus.Busy
                                : SnapshotPublishStatus.Failed,
                            actualRevision,
                            diagnostic: persistTransient?.Message ?? "Candidate durability barrier failed.",
                            cause: persistTransient);
                    }
                    if (!_codec.ValidateCandidate(
                            tempPath,
                            primaryExists ? PrimaryPath : null,
                            primaryExists,
                            out string candDiag))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Rejected,
                            actualRevision,
                            diagnostic: candDiag ?? "Candidate validation failed.");
                    }

                    if (primaryExists)
                    {
                        string preReplaceSha = ComputeFileSha256(PrimaryPath);
                        if (!VerifiedFileIO.DigestEquals(preReplaceSha, actualRevision.Sha256))
                        {
                            return new SnapshotPublishResult(
                                SnapshotPublishStatus.Conflict,
                                SnapshotRevision.ForPresent(PrimaryPath, preReplaceSha),
                                diagnostic: "Primary changed concurrently before atomic replacement.");
                        }
                    }
                    else if (File.Exists(primaryAccess))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Conflict,
                            SnapshotRevision.Any,
                            diagnostic: "Primary appeared concurrently before atomic creation.");
                    }

                    string expectedBackupSha = null;
                    bool allowReplaceBackup = true;
                    if (primaryExists && _options.EnforceBackupCas)
                    {
                        bool backupExists = File.Exists(VerifiedFileIO.ToFileAccessPath(BackupPath));
                        allowReplaceBackup = backupExists;
                        expectedBackupSha = backupExists ? ComputeFileSha256(BackupPath) : null;
                    }

                    publishAttempted = true;
                    if (!primaryExists)
                    {
                        AtomicCreateOutcome createOutcome = AtomicFileOps.TryCreateOnly(
                            tempPath,
                            PrimaryPath,
                            persistDirectory: true);
                        if (createOutcome.DestinationCreated)
                            tempPath = null;
                        if (!createOutcome.Succeeded)
                        {
                            return ClassifyPostPublishFailure(
                                createOutcome.DestinationCreated,
                                candidateSha,
                                createOutcome.Error,
                                createOutcome.Cause);
                        }
                    }
                    else
                    {
                        AtomicReplaceOutcome replaceOutcome = AtomicFileOps.ReplaceWithOptionalBackup(
                            tempPath,
                            PrimaryPath,
                            backup: BackupPath,
                            allowReplaceBackup: allowReplaceBackup,
                            expectedExistingBackupSha256: expectedBackupSha,
                            ignoreMetadataErrors: true,
                            persistDirectory: true);
                        if (replaceOutcome.DestinationReplaced)
                            tempPath = null;
                        if (!replaceOutcome.Succeeded)
                        {
                            return ClassifyPostPublishFailure(
                                replaceOutcome.DestinationReplaced,
                                candidateSha,
                                replaceOutcome.Error,
                                replaceOutcome.Cause);
                        }
                    }

                    if (_options.TrackPublishedHistoryInLockFile)
                        EnsurePublishedHistoryMarker(crossProcessLock);

                    if (!_codec.ValidateFinal(PrimaryPath, out string finalDiag))
                    {
                        return new SnapshotPublishResult(
                            SnapshotPublishStatus.Uncertain,
                            SnapshotRevision.ForPresent(PrimaryPath, candidateSha),
                            diagnostic: finalDiag ?? "Final validation failed after atomic replacement.");
                    }

                    return new SnapshotPublishResult(
                        SnapshotPublishStatus.Committed,
                        SnapshotRevision.ForPresent(PrimaryPath, candidateSha));
                }
                catch (Exception ex)
                {
                    if (publishAttempted)
                    {
                        return ClassifyPostPublishFailure(
                            destinationTouched: true,
                            candidateSha: candidateSha,
                            error: ex.Message,
                            cause: ex);
                    }

                    return new SnapshotPublishResult(
                        VerifiedFileIO.IsTransientStorageIoException(ex)
                            ? SnapshotPublishStatus.Busy
                            : SnapshotPublishStatus.Failed,
                        SnapshotRevision.Any,
                        diagnostic: ex.Message,
                        cause: ex);
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempPath))
                    {
                        try
                        {
                            string accessTemp = VerifiedFileIO.ToFileAccessPath(tempPath);
                            if (File.Exists(accessTemp))
                                File.Delete(accessTemp);
                        }
                        catch
                        {
                        }
                    }
                    crossProcessLock?.Dispose();
                    InWriteSection.Value = false;
                }
            }
        }

        private SnapshotPublishResult ClassifyPostPublishFailure(
            bool destinationTouched,
            string candidateSha,
            string error,
            Exception cause)
        {
            if (destinationTouched)
            {
                try
                {
                    if (File.Exists(VerifiedFileIO.ToFileAccessPath(PrimaryPath)))
                    {
                        string liveSha = ComputeFileSha256(PrimaryPath);
                        if (!string.IsNullOrEmpty(candidateSha) && VerifiedFileIO.DigestEquals(liveSha, candidateSha))
                        {
                            return new SnapshotPublishResult(
                                SnapshotPublishStatus.Uncertain,
                                SnapshotRevision.ForPresent(PrimaryPath, liveSha),
                                diagnostic: error ?? "Destination replaced but post-publish durability barrier failed.",
                                cause: cause);
                        }
                    }
                }
                catch
                {
                }

                return new SnapshotPublishResult(
                    SnapshotPublishStatus.Uncertain,
                    SnapshotRevision.Any,
                    diagnostic: error ?? "Publish outcome could not be confirmed after replacement attempt.",
                    cause: cause);
            }

            if (cause != null && VerifiedFileIO.IsTransientStorageIoException(cause))
            {
                return new SnapshotPublishResult(
                    SnapshotPublishStatus.Busy,
                    SnapshotRevision.Any,
                    diagnostic: error ?? cause.Message,
                    cause: cause);
            }

            return new SnapshotPublishResult(
                SnapshotPublishStatus.Failed,
                SnapshotRevision.Any,
                diagnostic: error ?? "Atomic publish failed before replacing destination.",
                cause: cause);
        }

        private bool HasPriorPublishedHistoryOnDisk()
        {
            if (!_options.TrackPublishedHistoryInLockFile)
                return false;

            string lockAccess = VerifiedFileIO.ToFileAccessPath(WriterLockPath);
            if (!File.Exists(lockAccess))
                return false;

            try
            {
                var info = new FileInfo(lockAccess);
                return info.Exists && info.Length > 0;
            }
            catch
            {
                return true;
            }
        }

        private bool TryReadFromVerifiedBackup<T>(Func<TView, T> project, out T value)
        {
            value = default;
            if (string.IsNullOrEmpty(BackupPath))
                return false;
            if (HandleBoundFileOps.IsDirectoryOrReparsePoint(BackupPath, out _))
                return false;
            if (!File.Exists(VerifiedFileIO.ToFileAccessPath(BackupPath)))
                return false;
            if (!_codec.TryParseView(BackupPath, out TView backupView, out _, out _))
                return false;

            try
            {
                value = project(backupView);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private FileStream AcquireCrossProcessLock(out bool busy, out Exception cause)
        {
            busy = false;
            cause = null;
            string accessPath = VerifiedFileIO.ToFileAccessPath(WriterLockPath);
            int deadline = _options.LockAcquireTimeoutMs > 0
                ? Environment.TickCount + _options.LockAcquireTimeoutMs
                : 0;

            while (true)
            {
                try
                {
                    return new FileStream(accessPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException ex)
                {
                    cause = ex;
                    busy = true;
                    if (_options.LockAcquireTimeoutMs <= 0 || Environment.TickCount - deadline >= 0)
                        return null;
                    Thread.Sleep(5);
                }
                catch (Exception ex)
                {
                    cause = ex;
                    return null;
                }
            }
        }

        private static void EnsurePublishedHistoryMarker(FileStream lockStream)
        {
            if (lockStream == null || lockStream.Length > 0)
                return;

            lockStream.Seek(0, SeekOrigin.Begin);
            lockStream.WriteByte(1);
            lockStream.Flush(flushToDisk: true);
        }

        private static string ComputeFileSha256(string path)
        {
            using var stream = new FileStream(
                VerifiedFileIO.ToFileAccessPath(path),
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return VerifiedFileIO.ComputeSha256(stream);
        }
    }
}
