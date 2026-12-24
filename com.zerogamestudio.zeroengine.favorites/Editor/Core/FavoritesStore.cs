using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Favorites.Editor
{
    internal enum StorageReadStatus
    {
        Missing = 0,
        Ok = 1,
        ReadError = 2,
        Corrupt = 3
    }

    internal sealed class FavoritesStorage
    {
        [Serializable]
        private sealed class DocumentHeader
        {
            // Keep an absent version distinguishable from the models' v1 field initializers.
            public int schemaVersion = 0;
        }

        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly TimeSpan MutexAcquireTimeout = TimeSpan.FromSeconds(2);
        private readonly object _instanceSync = new();
        private byte[] _originalBytes;

        internal FavoritesStorage(string storagePath)
        {
            StoragePath = storagePath;
        }

        internal string StoragePath { get; }

        internal static string WorkspacePath(string name)
        {
            return Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserSettings", "ZeroEngine", name);
        }

        internal static T Parse<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            json = json.Trim();
            if (json[0] != '{' || json[json.Length - 1] != '}')
                return null;

            try
            {
                var header = JsonUtility.FromJson<DocumentHeader>(json);
                if (header == null || header.schemaVersion < 1)
                    return null;
                return JsonUtility.FromJson<T>(json);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        internal T Read<T>() where T : class, new()
        {
            return ReadDetailed<T>(out _);
        }

        internal T ReadDetailed<T>(out StorageReadStatus status) where T : class, new()
        {
            lock (_instanceSync)
            {
                _originalBytes = null;
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    string fullPath = Path.GetFullPath(StoragePath);
                    mutex = CreatePathMutex(fullPath);
                    try
                    {
                        acquired = mutex.WaitOne(MutexAcquireTimeout);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }

                    if (!acquired)
                    {
                        status = StorageReadStatus.ReadError;
                        return null;
                    }

                    if (Directory.Exists(fullPath))
                    {
                        status = StorageReadStatus.ReadError;
                        return null;
                    }

                    if (!File.Exists(fullPath))
                    {
                        status = StorageReadStatus.Missing;
                        return new T();
                    }

                    return ReadFile<T>(fullPath, out _originalBytes, out status);
                }
                catch (Exception exception) when (IsStorageError(exception))
                {
                    status = StorageReadStatus.ReadError;
                    return null;
                }
                finally
                {
                    if (acquired)
                        mutex?.ReleaseMutex();
                    mutex?.Dispose();
                }
            }
        }

        internal T ReadBackup<T>() where T : class
        {
            if (!File.Exists(StoragePath + ".bak"))
                return null;
            return ReadFile<T>(StoragePath + ".bak", out _, out _);
        }

        private static T ReadFile<T>(string path, out byte[] bytes, out StorageReadStatus status) where T : class
        {
            bytes = null;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception exception) when (IsStorageError(exception))
            {
                status = StorageReadStatus.ReadError;
                return null;
            }

            try
            {
                var parsed = Parse<T>(Utf8.GetString(bytes).TrimStart('\uFEFF'));
                if (parsed == null)
                {
                    status = StorageReadStatus.Corrupt;
                    return null;
                }

                status = StorageReadStatus.Ok;
                return parsed;
            }
            catch (ArgumentException)
            {
                status = StorageReadStatus.Corrupt;
                return null;
            }
        }

        internal static Mutex CreatePathMutex(string storagePath)
        {
            string normalized = Path.GetFullPath(storagePath).ToLowerInvariant();
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            var sb = new StringBuilder("ZeroEngine.Favorites.", 21 + 32);
            for (int i = 0; i < 16; i++)
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return new Mutex(false, sb.ToString());
        }

        internal bool MatchesDiskBaseline()
        {
            lock (_instanceSync)
            {
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    string fullPath = Path.GetFullPath(StoragePath);
                    mutex = CreatePathMutex(fullPath);
                    try
                    {
                        acquired = mutex.WaitOne(MutexAcquireTimeout);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }

                    if (!acquired)
                        return false;

                    if (_originalBytes == null)
                        return !File.Exists(fullPath) && !Directory.Exists(fullPath);

                    return File.Exists(fullPath) && File.ReadAllBytes(fullPath).SequenceEqual(_originalBytes);
                }
                catch (Exception exception) when (IsStorageError(exception))
                {
                    return false;
                }
                finally
                {
                    if (acquired)
                        mutex?.ReleaseMutex();
                    mutex?.Dispose();
                }
            }
        }

        internal bool TryWrite(object document, string backupPath = null)
        {
            lock (_instanceSync)
            {
                string tempPath = StoragePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    string fullPath = Path.GetFullPath(StoragePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                    try
                    {
                        byte[] bytes = Utf8.GetBytes(JsonUtility.ToJson(document, true));
                        File.WriteAllBytes(tempPath, bytes);

                        // Serialize cooperative writers sharing the same storage path across compare + replace.
                        using var mutex = CreatePathMutex(fullPath);
                        bool acquired = false;
                        try
                        {
                            try
                            {
                                acquired = mutex.WaitOne(MutexAcquireTimeout);
                            }
                            catch (AbandonedMutexException)
                            {
                                acquired = true;
                            }

                            if (!acquired)
                                return false;

                            if (_originalBytes == null)
                            {
                                // Refuse to overwrite a file that appeared since the initial read.
                                if (File.Exists(StoragePath))
                                    return false;
                                File.Move(tempPath, StoragePath);
                            }
                            else
                            {
                                // A different writer may have modified or upgraded the document since we loaded it.
                                if (!File.Exists(StoragePath) || !File.ReadAllBytes(StoragePath).SequenceEqual(_originalBytes))
                                    return false;
                                File.Replace(tempPath, StoragePath, backupPath ?? StoragePath + ".bak");
                            }

                            _originalBytes = bytes;
                            return true;
                        }
                        finally
                        {
                            if (acquired)
                                mutex.ReleaseMutex();
                        }
                    }
                    finally
                    {
                        if (File.Exists(tempPath))
                            File.Delete(tempPath);
                    }
                }
                catch (Exception exception) when (IsStorageError(exception))
                {
                    return false;
                }
            }
        }

        private static bool IsStorageError(Exception exception)
        {
            return exception is IOException || exception is UnauthorizedAccessException ||
                   exception is ArgumentException || exception is NotSupportedException ||
                   exception is System.Security.SecurityException;
        }
    }

    public sealed class FavoritesStore
    {
        public const int CurrentSchemaVersion = 1;

        private static FavoritesStore _shared;
        private readonly object _sync = new();
        private readonly FavoritesStorage _storage;
        private FavoritesDocument _document;
        private bool _canReset;
        private long _documentVersion;

        public static FavoritesStore Shared =>
            _shared ??= new FavoritesStore(FavoritesStorage.WorkspacePath("Favorites.json"));

        public FavoritesStore(string storagePath)
        {
            _storage = new FavoritesStorage(storagePath);
            lock (_sync)
                LoadLocked();
        }

        public event Action Changed;
        public event Action StateRefreshed;
        public string StoragePath => _storage.StoragePath;
        public FavoritesStoreHealth Health
        {
            get
            {
                lock (_sync) return _health;
            }
        }
        private FavoritesStoreHealth _health;

        public IReadOnlyList<FavoriteGroup> Groups
        {
            get
            {
                lock (_sync) return new List<FavoriteGroup>(_document.groups);
            }
        }

        public IReadOnlyList<FavoriteEntry> Entries
        {
            get
            {
                lock (_sync) return new List<FavoriteEntry>(_document.entries);
            }
        }

        public void Reload()
        {
            lock (_sync)
                LoadLocked();
            Changed?.Invoke();
        }

        private void LoadLocked()
        {
            _documentVersion++;
            _canReset = false;
            _health = new FavoritesStoreHealth(true, false, string.Empty, canReset: false);
            _document = new FavoritesDocument();
            var document = _storage.ReadDetailed<FavoritesDocument>(out var readStatus);

            if (readStatus == StorageReadStatus.ReadError)
            {
                var backup = _storage.ReadBackup<FavoritesDocument>();
                bool hasBackup = IsValid(backup);
                _health = new FavoritesStoreHealth(
                    false,
                    hasBackup,
                    "无法读取收藏文件（可能被占用、路径为目录或无访问权限），已进入只读保护模式。",
                    canReset: false);
                if (!hasBackup)
                    return;
                document = backup;
            }
            else if (readStatus == StorageReadStatus.Ok && document != null && document.schemaVersion > CurrentSchemaVersion)
            {
                _health = new FavoritesStoreHealth(false, false, "收藏文件由更高版本创建，已进入只读保护模式。", canReset: false);
                return;
            }
            else if (readStatus == StorageReadStatus.Corrupt || !IsValid(document))
            {
                _canReset = true;
                var backup = _storage.ReadBackup<FavoritesDocument>();
                bool hasBackup = IsValid(backup);
                _health = new FavoritesStoreHealth(false, hasBackup, "收藏文件格式损坏，已进入只读保护模式以避免覆盖原数据。", canReset: true);
                if (!hasBackup)
                    return;
                document = backup;
            }

            _document = document;
            _document.groups = document.groups.OrderBy(group => group.order).ThenBy(group => group.createdUtcTicks).ToList();
            _document.entries = document.entries.OrderBy(entry => entry.order).ThenBy(entry => entry.addedUtcTicks).ToList();
            for (int i = 0; i < _document.entries.Count; i++)
                _document.entries[i].groupIds ??= new List<string>();
        }

        private static bool IsValid(FavoritesDocument document)
        {
            if (document == null || document.schemaVersion != CurrentSchemaVersion ||
                document.groups == null || document.entries == null)
                return false;

            var groupIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < document.groups.Count; i++)
            {
                var g = document.groups[i];
                if (g == null || string.IsNullOrWhiteSpace(g.id) || !groupIds.Add(g.id))
                    return false;
            }

            var entryIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < document.entries.Count; i++)
            {
                var e = document.entries[i];
                if (e == null || string.IsNullOrWhiteSpace(e.id) || !entryIds.Add(e.id))
                    return false;
            }

            return true;
        }

        public bool ResetCorruptedStorage()
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool result;
            lock (_sync)
            {
                if (!_canReset)
                    return false;

                string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
                var clean = new FavoritesDocument();
                if (!_storage.TryWrite(clean, StoragePath + ".corrupt-" + timestamp + ".json"))
                {
                    LoadLocked();
                    notifyRefreshed = true;
                    result = false;
                }
                else
                {
                    _documentVersion++;
                    _document = clean;
                    _canReset = false;
                    _health = new FavoritesStoreHealth(true, false, string.Empty);
                    notifyChanged = true;
                    result = true;
                }
            }

            if (notifyChanged) Changed?.Invoke();
            if (notifyRefreshed) StateRefreshed?.Invoke();
            return result;
        }

        private bool SaveLocked(out bool notifyChanged, out bool notifyRefreshed)
        {
            notifyChanged = false;
            notifyRefreshed = false;
            if (!_health.CanWrite)
                return false;

            if (!_storage.TryWrite(_document))
            {
                // Undo the in-memory mutation if the replacement did not reach disk.
                LoadLocked();
                if (_health.CanWrite)
                    _health = new FavoritesStoreHealth(true, false, "无法保存收藏，已重新读取磁盘内容。");
                notifyRefreshed = true;
                return false;
            }

            _documentVersion++;
            _health = new FavoritesStoreHealth(true, false, string.Empty);
            notifyChanged = true;
            return true;
        }

        private void RaiseNotifications(bool notifyChanged, bool notifyRefreshed)
        {
            if (notifyChanged) Changed?.Invoke();
            if (notifyRefreshed) StateRefreshed?.Invoke();
        }

        public FavoriteGroup GetGroup(string groupId)
        {
            lock (_sync) return GetGroupLocked(groupId);
        }

        private FavoriteGroup GetGroupLocked(string groupId)
        {
            return string.IsNullOrEmpty(groupId) ? null : _document.groups.Find(group => group.id == groupId);
        }

        public FavoriteEntry GetEntry(string entryId)
        {
            lock (_sync) return GetEntryLocked(entryId);
        }

        private FavoriteEntry GetEntryLocked(string entryId)
        {
            return string.IsNullOrEmpty(entryId) ? null : _document.entries.Find(entry => entry.id == entryId);
        }

        public FavoriteEntry FindEntryByIdentity(string guid, long localFileId)
        {
            lock (_sync) return FindEntryByIdentityLocked(guid, localFileId);
        }

        private FavoriteEntry FindEntryByIdentityLocked(string guid, long localFileId)
        {
            if (string.IsNullOrWhiteSpace(guid))
                return null;
            return _document.entries.Find(entry => entry.localFileId == localFileId &&
                string.Equals(entry.guid, guid, StringComparison.OrdinalIgnoreCase));
        }

        public FavoriteEntry FindMainEntryByGuid(string guid)
        {
            lock (_sync) return FindMainEntryByGuidLocked(guid);
        }

        private FavoriteEntry FindMainEntryByGuidLocked(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid))
                return null;

            bool hasAnyGuidMatch = false;
            for (int i = 0; i < _document.entries.Count; i++)
            {
                var entry = _document.entries[i];
                if (!string.Equals(entry.guid, guid, StringComparison.OrdinalIgnoreCase))
                    continue;
                // Support legacy or folder records stored with localFileId == 0.
                if (entry.localFileId == 0)
                    return entry;
                hasAnyGuidMatch = true;
            }

            // Fast zero-load exit: never call AssetDatabase/LoadMainAssetAtPath for un-favorited GUIDs.
            if (!hasAnyGuidMatch)
                return null;

            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path))
                return null;

            // Resolve only the verified main asset identity so sub-assets in the same file never match.
            if (AssetIdentityUtility.TryCaptureFromPath(path, out string actualGuid, out long mainLocalFileId,
                    out _, out _, out _, out _) &&
                string.Equals(actualGuid, guid, StringComparison.OrdinalIgnoreCase) &&
                mainLocalFileId != 0)
            {
                return FindEntryByIdentityLocked(actualGuid, mainLocalFileId);
            }

            return null;
        }

        public bool IsAssetFavorited(string guid, long localFileId = 0)
        {
            lock (_sync)
            {
                if (localFileId == 0)
                    return FindMainEntryByGuidLocked(guid) != null;

                if (FindEntryByIdentityLocked(guid, localFileId) != null)
                    return true;

                // If only a legacy zero-ID entry exists, treat the verified main asset's real localFileId as favorited too.
                if (FindEntryByIdentityLocked(guid, 0) == null)
                    return false;

                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                return !string.IsNullOrEmpty(path) &&
                       AssetIdentityUtility.TryCaptureFromPath(path, out string actualGuid, out long mainLocalFileId,
                           out _, out _, out _, out _) &&
                       mainLocalFileId == localFileId &&
                       string.Equals(actualGuid, guid, StringComparison.OrdinalIgnoreCase);
            }
        }

        private FavoriteEntry FindMatchingMainOrExactEntryLocked(string guid, long localFileId)
        {
            var exact = FindEntryByIdentityLocked(guid, localFileId);
            if (exact != null)
                return exact;

            if (localFileId == 0)
                return FindMainEntryByGuidLocked(guid);

            // Only merge against a legacy zero-ID record when verified to be this GUID's main asset.
            var legacy = FindEntryByIdentityLocked(guid, 0);
            if (legacy == null)
                return null;

            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
            if (!string.IsNullOrEmpty(path) &&
                AssetIdentityUtility.TryCaptureFromPath(path, out string actualGuid, out long mainLocalFileId,
                    out _, out _, out _, out _) &&
                mainLocalFileId == localFileId &&
                string.Equals(actualGuid, guid, StringComparison.OrdinalIgnoreCase))
            {
                return legacy;
            }

            return null;
        }

        public bool IsPathFavorited(string assetPath)
        {
            if (!AssetIdentityUtility.TryCaptureFromPath(assetPath, out string guid, out long localFileId,
                    out _, out _, out _, out _, out bool isMainAsset))
                return false;

            lock (_sync) return FindEntryForCaptureLocked(guid, localFileId, isMainAsset) != null;
        }

        private FavoriteEntry FindEntryForCaptureLocked(string guid, long localFileId, bool isMainAsset)
        {
            var exact = FindEntryByIdentityLocked(guid, localFileId);
            if (exact != null)
                return exact;
            return isMainAsset && localFileId != 0 ? FindEntryByIdentityLocked(guid, 0) : null;
        }

        public IReadOnlyList<FavoriteEntry> GetEntriesInGroup(string groupId)
        {
            lock (_sync)
            {
                if (string.IsNullOrEmpty(groupId))
                {
                    var validIds = new HashSet<string>(_document.groups.Select(group => group.id));
                    return _document.entries.FindAll(entry => !entry.groupIds.Exists(validIds.Contains));
                }
                if (GetGroupLocked(groupId) == null)
                    return Array.Empty<FavoriteEntry>();
                return _document.entries.FindAll(entry => entry.groupIds.Contains(groupId));
            }
        }

        public IReadOnlyList<string> GetGroupNamesForEntry(FavoriteEntry entry)
        {
            if (entry?.groupIds == null)
                return Array.Empty<string>();
            lock (_sync)
                return _document.groups.Where(group => entry.groupIds.Contains(group.id)).Select(group => group.name).ToArray();
        }

        public FavoriteGroup CreateGroup(string name, FavoriteColorTag color = FavoriteColorTag.Slate)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            FavoriteGroup result = null;
            lock (_sync)
            {
                if (_health.CanWrite && !string.IsNullOrWhiteSpace(name))
                {
                    var group = AppendGroupLocked(name, color, false);
                    if (SaveLocked(out notifyChanged, out notifyRefreshed))
                        result = group;
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return result;
        }

        private FavoriteGroup AppendGroupLocked(string name, FavoriteColorTag color, bool collapsed)
        {
            var group = new FavoriteGroup
            {
                id = Guid.NewGuid().ToString("N"),
                name = name.Trim(),
                color = color,
                collapsed = collapsed,
                order = _document.groups.Count == 0 ? 0 : _document.groups[_document.groups.Count - 1].order + 1,
                createdUtcTicks = DateTime.UtcNow.Ticks
            };
            _document.groups.Add(group);
            return group;
        }

        private bool SetValueLocked<T>(ref T field, T value, out bool notifyChanged, out bool notifyRefreshed)
        {
            notifyChanged = false;
            notifyRefreshed = false;
            if (!_health.CanWrite || EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            return SaveLocked(out notifyChanged, out notifyRefreshed);
        }

        public bool RenameGroup(string groupId, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
                return false;
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                ok = group != null && SetValueLocked(ref group.name, newName.Trim(), out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool SetGroupColor(string groupId, FavoriteColorTag color)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                ok = group != null && SetValueLocked(ref group.color, color, out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool UpdateGroup(string groupId, string newName, FavoriteColorTag color)
        {
            if (string.IsNullOrWhiteSpace(newName))
                return false;
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                if (_health.CanWrite && group != null)
                {
                    string trimmed = newName.Trim();
                    if (group.name != trimmed || group.color != color)
                    {
                        group.name = trimmed;
                        group.color = color;
                        ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool TryPatchGroup(
            string groupId,
            string expectedName,
            FavoriteColorTag expectedColor,
            string newName,
            FavoriteColorTag newColor)
        {
            if (string.IsNullOrWhiteSpace(newName))
                return false;
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                if (_health.CanWrite && group != null)
                {
                    string normExpected = expectedName?.Trim() ?? string.Empty;
                    string normNew = newName.Trim();
                    bool nameChanged = normNew != normExpected;
                    bool colorChanged = newColor != expectedColor;
                    if ((nameChanged || colorChanged) &&
                        (!nameChanged || group.name == normExpected) &&
                        (!colorChanged || group.color == expectedColor))
                    {
                        if (nameChanged) group.name = normNew;
                        if (colorChanged) group.color = newColor;
                        ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool SetGroupCollapsed(string groupId, bool collapsed)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                ok = group != null && SetValueLocked(ref group.collapsed, collapsed, out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public void SetAllGroupsCollapsed(bool collapsed)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            lock (_sync)
            {
                if (!_health.CanWrite || !_document.groups.Exists(group => group.collapsed != collapsed))
                    return;
                for (int i = 0; i < _document.groups.Count; i++)
                    _document.groups[i].collapsed = collapsed;
                SaveLocked(out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
        }

        public bool MoveGroup(string groupId, int targetIndex)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                if (_health.CanWrite && group != null && _document.groups.Count > 0)
                {
                    targetIndex = Math.Max(0, Math.Min(targetIndex, _document.groups.Count - 1));
                    if (_document.groups[targetIndex] != group)
                    {
                        _document.groups.Remove(group);
                        _document.groups.Insert(targetIndex, group);
                        for (int i = 0; i < _document.groups.Count; i++)
                            _document.groups[i].order = i;
                        ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool DeleteGroup(string groupId, bool deleteExclusiveEntries = false)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                if (_health.CanWrite && group != null)
                {
                    _document.groups.Remove(group);
                    for (int i = _document.entries.Count - 1; i >= 0; i--)
                    {
                        var ids = _document.entries[i].groupIds;
                        if (ids.RemoveAll(id => id == groupId) > 0 && deleteExclusiveEntries &&
                            !ids.Exists(id => GetGroupLocked(id) != null))
                            _document.entries.RemoveAt(i);
                    }
                    ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public FavoriteEntry AddObject(Object obj, string groupId = null)
        {
            if (!AssetIdentityUtility.TryCaptureFromObject(obj, out string guid, out long localFileId,
                    out string path, out string name, out string type, out var kind, out bool isMainAsset))
                return null;
            return AddCaptured(guid, localFileId, path, name, type, kind, isMainAsset, groupId);
        }

        public FavoriteEntry AddPath(string assetPath, string groupId = null)
        {
            if (!AssetIdentityUtility.TryCaptureFromPath(assetPath, out string guid, out long localFileId,
                    out string path, out string name, out string type, out var kind, out bool isMainAsset))
                return null;
            return AddCaptured(guid, localFileId, path, name, type, kind, isMainAsset, groupId);
        }

        private delegate bool CaptureHandler<in T>(
            T item, out string guid, out long localFileId, out string path,
            out string name, out string type, out FavoriteAssetKind kind, out bool isMainAsset);

        private sealed class IdentityKeyComparer : IEqualityComparer<(string Guid, long LocalFileId)>
        {
            public static readonly IdentityKeyComparer Instance = new();

            public bool Equals((string Guid, long LocalFileId) x, (string Guid, long LocalFileId) y)
            {
                return x.LocalFileId == y.LocalFileId &&
                       string.Equals(x.Guid, y.Guid, StringComparison.OrdinalIgnoreCase);
            }

            public int GetHashCode((string Guid, long LocalFileId) obj)
            {
                unchecked
                {
                    int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Guid ?? string.Empty);
                    return (hash * 397) ^ obj.LocalFileId.GetHashCode();
                }
            }
        }

        public FavoritesBatchAddResult AddObjects(IEnumerable<Object> objects, string groupId = null)
        {
            return AddBatch(objects, groupId, static (Object obj, out string guid, out long localFileId,
                out string path, out string name, out string type, out FavoriteAssetKind kind, out bool isMainAsset) =>
                AssetIdentityUtility.TryCaptureFromObject(obj, out guid, out localFileId, out path,
                    out name, out type, out kind, out isMainAsset));
        }

        public FavoritesBatchAddResult AddPaths(IEnumerable<string> assetPaths, string groupId = null)
        {
            return AddBatch(assetPaths, groupId, static (string assetPath, out string guid, out long localFileId,
                out string path, out string name, out string type, out FavoriteAssetKind kind, out bool isMainAsset) =>
                AssetIdentityUtility.TryCaptureFromPath(assetPath, out guid, out localFileId, out path,
                    out name, out type, out kind, out isMainAsset));
        }

        public FavoritesBatchAddResult CreateGroupWithObjects(
            string groupName,
            FavoriteColorTag color,
            IEnumerable<Object> objects,
            out FavoriteGroup createdGroup)
        {
            createdGroup = null;
            long versionBeforeEnum;
            bool rejectedEarly = false;
            lock (_sync)
            {
                if (!_health.CanWrite || string.IsNullOrWhiteSpace(groupName) || objects == null)
                    rejectedEarly = true;
                versionBeforeEnum = _documentVersion;
            }

            if (rejectedEarly)
                return new FavoritesBatchAddResult(0, 0, 0, CountItems(objects), false);

            // Phase 1: materialize & capture external enumeration cleanly outside lock before touching any document state.
            var captured = CaptureAll(objects, static (Object obj, out string guid, out long localFileId,
                out string path, out string name, out string type, out FavoriteAssetKind kind, out bool isMainAsset) =>
                AssetIdentityUtility.TryCaptureFromObject(obj, out guid, out localFileId, out path,
                    out name, out type, out kind, out isMainAsset), out int rejectedCount);

            bool notifyChanged = false;
            bool notifyRefreshed = false;
            FavoritesBatchAddResult result;

            lock (_sync)
            {
                if (!_health.CanWrite || _documentVersion != versionBeforeEnum)
                    return new FavoritesBatchAddResult(0, 0, 0, captured.Count + rejectedCount, false);

                string newGroupId = Guid.NewGuid().ToString("N");
                var plan = PlanCapturedLocked(captured, rejectedCount, newGroupId, hasTargetGroup: true);
                if (plan.NewEntries.Count == 0 && plan.ExistingGroupAdds.Count == 0)
                    return new FavoritesBatchAddResult(0, 0, plan.ExistingCount, plan.RejectedCount, false);

                var group = new FavoriteGroup
                {
                    id = newGroupId,
                    name = groupName.Trim(),
                    color = color,
                    collapsed = false,
                    order = _document.groups.Count == 0 ? 0 : _document.groups[_document.groups.Count - 1].order + 1,
                    createdUtcTicks = DateTime.UtcNow.Ticks
                };
                _document.groups.Add(group);
                ApplyBatchPlanLocked(plan, newGroupId);

                if (!SaveLocked(out notifyChanged, out notifyRefreshed))
                {
                    result = new FavoritesBatchAddResult(0, 0, plan.ExistingCount, plan.RejectedCount, false);
                }
                else
                {
                    createdGroup = group;
                    result = new FavoritesBatchAddResult(plan.NewEntries.Count, plan.ExistingGroupAdds.Count, plan.ExistingCount, plan.RejectedCount, true);
                }
            }

            RaiseNotifications(notifyChanged, notifyRefreshed);
            return result;
        }

        private readonly struct CapturedAsset
        {
            public CapturedAsset(string guid, long localFileId, string path, string name, string type, FavoriteAssetKind kind, bool isMainAsset)
            {
                Guid = guid;
                LocalFileId = localFileId;
                Path = path;
                Name = name;
                Type = type;
                Kind = kind;
                IsMainAsset = isMainAsset;
            }

            public string Guid { get; }
            public long LocalFileId { get; }
            public string Path { get; }
            public string Name { get; }
            public string Type { get; }
            public FavoriteAssetKind Kind { get; }
            public bool IsMainAsset { get; }
        }

        private readonly struct BatchPlan
        {
            public BatchPlan(
                List<FavoriteEntry> newEntries,
                List<FavoriteEntry> existingGroupAdds,
                int existingCount,
                int rejectedCount)
            {
                NewEntries = newEntries;
                ExistingGroupAdds = existingGroupAdds;
                ExistingCount = existingCount;
                RejectedCount = rejectedCount;
            }

            public List<FavoriteEntry> NewEntries { get; }
            public List<FavoriteEntry> ExistingGroupAdds { get; }
            public int ExistingCount { get; }
            public int RejectedCount { get; }
        }

        private static int CountItems<T>(IEnumerable<T> items)
        {
            if (items == null)
                return 0;
            if (items is ICollection<T> collection)
                return collection.Count;
            int count = 0;
            foreach (var _ in items)
                count++;
            return count;
        }

        private static List<CapturedAsset> CaptureAll<T>(IEnumerable<T> items, CaptureHandler<T> capture, out int rejectedCount)
        {
            var captured = new List<CapturedAsset>();
            rejectedCount = 0;
            if (items == null)
                return captured;

            foreach (var item in items)
            {
                if (!capture(item, out string guid, out long localFileId, out string path,
                        out string name, out string type, out var kind, out bool isMainAsset))
                {
                    rejectedCount++;
                    continue;
                }

                captured.Add(new CapturedAsset(guid, localFileId, path, name, type, kind, isMainAsset));
            }

            return captured;
        }

        private BatchPlan PlanCapturedLocked(List<CapturedAsset> captured, int rejectedCount, string targetGroupId, bool hasTargetGroup)
        {
            var newEntries = new List<FavoriteEntry>();
            var existingGroupAdds = new List<FavoriteEntry>();
            int existingCount = 0;

            var index = new Dictionary<(string Guid, long LocalFileId), FavoriteEntry>(_document.entries.Count, IdentityKeyComparer.Instance);
            for (int i = 0; i < _document.entries.Count; i++)
            {
                var current = _document.entries[i];
                if (!string.IsNullOrWhiteSpace(current.guid))
                    index[(current.guid, current.localFileId)] = current;
            }

            var plannedGroupAddSet = new HashSet<FavoriteEntry>();
            var plannedNewKeys = new HashSet<(string Guid, long LocalFileId)>(IdentityKeyComparer.Instance);

            for (int i = 0; i < captured.Count; i++)
            {
                var item = captured[i];
                var exactKey = (item.Guid, item.LocalFileId);
                FavoriteEntry existingEntry = null;
                if (!index.TryGetValue(exactKey, out existingEntry) && item.IsMainAsset && item.LocalFileId != 0)
                    index.TryGetValue((item.Guid, 0), out existingEntry);

                if (existingEntry != null)
                {
                    if (hasTargetGroup &&
                        !existingEntry.groupIds.Contains(targetGroupId) &&
                        plannedGroupAddSet.Add(existingEntry))
                    {
                        existingGroupAdds.Add(existingEntry);
                    }
                    else
                    {
                        existingCount++;
                    }
                    continue;
                }

                if (!plannedNewKeys.Add(exactKey))
                {
                    existingCount++;
                    continue;
                }

                newEntries.Add(new FavoriteEntry
                {
                    guid = item.Guid,
                    localFileId = item.LocalFileId,
                    lastKnownPath = item.Path,
                    lastKnownName = item.Name,
                    assetTypeName = item.Type,
                    kind = item.Kind
                });
            }

            return new BatchPlan(newEntries, existingGroupAdds, existingCount, rejectedCount);
        }

        private void ApplyBatchPlanLocked(BatchPlan plan, string targetGroupId)
        {
            bool hasTargetGroup = !string.IsNullOrEmpty(targetGroupId);
            for (int i = 0; i < plan.ExistingGroupAdds.Count; i++)
                plan.ExistingGroupAdds[i].groupIds.Add(targetGroupId);

            for (int i = 0; i < plan.NewEntries.Count; i++)
            {
                var entry = plan.NewEntries[i];
                AppendEntryLocked(entry);
                if (hasTargetGroup)
                    entry.groupIds.Add(targetGroupId);
            }
        }

        private FavoritesBatchAddResult AddBatch<T>(IEnumerable<T> items, string groupId, CaptureHandler<T> capture)
        {
            bool hasExplicitGroup = !string.IsNullOrEmpty(groupId);
            long versionBeforeEnum;
            bool isNull = items == null;
            bool canWriteSnapshot;
            bool rejectedEarly = false;
            lock (_sync)
            {
                canWriteSnapshot = _health.CanWrite;
                if (!isNull && (!_health.CanWrite || (hasExplicitGroup && GetGroupLocked(groupId) == null)))
                    rejectedEarly = true;
                versionBeforeEnum = _documentVersion;
            }

            if (isNull)
                return new FavoritesBatchAddResult(0, 0, 0, 0, canWriteSnapshot);
            if (rejectedEarly)
                return new FavoritesBatchAddResult(0, 0, 0, CountItems(items), false);

            // Phase 1: materialize & capture external enumeration cleanly outside lock before touching _document.
            var captured = CaptureAll(items, capture, out int rejectedCount);

            bool notifyChanged = false;
            bool notifyRefreshed = false;
            FavoritesBatchAddResult result;

            lock (_sync)
            {
                // Re-verify document version, write permission, and target group after external enumeration.
                if (!_health.CanWrite || _documentVersion != versionBeforeEnum ||
                    (hasExplicitGroup && GetGroupLocked(groupId) == null))
                {
                    return new FavoritesBatchAddResult(0, 0, 0, captured.Count + rejectedCount, false);
                }

                var plan = PlanCapturedLocked(captured, rejectedCount, groupId, hasExplicitGroup);
                if (plan.NewEntries.Count == 0 && plan.ExistingGroupAdds.Count == 0)
                    return new FavoritesBatchAddResult(0, 0, plan.ExistingCount, plan.RejectedCount, true);

                // Phase 2: apply planned mutations and commit once atomically.
                ApplyBatchPlanLocked(plan, hasExplicitGroup ? groupId : null);
                result = !SaveLocked(out notifyChanged, out notifyRefreshed)
                    ? new FavoritesBatchAddResult(0, 0, plan.ExistingCount, plan.RejectedCount, false)
                    : new FavoritesBatchAddResult(
                        plan.NewEntries.Count,
                        plan.ExistingGroupAdds.Count,
                        plan.ExistingCount,
                        plan.RejectedCount,
                        true);
            }

            RaiseNotifications(notifyChanged, notifyRefreshed);
            return result;
        }

        private FavoriteEntry AddCaptured(
            string guid, long localFileId, string path, string name, string type, FavoriteAssetKind kind,
            bool isMainAsset, string groupId)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            FavoriteEntry result = null;
            lock (_sync)
            {
                if (!_health.CanWrite)
                    return null;

                bool hasTargetGroup = !string.IsNullOrEmpty(groupId);
                if (hasTargetGroup && GetGroupLocked(groupId) == null)
                    return null;

                var entry = FindEntryForCaptureLocked(guid, localFileId, isMainAsset);
                if (entry != null)
                {
                    if (hasTargetGroup && !entry.groupIds.Contains(groupId))
                    {
                        entry.groupIds.Add(groupId);
                        result = SaveLocked(out notifyChanged, out notifyRefreshed) ? entry : null;
                    }
                    else
                    {
                        return entry;
                    }
                }
                else
                {
                    entry = new FavoriteEntry
                    {
                        guid = guid,
                        localFileId = localFileId,
                        lastKnownPath = path,
                        lastKnownName = name,
                        assetTypeName = type,
                        kind = kind
                    };
                    AppendEntryLocked(entry);
                    if (hasTargetGroup)
                        entry.groupIds.Add(groupId);
                    result = SaveLocked(out notifyChanged, out notifyRefreshed) ? entry : null;
                }
            }

            RaiseNotifications(notifyChanged, notifyRefreshed);
            return result;
        }

        private void AppendEntryLocked(FavoriteEntry entry)
        {
            entry.id = Guid.NewGuid().ToString("N");
            entry.order = _document.entries.Count == 0 ? 0 : _document.entries[_document.entries.Count - 1].order + 1;
            entry.addedUtcTicks = DateTime.UtcNow.Ticks;
            entry.groupIds = new List<string>();
            _document.entries.Add(entry);
        }

        public bool AddEntryToGroup(string entryId, string groupId)
        {
            return !string.IsNullOrEmpty(groupId) && MoveEntryToGroup(entryId, null, groupId);
        }

        public bool RemoveEntryFromGroup(string entryId, string groupId)
        {
            return !string.IsNullOrEmpty(groupId) && MoveEntryToGroup(entryId, groupId, null);
        }

        public bool MoveEntryToGroup(string entryId, string fromGroupId, string toGroupId)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                if (_health.CanWrite && entry != null)
                {
                    var ids = entry.groupIds;
                    bool hasSource = !string.IsNullOrEmpty(fromGroupId);
                    bool hasTarget = !string.IsNullOrEmpty(toGroupId);
                    if (!hasTarget || (GetGroupLocked(toGroupId) != null && fromGroupId != toGroupId))
                    {
                        if (!hasSource && !hasTarget)
                        {
                            if (ids.Count > 0)
                            {
                                ids.Clear();
                                ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                            }
                        }
                        else
                        {
                            bool changed = hasSource && ids.Remove(fromGroupId);
                            if (hasTarget && !ids.Contains(toGroupId))
                            {
                                ids.Add(toGroupId);
                                changed = true;
                            }
                            if (changed)
                                ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                        }
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool SetAlias(string entryId, string alias)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                ok = entry != null && SetValueLocked(ref entry.alias, alias?.Trim() ?? string.Empty, out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool SetNote(string entryId, string note)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                ok = entry != null && SetValueLocked(ref entry.note, note ?? string.Empty, out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool SetEntryColor(string entryId, FavoriteColorTag color)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                ok = entry != null && SetValueLocked(ref entry.color, color, out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool UpdateEntryMetadata(string entryId, string alias, string note, FavoriteColorTag color)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                if (_health.CanWrite && entry != null)
                {
                    string normalizedAlias = alias?.Trim() ?? string.Empty;
                    string normalizedNote = note ?? string.Empty;
                    if (entry.alias != normalizedAlias || entry.note != normalizedNote || entry.color != color)
                    {
                        entry.alias = normalizedAlias;
                        entry.note = normalizedNote;
                        entry.color = color;
                        ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool TryPatchEntryMetadata(
            string entryId,
            string expectedAlias,
            string expectedNote,
            FavoriteColorTag expectedColor,
            string newAlias,
            string newNote,
            FavoriteColorTag newColor)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                if (_health.CanWrite && entry != null)
                {
                    string normExpectedAlias = expectedAlias?.Trim() ?? string.Empty;
                    string normExpectedNote = expectedNote ?? string.Empty;
                    string normNewAlias = newAlias?.Trim() ?? string.Empty;
                    string normNewNote = newNote ?? string.Empty;

                    bool aliasChanged = normNewAlias != normExpectedAlias;
                    bool noteChanged = normNewNote != normExpectedNote;
                    bool colorChanged = newColor != expectedColor;

                    if ((aliasChanged || noteChanged || colorChanged) &&
                        (!aliasChanged || (entry.alias ?? string.Empty) == normExpectedAlias) &&
                        (!noteChanged || (entry.note ?? string.Empty) == normExpectedNote) &&
                        (!colorChanged || entry.color == expectedColor))
                    {
                        if (aliasChanged) entry.alias = normNewAlias;
                        if (noteChanged) entry.note = normNewNote;
                        if (colorChanged) entry.color = newColor;
                        ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool RebindEntry(string entryId, Object replacement)
        {
            if (!AssetIdentityUtility.TryCaptureFromObject(replacement, out string guid, out long localFileId,
                    out string path, out string name, out string type, out var kind, out bool isMainAsset))
                return false;

            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                if (_health.CanWrite && entry != null)
                {
                    var existing = FindEntryForCaptureLocked(guid, localFileId, isMainAsset);
                    if (existing == null || (existing == entry &&
                        (entry.lastKnownPath != path || entry.lastKnownName != name ||
                         entry.assetTypeName != type || entry.kind != kind)))
                    {
                        entry.guid = guid;
                        entry.localFileId = localFileId;
                        entry.lastKnownPath = path;
                        entry.lastKnownName = name;
                        entry.assetTypeName = type;
                        entry.kind = kind;
                        ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                    }
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool RemoveEntry(string entryId)
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            lock (_sync)
            {
                var entry = GetEntryLocked(entryId);
                if (_health.CanWrite && entry != null && _document.entries.Remove(entry))
                    ok = SaveLocked(out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public int RemoveMissingEntries()
        {
            bool notifyChanged = false;
            bool notifyRefreshed = false;
            int removed = 0;
            lock (_sync)
            {
                if (_health.CanWrite)
                {
                    int count = _document.entries.RemoveAll(entry => !AssetIdentityUtility.Resolve(entry).IsAvailable);
                    if (count > 0 && SaveLocked(out notifyChanged, out notifyRefreshed))
                        removed = count;
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return removed;
        }

        public string ExportGroupJson(string groupId)
        {
            lock (_sync)
            {
                var group = GetGroupLocked(groupId);
                if (group == null)
                    return string.Empty;

                return JsonUtility.ToJson(new FavoriteGroupTransferDocument
                {
                    group = group,
                    entries = _document.entries.FindAll(entry => entry.groupIds.Contains(groupId))
                }, true);
            }
        }

        public bool TryImportGroupJson(
            string json, out FavoriteGroup importedGroup, out int importedCount, out string error)
        {
            importedGroup = null;
            importedCount = 0;

            var transfer = FavoritesStorage.Parse<FavoriteGroupTransferDocument>(json);
            if (transfer == null || transfer.schemaVersion != CurrentSchemaVersion ||
                string.IsNullOrWhiteSpace(transfer.group?.name) || transfer.entries == null ||
                transfer.entries.Exists(entry => entry == null || string.IsNullOrWhiteSpace(entry.guid)))
            {
                error = "收藏分组格式无效或版本不受支持。";
                return false;
            }

            bool notifyChanged = false;
            bool notifyRefreshed = false;
            bool ok = false;
            error = string.Empty;

            lock (_sync)
            {
                if (!_health.CanWrite)
                {
                    error = _health.WarningMessage;
                    return false;
                }

                // Pre-validate every entry before mutating _document:
                // 1) Normalize canonical folder localFileId -> 0 when verified as a folder.
                // 2) Reject ambiguous offline zero-vs-non-zero conflicts on the same GUID so we never
                //    silently duplicate main assets or guess-merge real sub-assets.
                var seenOfflineByGuid = new Dictionary<string, (bool HasZero, bool HasNonZero)>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < _document.entries.Count; i++)
                {
                    var e = _document.entries[i];
                    if (string.IsNullOrWhiteSpace(e.guid)) continue;
                    seenOfflineByGuid.TryGetValue(e.guid, out var flags);
                    if (e.localFileId == 0) flags.HasZero = true;
                    else flags.HasNonZero = true;
                    seenOfflineByGuid[e.guid] = flags;
                }

                for (int i = 0; i < transfer.entries.Count; i++)
                {
                    var incoming = transfer.entries[i];
                    string resolvedPath = UnityEditor.AssetDatabase.GUIDToAssetPath(incoming.guid);
                    if (!string.IsNullOrEmpty(resolvedPath))
                    {
                        if (UnityEditor.AssetDatabase.IsValidFolder(resolvedPath))
                        {
                            incoming.localFileId = 0;
                            incoming.kind = FavoriteAssetKind.Folder;
                            continue;
                        }

                        // Only skip zero-vs-non-zero ambiguity checks when the main asset identity
                        // can actually be verified right now; if main asset loading fails, treat as
                        // unverifiable so we never create duplicate main entries once it recovers.
                        if (AssetIdentityUtility.TryCaptureFromPath(resolvedPath, out string verifiedGuid, out long _,
                                out _, out _, out _, out _) &&
                            string.Equals(verifiedGuid, incoming.guid, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }

                    // Asset is absent or main asset identity cannot be verified right now.
                    if (FindEntryByIdentityLocked(incoming.guid, incoming.localFileId) != null)
                        continue;

                    seenOfflineByGuid.TryGetValue(incoming.guid, out var flags);
                    bool zeroVsNonZeroConflict =
                        (incoming.localFileId == 0 && flags.HasNonZero) ||
                        (incoming.localFileId != 0 && flags.HasZero);
                    if (zeroVsNonZeroConflict)
                    {
                        error = "导入包含当前分支缺失或无法验证主资产身份的歧义记录（同一 GUID 同时存在 0 与非零 localFileId），请在资产可加载后重试。";
                        return false;
                    }

                    if (incoming.localFileId == 0) flags.HasZero = true;
                    else flags.HasNonZero = true;
                    seenOfflineByGuid[incoming.guid] = flags;
                }

                // Only commit after all memberships have been merged. Local aliases, notes and colors win.
                var source = transfer.group;
                var group = AppendGroupLocked(source.name, source.color, source.collapsed);
                int count = 0;
                for (int i = 0; i < transfer.entries.Count; i++)
                {
                    var incoming = transfer.entries[i];
                    var entry = FindMatchingMainOrExactEntryLocked(incoming.guid, incoming.localFileId);
                    if (entry == null)
                    {
                        entry = incoming;
                        AppendEntryLocked(entry);
                    }
                    if (entry.groupIds.Contains(group.id))
                        continue;
                    entry.groupIds.Add(group.id);
                    count++;
                }

                if (!SaveLocked(out notifyChanged, out notifyRefreshed))
                {
                    error = "无法保存导入的收藏分组。";
                    ok = false;
                }
                else
                {
                    importedGroup = group;
                    importedCount = count;
                    error = string.Empty;
                    ok = true;
                }
            }

            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }
    }
}
