using System;
using System.Collections.Generic;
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

        public PoolDiagnosticsSnapshot(
            int liveBuckets, int retiredBuckets, int totalIdle, int totalActive, int allocatedSlots,
            int evictableNonEmpty, int evictableIdleEmpty, int nonEvictable,
            long evictionCount, long evictedInstances, long evictionPasses, long backoffSkips)
        {
            LiveBucketCount = liveBuckets; RetiredBucketCount = retiredBuckets;
            TotalIdleCount = totalIdle; TotalActiveCount = totalActive; AllocatedSlotCount = allocatedSlots;
            EvictableNonEmptyBucketCount = evictableNonEmpty;
            EvictableIdleEmptyBucketCount = evictableIdleEmpty;
            NonEvictableBucketCount = nonEvictable;
            EvictionCount = evictionCount; EvictedInstanceCount = evictedInstances;
            EvictionPassCount = evictionPasses; EvictionBackoffSkipCount = backoffSkips;
        }
    }

    /// <summary>
    /// Instantiable Unity object pool kernel built on <see cref="ZeroEngine.Pool.Core"/> (0 Odin, 0 DOTween).
    /// </summary>
    public sealed class ManagedObjectPool : IPoolLeaseOwner, IPoolEvictionExecutor, IDisposable
    {
        private readonly PoolBucketTable _buckets;
        private readonly PoolSlotTable<GameObject> _slots;
        private readonly PoolEvictionPlanner _planner;
        private readonly Dictionary<PoolObjectId, int> _prefabIds = new Dictionary<PoolObjectId, int>(32);
        private readonly Dictionary<string, int> _explicitKeyIds = new Dictionary<string, int>(16, StringComparer.Ordinal);
        private readonly Dictionary<PoolObjectId, int> _instanceToSlot = new Dictionary<PoolObjectId, int>(64);
        private readonly HashSet<GameObject> _untrackedReturning = new HashSet<GameObject>();
        private readonly List<IPoolLifecycle> _lifecycles = new List<IPoolLifecycle>(4);
        private readonly List<Action<GameObject>> _broadcastListeners = new List<Action<GameObject>>(4);
        private readonly List<int> _scratchBucketIds = new List<int>(16);

        private IPoolLifecycle[] _lifecycleSnapshot = Array.Empty<IPoolLifecycle>();
        private Action<GameObject>[] _broadcastSnapshot = Array.Empty<Action<GameObject>>();
        private Transform[] _categoryContainers = new Transform[8];

        private readonly Predicate<GameObject> _isDestroyedPredicate = static go => !go;
        private readonly Action<int, GameObject> _removeSlotMappingCallback;
        private readonly Action<Exception> _handleCallbackException;

        private Transform _rootTransform;
        private GameObject _inactiveSpawnStaging;
        private Transform _activeEvictionOwnerRoot;
        private int _nextPrefabKey = 1;
        private int _nextExplicitKey = 1;
        private long _evictionCount;
        private long _evictedInstanceCount;
        private bool _disposed;

        public ManagedObjectPool(Transform rootTransform = null, bool lifo = false, int initialCapacity = 32)
        {
            _rootTransform = rootTransform;
            _buckets = new PoolBucketTable(initialCapacity, lifo);
            _slots = new PoolSlotTable<GameObject>(initialCapacity);
            _planner = new PoolEvictionPlanner(_buckets);
            _removeSlotMappingCallback = RemovePrunedSlotMapping;
            _handleCallbackException = InvokeExceptionHandler;
        }

        public PoolBucketTable Buckets => _buckets;
        public PoolSlotTable<GameObject> Slots => _slots;
        public PoolEvictionPlanner EvictionPlanner => _planner;
        public Transform RootTransform { get => _rootTransform; set => _rootTransform = value; }
        public PoolEvictionPolicy EvictionPolicy { get; set; } = PoolEvictionPolicy.Disabled;
        public bool LogUntrackedReturnWarning { get; set; }
        public Func<float> TimeProvider { get; set; }

        public Action<GameObject, Object> OnColdCreate { get; set; }
        public Action<GameObject, Object> OnRentBeforeInitialize { get; set; }
        public Action<GameObject, Object, int> OnAfterPrepareSpawn { get; set; }
        public Action<GameObject, bool> OnBeforeReturnCleanup { get; set; }
        public Action<GameObject, bool> OnBeforeDestroyInstance { get; set; }
        public Action<int, PoolEvictionReason, int> OnEviction { get; set; }
        public Action<Exception> OnCallbackException { get; set; }

        public long EvictionCount => Interlocked.Read(ref _evictionCount);
        public long EvictedInstanceCount => Interlocked.Read(ref _evictedInstanceCount);
        public bool IsDisposed => _disposed;

        public void ResetTelemetryCounters()
        {
            Interlocked.Exchange(ref _evictionCount, 0);
            Interlocked.Exchange(ref _evictedInstanceCount, 0);
        }

        public PoolDiagnosticsSnapshot CaptureDiagnosticsSnapshot()
        {
            var lru = _buckets.Lru;
            return new PoolDiagnosticsSnapshot(
                _buckets.LiveBucketCount, _buckets.RetiredBucketCount,
                _buckets.TotalIdleCount, _buckets.TotalActiveCount, _slots.Count,
                lru.Count(LruPartition.EvictableNonEmpty), lru.Count(LruPartition.EvictableIdleEmpty), lru.Count(LruPartition.NonEvictable),
                EvictionCount, EvictedInstanceCount, _planner.PassCount, _planner.BackoffSkipCount);
        }

        // ---- Identity, Containers, Lifecycles & Listeners ------------------------------------------------

        public static Object NormalizeSourcePrefab(Object source) => PoolObjectIdentity.NormalizeSourcePrefab(source);

        public int GetOrRegisterPrefabKey(Object source)
        {
            var normalized = NormalizeSourcePrefab(source);
            if (!normalized) return 0;
            var id = PoolObjectIdentity.GetId(normalized);
            return _prefabIds.TryGetValue(id, out int key) ? key : (_prefabIds[id] = _nextPrefabKey++);
        }

        public int TryGetPrefabKey(Object source)
        {
            var normalized = NormalizeSourcePrefab(source);
            return normalized && _prefabIds.TryGetValue(PoolObjectIdentity.GetId(normalized), out int key) ? key : 0;
        }

        public int GetOrRegisterExplicitKey(string explicitKey)
        {
            if (string.IsNullOrEmpty(explicitKey)) return 0;
            return _explicitKeyIds.TryGetValue(explicitKey, out int key) ? key : (_explicitKeyIds[explicitKey] = _nextExplicitKey++);
        }

        public int TryGetExplicitKey(string explicitKey) =>
            !string.IsNullOrEmpty(explicitKey) && _explicitKeyIds.TryGetValue(explicitKey, out int key) ? key : 0;

        public void BindCategoryContainer(int category, Transform container)
        {
            if (category < 0) throw new ArgumentOutOfRangeException(nameof(category));
            if (category >= _categoryContainers.Length)
            {
                int size = _categoryContainers.Length;
                while (size <= category) size *= 2;
                Array.Resize(ref _categoryContainers, size);
            }
            _categoryContainers[category] = container;
        }

        public Transform GetCategoryContainer(int category) =>
            (uint)category < (uint)_categoryContainers.Length && _categoryContainers[category] ? _categoryContainers[category] : _rootTransform;

        public void SetCategoryEvictable(int category, bool evictable) => _buckets.SetCategoryEvictable(category, evictable);

        public void RegisterLifecycle(IPoolLifecycle lifecycle)
        {
            if (lifecycle == null) throw new ArgumentNullException(nameof(lifecycle));
            if (!_lifecycles.Contains(lifecycle)) { _lifecycles.Add(lifecycle); _lifecycleSnapshot = _lifecycles.ToArray(); }
        }

        public void UnregisterLifecycle(IPoolLifecycle lifecycle)
        {
            if (lifecycle != null && _lifecycles.Remove(lifecycle)) _lifecycleSnapshot = _lifecycles.ToArray();
        }

        public bool AddReturnListener(GameObject go, Action<GameObject> listener) =>
            TryGetSlotIndex(go, out int slotIndex) && _slots.AddReturnListener(slotIndex, listener);

        public bool RemoveReturnListener(GameObject go, Action<GameObject> listener) =>
            TryGetSlotIndex(go, out int slotIndex) && _slots.RemoveReturnListener(slotIndex, listener);

        public void RegisterBroadcastReturnListener(Action<GameObject> listener)
        {
            if (listener == null) throw new ArgumentNullException(nameof(listener));
            if (!_broadcastListeners.Contains(listener)) { _broadcastListeners.Add(listener); _broadcastSnapshot = _broadcastListeners.ToArray(); }
        }

        public void UnregisterBroadcastReturnListener(Action<GameObject> listener)
        {
            if (listener != null && _broadcastListeners.Remove(listener)) _broadcastSnapshot = _broadcastListeners.ToArray();
        }

        // ---- Spawn ---------------------------------------------------------------------------------------

        public T Spawn<T>(T original, Vector3 position, Quaternion rotation, Transform parent = null,
            int category = 0, int ownerId = 0, string explicitKey = null, bool activateOnSpawn = true,
            bool knownTweenFree = false) where T : Object =>
            Spawn<T, byte>(original, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, 0, null, knownTweenFree, out _);

        public T Spawn<T, TState>(T original, Vector3 position, Quaternion rotation, Transform parent,
            int category, int ownerId, string explicitKey, bool activateOnSpawn,
            TState state, Action<T, TState> initialize, bool knownTweenFree = false) where T : Object =>
            Spawn(original, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, state, initialize, knownTweenFree, out _);

        public PoolSpawnLease SpawnLease(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent = null,
            int category = 0, int ownerId = 0, string explicitKey = null, bool activateOnSpawn = true, bool knownTweenFree = false)
        {
            Spawn<GameObject, byte>(prefab, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, 0, null, knownTweenFree, out var lease);
            return lease;
        }

        public PoolSpawnLease SpawnLease<TState>(GameObject prefab, Vector3 position, Quaternion rotation, Transform parent,
            int category, int ownerId, string explicitKey, bool activateOnSpawn,
            TState state, Action<GameObject, TState> initialize, bool knownTweenFree = false)
        {
            Spawn(prefab, position, rotation, parent, category, ownerId, explicitKey, activateOnSpawn, state, initialize, knownTweenFree, out var lease);
            return lease;
        }

        public T Spawn<T, TState>(T original, Vector3 position, Quaternion rotation, Transform parent,
            int category, int ownerId, string explicitKey, bool activateOnSpawn,
            TState state, Action<T, TState> initialize, bool knownTweenFree, out PoolSpawnLease lease) where T : Object
        {
            lease = default;
            if (_disposed || !original) return null;
            var normalized = NormalizeSourcePrefab(original);
            if (!normalized) return null;

            int prefabKey = GetOrRegisterPrefabKey(normalized);
            int explicitKeyId = GetOrRegisterExplicitKey(explicitKey);
            float now = GetTime();
            int bucketId = _buckets.Find(prefabKey, explicitKeyId, ownerId);
            if (bucketId < 0)
            {
                string bucketName = !string.IsNullOrEmpty(explicitKey) ? explicitKey : normalized.name;
                bucketId = _buckets.GetOrCreate(prefabKey, explicitKeyId, ownerId, category, bucketName, now, out _);
            }

            if (TryDequeueValidIdle(bucketId, out int slotIndex))
                return CompleteCheckout(slotIndex, bucketId, original, fromPool: true, position, rotation, parent, activateOnSpawn, state, initialize, knownTweenFree, now, out lease);

            if (_buckets.GetIdleCount(bucketId) + _buckets.GetActiveCount(bucketId) >= _buckets.GetMaxCapacity(bucketId))
                return null;

            Transform coldParent = parent ? parent : null;
            slotIndex = CreateColdSlot(original, prefabKey, bucketId, ownerId, position, rotation, coldParent, knownTweenFree);
            if (slotIndex < 0) return null;
            return CompleteCheckout(slotIndex, bucketId, original, fromPool: false, position, rotation, parent, activateOnSpawn, state, initialize, knownTweenFree, now, out lease);
        }

        public T TrySpawnFromBucket<T, TState>(int bucketId, Vector3 position, Quaternion rotation, Transform parent,
            bool activateOnSpawn, TState state, Action<T, TState> initialize, Object sourceForHooks, out PoolSpawnLease lease) where T : Object
        {
            lease = default;
            if (_disposed || !_buckets.IsLive(bucketId) || !TryDequeueValidIdle(bucketId, out int slotIndex)) return null;
            return CompleteCheckout(slotIndex, bucketId, sourceForHooks, fromPool: true, position, rotation, parent, activateOnSpawn, state, initialize, knownTweenFree: false, GetTime(), out lease);
        }

        private int CreateColdSlot<T>(T original, int prefabKey, int bucketId, int ownerId,
            Vector3 position, Quaternion rotation, Transform initialParent, bool knownTweenFree) where T : Object
        {
            var staging = GetOrCreateStaging();
            Object created = Object.Instantiate(original, position, rotation, staging.transform);
            if (!(created is T))
            {
                if (created) DestroyObjectSafe(created as GameObject ?? (created as Component)?.gameObject ?? created);
                return -1;
            }
            GameObject go = created as GameObject ?? (created as Component)?.gameObject;
            if (!go) { if (created) DestroyObjectSafe(created); return -1; }

            try
            {
                OnColdCreate?.Invoke(go, original);
                if (!go) return -1;
                go.SetActive(false);
                go.transform.SetParent(initialParent, false);
                go.transform.SetPositionAndRotation(position, rotation);
            }
            catch { if (go) DestroyObjectSafe(go); throw; }

            int slotIndex = _slots.Allocate(go, prefabKey, bucketId, ownerId, typedReturnObject: created);
            if (knownTweenFree) _slots[slotIndex].Flags |= PoolSlotFlags.KnownTweenFree;
            _instanceToSlot[PoolObjectIdentity.GetId(go)] = slotIndex;
            return slotIndex;
        }

        private T CompleteCheckout<T, TState>(
            int slotIndex, int bucketId, Object sourceForHooks, bool fromPool,
            Vector3 position, Quaternion rotation, Transform parent, bool activateOnSpawn,
            TState state, Action<T, TState> initialize, bool knownTweenFree, float now, out PoolSpawnLease lease) where T : Object
        {
            GameObject go = _slots[slotIndex].Instance;
            if (knownTweenFree) _slots[slotIndex].Flags |= PoolSlotFlags.KnownTweenFree;

            long version = _slots.BeginCheckout(slotIndex);
            _buckets.IncrementActive(bucketId);
            _buckets.Touch(bucketId, now);

            T typedSpawn = ResolveTypedReturn<T>(slotIndex, go);
            if (!typedSpawn) { RollbackFailedCheckout(slotIndex, go, version); lease = default; return null; }

            lease = new PoolSpawnLease(this, go, unchecked((ulong)version));
            try
            {
                if (!PrepareReservedSetup(slotIndex, go, version, sourceForHooks, fromPool, position, rotation, parent))
                    return null;
                if (initialize != null) { initialize(typedSpawn, state); if (!IsCheckoutStillOwned(slotIndex, go, version)) return null; }
                if (!RunPrepareSpawnHooks(go, sourceForHooks, bucketId, slotIndex, version)) return null;
                ApplyActivation(go, activateOnSpawn);
                return IsCheckoutStillOwned(slotIndex, go, version) ? typedSpawn : null;
            }
            catch { RollbackFailedCheckout(slotIndex, go, version); throw; }
        }

        private bool PrepareReservedSetup(int slotIndex, GameObject go, long version, Object sourceForHooks,
            bool fromPool, Vector3 position, Quaternion rotation, Transform parent)
        {
            _slots[slotIndex].Flags |= PoolSlotFlags.CheckoutReserved;
            try
            {
                if (fromPool)
                {
                    OnRentBeforeInitialize?.Invoke(go, sourceForHooks);
                    if (!IsCheckoutStillOwned(slotIndex, go, version)) return false;
                }
                return ApplyTransformPose(go, slotIndex, version, position, rotation, parent);
            }
            finally
            {
                if (_slots.IsAllocated(slotIndex)) _slots[slotIndex].Flags &= ~PoolSlotFlags.CheckoutReserved;
            }
        }

        private bool RunPrepareSpawnHooks(GameObject go, Object sourceForHooks, int bucketId, int slotIndex, long version)
        {
            var lifecycles = _lifecycleSnapshot;
            for (int i = 0; i < lifecycles.Length; i++)
            {
                lifecycles[i].PrepareSpawn(go);
                if (!IsCheckoutStillOwned(slotIndex, go, version)) return false;
            }
            if (OnAfterPrepareSpawn != null)
            {
                OnAfterPrepareSpawn(go, sourceForHooks, _buckets.GetCategory(bucketId));
                if (!IsCheckoutStillOwned(slotIndex, go, version)) return false;
            }
            return true;
        }

        private static void ApplyActivation(GameObject go, bool activateOnSpawn)
        {
            if (activateOnSpawn) { if (!go.activeSelf) go.SetActive(true); }
            else if (go.activeSelf) { go.SetActive(false); }
        }

        private T ResolveTypedReturn<T>(int slotIndex, GameObject go) where T : Object
        {
            var cached = _slots[slotIndex].TypedReturnObject;
            if (cached is T typedCached) return typedCached;
            return go is T asGo ? asGo : go.GetComponent<T>();
        }

        private bool ApplyTransformPose(GameObject go, int slotIndex, long version, Vector3 position, Quaternion rotation, Transform parent)
        {
            var tr = go.transform;
            bool parentIsDestroyed = !parent && !ReferenceEquals(parent, null);
            if (!parentIsDestroyed)
            {
                Transform effectiveParent = parent ? parent : null;
                if (tr.parent != effectiveParent)
                {
                    tr.SetParent(effectiveParent, false);
                    if (!IsCheckoutStillOwned(slotIndex, go, version)) return false;
                }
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
                var go = slot.Instance;
                if (!go) { ReleaseSlotMapping(slotIndex, go); continue; }
                return true;
            }
            slotIndex = -1;
            return false;
        }

        private void RollbackFailedCheckout(int slotIndex, GameObject go, long version)
        {
            if (!IsCheckoutStillOwned(slotIndex, go, version))
            {
                if (!ReferenceEquals(go, null) && !go && _slots.IsCheckoutCurrent(slotIndex, version))
                {
                    EndActiveCheckout(slotIndex);
                    ReleaseSlotMapping(slotIndex, go);
                }
                return;
            }
            try { ReturnTrackedSlot(slotIndex, go, version, setParentToPool: true, runReturnCleanup: false); }
            catch (Exception cleanupEx) { InvokeExceptionHandler(cleanupEx); }
        }

        // ---- Return & Deactivate -------------------------------------------------------------------------

        public void Deactivate(GameObject go) { if (go) DeactivateCore(go, runReturnCleanup: false, knownTweenFree: false); }

        public bool Return(GameObject go, bool setParentToPool = false, bool allowInactive = false) =>
            ReturnCore(go, setParentToPool, allowInactive, warnIfUntracked: LogUntrackedReturnWarning);

        public bool ReturnOrDeactivate(GameObject go, bool setParentToPool = false, bool allowInactive = false) =>
            ReturnCore(go, setParentToPool, allowInactive, warnIfUntracked: false);

        private bool ReturnCore(GameObject go, bool setParentToPool, bool allowInactive, bool warnIfUntracked)
        {
            if (!go || (!go.activeSelf && !allowInactive)) return false;

            if (TryGetSlotIndex(go, out int slotIndex))
            {
                var flags = _slots[slotIndex].Flags;
                if ((flags & (PoolSlotFlags.CheckoutReserved | PoolSlotFlags.Returning)) != 0) return false;
                if ((flags & PoolSlotFlags.Active) != 0)
                    return ReturnTrackedSlot(slotIndex, go, _slots[slotIndex].CheckoutVersion, setParentToPool, runReturnCleanup: true);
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
            int bucketId = slot.BucketId;
            bool knownTweenFree = (slot.Flags & PoolSlotFlags.KnownTweenFree) != 0;

            slot.Flags |= PoolSlotFlags.Returning;
            int guardedBucketId = bucketId >= 0 && _buckets.GetState(bucketId) != PoolBucketState.Free ? bucketId : -1;
            if (guardedBucketId >= 0) _buckets.BeginReturning(guardedBucketId);

            bool returnedToPool = false;
            int returnedBucketId = -1;
            try
            {
                DeactivateTrackedOrAbort(slotIndex, go, expectedVersion, runReturnCleanup, knownTweenFree);
                returnedToPool = FinishTrackedReturn(slotIndex, go, expectedVersion, setParentToPool, knownTweenFree, out returnedBucketId);
            }
            finally
            {
                if (_slots.IsAllocated(slotIndex)) _slots[slotIndex].Flags &= ~PoolSlotFlags.Returning;
                if (guardedBucketId >= 0) _buckets.EndReturning(guardedBucketId);
            }

            if (returnedToPool && !EvictionPolicy.IsDisabled)
                TryEvictOldest(EvictionPolicy, excludeBucketId: returnedBucketId);
            return returnedToPool;
        }

        private void DeactivateTrackedOrAbort(int slotIndex, GameObject go, long expectedVersion, bool runReturnCleanup, bool knownTweenFree)
        {
            try { DeactivateCore(go, runReturnCleanup, knownTweenFree); }
            catch
            {
                if (_slots.IsCheckoutCurrent(slotIndex, expectedVersion))
                {
                    EndActiveCheckout(slotIndex);
                    ReleaseSlotMapping(slotIndex, go);
                    if (go) DestroyObjectSafe(go);
                }
                throw;
            }
        }

        private bool FinishTrackedReturn(int slotIndex, GameObject go, long expectedVersion, bool setParentToPool, bool knownTweenFree, out int returnedBucketId)
        {
            returnedBucketId = -1;
            if (!_slots.IsCheckoutCurrent(slotIndex, expectedVersion)) return false;

            bool invalidated = (_slots[slotIndex].Flags & PoolSlotFlags.Invalidated) != 0;
            EndActiveCheckout(slotIndex);
            _slots.InvokeAndClearReturnListeners(slotIndex, go, _handleCallbackException);
            InvokeBroadcastListeners(go);

            if (!_slots.IsAllocated(slotIndex)
                || (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved)) != 0)
                return false;
            if (!go) { ReleaseSlotMapping(slotIndex, go); return false; }
            if (go.activeSelf) return false;

            int bucketId = _slots[slotIndex].BucketId;
            invalidated |= (_slots[slotIndex].Flags & PoolSlotFlags.Invalidated) != 0;
            if (invalidated || !_buckets.IsLive(bucketId)) { DestroyInvalidatedReturn(slotIndex, go, knownTweenFree); return false; }

            if (setParentToPool)
            {
                var container = GetCategoryContainer(_buckets.GetCategory(bucketId));
                if (container && go.transform.parent != container) go.transform.SetParent(container, false);
            }

            _slots[slotIndex].Flags |= PoolSlotFlags.Idle;
            _buckets.EnqueueIdle(bucketId, slotIndex, GetTime());
            returnedBucketId = bucketId;
            return true;
        }

        private void DestroyInvalidatedReturn(int slotIndex, GameObject go, bool knownTweenFree)
        {
            InvokeBeforeDestroyHook(go, knownTweenFree);
            bool reborrowed = _slots.IsAllocated(slotIndex)
                && (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved)) != 0;
            if (!go || go.activeSelf || reborrowed)
            {
                if (_slots.IsAllocated(slotIndex) && !reborrowed) ReleaseSlotMapping(slotIndex, go);
                return;
            }
            ReleaseSlotMapping(slotIndex, go);
            DestroyObjectSafe(go);
        }

        private void DeactivateCore(GameObject go, bool runReturnCleanup, bool knownTweenFree)
        {
            if (go.activeSelf) go.SetActive(false);
            if (runReturnCleanup && OnBeforeReturnCleanup != null && go) OnBeforeReturnCleanup(go, knownTweenFree);
            var lifecycles = _lifecycleSnapshot;
            for (int i = 0; i < lifecycles.Length && go; i++) lifecycles[i].PrepareReturn(go);
        }

        private void InvokeBroadcastListeners(GameObject go)
        {
            var snapshot = _broadcastSnapshot;
            for (int i = 0; i < snapshot.Length; i++)
            {
                try { snapshot[i](go); }
                catch (Exception ex) { InvokeExceptionHandler(ex); }
            }
        }

        // ---- IPoolLeaseOwner, Reservations & Slot Queries ------------------------------------------------

        public bool IsActive(GameObject go) =>
            TryGetSlotIndex(go, out int slotIndex) && (_slots[slotIndex].Flags & PoolSlotFlags.Active) != 0;

        public bool IsActiveOrReserved(GameObject go) =>
            TryGetSlotIndex(go, out int slotIndex)
            && (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved | PoolSlotFlags.Returning)) != 0;

        public bool BeginCheckoutReservation(GameObject go)
        {
            if (!TryGetSlotIndex(go, out int slotIndex)) return false;
            _slots[slotIndex].Flags |= PoolSlotFlags.CheckoutReserved;
            return true;
        }

        public void EndCheckoutReservation(GameObject go)
        {
            if (TryGetSlotIndex(go, out int slotIndex)) _slots[slotIndex].Flags &= ~PoolSlotFlags.CheckoutReserved;
        }

        public bool TryGetSlotIndex(GameObject go, out int slotIndex)
        {
            if (ReferenceEquals(go, null)) { slotIndex = -1; return false; }
            return _instanceToSlot.TryGetValue(PoolObjectIdentity.GetId(go), out slotIndex) && _slots.IsAllocated(slotIndex);
        }

        public bool InvalidateActiveSlot(GameObject go)
        {
            if (!TryGetSlotIndex(go, out int slotIndex)) return false;
            _slots[slotIndex].Flags |= PoolSlotFlags.Invalidated;
            return true;
        }

        public bool MigrateSlotBucket(GameObject go, int newBucketId, int newOwnerId) =>
            TryGetSlotIndex(go, out int slotIndex) && _buckets.MigrateSlotBucket(_slots, slotIndex, newBucketId, newOwnerId);

        bool IPoolLeaseOwner.IsSpawnCurrent(GameObject instance, ulong version) =>
            !_disposed && instance != null && TryGetSlotIndex(instance, out int slotIndex)
            && _slots.IsCheckoutCurrent(slotIndex, unchecked((long)version));

        bool IPoolLeaseOwner.TryDespawnLease(GameObject instance, ulong version)
        {
            if (_disposed || ReferenceEquals(instance, null) || !TryGetSlotIndex(instance, out int slotIndex)) return false;
            long expected = unchecked((long)version);
            if (!_slots.IsCheckoutCurrent(slotIndex, expected)) return false;
            if (instance == null) { EndActiveCheckout(slotIndex); ReleaseSlotMapping(slotIndex, instance); return true; }
            return ReturnTrackedSlot(slotIndex, instance, expected, setParentToPool: true, runReturnCleanup: true);
        }

        internal bool TryReleaseActiveToIdleForLegacyDespawn(GameObject instance, ulong? expectedVersion, out bool wasDestroyed)
        {
            wasDestroyed = false;
            if (_disposed || ReferenceEquals(instance, null) || !TryGetSlotIndex(instance, out int slotIndex)) return false;
            if ((_slots[slotIndex].Flags & PoolSlotFlags.Active) == 0) return false;
            if (expectedVersion.HasValue && _slots[slotIndex].CheckoutVersion != unchecked((long)expectedVersion.Value)) return false;

            int bucketId = EndActiveCheckout(slotIndex);
            if (instance == null) { wasDestroyed = true; ReleaseSlotMapping(slotIndex, instance); return true; }
            if ((_slots[slotIndex].Flags & PoolSlotFlags.Invalidated) != 0 || !_buckets.IsLive(bucketId))
            {
                ReleaseSlotMapping(slotIndex, instance);
                DestroyObjectSafe(instance);
                return true;
            }

            var container = GetCategoryContainer(_buckets.GetCategory(bucketId));
            if (container && instance.transform.parent != container) instance.transform.SetParent(container, false);
            _slots[slotIndex].Flags |= PoolSlotFlags.Idle;
            _buckets.EnqueueIdle(bucketId, slotIndex, GetTime());
            return true;
        }

        // ---- Eviction, Memory Pressure & Retirement ------------------------------------------------------

        public bool CanEvictInactiveObject(GameObject go, Transform ownerRoot, Transform container)
        {
            if (!go || go.activeSelf || IsActiveOrReserved(go)) return false;
            if (ownerRoot) return container ? container.IsChildOf(ownerRoot) && go.transform.IsChildOf(container) : go.transform.IsChildOf(ownerRoot);
            return !container || go.transform.IsChildOf(container);
        }

        public int TryEvictOldest(int excludeBucketId = -1, Transform ownerRoot = null) =>
            TryEvictOldest(EvictionPolicy, excludeBucketId, ownerRoot);

        public int TryEvictOldest(in PoolEvictionPolicy policy, int excludeBucketId = -1, Transform ownerRoot = null)
        {
            if (_disposed || policy.IsDisabled) return 0;
            var previousRoot = _activeEvictionOwnerRoot;
            _activeEvictionOwnerRoot = ownerRoot ?? _rootTransform;
            try
            {
                var filter = new OwnershipFilter { Pool = this, OwnerRoot = _activeEvictionOwnerRoot };
                return _planner.Run(GetTime(), policy, excludeBucketId, ref filter, this);
            }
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
            for (int id = 0; id < _buckets.HighWater; id++)
                if (TryGetEvictableContainer(id, ownerRoot, canEvictCategory, out _)) _scratchBucketIds.Add(id);
            if (_scratchBucketIds.Count == 0) return 0;

            var candidates = _scratchBucketIds.ToArray();
            _scratchBucketIds.Clear();
            var filter = new OwnershipFilter { Pool = this, OwnerRoot = ownerRoot };
            int destroyed = 0;

            for (int i = 0; i < candidates.Length; i++)
            {
                int id = candidates[i];
                if (!TryGetEvictableContainer(id, ownerRoot, canEvictCategory, out var container)) continue;
                bool partialOnly = _buckets.IsProtected(id) || !AreAllIdleSlotsEvictable(id, ownerRoot, container, null);
                destroyed += partialOnly
                    ? DetachIdleFrontAndDestroy(id, _buckets.GetIdleCount(id), ref filter, ownerRoot, container)
                    : DetachAndDestroyBucket(id, ownerRoot, container);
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
                if (CanRetireMatchingBucket(id, category, ownerRoot, container, shouldRetireBucketKey, shouldKeepIdleInstance))
                    _scratchBucketIds.Add(id);
            if (_scratchBucketIds.Count == 0) return 0;

            var candidates = _scratchBucketIds.ToArray();
            _scratchBucketIds.Clear();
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

        public int RetireOwner(int ownerId, bool destroyIdleClones = true, Transform ownerRoot = null, List<GameObject> destroyedOut = null)
        {
            if (_disposed) return 0;
            var owned = _buckets.GetOwnerBuckets(ownerId);
            if (owned.Count == 0) return 0;

            Transform root = ownerRoot ?? _rootTransform;
            var detachedEntries = new List<(int slotIndex, Transform container)>();
            var bucketIdle = new List<int>();
            while (owned.Count > 0)
            {
                int bucketId = owned[owned.Count - 1];
                Transform container = _buckets.IsLive(bucketId) ? GetCategoryContainer(_buckets.GetCategory(bucketId)) : root;
                bucketIdle.Clear();
                if (!_buckets.RemoveBucket(bucketId, bucketIdle)) break;
                for (int i = 0; i < bucketIdle.Count; i++) detachedEntries.Add((bucketIdle[i], container));
                owned = _buckets.GetOwnerBuckets(ownerId);
            }

            int destroyed = 0;
            for (int i = 0; i < detachedEntries.Count; i++)
            {
                var (slotIndex, container) = detachedEntries[i];
                if (destroyIdleClones)
                {
                    var go = _slots.IsAllocated(slotIndex) ? _slots[slotIndex].Instance : null;
                    if (DestroyDetachedSlot(slotIndex, root, container))
                    {
                        destroyed++;
                        if (destroyedOut != null && !ReferenceEquals(go, null)) destroyedOut.Add(go);
                    }
                }
                else if (_slots.IsAllocated(slotIndex)) { _slots[slotIndex].Flags &= ~PoolSlotFlags.Idle; ReleaseSlotMapping(slotIndex, _slots[slotIndex].Instance); }
            }
            return destroyed;
        }

        public int GetIdleCountByName(string name)
        {
            var list = _buckets.GetBucketsByName(name);
            int sum = 0;
            for (int i = 0; i < list.Count; i++) sum += _buckets.GetIdleCount(list[i]);
            return sum;
        }

        public int RetireBucket(int bucketId, Transform ownerRoot = null)
        {
            if (_disposed || !_buckets.IsLive(bucketId)) return 0;
            Transform root = ownerRoot ?? _rootTransform;
            Transform container = GetCategoryContainer(_buckets.GetCategory(bucketId));
            var filter = new OwnershipFilter { Pool = this, OwnerRoot = root };
            bool partialOnly = _buckets.IsProtected(bucketId) || !AreAllIdleSlotsEvictable(bucketId, root, container, null);
            return partialOnly
                ? DetachIdleFrontAndDestroy(bucketId, _buckets.GetIdleCount(bucketId), ref filter, root, container)
                : DetachAndDestroyBucket(bucketId, root, container);
        }

        public int DestroyBucketsByName(string name, Transform ownerRoot = null)
        {
            if (_disposed || string.IsNullOrEmpty(name)) return 0;
            var list = _buckets.GetBucketsByName(name);
            if (list.Count == 0) return 0;

            var ids = new int[list.Count];
            for (int i = 0; i < list.Count; i++) ids[i] = list[i];

            Transform root = ownerRoot ?? _rootTransform;
            int destroyed = 0;
            for (int i = 0; i < ids.Length; i++)
                if (_buckets.IsLive(ids[i]))
                    destroyed += DetachAndDestroyBucket(ids[i], root, GetCategoryContainer(_buckets.GetCategory(ids[i])));
            return destroyed;
        }

        public int DestroyRetiredClones(IReadOnlyList<GameObject> clones, Transform ownerRoot = null, Transform container = null)
        {
            if (_disposed || clones == null || clones.Count == 0) return 0;
            Transform root = ownerRoot ?? _rootTransform;
            int destroyed = 0;
            for (int i = 0; i < clones.Count; i++)
            {
                var go = clones[i];
                if (!go) continue;
                if (TryGetSlotIndex(go, out int slotIndex))
                {
                    int bucketId = _slots[slotIndex].BucketId;
                    Transform effective = container ?? (bucketId >= 0 && _buckets.GetState(bucketId) != PoolBucketState.Free
                        ? GetCategoryContainer(_buckets.GetCategory(bucketId)) : root);
                    if (!CanEvictInactiveObject(go, root, effective)) continue;
                    if ((_slots[slotIndex].Flags & PoolSlotFlags.Idle) != 0 && bucketId >= 0)
                        _buckets.RemoveIdleSlot(bucketId, slotIndex);
                    if (DestroyDetachedSlot(slotIndex, root, effective)) destroyed++;
                }
                else if (CanEvictInactiveObject(go, root, container))
                {
                    InvokeBeforeDestroyHook(go, knownTweenFree: false);
                    if (CanEvictInactiveObject(go, root, container)) { DestroyObjectSafe(go); destroyed++; }
                }
            }
            return destroyed;
        }

        public int ShrinkIdleBuckets(float olderThanSeconds, Transform ownerRoot = null)
        {
            if (_disposed) return 0;
            float now = GetTime();
            Transform root = ownerRoot ?? _rootTransform;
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

        public int PruneDestroyedSlots() =>
            _slots.PruneDestroyedSlots(_isDestroyedPredicate, _buckets, prunedSlots: null, onBeforeRelease: _removeSlotMappingCallback);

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

            _slots.RevokeAllVersions();
            _slots.Clear(); _buckets.Clear();
            _instanceToSlot.Clear(); _prefabIds.Clear(); _explicitKeyIds.Clear(); _untrackedReturning.Clear();

            for (int i = 0; i < toDestroy.Count; i++)
            {
                var (go, knownTweenFree) = toDestroy[i];
                if (!go) continue;
                InvokeBeforeDestroyHook(go, knownTweenFree);
                if (go) DestroyObjectSafe(go);
            }
            if (destroyStaging && _inactiveSpawnStaging) { DestroyObjectSafe(_inactiveSpawnStaging); _inactiveSpawnStaging = null; }
        }

        public void Dispose() { if (!_disposed) { _disposed = true; Clear(destroyActive: true, destroyStaging: true); } }

        // ---- Internal Helpers ----------------------------------------------------------------------------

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
            && shouldRetireBucketKey(_buckets.GetName(id))
            && AreAllIdleSlotsEvictable(id, ownerRoot, container, shouldKeepIdleInstance);

        private bool AreAllIdleSlotsEvictable(int id, Transform ownerRoot, Transform container, Predicate<GameObject> shouldKeepIdleInstance)
        {
            int idle = _buckets.GetIdleCount(id);
            for (int i = 0; i < idle; i++)
            {
                int slotIndex = _buckets.PeekIdle(id, i);
                if (!_slots.IsAllocated(slotIndex)) continue;
                var go = _slots[slotIndex].Instance;
                if (!go) continue;
                if (!CanEvictInactiveObject(go, ownerRoot, container)) return false;
                if (shouldKeepIdleInstance != null && shouldKeepIdleInstance(go)) return false;
            }
            return true;
        }

        private int EndActiveCheckout(int slotIndex)
        {
            int bucketId = _slots[slotIndex].BucketId;
            _slots.EndCheckout(slotIndex);
            if (bucketId >= 0) _buckets.DecrementActive(bucketId);
            return bucketId;
        }

        private int DetachIdleFrontAndDestroy(int bucketId, int maxCount, ref OwnershipFilter filter, Transform ownerRoot, Transform container)
        {
            if (maxCount <= 0) return 0;
            var detached = new List<int>(maxCount);
            _buckets.DetachIdleFront(bucketId, maxCount, ref filter, detached);
            return DestroyDetachedList(detached, ownerRoot, container);
        }

        private int DetachAndDestroyBucket(int bucketId, Transform ownerRoot, Transform container)
        {
            var detached = new List<int>(_buckets.GetIdleCount(bucketId));
            _buckets.RemoveBucket(bucketId, detached);
            return DestroyDetachedList(detached, ownerRoot, container);
        }

        private int DestroyDetachedList(List<int> detached, Transform ownerRoot, Transform container)
        {
            int destroyed = 0;
            for (int i = 0; i < detached.Count; i++)
                if (DestroyDetachedSlot(detached[i], ownerRoot, container)) destroyed++;
            return destroyed;
        }

        private bool DestroyDetachedSlot(int slotIndex, Transform ownerRoot, Transform container)
        {
            if (!_slots.IsAllocated(slotIndex)) return false;
            ref var slot = ref _slots[slotIndex];
            var go = slot.Instance;
            bool knownTweenFree = (slot.Flags & PoolSlotFlags.KnownTweenFree) != 0;
            slot.Flags &= ~PoolSlotFlags.Idle;

            if (!go) { ReleaseSlotMapping(slotIndex, go); return false; }
            if (!CanEvictInactiveObject(go, ownerRoot, container)) return ReleaseIfDetachedAndUnowned(slotIndex, go);

            InvokeBeforeDestroyHook(go, knownTweenFree);
            if (!CanEvictInactiveObject(go, ownerRoot, container)) return ReleaseIfDetachedAndUnowned(slotIndex, go);

            ReleaseSlotMapping(slotIndex, go);
            DestroyObjectSafe(go);
            return true;
        }

        private bool ReleaseIfDetachedAndUnowned(int slotIndex, GameObject go)
        {
            if (_slots.IsAllocated(slotIndex)
                && (_slots[slotIndex].Flags & (PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved | PoolSlotFlags.Returning)) == 0)
                ReleaseSlotMapping(slotIndex, go);
            return false;
        }

        private void ReleaseSlotMapping(int slotIndex, GameObject go) { RemovePrunedSlotMapping(slotIndex, go); _slots.Release(slotIndex); }

        private void RemovePrunedSlotMapping(int slotIndex, GameObject go)
        {
            if (ReferenceEquals(go, null)) return;
            var id = PoolObjectIdentity.GetId(go);
            if (_instanceToSlot.TryGetValue(id, out int mapped) && mapped == slotIndex) _instanceToSlot.Remove(id);
        }

        private bool IsCheckoutStillOwned(int slotIndex, GameObject go, long version) =>
            !_disposed && go != null && _slots.IsCheckoutCurrent(slotIndex, version);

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

        private float GetTime() => TimeProvider != null ? TimeProvider() : (Application.isPlaying ? Time.time : 0f);

        private void InvokeBeforeDestroyHook(GameObject go, bool knownTweenFree)
        {
            if (OnBeforeDestroyInstance == null || !go) return;
            try { OnBeforeDestroyInstance(go, knownTweenFree); }
            catch (Exception ex) { InvokeExceptionHandler(ex); }
        }

        private void InvokeExceptionHandler(Exception ex) { if (OnCallbackException != null) OnCallbackException(ex); else Debug.LogException(ex); }

        private static void DestroyObjectSafe(Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) Object.Destroy(obj); else Object.DestroyImmediate(obj);
        }

        private struct OwnershipFilter : IEvictionOwnershipFilter
        {
            public ManagedObjectPool Pool;
            public Transform OwnerRoot;

            public bool CanEvictBucket(int bucketId)
            {
                Transform container = Pool.GetCategoryContainer(Pool._buckets.GetCategory(bucketId));
                if (OwnerRoot && container && !container.IsChildOf(OwnerRoot)) return false;
                if (Pool._buckets.GetIdleCount(bucketId) > 0)
                {
                    int firstSlot = Pool._buckets.PeekIdle(bucketId, 0);
                    if (Pool._slots.IsAllocated(firstSlot))
                    {
                        var go = Pool._slots[firstSlot].Instance;
                        if (go && container && !go.transform.IsChildOf(container)) return false;
                    }
                }
                return true;
            }

            public bool CanEvictSlot(int bucketId, int slotIndex)
            {
                if (!Pool._slots.IsAllocated(slotIndex)) return true;
                var go = Pool._slots[slotIndex].Instance;
                return !go || Pool.CanEvictInactiveObject(go, OwnerRoot, Pool.GetCategoryContainer(Pool._buckets.GetCategory(bucketId)));
            }
        }
    }
}
