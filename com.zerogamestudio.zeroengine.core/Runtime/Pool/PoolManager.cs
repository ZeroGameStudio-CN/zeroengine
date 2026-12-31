using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITASK_ENABLED
using System.Threading;
using Cysharp.Threading.Tasks;
#endif
#if ADDRESSABLES_ENABLED
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
#endif

namespace ZeroEngine.Pool
{
    public enum PoolType { None, UI, VFX, Audio, Characters, Projectiles }

    /// <summary>向后兼容对象池管理器薄包装，底层委托 <see cref="ManagedObjectPool"/>。</summary>
    public class PoolManager : ZeroEngine.Core.PersistentSingleton<PoolManager>, IPoolLeaseOwner
    {
        private const int DefaultPoolMaxCapacity = 1000;
        private const float DefaultShrinkIntervalSeconds = 60f;

        private ManagedObjectPool _pool;
        private Transform _poolsRoot;
        private bool _destroying;

#if ADDRESSABLES_ENABLED
        private readonly Dictionary<string, GameObject> _prefabsByAddressableKey = new();
        private readonly Dictionary<string, AsyncOperationHandle<GameObject>> _addressableHandles = new();
#endif

        private static readonly Action<GameObject, byte> InvokePoolableOnSpawn = static (obj, _) => { if (obj != null && obj.TryGetComponent<IPoolable>(out var p)) p.OnSpawn(); };
        public ManagedObjectPool Kernel => _pool;

        protected override void Awake()
        {
            base.Awake();
            if (Instance != this) return;
            _poolsRoot = new GameObject("___PoolManager___").transform;
            _poolsRoot.SetParent(transform);
            _pool = new ManagedObjectPool(_poolsRoot) { OnColdCreate = static (go, original) => go.name = original.name };
            _pool.Buckets.DefaultMaxCapacity = DefaultPoolMaxCapacity;
            foreach (PoolType poolType in Enum.GetValues(typeof(PoolType)))
            {
                if (poolType == PoolType.None) continue;
                var poolParentGO = new GameObject($"{poolType} Pool");
                poolParentGO.transform.SetParent(_poolsRoot);
                _pool.BindCategoryContainer((int)poolType, poolParentGO.transform);
            }
#if UNITASK_ENABLED
            ShrinkPoolsRoutine(this.GetCancellationTokenOnDestroy()).Forget();
#else
            StartCoroutine(ShrinkPoolsCoroutine());
#endif
        }

        public GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation, PoolType poolType = PoolType.None, bool autoActive = true)
        {
            if (prefab == null || _destroying || _pool == null) return null;
            var lease = SpawnInternalLease(prefab, position, rotation, poolType, autoActive);
            var instance = lease.Instance; if (instance == null) lease.Dispose();
            return instance;
        }

        public PoolSpawnLease SpawnLease(GameObject prefab, Vector3 position, Quaternion rotation, PoolType poolType = PoolType.None, bool autoActive = true) =>
            !Application.isPlaying || _destroying || prefab == null || _pool == null ? default : SpawnInternalLease(prefab, position, rotation, poolType, autoActive);

        public T Spawn<T>(T prefabComponent, Vector3 position, Quaternion rotation, PoolType poolType = PoolType.None, bool autoActive = true) where T : Component =>
            Spawn(prefabComponent.gameObject, position, rotation, poolType, autoActive) is { } obj ? obj.GetComponent<T>() : null;

        public void Despawn(GameObject obj)
        {
            if (!Application.isPlaying || obj == null || _pool == null || DespawnInternal(obj, null)) return;
            Debug.LogWarning($"[PoolManager] Despawn failed. Object {obj.name} not found in active lookup. Destroying it.");
            Destroy(obj);
        }

#if UNITASK_ENABLED
        public async UniTask PreloadAsync(GameObject prefab, int count, PoolType poolType = PoolType.None, int minSize = 0)
        {
            if (prefab == null || _destroying || _pool == null) return;
            SetBucketMinSize(prefab, poolType, minSize);
            for (int i = 0; i < count; i++) { var obj = Spawn(prefab, Vector3.zero, Quaternion.identity, poolType, false); if (obj != null) Despawn(obj); await UniTask.Yield(); }
        }
#endif

#if ADDRESSABLES_ENABLED && UNITASK_ENABLED
        public async UniTask<GameObject> SpawnAsync(AssetReferenceGameObject assetReference, Vector3 position, Quaternion rotation, PoolType poolType = PoolType.None, bool autoActive = true) =>
            assetReference.RuntimeKeyIsValid() && await GetOrLoadAddressablePrefabAsync(assetReference) is { } prefab ? Spawn(prefab, position, rotation, poolType, autoActive) : null;

        public async UniTask<T> SpawnAsync<T>(AssetReferenceGameObject assetReference, Vector3 position, Quaternion rotation, PoolType poolType = PoolType.None, bool autoActive = true) where T : Component =>
            await SpawnAsync(assetReference, position, rotation, poolType, autoActive) is { } obj ? obj.GetComponent<T>() : null;

        public async UniTask PreloadAsync(AssetReferenceGameObject assetReference, int count, PoolType poolType = PoolType.None, int minSize = 0)
        { if (assetReference.RuntimeKeyIsValid() && await GetOrLoadAddressablePrefabAsync(assetReference) is { } prefab) await PreloadAsync(prefab, count, poolType, minSize); }

        private async UniTask<GameObject> GetOrLoadAddressablePrefabAsync(AssetReferenceGameObject assetReference)
        {
            string key = assetReference.RuntimeKey.ToString();
            if (_prefabsByAddressableKey.TryGetValue(key, out var cached) && cached != null) return cached;
            if (_addressableHandles.TryGetValue(key, out var existing)) return await AwaitExistingAddressableHandleAsync(key, existing);

            var handle = assetReference.LoadAssetAsync<GameObject>();
            _addressableHandles[key] = handle;
            try { await handle.ToUniTask(); }
            catch (Exception ex) { LogAddressableLoadFailure(key, ex); ReleaseFailedAddressableHandle(key, handle); return null; }

            if (TryCacheLoadedAddressableHandle(key, handle, out var result)) return result;
            LogAddressableLoadFailure(key, null);
            ReleaseFailedAddressableHandle(key, handle);
            return null;
        }

        private async UniTask<GameObject> AwaitExistingAddressableHandleAsync(string key, AsyncOperationHandle<GameObject> existing)
        {
            try { await existing.ToUniTask(); }
            catch (Exception ex) { LogAddressableLoadFailure(key, ex); return null; }
            return TryCacheLoadedAddressableHandle(key, existing, out var result) ? result : null;
        }

        private bool TryCacheLoadedAddressableHandle(string key, AsyncOperationHandle<GameObject> handle, out GameObject result)
        {
            result = null;
            if (_destroying || !handle.IsValid() || handle.Status != AsyncOperationStatus.Succeeded || handle.Result == null) return false;
            if (!_addressableHandles.TryGetValue(key, out var active) || !active.Equals(handle)) return false;
            _prefabsByAddressableKey[key] = result = handle.Result;
            return true;
        }

        private void ReleaseFailedAddressableHandle(string key, AsyncOperationHandle<GameObject> handle)
        {
            if (_addressableHandles.TryGetValue(key, out var cur) && cur.Equals(handle))
            { _addressableHandles.Remove(key); if (handle.IsValid()) Addressables.Release(handle); }
        }

        private void LogAddressableLoadFailure(string key, Exception ex)
        { if (!_destroying) Debug.LogError(ex != null ? $"[PoolManager] Failed to load Addressable: {key} ({ex.Message})" : $"[PoolManager] Failed to load Addressable: {key}"); }
#endif

        private PoolSpawnLease SpawnInternalLease(GameObject prefab, Vector3 position, Quaternion rotation, PoolType poolType, bool autoActive)
        {
            if (this == null || _destroying || _pool == null || prefab == null) return default;
            _pool.Spawn(prefab, position, rotation, null, (int)poolType, 0, null, autoActive, (byte)0, InvokePoolableOnSpawn, false, out var kernelLease);
            return kernelLease.IsCurrent ? new PoolSpawnLease(this, kernelLease.RawInstance, kernelLease.Version) : default;
        }

        private void SetBucketMinSize(GameObject prefab, PoolType poolType, int minSize)
        {
            if (minSize <= 0 || _pool == null) return;
            int bucketId = _pool.Buckets.GetOrCreate(_pool.GetOrRegisterPrefabKey(prefab), 0, 0, (int)poolType, prefab.name, Time.time, out _);
            _pool.Buckets.SetMinIdle(bucketId, Math.Max(_pool.Buckets.GetMinIdle(bucketId), minSize));
        }

        bool IPoolLeaseOwner.IsSpawnCurrent(GameObject instance, ulong version) => this != null && !_destroying && _pool != null && ((IPoolLeaseOwner)_pool).IsSpawnCurrent(instance, version);
        bool IPoolLeaseOwner.TryDespawnLease(GameObject instance, ulong version) => this != null && _pool != null && DespawnInternal(instance, version);

        private bool DespawnInternal(GameObject instance, ulong? expectedVersion)
        {
            if (!_pool.TryReleaseActiveToIdleForLegacyDespawn(instance, expectedVersion, out bool wasDestroyed)) return false;
            if (wasDestroyed) return true;
            try { if (instance != null && instance.TryGetComponent<IPoolable>(out var poolable)) poolable.OnDespawn(); return true; }
            finally { if (instance != null && !_pool.IsActive(instance)) instance.SetActive(false); }
        }

#if UNITASK_ENABLED
        private async UniTask ShrinkPoolsRoutine(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            { try { await UniTask.Delay(TimeSpan.FromSeconds(10), ignoreTimeScale: true, cancellationToken: cancellationToken); } catch (OperationCanceledException) { break; } _pool?.ShrinkIdleBuckets(DefaultShrinkIntervalSeconds, _poolsRoot); }
        }
#else
        private System.Collections.IEnumerator ShrinkPoolsCoroutine() { var wait = new WaitForSecondsRealtime(10f); while (true) { yield return wait; _pool?.ShrinkIdleBuckets(DefaultShrinkIntervalSeconds, _poolsRoot); } }
#endif

        protected override void OnDestroy() { _destroying = true; try { ClearAllPools(); _pool?.Dispose(); } finally { base.OnDestroy(); } }

        public void ClearAllPools()
        {
#if ADDRESSABLES_ENABLED
            var handles = new List<AsyncOperationHandle<GameObject>>(_addressableHandles.Values);
            _prefabsByAddressableKey.Clear(); _addressableHandles.Clear();
#endif
            _pool?.Clear(destroyActive: true, destroyStaging: false);
#if ADDRESSABLES_ENABLED
            foreach (var handle in handles) if (handle.IsValid()) Addressables.Release(handle);
#endif
        }
    }

    public static class PoolExtensions
    {
        public static void Despawn(this GameObject obj) { if (PoolManager.Instance != null) PoolManager.Instance.Despawn(obj); }
    }
}
