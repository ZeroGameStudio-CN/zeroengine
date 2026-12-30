using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;

namespace ZeroEngine.Favorites.Editor
{
    public sealed class PrefabHistoryStore
    {
        public const int DefaultMaxEntries = 30;
        public const int CurrentSchemaVersion = 1;

        private static PrefabHistoryStore _shared;
        private readonly object _sync = new();
        private readonly FavoritesStorage _storage;
        private PrefabHistoryDocument _document;
        private FavoritesStoreHealth _health;
        private bool _canReset;
        private int _maxEntries;
        private bool _enabled = true;

        public static PrefabHistoryStore Shared =>
            _shared ??= new PrefabHistoryStore(FavoritesStorage.WorkspacePath("FavoritesPrefabHistory.json"));

        public PrefabHistoryStore(string storagePath, int maxEntries = DefaultMaxEntries)
        {
            _storage = new FavoritesStorage(storagePath);
            _maxEntries = Math.Max(1, maxEntries);
            lock (_sync) LoadLocked();
        }

        public event Action Changed;
        public event Action StateRefreshed;
        public string StoragePath => _storage.StoragePath;
        public FavoritesStoreHealth Health { get { lock (_sync) return _health; } }
        public IReadOnlyList<PrefabHistoryEntry> Entries { get { lock (_sync) return new List<PrefabHistoryEntry>(_document.entries); } }

        public int MaxEntries
        {
            get { lock (_sync) return _maxEntries; }
            set
            {
                int limit = Math.Max(1, value);
                bool notifyChanged = false, notifyRefreshed = false;
                lock (_sync)
                {
                    if (_maxEntries == limit) return;
                    _maxEntries = limit;
                    if (_health.CanWrite && _document.entries.Count > limit) { TrimLocked(); SaveLocked(out notifyChanged, out notifyRefreshed); }
                    else notifyChanged = true;
                }
                RaiseNotifications(notifyChanged, notifyRefreshed);
            }
        }

        public bool Enabled
        {
            get { lock (_sync) return _enabled; }
            set
            {
                bool changed = false;
                lock (_sync) { if (_enabled != value) { _enabled = value; changed = true; } }
                if (changed) Changed?.Invoke();
            }
        }

        public bool Record(string prefabPath, DateTime? utcNowOverride = null)
        {
            if (string.IsNullOrWhiteSpace(prefabPath)) return false;
            string path = prefabPath.Trim().Replace('\\', '/');
            if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || AssetDatabase.IsValidFolder(path)) return false;
            string guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(guid)) return false;

            return MutateLocked(() =>
            {
                if (!_enabled) return false;
                RemoveGuidLocked(guid);
                _document.entries.Insert(0, new PrefabHistoryEntry
                {
                    guid = guid,
                    lastKnownPath = path,
                    lastKnownName = Path.GetFileNameWithoutExtension(path),
                    lastOpenedUtcTicks = (utcNowOverride ?? DateTime.UtcNow).Ticks
                });
                TrimLocked();
                return true;
            });
        }

        public bool Remove(string guid) => !string.IsNullOrWhiteSpace(guid) && MutateLocked(() => RemoveGuidLocked(guid));
        private bool RemoveGuidLocked(string guid) =>
            _document.entries.RemoveAll(e => string.Equals(e.guid, guid, StringComparison.OrdinalIgnoreCase)) > 0;

        public void Clear() => TryClear();

        public bool TryClear()
        {
            bool notifyChanged = false, notifyRefreshed = false, ok = false;
            lock (_sync)
            {
                if (!_health.CanWrite) return false;
                if (_document.entries.Count == 0)
                {
                    if (_storage.MatchesDiskBaseline()) return true;
                    LoadLocked();
                    if (_health.CanWrite)
                        _health = new FavoritesStoreHealth(true, false, "检测到外部更新的最近 Prefab 历史，已重新读取磁盘内容。");
                    notifyRefreshed = true;
                }
                else
                {
                    _document.entries.Clear();
                    ok = SaveLocked(out notifyChanged, out notifyRefreshed);
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public bool ResetCorruptedStorage()
        {
            bool notifyChanged = false, notifyRefreshed = false, ok;
            lock (_sync)
            {
                if (!_canReset) return false;
                string ts = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
                var clean = new PrefabHistoryDocument();
                if (!_storage.TryWrite(clean, StoragePath + ".corrupt-" + ts + ".json"))
                {
                    LoadLocked();
                    notifyRefreshed = true;
                    ok = false;
                }
                else
                {
                    _document = clean;
                    _canReset = false;
                    _health = new FavoritesStoreHealth(true, false, string.Empty);
                    notifyChanged = true;
                    ok = true;
                }
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        public void Reload()
        {
            lock (_sync) LoadLocked();
            Changed?.Invoke();
        }

        private void LoadLocked()
        {
            _canReset = false;
            _document = new PrefabHistoryDocument();
            _health = new FavoritesStoreHealth(true, false, string.Empty, canReset: false);
            var doc = _storage.ReadDetailed<PrefabHistoryDocument>(out var status);

            if (status == StorageReadStatus.ReadError)
            {
                var backup = _storage.ReadBackup<PrefabHistoryDocument>();
                bool hasBackup = IsValid(backup);
                _health = new FavoritesStoreHealth(false, hasBackup, "无法读取最近 Prefab 历史文件（可能被占用或无访问权限），已进入只读保护模式。", canReset: false);
                if (!hasBackup) return;
                doc = backup;
            }
            else if (status == StorageReadStatus.Ok && doc != null && doc.schemaVersion > CurrentSchemaVersion)
            {
                _health = new FavoritesStoreHealth(false, false, "最近 Prefab 历史文件由更高版本创建，已进入只读保护模式。", canReset: false);
                return;
            }
            else if (status == StorageReadStatus.Corrupt || !IsValid(doc))
            {
                _canReset = true;
                var backup = _storage.ReadBackup<PrefabHistoryDocument>();
                bool hasBackup = IsValid(backup);
                _health = new FavoritesStoreHealth(false, hasBackup, "最近 Prefab 历史文件格式损坏，已进入只读保护模式。", canReset: true);
                if (!hasBackup) return;
                doc = backup;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _document = doc;
            _document.entries.RemoveAll(e => !seen.Add(e.guid));
            TrimLocked();
        }

        private static bool IsValid(PrefabHistoryDocument doc) =>
            doc != null && doc.schemaVersion == CurrentSchemaVersion && doc.entries != null && !doc.entries.Contains(null);

        private void TrimLocked()
        {
            if (_document.entries.Count > _maxEntries)
                _document.entries.RemoveRange(_maxEntries, _document.entries.Count - _maxEntries);
        }

        private bool MutateLocked(Func<bool> apply)
        {
            bool notifyChanged = false, notifyRefreshed = false, ok = false;
            lock (_sync)
            {
                if (_health.CanWrite && apply())
                    ok = SaveLocked(out notifyChanged, out notifyRefreshed);
            }
            RaiseNotifications(notifyChanged, notifyRefreshed);
            return ok;
        }

        private bool SaveLocked(out bool notifyChanged, out bool notifyRefreshed)
        {
            notifyChanged = notifyRefreshed = false;
            if (!_health.CanWrite) return false;
            if (!_storage.TryWrite(_document))
            {
                LoadLocked();
                if (_health.CanWrite)
                    _health = new FavoritesStoreHealth(true, false, "无法保存最近 Prefab 历史，已重新读取磁盘内容。");
                notifyRefreshed = true;
                return false;
            }
            _health = new FavoritesStoreHealth(true, false, string.Empty);
            notifyChanged = true;
            return true;
        }

        private void RaiseNotifications(bool notifyChanged, bool notifyRefreshed)
        {
            if (notifyChanged) Changed?.Invoke();
            if (notifyRefreshed) StateRefreshed?.Invoke();
        }
    }
}
