using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    public sealed class FileSlotTransactionStorage : IExtendedSlotTransactionStorage, ISlotRollbackLeaseProvider, ISlotVerifiedSourcePublisher
    {
        public const string MissingDigest = SlotTransactionPaths.MissingDigest;

        private readonly bool _forcePosixPolicyForTests;

        public FileSlotTransactionStorage(
            bool? supportsAtomicReplaceOverride = null,
            bool? transactionWriterEnabledOverride = null)
            : this(supportsAtomicReplaceOverride, transactionWriterEnabledOverride, forcePosixPolicyForTests: false)
        {
        }

        public FileSlotTransactionStorage(
            bool? supportsAtomicReplaceOverride,
            bool? transactionWriterEnabledOverride,
            bool forcePosixPolicyForTests)
        {
            _forcePosixPolicyForTests = forcePosixPolicyForTests;
            AtomicFileCapabilities coreCaps = AtomicFileOps.GetCapabilities(supportsAtomicReplaceOverride);
            bool supportsAtomicReplace = coreCaps.SupportsAtomicDirectoryEntryPublish;
            bool enabled = supportsAtomicReplace && (transactionWriterEnabledOverride ?? true);
            Capabilities = new SlotStorageCapabilities
            {
                SupportsAtomicReplace = supportsAtomicReplace,
                SupportsFileDurabilityBarrier = true,
                SupportsDirectoryDurabilityBarrier = coreCaps.SupportsDirectoryDurabilityBarrier,
                SupportsSingleHandleVerifyAndPersist = coreCaps.SupportsSingleHandleVerifyAndPersist,
                SupportsExclusiveHandleBoundDeleteAndRename =
                    coreCaps.SupportsExclusiveHandleBoundDeleteAndRename && !forcePosixPolicyForTests,
                TransactionWriterEnabled = enabled,
                DisabledReason = enabled
                    ? string.Empty
                    : "Transactional slot publishing is unavailable for this storage configuration."
            };
        }

        public SlotStorageCapabilities Capabilities { get; }

        public void CreateCandidateFromLive(string livePath, string candidatePath)
        {
            if (string.IsNullOrEmpty(candidatePath))
                throw new ArgumentException("Candidate path is required.", nameof(candidatePath));

            EnsureParent(candidatePath);
            string accessCandidate = SlotTransactionPaths.ToFileAccessPath(candidatePath);
            if (File.Exists(accessCandidate))
                throw new IOException($"Unexpected existing candidate artifact at '{candidatePath}'; preserving for arbitration.");
            if (!string.IsNullOrEmpty(livePath))
            {
                string accessLive = SlotTransactionPaths.ToFileAccessPath(livePath);
                if (File.Exists(accessLive))
                    File.Copy(accessLive, accessCandidate, overwrite: false);
            }
        }

        public SlotStorageOperationResult PersistFile(string path)
        {
            try
            {
                VerifiedFileIO.ExecuteWindowsTransientRetry(() =>
                {
                    using var stream = new FileStream(SlotTransactionPaths.ToFileAccessPath(path),
                        FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.WriteThrough);
                    stream.Flush(flushToDisk: true);
                });

                return new SlotStorageOperationResult(SlotStorageOperationStatus.Supported);
            }
            catch (Exception exception)
            {
                return new SlotStorageOperationResult(
                    SlotStorageOperationStatus.Failed,
                    exception.Message,
                    exception);
            }
        }

        public SlotStorageOperationResult PersistDirectoryIfSupported(string directoryPath)
        {
            DirectoryBarrierStatus status = AtomicFileOps.PersistDirectoryIfSupported(
                directoryPath,
                out string error,
                out Exception cause);
            switch (status)
            {
                case DirectoryBarrierStatus.Supported:
                    return new SlotStorageOperationResult(SlotStorageOperationStatus.Supported);
                case DirectoryBarrierStatus.Unsupported:
                    return new SlotStorageOperationResult(SlotStorageOperationStatus.Unsupported, error);
                default:
                    return new SlotStorageOperationResult(SlotStorageOperationStatus.Failed, error, cause);
            }
        }

        public IDisposable AcquireVerifiedRollback(string path, string sha256)
        {
            var status = HandleBoundFileOps.TryAcquireVerifiedDurableHandle(path, sha256,
                out var held, out var error);
            if (status == VerifiedFileMutationStatus.Succeeded) return held;
            held?.Dispose();
            throw error ?? new InvalidDataException("Published rollback does not match the previous slot.");
        }

        public string CreateVerifiedRollback(string livePath, string rollbackPath) =>
            CreateVerifiedRollback(livePath, rollbackPath, replaceExisting: true);

        public string CreateVerifiedRollback(string livePath, string rollbackPath, bool replaceExisting)
        {
            string liveDigest = ComputeSha256(livePath);
            if (SlotTransactionPaths.IsMissingDigest(liveDigest))
                return MissingDigest;

            EnsureParent(rollbackPath);
            string staging = rollbackPath + ".staging." + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(
                    SlotTransactionPaths.ToFileAccessPath(livePath),
                    SlotTransactionPaths.ToFileAccessPath(staging),
                    overwrite: false);
                SlotStorageOperationResult persisted = PersistFile(staging);
                if (!persisted.Success)
                    throw new IOException($"Rollback durability barrier failed: {persisted.Error}", persisted.Cause);

                string stagingDigest = ComputeSha256(staging);
                if (!SlotTransactionPaths.DigestEquals(liveDigest, stagingDigest))
                    throw new IOException("Rollback digest does not match the live slot.");

                if (replaceExisting && FileExists(rollbackPath))
                {
                    AtomicReplaceOutcome rbReplace = AtomicFileOps.TryReplaceExisting(
                        staging,
                        rollbackPath,
                        ignoreMetadataErrors: true,
                        persistDirectory: true,
                        forcePosixPolicyForTests: _forcePosixPolicyForTests);
                    if (rbReplace.DestinationReplaced)
                        staging = null;
                    if (!rbReplace.Succeeded)
                    {
                        if (rbReplace.Cause != null)
                            ExceptionDispatchInfo.Capture(rbReplace.Cause).Throw();
                        throw new IOException(rbReplace.Error ?? "Rollback replace failed.");
                    }
                }
                else
                {
                    AtomicCreateOutcome rbCreate = AtomicFileOps.TryCreateOnly(
                        staging,
                        rollbackPath,
                        persistDirectory: true,
                        forcePosixPolicyForTests: _forcePosixPolicyForTests);
                    if (rbCreate.DestinationCreated)
                        staging = null;
                    if (!rbCreate.Succeeded)
                    {
                        if (rbCreate.Cause != null)
                            ExceptionDispatchInfo.Capture(rbCreate.Cause).Throw();
                        throw new IOException(rbCreate.Error ?? "Rollback create failed.");
                    }
                }
                string publishedDigest = ComputeSha256(rollbackPath);
                if (!SlotTransactionPaths.DigestEquals(liveDigest, publishedDigest))
                    throw new IOException("Published rollback digest does not match the live slot.");

                return publishedDigest;
            }
            finally
            {
                if (!string.IsNullOrEmpty(staging))
                {
                    try { DeleteFile(staging); }
                    catch { }
                }
            }
        }

        public void ReplaceLiveWithBackup(string candidatePath, string livePath, string rollbackPath)
        {
            if (!Capabilities.SupportsAtomicReplace)
                throw new PlatformNotSupportedException(Capabilities.DisabledReason);

            EnsureParent(livePath);
            string accessLive = SlotTransactionPaths.ToFileAccessPath(livePath);
            if (File.Exists(accessLive))
            {
                if (string.IsNullOrEmpty(rollbackPath))
                {
                    PublishCandidate(candidatePath, livePath, null, SlotPublishMode.ReplaceExisting);
                }
                else
                {
                    PublishCandidate(candidatePath, livePath, rollbackPath, SlotPublishMode.ReplaceWithBoundedBackup);
                }
            }
            else
            {
                PublishCandidate(candidatePath, livePath, null, SlotPublishMode.CreateOnly);
            }
        }

        public void PublishCandidate(
            string candidatePath,
            string livePath,
            string rollbackPath,
            SlotPublishMode mode,
            string expectedExistingRollbackSha256 = null,
            string expectedLiveSha256 = null) =>
            PublishCandidate(candidatePath, livePath, rollbackPath, mode, expectedExistingRollbackSha256, expectedLiveSha256, expectedCandidateSha256: null);

        public void PublishCandidate(
            string candidatePath,
            string livePath,
            string rollbackPath,
            SlotPublishMode mode,
            string expectedExistingRollbackSha256,
            string expectedLiveSha256,
            string expectedCandidateSha256)
        {
            if (!Capabilities.SupportsAtomicReplace)
                throw new PlatformNotSupportedException(Capabilities.DisabledReason);

            EnsureParent(livePath);
            string effectiveExpectedLiveSha = !string.IsNullOrEmpty(expectedLiveSha256) &&
                                              !SlotTransactionPaths.IsMissingDigest(expectedLiveSha256)
                ? expectedLiveSha256
                : null;
            switch (mode)
            {
                case SlotPublishMode.CreateOnly:
                    try
                    {
                        AtomicFileOps.CreateOnly(
                            candidatePath,
                            livePath,
                            persistDirectory: true,
                            forcePosixPolicyForTests: _forcePosixPolicyForTests,
                            expectedSourceSha256: expectedCandidateSha256);
                    }
                    catch (InvalidDataException srcEx) when (AtomicFileOps.IsSourceMismatch(srcEx))
                    {
                        throw new SlotForeignArtifactException(srcEx.Message, srcEx);
                    }
                    return;

                case SlotPublishMode.ReplaceExisting:
                    AtomicReplaceOutcome replaceOutcome = AtomicFileOps.TryReplaceExisting(
                        candidatePath,
                        livePath,
                        ignoreMetadataErrors: true,
                        persistDirectory: true,
                        forcePosixPolicyForTests: _forcePosixPolicyForTests,
                        expectedDestinationSha256: effectiveExpectedLiveSha,
                        allowPosixRenameFallback: false,
                        expectedDestinationIdentity: null,
                        expectedSourceSha256: expectedCandidateSha256);
                    if (!replaceOutcome.Succeeded)
                    {
                        if (AtomicFileOps.IsSourceMismatch(replaceOutcome.Cause) || AtomicFileOps.IsExchangeConflict(replaceOutcome.Cause))
                            throw new SlotForeignArtifactException(replaceOutcome.Cause.Message, replaceOutcome.Cause);
                        if (replaceOutcome.Cause != null)
                            ExceptionDispatchInfo.Capture(replaceOutcome.Cause).Throw();
                        throw new IOException(replaceOutcome.Error ?? "Atomic candidate replace failed.");
                    }
                    return;

                case SlotPublishMode.ReplaceWithBoundedBackup:
                    if (string.IsNullOrEmpty(rollbackPath))
                        throw new ArgumentException("Rollback path is required for ReplaceWithBoundedBackup.", nameof(rollbackPath));
                    bool expectAbsentBackup = SlotTransactionPaths.IsMissingDigest(expectedExistingRollbackSha256);
                    AtomicReplaceOutcome outcome = AtomicFileOps.ReplaceWithOptionalBackup(
                        candidatePath,
                        livePath,
                        backup: rollbackPath,
                        allowReplaceBackup: !expectAbsentBackup,
                        expectedExistingBackupSha256: expectAbsentBackup ? null : expectedExistingRollbackSha256,
                        ignoreMetadataErrors: true,
                        persistDirectory: true,
                        forcePosixPolicyForTests: _forcePosixPolicyForTests,
                        expectedDestinationSha256: effectiveExpectedLiveSha,
                        allowPosixRenameFallback: false,
                        expectedSourceSha256: expectedCandidateSha256);
                    if (!outcome.Succeeded)
                    {
                        if (AtomicFileOps.IsSourceMismatch(outcome.Cause) || AtomicFileOps.IsExchangeConflict(outcome.Cause))
                            throw new SlotForeignArtifactException(outcome.Cause.Message, outcome.Cause);
                        if (outcome.Cause != null)
                            ExceptionDispatchInfo.Capture(outcome.Cause).Throw();
                        throw new IOException(outcome.Error ?? "Atomic candidate publish failed.");
                    }
                    return;

                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown SlotPublishMode.");
            }
        }

        public bool RestoreVerifiedRollback(string rollbackPath, string livePath, string expectedSha256) =>
            RestoreVerifiedRollback(
                rollbackPath,
                livePath,
                expectedSha256,
                expectedLiveSha256: ComputeSha256(livePath),
                allowMissingLive: true,
                persistFile: PersistFile);

        public bool RestoreVerifiedRollback(
            string rollbackPath,
            string livePath,
            string expectedRollbackSha256,
            string expectedLiveSha256,
            bool allowMissingLive = false) =>
            RestoreVerifiedRollback(
                rollbackPath,
                livePath,
                expectedRollbackSha256,
                expectedLiveSha256,
                allowMissingLive,
                PersistFile);

        internal bool RestoreVerifiedRollback(
            string rollbackPath,
            string livePath,
            string expectedSha256,
            Func<string, SlotStorageOperationResult> persistFile) =>
            RestoreVerifiedRollback(
                rollbackPath,
                livePath,
                expectedSha256,
                expectedLiveSha256: ComputeSha256(livePath),
                allowMissingLive: true,
                persistFile: persistFile);

        public bool RestoreVerifiedRollback(
            string rollbackPath,
            string livePath,
            string expectedRollbackSha256,
            string expectedLiveSha256,
            bool allowMissingLive,
            Func<string, SlotStorageOperationResult> persistFile) =>
            TryRestoreVerifiedRollbackDetailed(
                rollbackPath, livePath, expectedRollbackSha256, expectedLiveSha256, allowMissingLive, persistFile, out _) ==
            VerifiedFileMutationStatus.Succeeded;

        internal VerifiedFileMutationStatus TryRestoreVerifiedRollbackDetailed(
            string rollbackPath,
            string livePath,
            string expectedRollbackSha256,
            string expectedLiveSha256,
            bool allowMissingLive,
            Func<string, SlotStorageOperationResult> persistFile,
            out Exception transientCause)
        {
            transientCause = null;
            if (persistFile == null)
                throw new ArgumentNullException(nameof(persistFile));
            if (string.IsNullOrEmpty(rollbackPath) ||
                string.IsNullOrEmpty(livePath) ||
                string.IsNullOrEmpty(expectedRollbackSha256))
            {
                return VerifiedFileMutationStatus.Failed;
            }

            VerifiedFileMutationStatus rbStatus = TryVerifyAndPersistFile(rollbackPath, expectedRollbackSha256, out transientCause);
            if (rbStatus != VerifiedFileMutationStatus.Succeeded)
                return rbStatus;

            string currentLiveSha;
            try { currentLiveSha = ComputeSha256(livePath); }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch { return VerifiedFileMutationStatus.Failed; }

            if (!IsAllowedRestoreTargetLive(currentLiveSha, expectedLiveSha256, allowMissingLive))
                return VerifiedFileMutationStatus.Failed;

            string restoreCandidate = livePath + ".restore." + Guid.NewGuid().ToString("N");
            try
            {
                EnsureParent(livePath);
                File.Copy(
                    SlotTransactionPaths.ToFileAccessPath(rollbackPath),
                    SlotTransactionPaths.ToFileAccessPath(restoreCandidate),
                    overwrite: false);
                SlotStorageOperationResult persisted = persistFile(restoreCandidate);
                if (!persisted.Success)
                {
                    if (VerifiedFileIO.IsTransientStorageIoException(persisted.Cause))
                    {
                        transientCause = persisted.Cause;
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }
                VerifiedFileMutationStatus candStatus = TryVerifyAndPersistFile(restoreCandidate, expectedRollbackSha256, out transientCause);
                if (candStatus != VerifiedFileMutationStatus.Succeeded)
                    return candStatus;

                string liveBeforeSwapSha = ComputeSha256(livePath);
                if (!IsAllowedRestoreTargetLive(liveBeforeSwapSha, expectedLiveSha256, allowMissingLive))
                    return VerifiedFileMutationStatus.Failed;

                if (!SlotTransactionPaths.IsMissingDigest(liveBeforeSwapSha))
                {
                    string failedLive = livePath + ".failed." + Guid.NewGuid().ToString("N");
                    AtomicReplaceOutcome outcome = AtomicFileOps.ReplaceWithOptionalBackup(
                        restoreCandidate,
                        livePath,
                        backup: failedLive,
                        allowReplaceBackup: false,
                        expectedExistingBackupSha256: null,
                        ignoreMetadataErrors: true,
                        persistDirectory: true,
                        forcePosixPolicyForTests: _forcePosixPolicyForTests,
                        expectedDestinationSha256: liveBeforeSwapSha,
                        allowPosixRenameFallback: false,
                        expectedSourceSha256: expectedRollbackSha256);
                    if (outcome.DestinationReplaced)
                        restoreCandidate = null;
                    if (!outcome.Succeeded)
                    {
                        if (VerifiedFileIO.IsTransientStorageIoException(outcome.Cause))
                        {
                            transientCause = outcome.Cause;
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }
                }
                else
                {
                    AtomicCreateOutcome createOutcome = AtomicFileOps.TryCreateOnly(
                        restoreCandidate,
                        livePath,
                        persistDirectory: true,
                        forcePosixPolicyForTests: _forcePosixPolicyForTests,
                        expectedSourceSha256: expectedRollbackSha256);
                    if (createOutcome.DestinationCreated)
                        restoreCandidate = null;
                    if (!createOutcome.Succeeded)
                    {
                        if (VerifiedFileIO.IsTransientStorageIoException(createOutcome.Cause))
                        {
                            transientCause = createOutcome.Cause;
                            return VerifiedFileMutationStatus.TransientUnavailable;
                        }
                        return VerifiedFileMutationStatus.Failed;
                    }
                }

                restoreCandidate = null;
                persisted = persistFile(livePath);
                if (!persisted.Success)
                {
                    if (VerifiedFileIO.IsTransientStorageIoException(persisted.Cause))
                    {
                        transientCause = persisted.Cause;
                        return VerifiedFileMutationStatus.TransientUnavailable;
                    }
                    return VerifiedFileMutationStatus.Failed;
                }

                return SlotTransactionPaths.DigestEquals(ComputeSha256(livePath), expectedRollbackSha256)
                    ? VerifiedFileMutationStatus.Succeeded
                    : VerifiedFileMutationStatus.Failed;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                transientCause = ex;
                return VerifiedFileMutationStatus.TransientUnavailable;
            }
            catch
            {
                return VerifiedFileMutationStatus.Failed;
            }
            finally
            {
                if (!string.IsNullOrEmpty(restoreCandidate))
                {
                    try { DeleteFile(restoreCandidate); }
                    catch { }
                }
            }
        }

        private static bool IsAllowedRestoreTargetLive(
            string currentLiveSha,
            string expectedLiveSha256,
            bool allowMissingLive)
        {
            if (SlotTransactionPaths.IsMissingDigest(currentLiveSha))
                return allowMissingLive && (string.IsNullOrEmpty(expectedLiveSha256) ||
                                            SlotTransactionPaths.IsMissingDigest(expectedLiveSha256));
            return VerifiedFileIO.IsSha256Hex(expectedLiveSha256) &&
                   SlotTransactionPaths.DigestEquals(currentLiveSha, expectedLiveSha256);
        }

        public VerifiedFileMutationStatus TryVerifyAndPersistFile(
            string path,
            string expectedSha256,
            out Exception transientCause) =>
            HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(path, expectedSha256, out transientCause);

        public VerifiedFileMutationStatus TryDeleteVerifiedFile(
            string path,
            string expectedSha256,
            out Exception transientCause) =>
            HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(
                path,
                expectedSha256,
                Capabilities.SupportsExclusiveHandleBoundDeleteAndRename,
                out transientCause);

        internal VerifiedFileMutationStatus TryDeleteVerifiedFile(
            string path,
            string expectedSha256,
            OsFileIdentity? expectedIdentity,
            out Exception transientCause) =>
            HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(
                path,
                expectedSha256,
                Capabilities.SupportsExclusiveHandleBoundDeleteAndRename,
                out transientCause,
                expectedIdentity);

        public VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(
            string sourcePath,
            string expectedSha256,
            string retiredPath,
            out Exception transientCause) =>
            HandleBoundFileOps.TryRetireVerifiedCandidateBoundedPosix(
                sourcePath,
                expectedSha256,
                retiredPath,
                Capabilities.SupportsExclusiveHandleBoundDeleteAndRename,
                out transientCause);

        public string ComputeSha256(string path) =>
            VerifiedFileIO.ComputeSha256OfFile(path, MissingDigest);

        public Stream OpenReadback(string path) =>
            File.Open(SlotTransactionPaths.ToFileAccessPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);

        public string Quarantine(string path, string reason)
        {
            string sourceDigest = ComputeSha256(path);
            if (SlotTransactionPaths.IsMissingDigest(sourceDigest))
                return null;

            string safeReason = string.IsNullOrWhiteSpace(reason)
                ? "unknown"
                : SlotTransactionPaths.SanitizeToken(reason, nameof(reason));
            string quarantine = path + ".quarantine." + safeReason + "." +
                                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "." +
                                Guid.NewGuid().ToString("N").Substring(0, 8);
            File.Copy(
                SlotTransactionPaths.ToFileAccessPath(path),
                SlotTransactionPaths.ToFileAccessPath(quarantine),
                overwrite: false);
            SlotStorageOperationResult persisted = PersistFile(quarantine);
            if (!persisted.Success)
                throw new IOException($"Quarantine durability barrier failed: {persisted.Error}", persisted.Cause);
            if (!SlotTransactionPaths.DigestEquals(sourceDigest, ComputeSha256(quarantine)))
                throw new IOException("Quarantine digest verification failed.");

            SlotStorageOperationResult dirPersisted = PersistDirectoryIfSupported(Path.GetDirectoryName(quarantine));
            if (dirPersisted.Status == SlotStorageOperationStatus.Failed)
                throw new IOException($"Quarantine directory barrier failed: {dirPersisted.Error}", dirPersisted.Cause);

            return quarantine;
        }

        public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath)
        {
            if (string.IsNullOrEmpty(livePath))
                return Array.Empty<string>();

            string directory = Path.GetDirectoryName(livePath) ?? string.Empty;
            string accessDirectory = SlotTransactionPaths.ToFileAccessPath(directory);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(accessDirectory))
                return Array.Empty<string>();

            string fileName = Path.GetFileName(livePath);
            var txnFiles = Directory.GetFiles(
                accessDirectory,
                fileName + SlotTransactionPaths.TransactionArtifactInfix + "*",
                SearchOption.TopDirectoryOnly);
            var conflictFiles = Directory.GetFiles(
                accessDirectory,
                fileName + AtomicFileOps.ExchangeConflictInfix + "*",
                SearchOption.TopDirectoryOnly);
            return txnFiles
                .Concat(conflictFiles)
                .Select(VerifiedFileIO.StripExtendedPathPrefix)
                .Distinct(SlotTransactionPaths.PathComparer)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
        }

        public bool FileExists(string path) =>
            !string.IsNullOrEmpty(path) && File.Exists(SlotTransactionPaths.ToFileAccessPath(path));

        public void DeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;
            string accessPath = SlotTransactionPaths.ToFileAccessPath(path);
            if (File.Exists(accessPath))
            {
                VerifiedFileIO.ExecuteWindowsTransientRetry(
                    () => File.Delete(accessPath),
                    canSafelyRetry: () => File.Exists(accessPath));
                SlotStorageOperationResult dirPersisted = PersistDirectoryIfSupported(Path.GetDirectoryName(path));
                if (dirPersisted.Status == SlotStorageOperationStatus.Failed)
                {
                    throw new IOException(
                        $"Directory durability barrier failed after deleting '{path}': {dirPersisted.Error}",
                        dirPersisted.Cause);
                }
            }
        }

        private static void EnsureParent(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(SlotTransactionPaths.ToFileAccessPath(directory));
        }
    }
}
