using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    public sealed class FileSlotTransactionStorage : ISlotTransactionStorage
    {
        public const string MissingDigest = SlotTransactionPaths.MissingDigest;

        private readonly bool _isWindows;

        public FileSlotTransactionStorage(
            bool? supportsAtomicReplaceOverride = null,
            bool? transactionWriterEnabledOverride = null)
        {
            _isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            bool platformSupported = true;
#else
            bool platformSupported = _isWindows ||
                                     RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ||
                                     RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
#endif
            bool supportsAtomicReplace = supportsAtomicReplaceOverride ?? platformSupported;
            bool enabled = supportsAtomicReplace && (transactionWriterEnabledOverride ?? true);
            Capabilities = new SlotStorageCapabilities
            {
                SupportsAtomicReplace = supportsAtomicReplace,
                SupportsFileDurabilityBarrier = true,
                SupportsDirectoryDurabilityBarrier = false,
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
                File.Delete(accessCandidate);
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
                using (var stream = new FileStream(
                           SlotTransactionPaths.ToFileAccessPath(path),
                           FileMode.Open,
                           FileAccess.ReadWrite,
                           FileShare.Read,
                           4096,
                           FileOptions.WriteThrough))
                {
                    stream.Flush(flushToDisk: true);
                }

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
            return new SlotStorageOperationResult(
                SlotStorageOperationStatus.Unsupported,
                "The managed slot writer does not expose a portable directory durability barrier.");
        }

        public string CreateVerifiedRollback(string livePath, string rollbackPath)
        {
            if (!FileExists(livePath))
                return MissingDigest;

            EnsureParent(rollbackPath);
            File.Copy(
                SlotTransactionPaths.ToFileAccessPath(livePath),
                SlotTransactionPaths.ToFileAccessPath(rollbackPath),
                overwrite: true);
            SlotStorageOperationResult persisted = PersistFile(rollbackPath);
            if (!persisted.Success)
                throw new IOException($"Rollback durability barrier failed: {persisted.Error}", persisted.Cause);

            string liveDigest = ComputeSha256(livePath);
            string rollbackDigest = ComputeSha256(rollbackPath);
            if (!SlotTransactionPaths.DigestEquals(liveDigest, rollbackDigest))
                throw new IOException("Rollback digest does not match the live slot.");

            return rollbackDigest;
        }

        public void ReplaceLiveWithBackup(string candidatePath, string livePath, string rollbackPath)
        {
            if (!Capabilities.SupportsAtomicReplace)
                throw new PlatformNotSupportedException(Capabilities.DisabledReason);

            EnsureParent(livePath);
            string accessCandidate = SlotTransactionPaths.ToFileAccessPath(candidatePath);
            string accessLive = SlotTransactionPaths.ToFileAccessPath(livePath);
            if (File.Exists(accessLive))
            {
                if (!string.IsNullOrEmpty(rollbackPath))
                {
                    string accessRollback = SlotTransactionPaths.ToFileAccessPath(rollbackPath);
                    if (File.Exists(accessRollback))
                        File.Delete(accessRollback);
                }
                ReplaceExistingFile(candidatePath, livePath, rollbackPath);
            }
            else
            {
                File.Move(accessCandidate, accessLive);
            }
        }

        public bool RestoreVerifiedRollback(string rollbackPath, string livePath, string expectedSha256) =>
            RestoreVerifiedRollback(rollbackPath, livePath, expectedSha256, PersistFile);

        internal bool RestoreVerifiedRollback(
            string rollbackPath,
            string livePath,
            string expectedSha256,
            Func<string, SlotStorageOperationResult> persistFile)
        {
            if (persistFile == null)
                throw new ArgumentNullException(nameof(persistFile));
            if (string.IsNullOrEmpty(rollbackPath) ||
                string.IsNullOrEmpty(livePath) ||
                string.IsNullOrEmpty(expectedSha256) ||
                !FileExists(rollbackPath) ||
                !SlotTransactionPaths.DigestEquals(ComputeSha256(rollbackPath), expectedSha256))
            {
                return false;
            }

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
                    return false;

                if (FileExists(livePath))
                {
                    string failedLive = livePath + ".failed." + Guid.NewGuid().ToString("N");
                    ReplaceExistingFile(restoreCandidate, livePath, failedLive);
                }
                else
                {
                    File.Move(
                        SlotTransactionPaths.ToFileAccessPath(restoreCandidate),
                        SlotTransactionPaths.ToFileAccessPath(livePath));
                }

                persisted = persistFile(livePath);
                if (!persisted.Success)
                    return false;

                return SlotTransactionPaths.DigestEquals(ComputeSha256(livePath), expectedSha256);
            }
            catch
            {
                return false;
            }
            finally
            {
                DeleteFile(restoreCandidate);
            }
        }

        public string ComputeSha256(string path)
        {
            if (string.IsNullOrEmpty(path))
                return MissingDigest;

            string accessPath = SlotTransactionPaths.ToFileAccessPath(path);
            if (!File.Exists(accessPath))
                return MissingDigest;

            using (FileStream stream = File.Open(accessPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                return VerifiedFileIO.ComputeSha256(stream);
        }

        public Stream OpenReadback(string path) =>
            File.Open(SlotTransactionPaths.ToFileAccessPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);

        public string Quarantine(string path, string reason)
        {
            if (!FileExists(path))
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
            if (!SlotTransactionPaths.DigestEquals(ComputeSha256(path), ComputeSha256(quarantine)))
                throw new IOException("Quarantine digest verification failed.");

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
            return Directory.GetFiles(accessDirectory, fileName + SlotTransactionPaths.TransactionArtifactInfix + "*", SearchOption.TopDirectoryOnly)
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
                File.Delete(accessPath);
        }

        private void ReplaceExistingFile(string source, string destination, string backup)
        {
            string accessSource = SlotTransactionPaths.ToFileAccessPath(source);
            string accessDestination = SlotTransactionPaths.ToFileAccessPath(destination);
            string accessBackup = string.IsNullOrEmpty(backup) ? null : SlotTransactionPaths.ToFileAccessPath(backup);
            if (_isWindows)
            {
                File.Replace(accessSource, accessDestination, accessBackup, ignoreMetadataErrors: true);
                return;
            }

            // On POSIX platforms, persist the verified rollback copy before atomic single-file replace.
            if (!string.IsNullOrEmpty(backup))
                CreateVerifiedRollback(destination, backup);
            File.Replace(accessSource, accessDestination, null, ignoreMetadataErrors: true);
        }

        private static void EnsureParent(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(SlotTransactionPaths.ToFileAccessPath(directory));
        }
    }
}
