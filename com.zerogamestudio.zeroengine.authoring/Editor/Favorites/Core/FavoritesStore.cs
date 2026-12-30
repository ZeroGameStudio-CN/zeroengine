using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Favorites.Editor
{
    internal enum StorageReadStatus { Missing = 0, Ok = 1, ReadError = 2, Corrupt = 3 }

    internal sealed class FavoritesStorage
    {
        [Serializable] private sealed class DocumentHeader { public int schemaVersion; }
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly TimeSpan MutexAcquireTimeout = TimeSpan.FromSeconds(2);
        private readonly object _instanceSync = new();
        private byte[] _originalBytes;

        internal FavoritesStorage(string storagePath) => StoragePath = storagePath;
        internal string StoragePath { get; }
        internal static string WorkspacePath(string name) => Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserSettings", "ZeroEngine", name);

        internal static T Parse<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            json = json.Trim();
            if (json[0] != '{' || json[^1] != '}') return null;
            try
            {
                var h = JsonUtility.FromJson<DocumentHeader>(json);
                return h == null || h.schemaVersion < 1 ? null : JsonUtility.FromJson<T>(json);
            }
            catch (ArgumentException) { return null; }
        }

        internal static Mutex CreatePathMutex(string storagePath)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(storagePath).ToLowerInvariant()));
            var sb = new StringBuilder("ZeroEngine.Favorites.", 53);
            for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return new Mutex(false, sb.ToString());
        }

        private bool WithPathMutex(string fullPath, Func<bool> action)
        {
            Mutex mutex = null; bool acquired = false;
            try
            {
                mutex = CreatePathMutex(fullPath);
                try { acquired = mutex.WaitOne(MutexAcquireTimeout); } catch (AbandonedMutexException) { acquired = true; }
                return acquired && action();
            }
            catch (Exception ex) when (IsStorageError(ex)) { return false; }
            finally { if (acquired) mutex?.ReleaseMutex(); mutex?.Dispose(); }
        }

        internal T Read<T>() where T : class, new() => ReadDetailed<T>(out _);

        internal T ReadDetailed<T>(out StorageReadStatus status) where T : class, new()
        {
            lock (_instanceSync)
            {
                _originalBytes = null; StorageReadStatus ls = StorageReadStatus.ReadError; T res = null;
                bool ok = WithPathMutex(Path.GetFullPath(StoragePath), () =>
                {
                    string fp = Path.GetFullPath(StoragePath);
                    if (Directory.Exists(fp)) { ls = StorageReadStatus.ReadError; return true; }
                    if (!File.Exists(fp)) { ls = StorageReadStatus.Missing; res = new T(); return true; }
                    res = ReadFile<T>(fp, out _originalBytes, out ls);
                    return true;
                });
                status = ok ? ls : StorageReadStatus.ReadError;
                return ok ? res : null;
            }
        }

        internal T ReadBackup<T>() where T : class => File.Exists(StoragePath + ".bak") ? ReadFile<T>(StoragePath + ".bak", out _, out _) : null;

        private static T ReadFile<T>(string path, out byte[] bytes, out StorageReadStatus status) where T : class
        {
            bytes = null;
            try { bytes = File.ReadAllBytes(path); } catch (Exception ex) when (IsStorageError(ex)) { status = StorageReadStatus.ReadError; return null; }
            try
            {
                var parsed = Parse<T>(Utf8.GetString(bytes).TrimStart('\uFEFF'));
                status = parsed == null ? StorageReadStatus.Corrupt : StorageReadStatus.Ok;
                return parsed;
            }
            catch (ArgumentException) { status = StorageReadStatus.Corrupt; return null; }
        }

        internal bool MatchesDiskBaseline()
        {
            lock (_instanceSync)
            {
                string fp = Path.GetFullPath(StoragePath);
                return WithPathMutex(fp, () => _originalBytes == null ? !File.Exists(fp) && !Directory.Exists(fp) : File.Exists(fp) && File.ReadAllBytes(fp).SequenceEqual(_originalBytes));
            }
        }

        internal bool TryWrite(object document, string backupPath = null)
        {
            lock (_instanceSync)
            {
                string tmp = StoragePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    string fp = Path.GetFullPath(StoragePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(fp));
                    byte[] bytes = Utf8.GetBytes(JsonUtility.ToJson(document, true));
                    File.WriteAllBytes(tmp, bytes);
                    return WithPathMutex(fp, () =>
                    {
                        if (_originalBytes == null) { if (File.Exists(StoragePath)) return false; File.Move(tmp, StoragePath); }
                        else { if (!File.Exists(StoragePath) || !File.ReadAllBytes(StoragePath).SequenceEqual(_originalBytes)) return false; File.Replace(tmp, StoragePath, backupPath ?? StoragePath + ".bak"); }
                        _originalBytes = bytes;
                        return true;
                    });
                }
                catch (Exception ex) when (IsStorageError(ex)) { return false; }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }

        private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    }

    public sealed class FavoritesStore
    {
        public const int CurrentSchemaVersion = 1;
        private static FavoritesStore _shared;
        private readonly object _sync = new();
        private readonly FavoritesStorage _storage;
        private FavoritesDocument _document;
        private FavoritesStoreHealth _health;
        private bool _canReset;
        private long _documentVersion;

        public static FavoritesStore Shared => _shared ??= new FavoritesStore(FavoritesStorage.WorkspacePath("Favorites.json"));
        public FavoritesStore(string storagePath) { _storage = new(storagePath); lock (_sync) LoadLocked(); }

        public event Action Changed;
        public event Action StateRefreshed;
        public string StoragePath => _storage.StoragePath;
        public FavoritesStoreHealth Health { get { lock (_sync) return _health; } }
        public IReadOnlyList<FavoriteGroup> Groups { get { lock (_sync) return new List<FavoriteGroup>(_document.groups); } }
        public IReadOnlyList<FavoriteEntry> Entries { get { lock (_sync) return new List<FavoriteEntry>(_document.entries); } }

        public void Reload() { lock (_sync) LoadLocked(); Changed?.Invoke(); }

        private void LoadLocked()
        {
            _documentVersion++; _canReset = false;
            _health = new(true, false, string.Empty); _document = new();
            var doc = _storage.ReadDetailed<FavoritesDocument>(out var status);
            if (status == StorageReadStatus.ReadError)
            {
                var bak = _storage.ReadBackup<FavoritesDocument>(); bool ok = IsValid(bak);
                _health = new(false, ok, "无法读取收藏文件（可能被占用、路径为目录或无访问权限），已进入只读保护模式。");
                if (!ok) return; doc = bak;
            }
            else if (status == StorageReadStatus.Ok && doc != null && doc.schemaVersion > CurrentSchemaVersion)
            { _health = new(false, false, "收藏文件由更高版本创建，已进入只读保护模式。"); return; }
            else if (status == StorageReadStatus.Corrupt || !IsValid(doc))
            {
                _canReset = true; var bak = _storage.ReadBackup<FavoritesDocument>(); bool ok = IsValid(bak);
                _health = new(false, ok, "收藏文件格式损坏，已进入只读保护模式以避免覆盖原数据。", canReset: true);
                if (!ok) return; doc = bak;
            }

            _document = doc;
            _document.groups = doc.groups.OrderBy(g => g.order).ThenBy(g => g.createdUtcTicks).ToList();
            _document.entries = doc.entries.OrderBy(e => e.order).ThenBy(e => e.addedUtcTicks).ToList();
            foreach (var e in _document.entries) e.groupIds ??= new();
        }

        private static bool IsValid(FavoritesDocument doc)
        {
            if (doc == null || doc.schemaVersion != CurrentSchemaVersion || doc.groups == null || doc.entries == null) return false;
            var g = new HashSet<string>(StringComparer.Ordinal);
            if (doc.groups.Any(x => x == null || string.IsNullOrWhiteSpace(x.id) || !g.Add(x.id))) return false;
            var e = new HashSet<string>(StringComparer.Ordinal);
            return !doc.entries.Any(x => x == null || string.IsNullOrWhiteSpace(x.id) || !e.Add(x.id));
        }

        public bool ResetCorruptedStorage()
        {
            bool nc = false, nr = false, res;
            lock (_sync)
            {
                if (!_canReset) return false;
                var clean = new FavoritesDocument();
                if (!_storage.TryWrite(clean, $"{StoragePath}.corrupt-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture)}.json"))
                { LoadLocked(); nr = true; res = false; }
                else { _documentVersion++; _document = clean; _canReset = false; _health = new(true, false, string.Empty); nc = res = true; }
            }
            Raise(nc, nr); return res;
        }

        private bool SaveLocked(out bool nc, out bool nr)
        {
            nc = nr = false;
            if (!_health.CanWrite) return false;
            if (!_storage.TryWrite(_document))
            {
                LoadLocked();
                if (_health.CanWrite) _health = new(true, false, "无法保存收藏，已重新读取磁盘内容。");
                nr = true; return false;
            }
            _documentVersion++; _health = new(true, false, string.Empty); nc = true; return true;
        }

        private void Raise(bool nc, bool nr) { if (nc) Changed?.Invoke(); if (nr) StateRefreshed?.Invoke(); }

        private bool MutateLocked(Func<bool> apply)
        {
            bool nc = false, nr = false, ok = false;
            lock (_sync) if (_health.CanWrite && apply()) ok = SaveLocked(out nc, out nr);
            Raise(nc, nr); return ok;
        }

        public FavoriteGroup GetGroup(string groupId) { lock (_sync) return GetGroupLocked(groupId); }
        private FavoriteGroup GetGroupLocked(string id) => string.IsNullOrEmpty(id) ? null : _document.groups.Find(g => g.id == id);
        public FavoriteEntry GetEntry(string entryId) { lock (_sync) return GetEntryLocked(entryId); }
        private FavoriteEntry GetEntryLocked(string id) => string.IsNullOrEmpty(id) ? null : _document.entries.Find(e => e.id == id);
        public FavoriteEntry FindEntryByIdentity(string guid, long localFileId) { lock (_sync) return FindEntryByIdentityLocked(guid, localFileId); }
        private FavoriteEntry FindEntryByIdentityLocked(string guid, long fid) =>
            string.IsNullOrWhiteSpace(guid) ? null : _document.entries.Find(e => e.localFileId == fid && string.Equals(e.guid, guid, StringComparison.OrdinalIgnoreCase));
        public FavoriteEntry FindMainEntryByGuid(string guid) { lock (_sync) return FindMainEntryByGuidLocked(guid); }

        private FavoriteEntry FindMainEntryByGuidLocked(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid)) return null;
            bool hasAny = false;
            foreach (var e in _document.entries)
                if (string.Equals(e.guid, guid, StringComparison.OrdinalIgnoreCase)) { if (e.localFileId == 0) return e; hasAny = true; }
            return hasAny && TryResolveMainLocalFileId(guid, out long mainId) ? FindEntryByIdentityLocked(guid, mainId) : null;
        }

        private static bool TryResolveMainLocalFileId(string guid, out long mainId)
        {
            mainId = 0; string path = AssetDatabase.GUIDToAssetPath(guid);
            return !string.IsNullOrEmpty(path) && AssetIdentityUtility.TryCaptureFromPath(path, out string g, out mainId, out _, out _, out _, out _) &&
                   mainId != 0 && string.Equals(g, guid, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsAssetFavorited(string guid, long localFileId = 0)
        {
            lock (_sync)
            {
                if (localFileId == 0) return FindMainEntryByGuidLocked(guid) != null;
                if (FindEntryByIdentityLocked(guid, localFileId) != null) return true;
                return FindEntryByIdentityLocked(guid, 0) != null && TryResolveMainLocalFileId(guid, out long m) && m == localFileId;
            }
        }

        private FavoriteEntry FindMatchingMainOrExactEntryLocked(string guid, long fid) =>
            FindEntryByIdentityLocked(guid, fid) ?? (fid == 0 ? FindMainEntryByGuidLocked(guid)
                : FindEntryByIdentityLocked(guid, 0) is { } leg && TryResolveMainLocalFileId(guid, out long m) && m == fid ? leg : null);

        public bool IsPathFavorited(string assetPath)
        {
            if (!AssetIdentityUtility.TryCaptureFromPath(assetPath, out string g, out long fid, out _, out _, out _, out _, out bool main)) return false;
            lock (_sync) return FindEntryForCaptureLocked(g, fid, main) != null;
        }

        private FavoriteEntry FindEntryForCaptureLocked(string g, long fid, bool main) =>
            FindEntryByIdentityLocked(g, fid) ?? (main && fid != 0 ? FindEntryByIdentityLocked(g, 0) : null);

        public IReadOnlyList<FavoriteEntry> GetEntriesInGroup(string groupId)
        {
            lock (_sync)
            {
                if (!string.IsNullOrEmpty(groupId)) return GetGroupLocked(groupId) == null ? Array.Empty<FavoriteEntry>() : _document.entries.FindAll(e => e.groupIds.Contains(groupId));
                var valid = new HashSet<string>(_document.groups.Select(g => g.id));
                return _document.entries.FindAll(e => !e.groupIds.Exists(valid.Contains));
            }
        }

        public IReadOnlyList<string> GetGroupNamesForEntry(FavoriteEntry entry)
        {
            if (entry?.groupIds == null) return Array.Empty<string>();
            lock (_sync) return _document.groups.Where(g => entry.groupIds.Contains(g.id)).Select(g => g.name).ToArray();
        }

        public FavoriteGroup CreateGroup(string name, FavoriteColorTag color = FavoriteColorTag.Slate)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            FavoriteGroup created = null;
            return MutateLocked(() => { created = AppendGroupLocked(name, color, false); return true; }) ? created : null;
        }

        private FavoriteGroup AppendGroupLocked(string name, FavoriteColorTag color, bool collapsed, string explicitId = null)
        {
            var g = new FavoriteGroup { id = explicitId ?? Guid.NewGuid().ToString("N"), name = name.Trim(), color = color, collapsed = collapsed, order = _document.groups.Count == 0 ? 0 : _document.groups[^1].order + 1, createdUtcTicks = DateTime.UtcNow.Ticks };
            _document.groups.Add(g); return g;
        }

        public bool RenameGroup(string groupId, string newName) => !string.IsNullOrWhiteSpace(newName) && MutateLocked(() =>
        { var g = GetGroupLocked(groupId); string t = newName.Trim(); if (g == null || g.name == t) return false; g.name = t; return true; });

        public bool SetGroupColor(string groupId, FavoriteColorTag color) => MutateLocked(() =>
        { var g = GetGroupLocked(groupId); if (g == null || g.color == color) return false; g.color = color; return true; });

        public bool UpdateGroup(string groupId, string newName, FavoriteColorTag color) => !string.IsNullOrWhiteSpace(newName) && MutateLocked(() =>
        { var g = GetGroupLocked(groupId); string t = newName.Trim(); if (g == null || (g.name == t && g.color == color)) return false; g.name = t; g.color = color; return true; });

        public bool TryPatchGroup(string groupId, string expectedName, FavoriteColorTag expectedColor, string newName, FavoriteColorTag newColor) => !string.IsNullOrWhiteSpace(newName) && MutateLocked(() =>
        {
            var g = GetGroupLocked(groupId); if (g == null) return false;
            string ne = expectedName?.Trim() ?? string.Empty, nn = newName.Trim();
            bool nc = nn != ne, cc = newColor != expectedColor;
            if ((!nc && !cc) || (nc && g.name != ne) || (cc && g.color != expectedColor)) return false;
            if (nc) g.name = nn; if (cc) g.color = newColor; return true;
        });

        public bool SetGroupCollapsed(string groupId, bool collapsed) => MutateLocked(() =>
        { var g = GetGroupLocked(groupId); if (g == null || g.collapsed == collapsed) return false; g.collapsed = collapsed; return true; });

        public void SetAllGroupsCollapsed(bool collapsed) => MutateLocked(() =>
        { if (!_document.groups.Exists(g => g.collapsed != collapsed)) return false; foreach (var g in _document.groups) g.collapsed = collapsed; return true; });

        public bool MoveGroup(string groupId, int targetIndex) => MutateLocked(() =>
        {
            var g = GetGroupLocked(groupId); if (g == null || _document.groups.Count == 0) return false;
            targetIndex = Math.Max(0, Math.Min(targetIndex, _document.groups.Count - 1));
            if (_document.groups[targetIndex] == g) return false;
            _document.groups.Remove(g); _document.groups.Insert(targetIndex, g);
            for (int i = 0; i < _document.groups.Count; i++) _document.groups[i].order = i;
            return true;
        });

        public bool DeleteGroup(string groupId, bool deleteExclusiveEntries = false) => MutateLocked(() =>
        {
            var g = GetGroupLocked(groupId); if (g == null) return false;
            _document.groups.Remove(g);
            for (int i = _document.entries.Count - 1; i >= 0; i--)
                if (_document.entries[i].groupIds.RemoveAll(id => id == groupId) > 0 && deleteExclusiveEntries && !_document.entries[i].groupIds.Exists(id => GetGroupLocked(id) != null))
                    _document.entries.RemoveAt(i);
            return true;
        });

        public FavoriteEntry AddObject(Object obj, string groupId = null) =>
            AssetIdentityUtility.TryCaptureFromObject(obj, out string g, out long fid, out string p, out string n, out string t, out var k, out bool m) ? AddCaptured(g, fid, p, n, t, k, m, groupId) : null;

        public FavoriteEntry AddPath(string assetPath, string groupId = null) =>
            AssetIdentityUtility.TryCaptureFromPath(assetPath, out string g, out long fid, out string p, out string n, out string t, out var k, out bool m) ? AddCaptured(g, fid, p, n, t, k, m, groupId) : null;

        private delegate bool CaptureHandler<in T>(T item, out string g, out long fid, out string p, out string n, out string t, out FavoriteAssetKind k, out bool main);
        private sealed class KeyCmp : IEqualityComparer<(string G, long F)>
        {
            public static readonly KeyCmp Instance = new();
            public bool Equals((string G, long F) x, (string G, long F) y) => x.F == y.F && string.Equals(x.G, y.G, StringComparison.OrdinalIgnoreCase);
            public int GetHashCode((string G, long F) o) => unchecked((StringComparer.OrdinalIgnoreCase.GetHashCode(o.G ?? string.Empty) * 397) ^ o.F.GetHashCode());
        }
        private readonly struct Cap { public readonly string G, P, N, T; public readonly long F; public readonly FavoriteAssetKind K; public readonly bool M; public Cap(string g, long f, string p, string n, string t, FavoriteAssetKind k, bool m) { G = g; F = f; P = p; N = n; T = t; K = k; M = m; } }
        private readonly struct Plan { public readonly List<FavoriteEntry> News, Adds; public readonly int Existing, Rejected; public Plan(List<FavoriteEntry> n, List<FavoriteEntry> a, int e, int r) { News = n; Adds = a; Existing = e; Rejected = r; } }

        public FavoritesBatchAddResult AddObjects(IEnumerable<Object> objects, string groupId = null) => AddBatch(objects, groupId, AssetIdentityUtility.TryCaptureFromObject);
        public FavoritesBatchAddResult AddPaths(IEnumerable<string> assetPaths, string groupId = null) => AddBatch(assetPaths, groupId, AssetIdentityUtility.TryCaptureFromPath);

        public FavoritesBatchAddResult CreateGroupWithObjects(string groupName, FavoriteColorTag color, IEnumerable<Object> objects, out FavoriteGroup createdGroup)
        {
            createdGroup = null; long ver; bool bad;
            lock (_sync) { bad = !_health.CanWrite || string.IsNullOrWhiteSpace(groupName) || objects == null; ver = _documentVersion; }
            if (bad) return new(0, 0, 0, CountItems(objects), false);
            var caps = CaptureAll(objects, AssetIdentityUtility.TryCaptureFromObject, out int rej);
            bool nc = false, nr = false; FavoritesBatchAddResult res;
            lock (_sync)
            {
                if (!_health.CanWrite || _documentVersion != ver) return new(0, 0, 0, caps.Count + rej, false);
                string gid = Guid.NewGuid().ToString("N");
                var plan = PlanLocked(caps, rej, gid, true);
                if (plan.News.Count == 0 && plan.Adds.Count == 0) return new(0, 0, plan.Existing, plan.Rejected, false);
                var grp = AppendGroupLocked(groupName, color, false, gid);
                ApplyPlanLocked(plan, gid);
                if (!SaveLocked(out nc, out nr)) res = new(0, 0, plan.Existing, plan.Rejected, false);
                else { createdGroup = grp; res = new(plan.News.Count, plan.Adds.Count, plan.Existing, plan.Rejected, true); }
            }
            Raise(nc, nr); return res;
        }

        private static int CountItems<T>(IEnumerable<T> items) => items == null ? 0 : items is ICollection<T> c ? c.Count : items.Count();
        private static List<Cap> CaptureAll<T>(IEnumerable<T> items, CaptureHandler<T> cap, out int rej)
        {
            var list = new List<Cap>(); rej = 0;
            if (items != null) foreach (var x in items) if (cap(x, out string g, out long f, out string p, out string n, out string t, out var k, out bool m)) list.Add(new(g, f, p, n, t, k, m)); else rej++;
            return list;
        }

        private Plan PlanLocked(List<Cap> caps, int rej, string gid, bool hasG)
        {
            var news = new List<FavoriteEntry>(); var adds = new List<FavoriteEntry>(); int ex = 0;
            var idx = new Dictionary<(string, long), FavoriteEntry>(_document.entries.Count, KeyCmp.Instance);
            foreach (var e in _document.entries) if (!string.IsNullOrWhiteSpace(e.guid)) idx[(e.guid, e.localFileId)] = e;
            var addSet = new HashSet<FavoriteEntry>(); var newKeys = new HashSet<(string, long)>(KeyCmp.Instance);
            foreach (var it in caps)
            {
                var key = (it.G, it.F);
                if (!idx.TryGetValue(key, out var e) && it.M && it.F != 0) idx.TryGetValue((it.G, 0), out e);
                if (e != null) { if (hasG && !e.groupIds.Contains(gid) && addSet.Add(e)) adds.Add(e); else ex++; continue; }
                if (!newKeys.Add(key)) { ex++; continue; }
                news.Add(new FavoriteEntry { guid = it.G, localFileId = it.F, lastKnownPath = it.P, lastKnownName = it.N, assetTypeName = it.T, kind = it.K });
            }
            return new(news, adds, ex, rej);
        }

        private void ApplyPlanLocked(Plan plan, string gid)
        {
            bool hasG = !string.IsNullOrEmpty(gid);
            foreach (var e in plan.Adds) e.groupIds.Add(gid);
            foreach (var e in plan.News) { AppendEntryLocked(e); if (hasG) e.groupIds.Add(gid); }
        }

        private FavoritesBatchAddResult AddBatch<T>(IEnumerable<T> items, string groupId, CaptureHandler<T> cap)
        {
            bool hasG = !string.IsNullOrEmpty(groupId), isNull = items == null; long ver; bool canW, early;
            lock (_sync) { canW = _health.CanWrite; early = !isNull && (!canW || (hasG && GetGroupLocked(groupId) == null)); ver = _documentVersion; }
            if (isNull) return new(0, 0, 0, 0, canW);
            if (early) return new(0, 0, 0, CountItems(items), false);
            var caps = CaptureAll(items, cap, out int rej);
            bool nc = false, nr = false; FavoritesBatchAddResult res;
            lock (_sync)
            {
                if (!_health.CanWrite || _documentVersion != ver || (hasG && GetGroupLocked(groupId) == null)) return new(0, 0, 0, caps.Count + rej, false);
                var plan = PlanLocked(caps, rej, groupId, hasG);
                if (plan.News.Count == 0 && plan.Adds.Count == 0) return new(0, 0, plan.Existing, plan.Rejected, true);
                ApplyPlanLocked(plan, hasG ? groupId : null);
                res = SaveLocked(out nc, out nr) ? new(plan.News.Count, plan.Adds.Count, plan.Existing, plan.Rejected, true) : new(0, 0, plan.Existing, plan.Rejected, false);
            }
            Raise(nc, nr); return res;
        }

        private FavoriteEntry AddCaptured(string g, long f, string p, string n, string t, FavoriteAssetKind k, bool m, string groupId)
        {
            bool nc = false, nr = false; FavoriteEntry res = null;
            lock (_sync)
            {
                bool hasG = !string.IsNullOrEmpty(groupId);
                if (!_health.CanWrite || (hasG && GetGroupLocked(groupId) == null)) return null;
                var e = FindEntryForCaptureLocked(g, f, m);
                if (e != null) { if (!hasG || e.groupIds.Contains(groupId)) return e; e.groupIds.Add(groupId); res = SaveLocked(out nc, out nr) ? e : null; }
                else { e = new() { guid = g, localFileId = f, lastKnownPath = p, lastKnownName = n, assetTypeName = t, kind = k }; AppendEntryLocked(e); if (hasG) e.groupIds.Add(groupId); res = SaveLocked(out nc, out nr) ? e : null; }
            }
            Raise(nc, nr); return res;
        }

        private void AppendEntryLocked(FavoriteEntry e)
        {
            e.id = Guid.NewGuid().ToString("N"); e.order = _document.entries.Count == 0 ? 0 : _document.entries[^1].order + 1;
            e.addedUtcTicks = DateTime.UtcNow.Ticks; e.groupIds = new(); _document.entries.Add(e);
        }

        public bool AddEntryToGroup(string entryId, string groupId) => !string.IsNullOrEmpty(groupId) && MoveEntryToGroup(entryId, null, groupId);
        public bool RemoveEntryFromGroup(string entryId, string groupId) => !string.IsNullOrEmpty(groupId) && MoveEntryToGroup(entryId, groupId, null);

        public bool MoveEntryToGroup(string entryId, string fromGroupId, string toGroupId) => MutateLocked(() =>
        {
            var e = GetEntryLocked(entryId); if (e == null) return false;
            bool hs = !string.IsNullOrEmpty(fromGroupId), hd = !string.IsNullOrEmpty(toGroupId);
            if (hd && (GetGroupLocked(toGroupId) == null || fromGroupId == toGroupId)) return false;
            if (!hs && !hd) { if (e.groupIds.Count == 0) return false; e.groupIds.Clear(); return true; }
            bool ch = hs && e.groupIds.Remove(fromGroupId);
            if (hd && !e.groupIds.Contains(toGroupId)) { e.groupIds.Add(toGroupId); ch = true; }
            return ch;
        });

        public bool SetAlias(string entryId, string alias) => MutateLocked(() => { var e = GetEntryLocked(entryId); string n = alias?.Trim() ?? string.Empty; if (e == null || e.alias == n) return false; e.alias = n; return true; });
        public bool SetNote(string entryId, string note) => MutateLocked(() => { var e = GetEntryLocked(entryId); string n = note ?? string.Empty; if (e == null || e.note == n) return false; e.note = n; return true; });
        public bool SetEntryColor(string entryId, FavoriteColorTag color) => MutateLocked(() => { var e = GetEntryLocked(entryId); if (e == null || e.color == color) return false; e.color = color; return true; });

        public bool UpdateEntryMetadata(string entryId, string alias, string note, FavoriteColorTag color) => MutateLocked(() =>
        { var e = GetEntryLocked(entryId); if (e == null) return false; string na = alias?.Trim() ?? string.Empty, nn = note ?? string.Empty; if (e.alias == na && e.note == nn && e.color == color) return false; e.alias = na; e.note = nn; e.color = color; return true; });

        public bool TryPatchEntryMetadata(string entryId, string expectedAlias, string expectedNote, FavoriteColorTag expectedColor, string newAlias, string newNote, FavoriteColorTag newColor) => MutateLocked(() =>
        {
            var e = GetEntryLocked(entryId); if (e == null) return false;
            string ea = expectedAlias?.Trim() ?? string.Empty, en = expectedNote ?? string.Empty, na = newAlias?.Trim() ?? string.Empty, nn = newNote ?? string.Empty;
            bool ac = na != ea, nc = nn != en, cc = newColor != expectedColor;
            if ((!ac && !nc && !cc) || (ac && (e.alias ?? string.Empty) != ea) || (nc && (e.note ?? string.Empty) != en) || (cc && e.color != expectedColor)) return false;
            if (ac) e.alias = na; if (nc) e.note = nn; if (cc) e.color = newColor; return true;
        });

        public bool RebindEntry(string entryId, Object replacement) =>
            AssetIdentityUtility.TryCaptureFromObject(replacement, out string g, out long f, out string p, out string n, out string t, out var k, out bool main) && MutateLocked(() =>
            {
                var e = GetEntryLocked(entryId); if (e == null) return false;
                var ex = FindEntryForCaptureLocked(g, f, main);
                if (ex != null && (ex != e || (e.lastKnownPath == p && e.lastKnownName == n && e.assetTypeName == t && e.kind == k))) return false;
                e.guid = g; e.localFileId = f; e.lastKnownPath = p; e.lastKnownName = n; e.assetTypeName = t; e.kind = k; return true;
            });

        public bool RemoveEntry(string entryId) => MutateLocked(() => GetEntryLocked(entryId) is { } e && _document.entries.Remove(e));

        public int RemoveMissingEntries() { int removed = 0; MutateLocked(() => (removed = _document.entries.RemoveAll(e => !AssetIdentityUtility.Resolve(e).IsAvailable)) > 0); return removed; }

        public string ExportGroupJson(string groupId)
        {
            lock (_sync) return GetGroupLocked(groupId) is not { } g ? string.Empty
                : JsonUtility.ToJson(new FavoriteGroupTransferDocument { group = g, entries = _document.entries.FindAll(e => e.groupIds.Contains(groupId)) }, true);
        }

        public bool TryImportGroupJson(string json, out FavoriteGroup importedGroup, out int importedCount, out string error)
        {
            importedGroup = null; importedCount = 0;
            var t = FavoritesStorage.Parse<FavoriteGroupTransferDocument>(json);
            if (t == null || t.schemaVersion != CurrentSchemaVersion || string.IsNullOrWhiteSpace(t.group?.name) || t.entries == null || t.entries.Exists(e => e == null || string.IsNullOrWhiteSpace(e.guid)))
            { error = "收藏分组格式无效或版本不受支持。"; return false; }

            bool nc = false, nr = false, ok = false; error = string.Empty;
            lock (_sync)
            {
                if (!_health.CanWrite) { error = _health.WarningMessage; return false; }
                var flags = new Dictionary<string, (bool Z, bool NZ)>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in _document.entries)
                {
                    if (string.IsNullOrWhiteSpace(e.guid)) continue;
                    flags.TryGetValue(e.guid, out var f);
                    if (e.localFileId == 0) f.Z = true; else f.NZ = true;
                    flags[e.guid] = f;
                }
                foreach (var inc in t.entries)
                {
                    string path = AssetDatabase.GUIDToAssetPath(inc.guid);
                    if (!string.IsNullOrEmpty(path))
                    {
                        if (AssetDatabase.IsValidFolder(path)) { inc.localFileId = 0; inc.kind = FavoriteAssetKind.Folder; continue; }
                        if (AssetIdentityUtility.TryCaptureFromPath(path, out string vg, out _, out _, out _, out _, out _) && string.Equals(vg, inc.guid, StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    if (FindEntryByIdentityLocked(inc.guid, inc.localFileId) != null) continue;
                    flags.TryGetValue(inc.guid, out var f);
                    if ((inc.localFileId == 0 && f.NZ) || (inc.localFileId != 0 && f.Z))
                    { error = "导入包含当前分支缺失或无法验证主资产身份的歧义记录（同一 GUID 同时存在 0 与非零 localFileId），请在资产可加载后重试。"; return false; }
                    if (inc.localFileId == 0) f.Z = true; else f.NZ = true;
                    flags[inc.guid] = f;
                }

                var grp = AppendGroupLocked(t.group.name, t.group.color, t.group.collapsed); int count = 0;
                foreach (var inc in t.entries)
                {
                    var e = FindMatchingMainOrExactEntryLocked(inc.guid, inc.localFileId);
                    if (e == null) { e = inc; AppendEntryLocked(e); }
                    if (!e.groupIds.Contains(grp.id)) { e.groupIds.Add(grp.id); count++; }
                }
                if (!SaveLocked(out nc, out nr)) error = "无法保存导入的收藏分组。";
                else { importedGroup = grp; importedCount = count; ok = true; }
            }
            Raise(nc, nr); return ok;
        }
    }
}
