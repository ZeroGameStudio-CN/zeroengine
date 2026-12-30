using System;
using System.IO;
using System.Text.RegularExpressions;

namespace ZeroEngine.Build
{
    /// <summary>
    /// Fail-closed storage directory and preference-key isolation helpers driven by
    /// <see cref="BuildEditionProfile.StorageNamespace"/>. Prevents demo/preview editions
    /// from reading or clobbering production user save data and rejects redirected directories.
    /// </summary>
    public static class BuildStorageIsolation
    {
        public const string DefaultContainerFolderName = "Editions";
        public const string DefaultPreferencePrefix = "ZE.Edition";

        private static readonly Regex SafeSegmentPattern =
            new Regex("^[a-z0-9]+(?:[-_][a-z0-9]+)*$", RegexOptions.CultureInvariant);

        public static bool IsValidStorageNamespace(string storageNamespace)
        {
            return !string.IsNullOrWhiteSpace(storageNamespace)
                && storageNamespace.Length <= 64
                && SafeSegmentPattern.IsMatch(storageNamespace);
        }

        public static bool TryResolveIsolatedDirectory(
            string persistentRoot,
            BuildEditionProfile edition,
            out string directory,
            string containerFolderName = DefaultContainerFolderName)
        {
            if (edition == null)
            {
                directory = null;
                return false;
            }

            if (edition.HasInvalidStorageNamespace)
            {
                throw new InvalidOperationException(
                    "Build edition storage namespace is invalid; falling back to default user storage is forbidden.");
            }

            if (string.IsNullOrEmpty(edition.StorageNamespace))
            {
                directory = null;
                return false;
            }

            directory = ResolveIsolatedDirectory(persistentRoot, edition.StorageNamespace, containerFolderName);
            return true;
        }

        public static bool TryGetCurrentStorageDirectory(
            string persistentRoot,
            out string directory,
            string containerFolderName = DefaultContainerFolderName)
        {
            return TryResolveIsolatedDirectory(persistentRoot, BuildDistribution.Edition, out directory, containerFolderName);
        }

        public static string ResolveIsolatedDirectory(
            string persistentRoot,
            string storageNamespace,
            string containerFolderName = DefaultContainerFolderName)
        {
            if (string.IsNullOrWhiteSpace(persistentRoot) || !Path.IsPathRooted(persistentRoot))
                throw new ArgumentException("An absolute persistent storage root is required.", nameof(persistentRoot));

            if (!IsValidStorageNamespace(storageNamespace))
                throw new ArgumentException("Storage namespace must be one safe lowercase path segment (1-64 chars).", nameof(storageNamespace));

            string safeContainer = string.IsNullOrWhiteSpace(containerFolderName)
                ? DefaultContainerFolderName
                : containerFolderName.Trim();
            if (safeContainer.Contains("..")
                || safeContainer.IndexOfAny(new[] { '/', '\\', ':', '\r', '\n' }) >= 0)
            {
                throw new ArgumentException("Container folder name must be a single path segment.", nameof(containerFolderName));
            }

            return Path.Combine(Path.GetFullPath(persistentRoot), safeContainer, storageNamespace);
        }

        /// <summary>
        /// Ensures an isolated storage directory exists, is not a symlink/junction reparse point
        /// (checked before and after creation), and is writable via an auto-deleted probe file.
        /// </summary>
        public static void EnsureOwnedWritableDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory))
                throw new ArgumentException("An absolute directory path is required.", nameof(directory));

            string fullDir = Path.GetFullPath(directory);
            string parent = Path.GetDirectoryName(fullDir);
            RejectReparsePoint(parent);
            RejectReparsePoint(fullDir);

            Directory.CreateDirectory(fullDir);

            RejectReparsePoint(parent);
            RejectReparsePoint(fullDir);

            string probePath = Path.Combine(fullDir, $".write-probe-{Guid.NewGuid():N}");
            using (var probe = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                1,
                FileOptions.DeleteOnClose))
            {
                probe.Flush();
            }
        }

        public static string QualifyPreferenceKey(
            string originalKey,
            BuildEditionProfile edition,
            string appPrefix = DefaultPreferencePrefix)
        {
            if (string.IsNullOrEmpty(originalKey))
                throw new ArgumentException("A preference key is required.", nameof(originalKey));

            if (edition == null)
                return originalKey;

            if (edition.HasInvalidStorageNamespace)
            {
                throw new InvalidOperationException(
                    "Build edition storage namespace is invalid; falling back to unisolated preference keys is forbidden.");
            }

            if (string.IsNullOrEmpty(edition.StorageNamespace))
                return originalKey;

            string prefix = string.IsNullOrWhiteSpace(appPrefix) ? DefaultPreferencePrefix : appPrefix.Trim();
            return $"{prefix}.{edition.StorageNamespace}.{originalKey}";
        }

        public static string GetCurrentPreferenceKey(
            string originalKey,
            string appPrefix = DefaultPreferencePrefix)
        {
            return QualifyPreferenceKey(originalKey, BuildDistribution.Edition, appPrefix);
        }

        private static void RejectReparsePoint(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            if ((Directory.Exists(path) || File.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Isolated build storage cannot use a redirected directory: '{path}'.");
            }
        }
    }
}
