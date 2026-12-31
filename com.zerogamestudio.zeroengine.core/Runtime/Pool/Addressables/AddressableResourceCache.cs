using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;
using UnityAddressables = UnityEngine.AddressableAssets.Addressables;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.Pool.Addressables
{
    public interface IAddressableCacheSession { void InvalidateSession(); void ResetSession(); void ResetEditorContext(); int TrimColdEntriesForMemoryPressure(); }
    public static class AddressableCacheDebug { public static bool Enabled { get; set; } }
    public readonly struct AddressableCacheDebugEntry<T> where T : Object { public AddressableCacheDebugEntry(string key, T asset) { Key = key; Asset = asset; } public string Key { get; } public T Asset { get; } }

    /// <summary>Weak-reference session registry for constructed <see cref="AddressableResourceCache{T}"/> instances.</summary>
    public static class AddressableCacheSessionRegistry
    {
        private static readonly List<WeakReference<IAddressableCacheSession>> Caches = new();
        public static void Register(IAddressableCacheSession cache) { if (cache != null) { PruneDead(); Caches.Add(new WeakReference<IAddressableCacheSession>(cache)); } }
        public static void InvalidateAllSessions() => ForEach(static c => c.InvalidateSession(), false);
        public static void ResetAllEditorContexts() => ForEach(static c => c.ResetEditorContext(), false);
        public static void ResetAllSessions() => ForEach(static c => c.ResetSession(), true);

        public static int TrimColdEntriesForMemoryPressure()
        { int evicted = 0; foreach (var e in Caches.ToArray()) if (e.TryGetTarget(out var c)) evicted += c.TrimColdEntriesForMemoryPressure(); PruneDead(); return evicted; }
        public static WeakReference<IAddressableCacheSession>[] SnapshotForTests() => Caches.ToArray();
        public static void ClearForTests() => Caches.Clear();
        public static void RestoreForTests(IReadOnlyList<WeakReference<IAddressableCacheSession>> snapshot) { Caches.Clear(); if (snapshot != null) for (int i = 0; i < snapshot.Count; i++) if (snapshot[i] != null) Caches.Add(snapshot[i]); }
        public static void SimulatePlayerLoopQuittingForTests(bool quitting) => PoolAddressablesPlayerLoop.SimulateQuittingForTests(quitting);

        private static void PruneDead() => Caches.RemoveAll(static e => !e.TryGetTarget(out _));
        private static void ForEach(Action<IAddressableCacheSession> action, bool prune) { foreach (var e in Caches.ToArray()) if (e.TryGetTarget(out var c)) action(c); if (prune) PruneDead(); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            ResetAllSessions();
            Application.quitting -= InvalidateAllSessions; Application.quitting += InvalidateAllSessions;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged; EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
#endif
        }
#if UNITY_EDITOR
        private static void OnPlayModeStateChanged(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingPlayMode) InvalidateAllSessions(); else if (state == PlayModeStateChange.EnteredEditMode) ResetAllEditorContexts(); }
#endif
    }

    /// <summary>
    /// Generation-fenced LRU cache for Addressables with per-cache <see cref="DeferredResourceReleaseQueue{TResource}"/>,
    /// <see cref="PoolAddressablesPlayerLoop"/>-aligned <c>Update</c> flush vs <c>PostLateUpdate</c> reload barrier,
    /// 4-phase atomic batch unload, <c>PreservedOwners</c>, string-key <c>Object+TryExtract</c>, and borrowed
    /// <c>AssetReference.OperationHandle</c>. Zero third-party async dependencies.
    /// </summary>
    public abstract class AddressableResourceCache<T> : IAddressableCacheSession where T : Object
    {
        private readonly struct PendingDeferredRelease
        {
            public readonly string Key; public readonly AsyncOperationHandle Handle;
            public PendingDeferredRelease(string key, AsyncOperationHandle handle) { Key = key; Handle = handle; }
        }

        private struct RetiredBatchEntry
        {
            public readonly string Key, PoolKey; public readonly (AsyncOperationHandle handle, T obj) Value;
            public readonly ResourceOwnerHandle Owner; public List<ResourceOwnerHandle> Preserved; public readonly bool ShouldDestroy;
            public RetiredBatchEntry(string key, (AsyncOperationHandle handle, T obj) value, ResourceOwnerHandle owner, bool shouldDestroy, string poolKey)
            { Key = key; Value = value; Owner = owner; Preserved = null; ShouldDestroy = shouldDestroy; PoolKey = poolKey; }
        }

        private int _maxCacheSize, _deliveryVersion;
        private readonly bool _destroyPoolOnUnload;
        private readonly Dictionary<string, (AsyncOperationHandle handle, T obj)> _cache = new();
        private readonly Dictionary<string, ResourceOwnerHandle> _ownerTokens = new();
        private readonly Dictionary<string, List<ResourceOwnerHandle>> _preservedOwnerTokens = new();
        private readonly LinkedList<string> _usageOrder = new();
        private readonly Dictionary<string, LinkedListNode<string>> _usageNodes = new();
        private readonly Dictionary<string, Task<T>> _loadingTasks = new();
        private readonly HashSet<string> _startingLoadKeys = new();
        private Dictionary<string, TaskCompletionSource<T>> _reentrantLoadWaiters;
        private readonly Dictionary<Task<T>, string> _pendingLoads = new();
        private readonly Dictionary<string, AsyncOperationHandle> _destroyedReleases = new();
        private readonly Dictionary<string, int> _recentDeliveryVersions = new();
        private readonly List<(string key, int version)> _pendingDeliveryPins = new(8);
        private readonly DeferredResourceReleaseQueue<PendingDeferredRelease> _deferredReleases;
        private readonly Func<bool> _abortDeferredFlushGate;
        private readonly Action<PendingDeferredRelease> _onDeferredEntryReleased;
        private readonly Action<Exception> _onDeferredReleaseError = static ex => Debug.LogException(ex);
        private readonly Action _deferredUpdateTick, _flushDeliveryPinsAction;
        private string _protectedKey;
        private long _loadGeneration;
        private bool _pressureBlocked, _deferredTickRegistered, _deliveryPinFlushScheduled;

        protected AddressableResourceCache(int maxCacheSize, bool destroyPoolOnUnload = false, bool registerSession = true)
        {
            _maxCacheSize = maxCacheSize; _destroyPoolOnUnload = destroyPoolOnUnload;
            _deferredReleases = new DeferredResourceReleaseQueue<PendingDeferredRelease>(ExecuteDeferredRelease);
            _abortDeferredFlushGate = () => IsQuitting; _onDeferredEntryReleased = OnDeferredReleased;
            _deferredUpdateTick = TickDeferredReleases; _flushDeliveryPinsAction = FlushDeliveryPins;
            if (registerSession) AddressableCacheSessionRegistry.Register(this);
        }

        public long SessionVersion => _loadGeneration;
        public string ProtectedKey => _protectedKey;
        public int CacheCount => _cache.Count;
        public int MaxCacheSize => _maxCacheSize;
        public int PendingDeferredReleaseCount => _deferredReleases.PendingCount;
        public bool HasPendingLoads { get { foreach (var load in _pendingLoads.Keys) if (!load.IsCompleted) return true; return false; } }
        public string[] PendingLoadKeys { get { var keys = new List<string>(); foreach (var p in _pendingLoads) if (!p.Key.IsCompleted && !keys.Contains(p.Value)) keys.Add(p.Value); return keys.ToArray(); } }

        protected virtual ResourceOwnerRegistry OwnerRegistry => null;
        protected virtual bool CanStartNewLoad => true;
        protected virtual bool IsQuitting => false;
        protected virtual object ResolveAddressableKey(string key) => key;
        protected abstract bool TryExtract(Object raw, out T typed);
        protected virtual AsyncOperationHandle<TResult> BeginAssetLoad<TResult>(Func<AsyncOperationHandle<TResult>> startLoad) => startLoad();
        protected virtual AsyncOperationHandle<TResult> TrackAssetLoad<TResult>(AsyncOperationHandle<TResult> handle) => handle;
        protected virtual AsyncOperationHandle<TResult> AcquireAddressableHandle<TResult>(AsyncOperationHandle<TResult> handle) => UnityAddressables.ResourceManager.Acquire(handle);
        protected virtual void AcquireAddressableHandle(AsyncOperationHandle handle) => UnityAddressables.ResourceManager.Acquire(handle);
        protected virtual void ReleaseAddressableHandle(AsyncOperationHandle handle) => UnityAddressables.Release(handle);
        protected virtual string ResolvePoolKey(string assetKey, T obj) => obj ? obj.name : assetKey;
        protected virtual bool ShouldDestroyPool(T obj) => false;
        protected virtual bool MatchesPoolKey(string assetKey, T obj, string poolKey) => string.Equals(ResolvePoolKey(assetKey, obj), poolKey, StringComparison.Ordinal);
        protected virtual bool ShouldKeepLoadedUnderCachePressure(T obj) => false;
        protected virtual bool HasActiveRuntimeConsumerForMemoryPressure(string key, T obj) => false;
        protected virtual void OnCachePressureBlocked(int cacheCount, int maxCacheSize, int protectedCount) { }
        protected virtual void OnAssetOwnerRegistered(string key, T asset, ResourceOwnerHandle ownerHandle) { }
        protected virtual void OnBeforeUnload(string key, T asset) { }
        protected virtual void OnUnload(string key, T asset) { }
        protected virtual void DestroyPoolsForOwner(string poolKey, ResourceOwnerHandle ownerHandle) { }
        protected virtual void OnTraceEvent(string stage, string key, AsyncOperationHandle handle, T asset = null, Exception failure = null) { }

        protected virtual ResourceOwnerHandle RegisterAssetOwnership(string key, T asset, AsyncOperationHandle handle)
        { var owner = OwnerRegistry?.RegisterAddressableOwner(asset, handle, key); if (owner != null) OnAssetOwnerRegistered(key, asset, owner); return owner; }

        protected virtual void RetireOwnerHandle(ResourceOwnerHandle ownerHandle, bool destroyIdleClones)
        { if (ownerHandle == null) return; if (OwnerRegistry != null) OwnerRegistry.RetireOwner(ownerHandle, destroyIdleClones); else ownerHandle.Retire(); }

#if UNITY_EDITOR
        protected virtual bool TryLoadEditorFallbackBeforeAddressables(string key, out T typed) { typed = null; return false; }
        protected virtual bool TryLoadEditorFallback(string key, out T typed) { typed = null; return false; }

        protected virtual bool TryLoadEditorFallback(AssetReferenceT<T> reference, out T typed)
        {
            typed = null;
            if (reference == null || string.IsNullOrEmpty(reference.AssetGUID)) return false;
            string path = AssetDatabase.GUIDToAssetPath(reference.AssetGUID);
            typed = !string.IsNullOrEmpty(path) ? AssetDatabase.LoadAssetAtPath<T>(path) : null;
            return typed != null;
        }

        protected virtual async Task<T> TryLoadEditorFallbackWhenNoAddressableLocationAsync(AssetReferenceT<T> reference)
        {
            var locations = UnityAddressables.LoadResourceLocationsAsync(reference.RuntimeKey, typeof(T));
            try { await locations.Task; if (locations.Status == AsyncOperationStatus.Succeeded && locations.Result is { Count: > 0 }) return null; }
            catch (Exception) { }
            finally { UnityAddressables.Release(locations); }
            return TryLoadEditorFallback(reference, out var fallback) ? fallback : null;
        }
#endif

        public async Task WaitForPendingLoadsAsync()
        {
            while (true)
            {
                List<Task<T>> pending = null;
                foreach (var load in _pendingLoads.Keys) if (!load.IsCompleted) (pending ??= new()).Add(load);
                if (pending == null) return;
                for (int i = 0; i < pending.Count; i++) { try { await pending[i]; } catch (Exception) { } }
            }
        }

        public IReadOnlyList<AddressableCacheDebugEntry<T>> GetDebugEntries()
        { var r = new AddressableCacheDebugEntry<T>[_cache.Count]; int i = 0; foreach (var kv in _cache) r[i++] = new AddressableCacheDebugEntry<T>(kv.Key, kv.Value.obj); return r; }

        public void SetMaxCacheSize(int newSize) { _maxCacheSize = newSize; ManageCacheSize(); }
        public void TrimToBudget() => ManageCacheSize();
        public void SetProtectedKey(string key) => _protectedKey = key;
        public bool TryTouchLoaded(string key) => TryGetCachedForDelivery(key, out _);
        public bool TryProtectLoaded(T asset) { if (!asset) return false; foreach (var e in _cache) if (e.Value.obj == asset) { _protectedKey = e.Key; return true; } return false; }

        public bool TryGetCachedForDelivery(string key, out T obj)
        { if (!string.IsNullOrEmpty(key) && _cache.TryGetValue(key, out var c) && c.obj) { TrackUsage(key); MarkDelivered(key); obj = c.obj; return true; } obj = null; return false; }

        public AsyncOperationHandle AcquireLoadedDependencies(string key, T asset) => AcquireLoadedDependencies(key, asset, out _);

        public AsyncOperationHandle AcquireLoadedDependencies(string key, T asset, out ResourceOwnerHandle ownerHandle)
        {
            ownerHandle = null;
            if (string.IsNullOrEmpty(key) || !asset || !_cache.TryGetValue(key, out var entry) || entry.obj != asset || !entry.handle.IsValid()) return default;
            _ownerTokens.TryGetValue(key, out ownerHandle); AcquireAddressableHandle(entry.handle); return entry.handle;
        }

        public bool HasLoadedPoolKey(string poolKey)
        {
            if (string.IsNullOrEmpty(poolKey)) return false;
            if (_cache.TryGetValue(poolKey, out var cached) && cached.obj) return true;
            foreach (var entry in _cache) if (entry.Value.obj && MatchesPoolKey(entry.Key, entry.Value.obj, poolKey)) return true;
            return false;
        }

        public AsyncOperationHandle GetLoadedHandleForDiagnostics(string key) => key != null && _cache.TryGetValue(key, out var e) ? e.handle : default;

        public bool TryFindLoadedForDiagnostics(string key, string prefabName, out string matchedKey, out AsyncOperationHandle handle)
        {
            foreach (var p in _cache) if (p.Value.obj && (p.Key == key || p.Value.obj.name == prefabName)) { matchedKey = p.Key; handle = p.Value.handle; return true; }
            matchedKey = null; handle = default; return false;
        }

        public int TrimColdEntriesForMemoryPressure()
        {
            if (_cache.Count == 0) return 0;
            var candidates = new List<string>();
            for (var n = _usageOrder.First; n != null; n = n.Next) if (IsEligibleForMemoryPressureEviction(n.Value)) candidates.Add(n.Value);
            int evicted = 0;
            for (int i = 0; i < candidates.Count; i++) if (IsEligibleForMemoryPressureEviction(candidates[i])) { Unload(candidates[i], _destroyPoolOnUnload); evicted++; }
            if (_cache.Count <= _maxCacheSize) _pressureBlocked = false;
            return evicted;
        }

        public int FlushDeferredReleasesForTests(int currentFrame, bool flushAll = false) =>
            _deferredReleases.FlushReady(currentFrame, _deferredReleases.CurrentGeneration, _abortDeferredFlushGate, _onDeferredEntryReleased, _onDeferredReleaseError, flushAll);

        public Task<T> LoadAsync(AssetReferenceT<T> reference)
        {
            if (reference != null && reference.RuntimeKeyIsValid()) return LoadOrDeduplicateAsync(reference.AssetGUID, gen => InternalLoadAsync(reference, gen));
            Debug.LogWarning("[AddressableResourceCache] Invalid AssetReference."); return Task.FromResult<T>(null);
        }

        public Task<T> LoadAsync(string key)
        {
            if (!string.IsNullOrEmpty(key)) return LoadOrDeduplicateAsync(key, gen => InternalLoadAsync(key, gen));
            Debug.LogWarning("[AddressableResourceCache] Key is null or empty."); return Task.FromResult<T>(null);
        }

        protected bool IsCurrentLoad(long generation) => generation == _loadGeneration && CanStartNewLoad && !IsQuitting;

        private Task<T> LoadOrDeduplicateAsync(string key, Func<long, Task<T>> loader)
        {
            if (TryGetCachedForDelivery(key, out var cached)) return Task.FromResult(cached);
            long generation = _loadGeneration;
            if (!_loadingTasks.TryGetValue(key, out var loadTask))
            {
                if (!CanStartNewLoad || IsQuitting) return Task.FromResult<T>(null);
                if (_startingLoadKeys.Contains(key))
                {
                    _reentrantLoadWaiters ??= new();
                    if (!_reentrantLoadWaiters.TryGetValue(key, out var waiter)) _reentrantLoadWaiters[key] = waiter = new();
                    return AwaitLoadAsync(key, waiter.Task, generation);
                }
                _startingLoadKeys.Add(key);
                try { loadTask = _cache.ContainsKey(key) || _destroyedReleases.ContainsKey(key) ? ReloadDestroyedAsync(key, generation, loader) : loader(generation); }
                catch (Exception ex) { _startingLoadKeys.Remove(key); FailReentrantWaiter(key, ex); throw; }
                _startingLoadKeys.Remove(key);
                if (generation == _loadGeneration) _loadingTasks[key] = loadTask;
                _pendingLoads[loadTask] = key;
                ForwardReentrantWaiter(key, loadTask);
            }
            return AwaitLoadAsync(key, loadTask, generation);
        }

        private void FailReentrantWaiter(string key, Exception ex)
        { if (_reentrantLoadWaiters != null && _reentrantLoadWaiters.Remove(key, out var w)) w.TrySetException(ex); }

        private void ForwardReentrantWaiter(string key, Task<T> source)
        { if (_reentrantLoadWaiters != null && _reentrantLoadWaiters.Remove(key, out var w)) _ = ForwardWaiterAsync(source, w); }

        private static async Task ForwardWaiterAsync(Task<T> source, TaskCompletionSource<T> waiter)
        { try { waiter.TrySetResult(await source); } catch (Exception ex) { waiter.TrySetException(ex); } }

        private async Task<T> ReloadDestroyedAsync(string key, long generation, Func<long, Task<T>> loader)
        {
            while (IsCurrentLoad(generation))
            {
                if (_destroyedReleases.ContainsKey(key))
                {
                    if (!Application.isPlaying) { FlushDeferredReleasesForTests(Time.frameCount + 1, true); _destroyedReleases.Remove(key); continue; }
                    if (!await PoolAddressablesPlayerLoop.WaitForPostLateUpdateAsync(Time.frameCount + 1)) return null;
                    continue;
                }
                if (!_cache.TryGetValue(key, out var entry)) return await loader(generation);
                if (entry.obj) { TrackUsage(key); return entry.obj; }
                Unload(key, destroyPoolOverride: true);
            }
            return null;
        }

        private async Task<T> AwaitLoadAsync(string key, Task<T> loadTask, long generation)
        {
            try { var result = await loadTask; if (!IsCurrentLoad(generation) || !result) return null; MarkDelivered(key); return result; }
            finally { if (_loadingTasks.TryGetValue(key, out var cur) && ReferenceEquals(cur, loadTask)) _loadingTasks.Remove(key); _pendingLoads.Remove(loadTask); }
        }

        private Task<T> InternalLoadAsync(AssetReferenceT<T> reference, long generation) => ExecuteLoadAsync(reference.AssetGUID, generation, reference, async () =>
        {
            var borrowed = reference.OperationHandle;
            if (borrowed.IsValid() && (!borrowed.IsDone || borrowed.Status == AsyncOperationStatus.Succeeded)) return (TrackAssetLoad(AcquireAddressableHandle(borrowed.Convert<T>())), (T)null);
#if UNITY_EDITOR
            var editorFb = await TryLoadEditorFallbackWhenNoAddressableLocationAsync(reference);
            if (!IsCurrentLoad(generation)) return (default, (T)null);
            if (editorFb) return (default, editorFb);
#endif
            return (BeginAssetLoad(() => UnityAddressables.LoadAssetAsync<T>(reference.RuntimeKey)), (T)null);
        });

        private Task<T> InternalLoadAsync(string key, long generation)
        {
#if UNITY_EDITOR
            if (TryLoadEditorFallbackBeforeAddressables(key, out var editorFb)) return Task.FromResult(IsCurrentLoad(generation) ? editorFb : null);
#endif
            return ExecuteLoadAsync(key, generation, null, () => { object k = ResolveAddressableKey(key); return Task.FromResult((BeginAssetLoad(() => UnityAddressables.LoadAssetAsync<Object>(k)), (T)null)); });
        }

        private async Task<T> ExecuteLoadAsync<TResult>(string key, long generation, AssetReferenceT<T> fallbackRef,
            Func<Task<(AsyncOperationHandle<TResult> handle, T immediate)>> acquire)
        {
            AsyncOperationHandle<TResult> handle = default; bool retained = false;
            try
            {
                var started = await acquire();
                if (started.immediate) return started.immediate;
                handle = started.handle;
                if (!handle.IsValid()) return null;
                OnTraceEvent("load.started", key, handle);
                if (!await AwaitOperationAsync(key, handle, generation))
                {
#if UNITY_EDITOR
                    if (IsCurrentLoad(generation) && (fallbackRef != null ? TryLoadEditorFallback(fallbackRef, out var fb) : TryLoadEditorFallback(key, out fb))) return fb;
#endif
                    return null;
                }
                if (handle.Result == null) return null;
                T obj;
                if (typeof(TResult) == typeof(T)) obj = handle.Result as T;
                else if (!TryExtract(handle.Result as Object, out obj) || !obj)
                { OnTraceEvent("load.type-mismatch", key, handle); Debug.LogError($"[AddressableResourceCache] '{key}' cannot be extracted as {typeof(T)}."); return null; }
                if (!obj) return null;
                CommitLoadedEntry(key, obj, handle, ref retained); return obj;
            }
            catch (OperationCanceledException) when (IsQuitting) { return null; }
            catch (Exception ex) { OnTraceEvent("load.failed", key, handle, failure: ex); throw; }
            finally { if (!retained) ReleaseHandleWithTrace("cache.unretained-release", key, handle); }
        }

        private async Task<bool> AwaitOperationAsync<TResult>(string key, AsyncOperationHandle<TResult> handle, long generation)
        {
            try { await handle.Task; } catch (Exception ex) { if (IsCurrentLoad(generation)) OnTraceEvent("load.failed", key, handle, failure: ex); return false; }
            if (!IsCurrentLoad(generation)) return false;
            if (handle.Status == AsyncOperationStatus.Succeeded) return true;
            OnTraceEvent("load.failed", key, handle, failure: handle.OperationException); return false;
        }

        private void CommitLoadedEntry(string key, T obj, AsyncOperationHandle handle, ref bool retained)
        {
            var ownerToken = RegisterAssetOwnership(key, obj, handle);
            _cache[key] = (handle, obj); retained = true;
            StoreOwnerToken(key, ownerToken); TrackUsage(key);
            OnTraceEvent("load.succeeded", key, handle, obj); ManageCacheSize();
        }

        public void Unload(string key, bool destroyPoolOverride)
        {
            if (!_cache.TryGetValue(key, out var data)) { if (destroyPoolOverride) RetireOwnerList(DetachPreservedOwners(key), true); return; }
            string poolKey = ResolvePoolKey(key, data.obj); bool shouldDestroy = MustDestroyPool(data.obj, destroyPoolOverride);
            _ownerTokens.Remove(key, out var ownerToken); _cache.Remove(key); RemoveUsage(key); _recentDeliveryVersions.Remove(key);
            TrackDestroyedRelease(key, data); ReleaseEntry(key, data, ownerToken, shouldDestroy, poolKey);
        }

        public void Unload(Func<T, bool> predicate, bool destroyPool = false)
        {
            var retired = CollectBatchCandidates(predicate, destroyPool);
            if (retired.Length == 0) return;
            CommitBatchOwnership(retired); DetachRetiredFromCache(retired, true); ReleaseRetiredBatch(retired);
        }

        public void ClearAll(bool destroyPool = false)
        {
            var retired = CollectBatchCandidates(null, destroyPool);
            CommitBatchOwnership(retired);
            var orphaned = DetachOrphanedPreserved(destroyPool, false);
            _cache.Clear(); _ownerTokens.Clear(); ClearUsage(); ClearDeliveryPins(); _pressureBlocked = false;
            ReleaseRetiredBatch(retired, orphaned);
        }

        public void RetireSession(bool destroyPool, Predicate<T> keepLoaded = null)
        {
            InvalidateSession();
            if (keepLoaded == null) { _protectedKey = null; ClearAll(destroyPool); return; }
            var retired = CollectBatchCandidates(obj => !keepLoaded(obj), destroyPool);
            CommitBatchOwnership(retired);
            DetachRetiredFromCache(retired, false);
            var orphaned = DetachOrphanedPreserved(destroyPool, true);
            if (_protectedKey != null && !_cache.ContainsKey(_protectedKey)) _protectedKey = null;
            ClearDeliveryPins(); _pressureBlocked = false;
            ReleaseRetiredBatch(retired, orphaned);
        }

        public void ResetSession()
        {
            InvalidateSession(); _protectedKey = null;
            var retired = new List<KeyValuePair<string, (AsyncOperationHandle handle, T obj)>>(_cache);
            var pendingDeferred = new List<PendingDeferredRelease>();
            var pendingDestroyed = _destroyedReleases.Count > 0 ? new List<KeyValuePair<string, AsyncOperationHandle>>(_destroyedReleases) : null;
            _deferredReleases.ClearAndAdvanceGeneration(pendingDeferred);
            UnregisterDeferredTick(); _destroyedReleases.Clear();
            foreach (var token in _ownerTokens.Values) token?.Retire();
            foreach (var list in _preservedOwnerTokens.Values) for (int i = 0; i < list.Count; i++) list[i]?.Retire();
            _ownerTokens.Clear(); _preservedOwnerTokens.Clear(); _cache.Clear(); ClearUsage(); ClearDeliveryPins(); _deliveryPinFlushScheduled = _pressureBlocked = false;
            Exception first = null;
            for (int i = 0; i < retired.Count; i++) TryReleaseSessionHandle(retired[i].Key, retired[i].Value.handle, ref first);
            HashSet<AsyncOperationHandle> deferredHandles = pendingDestroyed != null ? new HashSet<AsyncOperationHandle>() : null;
            for (int i = 0; i < pendingDeferred.Count; i++) { deferredHandles?.Add(pendingDeferred[i].Handle); TryReleaseSessionHandle(pendingDeferred[i].Key, pendingDeferred[i].Handle, ref first); }
            if (pendingDestroyed != null) for (int i = 0; i < pendingDestroyed.Count; i++) if (deferredHandles.Add(pendingDestroyed[i].Value)) TryReleaseSessionHandle(pendingDestroyed[i].Key, pendingDestroyed[i].Value, ref first);
            if (first != null) ExceptionDispatchInfo.Capture(first).Throw();
        }

        private void TryReleaseSessionHandle(string key, AsyncOperationHandle handle, ref Exception first)
        { try { ReleaseHandleWithTrace("cache.session-release", key, handle); } catch (Exception ex) { first ??= ex; } }

        void IAddressableCacheSession.InvalidateSession() => InvalidateSession();
        int IAddressableCacheSession.TrimColdEntriesForMemoryPressure() => TrimColdEntriesForMemoryPressure();
        void IAddressableCacheSession.ResetEditorContext() { ResetSession(); _pendingLoads.Clear(); _destroyedReleases.Clear(); }
        public void InvalidateSession() { unchecked { _loadGeneration++; } _loadingTasks.Clear(); }

        private List<ResourceOwnerHandle> DetachOrphanedPreserved(bool destroyPool, bool skipCached)
        {
            if ((!destroyPool && !_destroyPoolOnUnload) || _preservedOwnerTokens.Count == 0) return null;
            List<ResourceOwnerHandle> orphaned = null;
            foreach (var key in new List<string>(_preservedOwnerTokens.Keys))
                if (!skipCached || !_cache.ContainsKey(key)) if (DetachPreservedOwners(key) is { } d) (orphaned ??= new()).AddRange(d);
            MarkTokensRetired(orphaned); return orphaned;
        }

        private RetiredBatchEntry[] CollectBatchCandidates(Func<T, bool> shouldUnload, bool destroyPool)
        {
            var selected = new List<RetiredBatchEntry>(shouldUnload == null ? _cache.Count : 4);
            foreach (var entry in _cache)
            {
                if (entry.Value.obj && shouldUnload != null && !shouldUnload(entry.Value.obj)) continue;
                _ownerTokens.TryGetValue(entry.Key, out var owner);
                selected.Add(new RetiredBatchEntry(entry.Key, entry.Value, owner, MustDestroyPool(entry.Value.obj, destroyPool), ResolvePoolKey(entry.Key, entry.Value.obj)));
            }
            return selected.ToArray();
        }

        private void CommitBatchOwnership(RetiredBatchEntry[] retired)
        {
            for (int i = 0; i < retired.Length; i++)
            {
                ref var item = ref retired[i];
                TrackDestroyedRelease(item.Key, item.Value);
                if (item.ShouldDestroy) { item.Preserved = DetachPreservedOwners(item.Key); MarkTokensRetired(item.Preserved); item.Owner?.Retire(); }
                else TrackPreservedOwner(item.Key, item.Owner);
            }
        }

        private void DetachRetiredFromCache(RetiredBatchEntry[] retired, bool removeRecentDeliveries)
        { for (int i = 0; i < retired.Length; i++) { string k = retired[i].Key; _ownerTokens.Remove(k); _cache.Remove(k); RemoveUsage(k); if (removeRecentDeliveries) _recentDeliveryVersions.Remove(k); } }

        private void ReleaseRetiredBatch(RetiredBatchEntry[] retired, List<ResourceOwnerHandle> orphanedPreserved = null)
        {
            Exception first = null;
            for (int i = 0; i < retired.Length; i++) { var e = retired[i]; try { ReleaseEntry(e.Key, e.Value, e.Owner, e.ShouldDestroy, e.PoolKey, true, e.Preserved); } catch (Exception ex) { first ??= ex; } }
            if (orphanedPreserved != null) { try { RetireOwnerList(orphanedPreserved, true); } catch (Exception ex) { first ??= ex; } }
            if (first != null) ExceptionDispatchInfo.Capture(first).Throw();
        }

        private void ReleaseEntry(string key, (AsyncOperationHandle handle, T obj) data, ResourceOwnerHandle ownerToken,
            bool shouldDestroy, string poolKey, bool preservedHandled = false, List<ResourceOwnerHandle> detachedPreserved = null)
        {
            if (!preservedHandled) { if (shouldDestroy) { detachedPreserved = DetachPreservedOwners(key); MarkTokensRetired(detachedPreserved); ownerToken?.Retire(); } else TrackPreservedOwner(key, ownerToken); }
            try
            {
                OnBeforeUnload(key, data.obj);
                if (AddressableCacheDebug.Enabled) Debug.Log($"[AddressableResourceCache] Unload key={key};asset={poolKey};destroyPool={shouldDestroy}");
                OnUnload(key, data.obj);
            }
            finally { CompleteEntryRelease(key, poolKey, data.handle, ownerToken, shouldDestroy, detachedPreserved); }
        }

        private void CompleteEntryRelease(string key, string poolKey, AsyncOperationHandle handle,
            ResourceOwnerHandle ownerToken, bool shouldDestroy, List<ResourceOwnerHandle> detachedPreserved)
        {
            bool deferredScheduled = false; Exception first = null;
            try
            {
                if (shouldDestroy)
                {
                    try { RetireOwnerList(detachedPreserved, true); } catch (Exception ex) { first ??= ex; }
                    try { RetireOwnerHandle(ownerToken, true); } catch (Exception ex) { first ??= ex; }
                    try { DestroyPoolsForOwner(poolKey, ownerToken); } catch (Exception ex) { first ??= ex; }
                    if (Application.isPlaying && handle.IsValid()) { OnTraceEvent("cache.release-scheduled", key, handle); ScheduleDeferredRelease(key, handle); deferredScheduled = true; }
                }
            }
            finally { if (!deferredScheduled) { try { ReleaseHandleWithTrace("cache.release", key, handle); } finally { OnDeferredReleased(new PendingDeferredRelease(key, handle)); } } }
            if (first != null) ExceptionDispatchInfo.Capture(first).Throw();
        }

        private void ScheduleDeferredRelease(string key, AsyncOperationHandle handle)
        { _deferredReleases.Enqueue(new PendingDeferredRelease(key, handle), Time.frameCount); if (!_deferredTickRegistered && Application.isPlaying) { _deferredTickRegistered = true; PoolAddressablesPlayerLoop.RegisterUpdateTick(_deferredUpdateTick); } }
        private void UnregisterDeferredTick() { if (!_deferredTickRegistered) return; _deferredTickRegistered = false; PoolAddressablesPlayerLoop.UnregisterUpdateTick(_deferredUpdateTick); }
        private void TickDeferredReleases()
        {
            if (IsQuitting || _deferredReleases.PendingCount == 0)
            { if (IsQuitting) { _deferredReleases.ClearAndAdvanceGeneration(); _destroyedReleases.Clear(); } UnregisterDeferredTick(); return; }
            _deferredReleases.FlushReady(Time.frameCount, _deferredReleases.CurrentGeneration, _abortDeferredFlushGate, _onDeferredEntryReleased, _onDeferredReleaseError);
            if (IsQuitting) { _deferredReleases.ClearAndAdvanceGeneration(); _destroyedReleases.Clear(); UnregisterDeferredTick(); }
            else if (_deferredReleases.PendingCount == 0) UnregisterDeferredTick();
        }
        private void ExecuteDeferredRelease(PendingDeferredRelease item) => ReleaseHandleWithTrace("cache.release", item.Key, item.Handle);
        private void OnDeferredReleased(PendingDeferredRelease item) { if (_destroyedReleases.TryGetValue(item.Key, out var p) && p.Equals(item.Handle)) _destroyedReleases.Remove(item.Key); }
        private void ReleaseHandleWithTrace(string stagePrefix, string key, AsyncOperationHandle handle) { if (!handle.IsValid()) return; OnTraceEvent(stagePrefix + ".before", key, handle); ReleaseAddressableHandle(handle); OnTraceEvent(stagePrefix + ".after", key, handle); }

        private void ManageCacheSize()
        {
            while (_cache.Count > _maxCacheSize)
            {
                string oldestKey = FindOldestEvictableKey(out int protectedCount);
                if (oldestKey == null) { if (!_pressureBlocked) { _pressureBlocked = true; OnCachePressureBlocked(_cache.Count, _maxCacheSize, protectedCount); } break; }
                Unload(oldestKey, _destroyPoolOnUnload);
            }
            if (_cache.Count <= _maxCacheSize) _pressureBlocked = false;
        }

        private string FindOldestEvictableKey(out int protectedCount)
        {
            protectedCount = 0;
            for (var n = _usageOrder.First; n != null; n = n.Next)
            {
                string k = n.Value;
                if (k == _protectedKey || _loadingTasks.ContainsKey(k) || _startingLoadKeys.Contains(k) || _recentDeliveryVersions.ContainsKey(k) || (_cache.TryGetValue(k, out var d) && d.obj && ShouldKeepLoadedUnderCachePressure(d.obj))) { protectedCount++; continue; }
                return k;
            }
            return null;
        }

        private bool IsEligibleForMemoryPressureEviction(string key) =>
            !string.IsNullOrEmpty(key) && key != _protectedKey && !_loadingTasks.ContainsKey(key) && !_startingLoadKeys.Contains(key) && !_recentDeliveryVersions.ContainsKey(key)
            && _cache.TryGetValue(key, out var d) && (!d.obj || !ShouldKeepLoadedUnderCachePressure(d.obj)) && !HasActiveRuntimeConsumerForMemoryPressure(key, d.obj);
        private void TrackDestroyedRelease(string key, (AsyncOperationHandle handle, T obj) data) { if (!data.obj && data.handle.IsValid() && Application.isPlaying) _destroyedReleases[key] = data.handle; }
        private void StoreOwnerToken(string key, ResourceOwnerHandle ownerToken) { if (_ownerTokens.TryGetValue(key, out var prev) && prev != null && !ReferenceEquals(prev, ownerToken)) TrackPreservedOwner(key, prev); if (ownerToken != null) _ownerTokens[key] = ownerToken; else _ownerTokens.Remove(key); }

        private void TrackPreservedOwner(string key, ResourceOwnerHandle ownerToken)
        {
            if (string.IsNullOrEmpty(key) || ownerToken == null || !ownerToken.IsLive) return;
            if (!_preservedOwnerTokens.TryGetValue(key, out var list)) _preservedOwnerTokens[key] = list = new();
            for (int i = list.Count - 1; i >= 0; i--) if (!list[i].IsLive) list.RemoveAt(i);
            if (!list.Contains(ownerToken)) list.Add(ownerToken);
        }

        private List<ResourceOwnerHandle> DetachPreservedOwners(string key) => !string.IsNullOrEmpty(key) && _preservedOwnerTokens.Remove(key, out var l) ? l : null;
        private static void MarkTokensRetired(List<ResourceOwnerHandle> tokens) { if (tokens != null) for (int i = 0; i < tokens.Count; i++) tokens[i]?.Retire(); }
        private void RetireOwnerList(List<ResourceOwnerHandle> tokens, bool destroyIdleClones)
        {
            if (tokens == null) return;
            MarkTokensRetired(tokens); Exception first = null;
            for (int i = 0; i < tokens.Count; i++) { try { RetireOwnerHandle(tokens[i], destroyIdleClones); } catch (Exception ex) { first ??= ex; } }
            if (first != null) ExceptionDispatchInfo.Capture(first).Throw();
        }

        private void TrackUsage(string key)
        {
            if (_usageNodes.TryGetValue(key, out var existing))
            { if (existing.List == _usageOrder) { if (existing != _usageOrder.Last) { _usageOrder.Remove(existing); _usageOrder.AddLast(existing); } return; } _usageNodes.Remove(key); }
            _usageNodes[key] = _usageOrder.AddLast(key);
        }

        private void RemoveUsage(string key) { if (_usageNodes.Remove(key, out var n) && n.List == _usageOrder) _usageOrder.Remove(n); else _usageOrder.Remove(key); }
        private void ClearUsage() { _usageOrder.Clear(); _usageNodes.Clear(); }
        private void ClearDeliveryPins() { _recentDeliveryVersions.Clear(); _pendingDeliveryPins.Clear(); }
        private void MarkDelivered(string key)
        {
            if (!Application.isPlaying || string.IsNullOrEmpty(key) || !_cache.ContainsKey(key)) return;
            int version = ++_deliveryVersion; _recentDeliveryVersions[key] = version; _pendingDeliveryPins.Add((key, version));
            if (!_deliveryPinFlushScheduled) { _deliveryPinFlushScheduled = true; PoolAddressablesPlayerLoop.SchedulePostLateUpdate(Time.frameCount, _flushDeliveryPinsAction); }
        }
        private void FlushDeliveryPins()
        {
            _deliveryPinFlushScheduled = false; if (_pendingDeliveryPins.Count == 0) return;
            bool removedAny = false;
            for (int i = 0; i < _pendingDeliveryPins.Count; i++) { var (k, v) = _pendingDeliveryPins[i]; if (_recentDeliveryVersions.TryGetValue(k, out var cur) && cur == v) { _recentDeliveryVersions.Remove(k); removedAny = true; } }
            _pendingDeliveryPins.Clear(); if (removedAny) ManageCacheSize();
        }
        private bool MustDestroyPool(T obj, bool force) => force || _destroyPoolOnUnload || !obj || ShouldDestroyPool(obj);

        protected void SeedEntryForTests(string key, T asset, AsyncOperationHandle handle, ResourceOwnerHandle owner, bool touchUsage) { _cache[key] = (handle, asset); if (owner != null) _ownerTokens[key] = owner; if (touchUsage) TrackUsage(key); }
        protected bool ContainsKeyForTests(string key) => key != null && _cache.ContainsKey(key);
        protected void SeedDestroyedReleaseForTests(string key, AsyncOperationHandle h) => _destroyedReleases[key] = h;
        protected int DestroyedReleaseCountForTests => _destroyedReleases.Count;
        protected long DeferredReleaseGenerationForTests => _deferredReleases.CurrentGeneration;
        protected void ScheduleDeferredReleaseForTests(string key, AsyncOperationHandle h) => ScheduleDeferredRelease(key, h);
        protected void ReleaseHandleForTests(AsyncOperationHandle h, string key) { try { ReleaseHandleWithTrace("cache.release", key, h); } finally { OnDeferredReleased(new PendingDeferredRelease(key, h)); } }
        protected void TrackPendingLoadForTests(string key, Task<T> load) => _pendingLoads[load] = key;
        protected void SetLoadingTaskForTests(string key, Task<T> load) => _loadingTasks[key] = load;
        protected bool RemoveLoadingTaskForTests(string key) => _loadingTasks.Remove(key);
        protected bool HasLoadingTaskForTests(string key) => key != null && _loadingTasks.ContainsKey(key);
        protected int LoadingTaskCountForTests => _loadingTasks.Count;
        protected bool RemoveRecentDeliveryVersionForTests(string key) => _recentDeliveryVersions.Remove(key);
    }
}
