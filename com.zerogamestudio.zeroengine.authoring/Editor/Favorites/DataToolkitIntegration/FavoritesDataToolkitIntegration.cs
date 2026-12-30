using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;
using ZeroEngine.Favorites.Editor;
using ZGS.DataToolkit.Editor;
using Object = UnityEngine.Object;

[assembly: InternalsVisibleTo("ZeroEngine.Favorites.DataToolkit.Integration.Tests")]

namespace ZeroEngine.Favorites.DataToolkit.Integration
{
    [InitializeOnLoad]
    internal sealed class FavoritesDataToolkitIntegration : IDataToolkitFavoritesService, IDisposable
    {
        private const int MaxColdResolutionsPerCall = 16;
        private const double FailedResolveBackoffSeconds = 15.0;

        private static readonly int MainThreadId = Thread.CurrentThread.ManagedThreadId;
        private static readonly object LiveInstancesSync = new();
        private static readonly List<WeakReference<FavoritesDataToolkitIntegration>> LiveInstances = new();
        private static readonly FavoritesDataToolkitIntegration Instance;

        private readonly FavoritesStore _store;
        private readonly Func<string, (bool Valid, string Guid, long MainLocalFileId)> _mainIdentityResolver;
        private readonly object _cacheSync = new();

        private Dictionary<string, List<long>> _favoritedLocalIdsByGuid = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string AssetPath, long MainLocalFileId)> _resolvedMainIdCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string AssetPath, double ExpiresAt)> _failedMainIdCache = new(StringComparer.OrdinalIgnoreCase);

        private long _storeMapVersion = 1, _builtStoreMapVersion;
        private int _coldScanCursor, _pendingMainThreadNotify, _disposed;

        public event Action Changed;

        static FavoritesDataToolkitIntegration()
        {
            Instance = new FavoritesDataToolkitIntegration(FavoritesStore.Shared);
            DataToolkitFavoritesRegistry.Register(Instance);
            DataToolkitBridge.RegisterTypedNavigator(TryOpenInDataToolkitTyped);
        }

        internal FavoritesDataToolkitIntegration(
            FavoritesStore store,
            Func<string, (bool Valid, string Guid, long MainLocalFileId)> mainIdentityResolver = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _mainIdentityResolver = mainIdentityResolver ?? ResolveMainIdentityDefault;
            lock (LiveInstancesSync) LiveInstances.Add(new WeakReference<FavoritesDataToolkitIntegration>(this));
            _store.Changed += OnStoreChangedWorkerSafe;
            _store.StateRefreshed += OnStoreChangedWorkerSafe;
            EditorApplication.update += PumpMainThreadNotifications;
        }

        internal bool HasPendingMainThreadNotification => Volatile.Read(ref _pendingMainThreadNotify) != 0;

        public bool IsFavorited(string assetGuid)
        {
            if (string.IsNullOrWhiteSpace(assetGuid)) return false;
            string trimmed = assetGuid.Trim();
            EnsureStoreMapUpToDate();

            lock (_cacheSync)
            {
                if (!_favoritedLocalIdsByGuid.TryGetValue(trimmed, out var ids) || ids.Count == 0) return false;
                if (ids.Contains(0)) return true;
            }
            if (Thread.CurrentThread.ManagedThreadId != MainThreadId) return false;

            long mainId = ResolveMainLocalFileIdCached(trimmed);
            if (mainId == 0) return false;
            lock (_cacheSync) return _favoritedLocalIdsByGuid.TryGetValue(trimmed, out var latest) && latest.Contains(mainId);
        }

        public IReadOnlyCollection<string> GetFavoritedGuids()
        {
            EnsureStoreMapUpToDate();
            List<string> candidates;
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_cacheSync)
            {
                if (_favoritedLocalIdsByGuid.Count == 0) return result;
                candidates = new List<string>(_favoritedLocalIdsByGuid.Count);
                foreach (var kvp in _favoritedLocalIdsByGuid)
                    if (kvp.Value.Contains(0)) result.Add(kvp.Key); else candidates.Add(kvp.Key);
            }
            if (Thread.CurrentThread.ManagedThreadId != MainThreadId) return result;

            int coldCount = 0, count = candidates.Count, start = count > 0 ? (_coldScanCursor % count + count) % count : 0;
            int firstDeferred = -1, lastCold = start;
            bool deferredMore = false;
            double now = EditorApplication.timeSinceStartup;

            for (int offset = 0; offset < count; offset++)
            {
                int idx = (start + offset) % count;
                string guid = candidates[idx];
                string path = AssetDatabase.GUIDToAssetPath(guid) ?? string.Empty;
                if (string.IsNullOrEmpty(path)) continue;
                Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (mainType == null || !typeof(ScriptableObject).IsAssignableFrom(mainType)) continue;

                bool cached, failed;
                lock (_cacheSync)
                {
                    cached = _resolvedMainIdCache.TryGetValue(guid, out var c) && string.Equals(c.AssetPath, path, StringComparison.OrdinalIgnoreCase) && c.MainLocalFileId != 0;
                    failed = !cached && _failedMainIdCache.TryGetValue(guid, out var f) && string.Equals(f.AssetPath, path, StringComparison.OrdinalIgnoreCase) && now < f.ExpiresAt;
                }
                if (failed) continue;
                if (!cached)
                {
                    if (coldCount >= MaxColdResolutionsPerCall)
                    {
                        deferredMore = true;
                        if (firstDeferred < 0) firstDeferred = idx;
                        continue;
                    }
                    coldCount++;
                    lastCold = (idx + 1) % count;
                }
                if (IsFavorited(guid)) result.Add(guid);
            }

            if (count > 0) _coldScanCursor = firstDeferred >= 0 ? firstDeferred : lastCold;
            if (deferredMore) Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
            return result;
        }

        public bool ToggleFavorite(Object asset, out bool isNowFavorited, out string statusMessage)
        {
            isNowFavorited = false; statusMessage = string.Empty;
            if (asset == null) return false;
            if (!AssetDatabase.IsMainAsset(asset)) { statusMessage = "当前仅支持在 Data Manager 中收藏主资产，子资产请在 Project 窗口单独收藏。"; return false; }
            string path = AssetDatabase.GetAssetPath(asset);
            return ToggleCore(path, asset, asset.name, out isNowFavorited, out statusMessage);
        }

        public bool ToggleFavoriteByPath(string assetPath, out bool isNowFavorited, out string statusMessage) =>
            ToggleCore(assetPath, null, null, out isNowFavorited, out statusMessage);

        private bool ToggleCore(string path, Object asset, string label, out bool isNowFavorited, out string statusMessage)
        {
            isNowFavorited = false; statusMessage = string.Empty;
            if (string.IsNullOrWhiteSpace(path)) return false;
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid)) return false;

            InvalidateResolvedMainId(guid);
            string suffix = string.IsNullOrEmpty(label) ? string.Empty : $"：{label}";
            var existing = _store.FindMainEntryByGuid(guid);
            if (existing != null)
            {
                bool removed = _store.RemoveEntry(existing.id);
                Interlocked.Increment(ref _storeMapVersion);
                isNowFavorited = !removed;
                statusMessage = removed ? "已移出个人收藏" + suffix : (string.IsNullOrEmpty(_store.Health.WarningMessage) ? "移出收藏失败" : _store.Health.WarningMessage);
                return removed;
            }
            var added = asset != null ? _store.AddObject(asset) : _store.AddPath(path);
            Interlocked.Increment(ref _storeMapVersion);
            isNowFavorited = added != null;
            statusMessage = added != null ? "已加入个人收藏" + suffix : (string.IsNullOrEmpty(_store.Health.WarningMessage) ? "加入收藏失败" : _store.Health.WarningMessage);
            return added != null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _store.Changed -= OnStoreChangedWorkerSafe;
            _store.StateRefreshed -= OnStoreChangedWorkerSafe;
            EditorApplication.update -= PumpMainThreadNotifications;
            Interlocked.Exchange(ref _pendingMainThreadNotify, 0);
        }

        internal void PumpMainThreadNotificationsForTests() => PumpMainThreadNotifications();

        internal void NotifyAssetPathsChanged(params string[] paths)
        {
            if (Volatile.Read(ref _disposed) != 0 || paths == null || paths.Length == 0) return;
            EnsureStoreMapUpToDate();
            bool affected = false;
            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path)) continue;
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid)) continue;
                lock (_cacheSync)
                    if (_resolvedMainIdCache.Remove(guid) | _failedMainIdCache.Remove(guid) | _favoritedLocalIdsByGuid.ContainsKey(guid))
                        affected = true;
            }
            if (affected) Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
        }

        internal static void BroadcastAssetPathsChanged(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            List<FavoritesDataToolkitIntegration> active = null;
            lock (LiveInstancesSync)
            {
                for (int i = LiveInstances.Count - 1; i >= 0; i--)
                {
                    if (LiveInstances[i].TryGetTarget(out var inst) && Volatile.Read(ref inst._disposed) == 0)
                        (active ??= new List<FavoritesDataToolkitIntegration>()).Add(inst);
                    else LiveInstances.RemoveAt(i);
                }
            }
            if (active == null) return;
            foreach (var inst in active)
            {
                inst.NotifyAssetPathsChanged(imported);
                inst.NotifyAssetPathsChanged(moved);
                inst.InvalidateDeletedOrMovedPaths(deleted);
                inst.InvalidateDeletedOrMovedPaths(movedFrom);
            }
        }

        private void InvalidateDeletedOrMovedPaths(string[] paths)
        {
            if (Volatile.Read(ref _disposed) != 0 || paths == null || paths.Length == 0) return;
            bool affected = false;
            lock (_cacheSync)
            {
                if (_resolvedMainIdCache.Count == 0 && _failedMainIdCache.Count == 0) return;
                var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                affected |= RemoveByPath(_resolvedMainIdCache, set);
                affected |= RemoveByPath(_failedMainIdCache, set);
            }
            if (affected) Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
        }

        private static bool RemoveByPath<T>(Dictionary<string, (string AssetPath, T Value)> map, HashSet<string> paths)
        {
            List<string> keys = null;
            foreach (var kvp in map)
                if (!string.IsNullOrEmpty(kvp.Value.AssetPath) && paths.Contains(kvp.Value.AssetPath))
                    (keys ??= new List<string>()).Add(kvp.Key);
            if (keys == null) return false;
            foreach (string k in keys) map.Remove(k);
            return true;
        }

        private static bool TryOpenInDataToolkitTyped(Object asset, IEditorWorkspaceRouteNavigator nav)
        {
            var status = DataToolkitNavigation.TryOpenAsset(asset, nav);
            return status == DataToolkitNavigationStatus.Accepted || status == DataToolkitNavigationStatus.Resolved;
        }

        private void OnStoreChangedWorkerSafe()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Interlocked.Increment(ref _storeMapVersion);
            Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
        }

        private void PumpMainThreadNotifications()
        {
            if (Volatile.Read(ref _pendingMainThreadNotify) == 0 || Volatile.Read(ref _disposed) != 0) return;
            if (Interlocked.Exchange(ref _pendingMainThreadNotify, 0) == 0) return;
            var listeners = Changed;
            if (listeners == null) return;
            EnsureStoreMapUpToDate();
            listeners.Invoke();
        }

        private void InvalidateResolvedMainId(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return;
            lock (_cacheSync) { _resolvedMainIdCache.Remove(guid); _failedMainIdCache.Remove(guid); }
        }

        private void EnsureStoreMapUpToDate()
        {
            long targetVer = Interlocked.Read(ref _storeMapVersion);
            lock (_cacheSync) { if (_builtStoreMapVersion == targetVer) return; }

            var entries = _store.Entries;
            var map = new Dictionary<string, List<long>>(entries.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null || string.IsNullOrEmpty(e.guid)) continue;
                if (!map.TryGetValue(e.guid, out var list)) map[e.guid] = list = new List<long>(2);
                list.Add(e.localFileId);
            }
            lock (_cacheSync)
            {
                _favoritedLocalIdsByGuid = map;
                _builtStoreMapVersion = targetVer;
                PruneStale(_resolvedMainIdCache, map);
                PruneStale(_failedMainIdCache, map);
            }
        }

        private static void PruneStale<T>(Dictionary<string, T> cache, Dictionary<string, List<long>> valid)
        {
            if (cache.Count == 0) return;
            List<string> stale = null;
            foreach (string k in cache.Keys) if (!valid.ContainsKey(k)) (stale ??= new List<string>()).Add(k);
            if (stale != null) foreach (string k in stale) cache.Remove(k);
        }

        private long ResolveMainLocalFileIdCached(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid) ?? string.Empty;
            if (string.IsNullOrEmpty(path)) { InvalidateResolvedMainId(guid); return 0; }
            double now = EditorApplication.timeSinceStartup;
            lock (_cacheSync)
            {
                if (_resolvedMainIdCache.TryGetValue(guid, out var c) && string.Equals(c.AssetPath, path, StringComparison.OrdinalIgnoreCase) && c.MainLocalFileId != 0)
                    return c.MainLocalFileId;
                if (_failedMainIdCache.TryGetValue(guid, out var f) && string.Equals(f.AssetPath, path, StringComparison.OrdinalIgnoreCase) && now < f.ExpiresAt)
                    return 0;
            }
            var r = _mainIdentityResolver(path);
            if (!r.Valid || !string.Equals(r.Guid, guid, StringComparison.OrdinalIgnoreCase) || r.MainLocalFileId == 0)
            {
                lock (_cacheSync) _failedMainIdCache[guid] = (path, now + FailedResolveBackoffSeconds);
                return 0;
            }
            lock (_cacheSync) { _failedMainIdCache.Remove(guid); _resolvedMainIdCache[guid] = (path, r.MainLocalFileId); }
            return r.MainLocalFileId;
        }

        private static (bool Valid, string Guid, long MainLocalFileId) ResolveMainIdentityDefault(string assetPath) =>
            AssetIdentityUtility.TryCaptureFromPath(assetPath, out string g, out long id, out _, out _, out _, out _)
                ? (true, g, id) : (false, string.Empty, 0);
    }

    internal sealed class FavoritesIntegrationAssetPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom) =>
            FavoritesDataToolkitIntegration.BroadcastAssetPathsChanged(imported, deleted, moved, movedFrom);
    }
}
