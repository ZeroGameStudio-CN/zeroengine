using System;
using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace ZeroEngine.Persistence.Core
{
    public static class VerifiedFileIO
    {
        private const string HexDigits = "0123456789abcdef";
        private const int WindowsLegacyMaxPath = 260;
        private const int Sha256BufferSize = 65536;

        private const int HrAccessDenied = unchecked((int)0x80070005);
        private const int HrSharingViolation = unchecked((int)0x80070020);
        private const int HrLockViolation = unchecked((int)0x80070021);
        private const int HrHandleDiskFull = unchecked((int)0x80070027);
        private const int HrFileExists = unchecked((int)0x80070050);
        private const int HrDiskFull = unchecked((int)0x80070070);
        private const int HrAlreadyExists = unchecked((int)0x800700B7);
        private const int HrUnableToRemoveReplaced = unchecked((int)0x80070497);
        private const int HrUnableToMoveReplacement = unchecked((int)0x80070498);

        public static StringComparer PathComparer =>
            Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

        public static string ToFileAccessPath(string path)
        {
            if (Path.DirectorySeparatorChar != '\\' || string.IsNullOrEmpty(path))
                return path;

            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                path.StartsWith(@"\\.\", StringComparison.Ordinal))
                return path;

            // Always resolve relative paths before evaluating the 260-char legacy threshold.
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }

            if (fullPath.Length < WindowsLegacyMaxPath)
                return path;

            return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + fullPath.Substring(2)
                : @"\\?\" + fullPath;
        }

        public static string StripExtendedPathPrefix(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\\" + path.Substring(8);

            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return path.Substring(4);

            return path;
        }

        public static bool IsSha256Hex(string value)
        {
            if (value == null || value.Length != 64)
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                char digit = value[i];
                bool isHex = (digit >= '0' && digit <= '9') ||
                             (digit >= 'a' && digit <= 'f') ||
                             (digit >= 'A' && digit <= 'F');
                if (!isHex)
                    return false;
            }

            return true;
        }

        public static string NormalizeSha256(string value) =>
            IsSha256Hex(value) ? value.ToLowerInvariant() : value;

        public static bool DigestEquals(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
                return false;

            if (IsSha256Hex(left) && IsSha256Hex(right))
                return StringComparer.OrdinalIgnoreCase.Equals(left, right);

            return StringComparer.Ordinal.Equals(left, right);
        }

        public static string ToLowerHex(byte[] bytes)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));

            var hex = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte value = bytes[i];
                hex[i * 2] = HexDigits[value >> 4];
                hex[i * 2 + 1] = HexDigits[value & 0x0f];
            }
            return new string(hex);
        }

        public static string ComputeSha256(Stream stream)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));

            byte[] buffer = ArrayPool<byte>.Shared.Rent(Sha256BufferSize);
            try
            {
                using var sha = SHA256.Create();
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    sha.TransformBlock(buffer, 0, read, buffer, 0);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return ToLowerHex(sha.Hash);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        /// <summary>
        /// Computes SHA-256 directly from disk without a preceding File.Exists check so
        /// sharing/access errors propagate instead of being masked as missing.
        /// Returns <paramref name="missingDigest"/> only when the file or parent directory does not exist.
        /// </summary>
        public static string ComputeSha256OfFile(string path, string missingDigest = "<missing>")
        {
            if (string.IsNullOrEmpty(path))
                return missingDigest;

            try
            {
                using var stream = File.Open(
                    ToFileAccessPath(path),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                return ComputeSha256(stream);
            }
            catch (FileNotFoundException)
            {
                return missingDigest;
            }
            catch (DirectoryNotFoundException)
            {
                return missingDigest;
            }
        }

        public static bool IsDiskFullException(Exception exception)
        {
            for (Exception current = exception; current != null; current = current.InnerException)
            {
                if (current is IOException &&
                    (current.HResult == HrDiskFull || current.HResult == HrHandleDiskFull))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Classifies transient OS/storage unavailability errors (sharing violation, access denied,
        /// device unavailable, disk full) separately from data corruption (InvalidDataException / EndOfStreamException).
        /// </summary>
        public static bool IsTransientStorageIoException(Exception exception)
        {
            if (AtomicFileOps.IsExchangeConflict(exception))
                return false;
            for (Exception current = exception; current != null; current = current.InnerException)
            {
                if (current is InvalidDataException || current is EndOfStreamException)
                    return false;
                if (current is UnauthorizedAccessException)
                    return true;
                if (current is IOException)
                {
                    if (current.HResult == HrFileExists || current.HResult == HrAlreadyExists)
                        return false;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Strict allowlist of Windows transient lock/sharing errors where repeating a non-destructive
        /// or verified-prestate file operation is safe. Never retries disk full, missing files,
        /// data corruption, or ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 (1177).
        /// </summary>
        public static bool IsWindowsTransientLockError(Exception exception)
        {
            if (exception == null || IsDiskFullException(exception))
                return false;

            for (Exception current = exception; current != null; current = current.InnerException)
            {
                if (current is FileNotFoundException ||
                    current is DirectoryNotFoundException ||
                    current is InvalidDataException ||
                    current is EndOfStreamException)
                    return false;
                if (current is UnauthorizedAccessException)
                    return true;
                if (current is IOException)
                {
                    int hr = current.HResult;
                    if (hr == HrSharingViolation ||
                        hr == HrLockViolation ||
                        hr == HrAccessDenied ||
                        hr == HrUnableToRemoveReplaced ||
                        hr == HrUnableToMoveReplacement)
                        return true;
                }
            }
            return false;
        }

        public static void ExecuteWindowsTransientRetry(
            Action operation,
            Func<bool> canSafelyRetry = null,
            int maxAttempts = 5,
            Action<int> sleepMs = null,
            bool forceWindowsForTests = false)
        {
            if (operation == null)
                throw new ArgumentNullException(nameof(operation));

            bool isWindows = forceWindowsForTests || Environment.OSVersion.Platform == PlatformID.Win32NT;
            int attempts = isWindows ? Math.Max(1, maxAttempts) : 1;
            Action<int> wait = sleepMs ?? Thread.Sleep;
            int delayMs = 10;

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    operation();
                    return;
                }
                catch (Exception ex) when (attempt < attempts &&
                                           IsWindowsTransientLockError(ex) &&
                                           (canSafelyRetry == null || canSafelyRetry()))
                {
                    wait(delayMs);
                    delayMs = Math.Min(delayMs * 2, 80);
                    // Re-verify safety invariants AFTER backoff sleep immediately before retrying
                    // so concurrent mutations during sleep can never trigger an unsafe replay.
                    if (canSafelyRetry != null && !canSafelyRetry())
                        throw;
                }
            }
        }

        public static void ReplaceFileWithWindowsRetry(string source, string destination, string backup, bool ignoreMetadataErrors = true) =>
            ReplaceFileWithWindowsRetry(source, destination, backup, ignoreMetadataErrors, null, null, null, null);

        internal static void ReplaceFileWithWindowsRetry(
            string source, string destination, string backup, bool ignoreMetadataErrors,
            OsFileIdentity? expectedSourceIdentity, string expectedSourceSha256,
            OsFileIdentity? expectedDestinationIdentity, string expectedDestinationSha256)
        {
            string accessSource = ToFileAccessPath(source), accessDestination = ToFileAccessPath(destination);
            string accessBackup = string.IsNullOrEmpty(backup) ? null : ToFileAccessPath(backup);
            bool hasSrcId = TryVerifyAndCaptureIdentity(source, expectedSourceIdentity, isSource: true, out OsFileIdentity preSrcId);
            bool hasDstId = TryVerifyAndCaptureIdentity(destination, expectedDestinationIdentity, isSource: false, out OsFileIdentity preDstId);
            bool hasBackupPath = !string.IsNullOrEmpty(backup), backupInitiallyMissing = false, backupIdentityKnown = true;
            OsFileIdentity preBackupId = default;
            if (hasBackupPath)
            {
                var bakStatus = HandleBoundFileOps.TryGetFileIdentityNoFollow(backup, out preBackupId, out backupInitiallyMissing, out _);
                backupIdentityKnown = backupInitiallyMissing || (bakStatus == VerifiedFileMutationStatus.Succeeded && preBackupId.IsRegularFile);
            }
            bool preIdentitiesKnown = hasSrcId && hasDstId && backupIdentityKnown;

            ExecuteWindowsTransientRetry(
                () => File.Replace(accessSource, accessDestination, accessBackup, ignoreMetadataErrors),
                canSafelyRetry: () =>
                {
                    if (!preIdentitiesKnown) return false;
                    if (!MatchesIdentityAndDigest(source, preSrcId, expectedSourceSha256) ||
                        !MatchesIdentityAndDigest(destination, preDstId, expectedDestinationSha256))
                        return false;
                    if (hasBackupPath)
                    {
                        var curBakStatus = HandleBoundFileOps.TryGetFileIdentityNoFollow(backup, out OsFileIdentity curBakId, out bool curBakMissing, out _);
                        if (backupInitiallyMissing ? !curBakMissing : (curBakStatus != VerifiedFileMutationStatus.Succeeded || !curBakId.Equals(preBackupId)))
                            return false;
                    }
                    return true;
                });
        }

        private static bool TryVerifyAndCaptureIdentity(string path, OsFileIdentity? expected, bool isSource, out OsFileIdentity actualId)
        {
            var status = HandleBoundFileOps.TryGetFileIdentityNoFollow(path, out actualId, out bool missing, out Exception transient);
            if (expected.HasValue)
            {
                if (status == VerifiedFileMutationStatus.TransientUnavailable)
                    throw transient ?? new IOException($"Transient error re-probing '{path}' before replace.");
                if (missing || status != VerifiedFileMutationStatus.Succeeded || !actualId.IsRegularFile || !actualId.Equals(expected.Value))
                    throw isSource
                        ? AtomicFileOps.CreateSourceMismatchException($"Source '{path}' identity changed immediately before replace.")
                        : new InvalidDataException($"Destination '{path}' identity changed immediately before replace.");
                return true;
            }
            return status == VerifiedFileMutationStatus.Succeeded && !missing && actualId.IsRegularFile;
        }

        private static bool MatchesIdentityAndDigest(string path, OsFileIdentity expectedId, string expectedSha256) =>
            HandleBoundFileOps.TryGetFileIdentityNoFollow(path, out OsFileIdentity curId, out _, out _) == VerifiedFileMutationStatus.Succeeded &&
            curId.Equals(expectedId) &&
            (string.IsNullOrEmpty(expectedSha256) || HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(path, expectedSha256, out _) == VerifiedFileMutationStatus.Succeeded);

        public static void MoveFileWithWindowsRetry(string source, string destination)
        {
            string accessSource = ToFileAccessPath(source);
            string accessDestination = ToFileAccessPath(destination);
            bool hasSrcId = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                source, out OsFileIdentity preSrcId, out _, out _) == VerifiedFileMutationStatus.Succeeded && preSrcId.IsRegularFile;
            ExecuteWindowsTransientRetry(
                () => File.Move(accessSource, accessDestination),
                canSafelyRetry: () =>
                {
                    if (!hasSrcId)
                        return false;
                    if (HandleBoundFileOps.TryGetFileIdentityNoFollow(
                            source, out OsFileIdentity curSrcId, out _, out _) != VerifiedFileMutationStatus.Succeeded ||
                        !curSrcId.Equals(preSrcId))
                    {
                        return false;
                    }

                    HandleBoundFileOps.TryGetFileIdentityNoFollow(destination, out _, out bool dstMissing, out _);
                    return dstMissing;
                });
        }

        public static void WriteDurable(string path, ReadOnlySpan<byte> bytes, FileMode mode)
        {
            using var stream = new FileStream(
                ToFileAccessPath(path),
                mode,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }
}
