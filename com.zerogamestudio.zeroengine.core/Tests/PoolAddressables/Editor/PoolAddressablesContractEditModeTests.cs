using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using ZeroEngine.Pool;
using ZeroEngine.Pool.Addressables;
using ZeroEngine.Pool.Core;
using Object = UnityEngine.Object;
using UnityAddressables = UnityEngine.AddressableAssets.Addressables;

namespace ZeroEngine.Pool.Addressables.Tests
{
    [TestFixture]
    public sealed class PoolAddressablesContractEditModeTests
    {
        private sealed class SampleComponent : MonoBehaviour { }
        private sealed class SampleAsset : ScriptableObject { }

        private sealed class TestCache : AddressableResourceCache<SampleComponent>
        {
            private readonly ResourceOwnerRegistry _registry;
            public readonly Dictionary<string, Func<AsyncOperationHandle<Object>>> Loaders = new();
            public readonly List<string> Events = new();
            public readonly List<AsyncOperationHandle> ReleasedHandles = new();
            public readonly HashSet<SampleComponent> KeepUnderPressure = new();
            public readonly HashSet<string> ActiveConsumers = new();
            public Action<string, SampleComponent> OnUnloadHook;
            public Action<string, SampleComponent> OnBeforeUnloadHook;
            public Func<SampleComponent, bool> ShouldDestroyPoolHook;
            public Action<string> BeforeStartLoadHook;
            public Action<AsyncOperationHandle> OnReleaseHook;
            public int PressureBlockedCount;
            public int LoadStartCount;
            public bool Quitting;

            public TestCache(int maxSize, ResourceOwnerRegistry registry, bool destroyPoolOnUnload = false)
                : base(maxSize, destroyPoolOnUnload, registerSession: false)
            {
                _registry = registry;
            }

            protected override ResourceOwnerRegistry OwnerRegistry => _registry;
            protected override bool IsQuitting => Quitting;

            protected override bool TryExtract(Object raw, out SampleComponent typed)
            {
                typed = raw is GameObject go ? go.GetComponent<SampleComponent>() : raw as SampleComponent;
                return typed != null;
            }

            protected override AsyncOperationHandle<TResult> BeginAssetLoad<TResult>(Func<AsyncOperationHandle<TResult>> startLoad)
            {
                if (typeof(TResult) == typeof(Object) && NextLoaderKey != null && Loaders.TryGetValue(NextLoaderKey, out var factory))
                {
                    LoadStartCount++;
                    BeforeStartLoadHook?.Invoke(NextLoaderKey);
                    return ((AsyncOperationHandle)factory()).Convert<TResult>();
                }
                throw new InvalidOperationException($"Unexpected Addressables load in EditMode mock for key '{NextLoaderKey}'.");
            }

            public string NextLoaderKey;
            protected override object ResolveAddressableKey(string key) { NextLoaderKey = key; return key; }

            protected override void OnAssetOwnerRegistered(string key, SampleComponent asset, ResourceOwnerHandle ownerHandle) =>
                Events.Add("owner:" + key);

            protected override void OnBeforeUnload(string key, SampleComponent asset)
            {
                Events.Add("before-unload:" + key);
                OnBeforeUnloadHook?.Invoke(key, asset);
            }

            protected override void OnUnload(string key, SampleComponent asset)
            {
                Events.Add("unload:" + key);
                OnUnloadHook?.Invoke(key, asset);
            }

            protected override void ReleaseAddressableHandle(AsyncOperationHandle handle)
            {
                ReleasedHandles.Add(handle);
                base.ReleaseAddressableHandle(handle);
                OnReleaseHook?.Invoke(handle);
            }

            public void SeedEntry(string key, SampleComponent asset, AsyncOperationHandle handle) => SeedEntryForTests(key, asset, handle, null, touchUsage: true);
            public void ScheduleDeferred(string key, AsyncOperationHandle handle) => ScheduleDeferredReleaseForTests(key, handle);
            public void SeedDestroyed(string key, AsyncOperationHandle handle) => SeedDestroyedReleaseForTests(key, handle);

            protected override bool ShouldDestroyPool(SampleComponent obj) => ShouldDestroyPoolHook != null && ShouldDestroyPoolHook(obj);
            protected override bool ShouldKeepLoadedUnderCachePressure(SampleComponent obj) => obj && KeepUnderPressure.Contains(obj);
            protected override bool HasActiveRuntimeConsumerForMemoryPressure(string key, SampleComponent obj) => ActiveConsumers.Contains(key);
            protected override void OnCachePressureBlocked(int cacheCount, int maxCacheSize, int protectedCount) => PressureBlockedCount++;
        }

        private readonly List<Object> _toDestroy = new();
        private readonly List<AsyncOperationHandle> _handlesToRelease = new();
        private GameObject _rootGo;
        private GameObject _containerGo;
        private ManagedObjectPool _pool;
        private ResourceOwnerRegistry _registry;

        [SetUp]
        public void SetUp()
        {
            AddressableCloneLease.ResetSessionState(clearSharedLeaseLookup: true);
            _rootGo = Track(new GameObject("AddrPoolRoot"));
            _containerGo = Track(new GameObject("AddrContainer"));
            _containerGo.transform.SetParent(_rootGo.transform, false);
            _pool = new ManagedObjectPool(_rootGo.transform);
            _pool.BindCategoryContainer(1, _containerGo.transform);
            _pool.SetCategoryEvictable(1, true);
            _registry = new ResourceOwnerRegistry(_pool);
        }

        [TearDown]
        public void TearDown()
        {
            _pool?.Dispose();
            _registry?.Clear();
            AddressableCloneLease.ResetSessionState(clearSharedLeaseLookup: true);
            for (int i = _toDestroy.Count - 1; i >= 0; i--)
                if (_toDestroy[i]) Object.DestroyImmediate(_toDestroy[i]);
            _toDestroy.Clear();
            for (int i = _handlesToRelease.Count - 1; i >= 0; i--)
                if (_handlesToRelease[i].IsValid()) UnityAddressables.Release(_handlesToRelease[i]);
            _handlesToRelease.Clear();
        }

        private T Track<T>(T obj) where T : Object { _toDestroy.Add(obj); return obj; }

        private static SampleComponent AwaitSync(Task<SampleComponent> task)
        {
            Assert.That(task.IsCompleted, Is.True, "EditMode mock load must complete synchronously to avoid main-thread deadlock.");
            return task.GetAwaiter().GetResult();
        }

        private AsyncOperationHandle<Object> CreateCompletedHandle(Object result)
        {
            var h = UnityAddressables.ResourceManager.CreateCompletedOperation(result, null);
            _handlesToRelease.Add(h);
            return h;
        }

        [Test]
        public void FindOwner_HonorsNonGoAssets_AncestorClimb_LeaseBoundary_ExplicitStop_AndRetiredFallback()
        {
            var loneGo = Track(new GameObject("Lone"));
            Assert.That(_registry.FindOwner(loneGo, allowRetired: true, out bool explicitBound), Is.Null);
            Assert.That(explicitBound, Is.False);

            var scriptable = Track(ScriptableObject.CreateInstance<SampleAsset>());
            var assetHandle = CreateCompletedHandle(scriptable);
            var assetOwner = _registry.RegisterAddressableOwner(scriptable, assetHandle, "asset.key");
            Assert.That(_registry.FindOwner(scriptable, allowRetired: false, out explicitBound), Is.SameAs(assetOwner));
            Assert.That(explicitBound, Is.True);

            var ancestor = Track(new GameObject("Ancestor"));
            var leasedClone = Track(new GameObject("LeasedClone"));
            var child = Track(new GameObject("Child"));
            leasedClone.transform.SetParent(ancestor.transform, false);
            child.transform.SetParent(leasedClone.transform, false);

            var ancestorHandle = CreateCompletedHandle(ancestor);
            var cloneHandle = CreateCompletedHandle(leasedClone);
            _registry.RegisterAddressableOwner(ancestor, ancestorHandle, "ancestor");
            var cloneOwner = new ResourceOwnerHandle(cloneHandle, "clone", leasedClone);
            UnityAddressables.ResourceManager.Acquire(cloneHandle);
            AddressableCloneLease.AttachShared(leasedClone, cloneHandle, cloneOwner, _registry, trackForPoolRetirement: false);

            Assert.That(_registry.FindOwner(child, allowRetired: false, out explicitBound), Is.SameAs(cloneOwner));
            Assert.That(explicitBound, Is.True);

            cloneOwner.Retire();
            Assert.That(_registry.FindOwner(child, allowRetired: false, out explicitBound), Is.Null,
                "Retired leased clone is an explicit boundary; must not climb to live ancestor.");
            Assert.That(explicitBound, Is.True);
            Assert.That(_registry.FindOwner(child, allowRetired: true, out explicitBound), Is.SameAs(cloneOwner),
                "allowRetired:true must observe retired-but-valid token.");
            Assert.That(_registry.HasOnlyRetiredOwners(child), Is.True);

            var acquired = _registry.AcquirePrefabOwnerDependencies(child, out var acquiredOwner);
            Assert.That(acquired.IsValid(), Is.True);
            Assert.That(acquiredOwner, Is.SameAs(cloneOwner));
            UnityAddressables.Release(acquired);

            var explicitMid = Track(new GameObject("ExplicitMid"));
            var explicitChild = Track(new GameObject("ExplicitChild"));
            explicitMid.transform.SetParent(ancestor.transform, false);
            explicitChild.transform.SetParent(explicitMid.transform, false);
            var midHandle = CreateCompletedHandle(explicitMid);
            var midOwner = _registry.RegisterAddressableOwner(explicitMid, midHandle, "mid");
            midOwner.Retire();
            Assert.That(_registry.FindOwner(explicitChild, allowRetired: false, out explicitBound), Is.Null);
            Assert.That(explicitBound, Is.True);
            Assert.That(_registry.FindOwner(explicitChild, allowRetired: true, out _), Is.SameAs(midOwner));
        }

        [Test]
        public void StaleInferredBucketPurge_BackfillLeaseAtomicMigration_DerivedDeps_AndRetireOwnerO1()
        {
            var parentOwnerGo = Track(new GameObject("ParentOwner"));
            var childPrefab = Track(new GameObject("ChildPrefab"));
            var derivedPrefab = Track(new GameObject("DerivedPrefab"));
            var hParent = CreateCompletedHandle(parentOwnerGo);
            var hExplicit = CreateCompletedHandle(childPrefab);
            var parentOwner = _registry.RegisterAddressableOwner(parentOwnerGo, hParent, "parent");

            _registry.RegisterInferredParentDependencies(childPrefab, parentOwnerGo);
            var inferredClone = _pool.Spawn(childPrefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1, ownerId: parentOwner.OwnerId);
            _pool.Return(inferredClone, setParentToPool: true);
            Assert.That(_pool.Buckets.GetIdleCount(_pool.Buckets.Find(_pool.TryGetPrefabKey(childPrefab), 0, parentOwner.OwnerId)), Is.EqualTo(1));

            // Explicit owner flips HasExplicitOwner false->true and purges stale inferred bucket.
            var explicitOwner = _registry.RegisterAddressableOwner(childPrefab, hExplicit, "child.explicit");
            Assert.That(inferredClone == null, Is.True, "Stale inferred idle clone must be purged when explicit owner is registered.");
            Assert.That(_pool.Slots.Count, Is.Zero, "Purge must not leave zombie slots.");

            // Derived explicit dependency registration increments telemetry and binds owner.
            _registry.ResetTelemetryCounters();
            _registry.RegisterDerivedAssetDependencies(derivedPrefab, childPrefab);
            Assert.That(_registry.DerivedDependencyRegistrationCount, Is.EqualTo(1));
            Assert.That(_registry.FindOwner(derivedPrefab, allowRetired: false), Is.SameAs(explicitOwner));

            // Unowned (0) fallback + BackfillLeaseIfMissing migrates active slot atomically to explicitOwner bucket.
            var prewarmed = _pool.Spawn(childPrefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1, ownerId: 0);
            _registry.RecordPooledCloneSource(prewarmed, childPrefab);
            _pool.Return(prewarmed, setParentToPool: true);

            int reusableBucket = _registry.ResolveReusableBucket(childPrefab, 0, out var primary);
            Assert.That(primary, Is.SameAs(explicitOwner));
            Assert.That(reusableBucket, Is.EqualTo(_pool.Buckets.Find(_pool.TryGetPrefabKey(childPrefab), 0, 0)));

            var borrowed = _pool.TrySpawnFromBucket<GameObject, byte>(reusableBucket, Vector3.zero, Quaternion.identity,
                _containerGo.transform, true, 0, null, childPrefab, out _);
            Assert.That(borrowed, Is.SameAs(prewarmed));
            Assert.That(_registry.BackfillLeaseIfMissing(borrowed, childPrefab, explicitKeyId: 0, category: 1), Is.True);
            Assert.That(_registry.IsOwnerKeyCompatible(borrowed, "child.explicit"), Is.True);
            Assert.That(_registry.IsOwnerKeyCompatible(borrowed, "wrong.key"), Is.False);
            Assert.That(_registry.IsPooledCloneRetiredOrStale(borrowed, out _), Is.False);

            int newBucket = _pool.Buckets.Find(_pool.TryGetPrefabKey(childPrefab), 0, explicitOwner.OwnerId);
            Assert.That(newBucket, Is.GreaterThanOrEqualTo(0));
            Assert.That(_pool.Buckets.GetActiveCount(reusableBucket), Is.Zero, "Old unowned bucket ActiveCount transferred.");
            Assert.That(_pool.Buckets.GetActiveCount(newBucket), Is.EqualTo(1), "New owned bucket ActiveCount incremented.");
            Assert.That(_pool.Return(borrowed, setParentToPool: true), Is.True);
            Assert.That(_pool.Buckets.GetIdleCount(newBucket), Is.EqualTo(1));

            // RetireOwner detaches owned bucket and destroys idle clones cleanly.
            int retiredDestroyed = _registry.RetireOwner(explicitOwner, destroyIdleClones: true, ownerRoot: _rootGo.transform);
            Assert.That(retiredDestroyed, Is.EqualTo(1));
            Assert.That(borrowed == null, Is.True);
            Assert.That(_pool.Buckets.GetOwnerBuckets(explicitOwner.OwnerId), Is.Empty);
        }

        [Test]
        public void AddressableCloneLease_DeferredReleaseQueue_HonorsGenerationFenceAndQuitting()
        {
            var go = Track(new GameObject("LeasedObj"));
            var h1 = CreateCompletedHandle(go);
            var h2 = CreateCompletedHandle(go);
            var released = new List<AsyncOperationHandle>();
            AddressableCloneLease.ReleaseHandleOverrideForTests = h => released.Add(h);

            long gen = AddressableCloneLease.CurrentReleaseSessionGeneration;
            AddressableCloneLease.EnqueuePendingLeaseReleaseForTests(h1, "k1", "o1", isShared: true, "test", enqueueFrame: 10);
            AddressableCloneLease.EnqueuePendingLeaseReleaseForTests(h2, "k2", "o2", isShared: false, "test", enqueueFrame: 11);

            Assert.That(AddressableCloneLease.DrainDuePendingReleasesForTests(currentFrame: 10, gen), Is.Zero);
            Assert.That(AddressableCloneLease.DrainDuePendingReleasesForTests(currentFrame: 11, gen), Is.EqualTo(1));
            Assert.That(released, Has.Count.EqualTo(1));

            AddressableCloneLease.SetApplicationQuittingForTests(true);
            Assert.That(AddressableCloneLease.DrainDuePendingReleasesForTests(currentFrame: 20, gen), Is.Zero);
            Assert.That(AddressableCloneLease.PendingReleaseCount, Is.Zero);
            Assert.That(released, Has.Count.EqualTo(1));
        }

        [Test]
        public void AddressableResourceCache_LoadTryExtract_4PhaseBatchUnload_AndExceptionIsolation()
        {
            var prefabA = Track(new GameObject("EntityA"));
            var compA = prefabA.AddComponent<SampleComponent>();
            var prefabB = Track(new GameObject("EntityB"));
            var compB = prefabB.AddComponent<SampleComponent>();
            var prefabC = Track(new GameObject("EntityC"));
            var compC = prefabC.AddComponent<SampleComponent>();

            var cache = new TestCache(maxSize: 4, _registry, destroyPoolOnUnload: false);
            cache.Loaders["a"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabA, null);
            cache.Loaders["b"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);
            cache.Loaders["c"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabC, null);

            var loadedA = AwaitSync(cache.LoadAsync("a"));
            var loadedB = AwaitSync(cache.LoadAsync("b"));
            var loadedC = AwaitSync(cache.LoadAsync("c"));
            Assert.That(loadedA, Is.SameAs(compA));
            Assert.That(loadedB, Is.SameAs(compB));
            Assert.That(loadedC, Is.SameAs(compC));
            Assert.That(cache.CacheCount, Is.EqualTo(3));
            Assert.That(cache.HasLoadedPoolKey("EntityA"), Is.True);
            Assert.That(cache.Events, Does.Contain("owner:a"));

            Assert.That(cache.TryProtectLoaded(compA), Is.True);
            Assert.That(cache.ProtectedKey, Is.EqualTo("a"));
            cache.KeepUnderPressure.Add(compB);
            cache.SetMaxCacheSize(1);
            Assert.That(cache.CacheCount, Is.EqualTo(2), "EditMode must not permanently pin deliveries; unprotected 'c' must be evicted.");
            Assert.That(cache.ReleasedHandles, Has.Count.EqualTo(1));
            Assert.That(cache.PressureBlockedCount, Is.GreaterThanOrEqualTo(1));

            cache.Events.Clear();
            cache.OnUnloadHook = (k, _) => { if (k == "a") throw new InvalidOperationException("unload-boom-a"); };
            var ex = Assert.Throws<InvalidOperationException>(() => cache.ClearAll(destroyPool: true));
            Assert.That(ex.Message, Is.EqualTo("unload-boom-a"));
            Assert.That(cache.CacheCount, Is.Zero);
            Assert.That(cache.Events, Does.Contain("before-unload:a"));
            Assert.That(cache.Events, Does.Contain("before-unload:b"));
            Assert.That(cache.Events, Does.Not.Contain("before-unload:c"));
            Assert.That(cache.ReleasedHandles, Has.Count.EqualTo(3));
        }

        [Test]
        public void AddressableResourceCache_RetireSession_PreservedOwners_AndResetSessionDeduplication()
        {
            var prefabA = Track(new GameObject("KeepMe"));
            var compA = prefabA.AddComponent<SampleComponent>();
            var prefabB = Track(new GameObject("DropMe"));
            var compB = prefabB.AddComponent<SampleComponent>();

            var cache = new TestCache(maxSize: 4, _registry, destroyPoolOnUnload: false);
            cache.Loaders["keep"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabA, null);
            cache.Loaders["drop"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);

            AwaitSync(cache.LoadAsync("keep"));
            var loadedDrop = AwaitSync(cache.LoadAsync("drop"));

            // Simulate a pooled clone retaining a dependency refcount across pool-preserving cache eviction.
            var cloneDep = cache.AcquireLoadedDependencies("drop", loadedDrop, out var acquiredOwner);
            Assert.That(cloneDep.IsValid(), Is.True);
            _handlesToRelease.Add(cloneDep);

            cache.Unload("drop", destroyPoolOverride: false);
            var preservedOwner = _registry.FindOwner(prefabB, allowRetired: true);
            Assert.That(preservedOwner, Is.SameAs(acquiredOwner));
            Assert.That(preservedOwner.IsLive, Is.True, "Preserved unload keeps owner token live while clone refcount holds handle valid.");

            cache.RetireSession(destroyPool: true, keepLoaded: obj => obj == compA);
            Assert.That(cache.CacheCount, Is.EqualTo(1));
            Assert.That(preservedOwner.IsRetired, Is.True, "Orphaned preserved owner must be retired during RetireSession(destroyPool:true).");

            cache.ResetSession();
            Assert.That(cache.CacheCount, Is.Zero);
            Assert.That(cache.PendingDeferredReleaseCount, Is.Zero);
        }

        [Test]
        public void AddressableResourceCache_SyncLoadAtZeroBudget_DoesNotSelfEvictBeforeCommit()
        {
            var prefab = Track(new GameObject("ZeroBudgetPrefab"));
            var comp = prefab.AddComponent<SampleComponent>();
            var cache = new TestCache(maxSize: 0, _registry, destroyPoolOnUnload: false);
            cache.Loaders["z"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefab, null);

            var loaded = AwaitSync(cache.LoadAsync("z"));
            Assert.That(loaded, Is.SameAs(comp));
            Assert.That(cache.CacheCount, Is.EqualTo(1), "In-flight key reservation must protect freshly committed entry during ManageCacheSize.");
            cache.ResetSession();
        }

        [Test]
        public void AddressableResourceCache_Phase1HookThrow_PreservesAllCacheAndOwnerStateAtomically()
        {
            var prefabA = Track(new GameObject("AtomA"));
            var compA = prefabA.AddComponent<SampleComponent>();
            var prefabB = Track(new GameObject("AtomB"));
            var compB = prefabB.AddComponent<SampleComponent>();
            var cache = new TestCache(maxSize: 4, _registry, destroyPoolOnUnload: false);
            cache.Loaders["a"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabA, null);
            cache.Loaders["b"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);

            AwaitSync(cache.LoadAsync("a"));
            AwaitSync(cache.LoadAsync("b"));
            var ownerA = _registry.FindOwner(prefabA, allowRetired: false);
            Assert.That(ownerA, Is.Not.Null);

            cache.ShouldDestroyPoolHook = obj => obj == compB ? throw new InvalidOperationException("phase1-boom") : true;
            Assert.Throws<InvalidOperationException>(() => cache.ClearAll(destroyPool: false));

            Assert.That(cache.CacheCount, Is.EqualTo(2), "Phase 1 throw must leave cache untouched.");
            Assert.That(ownerA.IsLive, Is.True, "Phase 1 throw on entry 2 must NOT retire entry 1 owner.");
            Assert.That(cache.ReleasedHandles, Is.Empty);
            cache.ShouldDestroyPoolHook = null;
            cache.ResetSession();
        }

        [Test]
        public void ResourceOwnerRegistry_ClearPurgesTables_MultiBucketStalePurgeSafe_AndFindOwnerPreservesCloserRetired()
        {
            // 1) Clear() purges _prefabOwners and _cloneMetadata so stale owners never resurface.
            var staleGo = Track(new GameObject("StaleGo"));
            var freshGo = Track(new GameObject("FreshGo"));
            var hStale = CreateCompletedHandle(staleGo);
            var hFresh = CreateCompletedHandle(freshGo);
            _registry.RegisterAddressableOwner(staleGo, hStale, "stale");
            _registry.RecordPooledCloneSource(freshGo, staleGo);
            _registry.Clear();
            _registry.RegisterAddressableOwner(freshGo, hFresh, "fresh");
            Assert.That(_registry.FindOwner(staleGo, allowRetired: true), Is.Null, "Clear() must drop prior _prefabOwners entries.");

            // 2) Closer retired non-explicit owner is preserved when hitting a retired leased clone boundary.
            var leasedParent = Track(new GameObject("LeasedParent"));
            var retiredChild = Track(new GameObject("RetiredChild"));
            retiredChild.transform.SetParent(leasedParent.transform, false);
            var hParent = CreateCompletedHandle(leasedParent);
            var hChild = CreateCompletedHandle(retiredChild);
            var parentOwner = new ResourceOwnerHandle(hParent, "p", leasedParent);
            UnityAddressables.ResourceManager.Acquire(hParent);
            AddressableCloneLease.AttachShared(leasedParent, hParent, parentOwner, _registry, trackForPoolRetirement: false);
            var childOwner = new ResourceOwnerHandle(hChild, "c", retiredChild);
            _registry.RegisterAddressablePrefab(retiredChild, childOwner, preferAsPrimary: true, markExplicitOwner: false);
            childOwner.Retire();
            parentOwner.Retire();
            Assert.That(_registry.FindOwner(retiredChild, allowRetired: true, out bool exp), Is.SameAs(childOwner),
                "Retired lease boundary must preserve closer firstRetired.");
            Assert.That(exp, Is.True);

            // 3) Multiple stale inferred buckets (different explicit keys) purge safely without live-list mutation.
            var multiOwnerGo = Track(new GameObject("MultiParent"));
            var multiChild = Track(new GameObject("MultiChild"));
            var hMulti = CreateCompletedHandle(multiOwnerGo);
            var hMultiExp = CreateCompletedHandle(multiChild);
            var multiOwner = _registry.RegisterAddressableOwner(multiOwnerGo, hMulti, "mp");
            _registry.RegisterInferredParentDependencies(multiChild, multiOwnerGo);
            var c1 = _pool.Spawn(multiChild, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1, ownerId: multiOwner.OwnerId, explicitKey: "k1");
            var c2 = _pool.Spawn(multiChild, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1, ownerId: multiOwner.OwnerId, explicitKey: "k2");
            _pool.Return(c1, true); _pool.Return(c2, true);
            _registry.RegisterAddressableOwner(multiChild, hMultiExp, "mc.explicit");
            Assert.That(c1 == null && c2 == null, Is.True, "All stale inferred buckets across explicit keys must purge cleanly.");
        }

        [Test]
        public void AddressableResourceCache_ReentrantLoadDuringStart_DeduplicatesSingleOperation()
        {
            var prefab = Track(new GameObject("ReentrantPrefab"));
            var comp = prefab.AddComponent<SampleComponent>();
            var cache = new TestCache(maxSize: 4, _registry, destroyPoolOnUnload: false);
            cache.Loaders["re"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefab, null);

            Task<SampleComponent> innerTask = null;
            cache.BeforeStartLoadHook = k => { if (innerTask == null) innerTask = cache.LoadAsync(k); };
            var outer = AwaitSync(cache.LoadAsync("re"));
            Assert.That(cache.LoadStartCount, Is.EqualTo(1), "Re-entrant LoadAsync during start must NOT invoke a second BeginAssetLoad.");
            Assert.That(outer, Is.SameAs(comp));
            Assert.That(innerTask, Is.Not.Null);
            Assert.That(innerTask.IsCompleted && ReferenceEquals(innerTask.Result, comp), Is.True);
            cache.ResetSession();
        }

        [Test]
        public void AddressableResourceCache_CommitLoadedEntryEvictionThrow_DoesNotPrematurelyReleaseNewHandle()
        {
            // C3: Throw during ManageCacheSize() eviction after _cache[key] is committed must NOT release handleB in finally.
            var prefabA = Track(new GameObject("C3_PrefabA"));
            prefabA.AddComponent<SampleComponent>();
            var prefabB = Track(new GameObject("C3_PrefabB"));
            var compB = prefabB.AddComponent<SampleComponent>();

            AsyncOperationHandle<Object> handleB = default;
            var cache = new TestCache(maxSize: 1, _registry, destroyPoolOnUnload: false);
            cache.Loaders["a"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabA, null);
            cache.Loaders["b"] = () => handleB = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);

            AwaitSync(cache.LoadAsync("a"));
            cache.OnUnloadHook = (k, _) => { if (k == "a") throw new InvalidOperationException("c3-evict-boom"); };

            var ex = Assert.Throws<InvalidOperationException>(() => AwaitSync(cache.LoadAsync("b")));
            Assert.That(ex.Message, Is.EqualTo("c3-evict-boom"));
            Assert.That(cache.CacheCount, Is.EqualTo(1));
            Assert.That(cache.TryGetCachedForDelivery("b", out var cachedB) && ReferenceEquals(cachedB, compB), Is.True);
            Assert.That(handleB.IsValid(), Is.True, "Newly committed handleB must remain valid after eviction throw.");
            Assert.That(cache.ReleasedHandles.Contains(handleB), Is.False, "finally must NOT release already-committed handleB.");

            cache.OnUnloadHook = null;
            cache.ClearAll(destroyPool: true);
            int handleBReleases = 0;
            for (int i = 0; i < cache.ReleasedHandles.Count; i++) if (cache.ReleasedHandles[i].Equals(handleB)) handleBReleases++;
            Assert.That(handleBReleases, Is.EqualTo(1), "ClearAll must release handleB exactly once (no double-release).");
        }

        [Test]
        public void AddressableResourceCache_ResetSession_ReleasesIndependentRefcountsAndIsolatesExceptions()
        {
            // M1: Same handle owned once in _cache and once in _deferredReleases must release BOTH refcounts (while deduplicating _destroyedReleases alias),
            // and a throw on one release must not skip remaining releases.
            var prefabA = Track(new GameObject("M1_PrefabA"));
            var compA = prefabA.AddComponent<SampleComponent>();
            var prefabB = Track(new GameObject("M1_PrefabB"));
            var compB = prefabB.AddComponent<SampleComponent>();

            var hShared = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabA, null);
            UnityAddressables.ResourceManager.Acquire(hShared); // 2 independent owned refcounts: cache + deferred
            var hOther = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);

            var cache = new TestCache(maxSize: 4, _registry, destroyPoolOnUnload: false);
            cache.SeedEntry("shared", compA, hShared);
            cache.SeedEntry("other", compB, hOther);
            cache.ScheduleDeferred("shared", hShared);
            cache.SeedDestroyed("shared", hShared); // alias of deferred release, NOT a 3rd refcount

            int sharedReleaseCount = 0, otherReleaseCount = 0;
            bool threwOnce = false;
            cache.OnReleaseHook = h =>
            {
                if (h.Equals(hShared))
                {
                    sharedReleaseCount++;
                    if (!threwOnce) { threwOnce = true; throw new InvalidOperationException("m1-release-boom"); }
                }
                else if (h.Equals(hOther)) otherReleaseCount++;
            };

            var ex = Assert.Throws<InvalidOperationException>(() => cache.ResetSession());
            Assert.That(ex.Message, Is.EqualTo("m1-release-boom"));
            Assert.That(sharedReleaseCount, Is.EqualTo(2), "Both _cache and _deferredReleases refcounts must be released (destroyed alias deduplicated).");
            Assert.That(otherReleaseCount, Is.EqualTo(1), "Exception on first release must not skip releasing remaining handles.");
            Assert.That(hShared.IsValid(), Is.False, "Both owned refcounts on hShared must be released.");
            Assert.That(hOther.IsValid(), Is.False, "hOther must be released despite earlier exception.");
            Assert.That(cache.CacheCount, Is.Zero);
            Assert.That(cache.PendingDeferredReleaseCount, Is.Zero);
        }

        [Test]
        public void AddressableCloneLease_EnteredEditModeHook_ResetsQuittingAndSharedLookup()
        {
            // M2: Domain-reload-disabled EnteredEditMode transition must clear _applicationQuitting and _sharedLeaseOwners.
            var go = Track(new GameObject("M2_LeasedObj"));
            var h = CreateCompletedHandle(go);
            var owner = new ResourceOwnerHandle(h, "m2.key", go);
            UnityAddressables.ResourceManager.Acquire(h);
            AddressableCloneLease.AttachShared(go, h, owner, registry: null, trackForPoolRetirement: false);
            AddressableCloneLease.SetApplicationQuittingForTests(true);
            Assert.That(AddressableCloneLease.HasAnySharedLeases, Is.True);

            var hook = typeof(AddressableCloneLease).GetMethod("OnPlayModeStateChanged",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.That(hook, Is.Not.Null, "AddressableCloneLease must declare Editor playModeStateChanged handler.");
            hook.Invoke(null, new object[] { UnityEditor.PlayModeStateChange.EnteredEditMode });

            Assert.That(AddressableCloneLease.HasAnySharedLeases, Is.False, "EnteredEditMode must clear stale PlayMode shared lease entries.");
            var go2 = Track(new GameObject("M2_LeasedObj2"));
            var h2 = CreateCompletedHandle(go2);
            AddressableCloneLease.ReleaseHandleOverrideForTests = _ => { };
            var lease2 = AddressableCloneLease.AttachShared(go2, h2, new ResourceOwnerHandle(h2, "m2.key2", go2), registry: null, trackForPoolRetirement: false);
            lease2.Init(default);
            Assert.That(AddressableCloneLease.PendingReleaseCount, Is.EqualTo(1),
                "After EnteredEditMode reset, _applicationQuitting must be false so ScheduleRelease enqueues normally.");
        }
    }
}
