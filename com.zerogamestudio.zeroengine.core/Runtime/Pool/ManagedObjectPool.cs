using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using ZeroEngine.Pool.Core;
using Object = UnityEngine.Object;

namespace ZeroEngine.Pool
{
    /// <summary>Zero-allocation read-only telemetry snapshot of a <see cref="ManagedObjectPool"/>.</summary>
    public readonly struct PoolDiagnosticsSnapshot
    {
        public readonly int LiveBucketCount, RetiredBucketCount, TotalIdleCount, TotalActiveCount, AllocatedSlotCount;
        public readonly int EvictableNonEmptyBucketCount, EvictableIdleEmptyBucketCount, NonEvictableBucketCount;
        public readonly long EvictionCount, EvictedInstanceCount, EvictionPassCount, EvictionBackoffSkipCount;

        public PoolDiagnosticsSnapshot(int liveBuckets, int retiredBuckets, int totalIdle, int totalActive, int allocatedSlots,
            int evictableNonEmpty, int evictableIdleEmpty, int nonEvictable, long evictionCount, long evictedInstances, long evictionPasses, long backoffSkips)
        {
            LiveBucketCount = liveBuckets; RetiredBucketCount = retiredBuckets; TotalIdleCount = totalIdle; TotalActiveCount = totalActive; AllocatedSlotCount = allocatedSlots;
            EvictableNonEmptyBucketCount = evictableNonEmpty; EvictableIdleEmptyBucketCount = evictableIdleEmpty; NonEvictableBucketCount = nonEvictable;
            EvictionCount = evictionCount; EvictedInstanceCount = evictedInstances; EvictionPassCount = evictionPasses; EvictionBackoffSkipCount = backoffSkips;
        }
    }

    /// <summary>Instantiable Unity object pool kernel built on <see cref="ZeroEngine.Pool.Core"/> (0 Odin, 0 DOTween).</summary>
    public sealed class ManagedObjectPool : IPoolLeaseOwner, IPoolEvictionExecutor, IDisposable
    {
        private const PoolSlotFlags ActiveOrBusyFlags = PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved | PoolSlotFlags.Returning;

        private readonly PoolBucketTable _buckets;
        private readonly PoolSlotTable<GameObject> _slots;
        private readonly PoolEvictionPlanner _planner;
        private readonly Dictionary<PoolObjectId, int> _prefabIds = new(32);
        private readonly Dictionary<string, int> _explicitKeyIds = new(16, StringComparer.Ordinal);
        private readonly Dictionary<PoolObjectId, int> _instanceToSlot = new(64);
        private readonly HashSet<GameObject> _untrackedReturning = new();
        private readonly List<IPoolLifecycle> _lifecycles = new(4);
        private readonly List<Action<GameObject>> _broadcastListeners = new(4);
        private readonly List<int> _scratchBucketIds = new(16);
        private readonly Predicate<GameObject> _isDestroyedPredicate = static go => !go;
        private static readonly Func<Object, Predicate<Object>, bool> PredicateAdapter = static (obj, pred) => pred(obj);
        private readonly Action<int, GameObject> _removeSlotMappingCallback;
        private readonly Action<Exception> _handleCallbackException;

        private PoolObjectId[] _slotIds;
        private List<int> _idleScratch = new(32);
        private IPoolLifecycle[] _lifecycleSnapshot = Array.Empty<IPoolLifecycle>();
        private Action<GameObject>[] _broadcastSnapshot = Array.Empty<Action<GameObject>>();
        private Transform[] _categoryContainers = new Transform[16];
        private Dictionary<int, Transform> _sparseContainers;
        private ConditionalWeakTable<GameObject, List<Action<GameObject>>> _untrackedListeners;
        private Transform _rootTransform, _activeEvictionOwnerRoot;
        private GameObject _inactiveSpawnStaging;
        private int _nextPrefabKey = 1, _nextExplicitKey = 1, _clearEpoch;
        private long _evictionCount, _evictedInstanceCount;
        private bool _disposed;

        public ManagedObjectPool(Transform rootTransform = null, bool lifo = false, int initialCapacity = 32)
        {
            _rootTransform = rootTransform; _buckets = new PoolBucketTable(initialCapacity, lifo); _slots = new PoolSlotTable<GameObject>(initialCapacity);
            _slotIds = new PoolObjectId[Math.Max(4, initialCapacity)];
            _planner = new PoolEvictionPlanner(_buckets); _removeSlotMappingCallback = RemovePrunedSlotMapping; _handleCallbackException = InvokeExceptionHandler;
        }

        public PoolBucketTable Buckets => _buckets;
        public PoolSlotTable<GameObject> Slots => _slots;
        public PoolEvictionPlanner EvictionPlanner => _planner;
        public Transform RootTransform { get => _rootTransform; set => _rootTransform = value; }
        public PoolEvictionPolicy EvictionPolicy { get; set; } = PoolEvictionPolicy.Disabled;
        public bool LogUntrackedReturnWarning { get; set; }
        public bool TouchBucketOnReturn { get; set; } = true;
        public bool DestroyOnFailedCheckout { get; set; }
        public Func<float> TimeProvider { get; set; }
        public Action<GameObject, Object> OnColdCreate { get; set; }
        public Action<GameObject, Object> OnRentBeforeInitialize { get; set; }
        public Action<GameObject, Vector3, Quaternion, Transform, long> CustomPoseApplier { get; set; }
        public Action<GameObject, bool> CustomActivator { get; set; }
        public Action<GameObject> CustomDeactivator { get; set; }
        public Action<GameObject, Object, int> OnAfterPrepareSpawn { get; set; }
        public Action<GameObject, bool> OnBeforeReturnCleanup { get; set; }
        public Action<GameObject, Object> OnBeforeReturnNotify { get; set; }
        public Predicate<GameObject> ShouldRejectReturn { get; set; }
        public Action<int, GameObject, Object> OnAfterReturnEnqueued { get; set; }
        public Action<GameObject, bool> OnBeforeDestroyInstance { get; set; }
        public Action<int, PoolEvictionReason, int> OnEviction { get; set; }
        public Action<Exception> OnCallbackException { get; set; }
        public long EvictionCount => Interlocked.Read(ref _evictionCount);
        public long EvictedInstanceCount => Interlocked.Read(ref _evictedInstanceCount);
        public bool IsDisposed => _disposed;

        public void ResetTelemetryCounters() { Interlocked.Exchange(ref _evictionCount, 0); Interlocked.Exchange(ref _evictedInstanceCount, 0); }

        public PoolDiagnosticsSnapshot CaptureDiagnosticsSnapshot()
        {
            var lru = _buckets.Lru;
            return new PoolDiagnosticsSnapshot(
                _buckets.LiveBucketCount, _buckets.RetiredBucketCount, _buckets.TotalIdleCount, _buckets.TotalActiveCount, _slots.Count,
                lru.Count(LruPartition.EvictableNonEmpty), lru.Count(LruPartition.EvictableIdleEmpty), lru.Count(LruPartition.NonEvictable),
                EvictionCount, EvictedInstanceCount, _planner.PassCount, _planner.BackoffSkipCount);
        }

        // ---- Identity, Containers, Lifecycles & Listeners ------------------------------------------------

        public static Object NormalizeSourcePrefab(Object source) => PoolObjectIdentity.NormalizeSourcePrefab(source);
        public int GetOrRegisterPrefabKey(Object source) { var n = NormalizeSourcePrefab(source); if (!n) return 0; var id = PoolObjectIdentity.GetId(n); return _prefabIds.TryGetValue(id, out int k) ? k : (_prefabIds[id] = _nextPrefabKey++); }
        public int TryGetPrefabKey(Object source) { var n = NormalizeSourcePrefab(source); return n && _prefabIds.TryGetValue(PoolObjectIdentity.GetId(n), out int k) ? k : 0; }
        public int GetOrRegisterExplicitKey(string explicitKey) => string.IsNullOrEmpty(explicitKey) ? 0 : (_explicitKeyIds.TryGetValue(explicitKey, out int k) ? k : (_explicitKeyIds[explicitKey] = _nextExplicitKey++));
        public int TryGetExplicitKey(string explicitKey) => !string.IsNullOrEmpty(explicitKey) && _explicitKeyIds.TryGetValue(explicitKey, out int k) ? k : 0;
        public void SetCategoryEvictable(int category, bool evictable) => _buckets.SetCategoryEvictable(category, evictable);
        public void RegisterLifecycle(IPoolLifecycle lifecycle) { if (lifecycle == null) throw new ArgumentNullException(nameof(lifecycle)); if (!_lifecycles.Contains(lifecycle)) { _lifecycles.Add(lifecycle); _lifecycleSnapshot = _lifecycles.ToArray(); } }
        public void UnregisterLifecycle(IPoolLifecycle lifecycle) { if (lifecycle != null && _lifecycles.Remove(lifecycle)) _lifecycleSnapshot = _lifecycles.ToArray(); }
        public void RegisterBroadcastReturnListener(Action<GameObject> listener) { if (listener == null) throw new ArgumentNullException(nameof(listener)); if (!_broadcastListeners.Contains(listener)) { _broadcastListeners.Add(listener); _broadcastSnapshot = _broadcastListeners.ToArray(); } }
        public void UnregisterBroadcastReturnListener(Action<GameObject> listener) { if (listener != null && _broadcastListeners.Remove(listener)) _broadcastSnapshot = _broadcastListeners.ToArray(); }
        public void ClearBroadcastReturnListeners() { _broadcastListeners.Clear(); _broadcastSnapshot = Array.Empty<Action<GameObject>>(); }

        public void BindCategoryContainer(int category, Transform container)
        {
            if (category < 0) throw new ArgumentOutOfRangeException(nameof(category));
            if (category >= 64) { if (container) (_sparseContainers ??= new())[category] = container; else _sparseContainers?.Remove(category); return; }
            if (category >= _categoryContainers.Length) { int s = _categoryContainers.Length; while (s <= category) s *= 2; Array.Resize(ref _categoryContainers, s); }
            _categoryContainers[category] = container;
        }

        public Transform GetCategoryContainer(int category) =>
            (uint)category < (uint)_categoryContainers.Length ? (_categoryContainers[category] ? _categoryContainers[category] : _rootTransform)
            : (_sparseContainers != null && _sparseContainers.TryGetValue(category, out var t) && t ? t : _rootTransform);

        public bool AddReturnListener(GameObject go, Action<GameObject> listener)
        {
            if (listener == null || ReferenceEquals(go, null)) return false;
            if (TryGetSlotIndex(go, out int s)) return _slots.AddReturnListener(s, listener);
            (_untrackedListeners ??= new()).GetValue(go, static _ => new List<Action<GameObject>>(1)).Add(listener);
            return true;
        }

        public bool RemoveReturnListener(GameObject go, Action<GameObject> listener)
        {
            if (listener == null || ReferenceEquals(go, null)) return false;
            return TryGetSlotIndex(go, out int s) ? _slots.RemoveReturnListener(s, listener) : _untrackedListeners != null && _untrackedListeners.TryGetValue(go, out var l) && l.Remove(listener);
        }

        public void NotifyReturnListeners(GameObject go)
        {
            if (TryGetSlotIndex(go, out int s)) _slots.InvokeAndClearReturnListeners(s, go, _handleCallbackException);
            else if (_untrackedListeners != null && !ReferenceEquals(go, null) && _untrackedListeners.TryGetValue(go, out var l) && l.Count > 0)
            { var snap = l.ToArray(); l.Clear(); for (int i = 0; i < snap.Length; i++) { try { snap[i](go); } catch (Exception ex) { InvokeExceptionHandler(ex); } } }
            InvokeBroadcastListeners(go);
        }

        // ---- Spawn ---------------------------------------------------------------------------------------

        public T Spawn<T>(T original, Vector3 position, Quaternion rotation, Transform parent = null, int category = 0, int ownerId = 0, string explicitKey = null, bool activateOnSpawn = true, bool knownTweenFree = false) where T : Object =>
            Spawn<T, byte>(original, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, 0, null, knownTweenFree, out _);

        public T Spawn<T, TState>(T original, Vector3 position, Quaternion rotation, Transform parent, int category, int ownerId, string explicitKey, bool activateOnSpawn, TState state, Action<T, TState> initialize, bool knownTweenFree = false) where T : Object =>
            Spawn(original, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, state, initialize, knownTweenFree, out _);

        public PoolSpawnLease SpawnLease(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent = null, int category = 0, int ownerId = 0, string explicitKey = null, bool activateOnSpawn = true, bool knownTweenFree = false)
        { Spawn<GameObject, byte>(prefab, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, 0, null, knownTweenFree, out var lease); return lease; }

        public PoolSpawnLease SpawnLease<TState>(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent, int category, int ownerId, string explicitKey, bool activateOnSpawn, TState state, Action<GameObject, TState> initialize, bool knownTweenFree = false)
        { Spawn(prefab, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, state, initialize, knownTweenFree, out var lease); return lease; }

        public T Spawn<T, TState>(T original, Vector3 position, Quaternion rotation, Transform parent,
            int category, int ownerId, string explicitKey, bool activateOnSpawn,
            TState state, Action<T, TState> initialize, bool knownTweenFree, out PoolSpawnLease lease) where T : Object
        {
            lease = default;
            if (_disposed || !original) return null;
            var normalized = NormalizeSourcePrefab(original);
            if (!normalized) return null;

            int prefabKey = GetOrRegisterPrefabKey(normalized), explicitKeyId = GetOrRegisterExplicitKey(explicitKey);
            float now = GetTime();
            int bucketId = _buckets.Find(prefabKey, explicitKeyId, ownerId);
            if (bucketId < 0)
            {
                string bucketName = !string.IsNullOrEmpty(explicitKey) ? explicitKey : normalized.name;
                bucketId = _buckets.GetOrCreate(prefabKey, explicitKeyId, ownerId, category, bucketName, now, out _);
            }

            if (TryDequeueValidIdle(bucketId, out int slotIndex))
                return CompleteCheckout(slotIndex, bucketId, original, fromPool: true, position, rotation, parent, activateOnSpawn, state, initialize, knownTweenFree, now, out lease);

            if (_buckets.GetIdleCount(bucketId) + _buckets.GetActiveCount(bucketId) >= _buckets.GetMaxCapacity(bucketId)) return null;

            slotIndex = CreateColdSlot(original, prefabKey, bucketId, ownerId, position, rotation, parent ? parent : null, knownTweenFree);
            return slotIndex < 0 ? null : CompleteCheckout(slotIndex, bucketId, original, fromPool: false, position, rotation, parent, activateOnSpawn, state, initialize, knownTweenFree, now, out lease);
        }

        public T TrySpawnFromBucket<T, TState>(int bucketId, Vector3 position, Quaternion rotation, Transform parent, bool activateOnSpawn, TState state, Action<T, TState> initialize, Object sourceForHooks, out PoolSpawnLease lease, Predicate<GameObject> isRetiredOrStale = null, Predicate<Object> isCompatible = null, bool knownTweenFree = false) where T : Object =>
            TrySpawnFromBucket(bucketId, position, rotation, parent, activateOnSpawn, state, initialize, sourceForHooks, out lease, out _, isRetiredOrStale, isCompatible != null ? PredicateAdapter : null, isCompatible, knownTweenFree);

        public T TrySpawnFromBucket<T, TState>(int bucketId, Vector3 position, Quaternion rotation, Transform parent, bool activateOnSpawn, TState state, Action<T, TState> initialize, Object sourceForHooks, out PoolSpawnLease lease, out bool checkoutAborted, Predicate<GameObject> isRetiredOrStale = null, Predicate<Object> isCompatible = null, bool knownTweenFree = false) where T : Object =>
            TrySpawnFromBucket(bucketId, position, rotation, parent, activateOnSpawn, state, initialize, sourceForHooks, out lease, out checkoutAborted, isRetiredOrStale, isCompatible != null ? PredicateAdapter : null, isCompatible, knownTweenFree);

        public T TrySpawnFromBucket<T, TState, TFilterState>(int bucketId, Vector3 position, Quaternion rotation, Transform parent,
            bool activateOnSpawn, TState state, Action<T, TState> initialize, Object sourceForHooks, out PoolSpawnLease lease, out bool checkoutAborted,
            Predicate<GameObject> isRetiredOrStale, Func<Object, TFilterState, bool> isCompatible, TFilterState filterState, bool knownTweenFree = false) where T : Object
        {
            lease = default; checkoutAborted = false;
            if (_disposed || !_buckets.IsLive(bucketId)) return null;
            List<int> retired = null;
            int slotIndex = isRetiredOrStale == null && isCompatible == null
                ? (TryDequeueValidIdle(bucketId, out int s) ? s : -1)
                : ScanCompatibleSlot<T, TFilterState>(bucketId, dequeue: true, isRetiredOrStale, isCompatible, filterState, out _, out retired);
            if (slotIndex < 0) { if (retired != null) DestroyDetachedList(retired, null, null); return null; }
            var spawned = CompleteCheckout(slotIndex, bucketId, sourceForHooks, fromPool: true, position, rotation, parent, activateOnSpawn, state, initialize, knownTweenFree, GetTime(), out lease, retired);
            if (!spawned) checkoutAborted = true;
            return spawned;
        }

        public T TryPeekCompatible<T>(int bucketId, Predicate<GameObject> isRetiredOrStale = null, Predicate<Object> isCompatible = null) where T : Object =>
            TryPeekCompatible<T, Predicate<Object>>(bucketId, isRetiredOrStale, isCompatible != null ? PredicateAdapter : null, isCompatible);

        public T TryPeekCompatible<T, TFilterState>(int bucketId, Predicate<GameObject> isRetiredOrStale, Func<Object, TFilterState, bool> isCompatible, TFilterState filterState) where T : Object
        {
            if (_disposed || !_buckets.IsLive(bucketId) || _buckets.GetIdleCount(bucketId) == 0) return null;
            ScanCompatibleSlot<T, TFilterState>(bucketId, dequeue: false, isRetiredOrStale, isCompatible, filterState, out T match, out var retired);
            if (retired != null) DestroyDetachedList(retired, null, null);
            return match;
        }

        public int PurgeRetiredIdleSlots(IReadOnlyList<int> bucketIds, Predicate<GameObject> isRetiredOrStale)
        {
            if (_disposed || bucketIds == null || bucketIds.Count == 0 || isRetiredOrStale == null) return 0;
            var ids = SnapshotBucketIds(bucketIds);
            List<int> retired = null;
            for (int b = 0; b < ids.Length; b++)
            {
                int bucketId = ids[b];
                if (!_buckets.IsLive(bucketId)) continue;
                int remaining = _buckets.GetIdleCount(bucketId);
                while (TryDequeueInactiveIdle(bucketId, ref remaining, out int slotIndex, out var go))
                {
                    if (isRetiredOrStale(go)) (retired ??= new()).Add(slotIndex);
                    else RequeueIdle(bucketId, slotIndex);
                }
            }
            return retired != null ? DestroyDetachedList(retired, null, null) : 0;
        }

        public T InstantiateInactive<T>(T original, Vector3 position, Quaternion rotation, Transform parent,
            bool activateOnSpawn = false, Action<GameObject, Object> onBeforeDeactivate = null) where T : Object
        {
            if (!original) return null;
            bool hasGo = original is GameObject || original is Component;
            if (activateOnSpawn || !hasGo)
            {
                var immediate = Object.Instantiate(original, position, rotation, parent);
                if (activateOnSpawn && ResolveGameObject(immediate) is { } go) onBeforeDeactivate?.Invoke(go, original);
                return immediate;
            }
            var created = Object.Instantiate(original, position, rotation, GetOrCreateStaging().transform);
            if (ResolveGameObject(created) is { } createdGo)
            {
                onBeforeDeactivate?.Invoke(createdGo, original);
                createdGo.SetActive(false);
                createdGo.transform.SetParent(parent, false);
                createdGo.transform.SetPositionAndRotation(position, rotation);
            }
            return created;
        }

        private int ScanCompatibleSlot<T, TFilterState>(int bucketId, bool dequeue, Predicate<GameObject> isRetiredOrStale,
            Func<Object, TFilterState, bool> isCompatible, TFilterState filterState, out T match, out List<int> retired) where T : Object
        {
            match = null; retired = null;
            int remaining = _buckets.GetIdleCount(bucketId), selected = -1;
            while (TryDequeueInactiveIdle(bucketId, ref remaining, out int slotIndex, out var go))
            {
                if (isRetiredOrStale != null && isRetiredOrStale(go)) { (retired ??= new()).Add(slotIndex); continue; }
                if (!IsSlotBoundTo(slotIndex, go) || !go) continue;
                T typedObj = ResolveTypedReturn<T>(slotIndex, go);
                bool ok = typedObj && (isCompatible == null || isCompatible(typedObj, filterState));
                if (ok && dequeue) { selected = slotIndex; break; }
                if (ok && match == null) match = typedObj;
                RequeueIdle(bucketId, slotIndex);
            }
            return selected;
        }

        private bool TryDequeueInactiveIdle(int bucketId, ref int remaining, out int slotIndex, out GameObject go)
        {
            while (remaining-- > 0 && _buckets.TryDequeueIdle(bucketId, out slotIndex))
            {
                if (!_slots.IsAllocated(slotIndex)) continue;
                ref var slot = ref _slots[slotIndex]; slot.Flags &= ~PoolSlotFlags.Idle;
                go = slot.Instance;
                if (!go) { ReleaseSlotMapping(slotIndex, go); continue; }
                if ((slot.Flags & ActiveOrBusyFlags) != 0) continue;
                if (go.activeSelf) { ReleaseIfDetachedAndUnowned(slotIndex, go); continue; }
                return true;
            }
            slotIndex = -1; go = null; return false;
        }

        private void RequeueIdle(int bucketId, int slotIndex)
        { _slots[slotIndex].Flags |= PoolSlotFlags.Idle; _buckets.EnqueueIdle(bucketId, slotIndex, 0f, touch: false); }

        private static GameObject ResolveGameObject(Object obj) => obj as GameObject ?? (obj as Component)?.gameObject;

        private int CreateColdSlot<T>(T original, int prefabKey, int bucketId, int ownerId,
            Vector3 position, Quaternion rotation, Transform initialParent, bool knownTweenFree) where T : Object
        {
            int bucketVersion = _buckets.GetVersion(bucketId);
            Object created = Object.Instantiate(original, position, rotation, GetOrCreateStaging().transform);
            GameObject go = created is T ? ResolveGameObject(created) : null;
            if (!go) { if (created) DestroyObjectSafe(ResolveGameObject(created) ?? created); return -1; }
            try
            {
                OnColdCreate?.Invoke(go, original);
                if (!go) return -1;
                go.SetActive(false);
                go.transform.SetParent(initialParent, false);
                go.transform.SetPositionAndRotation(position, rotation);
            }
            catch { if (go) DestroyObjectSafe(go); throw; }
            if (_disposed || !go || !_buckets.IsLive(bucketId) || _buckets.GetVersion(bucketId) != bucketVersion)
            { if (go) DestroyObjectSafe(go); return -1; }
            int slotIndex = _slots.Allocate(go, prefabKey, bucketId, ownerId, typedReturnObject: created);
            if (knownTweenFree) _slots[slotIndex].Flags |= PoolSlotFlags.KnownTweenFree;
            MapSlot(slotIndex, go);
            return slotIndex;
        }

        private T CompleteCheckout<T, TState>(int slotIndex, int bucketId, Object sourceForHooks, bool fromPool,
            Vector3 position, Quaternion rotation, Transform parent, bool activateOnSpawn,
            TState state, Action<T, TState> initialize, bool knownTweenFree, float now, out PoolSpawnLease lease, List<int> retiredToDestroy = null) where T : Object
        {
            GameObject go = _slots[slotIndex].Instance;
            if (knownTweenFree) _slots[slotIndex].Flags |= PoolSlotFlags.KnownTweenFree;
            long version = _slots.BeginCheckout(slotIndex);
            _buckets.IncrementActive(bucketId); _buckets.Touch(bucketId, now);
            T typedSpawn = ResolveTypedReturn<T>(slotIndex, go);
            if (!typedSpawn) { if (retiredToDestroy != null) DestroyDetachedList(retiredToDestroy, null, null); RollbackFailedCheckout(slotIndex, go, version); lease = default; return null; }
            if (typedSpawn is Component && !ReferenceEquals(_slots[slotIndex].TypedReturnObject, typedSpawn)) _slots[slotIndex].TypedReturnObject = typedSpawn;

            lease = new PoolSpawnLease(this, go, unchecked((ulong)version));
            try
            {
                if (PrepareReservedSetup(slotIndex, go, version, sourceForHooks, fromPool, retiredToDestroy)
                    && ApplyTransformPose(go, slotIndex, version, position, rotation, parent)
                    && InvokeInitialize(typedSpawn, state, initialize, slotIndex, go, version)
                    && RunPrepareSpawnHooks(go, sourceForHooks, slotIndex, version))
                {
                    ApplyActivation(go, activateOnSpawn);
                    if (IsCheckoutStillOwned(slotIndex, go, version)) return typedSpawn;
                }
                CleanupDestroyedCheckout(slotIndex, go, version);
                return null;
            }
            catch { RollbackFailedCheckout(slotIndex, go, version); throw; }
        }

        private bool InvokeInitialize<T, TState>(T typedSpawn, TState state, Action<T, TState> initialize, int slotIndex, GameObject go, long version) where T : Object
        { if (initialize == null) return true; initialize(typedSpawn, state); return IsCheckoutStillOwned(slotIndex, go, version); }

        private bool PrepareReservedSetup(int slotIndex, GameObject go, long version, Object sourceForHooks, bool fromPool, List<int> retiredToDestroy)
        {
            _slots[slotIndex].Flags |= PoolSlotFlags.CheckoutReserved;
            try
            {
                if (retiredToDestroy != null) { DestroyDetachedList(retiredToDestroy, null, null); if (!IsCheckoutStillOwned(slotIndex, go, version)) return false; }
                if (fromPool) { OnRentBeforeInitialize?.Invoke(go, sourceForHooks); if (!IsCheckoutStillOwned(slotIndex, go, version)) return false; }
                return true;
            }
            finally { if (IsSameSlotGeneration(slotIndex, go, version)) _slots[slotIndex].Flags &= ~PoolSlotFlags.CheckoutReserved; }
        }

        private bool RunPrepareSpawnHooks(GameObject go, Object sourceForHooks, int slotIndex, long version)
        {
            var lifecycles = _lifecycleSnapshot;
            for (int i = 0; i < lifecycles.Length; i++) { lifecycles[i].PrepareSpawn(go); if (!IsCheckoutStillOwned(slotIndex, go, version)) return false; }
            if (OnAfterPrepareSpawn != null)
            {
                int currentBucketId = _slots[slotIndex].BucketId;
                int category = currentBucketId >= 0 && _buckets.GetState(currentBucketId) != PoolBucketState.Free ? _buckets.GetCategory(currentBucketId) : 0;
                OnAfterPrepareSpawn(go, sourceForHooks, category);
                if (!IsCheckoutStillOwned(slotIndex, go, version)) return false;
            }
            return true;
        }

        private void ApplyActivation(GameObject go, bool activateOnSpawn)
        {
            if (CustomActivator != null) { CustomActivator(go, activateOnSpawn); return; }
            if (activateOnSpawn) { if (!go.activeSelf) go.SetActive(true); }
            else if (go.activeSelf) { go.SetActive(false); }
        }

        private T ResolveTypedReturn<T>(int slotIndex, GameObject go) where T : Object =>
            _slots[slotIndex].TypedReturnObject is T typedCached ? typedCached : (go is T asGo ? asGo : go.GetComponent<T>());

        private bool ApplyTransformPose(GameObject go, int slotIndex, long version, Vector3 position, Quaternion rotation, Transform parent)
        {
            if (CustomPoseApplier != null) { CustomPoseApplier(go, position, rotation, parent, version); return IsCheckoutStillOwned(slotIndex, go, version); }
            var tr = go.transform;
            if (!(!parent && !ReferenceEquals(parent, null)))
            {
                Transform effectiveParent = parent ? parent : null;
                if (tr.parent != effectiveParent) { tr.SetParent(effectiveParent, false); if (!IsCheckoutStillOwned(slotIndex, go, version)) return false; }
            }
            tr.SetPositionAndRotation(position, rotation);
            return IsCheckoutStillOwned(slotIndex, go, version);
        }

        private bool TryDequeueValidIdle(int bucketId, out int slotIndex)
        {
            while (_buckets.TryDequeueIdle(bucketId, out slotIndex))
            {
                if (!_slots.IsAllocated(slotIndex)) continue;
                ref var slot = ref _slots[slotIndex];
                slot.Flags &= ~PoolSlotFlags.Idle;
                if (!slot.Instance) { ReleaseSlotMapping(slotIndex, slot.Instance); continue; }
                if ((slot.Flags & ActiveOrBusyFlags) != 0) continue;
                return true;
            }
            slotIndex = -1;
            return false;
        }

        private void RollbackFailedCheckout(int slotIndex, GameObject go, long version)
        {
            if (!IsCheckoutStillOwned(slotIndex, go, version)) { CleanupDestroyedCheckout(slotIndex, go, version); return; }
            if (DestroyOnFailedCheckout) { AbortCheckoutAndDestroy(slotIndex, go, (_slots[slotIndex].Flags & PoolSlotFlags.KnownTweenFree) != 0); return; }
            try { ReturnTrackedSlot(slotIndex, go, version, setParentToPool: true, runReturnCleanup: false); }
            catch (Exception cleanupEx) { InvokeExceptionHandler(cleanupEx); }
        }

        private void CleanupDestroyedCheckout(int slotIndex, GameObject go, long version)
        {
            if (!_disposed && !ReferenceEquals(go, null) && !go && IsSameSlotGeneration(slotIndex, go, version) && (_slots[slotIndex].Flags & PoolSlotFlags.Active) != 0)
            { EndActiveCheckout(slotIndex); ReleaseSlotMapping(slotIndex, go); }
        }

        private void AbortCheckoutAndDestroy(int slotIndex, GameObject go, bool knownTweenFree)
        {
            EndActiveCheckout(slotIndex);
            try { if (go) InvokeBeforeDestroyHook(go, knownTweenFree); }
            finally { if (!IsTrackedBusyOrIdle(slotIndex, go)) { if (IsSlotBoundTo(slotIndex, go)) ReleaseSlotMapping(slotIndex, go); if (go) DestroyObjectSafe(go); } }
        }

        // ---- Return & Deactivate -------------------------------------------------------------------------

        public void Deactivate(GameObject go) { if (go) DeactivateCore(go, runReturnCleanup: false, knownTweenFree: false); }
        public bool Return(GameObject go, bool setParentToPool = false, bool allowInactive = false) => ReturnCore(go, setParentToPool, allowInactive, warnIfUntracked: LogUntrackedReturnWarning);
        public bool ReturnOrDeactivate(GameObject go, bool setParentToPool = false, bool allowInactive = false) => ReturnCore(go, setParentToPool, allowInactive, warnIfUntracked: false);

        private bool ReturnCore(GameObject go, bool setParentToPool, bool allowInactive, bool warnIfUntracked)
        {
            if (!go || (!go.activeSelf && !allowInactive)) return false;
            if (TryGetSlotIndex(go, out int slotIndex))
            {
                var flags = _slots[slotIndex].Flags;
                if ((flags & (PoolSlotFlags.CheckoutReserved | PoolSlotFlags.Returning)) != 0) return false;
                if ((flags & PoolSlotFlags.Active) != 0) return ReturnTrackedSlot(slotIndex, go, _slots[slotIndex].CheckoutVersion, setParentToPool, runReturnCleanup: true);
            }
            if (!_untrackedReturning.Add(go)) return false;
            try { DeactivateCore(go, runReturnCleanup: true, knownTweenFree: false); }
            finally { _untrackedReturning.Remove(go); }
            if (warnIfUntracked) Debug.LogWarning($"[ManagedObjectPool] Trying to return an untracked object to pool: {go.name}");
            return false;
        }

        private bool ReturnTrackedSlot(int slotIndex, GameObject go, long expectedVersion, bool setParentToPool, bool runReturnCleanup)
        {
            ref var slot = ref _slots[slotIndex];
            int bucketId = slot.BucketId, guardedBucketId = bucketId >= 0 && _buckets.GetState(bucketId) != PoolBucketState.Free ? bucketId : -1;
            int guardedBucketVersion = guardedBucketId >= 0 ? _buckets.GetVersion(guardedBucketId) : 0;
            bool knownTweenFree = (slot.Flags & PoolSlotFlags.KnownTweenFree) != 0;
            slot.Flags |= PoolSlotFlags.Returning;
            if (guardedBucketId >= 0) _buckets.BeginReturning(guardedBucketId);

            bool returnedToPool = false; int returnedBucketId = -1;
            try
            {
                DeactivateTrackedOrAbort(slotIndex, go, expectedVersion, runReturnCleanup, knownTweenFree);
                returnedToPool = FinishTrackedReturn(slotIndex, go, expectedVersion, setParentToPool, knownTweenFree, out returnedBucketId);
            }
            finally
            {
                if (IsSameSlotGeneration(slotIndex, go, expectedVersion)) _slots[slotIndex].Flags &= ~PoolSlotFlags.Returning;
                if (guardedBucketId >= 0 && _buckets.GetVersion(guardedBucketId) == guardedBucketVersion) _buckets.EndReturning(guardedBucketId);
            }

            if (returnedToPool && !EvictionPolicy.IsDisabled) TryEvictOldest(EvictionPolicy, excludeBucketId: returnedBucketId);
            return returnedToPool;
        }

        private void DeactivateTrackedOrAbort(int slotIndex, GameObject go, long expectedVersion, bool runReturnCleanup, bool knownTweenFree)
        {
            try { DeactivateCore(go, runReturnCleanup, knownTweenFree); }
            catch { if (IsSameSlotGeneration(slotIndex, go, expectedVersion) && (_slots[slotIndex].Flags & PoolSlotFlags.Active) != 0) AbortCheckoutAndDestroy(slotIndex, go, knownTweenFree); throw; }
        }

        private bool FinishTrackedReturn(int slotIndex, GameObject go, long expectedVersion, bool setParentToPool, bool knownTweenFree, out int returnedBucketId)
        {
            returnedBucketId = -1;
            if (!IsSameSlotGeneration(slotIndex, go, expectedVersion) || (_slots[slotIndex].Flags & PoolSlotFlags.Active) == 0) return false;

            bool invalidated = (_slots[slotIndex].Flags & PoolSlotFlags.Invalidated) != 0;
            var typedReturnObj = _slots[slotIndex].TypedReturnObject as Object ?? go;
            EndActiveCheckout(slotIndex);
            InvokeBeforeReturnNotifyOrAbort(slotIndex, go, expectedVersion, typedReturnObj);
            if (IsUnpooledSameGeneration(slotIndex, go, expectedVersion)) _slots.InvokeAndClearReturnListeners(slotIndex, go, _handleCallbackException);
            InvokeBroadcastListeners(go);

            if (!IsUnpooledSameGeneration(slotIndex, go, expectedVersion)) return false;
            if (!go || go.activeSelf) { ReleaseSlotMapping(slotIndex, go); return false; }

            bool rejected = ShouldRejectReturn != null && ShouldRejectReturn(go);
            if (ShouldRejectReturn != null && !IsUnpooledSameGeneration(slotIndex, go, expectedVersion)) return false;
            if (!go || go.activeSelf) { ReleaseSlotMapping(slotIndex, go); return false; }

            int bucketId = _slots[slotIndex].BucketId;
            invalidated |= (_slots[slotIndex].Flags & PoolSlotFlags.Invalidated) != 0 || rejected;
            if (invalidated || !_buckets.IsLive(bucketId)) { DestroyInvalidatedReturn(slotIndex, go, knownTweenFree); return false; }

            if (setParentToPool && !TryReparentToPoolForReturn(slotIndex, go, expectedVersion, ref bucketId, knownTweenFree)) return false;
            _slots[slotIndex].Flags |= PoolSlotFlags.Idle;
            _buckets.EnqueueIdle(bucketId, slotIndex, GetTime(), touch: TouchBucketOnReturn);
            OnAfterReturnEnqueued?.Invoke(bucketId, go, typedReturnObj);
            returnedBucketId = bucketId;
            return true;
        }

        private bool TryReparentToPoolForReturn(int slotIndex, GameObject go, long expectedVersion, ref int bucketId, bool knownTweenFree)
        {
            var container = GetCategoryContainer(_buckets.GetCategory(bucketId));
            if (!container || go.transform.parent == container) return true;
            go.transform.SetParent(container, false);
            if (!IsUnpooledSameGeneration(slotIndex, go, expectedVersion)) return false;
            if (!go || go.activeSelf) { ReleaseSlotMapping(slotIndex, go); return false; }
            bucketId = _slots[slotIndex].BucketId;
            if ((_slots[slotIndex].Flags & PoolSlotFlags.Invalidated) != 0 || !_buckets.IsLive(bucketId))
            { DestroyInvalidatedReturn(slotIndex, go, knownTweenFree); return false; }
            return true;
        }

        private void InvokeBeforeReturnNotifyOrAbort(int slotIndex, GameObject go, long expectedVersion, Object typedReturnObj)
        {
            if (OnBeforeReturnNotify == null) return;
            try { OnBeforeReturnNotify(go, typedReturnObj); }
            catch
            {
                if (IsUnpooledSameGeneration(slotIndex, go, expectedVersion)) { ReleaseSlotMapping(slotIndex, go); if (go) DestroyObjectSafe(go); }
                throw;
            }
        }

        private void DestroyInvalidatedReturn(int slotIndex, GameObject go, bool knownTweenFree)
        {
            InvokeBeforeDestroyHook(go, knownTweenFree);
            if (!go || go.activeSelf || IsTrackedBusyOrIdle(slotIndex, go))
            {
                if (IsSlotBoundTo(slotIndex, go) && (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.Idle | PoolSlotFlags.CheckoutReserved)) == 0) ReleaseSlotMapping(slotIndex, go);
                return;
            }
            if (IsSlotBoundTo(slotIndex, go)) ReleaseSlotMapping(slotIndex, go);
            DestroyObjectSafe(go);
        }

        private void DeactivateCore(GameObject go, bool runReturnCleanup, bool knownTweenFree)
        {
            if (go.activeSelf) { if (CustomDeactivator != null) CustomDeactivator(go); else go.SetActive(false); }
            if (runReturnCleanup && OnBeforeReturnCleanup != null && go) OnBeforeReturnCleanup(go, knownTweenFree);
            var lifecycles = _lifecycleSnapshot;
            for (int i = 0; i < lifecycles.Length && go; i++) lifecycles[i].PrepareReturn(go);
        }

        private void InvokeBroadcastListeners(GameObject go)
        {
            var snapshot = _broadcastSnapshot;
            for (int i = 0; i < snapshot.Length; i++) { try { snapshot[i](go); } catch (Exception ex) { InvokeExceptionHandler(ex); } }
        }

        // ---- IPoolLeaseOwner, Reservations & Slot Queries ------------------------------------------------

        public bool IsActive(GameObject go) => TryGetSlotIndex(go, out int s) && (_slots[s].Flags & PoolSlotFlags.Active) != 0;
        public bool IsCheckoutCurrent(GameObject go, long version) => !_disposed && go != null && TryGetSlotIndex(go, out int s) && _slots.IsCheckoutCurrent(s, version);
        public bool IsActiveOrReserved(GameObject go) => TryGetSlotIndex(go, out int s) && (_slots[s].Flags & ActiveOrBusyFlags) != 0;
        public bool BeginCheckoutReservation(GameObject go) { if (!TryGetSlotIndex(go, out int s)) return false; _slots[s].Flags |= PoolSlotFlags.CheckoutReserved; return true; }
        public void EndCheckoutReservation(GameObject go) { if (TryGetSlotIndex(go, out int s)) _slots[s].Flags &= ~PoolSlotFlags.CheckoutReserved; }
        public bool TryGetSlotIndex(GameObject go, out int slotIndex) { if (ReferenceEquals(go, null)) { slotIndex = -1; return false; } return _instanceToSlot.TryGetValue(PoolObjectIdentity.GetId(go), out slotIndex) && _slots.IsAllocated(slotIndex); }
        public bool TryGetBucketId(GameObject go, out int bucketId) { if (TryGetSlotIndex(go, out int s)) { bucketId = _slots[s].BucketId; return bucketId >= 0; } bucketId = -1; return false; }
        public bool InvalidateActiveSlot(GameObject go) { if (!TryGetSlotIndex(go, out int s)) return false; _slots[s].Flags |= PoolSlotFlags.Invalidated; return true; }
        public bool MigrateSlotBucket(GameObject go, int newBucketId, int newOwnerId) => TryGetSlotIndex(go, out int s) && _buckets.MigrateSlotBucket(_slots, s, newBucketId, newOwnerId);

        bool IPoolLeaseOwner.IsSpawnCurrent(GameObject instance, ulong version) =>
            !_disposed && instance != null && TryGetSlotIndex(instance, out int s) && _slots.IsCheckoutCurrent(s, unchecked((long)version));

        bool IPoolLeaseOwner.TryDespawnLease(GameObject instance, ulong version)
        {
            if (_disposed || ReferenceEquals(instance, null) || !TryGetSlotIndex(instance, out int s)) return false;
            long expected = unchecked((long)version);
            if (!_slots.IsCheckoutCurrent(s, expected)) return false;
            if (instance == null) { EndActiveCheckout(s); ReleaseSlotMapping(s, instance); return true; }
            return ReturnTrackedSlot(s, instance, expected, setParentToPool: true, runReturnCleanup: true);
        }

        internal bool TryReleaseActiveToIdleForLegacyDespawn(GameObject instance, ulong? expectedVersion, out bool wasDestroyed)
        {
            wasDestroyed = false;
            if (_disposed || ReferenceEquals(instance, null) || !TryGetSlotIndex(instance, out int s)) return false;
            var flags = _slots[s].Flags;
            long slotVersion = _slots[s].CheckoutVersion;
            if ((flags & PoolSlotFlags.Active) == 0 || (flags & (PoolSlotFlags.CheckoutReserved | PoolSlotFlags.Returning)) != 0
                || (expectedVersion.HasValue && slotVersion != unchecked((long)expectedVersion.Value))) return false;
            int bucketId = EndActiveCheckout(s);
            if (instance == null) { wasDestroyed = true; ReleaseSlotMapping(s, instance); return true; }
            if ((_slots[s].Flags & PoolSlotFlags.Invalidated) != 0 || !_buckets.IsLive(bucketId))
            { wasDestroyed = true; ReleaseSlotMapping(s, instance); DestroyObjectSafe(instance); return true; }
            var container = GetCategoryContainer(_buckets.GetCategory(bucketId));
            if (container && instance.transform.parent != container && !TryReparentForLegacyDespawn(s, instance, slotVersion, container, ref bucketId, out wasDestroyed))
                return true;
            _slots[s].Flags |= PoolSlotFlags.Idle;
            _buckets.EnqueueIdle(bucketId, s, GetTime());
            return true;
        }

        private bool TryReparentForLegacyDespawn(int s, GameObject instance, long slotVersion, Transform container, ref int bucketId, out bool wasDestroyed)
        {
            wasDestroyed = false;
            instance.transform.SetParent(container, false);
            if (!IsUnpooledSameGeneration(s, instance, slotVersion)) { wasDestroyed = true; return false; }
            if (instance == null) { wasDestroyed = true; ReleaseSlotMapping(s, instance); return false; }
            bucketId = _slots[s].BucketId;
            if ((_slots[s].Flags & PoolSlotFlags.Invalidated) != 0 || !_buckets.IsLive(bucketId))
            { wasDestroyed = true; ReleaseSlotMapping(s, instance); DestroyObjectSafe(instance); return false; }
            return true;
        }

        // ---- Eviction, Memory Pressure & Retirement ------------------------------------------------------

        public bool CanEvictInactiveObject(GameObject go, Transform ownerRoot, Transform container) =>
            go && !go.activeSelf && !IsActiveOrReserved(go) && IsTransformOwned(go, ownerRoot, container, containerVerified: false);

        public int TryEvictOldest(int excludeBucketId = -1, Transform ownerRoot = null, string excludeBucketName = null) =>
            TryEvictOldest(EvictionPolicy, excludeBucketId, ownerRoot, excludeBucketName);

        public int TryEvictOldest(in PoolEvictionPolicy policy, int excludeBucketId = -1, Transform ownerRoot = null, string excludeBucketName = null)
        {
            if (_disposed || policy.IsDisabled) return 0;
            var previousRoot = _activeEvictionOwnerRoot;
            _activeEvictionOwnerRoot = ownerRoot;
            try { var filter = new OwnershipFilter { Pool = this, OwnerRoot = _activeEvictionOwnerRoot }; return _planner.Run(GetTime(), policy, excludeBucketId, ref filter, this, excludeBucketName); }
            finally { _activeEvictionOwnerRoot = previousRoot; }
        }

        int IPoolEvictionExecutor.DestroyDetachedSlots(List<int> slotIndices, int bucketId, int category, PoolEvictionReason reason)
        {
            int destroyed = DestroyDetachedList(slotIndices, _activeEvictionOwnerRoot, GetCategoryContainer(category));
            if (destroyed > 0 || reason == PoolEvictionReason.Expired)
            {
                Interlocked.Increment(ref _evictionCount);
                if (destroyed > 0) Interlocked.Add(ref _evictedInstanceCount, destroyed);
                OnEviction?.Invoke(bucketId, reason, destroyed);
            }
            return destroyed;
        }

        public int TrimForMemoryPressure(Transform ownerRoot, Predicate<int> canEvictCategory)
        {
            if (_disposed || !ownerRoot || canEvictCategory == null) return 0;
            _scratchBucketIds.Clear();
            for (int id = 0; id < _buckets.HighWater; id++) if (TryGetEvictableContainer(id, ownerRoot, canEvictCategory, out _)) _scratchBucketIds.Add(id);
            var candidates = DrainScratchBuckets();
            if (candidates == null) return 0;
            var filter = new OwnershipFilter { Pool = this, OwnerRoot = ownerRoot };
            int destroyed = 0;
            for (int i = 0; i < candidates.Length; i++)
            {
                int id = candidates[i];
                if (!TryGetEvictableContainer(id, ownerRoot, canEvictCategory, out var container)) continue;
                bool partialOnly = _buckets.IsProtected(id) || !AreAllIdleSlotsEvictable(id, ownerRoot, container, null);
                destroyed += partialOnly ? DetachIdleFrontAndDestroy(id, _buckets.GetIdleCount(id), ref filter, ownerRoot, container) : DetachAndDestroyBucket(id, ownerRoot, container);
            }
            if (destroyed > 0) Interlocked.Add(ref _evictedInstanceCount, destroyed);
            return destroyed;
        }

        public int RetireBucketsMatching(Transform ownerRoot, int category,
            Predicate<string> shouldRetireBucketKey, Predicate<GameObject> shouldKeepIdleInstance = null)
        {
            if (_disposed || !ownerRoot || shouldRetireBucketKey == null) return 0;
            var container = GetCategoryContainer(category);
            if (!container || !container.IsChildOf(ownerRoot)) return 0;
            _scratchBucketIds.Clear();
            for (int id = 0; id < _buckets.HighWater; id++)
                if (CanRetireMatchingBucket(id, category, ownerRoot, container, shouldRetireBucketKey, shouldKeepIdleInstance)) _scratchBucketIds.Add(id);
            var candidates = DrainScratchBuckets();
            if (candidates == null) return 0;
            int destroyed = 0;
            for (int i = 0; i < candidates.Length; i++)
            {
                int id = candidates[i];
                if (!CanRetireMatchingBucket(id, category, ownerRoot, container, shouldRetireBucketKey, shouldKeepIdleInstance)) continue;
                _buckets.Lru.InvalidateBackoff();
                destroyed += DetachAndDestroyBucket(id, ownerRoot, container);
            }
            if (destroyed > 0) Interlocked.Add(ref _evictedInstanceCount, destroyed);
            return destroyed;
        }

        public int RetireOwner(int ownerId, bool destroyIdleClones = true, Transform ownerRoot = null, List<GameObject> destroyedOut = null, bool requireParentOwnership = true)
        {
            if (_disposed) return 0;
            var owned = _buckets.GetOwnerBuckets(ownerId);
            if (owned.Count == 0) return 0;
            Transform root = requireParentOwnership ? (ownerRoot ?? _rootTransform) : null;
            int uniformCat = requireParentOwnership ? GetUniformLiveCategory(owned) : -1;
            var detachedIdle = TakeIdleScratch();
            try
            {
                if (!requireParentOwnership || uniformCat >= 0)
                {
                    Transform container = requireParentOwnership ? GetCategoryContainer(uniformCat) : null;
                    if (_buckets.DetachOwnerBuckets(ownerId, detachedIdle) == 0) return 0;
                    if (destroyIdleClones) return DestroyDetachedList(detachedIdle, root, container, destroyedOut);
                    ReleaseDetachedWithoutDestroy(detachedIdle);
                    return 0;
                }
                return RetireOwnerMixedCategories(ownerId, destroyIdleClones, root, detachedIdle, destroyedOut);
            }
            finally { ReturnIdleScratch(detachedIdle); }
        }

        private int GetUniformLiveCategory(IReadOnlyList<int> bucketIds)
        {
            int firstCat = -1;
            for (int i = 0; i < bucketIds.Count; i++)
            {
                int id = bucketIds[i];
                if (!_buckets.IsLive(id)) return -1;
                int cat = _buckets.GetCategory(id);
                if (firstCat < 0) firstCat = cat; else if (cat != firstCat) return -1;
            }
            return firstCat;
        }

        private int RetireOwnerMixedCategories(int ownerId, bool destroyIdleClones, Transform root, List<int> bucketIdle, List<GameObject> destroyedOut)
        {
            var entries = new List<(int slotIndex, Transform container, bool valid)>(32);
            var owned = _buckets.GetOwnerBuckets(ownerId);
            while (owned.Count > 0)
            {
                int bucketId = owned[owned.Count - 1];
                Transform container = _buckets.IsLive(bucketId) ? GetCategoryContainer(_buckets.GetCategory(bucketId)) : root;
                bool valid = !root || !container || container.IsChildOf(root);
                bucketIdle.Clear();
                if (!_buckets.RemoveBucket(bucketId, bucketIdle)) break;
                for (int i = 0; i < bucketIdle.Count; i++) entries.Add((bucketIdle[i], container, valid));
                owned = _buckets.GetOwnerBuckets(ownerId);
            }
            for (int i = 0; i < entries.Count; i++) if (_slots.IsAllocated(entries[i].slotIndex)) _slots[entries[i].slotIndex].Flags &= ~PoolSlotFlags.Idle;
            int destroyed = 0, epoch = _clearEpoch; bool isPlaying = Application.isPlaying; var beforeDestroy = OnBeforeDestroyInstance;
            for (int i = 0; i < entries.Count && _clearEpoch == epoch; i++)
            {
                var (s, container, valid) = entries[i];
                if (!_slots.IsAllocated(s)) continue;
                var go = _slots[s].Instance;
                if (!destroyIdleClones) ReleaseSlotMapping(s, go);
                else if (!valid) ReleaseIfDetachedAndUnowned(s, go);
                else if (DestroyDetachedSlot(s, root, container, containerVerified: beforeDestroy == null, isPlaying, beforeDestroy))
                { destroyed++; if (destroyedOut != null && !ReferenceEquals(go, null)) destroyedOut.Add(go); }
            }
            return destroyed;
        }

        private void ReleaseDetachedWithoutDestroy(List<int> detached)
        {
            for (int i = 0; i < detached.Count; i++)
            {
                int s = detached[i];
                if (_slots.IsAllocated(s)) { _slots[s].Flags &= ~PoolSlotFlags.Idle; ReleaseSlotMapping(s, _slots[s].Instance); }
            }
        }

        public int GetIdleCountByName(string name)
        { var list = _buckets.GetBucketsByName(name); int sum = 0; for (int i = 0; i < list.Count; i++) sum += _buckets.GetIdleCount(list[i]); return sum; }

        public int EnsureNamedBucket(string name, int category, float now, int ownerId = 0)
        { int explicitKeyId = GetOrRegisterExplicitKey(name); int id = _buckets.Find(0, explicitKeyId, ownerId); return id >= 0 ? id : _buckets.GetOrCreate(0, explicitKeyId, ownerId, category, name, now, out _); }

        public int EnqueueExternalIdle(int bucketId, GameObject go, Object typedReturnObject, float now, bool touch = false)
        {
            if (_disposed || !go || !_buckets.IsLive(bucketId)) return -1;
            int slotIndex = BindExternalSlot(bucketId, go, typedReturnObject, forActive: false);
            if (slotIndex < 0) return -1;
            _slots[slotIndex].Flags |= PoolSlotFlags.Idle;
            _buckets.EnqueueIdle(bucketId, slotIndex, now, touch);
            return slotIndex;
        }

        public long TrackExternalActive(int bucketId, GameObject go, Object typedReturnObject)
        {
            if (_disposed || !go) return 0;
            int liveBucketId = bucketId >= 0 && _buckets.IsLive(bucketId) ? bucketId : -1;
            int slotIndex = BindExternalSlot(liveBucketId, go, typedReturnObject, forActive: true);
            if (slotIndex < 0) return TryGetSlotIndex(go, out int existing) ? _slots[existing].CheckoutVersion : 0;
            long version = _slots.BeginCheckout(slotIndex);
            if (liveBucketId >= 0) _buckets.IncrementActive(liveBucketId);
            return version;
        }

        private int BindExternalSlot(int bucketId, GameObject go, Object typedReturnObject, bool forActive)
        {
            if (TryGetSlotIndex(go, out int slotIndex))
            {
                var flags = _slots[slotIndex].Flags;
                if ((flags & PoolSlotFlags.Returning) != 0) return -1;
                if (forActive && (flags & PoolSlotFlags.Active) != 0) return -1;
                if (!forActive && (flags & (PoolSlotFlags.Idle | PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved)) != 0) return -1;
                if (forActive && (flags & PoolSlotFlags.Idle) != 0 && _slots[slotIndex].BucketId >= 0)
                { _buckets.RemoveIdleSlot(_slots[slotIndex].BucketId, slotIndex); _slots[slotIndex].Flags &= ~PoolSlotFlags.Idle; }
                _slots[slotIndex].BucketId = bucketId;
                _slots[slotIndex].TypedReturnObject = typedReturnObject ?? go;
                return slotIndex;
            }
            var key = bucketId >= 0 && _buckets.IsLive(bucketId) ? _buckets.GetKey(bucketId) : default;
            slotIndex = _slots.Allocate(go, key.PrefabKey, bucketId, key.OwnerId, typedReturnObject ?? go);
            MapSlot(slotIndex, go);
            return slotIndex;
        }

        public bool UntrackExternalActive(GameObject go)
        {
            if (!TryGetSlotIndex(go, out int s)) return false;
            if ((_slots[s].Flags & PoolSlotFlags.Active) != 0) EndActiveCheckout(s);
            if ((_slots[s].Flags & PoolSlotFlags.Idle) == 0) ReleaseSlotMapping(s, go);
            return true;
        }

        public int ForgetBucketsByName(string name, bool destroyQueuedObjects = false, bool destroyImmediate = true)
        {
            if (_disposed || string.IsNullOrEmpty(name)) return 0;
            var ids = SnapshotBucketIds(_buckets.GetBucketsByName(name));
            if (ids == null) return 0;
            var detached = TakeIdleScratch(); int removed = 0;
            try
            {
                for (int i = 0; i < ids.Length; i++)
                {
                    if (!_buckets.IsLive(ids[i])) continue;
                    detached.Clear(); _buckets.RemoveBucket(ids[i], detached); removed++;
                    for (int j = 0; j < detached.Count; j++)
                    {
                        int s = detached[j]; if (!_slots.IsAllocated(s)) continue;
                        var go = _slots[s].Instance; _slots[s].Flags &= ~PoolSlotFlags.Idle; ReleaseSlotMapping(s, go);
                        if (destroyQueuedObjects && go) { if (destroyImmediate) Object.DestroyImmediate(go); else DestroyObjectSafe(go); }
                    }
                }
                return removed;
            }
            finally { ReturnIdleScratch(detached); }
        }

        public int RetireBucket(int bucketId, Transform ownerRoot = null)
        {
            if (_disposed || !_buckets.IsLive(bucketId)) return 0;
            Transform root = ownerRoot ?? _rootTransform, container = GetCategoryContainer(_buckets.GetCategory(bucketId));
            var filter = new OwnershipFilter { Pool = this, OwnerRoot = root };
            return (_buckets.IsProtected(bucketId) || !AreAllIdleSlotsEvictable(bucketId, root, container, null))
                ? DetachIdleFrontAndDestroy(bucketId, _buckets.GetIdleCount(bucketId), ref filter, root, container)
                : DetachAndDestroyBucket(bucketId, root, container);
        }

        public int DestroyBucketsByName(string name, Transform ownerRoot = null, bool requireParentOwnership = true)
        {
            if (_disposed || string.IsNullOrEmpty(name)) return 0;
            var ids = SnapshotBucketIds(_buckets.GetBucketsByName(name));
            if (ids == null) return 0;
            Transform root = requireParentOwnership ? (ownerRoot ?? _rootTransform) : null;
            int destroyed = 0;
            for (int i = 0; i < ids.Length; i++)
                if (_buckets.IsLive(ids[i])) destroyed += DetachAndDestroyBucket(ids[i], root, requireParentOwnership ? GetCategoryContainer(_buckets.GetCategory(ids[i])) : null);
            return destroyed;
        }

        public int DestroyIdleSlotsMatching(int bucketId, Predicate<GameObject> shouldPreserve, bool removeBucketIfEmpty = true,
            Transform ownerRoot = null, bool requireParentOwnership = true)
        {
            if (_disposed || !_buckets.IsLive(bucketId)) return 0;
            Transform root = requireParentOwnership ? (ownerRoot ?? _rootTransform) : null;
            Transform container = requireParentOwnership ? GetCategoryContainer(_buckets.GetCategory(bucketId)) : null;
            int remaining = _buckets.GetIdleCount(bucketId);
            List<int> detached = null;
            while (TryDequeueInactiveIdle(bucketId, ref remaining, out int s, out var go))
            {
                if (shouldPreserve != null && shouldPreserve(go)) RequeueIdle(bucketId, s);
                else (detached ??= new()).Add(s);
            }
            if (removeBucketIfEmpty && _buckets.IsLive(bucketId) && _buckets.GetIdleCount(bucketId) == 0 && !_buckets.IsProtected(bucketId))
                _buckets.RemoveBucket(bucketId, null);
            return detached != null ? DestroyDetachedList(detached, root, container) : 0;
        }

        public int DestroyRetiredClones(IReadOnlyList<GameObject> clones, Transform ownerRoot = null, Transform container = null, bool requireParentOwnership = true)
        {
            if (_disposed || clones == null || clones.Count == 0) return 0;
            Transform root = requireParentOwnership ? (ownerRoot ?? _rootTransform) : null;
            int destroyed = 0;
            for (int i = 0; i < clones.Count; i++)
            {
                var go = clones[i]; if (!go) continue;
                if (TryGetSlotIndex(go, out int s))
                {
                    int bId = _slots[s].BucketId;
                    Transform eff = requireParentOwnership ? (container ?? (bId >= 0 && _buckets.GetState(bId) != PoolBucketState.Free ? GetCategoryContainer(_buckets.GetCategory(bId)) : root)) : null;
                    if (!CanEvictInactiveObject(go, root, eff)) continue;
                    if ((_slots[s].Flags & PoolSlotFlags.Idle) != 0) { if (bId >= 0) _buckets.RemoveIdleSlot(bId, s); _slots[s].Flags &= ~PoolSlotFlags.Idle; }
                    if (DestroyDetachedSlot(s, root, eff)) destroyed++;
                }
                else if (CanEvictInactiveObject(go, root, requireParentOwnership ? container : null))
                {
                    InvokeBeforeDestroyHook(go, knownTweenFree: false);
                    if (CanEvictInactiveObject(go, root, requireParentOwnership ? container : null)) { DestroyObjectSafe(go); destroyed++; }
                }
            }
            return destroyed;
        }

        public int ShrinkIdleBuckets(float olderThanSeconds, Transform ownerRoot = null)
        {
            if (_disposed) return 0;
            float now = GetTime(); Transform root = ownerRoot ?? _rootTransform;
            var filter = new OwnershipFilter { Pool = this, OwnerRoot = root };
            int destroyed = 0;
            for (int id = 0; id < _buckets.HighWater; id++)
            {
                if (!_buckets.IsLive(id)) continue;
                int excess = _buckets.GetIdleCount(id) - _buckets.GetMinIdle(id);
                if (excess <= 0 || now - _buckets.GetLastTouchTime(id) < olderThanSeconds) continue;
                destroyed += DetachIdleFrontAndDestroy(id, excess, ref filter, root, GetCategoryContainer(_buckets.GetCategory(id)));
            }
            return destroyed;
        }

        public int PruneDestroyedSlots() => _slots.PruneDestroyedSlots(_isDestroyedPredicate, _buckets, null, _removeSlotMappingCallback);

        public void Clear(bool destroyActive = true, bool destroyStaging = false)
        {
            var toDestroy = new List<(GameObject go, bool knownTweenFree)>(_slots.Count);
            for (int i = 0; i < _slots.HighWater; i++)
            {
                if (!_slots.IsAllocated(i)) continue;
                ref var slot = ref _slots[i];
                if (!destroyActive && (slot.Flags & PoolSlotFlags.Active) != 0) continue;
                if (slot.Instance) toDestroy.Add((slot.Instance, (slot.Flags & PoolSlotFlags.KnownTweenFree) != 0));
            }
            _clearEpoch++;
            _slots.RevokeAllVersions(); _slots.Clear(); _buckets.Clear();
            _instanceToSlot.Clear(); _prefabIds.Clear(); _explicitKeyIds.Clear(); _untrackedReturning.Clear(); _untrackedListeners = null;
            for (int i = 0; i < toDestroy.Count; i++)
            {
                var (go, knownTweenFree) = toDestroy[i]; if (!go) continue;
                InvokeBeforeDestroyHook(go, knownTweenFree);
                if (go) DestroyObjectSafe(go);
            }
            if (destroyStaging && _inactiveSpawnStaging) { DestroyObjectSafe(_inactiveSpawnStaging); _inactiveSpawnStaging = null; }
        }

        public void Dispose() { if (!_disposed) { _disposed = true; Clear(destroyActive: true, destroyStaging: true); } }

        // ---- Internal Helpers ----------------------------------------------------------------------------

        private static int[] SnapshotBucketIds(IReadOnlyList<int> list)
        { if (list.Count == 0) return null; var ids = new int[list.Count]; for (int i = 0; i < list.Count; i++) ids[i] = list[i]; return ids; }

        private int[] DrainScratchBuckets()
        { if (_scratchBucketIds.Count == 0) return null; var ids = _scratchBucketIds.ToArray(); _scratchBucketIds.Clear(); return ids; }

        private bool TryGetEvictableContainer(int bucketId, Transform ownerRoot, Predicate<int> canEvictCategory, out Transform container)
        {
            container = null;
            if (!_buckets.IsLive(bucketId)) return false;
            int cat = _buckets.GetCategory(bucketId);
            if (!canEvictCategory(cat)) return false;
            container = GetCategoryContainer(cat);
            return container && container.IsChildOf(ownerRoot);
        }

        private bool CanRetireMatchingBucket(int id, int category, Transform ownerRoot, Transform container,
            Predicate<string> shouldRetireBucketKey, Predicate<GameObject> shouldKeepIdleInstance) =>
            _buckets.IsLive(id) && _buckets.GetCategory(id) == category && !_buckets.IsProtected(id)
            && shouldRetireBucketKey(_buckets.GetName(id)) && AreAllIdleSlotsEvictable(id, ownerRoot, container, shouldKeepIdleInstance);

        private bool AreAllIdleSlotsEvictable(int id, Transform ownerRoot, Transform container, Predicate<GameObject> shouldKeepIdleInstance)
        {
            int idle = _buckets.GetIdleCount(id);
            for (int i = 0; i < idle; i++)
            {
                int s = _buckets.PeekIdle(id, i); if (!_slots.IsAllocated(s)) continue;
                var go = _slots[s].Instance; if (!go) continue;
                if (!CanEvictInactiveObject(go, ownerRoot, container) || (shouldKeepIdleInstance != null && shouldKeepIdleInstance(go))) return false;
            }
            return true;
        }

        private int EndActiveCheckout(int slotIndex) { int b = _slots[slotIndex].BucketId; _slots.EndCheckout(slotIndex); if (b >= 0) _buckets.DecrementActive(b); return b; }

        private int DetachIdleFrontAndDestroy(int bucketId, int maxCount, ref OwnershipFilter filter, Transform ownerRoot, Transform container)
        {
            if (maxCount <= 0) return 0;
            var d = TakeIdleScratch();
            try { _buckets.DetachIdleFront(bucketId, maxCount, ref filter, d); return DestroyDetachedList(d, ownerRoot, container); }
            finally { ReturnIdleScratch(d); }
        }

        private int DetachAndDestroyBucket(int bucketId, Transform ownerRoot, Transform container)
        {
            var d = TakeIdleScratch();
            try { _buckets.RemoveBucket(bucketId, d); return DestroyDetachedList(d, ownerRoot, container); }
            finally { ReturnIdleScratch(d); }
        }

        private int DestroyDetachedList(List<int> detached, Transform ownerRoot, Transform container, List<GameObject> destroyedOut = null)
        {
            int count = detached.Count;
            if (count == 0) return 0;
            for (int i = 0; i < count; i++) if (_slots.IsAllocated(detached[i])) _slots[detached[i]].Flags &= ~PoolSlotFlags.Idle;
            if (ownerRoot && container && !container.IsChildOf(ownerRoot))
            {
                for (int i = 0; i < count; i++) if (_slots.IsAllocated(detached[i])) ReleaseIfDetachedAndUnowned(detached[i], _slots[detached[i]].Instance);
                return 0;
            }
            int destroyed = 0, epoch = _clearEpoch; bool isPlaying = Application.isPlaying; var beforeDestroy = OnBeforeDestroyInstance;
            bool verified = beforeDestroy == null;
            for (int i = 0; i < count && _clearEpoch == epoch; i++)
            {
                int s = detached[i];
                var go = destroyedOut != null && _slots.IsAllocated(s) ? _slots[s].Instance : null;
                if (DestroyDetachedSlot(s, ownerRoot, container, verified, isPlaying, beforeDestroy))
                { destroyed++; if (destroyedOut != null && !ReferenceEquals(go, null)) destroyedOut.Add(go); }
            }
            return destroyed;
        }

        private bool DestroyDetachedSlot(int slotIndex, Transform ownerRoot, Transform container) =>
            DestroyDetachedSlot(slotIndex, ownerRoot, container, containerVerified: false, Application.isPlaying, OnBeforeDestroyInstance);

        private bool DestroyDetachedSlot(int slotIndex, Transform ownerRoot, Transform container, bool containerVerified, bool isPlaying, Action<GameObject, bool> beforeDestroy)
        {
            if (!_slots.IsAllocated(slotIndex)) return false;
            ref var slot = ref _slots[slotIndex];
            var go = slot.Instance; bool knownTweenFree = (slot.Flags & PoolSlotFlags.KnownTweenFree) != 0;
            if (!go) return ReleaseIfDetachedAndUnowned(slotIndex, go);
            if (go.activeSelf || (slot.Flags & (ActiveOrBusyFlags | PoolSlotFlags.Idle)) != 0 || !IsTransformOwned(go, ownerRoot, container, containerVerified))
                return ReleaseIfDetachedAndUnowned(slotIndex, go);
            if (beforeDestroy != null)
            {
                try { beforeDestroy(go, knownTweenFree); } catch (Exception ex) { InvokeExceptionHandler(ex); }
                if (!CanEvictDetachedSlot(slotIndex, go, ownerRoot, container)) return ReleaseIfDetachedAndUnowned(slotIndex, go);
            }
            if (IsSlotBoundTo(slotIndex, go)) ReleaseSlotMapping(slotIndex, go);
            if (isPlaying) Object.Destroy(go); else Object.DestroyImmediate(go);
            return true;
        }

        private bool CanEvictDetachedSlot(int slotIndex, GameObject go, Transform ownerRoot, Transform container)
        {
            if (!go || go.activeSelf) return false;
            if (IsSlotBoundTo(slotIndex, go)) { if ((_slots[slotIndex].Flags & (ActiveOrBusyFlags | PoolSlotFlags.Idle)) != 0) return false; }
            else if (TryGetSlotIndex(go, out int cur) && (_slots[cur].Flags & (ActiveOrBusyFlags | PoolSlotFlags.Idle)) != 0) return false;
            return IsTransformOwned(go, ownerRoot, container, containerVerified: false);
        }

        private bool IsSlotBoundTo(int slotIndex, GameObject go) => _slots.IsAllocated(slotIndex) && ReferenceEquals(_slots[slotIndex].Instance, go);
        private bool IsSameSlotGeneration(int slotIndex, GameObject go, long expectedVersion) => IsSlotBoundTo(slotIndex, go) && _slots[slotIndex].CheckoutVersion == expectedVersion;
        private bool IsUnpooledSameGeneration(int slotIndex, GameObject go, long expectedVersion) =>
            IsSameSlotGeneration(slotIndex, go, expectedVersion) && (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.Idle | PoolSlotFlags.CheckoutReserved)) == 0;
        private bool IsTrackedBusyOrIdle(int slotIndex, GameObject go) =>
            IsSlotBoundTo(slotIndex, go)
                ? (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.Idle | PoolSlotFlags.CheckoutReserved)) != 0
                : (TryGetSlotIndex(go, out int cur) && (_slots[cur].Flags & (ActiveOrBusyFlags | PoolSlotFlags.Idle)) != 0);

        private static bool IsTransformOwned(GameObject go, Transform ownerRoot, Transform container, bool containerVerified) =>
            container ? (containerVerified || !ownerRoot || container.IsChildOf(ownerRoot)) && go.transform.IsChildOf(container)
            : !ownerRoot || go.transform.IsChildOf(ownerRoot);

        private void MapSlot(int slotIndex, GameObject go)
        {
            var id = PoolObjectIdentity.GetId(go);
            if (slotIndex >= _slotIds.Length) { int s = _slotIds.Length; while (s <= slotIndex) s *= 2; Array.Resize(ref _slotIds, s); }
            _slotIds[slotIndex] = id;
            _instanceToSlot[id] = slotIndex;
        }

        private List<int> TakeIdleScratch() { var s = _idleScratch ?? new List<int>(32); _idleScratch = null; return s; }
        private void ReturnIdleScratch(List<int> s) { s.Clear(); if (_idleScratch == null) _idleScratch = s; }

        private bool ReleaseIfDetachedAndUnowned(int slotIndex, GameObject go)
        { if (IsSlotBoundTo(slotIndex, go) && (_slots[slotIndex].Flags & (ActiveOrBusyFlags | PoolSlotFlags.Idle)) == 0) ReleaseSlotMapping(slotIndex, go); return false; }

        private void ReleaseSlotMapping(int slotIndex, GameObject go) { RemovePrunedSlotMapping(slotIndex, go); _slots.Release(slotIndex); }
        private void RemovePrunedSlotMapping(int slotIndex, GameObject go)
        {
            if (ReferenceEquals(go, null)) return;
            var id = (uint)slotIndex < (uint)_slotIds.Length ? _slotIds[slotIndex] : PoolObjectIdentity.GetId(go);
            if (_instanceToSlot.TryGetValue(id, out int m) && m == slotIndex) _instanceToSlot.Remove(id);
        }
        private bool IsCheckoutStillOwned(int slotIndex, GameObject go, long version) => !_disposed && go != null && _slots.IsCheckoutCurrent(slotIndex, version);
        private float GetTime() => TimeProvider != null ? TimeProvider() : (Application.isPlaying ? Time.time : 0f);
        private void InvokeBeforeDestroyHook(GameObject go, bool knownTweenFree) { if (OnBeforeDestroyInstance == null || !go) return; try { OnBeforeDestroyInstance(go, knownTweenFree); } catch (Exception ex) { InvokeExceptionHandler(ex); } }
        private void InvokeExceptionHandler(Exception ex) { if (OnCallbackException != null) OnCallbackException(ex); else Debug.LogException(ex); }
        private static void DestroyObjectSafe(Object obj) { if (!obj) return; if (Application.isPlaying) Object.Destroy(obj); else Object.DestroyImmediate(obj); }

        private GameObject GetOrCreateStaging()
        {
            if (!_inactiveSpawnStaging)
            {
                _inactiveSpawnStaging = new GameObject("InactiveSpawnStaging") { hideFlags = HideFlags.HideAndDontSave };
                _inactiveSpawnStaging.SetActive(false);
                if (_rootTransform) _inactiveSpawnStaging.transform.SetParent(_rootTransform, false);
            }
            return _inactiveSpawnStaging;
        }

        private struct OwnershipFilter : IEvictionOwnershipFilter
        {
            public ManagedObjectPool Pool; public Transform OwnerRoot;
            public bool CanEvictBucket(int bucketId)
            {
                Transform container = Pool.GetCategoryContainer(Pool._buckets.GetCategory(bucketId));
                if (OwnerRoot && container && !container.IsChildOf(OwnerRoot)) return false;
                if (Pool._buckets.GetIdleCount(bucketId) > 0)
                { int s = Pool._buckets.PeekIdle(bucketId, 0); if (Pool._slots.IsAllocated(s) && Pool._slots[s].Instance is { } go && go && container && !go.transform.IsChildOf(container)) return false; }
                return true;
            }
            public bool CanEvictSlot(int bucketId, int slotIndex) =>
                !Pool._slots.IsAllocated(slotIndex) || !Pool._slots[slotIndex].Instance || Pool.CanEvictInactiveObject(Pool._slots[slotIndex].Instance, OwnerRoot, Pool.GetCategoryContainer(Pool._buckets.GetCategory(bucketId)));
        }
    }
}
