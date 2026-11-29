using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ZeroEngine.Persistence
{
    public sealed class FileSlotTransactionStorage : ISlotTransactionStorage
    {
        public const string MissingDigest = SlotTransactionPaths.MissingDigest;

        private static readonly char[] HexDigits = "0123456789abcdef".ToCharArray();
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
            if (File.Exists(candidatePath))
                File.Delete(candidatePath);
            if (!string.IsNullOrEmpty(livePath) && File.Exists(livePath))
                File.Copy(livePath, candidatePath, overwrite: false);
        }

        public SlotStorageOperationResult PersistFile(string path)
        {
            try
            {
                using (var stream = new FileStream(
                           path,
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
            File.Copy(livePath, rollbackPath, overwrite: true);
            SlotStorageOperationResult persisted = PersistFile(rollbackPath);
            if (!persisted.Success)
                throw new IOException($"Rollback durability barrier failed: {persisted.Error}", persisted.Cause);

            string liveDigest = ComputeSha256(livePath);
            string rollbackDigest = ComputeSha256(rollbackPath);
            if (!StringComparer.Ordinal.Equals(liveDigest, rollbackDigest))
                throw new IOException("Rollback digest does not match the live slot.");

            return rollbackDigest;
        }

        public void ReplaceLiveWithBackup(string candidatePath, string livePath, string rollbackPath)
        {
            if (!Capabilities.SupportsAtomicReplace)
                throw new PlatformNotSupportedException(Capabilities.DisabledReason);

            EnsureParent(livePath);
            if (File.Exists(livePath))
            {
                if (File.Exists(rollbackPath))
                    File.Delete(rollbackPath);
                ReplaceExistingFile(candidatePath, livePath, rollbackPath);
            }
            else
            {
                File.Move(candidatePath, livePath);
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
                !File.Exists(rollbackPath) ||
                !StringComparer.Ordinal.Equals(ComputeSha256(rollbackPath), expectedSha256))
            {
                return false;
            }

            string restoreCandidate = livePath + ".restore." + Guid.NewGuid().ToString("N");
            try
            {
                EnsureParent(livePath);
                File.Copy(rollbackPath, restoreCandidate, overwrite: false);
                SlotStorageOperationResult persisted = persistFile(restoreCandidate);
                if (!persisted.Success)
                    return false;

                if (File.Exists(livePath))
                {
                    string failedLive = livePath + ".failed." + Guid.NewGuid().ToString("N");
                    ReplaceExistingFile(restoreCandidate, livePath, failedLive);
                }
                else
                {
                    File.Move(restoreCandidate, livePath);
                }

                persisted = persistFile(livePath);
                if (!persisted.Success)
                    return false;

                return StringComparer.Ordinal.Equals(ComputeSha256(livePath), expectedSha256);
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
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return MissingDigest;

            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(stream);
                char[] chars = new char[hash.Length * 2];
                for (int i = 0; i < hash.Length; i++)
                {
                    byte b = hash[i];
                    chars[i * 2] = HexDigits[b >> 4];
                    chars[i * 2 + 1] = HexDigits[b & 0x0F];
                }
                return new string(chars);
            }
        }

        public Stream OpenReadback(string path) =>
            File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);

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
            File.Copy(path, quarantine, overwrite: false);
            SlotStorageOperationResult persisted = PersistFile(quarantine);
            if (!persisted.Success)
                throw new IOException($"Quarantine durability barrier failed: {persisted.Error}", persisted.Cause);
            if (!StringComparer.Ordinal.Equals(ComputeSha256(path), ComputeSha256(quarantine)))
                throw new IOException("Quarantine digest verification failed.");

            return quarantine;
        }

        public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath)
        {
            if (string.IsNullOrEmpty(livePath))
                return Array.Empty<string>();

            string directory = Path.GetDirectoryName(livePath) ?? string.Empty;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return Array.Empty<string>();

            string fileName = Path.GetFileName(livePath);
            return Directory.GetFiles(directory, fileName + ".txn.*", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
        }

        public bool FileExists(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);

        public void DeleteFile(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                File.Delete(path);
        }

        private void ReplaceExistingFile(string source, string destination, string backup)
        {
            if (_isWindows)
            {
                File.Replace(source, destination, backup, ignoreMetadataErrors: true);
                return;
            }

            // On POSIX platforms, persist the verified rollback copy before atomic single-file replace.
            CreateVerifiedRollback(destination, backup);
            File.Replace(source, destination, null, ignoreMetadataErrors: true);
        }

        private static void EnsureParent(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
        }
    }
}
