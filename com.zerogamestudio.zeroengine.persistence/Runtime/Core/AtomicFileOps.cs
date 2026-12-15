using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ZeroEngine.Persistence.Core
{
    public readonly struct AtomicCreateOutcome
    {
        public AtomicCreateOutcome(
            bool succeeded,
            bool destinationCreated,
            bool sourceRemoved,
            DirectoryBarrierStatus directoryBarrier,
            string error = null,
            Exception cause = null)
        {
            Succeeded = succeeded;
            DestinationCreated = destinationCreated;
            SourceRemoved = sourceRemoved;
            DirectoryBarrier = directoryBarrier;
            Error = error;
            Cause = cause;
        }

        public bool Succeeded { get; }
        public bool DestinationCreated { get; }
        public bool SourceRemoved { get; }
        public DirectoryBarrierStatus DirectoryBarrier { get; }
        public bool DurabilityBarrierFailed => DirectoryBarrier == DirectoryBarrierStatus.Failed;
        public string Error { get; }
        public Exception Cause { get; }
    }

    public readonly struct AtomicReplaceOutcome
    {
        public AtomicReplaceOutcome(
            bool succeeded,
            bool backupRotated,
            bool destinationReplaced,
            DirectoryBarrierStatus directoryBarrier,
            string error = null,
            Exception cause = null)
        {
            Succeeded = succeeded;
            BackupRotated = backupRotated;
            DestinationReplaced = destinationReplaced;
            DirectoryBarrier = directoryBarrier;
            Error = error;
            Cause = cause;
        }

        public bool Succeeded { get; }
        public bool BackupRotated { get; }
        public bool DestinationReplaced { get; }
        public DirectoryBarrierStatus DirectoryBarrier { get; }
        public bool DurabilityBarrierFailed => DirectoryBarrier == DirectoryBarrierStatus.Failed;
        public string Error { get; }
        public Exception Cause { get; }
    }

    /// <summary>
    /// Cross-platform atomic single-file publish primitives with explicit semantics for
    /// CreateOnly, ReplaceExisting, and staged ReplaceWithOptionalBackup plus POSIX directory
    /// durability barriers.
    /// </summary>
    public static class AtomicFileOps
    {
        private const int CopyBufferSize = 65536;
        public const string ExchangeConflictInfix = ".exchange-conflict.";

        public static AtomicFileCapabilities GetCapabilities(bool? supportsAtomicPublishOverride = null)
        {
            bool isWindows = HandleBoundFileOps.IsWindowsPlatform;
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            bool platformSupported = true;
#else
            bool platformSupported = isWindows ||
                                     RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ||
                                     RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
#endif
            bool supportsAtomicPublish = supportsAtomicPublishOverride ?? platformSupported;
            return new AtomicFileCapabilities(
                supportsSingleHandleVerifyAndPersist: platformSupported,
                supportsAtomicDirectoryEntryPublish: supportsAtomicPublish,
                supportsExclusiveHandleBoundDeleteAndRename: isWindows,
                supportsDirectoryDurabilityBarrier: !isWindows && platformSupported);
        }

        /// <summary>
        /// Issues a POSIX directory fsync barrier so rename/link/unlink directory-entry updates
        /// survive power loss on POSIX filesystems. Returns Unsupported on Windows or filesystems
        /// that reject directory fsync with EINVAL/ENOTSUP/ENOSYS.
        /// </summary>
        public static DirectoryBarrierStatus PersistDirectoryIfSupported(
            string directoryPath,
            out string error,
            out Exception cause)
        {
            error = null;
            cause = null;
            if (string.IsNullOrEmpty(directoryPath))
            {
                error = "Directory path is empty.";
                return DirectoryBarrierStatus.Unsupported;
            }

            if (HandleBoundFileOps.IsWindowsPlatform)
            {
                error = "Windows does not expose a portable user-space directory fsync barrier.";
                return DirectoryBarrierStatus.Unsupported;
            }

            bool isDarwin = HandleBoundFileOps.IsDarwinPosix();
            const int oRdOnly = 0;
            const int eIntr = 4;
            const int eInval = 22;
            int eNotSup = isDarwin ? 45 : 95;
            int eNoSys = isDarwin ? 78 : 38;

            string fullDir;
            try
            {
                fullDir = Path.GetFullPath(directoryPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                cause = ex;
                return DirectoryBarrierStatus.Failed;
            }

            if (!Directory.Exists(fullDir))
            {
                error = $"Directory '{fullDir}' does not exist.";
                cause = new DirectoryNotFoundException(error);
                return DirectoryBarrierStatus.Failed;
            }

            int fd = -1;
            try
            {
                while (true)
                {
                    fd = isDarwin
                        ? HandleBoundFileOps.PosixOpenDarwin(fullDir, oRdOnly, 0)
                        : HandleBoundFileOps.PosixOpenLibc(fullDir, oRdOnly, 0);
                    if (fd >= 0)
                        break;

                    int openErr = Marshal.GetLastWin32Error();
                    if (openErr == eIntr)
                        continue;
                    if (openErr == eInval || openErr == eNotSup || openErr == eNoSys)
                    {
                        error = $"Directory open for fsync is unsupported for '{fullDir}' (errno {openErr}).";
                        return DirectoryBarrierStatus.Unsupported;
                    }

                    error = $"POSIX directory open failed for '{fullDir}' with errno {openErr}.";
                    cause = new IOException(error);
                    return DirectoryBarrierStatus.Failed;
                }

                if (!HandleBoundFileOps.TryPosixFstatIdentity(
                        fd,
                        isDarwin,
                        out OsFileIdentity dirId,
                        out int statErr,
                        out bool unsupportedAbi))
                {
                    if (unsupportedAbi)
                    {
                        error = $"Directory identity verification ABI is unsupported for '{fullDir}'.";
                        return DirectoryBarrierStatus.Unsupported;
                    }

                    error = $"POSIX directory fstat failed for '{fullDir}' with errno {statErr}.";
                    cause = new IOException(error);
                    return DirectoryBarrierStatus.Failed;
                }

                if (!dirId.IsDirectory)
                {
                    error = $"Path '{fullDir}' is not a directory.";
                    cause = new IOException(error);
                    return DirectoryBarrierStatus.Failed;
                }

                while (true)
                {
                    int rc = isDarwin
                        ? HandleBoundFileOps.PosixFsyncDarwin(fd)
                        : HandleBoundFileOps.PosixFsyncLibc(fd);
                    if (rc == 0)
                        return DirectoryBarrierStatus.Supported;

                    int syncErr = Marshal.GetLastWin32Error();
                    if (syncErr == eIntr)
                        continue;
                    if (syncErr == eInval || syncErr == eNotSup || syncErr == eNoSys)
                    {
                        error = $"Directory fsync is unsupported for '{fullDir}' (errno {syncErr}).";
                        return DirectoryBarrierStatus.Unsupported;
                    }

                    error = $"POSIX directory fsync failed for '{fullDir}' with errno {syncErr}.";
                    cause = new IOException(error);
                    return DirectoryBarrierStatus.Failed;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                cause = ex;
                return DirectoryBarrierStatus.Failed;
            }
            finally
            {
                if (fd >= 0)
                {
                    try { HandleBoundFileOps.ClosePosixDescriptor(fd, isDarwin); }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Invokes native POSIX rename(2) directly so single-file atomic replacement does not
        /// rely on managed File.Replace behavior across runtimes.
        /// </summary>
        public static void PosixAtomicRename(string source, string destination)
        {
            if (string.IsNullOrEmpty(source))
                throw new ArgumentException("Source path is required.", nameof(source));
            if (string.IsNullOrEmpty(destination))
                throw new ArgumentException("Destination path is required.", nameof(destination));
            if (HandleBoundFileOps.IsWindowsPlatform)
                throw new PlatformNotSupportedException("PosixAtomicRename is only supported on POSIX platforms.");

            bool isDarwin = HandleBoundFileOps.IsDarwinPosix();
            int rc = isDarwin
                ? HandleBoundFileOps.PosixRenameDarwin(source, destination)
                : HandleBoundFileOps.PosixRenameLibc(source, destination);
            if (rc != 0)
            {
                int errno = Marshal.GetLastWin32Error();
                throw new IOException($"POSIX rename('{source}', '{destination}') failed with errno {errno}.");
            }
        }

        /// <summary>
        /// Publishes <paramref name="source"/> to <paramref name="destination"/> only if
        /// <paramref name="destination"/> does not already exist (refusing regular files,
        /// directories, and symlinks/reparse points, including dangling POSIX symlinks).
        /// Separates directory-entry creation, source retirement, and durability barrier
        /// outcomes so callers never misclassify a post-publish barrier failure as uncreated.
        /// </summary>
        public static AtomicCreateOutcome TryCreateOnly(
            string source,
            string destination,
            bool persistDirectory = true,
            bool forcePosixPolicyForTests = false)
        {
            if (string.IsNullOrEmpty(source))
            {
                var argEx = new ArgumentException("Source path is required.", nameof(source));
                return new AtomicCreateOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, argEx.Message, argEx);
            }
            if (string.IsNullOrEmpty(destination))
            {
                var argEx = new ArgumentException("Destination path is required.", nameof(destination));
                return new AtomicCreateOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, argEx.Message, argEx);
            }

            bool destinationCreated = false;
            bool sourceRemoved = false;
            DirectoryBarrierStatus barrierStatus = DirectoryBarrierStatus.Unsupported;
            try
            {
                RejectDirectoryOrReparsePoint(source, "source");
                RejectDirectoryOrReparsePoint(destination, "destination");
                if (HandleBoundFileOps.AreSameCanonicalFile(source, destination))
                {
                    var aliasEx = new IOException($"Source and destination refer to the same file: '{destination}'.");
                    return new AtomicCreateOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, aliasEx.Message, aliasEx);
                }

                if (HandleBoundFileOps.IsWindowsPlatform)
                {
                    string accessDest = VerifiedFileIO.ToFileAccessPath(destination);
                    if (File.Exists(accessDest) || Directory.Exists(accessDest))
                    {
                        var existsEx = new IOException($"CreateOnly destination already exists: '{destination}'.");
                        return new AtomicCreateOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, existsEx.Message, existsEx);
                    }

                    VerifiedFileIO.MoveFileWithWindowsRetry(source, destination);
                    destinationCreated = true;
                    sourceRemoved = true;
                    return new AtomicCreateOutcome(true, true, true, DirectoryBarrierStatus.Unsupported);
                }

                PosixCreateOnlyTracked(source, destination, out destinationCreated, out sourceRemoved, out Exception posixError);
                if (!destinationCreated || posixError != null)
                {
                    // Even if link succeeded and unlink failed, record destinationCreated=true truthfully.
                    if (destinationCreated && persistDirectory)
                    {
                        barrierStatus = PersistDirectoryIfSupported(Path.GetDirectoryName(destination), out _, out _);
                    }
                    return new AtomicCreateOutcome(
                        succeeded: false,
                        destinationCreated: destinationCreated,
                        sourceRemoved: sourceRemoved,
                        directoryBarrier: barrierStatus,
                        error: posixError?.Message ?? $"CreateOnly failed for '{destination}'.",
                        cause: posixError);
                }

                if (persistDirectory)
                {
                    barrierStatus = PersistDirectoryIfSupported(
                        Path.GetDirectoryName(destination),
                        out string dirErr,
                        out Exception dirCause);
                    if (barrierStatus == DirectoryBarrierStatus.Failed)
                    {
                        var barrierEx = new IOException(
                            $"Directory durability barrier failed for '{destination}': {dirErr}",
                            dirCause);
                        return new AtomicCreateOutcome(
                            succeeded: false,
                            destinationCreated: true,
                            sourceRemoved: sourceRemoved,
                            directoryBarrier: barrierStatus,
                            error: barrierEx.Message,
                            cause: barrierEx);
                    }
                }

                return new AtomicCreateOutcome(true, true, sourceRemoved, barrierStatus);
            }
            catch (Exception ex)
            {
                return new AtomicCreateOutcome(
                    succeeded: false,
                    destinationCreated: destinationCreated,
                    sourceRemoved: sourceRemoved,
                    directoryBarrier: barrierStatus,
                    error: ex.Message,
                    cause: ex);
            }
        }

        /// <summary>
        /// Publishes <paramref name="source"/> to <paramref name="destination"/> only if
        /// <paramref name="destination"/> does not already exist (refusing regular files,
        /// directories, and symlinks/reparse points, including dangling POSIX symlinks).
        /// </summary>
        public static DirectoryBarrierStatus CreateOnly(
            string source,
            string destination,
            bool persistDirectory = true,
            bool forcePosixPolicyForTests = false)
        {
            AtomicCreateOutcome outcome = TryCreateOnly(source, destination, persistDirectory, forcePosixPolicyForTests);
            if (!outcome.Succeeded)
                throw outcome.Cause ?? new IOException(outcome.Error ?? $"CreateOnly failed for '{destination}'.");
            return outcome.DirectoryBarrier;
        }

        /// <summary>
        /// Atomically replaces an EXISTING <paramref name="destination"/> with <paramref name="source"/>
        /// without rotating a backup. Refuses if destination does not already exist, if source and
        /// destination refer to the same file/inode, or if destination digest differs from
        /// <paramref name="expectedDestinationSha256"/>. On POSIX, enforces existing-only via kernel
        /// RENAME_EXCHANGE/RENAME_SWAP and verifies the swapped-out old object before unlinking it;
        /// fails closed with PlatformNotSupportedException if exchange is unsupported unless
        /// <paramref name="allowPosixRenameFallback"/> is explicitly enabled.
        /// </summary>
        public static AtomicReplaceOutcome TryReplaceExisting(
            string source,
            string destination,
            bool ignoreMetadataErrors = true,
            bool persistDirectory = true,
            bool forcePosixPolicyForTests = false,
            string expectedDestinationSha256 = null,
            bool allowPosixRenameFallback = false,
            OsFileIdentity? expectedDestinationIdentity = null)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destination))
            {
                var argEx = new ArgumentException("Source and destination paths are required.");
                return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, argEx.Message, argEx);
            }

            if (expectedDestinationIdentity.HasValue && !expectedDestinationIdentity.Value.IsValid)
            {
                var invalidIdEx = new ArgumentException("Expected destination OS file identity is invalid.", nameof(expectedDestinationIdentity));
                return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, invalidIdEx.Message, invalidIdEx);
            }

            bool destinationReplaced = false;
            DirectoryBarrierStatus barrierStatus = DirectoryBarrierStatus.Unsupported;
            try
            {
                RejectDirectoryOrReparsePoint(source, "source");
                RejectDirectoryOrReparsePoint(destination, "destination");
                if (HandleBoundFileOps.AreSameCanonicalFile(source, destination))
                {
                    var aliasEx = new IOException($"Refusing ReplaceExisting where source and destination alias: '{destination}'.");
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, aliasEx.Message, aliasEx);
                }

                VerifiedFileMutationStatus destProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    destination,
                    out OsFileIdentity destId,
                    out bool destNotFound,
                    out Exception probeTransient);
                if (destNotFound)
                {
                    var missingEx = new FileNotFoundException(
                        $"ReplaceExisting destination does not exist: '{destination}'.",
                        destination);
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, missingEx.Message, missingEx);
                }
                if (destProbe == VerifiedFileMutationStatus.TransientUnavailable)
                {
                    Exception ex = probeTransient ?? new IOException($"Transient error probing '{destination}'.");
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, ex.Message, ex);
                }
                if (destProbe != VerifiedFileMutationStatus.Succeeded || !destId.IsRegularFile)
                {
                    var invalidEx = new IOException($"ReplaceExisting destination is not a regular file: '{destination}'.");
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, invalidEx.Message, invalidEx);
                }

                OsFileIdentity effectiveExpectedDestId = expectedDestinationIdentity ?? destId;
                if (expectedDestinationIdentity.HasValue && !destId.Equals(expectedDestinationIdentity.Value))
                {
                    var idMismatchEx = new IOException(
                        $"ReplaceExisting destination '{destination}' OS file identity changed before replace.");
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, idMismatchEx.Message, idMismatchEx);
                }

                if (!string.IsNullOrEmpty(expectedDestinationSha256))
                {
                    VerifiedFileMutationStatus verifyDest = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                        destination,
                        expectedDestinationSha256,
                        out Exception verifyTransient);
                    if (verifyDest == VerifiedFileMutationStatus.TransientUnavailable)
                    {
                        Exception ex = verifyTransient ?? new IOException($"Transient error verifying destination '{destination}'.");
                        return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, ex.Message, ex);
                    }
                    if (verifyDest != VerifiedFileMutationStatus.Succeeded)
                    {
                        var mismatchEx = new InvalidDataException(
                            $"Destination '{destination}' failed expected SHA-256 verification before replace.");
                        return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, mismatchEx.Message, mismatchEx);
                    }
                }

                if (HandleBoundFileOps.IsWindowsPlatform)
                {
                    VerifiedFileIO.ReplaceFileWithWindowsRetry(source, destination, null, ignoreMetadataErrors);
                    return new AtomicReplaceOutcome(true, false, true, DirectoryBarrierStatus.Unsupported);
                }

                bool isDarwin = HandleBoundFileOps.IsDarwinPosix();
                const int eNoEnt = 2;
                const int eInval = 22;
                int eNotSup = isDarwin ? 45 : 95;
                int eNoSys = isDarwin ? 78 : 38;

                // Prefer kernel-enforced existing-only swap (RENAME_EXCHANGE / RENAME_SWAP),
                // which fails atomically with ENOENT if destination vanished concurrently.
                int swapRc = HandleBoundFileOps.TryPosixRenameAt2OrX(
                    source,
                    destination,
                    isDarwin,
                    noReplace: false,
                    out int swapErr);
                if (swapRc == 0)
                {
                    destinationReplaced = true;

                    // Verify swapped-out object now residing at 'source' matches pre-swap identity/digest
                    // BEFORE unlinking it so a racing third-party write can never be silently destroyed.
                    // If the swapped-out object unexpectedly vanished, treat as verification failure
                    // (never as verified success) and surface DestinationReplaced=true for arbitration.
                    bool swappedMatchesExpected = true;
                    VerifiedFileMutationStatus swappedIdStatus = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                        source,
                        out OsFileIdentity swappedId,
                        out bool swappedMissing,
                        out _);
                    if (swappedMissing)
                    {
                        swappedMatchesExpected = false;
                    }
                    else if (swappedIdStatus != VerifiedFileMutationStatus.Succeeded ||
                             !swappedId.IsRegularFile ||
                             !swappedId.Equals(effectiveExpectedDestId))
                    {
                        swappedMatchesExpected = false;
                    }
                    else if (!string.IsNullOrEmpty(expectedDestinationSha256))
                    {
                        VerifiedFileMutationStatus shaCheck = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                            source,
                            expectedDestinationSha256,
                            out _);
                        swappedMatchesExpected = shaCheck == VerifiedFileMutationStatus.Succeeded;
                    }

                    if (!swappedMatchesExpected)
                    {
                        string preservedLocation = source;
                        if (!swappedMissing)
                        {
                            // Relocate swapped-out third-party object out of transient temp/staging naming
                            // into an explicit durable exchange-conflict artifact so restart temp cleanup
                            // can never delete it and recovery arbitration always detects the conflict.
                            string conflictPath = destination + ExchangeConflictInfix + Guid.NewGuid().ToString("N");
                            AtomicCreateOutcome preserveOutcome = TryCreateOnly(
                                source,
                                conflictPath,
                                persistDirectory: false,
                                forcePosixPolicyForTests: forcePosixPolicyForTests);
                            if (preserveOutcome.DestinationCreated)
                                preservedLocation = conflictPath;
                        }

                        if (persistDirectory)
                            barrierStatus = PersistDirectoryIfSupported(Path.GetDirectoryName(destination), out _, out _);
                        var unexpectedEx = new IOException(
                            swappedMissing
                                ? $"Swapped-out destination at '{source}' vanished before post-exchange verification; preserving conflict state for arbitration."
                                : $"Swapped-out destination did not match pre-exchange identity/digest; preserved conflict artifact at '{preservedLocation}'.");
                        return new AtomicReplaceOutcome(false, false, true, barrierStatus, unexpectedEx.Message, unexpectedEx);
                    }

                    int unlinkRc = isDarwin
                        ? HandleBoundFileOps.PosixUnlinkDarwin(source)
                        : HandleBoundFileOps.PosixUnlinkLibc(source);
                    if (unlinkRc != 0)
                    {
                        int unlinkErr = Marshal.GetLastWin32Error();
                        if (unlinkErr != eNoEnt)
                        {
                            var unlinkEx = new IOException(
                                $"POSIX unlink of swapped old destination '{source}' failed with errno {unlinkErr}.");
                            if (persistDirectory)
                                barrierStatus = PersistDirectoryIfSupported(Path.GetDirectoryName(destination), out _, out _);
                            return new AtomicReplaceOutcome(false, false, true, barrierStatus, unlinkEx.Message, unlinkEx);
                        }
                    }
                }
                else if (swapErr == eNoEnt)
                {
                    var missingEx = new FileNotFoundException(
                        $"ReplaceExisting destination vanished before swap: '{destination}'.",
                        destination);
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, missingEx.Message, missingEx);
                }
                else if (swapErr == eNoSys || swapErr == eNotSup || swapErr == eInval)
                {
                    if (!allowPosixRenameFallback)
                    {
                        var unsupportedEx = new PlatformNotSupportedException(
                            $"Filesystem does not support strict existing-only swap/exchange for '{destination}' (errno {swapErr}).");
                        return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, unsupportedEx.Message, unsupportedEx);
                    }

                    // Explicit non-strict FUSE/non-exchange fallback (caller opted in under its own
                    // exclusive serialization): re-verify destination existence, regular-file identity,
                    // AND expected digest right before rename(2). Callers must not treat this fallback
                    // as kernel-enforced existing-only.
                    VerifiedFileMutationStatus recheck = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                        destination, out OsFileIdentity recheckId, out bool recheckMissing, out Exception recheckErr);
                    if (recheckMissing)
                    {
                        var missingEx = new FileNotFoundException(
                            $"ReplaceExisting destination vanished before rename: '{destination}'.",
                            destination);
                        return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, missingEx.Message, missingEx);
                    }
                    if (recheck != VerifiedFileMutationStatus.Succeeded ||
                        !recheckId.IsRegularFile ||
                        !recheckId.Equals(effectiveExpectedDestId))
                    {
                        Exception ex = recheckErr ?? new IOException($"ReplaceExisting destination changed before rename: '{destination}'.");
                        return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, ex.Message, ex);
                    }

                    if (!string.IsNullOrEmpty(expectedDestinationSha256))
                    {
                        VerifiedFileMutationStatus recheckSha = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                            destination,
                            expectedDestinationSha256,
                            out Exception recheckShaErr);
                        if (recheckSha == VerifiedFileMutationStatus.TransientUnavailable)
                        {
                            Exception ex = recheckShaErr ?? new IOException($"Transient error re-verifying destination '{destination}' before rename.");
                            return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, ex.Message, ex);
                        }
                        if (recheckSha != VerifiedFileMutationStatus.Succeeded)
                        {
                            var mismatchEx = new InvalidDataException(
                                $"ReplaceExisting destination digest changed before rename: '{destination}'.");
                            return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, mismatchEx.Message, mismatchEx);
                        }

                        VerifiedFileMutationStatus postDigestRecheck = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                            destination, out OsFileIdentity postDigestId, out bool postDigestMissing, out Exception postDigestErr);
                        if (postDigestMissing)
                        {
                            var missingEx = new FileNotFoundException(
                                $"ReplaceExisting destination vanished after digest check before rename: '{destination}'.",
                                destination);
                            return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, missingEx.Message, missingEx);
                        }
                        if (postDigestRecheck != VerifiedFileMutationStatus.Succeeded ||
                            !postDigestId.IsRegularFile ||
                            !postDigestId.Equals(effectiveExpectedDestId))
                        {
                            Exception ex = postDigestErr ?? new IOException($"ReplaceExisting destination identity changed after digest check: '{destination}'.");
                            return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, ex.Message, ex);
                        }
                    }

                    PosixAtomicRename(source, destination);
                    destinationReplaced = true;
                }
                else
                {
                    var swapEx = new IOException(
                        $"POSIX existing-only swap('{source}', '{destination}') failed with errno {swapErr}.");
                    return new AtomicReplaceOutcome(false, false, false, DirectoryBarrierStatus.Unsupported, swapEx.Message, swapEx);
                }

                if (persistDirectory)
                {
                    barrierStatus = PersistDirectoryIfSupported(
                        Path.GetDirectoryName(destination),
                        out string dirErr,
                        out Exception dirCause);
                    if (barrierStatus == DirectoryBarrierStatus.Failed)
                    {
                        var barrierEx = new IOException(
                            $"Directory durability barrier failed for '{destination}': {dirErr}",
                            dirCause);
                        return new AtomicReplaceOutcome(false, false, true, barrierStatus, barrierEx.Message, barrierEx);
                    }
                }

                return new AtomicReplaceOutcome(true, false, true, barrierStatus);
            }
            catch (Exception ex)
            {
                return new AtomicReplaceOutcome(
                    succeeded: false,
                    backupRotated: false,
                    destinationReplaced: destinationReplaced,
                    directoryBarrier: barrierStatus,
                    error: ex.Message,
                    cause: ex);
            }
        }

        /// <summary>
        /// Atomically replaces <paramref name="destination"/> with <paramref name="source"/>
        /// without rotating a backup. Throws on failure (including missing destination or barrier failure).
        /// </summary>
        public static DirectoryBarrierStatus ReplaceExisting(
            string source,
            string destination,
            bool ignoreMetadataErrors = true,
            bool persistDirectory = true,
            bool forcePosixPolicyForTests = false)
        {
            AtomicReplaceOutcome outcome = TryReplaceExisting(
                source,
                destination,
                ignoreMetadataErrors,
                persistDirectory,
                forcePosixPolicyForTests);
            if (!outcome.Succeeded)
                throw outcome.Cause ?? new IOException(outcome.Error ?? $"ReplaceExisting failed for '{destination}'.");
            return outcome.DirectoryBarrier;
        }

        /// <summary>
        /// Publishes <paramref name="source"/> to <paramref name="destination"/> and optionally
        /// rotates the existing <paramref name="destination"/> into <paramref name="backup"/>.
        /// Separates backup rotation, destination publish, and durability barriers so callers
        /// always receive truthful BackupRotated and DestinationReplaced flags even on barrier failure.
        /// </summary>
        public static AtomicReplaceOutcome ReplaceWithOptionalBackup(
            string source,
            string destination,
            string backup = null,
            bool allowReplaceBackup = true,
            string expectedExistingBackupSha256 = null,
            bool ignoreMetadataErrors = true,
            bool persistDirectory = true,
            bool forcePosixPolicyForTests = false,
            string expectedDestinationSha256 = null,
            bool allowPosixRenameFallback = false)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destination))
            {
                return new AtomicReplaceOutcome(
                    succeeded: false,
                    backupRotated: false,
                    destinationReplaced: false,
                    directoryBarrier: DirectoryBarrierStatus.Unsupported,
                    error: "Source and destination paths are required.",
                    cause: new ArgumentException("Source and destination paths are required."));
            }

            bool backupRotated = false;
            bool destinationReplaced = false;
            DirectoryBarrierStatus dirBarrier = DirectoryBarrierStatus.Unsupported;
            string backupStaging = null;
            try
            {
                RejectDirectoryOrReparsePoint(source, "source");
                RejectDirectoryOrReparsePoint(destination, "destination");
                if (HandleBoundFileOps.AreSameCanonicalFile(source, destination))
                    throw new IOException($"Source and destination must not alias: '{destination}'.");
                if (!string.IsNullOrEmpty(backup))
                {
                    RejectDirectoryOrReparsePoint(backup, "backup");
                    if (HandleBoundFileOps.AreSameCanonicalFile(backup, destination) ||
                        HandleBoundFileOps.AreSameCanonicalFile(backup, source))
                    {
                        throw new IOException("Backup path must not alias source or destination.");
                    }
                }

                VerifiedFileMutationStatus destProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    destination,
                    out OsFileIdentity destIdentity,
                    out bool destNotFound,
                    out Exception destProbeTransient);
                if (destProbe == VerifiedFileMutationStatus.TransientUnavailable)
                {
                    throw destProbeTransient ?? new IOException($"Transient error probing destination '{destination}'.");
                }
                if (!destNotFound && (destProbe != VerifiedFileMutationStatus.Succeeded || !destIdentity.IsRegularFile))
                {
                    throw new IOException($"Destination '{destination}' is not a regular file.");
                }

                if (destNotFound)
                {
                    if (!string.IsNullOrEmpty(expectedDestinationSha256))
                    {
                        throw new FileNotFoundException(
                            $"Expected existing destination '{destination}' is missing.",
                            destination);
                    }

                    AtomicCreateOutcome createOutcome = TryCreateOnly(
                        source,
                        destination,
                        persistDirectory,
                        forcePosixPolicyForTests);
                    destinationReplaced = createOutcome.DestinationCreated;
                    dirBarrier = createOutcome.DirectoryBarrier;
                    return new AtomicReplaceOutcome(
                        succeeded: createOutcome.Succeeded,
                        backupRotated: false,
                        destinationReplaced: destinationReplaced,
                        directoryBarrier: dirBarrier,
                        error: createOutcome.Error,
                        cause: createOutcome.Cause);
                }

                if (!string.IsNullOrEmpty(expectedDestinationSha256))
                {
                    VerifiedFileMutationStatus verifyDest = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                        destination,
                        expectedDestinationSha256,
                        out Exception destTransient);
                    if (verifyDest == VerifiedFileMutationStatus.TransientUnavailable)
                    {
                        throw destTransient ?? new IOException(
                            $"Transient I/O error verifying destination '{destination}'.");
                    }
                    if (verifyDest != VerifiedFileMutationStatus.Succeeded)
                    {
                        throw new InvalidDataException(
                            $"Destination '{destination}' failed expected SHA-256 verification before replace.");
                    }
                }

                bool hasBackup = !string.IsNullOrEmpty(backup);
                bool backupExists = false;
                if (hasBackup)
                {
                    VerifiedFileMutationStatus backupProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                        backup,
                        out OsFileIdentity backupIdentity,
                        out bool backupNotFound,
                        out Exception backupProbeTransient);
                    if (backupProbe == VerifiedFileMutationStatus.TransientUnavailable)
                        throw backupProbeTransient ?? new IOException($"Transient error probing backup '{backup}'.");
                    if (!backupNotFound)
                    {
                        if (backupProbe != VerifiedFileMutationStatus.Succeeded || !backupIdentity.IsRegularFile)
                            throw new IOException($"Backup '{backup}' is not a regular file.");
                        backupExists = true;
                    }
                }

                if (backupExists)
                {
                    if (!allowReplaceBackup)
                        throw new IOException($"Refusing to overwrite existing backup '{backup}'.");

                    if (!string.IsNullOrEmpty(expectedExistingBackupSha256))
                    {
                        VerifiedFileMutationStatus verifyBackup = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                            backup,
                            expectedExistingBackupSha256,
                            out Exception verifyTransient);
                        if (verifyBackup == VerifiedFileMutationStatus.TransientUnavailable)
                        {
                            throw verifyTransient ?? new IOException(
                                $"Transient I/O error verifying existing backup '{backup}'.");
                        }
                        if (verifyBackup != VerifiedFileMutationStatus.Succeeded)
                        {
                            throw new InvalidDataException(
                                $"Existing backup '{backup}' failed expected SHA-256 verification before rotation.");
                        }
                    }
                }

                bool useNativeWindows = HandleBoundFileOps.IsWindowsPlatform && !forcePosixPolicyForTests;
                if (useNativeWindows)
                {
                    VerifiedFileIO.ReplaceFileWithWindowsRetry(
                        source,
                        destination,
                        hasBackup ? backup : null,
                        ignoreMetadataErrors);
                    return new AtomicReplaceOutcome(
                        succeeded: true,
                        backupRotated: hasBackup,
                        destinationReplaced: true,
                        directoryBarrier: DirectoryBarrierStatus.Unsupported);
                }

                // POSIX staged policy (also exercisable on Windows tests via forcePosixPolicyForTests).
                string effectiveExpectedDestSha = expectedDestinationSha256;
                if (hasBackup)
                {
                    string backupDir = Path.GetDirectoryName(backup);
                    if (!string.IsNullOrEmpty(backupDir))
                        Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(backupDir));

                    backupStaging = backup + ".staging." + Guid.NewGuid().ToString("N");
                    string copiedSha = CopyAndHashDurable(destination, backupStaging);
                    if (!string.IsNullOrEmpty(expectedDestinationSha256) &&
                        !VerifiedFileIO.DigestEquals(copiedSha, expectedDestinationSha256))
                    {
                        throw new InvalidDataException($"Destination '{destination}' changed before backup staging.");
                    }
                    effectiveExpectedDestSha = copiedSha;

                    VerifiedFileMutationStatus stagingVerify = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                        backupStaging,
                        copiedSha,
                        out Exception stagingTransient);
                    if (stagingVerify == VerifiedFileMutationStatus.TransientUnavailable)
                        throw stagingTransient ?? new IOException($"Transient error verifying backup staging '{backupStaging}'.");
                    if (stagingVerify != VerifiedFileMutationStatus.Succeeded)
                        throw new IOException($"Backup staging verification failed for '{backupStaging}'.");

                    string currentDestSha = VerifiedFileIO.ComputeSha256OfFile(destination);
                    if (!VerifiedFileIO.DigestEquals(currentDestSha, copiedSha))
                        throw new IOException($"Destination '{destination}' changed while staging backup.");

                    if (backupExists)
                    {
                        AtomicReplaceOutcome backupReplace = TryReplaceExisting(
                            backupStaging,
                            backup,
                            ignoreMetadataErrors,
                            persistDirectory,
                            forcePosixPolicyForTests,
                            expectedDestinationSha256: expectedExistingBackupSha256,
                            allowPosixRenameFallback: allowPosixRenameFallback);
                        backupRotated = backupReplace.DestinationReplaced;
                        dirBarrier = backupReplace.DirectoryBarrier;
                        if (backupReplace.DestinationReplaced)
                            backupStaging = null;
                        if (!backupReplace.Succeeded)
                        {
                            return new AtomicReplaceOutcome(
                                succeeded: false,
                                backupRotated: backupRotated,
                                destinationReplaced: false,
                                directoryBarrier: dirBarrier,
                                error: backupReplace.Error,
                                cause: backupReplace.Cause);
                        }
                    }
                    else
                    {
                        AtomicCreateOutcome backupCreate = TryCreateOnly(
                            backupStaging,
                            backup,
                            persistDirectory,
                            forcePosixPolicyForTests);
                        backupRotated = backupCreate.DestinationCreated;
                        dirBarrier = backupCreate.DirectoryBarrier;
                        if (backupCreate.DestinationCreated)
                            backupStaging = null;
                        if (!backupCreate.Succeeded)
                        {
                            return new AtomicReplaceOutcome(
                                succeeded: false,
                                backupRotated: backupRotated,
                                destinationReplaced: false,
                                directoryBarrier: dirBarrier,
                                error: backupCreate.Error,
                                cause: backupCreate.Cause);
                        }
                    }
                }

                // Re-verify destination still matches the exact authorized/backed-up digest right up to final replace/swap.
                AtomicReplaceOutcome liveOutcome = TryReplaceExisting(
                    source,
                    destination,
                    ignoreMetadataErrors,
                    persistDirectory,
                    forcePosixPolicyForTests,
                    expectedDestinationSha256: effectiveExpectedDestSha,
                    allowPosixRenameFallback: allowPosixRenameFallback);
                destinationReplaced = liveOutcome.DestinationReplaced;
                dirBarrier = liveOutcome.DirectoryBarrier;
                return new AtomicReplaceOutcome(
                    succeeded: liveOutcome.Succeeded,
                    backupRotated: backupRotated,
                    destinationReplaced: destinationReplaced,
                    directoryBarrier: dirBarrier,
                    error: liveOutcome.Error,
                    cause: liveOutcome.Cause);
            }
            catch (Exception ex)
            {
                return new AtomicReplaceOutcome(
                    succeeded: false,
                    backupRotated: backupRotated,
                    destinationReplaced: destinationReplaced,
                    directoryBarrier: dirBarrier,
                    error: ex.Message,
                    cause: ex);
            }
            finally
            {
                if (!string.IsNullOrEmpty(backupStaging))
                {
                    try
                    {
                        string accessStaging = VerifiedFileIO.ToFileAccessPath(backupStaging);
                        if (File.Exists(accessStaging))
                            File.Delete(accessStaging);
                    }
                    catch
                    {
                        // Never mask the primary error in finally.
                    }
                }
            }
        }

        private static string CopyAndHashDurable(string sourcePath, string stagingPath)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                using var sha = SHA256.Create();
                using var src = new FileStream(
                    VerifiedFileIO.ToFileAccessPath(sourcePath),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                using var dst = new FileStream(
                    VerifiedFileIO.ToFileAccessPath(stagingPath),
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    CopyBufferSize,
                    FileOptions.WriteThrough);

                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.TransformBlock(buffer, 0, read, buffer, 0);
                    dst.Write(buffer, 0, read);
                }

                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                dst.Flush(flushToDisk: true);
                return VerifiedFileIO.ToLowerHex(sha.Hash);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        private static void PosixCreateOnlyTracked(
            string source,
            string destination,
            out bool destinationCreated,
            out bool sourceRemoved,
            out Exception error)
        {
            destinationCreated = false;
            sourceRemoved = false;
            error = null;

            bool isDarwin = HandleBoundFileOps.IsDarwinPosix();
            const int ePerm = 1;
            const int eNoEnt = 2;
            const int eAcces = 13;
            const int eExist = 17;
            const int eInval = 22;
            const int eMlink = 31;
            int eNotSup = isDarwin ? 45 : 95;
            int eNoSys = isDarwin ? 78 : 38;

            int linkRc = isDarwin
                ? HandleBoundFileOps.PosixLinkDarwin(source, destination)
                : HandleBoundFileOps.PosixLinkLibc(source, destination);
            if (linkRc == 0)
            {
                destinationCreated = true;
                int unlinkRc = isDarwin
                    ? HandleBoundFileOps.PosixUnlinkDarwin(source)
                    : HandleBoundFileOps.PosixUnlinkLibc(source);
                if (unlinkRc == 0)
                {
                    sourceRemoved = true;
                    return;
                }

                int unlinkErr = Marshal.GetLastWin32Error();
                if (unlinkErr == eNoEnt)
                {
                    sourceRemoved = true;
                    return;
                }

                error = new IOException(
                    $"POSIX unlink('{source}') after link('{destination}') failed with errno {unlinkErr}.");
                return;
            }

            int linkErr = Marshal.GetLastWin32Error();
            if (linkErr == eExist)
            {
                error = new IOException($"CreateOnly destination already exists: '{destination}'.");
                return;
            }

            // Filesystems that disallow hardlinks (e.g., Android FUSE/sdcardfs) must use
            // kernel-atomic no-clobber rename (renameat2(RENAME_NOREPLACE) / renamex_np(RENAME_EXCL))
            // rather than a non-atomic probe + File.Move fallback.
            if (linkErr == ePerm || linkErr == eAcces || linkErr == eNotSup || linkErr == eNoSys || linkErr == eMlink)
            {
                int noReplaceRc = HandleBoundFileOps.TryPosixRenameAt2OrX(
                    source,
                    destination,
                    isDarwin,
                    noReplace: true,
                    out int nrErr);
                if (noReplaceRc == 0)
                {
                    destinationCreated = true;
                    sourceRemoved = true;
                    return;
                }

                if (nrErr == eExist)
                {
                    error = new IOException($"CreateOnly destination already exists: '{destination}'.");
                    return;
                }

                if (nrErr == eNoSys || nrErr == eNotSup || nrErr == eInval)
                {
                    error = new PlatformNotSupportedException(
                        $"Filesystem does not support atomic no-clobber create for '{destination}' (link errno {linkErr}, rename no-replace errno {nrErr}).");
                    return;
                }

                error = new IOException(
                    $"POSIX atomic no-clobber create('{source}', '{destination}') failed with errno {nrErr}.");
                return;
            }

            error = new IOException($"POSIX link('{source}', '{destination}') failed with errno {linkErr}.");
        }

        private static void RejectDirectoryOrReparsePoint(string path, string role)
        {
            if (HandleBoundFileOps.IsDirectoryOrReparsePoint(path, out Exception transientCause))
            {
                if (transientCause != null)
                    throw transientCause;
                throw new IOException($"Refusing atomic file operation on directory or reparse point ({role}): '{path}'.");
            }
        }
    }
}
