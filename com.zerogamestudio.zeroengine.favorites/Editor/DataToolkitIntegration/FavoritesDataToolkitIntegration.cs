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
    /// <summary>
    /// Optional bridge assembly (compiled only when Data Toolkit 3.0+ is installed) connecting
    /// <see cref="FavoritesStore"/> to <see cref="DataToolkitFavoritesRegistry"/> and versioned
    /// cold-start-safe <see cref="DataToolkitNavigation"/> without introducing circular dependencies.
    /// </summary>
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

        // Pure-memory O(N) map built from FavoritesStore.Entries (zero AssetDatabase calls).
        private Dictionary<string, List<long>> _favoritedLocalIdsByGuid = new(StringComparer.OrdinalIgnoreCase);
        // Per-GUID cached main-asset localFileId (invalidated only on asset reimport/move/delete for that GUID).
        private readonly Dictionary<string, (string AssetPath, long MainLocalFileId)> _resolvedMainIdCache = new(StringComparer.OrdinalIgnoreCase);
        // Short-lived negative cache for existing on-disk assets whose identity resolution failed,
        // preventing repeated failures from starving subsequent candidates or spinning notifications.
        private readonly Dictionary<string, (string AssetPath, double ExpiresAt)> _failedMainIdCache = new(StringComparer.OrdinalIgnoreCase);

        private long _storeMapVersion = 1;
        private long _builtStoreMapVersion;
        private int _coldScanCursor;
        private int _pendingMainThreadNotify;
        private int _disposed;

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
            RegisterInstance(this);
            _store.Changed += OnStoreChangedWorkerSafe;
            _store.StateRefreshed += OnStoreChangedWorkerSafe;
            EditorApplication.update += PumpMainThreadNotifications;
        }

        internal bool HasPendingMainThreadNotification => Volatile.Read(ref _pendingMainThreadNotify) != 0;

        public bool IsFavorited(string assetGuid)
        {
            if (string.IsNullOrWhiteSpace(assetGuid))
                return false;

            string trimmed = assetGuid.Trim();
            EnsureStoreMapUpToDate();

            List<long> localIds;
            lock (_cacheSync)
            {
                if (!_favoritedLocalIdsByGuid.TryGetValue(trimmed, out localIds) || localIds.Count == 0)
                    return false;
                // Legacy or folder main-asset record (localFileId == 0): O(1), zero AssetDatabase calls.
                for (int i = 0; i < localIds.Count; i++)
                {
                    if (localIds[i] == 0)
                        return true;
                }
            }

            // Only GUIDs that actually have a non-zero favorite record reach main-identity resolution.
            if (Thread.CurrentThread.ManagedThreadId != MainThreadId)
                return false;

            long mainLocalFileId = ResolveMainLocalFileIdCached(trimmed);
            if (mainLocalFileId == 0)
                return false;

            lock (_cacheSync)
            {
                return _favoritedLocalIdsByGuid.TryGetValue(trimmed, out var latestIds) &&
                       latestIds.Contains(mainLocalFileId);
            }
        }

        public IReadOnlyCollection<string> GetFavoritedGuids()
        {
            EnsureStoreMapUpToDate();
            List<string> candidateGuids;
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            lock (_cacheSync)
            {
                if (_favoritedLocalIdsByGuid.Count == 0)
                    return result;

                candidateGuids = new List<string>(_favoritedLocalIdsByGuid.Count);
                foreach (var kvp in _favoritedLocalIdsByGuid)
                {
                    bool hasZero = false;
                    for (int i = 0; i < kvp.Value.Count; i++)
                    {
                        if (kvp.Value[i] == 0)
                        {
                            hasZero = true;
                            break;
                        }
                    }

                    if (hasZero)
                        result.Add(kvp.Key);
                    else
                        candidateGuids.Add(kvp.Key);
                }
            }

            if (Thread.CurrentThread.ManagedThreadId != MainThreadId)
                return result;

            int coldResolutions = 0;
            bool deferredMore = false;
            int count = candidateGuids.Count;
            int startIndex = count > 0 ? (_coldScanCursor % count + count) % count : 0;
            int firstDeferredCursor = -1;
            int lastColdCursor = startIndex;
            double now = EditorApplication.timeSinceStartup;

            for (int offset = 0; offset < count; offset++)
            {
                int idx = (startIndex + offset) % count;
                string guid = candidateGuids[idx];
                string path = AssetDatabase.GUIDToAssetPath(guid) ?? string.Empty;
                if (string.IsNullOrEmpty(path))
                    continue;

                // Zero-load metadata filter: Data Manager only displays ScriptableObject data assets,
                // so favorited Textures/Prefabs/Scenes/Materials never trigger LoadMainAssetAtPath!
                Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (mainType == null || !typeof(ScriptableObject).IsAssignableFrom(mainType))
                    continue;

                bool alreadyCached;
                bool recentlyFailed;
                lock (_cacheSync)
                {
                    alreadyCached = _resolvedMainIdCache.TryGetValue(guid, out var cached) &&
                                    string.Equals(cached.AssetPath, path, StringComparison.OrdinalIgnoreCase) &&
                                    cached.MainLocalFileId != 0;
                    recentlyFailed = !alreadyCached &&
                                     _failedMainIdCache.TryGetValue(guid, out var failed) &&
                                     string.Equals(failed.AssetPath, path, StringComparison.OrdinalIgnoreCase) &&
                                     now < failed.ExpiresAt;
                }

                if (recentlyFailed)
                    continue;

                if (!alreadyCached)
                {
                    if (coldResolutions >= MaxColdResolutionsPerCall)
                    {
                        deferredMore = true;
                        if (firstDeferredCursor < 0)
                            firstDeferredCursor = idx;
                        // Keep scanning so already-cached valid favorites are still returned on this pass.
                        continue;
                    }
                    coldResolutions++;
                    lastColdCursor = (idx + 1) % count;
                }

                if (IsFavorited(guid))
                    result.Add(guid);
            }

            if (count > 0)
                _coldScanCursor = firstDeferredCursor >= 0 ? firstDeferredCursor : lastColdCursor;

            if (deferredMore)
                Interlocked.Exchange(ref _pendingMainThreadNotify, 1);

            return result;
        }

        public bool ToggleFavorite(Object asset, out bool isNowFavorited, out string statusMessage)
        {
            isNowFavorited = false;
            statusMessage = string.Empty;
            if (asset == null)
                return false;

            // Sub-assets have distinct localFileIds and must never touch or delete the main asset's favorite.
            if (!AssetDatabase.IsMainAsset(asset))
            {
                statusMessage = "当前仅支持在 Data Manager 中收藏主资产，子资产请在 Project 窗口单独收藏。";
                return false;
            }

            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path))
                return false;

            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
                return false;

            InvalidateResolvedMainId(guid);
            var existing = _store.FindMainEntryByGuid(guid);
            if (existing != null)
            {
                bool removed = _store.RemoveEntry(existing.id);
                MarkStoreMapDirty();
                isNowFavorited = !removed;
                statusMessage = removed
                    ? $"已移出个人收藏：{asset.name}"
                    : (string.IsNullOrEmpty(_store.Health.WarningMessage) ? "移出收藏失败" : _store.Health.WarningMessage);
                return removed;
            }

            var added = _store.AddObject(asset);
            MarkStoreMapDirty();
            isNowFavorited = added != null;
            statusMessage = added != null
                ? $"已加入个人收藏：{asset.name}"
                : (string.IsNullOrEmpty(_store.Health.WarningMessage) ? "加入收藏失败" : _store.Health.WarningMessage);
            return added != null;
        }

        public bool ToggleFavoriteByPath(string assetPath, out bool isNowFavorited, out string statusMessage)
        {
            isNowFavorited = false;
            statusMessage = string.Empty;
            if (string.IsNullOrWhiteSpace(assetPath))
                return false;

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrEmpty(guid))
                return false;

            InvalidateResolvedMainId(guid);
            var existing = _store.FindMainEntryByGuid(guid);
            if (existing != null)
            {
                bool removed = _store.RemoveEntry(existing.id);
                MarkStoreMapDirty();
                isNowFavorited = !removed;
                statusMessage = removed
                    ? "已移出个人收藏"
                    : (string.IsNullOrEmpty(_store.Health.WarningMessage) ? "移出收藏失败" : _store.Health.WarningMessage);
                return removed;
            }

            var added = _store.AddPath(assetPath);
            MarkStoreMapDirty();
            isNowFavorited = added != null;
            statusMessage = added != null
                ? "已加入个人收藏"
                : (string.IsNullOrEmpty(_store.Health.WarningMessage) ? "加入收藏失败" : _store.Health.WarningMessage);
            return added != null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _store.Changed -= OnStoreChangedWorkerSafe;
            _store.StateRefreshed -= OnStoreChangedWorkerSafe;
            EditorApplication.update -= PumpMainThreadNotifications;
            Interlocked.Exchange(ref _pendingMainThreadNotify, 0);
        }

        internal void PumpMainThreadNotificationsForTests()
        {
            PumpMainThreadNotifications();
        }

        internal void NotifyAssetPathsChanged(params string[] paths)
        {
            if (Volatile.Read(ref _disposed) != 0 || paths == null || paths.Length == 0)
                return;

            EnsureStoreMapUpToDate();
            bool anyFavoritedAffected = false;
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (string.IsNullOrEmpty(path))
                    continue;
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (string.IsNullOrEmpty(guid))
                    continue;

                lock (_cacheSync)
                {
                    bool removedResolved = _resolvedMainIdCache.Remove(guid);
                    bool removedFailed = _failedMainIdCache.Remove(guid);
                    if (removedResolved || removedFailed || _favoritedLocalIdsByGuid.ContainsKey(guid))
                        anyFavoritedAffected = true;
                }
            }

            if (anyFavoritedAffected)
                Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
        }

        internal static void BroadcastAssetPathsChanged(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            List<FavoritesDataToolkitIntegration> active = null;
            lock (LiveInstancesSync)
            {
                for (int i = LiveInstances.Count - 1; i >= 0; i--)
                {
                    if (LiveInstances[i].TryGetTarget(out var inst) && Volatile.Read(ref inst._disposed) == 0)
                    {
                        active ??= new List<FavoritesDataToolkitIntegration>();
                        active.Add(inst);
                    }
                    else
                    {
                        LiveInstances.RemoveAt(i);
                    }
                }
            }

            if (active == null)
                return;

            for (int i = 0; i < active.Count; i++)
            {
                active[i].NotifyAssetPathsChanged(importedAssets);
                active[i].NotifyAssetPathsChanged(movedAssets);
                active[i].InvalidateDeletedOrMovedPaths(deletedAssets);
                active[i].InvalidateDeletedOrMovedPaths(movedFromAssetPaths);
            }
        }

        private void InvalidateDeletedOrMovedPaths(string[] paths)
        {
            if (Volatile.Read(ref _disposed) != 0 || paths == null || paths.Length == 0)
                return;

            bool anyAffected = false;
            lock (_cacheSync)
            {
                if (_resolvedMainIdCache.Count == 0 && _failedMainIdCache.Count == 0)
                    return;

                var pathSet = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                List<string> toRemove = null;
                foreach (var kvp in _resolvedMainIdCache)
                {
                    if (!string.IsNullOrEmpty(kvp.Value.AssetPath) && pathSet.Contains(kvp.Value.AssetPath))
                    {
                        toRemove ??= new List<string>();
                        toRemove.Add(kvp.Key);
                    }
                }

                if (toRemove != null)
                {
                    for (int i = 0; i < toRemove.Count; i++)
                        _resolvedMainIdCache.Remove(toRemove[i]);
                    anyAffected = true;
                }

                if (_failedMainIdCache.Count > 0)
                {
                    List<string> failedToRemove = null;
                    foreach (var kvp in _failedMainIdCache)
                    {
                        if (!string.IsNullOrEmpty(kvp.Value.AssetPath) && pathSet.Contains(kvp.Value.AssetPath))
                        {
                            failedToRemove ??= new List<string>();
                            failedToRemove.Add(kvp.Key);
                        }
                    }

                    if (failedToRemove != null)
                    {
                        for (int i = 0; i < failedToRemove.Count; i++)
                            _failedMainIdCache.Remove(failedToRemove[i]);
                        anyAffected = true;
                    }
                }
            }

            if (anyAffected)
                Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
        }

        private static void RegisterInstance(FavoritesDataToolkitIntegration instance)
        {
            lock (LiveInstancesSync)
                LiveInstances.Add(new WeakReference<FavoritesDataToolkitIntegration>(instance));
        }

        private static bool TryOpenInDataToolkitTyped(Object asset, IEditorWorkspaceRouteNavigator routeNavigator)
        {
            var status = DataToolkitNavigation.TryOpenAsset(asset, routeNavigator);
            return status == DataToolkitNavigationStatus.Accepted ||
                   status == DataToolkitNavigationStatus.Resolved;
        }

        private void OnStoreChangedWorkerSafe()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            MarkStoreMapDirty();
            // Worker-thread safe: set atomic flag only; EditorApplication.update drains on main thread.
            Interlocked.Exchange(ref _pendingMainThreadNotify, 1);
        }

        private void PumpMainThreadNotifications()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            if (Interlocked.Exchange(ref _pendingMainThreadNotify, 0) == 0)
                return;

            // Avoid unnecessary work if no Data Toolkit session/view is listening.
            var listeners = Changed;
            if (listeners == null)
                return;

            EnsureStoreMapUpToDate();
            listeners.Invoke();
        }

        private void MarkStoreMapDirty()
        {
            Interlocked.Increment(ref _storeMapVersion);
        }

        private void InvalidateResolvedMainId(string guid)
        {
            if (string.IsNullOrEmpty(guid))
                return;
            lock (_cacheSync)
            {
                _resolvedMainIdCache.Remove(guid);
                _failedMainIdCache.Remove(guid);
            }
        }

        private void EnsureStoreMapUpToDate()
        {
            long targetVersion = Interlocked.Read(ref _storeMapVersion);
            lock (_cacheSync)
            {
                if (_builtStoreMapVersion == targetVersion)
                    return;
            }

            // Single O(N) pure-memory pass over FavoritesStore.Entries — zero AssetDatabase/LoadMainAssetAtPath calls!
            var entries = _store.Entries;
            var map = new Dictionary<string, List<long>>(entries.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry == null || string.IsNullOrEmpty(entry.guid))
                    continue;

                if (!map.TryGetValue(entry.guid, out var list))
                {
                    list = new List<long>(2);
                    map[entry.guid] = list;
                }
                list.Add(entry.localFileId);
            }

            lock (_cacheSync)
            {
                _favoritedLocalIdsByGuid = map;
                _builtStoreMapVersion = targetVersion;

                // Prune resolved cache entries for GUIDs no longer present in the store.
                if (_resolvedMainIdCache.Count > 0)
                {
                    List<string> stale = null;
                    foreach (string key in _resolvedMainIdCache.Keys)
                    {
                        if (!map.ContainsKey(key))
                        {
                            stale ??= new List<string>();
                            stale.Add(key);
                        }
                    }

                    if (stale != null)
                    {
                        for (int i = 0; i < stale.Count; i++)
                            _resolvedMainIdCache.Remove(stale[i]);
                    }
                }

                if (_failedMainIdCache.Count > 0)
                {
                    List<string> staleFailed = null;
                    foreach (string key in _failedMainIdCache.Keys)
                    {
                        if (!map.ContainsKey(key))
                        {
                            staleFailed ??= new List<string>();
                            staleFailed.Add(key);
                        }
                    }

                    if (staleFailed != null)
                    {
                        for (int i = 0; i < staleFailed.Count; i++)
                            _failedMainIdCache.Remove(staleFailed[i]);
                    }
                }
            }
        }

        private long ResolveMainLocalFileIdCached(string guid)
        {
            string currentPath = AssetDatabase.GUIDToAssetPath(guid) ?? string.Empty;
            if (string.IsNullOrEmpty(currentPath))
            {
                // Asset is currently offline/missing; do not cache a stale non-match so restoring it heals automatically.
                lock (_cacheSync)
                {
                    _resolvedMainIdCache.Remove(guid);
                    _failedMainIdCache.Remove(guid);
                }
                return 0;
            }

            double now = EditorApplication.timeSinceStartup;
            lock (_cacheSync)
            {
                if (_resolvedMainIdCache.TryGetValue(guid, out var cached) &&
                    string.Equals(cached.AssetPath, currentPath, StringComparison.OrdinalIgnoreCase) &&
                    cached.MainLocalFileId != 0)
                {
                    return cached.MainLocalFileId;
                }

                if (_failedMainIdCache.TryGetValue(guid, out var failed) &&
                    string.Equals(failed.AssetPath, currentPath, StringComparison.OrdinalIgnoreCase) &&
                    now < failed.ExpiresAt)
                {
                    return 0;
                }
            }

            var resolved = _mainIdentityResolver(currentPath);
            if (!resolved.Valid ||
                !string.Equals(resolved.Guid, guid, StringComparison.OrdinalIgnoreCase) ||
                resolved.MainLocalFileId == 0)
            {
                lock (_cacheSync)
                    _failedMainIdCache[guid] = (currentPath, now + FailedResolveBackoffSeconds);
                return 0;
            }

            lock (_cacheSync)
            {
                _failedMainIdCache.Remove(guid);
                _resolvedMainIdCache[guid] = (currentPath, resolved.MainLocalFileId);
            }

            return resolved.MainLocalFileId;
        }

        private static (bool Valid, string Guid, long MainLocalFileId) ResolveMainIdentityDefault(string assetPath)
        {
            if (AssetIdentityUtility.TryCaptureFromPath(
                    assetPath,
                    out string actualGuid,
                    out long mainLocalFileId,
                    out _,
                    out _,
                    out _,
                    out _))
            {
                return (true, actualGuid, mainLocalFileId);
            }

            return (false, string.Empty, 0);
        }
    }

    internal sealed class FavoritesIntegrationAssetPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            FavoritesDataToolkitIntegration.BroadcastAssetPathsChanged(
                importedAssets,
                deletedAssets,
                movedAssets,
                movedFromAssetPaths);
        }
    }
}
