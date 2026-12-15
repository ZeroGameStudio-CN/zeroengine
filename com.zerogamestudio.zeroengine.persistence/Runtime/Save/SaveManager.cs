using UnityEngine;
using ZeroEngine.Core;
using ZeroEngine.Persistence.Core;
using ZeroEngine.Utils;
using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZeroEngine.Save
{
    /// <summary>
    /// Save provider interface for implementing different backends.
    /// </summary>
    public interface ISaveProvider
    {
        void Save<T>(string key, T data, string fileName);
        T Load<T>(string key, T defaultValue, string fileName);
        bool Exists(string key, string fileName);
        void DeleteKey(string key, string fileName);
        void DeleteFile(string fileName);
        byte[] LoadBytes(string key, string fileName);
        void SaveBytes(string key, byte[] bytes, string fileName);
    }

    /// <summary>
    /// Pure JSON save provider - no external dependencies.
    /// Uses Unity's JsonUtility with wrapper for complex types, canonical path cache keys,
    /// atomic publish with verified .ze-bak backup rotation, and fail-safe transient I/O handling.
    /// </summary>
    public class JsonSaveProvider : ISaveProvider
    {
        public const string BackupSuffix = ".ze-bak";

        private enum FileReadStatus
        {
            Missing,
            Valid,
            Corrupt,
            TransientIoError
        }

        private readonly struct FileStamp : IEquatable<FileStamp>
        {
            public readonly bool Exists;
            public readonly long Length;
            public readonly long LastWriteTicksUtc;
            public readonly long CreationTicksUtc;

            public FileStamp(bool exists, long length, long lastWriteTicksUtc, long creationTicksUtc)
            {
                Exists = exists;
                Length = length;
                LastWriteTicksUtc = lastWriteTicksUtc;
                CreationTicksUtc = creationTicksUtc;
            }

            public bool Equals(FileStamp other) =>
                Exists == other.Exists &&
                Length == other.Length &&
                LastWriteTicksUtc == other.LastWriteTicksUtc &&
                CreationTicksUtc == other.CreationTicksUtc;

            public override bool Equals(object obj) => obj is FileStamp other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Exists.GetHashCode();
                    hash = (hash * 397) ^ Length.GetHashCode();
                    hash = (hash * 397) ^ LastWriteTicksUtc.GetHashCode();
                    hash = (hash * 397) ^ CreationTicksUtc.GetHashCode();
                    return hash;
                }
            }
        }

        private sealed class CacheEntry
        {
            public Dictionary<string, string> Values;
            public FileStamp PrimaryStamp;
            public FileStamp BackupStamp;
            public bool PrimaryValidOnDisk;
        }

        private static readonly object PathLocksSync = new object();
        private static readonly Dictionary<string, object> SharedPathLocks =
            new Dictionary<string, object>(VerifiedFileIO.PathComparer);

        private readonly object _instanceSync = new object();
        private readonly Dictionary<string, CacheEntry> _cache = new Dictionary<string, CacheEntry>(VerifiedFileIO.PathComparer);
        private readonly Dictionary<string, string> _quarantinedCorruptDigests = new Dictionary<string, string>(VerifiedFileIO.PathComparer);
        private readonly string _basePath;

        private static object GetPathLock(string canonicalPath)
        {
            lock (PathLocksSync)
            {
                if (!SharedPathLocks.TryGetValue(canonicalPath, out object gate))
                {
                    gate = new object();
                    SharedPathLocks[canonicalPath] = gate;
                }
                return gate;
            }
        }

        public JsonSaveProvider() : this(Application.persistentDataPath)
        {
        }

        public JsonSaveProvider(string basePath)
        {
            if (string.IsNullOrWhiteSpace(basePath))
                throw new ArgumentException("A save directory is required.", nameof(basePath));
            _basePath = Path.GetFullPath(basePath);
        }

        private string GetFilePath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentException("A save file name is required.", nameof(fileName));

            string normalized = fileName.Trim();
            if (IsReservedDerivedFileName(normalized))
            {
                throw new ArgumentException(
                    $"Save file name '{fileName}' uses a reserved internal suffix.",
                    nameof(fileName));
            }

            if (normalized.EndsWith(".es3", StringComparison.OrdinalIgnoreCase))
                normalized = normalized.Substring(0, normalized.Length - 4) + ".json";

            string fullPath = Path.GetFullPath(Path.Combine(_basePath, normalized));
            if (IsReservedDerivedFileName(Path.GetFileName(fullPath)))
            {
                throw new ArgumentException(
                    $"Save file name '{fileName}' resolves to a reserved internal suffix.",
                    nameof(fileName));
            }

            return fullPath;
        }

        private static bool IsReservedDerivedFileName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            return name.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith(".ze-lock", StringComparison.OrdinalIgnoreCase) ||
                   name.IndexOf(".tmp.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf(".quarantine.", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetBackupPath(string canonicalPath) => canonicalPath + BackupSuffix;

        private static FileStamp CaptureFileStamp(string path)
        {
            try
            {
                string accessPath = VerifiedFileIO.ToFileAccessPath(path);
                var info = new FileInfo(accessPath);
                if (!info.Exists)
                    return new FileStamp(false, 0L, 0L, 0L);

                return new FileStamp(
                    true,
                    info.Length,
                    info.LastWriteTimeUtc.Ticks,
                    info.CreationTimeUtc.Ticks);
            }
            catch
            {
                return new FileStamp(false, -1L, -1L, -1L);
            }
        }

        private static FileReadStatus TryReadValidatedFile(
            string path,
            out Dictionary<string, string> values,
            out string rawSha256,
            out Exception ioCause)
        {
            values = null;
            rawSha256 = null;
            ioCause = null;

            byte[] rawBytes;
            try
            {
                using var stream = new FileStream(
                    VerifiedFileIO.ToFileAccessPath(path),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                rawBytes = memory.ToArray();
            }
            catch (FileNotFoundException)
            {
                return FileReadStatus.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return FileReadStatus.Missing;
            }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex))
            {
                ioCause = ex;
                return FileReadStatus.TransientIoError;
            }
            catch (Exception ex)
            {
                ioCause = ex;
                return FileReadStatus.Corrupt;
            }

            using (var hashStream = new MemoryStream(rawBytes, writable: false))
                rawSha256 = VerifiedFileIO.ComputeSha256(hashStream);

            string json;
            try
            {
                json = Encoding.UTF8.GetString(rawBytes);
                if (json.Length > 0 && json[0] == '\uFEFF')
                    json = json.Substring(1);
            }
            catch
            {
                return FileReadStatus.Corrupt;
            }

            if (!TryParseStrictWrapper(json, out SaveFileWrapper wrapper))
                return FileReadStatus.Corrupt;

            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (SaveEntry entry in wrapper.entries)
            {
                if (entry == null || entry.key == null)
                    return FileReadStatus.Corrupt;
                dict[entry.key] = entry.value;
            }

            values = dict;
            return FileReadStatus.Valid;
        }

        private static bool TryParseStrictWrapper(string json, out SaveFileWrapper wrapper)
        {
            wrapper = null;
            if (string.IsNullOrWhiteSpace(json))
                return false;
            if (!HasTopLevelEntriesArray(json))
                return false;

            try
            {
                wrapper = JsonUtility.FromJson<SaveFileWrapper>(json);
            }
            catch
            {
                return false;
            }

            return wrapper != null && wrapper.entries != null;
        }

        /// <summary>
        /// Verifies that the JSON root object explicitly contains a top-level "entries" array
        /// so Unity's JsonUtility cannot silently accept "{}" or unrelated JSON objects.
        /// </summary>
        private static bool HasTopLevelEntriesArray(string json)
        {
            int i = 0;
            int len = json.Length;
            SkipWhitespace(json, ref i);
            if (i >= len || json[i] != '{')
                return false;

            int end = len - 1;
            while (end >= i && char.IsWhiteSpace(json[end]))
                end--;
            if (end <= i || json[end] != '}')
                return false;

            int depth = 0;
            bool inString = false;
            bool escaped = false;
            for (int pos = i; pos <= end; pos++)
            {
                char c = json[pos];
                if (inString)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (c == '\\')
                    {
                        escaped = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth < 0)
                        return false;
                }
                else if (c == '"')
                {
                    if (depth == 1)
                    {
                        int keyStart = pos + 1;
                        int keyEnd = FindStringEnd(json, keyStart, end);
                        if (keyEnd < 0)
                            return false;

                        string key = json.Substring(keyStart, keyEnd - keyStart);
                        int next = keyEnd + 1;
                        SkipWhitespace(json, ref next);
                        if (next <= end && json[next] == ':')
                        {
                            next++;
                            SkipWhitespace(json, ref next);
                            if (StringComparer.Ordinal.Equals(key, "entries") &&
                                next <= end &&
                                json[next] == '[')
                            {
                                return true;
                            }
                        }

                        pos = keyEnd;
                        continue;
                    }

                    inString = true;
                }
            }

            return false;
        }

        private static int FindStringEnd(string text, int startIndex, int maxIndex)
        {
            bool escaped = false;
            for (int i = startIndex; i <= maxIndex; i++)
            {
                char c = text[i];
                if (escaped)
                {
                    escaped = false;
                    continue;
                }
                if (c == '\\')
                {
                    escaped = true;
                    continue;
                }
                if (c == '"')
                    return i;
            }
            return -1;
        }

        private static void SkipWhitespace(string text, ref int index)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index]))
                index++;
        }

        private bool TryQuarantineCorruptPrimaryLocked(
            string canonicalPath,
            string corruptSha256,
            out string error)
        {
            error = null;
            lock (_instanceSync)
            {
                if (!string.IsNullOrEmpty(corruptSha256) &&
                    _quarantinedCorruptDigests.TryGetValue(canonicalPath, out string alreadyQuarantinedSha) &&
                    VerifiedFileIO.DigestEquals(alreadyQuarantinedSha, corruptSha256))
                {
                    return true;
                }
            }

            ZeroLog.Error(ZeroLog.Modules.Save, $"Corrupt JSON save detected at '{canonicalPath}'; quarantining primary and checking backup.");
            try
            {
                string accessPrimary = VerifiedFileIO.ToFileAccessPath(canonicalPath);
                if (!File.Exists(accessPrimary))
                    return true;

                string quarantinePath = canonicalPath + ".quarantine.corrupt." +
                                        DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "." +
                                        Guid.NewGuid().ToString("N").Substring(0, 8);
                File.Copy(accessPrimary, VerifiedFileIO.ToFileAccessPath(quarantinePath), overwrite: false);
                using (var fs = new FileStream(
                           VerifiedFileIO.ToFileAccessPath(quarantinePath),
                           FileMode.Open,
                           FileAccess.ReadWrite,
                           FileShare.Read,
                           4096,
                           FileOptions.WriteThrough))
                {
                    fs.Flush(flushToDisk: true);
                }

                string actualQuarantineSha = VerifiedFileIO.ComputeSha256OfFile(quarantinePath);
                if (!string.IsNullOrEmpty(corruptSha256) &&
                    !VerifiedFileIO.DigestEquals(actualQuarantineSha, corruptSha256))
                {
                    error = $"Corrupt primary quarantine digest verification failed for '{canonicalPath}'.";
                    return false;
                }

                DirectoryBarrierStatus dirStatus = AtomicFileOps.PersistDirectoryIfSupported(
                    Path.GetDirectoryName(quarantinePath),
                    out string dirErr,
                    out _);
                if (dirStatus == DirectoryBarrierStatus.Failed)
                {
                    error = $"Corrupt primary quarantine directory barrier failed: {dirErr}";
                    return false;
                }

                if (!string.IsNullOrEmpty(corruptSha256))
                {
                    lock (_instanceSync) { _quarantinedCorruptDigests[canonicalPath] = corruptSha256; }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to quarantine corrupt primary '{canonicalPath}': {ex.Message}";
                return false;
            }
        }

        private bool TryLoadStateLocked(
            string canonicalPath,
            out CacheEntry entry,
            out string error,
            bool forceDiskReload = false)
        {
            entry = null;
            error = null;

            string backupPath = GetBackupPath(canonicalPath);
            FileStamp currentPrimaryStamp = CaptureFileStamp(canonicalPath);
            FileStamp currentBackupStamp = CaptureFileStamp(backupPath);

            if (!forceDiskReload)
            {
                lock (_instanceSync)
                {
                    if (_cache.TryGetValue(canonicalPath, out CacheEntry cached) &&
                        cached.PrimaryStamp.Equals(currentPrimaryStamp) &&
                        cached.BackupStamp.Equals(currentBackupStamp))
                    {
                        entry = cached;
                        return true;
                    }
                }
            }

            FileReadStatus primaryStatus = TryReadValidatedFile(
                canonicalPath,
                out Dictionary<string, string> primaryValues,
                out string primarySha,
                out Exception primaryIoCause);

            if (primaryStatus == FileReadStatus.Valid)
            {
                entry = new CacheEntry
                {
                    Values = primaryValues,
                    PrimaryStamp = CaptureFileStamp(canonicalPath),
                    BackupStamp = CaptureFileStamp(backupPath),
                    PrimaryValidOnDisk = true
                };
                lock (_instanceSync) { _cache[canonicalPath] = entry; }
                return true;
            }

            if (primaryStatus == FileReadStatus.TransientIoError)
            {
                error = $"Transient I/O error reading '{canonicalPath}': {primaryIoCause?.Message}";
                ZeroLog.Error(ZeroLog.Modules.Save, error);
                return false;
            }

            if (primaryStatus == FileReadStatus.Corrupt)
            {
                if (!TryQuarantineCorruptPrimaryLocked(canonicalPath, primarySha, out string quarantineError))
                {
                    error = quarantineError;
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }
            }

            FileReadStatus backupStatus = TryReadValidatedFile(
                backupPath,
                out Dictionary<string, string> backupValues,
                out _,
                out Exception backupIoCause);

            if (backupStatus == FileReadStatus.Valid)
            {
                entry = new CacheEntry
                {
                    Values = backupValues,
                    PrimaryStamp = CaptureFileStamp(canonicalPath),
                    BackupStamp = CaptureFileStamp(backupPath),
                    PrimaryValidOnDisk = false
                };
                lock (_instanceSync) { _cache[canonicalPath] = entry; }
                return true;
            }

            if (backupStatus == FileReadStatus.TransientIoError)
            {
                error = $"Transient I/O error reading backup '{backupPath}': {backupIoCause?.Message}";
                ZeroLog.Error(ZeroLog.Modules.Save, error);
                return false;
            }

            // Fail closed on corrupt primary (or corrupt backup with missing primary) when no valid recovery source exists.
            // Never return an empty dictionary as valid or allow subsequent Save() to silently reset a corrupt file.
            if (primaryStatus == FileReadStatus.Corrupt || backupStatus == FileReadStatus.Corrupt)
            {
                lock (_instanceSync) { _cache.Remove(canonicalPath); }
                error = $"Corrupt JSON save at '{canonicalPath}' with no valid backup; refusing silent reset.";
                ZeroLog.Error(ZeroLog.Modules.Save, error);
                return false;
            }

            // Both primary and backup are cleanly missing: brand-new save file.
            entry = new CacheEntry
            {
                Values = new Dictionary<string, string>(StringComparer.Ordinal),
                PrimaryStamp = CaptureFileStamp(canonicalPath),
                BackupStamp = CaptureFileStamp(backupPath),
                PrimaryValidOnDisk = false
            };
            lock (_instanceSync) { _cache[canonicalPath] = entry; }
            return true;
        }

        private bool TryMutateAndPublish(
            string fileName,
            Func<Dictionary<string, string>, bool> mutate,
            out string error)
        {
            error = null;
            string canonicalPath;
            try
            {
                canonicalPath = GetFilePath(fileName);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            lock (GetPathLock(canonicalPath))
            {
                // Always reload fresh disk baseline under the shared canonical-path lock so
                // concurrent JsonSaveProvider instances never lose each other's updates.
                if (!TryLoadStateLocked(canonicalPath, out CacheEntry current, out error, forceDiskReload: true))
                    return false;

                var workingCopy = new Dictionary<string, string>(current.Values, StringComparer.Ordinal);
                if (!mutate(workingCopy))
                    return true;

                return TryPublishDictionaryLocked(canonicalPath, workingCopy, current.PrimaryValidOnDisk, out error);
            }
        }

        private bool TryPublishDictionaryLocked(
            string canonicalPath,
            Dictionary<string, string> nextValues,
            bool primaryValidOnDisk,
            out string error)
        {
            error = null;
            var wrapper = new SaveFileWrapper
            {
                entries = new List<SaveEntry>(nextValues.Count)
            };
            foreach (KeyValuePair<string, string> kvp in nextValues)
            {
                wrapper.entries.Add(new SaveEntry { key = kvp.Key, value = kvp.Value });
            }

            string json = JsonUtility.ToJson(wrapper, true);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            string expectedSha;
            using (var ms = new MemoryStream(bytes, writable: false))
                expectedSha = VerifiedFileIO.ComputeSha256(ms);

            string tempPath = canonicalPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                string dir = Path.GetDirectoryName(canonicalPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(dir));

                VerifiedFileIO.WriteDurable(tempPath, bytes, FileMode.CreateNew);

                FileReadStatus readbackStatus = TryReadValidatedFile(
                    tempPath,
                    out _,
                    out string readbackSha,
                    out Exception readbackIo);
                if (readbackStatus != FileReadStatus.Valid ||
                    !VerifiedFileIO.DigestEquals(readbackSha, expectedSha))
                {
                    error = readbackIo != null
                        ? $"Temp save readback I/O error for '{canonicalPath}': {readbackIo.Message}"
                        : $"Temp save readback validation failed for '{canonicalPath}'.";
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }

                // Never rotate a corrupt primary onto .ze-bak; only rotate when primary was verified valid.
                string backupTarget = primaryValidOnDisk ? GetBackupPath(canonicalPath) : null;
                AtomicReplaceOutcome outcome = AtomicFileOps.ReplaceWithOptionalBackup(
                    tempPath,
                    canonicalPath,
                    backup: backupTarget,
                    allowReplaceBackup: true,
                    expectedExistingBackupSha256: null,
                    ignoreMetadataErrors: true,
                    persistDirectory: true);
                if (outcome.DestinationReplaced)
                    tempPath = null;
                if (!outcome.Succeeded)
                {
                    error = $"Failed to atomically publish '{canonicalPath}': {outcome.Error}";
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }

                tempPath = null;
                lock (_instanceSync)
                {
                    _quarantinedCorruptDigests.Remove(canonicalPath);
                    _cache[canonicalPath] = new CacheEntry
                    {
                        Values = nextValues,
                        PrimaryStamp = CaptureFileStamp(canonicalPath),
                        BackupStamp = CaptureFileStamp(GetBackupPath(canonicalPath)),
                        PrimaryValidOnDisk = true
                    };
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to save '{canonicalPath}': {ex.Message}";
                ZeroLog.Error(ZeroLog.Modules.Save, error);
                return false;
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
                        // Never mask primary save error during temp cleanup.
                    }
                }
            }
        }

        public bool TrySave<T>(string key, T data, string fileName, out string error)
        {
            if (key == null)
            {
                error = "Save key cannot be null.";
                return false;
            }

            string json = SerializeValue(data);
            return TryMutateAndPublish(
                fileName,
                dict =>
                {
                    dict[key] = json;
                    return true;
                },
                out error);
        }

        public bool TryLoad<T>(string key, T defaultValue, string fileName, out T value, out string error)
        {
            value = defaultValue;
            error = null;
            if (key == null)
            {
                error = "Save key cannot be null.";
                return false;
            }

            string canonicalPath;
            try
            {
                canonicalPath = GetFilePath(fileName);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            lock (GetPathLock(canonicalPath))
            {
                if (!TryLoadStateLocked(canonicalPath, out CacheEntry entry, out error))
                    return false;

                if (entry.Values.TryGetValue(key, out string json))
                {
                    try
                    {
                        value = DeserializeValue<T>(json);
                        return true;
                    }
                    catch (Exception e)
                    {
                        error = $"Failed to deserialize key '{key}': {e.Message}";
                        ZeroLog.Warning(ZeroLog.Modules.Save, error);
                        return false;
                    }
                }

                return true;
            }
        }

        public bool TryDeleteKey(string key, string fileName, out string error)
        {
            if (key == null)
            {
                error = "Save key cannot be null.";
                return false;
            }

            return TryMutateAndPublish(
                fileName,
                dict => dict.Remove(key),
                out error);
        }

        public bool TryDeleteFile(string fileName, out string error)
        {
            error = null;
            string canonicalPath;
            try
            {
                canonicalPath = GetFilePath(fileName);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            lock (GetPathLock(canonicalPath))
            {
                lock (_instanceSync)
                {
                    _cache.Remove(canonicalPath);
                    _quarantinedCorruptDigests.Remove(canonicalPath);
                }

                // Delete backup FIRST and confirm directory durability barrier before deleting primary,
                // so a mid-delete failure or crash can never leave .ze-bak behind to resurrect deleted data.
                string backupPath = GetBackupPath(canonicalPath);
                if (!TryDeleteSinglePath(backupPath, out string backupErr))
                {
                    error = backupErr;
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }

                DirectoryBarrierStatus backupDirStatus = AtomicFileOps.PersistDirectoryIfSupported(
                    Path.GetDirectoryName(backupPath),
                    out string backupDirErr,
                    out _);
                if (backupDirStatus == DirectoryBarrierStatus.Failed)
                {
                    error = $"Directory durability barrier failed after deleting backup '{backupPath}': {backupDirErr}";
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }

                if (!TryDeleteSinglePath(canonicalPath, out string primaryErr))
                {
                    error = primaryErr;
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }

                DirectoryBarrierStatus dirStatus = AtomicFileOps.PersistDirectoryIfSupported(
                    Path.GetDirectoryName(canonicalPath),
                    out string dirErr,
                    out _);
                if (dirStatus == DirectoryBarrierStatus.Failed)
                {
                    error = $"Directory durability barrier failed after delete '{canonicalPath}': {dirErr}";
                    ZeroLog.Error(ZeroLog.Modules.Save, error);
                    return false;
                }

                return true;
            }
        }

        public bool TrySaveBytes(string key, byte[] bytes, string fileName, out string error)
        {
            if (key == null)
            {
                error = "Save key cannot be null.";
                return false;
            }

            string encoded = bytes == null ? string.Empty : Convert.ToBase64String(bytes);
            return TryMutateAndPublish(
                fileName,
                dict =>
                {
                    dict[key] = encoded;
                    return true;
                },
                out error);
        }

        public bool TryLoadBytes(string key, string fileName, out byte[] bytes, out string error)
        {
            bytes = null;
            error = null;
            if (key == null)
            {
                error = "Save key cannot be null.";
                return false;
            }

            string canonicalPath;
            try
            {
                canonicalPath = GetFilePath(fileName);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            lock (GetPathLock(canonicalPath))
            {
                if (!TryLoadStateLocked(canonicalPath, out CacheEntry entry, out error))
                    return false;

                if (entry.Values.TryGetValue(key, out string base64))
                {
                    try
                    {
                        bytes = Convert.FromBase64String(base64);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        error = $"Failed to decode bytes for key '{key}': {ex.Message}";
                        return false;
                    }
                }

                return true;
            }
        }

        private static bool TryDeleteSinglePath(string path, out string error)
        {
            error = null;
            try
            {
                VerifiedFileMutationStatus probe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    path,
                    out OsFileIdentity id,
                    out bool notFound,
                    out Exception probeTransient);
                if (notFound)
                    return true;
                if (probe == VerifiedFileMutationStatus.TransientUnavailable)
                {
                    error = $"Cannot verify state of '{path}' before delete: {probeTransient?.Message ?? "transient I/O error"}";
                    return false;
                }
                if (probe != VerifiedFileMutationStatus.Succeeded || !id.IsRegularFile)
                {
                    error = $"Refusing to delete non-regular or inaccessible path '{path}'.";
                    return false;
                }

                string accessPath = VerifiedFileIO.ToFileAccessPath(path);
                VerifiedFileIO.ExecuteWindowsTransientRetry(
                    () => File.Delete(accessPath),
                    canSafelyRetry: () =>
                    {
                        VerifiedFileMutationStatus cur = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                            path, out OsFileIdentity curId, out bool curMissing, out _);
                        return !curMissing && cur == VerifiedFileMutationStatus.Succeeded && curId.Equals(id);
                    });

                HandleBoundFileOps.TryGetFileIdentityNoFollow(path, out _, out bool missingAfter, out Exception afterTransient);
                if (!missingAfter)
                {
                    error = afterTransient != null
                        ? $"Could not confirm deletion of '{path}': {afterTransient.Message}"
                        : $"Path '{path}' still exists after delete.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to delete '{path}': {ex.Message}";
                return false;
            }
        }

        public void Save<T>(string key, T data, string fileName) =>
            TrySave(key, data, fileName, out _);

        public T Load<T>(string key, T defaultValue, string fileName)
        {
            TryLoad(key, defaultValue, fileName, out T value, out _);
            return value;
        }

        public bool Exists(string key, string fileName)
        {
            if (key == null)
                return false;

            string canonicalPath;
            try
            {
                canonicalPath = GetFilePath(fileName);
            }
            catch
            {
                return false;
            }

            lock (GetPathLock(canonicalPath))
            {
                if (!TryLoadStateLocked(canonicalPath, out CacheEntry entry, out _))
                    return false;
                return entry.Values.ContainsKey(key);
            }
        }

        public void DeleteKey(string key, string fileName) =>
            TryDeleteKey(key, fileName, out _);

        public void DeleteFile(string fileName) =>
            TryDeleteFile(fileName, out _);

        public byte[] LoadBytes(string key, string fileName)
        {
            TryLoadBytes(key, fileName, out byte[] bytes, out _);
            return bytes;
        }

        public void SaveBytes(string key, byte[] bytes, string fileName) =>
            TrySaveBytes(key, bytes, fileName, out _);

        // Serialization helpers
        private string SerializeValue<T>(T value)
        {
            if (value == null) return "null";

            if (value is Dictionary<string, object> objectDictionary)
                return SerializeObjectDictionary(objectDictionary);

            var type = typeof(T);

            // Handle primitives and strings directly
            if (type == typeof(string)) return value.ToString();
            if (type == typeof(int) || type == typeof(float) || type == typeof(double) ||
                type == typeof(bool) || type == typeof(long))
            {
                return value.ToString();
            }

            // Use JsonUtility for complex types
            // Wrap in container for non-serializable root types
            var wrapper = new ValueWrapper<T> { value = value };
            return JsonUtility.ToJson(wrapper);
        }

        private T DeserializeValue<T>(string json)
        {
            if (string.IsNullOrEmpty(json) || json == "null")
                return default;

            var type = typeof(T);

            if (type == typeof(Dictionary<string, object>))
                return (T)(object)DeserializeObjectDictionary(json);

            // Handle primitives
            if (type == typeof(string)) return (T)(object)json;
            if (type == typeof(int)) return (T)(object)int.Parse(json);
            if (type == typeof(float)) return (T)(object)float.Parse(json);
            if (type == typeof(double)) return (T)(object)double.Parse(json);
            if (type == typeof(bool)) return (T)(object)bool.Parse(json);
            if (type == typeof(long)) return (T)(object)long.Parse(json);

            // Complex types
            var wrapper = JsonUtility.FromJson<ValueWrapper<T>>(json);
            return wrapper.value;
        }

        private string SerializeObjectDictionary(Dictionary<string, object> values)
        {
            var wrapper = new ObjectDictionaryWrapper
            {
                entries = new List<ObjectDictionaryEntry>()
            };

            foreach (var kvp in values)
            {
                var entry = new ObjectDictionaryEntry { key = kvp.Key };
                if (kvp.Value != null)
                {
                    var valueType = kvp.Value.GetType();
                    entry.typeName = valueType.AssemblyQualifiedName;
                    entry.value = SerializeBoxedValue(kvp.Value, valueType);
                }

                wrapper.entries.Add(entry);
            }

            return JsonUtility.ToJson(wrapper);
        }

        private Dictionary<string, object> DeserializeObjectDictionary(string json)
        {
            var result = new Dictionary<string, object>();
            var wrapper = JsonUtility.FromJson<ObjectDictionaryWrapper>(json);
            if (wrapper?.entries == null)
                return result;

            foreach (var entry in wrapper.entries)
            {
                if (string.IsNullOrEmpty(entry.key))
                    continue;

                if (string.IsNullOrEmpty(entry.typeName))
                {
                    result[entry.key] = null;
                    continue;
                }

                var valueType = Type.GetType(entry.typeName);
                if (valueType == null)
                {
                    ZeroLog.Warning(ZeroLog.Modules.Save, $"Failed to resolve save data type '{entry.typeName}' for key '{entry.key}'.");
                    continue;
                }

                result[entry.key] = DeserializeBoxedValue(entry.value, valueType);
            }

            return result;
        }

        private string SerializeBoxedValue(object value, Type type)
        {
            if (type == typeof(string)) return value.ToString();
            if (type == typeof(int) || type == typeof(float) || type == typeof(double) ||
                type == typeof(bool) || type == typeof(long))
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            return JsonUtility.ToJson(value);
        }

        private object DeserializeBoxedValue(string value, Type type)
        {
            if (type == typeof(string)) return value;
            if (type == typeof(int)) return int.Parse(value, CultureInfo.InvariantCulture);
            if (type == typeof(float)) return float.Parse(value, CultureInfo.InvariantCulture);
            if (type == typeof(double)) return double.Parse(value, CultureInfo.InvariantCulture);
            if (type == typeof(bool)) return bool.Parse(value);
            if (type == typeof(long)) return long.Parse(value, CultureInfo.InvariantCulture);

            return JsonUtility.FromJson(value, type);
        }

        [Serializable]
        private class SaveFileWrapper
        {
            public List<SaveEntry> entries;
        }

        [Serializable]
        private class SaveEntry
        {
            public string key;
            public string value;
        }

        [Serializable]
        private class ValueWrapper<T>
        {
            public T value;
        }

        [Serializable]
        private class ObjectDictionaryWrapper
        {
            public List<ObjectDictionaryEntry> entries;
        }

        [Serializable]
        private class ObjectDictionaryEntry
        {
            public string key;
            public string typeName;
            public string value;
        }
    }

#if ES3
    /// <summary>
    /// ES3 save provider wrapper.
    /// </summary>
    public class ES3SaveProvider : ISaveProvider
    {
        private const string BackendType = "ZeroEngine.Save.Es3ProviderBackend, ZeroEngine.Persistence.ES3";
        private readonly ISaveProvider _backend = (ISaveProvider)Activator.CreateInstance(
            Type.GetType(BackendType, throwOnError: true));

        public void Save<T>(string key, T data, string fileName) => _backend.Save(key, data, fileName);
        public T Load<T>(string key, T defaultValue, string fileName) => _backend.Load(key, defaultValue, fileName);
        public bool Exists(string key, string fileName) => _backend.Exists(key, fileName);
        public void DeleteKey(string key, string fileName) => _backend.DeleteKey(key, fileName);
        public void DeleteFile(string fileName) => _backend.DeleteFile(fileName);
        public byte[] LoadBytes(string key, string fileName) => _backend.LoadBytes(key, fileName);
        public void SaveBytes(string key, byte[] bytes, string fileName) => _backend.SaveBytes(key, bytes, fileName);
    }
#endif

    public class SaveManager : Singleton<SaveManager>
    {
        public const string DefaultSaveFile = "SaveData.es3";
        public const string SettingsFile = "Settings.es3";
        public const string GlobalDataFile = "GlobalData.es3";

        private ISaveProvider _provider;

        /// <summary>
        /// The active save provider. Auto-selects ES3 if available, otherwise JSON.
        /// </summary>
        public ISaveProvider Provider
        {
            get
            {
                if (_provider == null)
                {
#if ES3
                    _provider = new ES3SaveProvider();
                    ZeroLog.Info(ZeroLog.Modules.Save, "Using ES3 provider.");
#else
                    _provider = new JsonSaveProvider();
                    ZeroLog.Info(ZeroLog.Modules.Save, "Using JSON provider (ES3 not available).");
#endif
                }
                return _provider;
            }
            set => _provider = value;
        }

        /// <summary>
        /// Force use JSON provider even if ES3 is available.
        /// </summary>
        public void UseJsonProvider()
        {
            _provider = new JsonSaveProvider();
        }

        /// <summary>
        /// Save data to key.
        /// </summary>
        public void Save<T>(string key, T data, string fileName = DefaultSaveFile)
        {
            Provider.Save(key, data, fileName);
        }

        /// <summary>
        /// Load data from key.
        /// </summary>
        public T Load<T>(string key, T defaultValue = default, string fileName = DefaultSaveFile)
        {
            return Provider.Load(key, defaultValue, fileName);
        }

        /// <summary>
        /// Check if key exists.
        /// </summary>
        public bool Exists(string key, string fileName = DefaultSaveFile)
        {
            return Provider.Exists(key, fileName);
        }

        /// <summary>
        /// Delete specific key.
        /// </summary>
        public void DeleteKey(string key, string fileName = DefaultSaveFile)
        {
            Provider.DeleteKey(key, fileName);
        }

        /// <summary>
        /// Delete entire file.
        /// </summary>
        public void DeleteFile(string fileName = DefaultSaveFile)
        {
            Provider.DeleteFile(fileName);
        }

        public byte[] LoadImage(string key, string fileName = DefaultSaveFile)
        {
            return Provider.LoadBytes(key, fileName);
        }

        public void SaveImage(string key, byte[] bytes, string fileName = DefaultSaveFile)
        {
            Provider.SaveBytes(key, bytes, fileName);
        }
    }
}
