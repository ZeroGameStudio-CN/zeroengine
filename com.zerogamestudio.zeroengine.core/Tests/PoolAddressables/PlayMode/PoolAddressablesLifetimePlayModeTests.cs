using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.TestTools;
using ZeroEngine.Pool;
using ZeroEngine.Pool.Addressables;
using Object = UnityEngine.Object;
using UnityAddressables = UnityEngine.AddressableAssets.Addressables;

namespace ZeroEngine.Pool.Addressables.Tests
{
    public sealed class PoolAddressablesLifetimePlayModeTests
    {
        private sealed class ProbeBehaviour : MonoBehaviour { }

        private sealed class ManualPendingOp : AsyncOperationBase<Object>
        {
            protected override void Execute() { }
            public void FinishSuccess(Object result) => Complete(result, true, (string)null);
        }

        private sealed class PlayModeTestCache : AddressableResourceCache<ProbeBehaviour>
        {
            public readonly Dictionary<string, Func<AsyncOperationHandle<Object>>> Loaders = new();
            public int ReleaseCount;
            public string NextKey;
            public bool Quitting;

            public PlayModeTestCache(int maxSize, bool destroyPoolOnUnload = true)
                : base(maxSize, destroyPoolOnUnload, registerSession: false) { }

            protected override bool IsQuitting => Quitting;
            public int DestroyedReleaseCount => DestroyedReleaseCountForTests;
            protected override object ResolveAddressableKey(string key) { NextKey = key; return key; }

            protected override bool TryExtract(Object raw, out ProbeBehaviour typed)
            {
                typed = raw is GameObject go ? go.GetComponent<ProbeBehaviour>() : raw as ProbeBehaviour;
                return typed != null;
            }

            protected override AsyncOperationHandle<TResult> BeginAssetLoad<TResult>(Func<AsyncOperationHandle<TResult>> startLoad)
            {
                if (typeof(TResult) == typeof(Object) && NextKey != null && Loaders.TryGetValue(NextKey, out var factory))
                    return ((AsyncOperationHandle)factory()).Convert<TResult>();
                throw new InvalidOperationException($"Unexpected Addressables load in PlayMode mock for key '{NextKey}'.");
            }

            protected override void ReleaseAddressableHandle(AsyncOperationHandle handle)
            {
                ReleaseCount++;
                base.ReleaseAddressableHandle(handle);
            }
        }

        private readonly List<Object> _toDestroy = new();
        private readonly List<AsyncOperationHandle> _handles = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Assert.That(Application.isPlaying, Is.True);
            AddressableCloneLease.ResetSessionState(clearSharedLeaseLookup: true);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            AddressableCloneLease.ResetSessionState(clearSharedLeaseLookup: true);
            for (int i = _toDestroy.Count - 1; i >= 0; i--)
                if (_toDestroy[i]) Object.DestroyImmediate(_toDestroy[i]);
            _toDestroy.Clear();
            for (int i = _handles.Count - 1; i >= 0; i--)
                if (_handles[i].IsValid()) UnityAddressables.Release(_handles[i]);
            _handles.Clear();
            yield return null;
        }

        [UnityTest]
        public IEnumerator CloneLease_OnDisableReleasesContextOnly_AndInactiveDestroyReleasesSharedNextFrame()
        {
            var go = new GameObject("PlayModeLeased");
            _toDestroy.Add(go);

            var shared = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(go, null);
            var contextual = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(go, null);
            _handles.Add(shared);
            _handles.Add(contextual);

            var released = new List<AsyncOperationHandle>();
            AddressableCloneLease.ReleaseHandleOverrideForTests = h => released.Add(h);

            var owner = new ResourceOwnerHandle(shared, "play.key", go);
            AddressableCloneLease.AttachShared(go, shared, owner, registry: null, trackForPoolRetirement: false);
            AddressableCloneLease.SetContextual(go, contextual);

            go.SetActive(false);
            yield return null;
            yield return null;

            Assert.That(released, Has.Count.EqualTo(1));
            Assert.That(released[0].Equals(contextual), Is.True, "OnDisable must release contextual handle.");
            Assert.That(AddressableCloneLease.TryGetSharedOwner(go, out var stillOwned) && ReferenceEquals(stillOwned, owner), Is.True,
                "OnDisable must preserve shared handle and owner lookup.");

            Object.Destroy(go);
            yield return null;
            yield return null;
            yield return null;

            Assert.That(released, Has.Count.EqualTo(2));
            Assert.That(released[1].Equals(shared), Is.True, "Destruction must release shared handle on next Update frame.");
        }

        [UnityTest]
        public IEnumerator CloneLease_NeverActivatedPrewarmedCloneDestroy_ReleasesSharedHandle()
        {
            var template = new GameObject("PrewarmTemplate");
            template.SetActive(false);
            _toDestroy.Add(template);

            var clone = Object.Instantiate(template);
            clone.name = "NeverActivatedClone";
            _toDestroy.Add(clone);
            Assert.That(clone.activeSelf, Is.False);

            var shared = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(template, null);
            _handles.Add(shared);

            var released = new List<AsyncOperationHandle>();
            AddressableCloneLease.ReleaseHandleOverrideForTests = h => released.Add(h);

            var owner = new ResourceOwnerHandle(shared, "prewarm.key", template);
            var lease = AddressableCloneLease.AttachShared(clone, shared, owner, registry: null, trackForPoolRetirement: false);
            Assert.That(lease.WasAwoken, Is.False, "Lease Awake must not have run on a never-activated clone.");
            Assert.That(AddressableCloneLease.TryGetSharedOwner(clone, out _), Is.True);

            Object.Destroy(clone);
            for (int f = 0; f < 4 && released.Count == 0; f++) yield return null;

            Assert.That(released, Has.Count.EqualTo(1), "Never-activated prewarmed clone destruction must release its shared handle.");
            Assert.That(released[0].Equals(shared), Is.True);
            Assert.That(AddressableCloneLease.HasAnySharedLeases, Is.False, "Shared lease lookup must be cleaned up after destroy.");
        }

        [UnityTest]
        public IEnumerator ResourceCache_DestroyedEntryReload_TerminatesDeterministicallyAfterUpdateFlush()
        {
            var prefab1 = new GameObject("DestroyedPrefab1");
            var comp1 = prefab1.AddComponent<ProbeBehaviour>();
            var prefab2 = new GameObject("FreshPrefab2");
            var comp2 = prefab2.AddComponent<ProbeBehaviour>();
            _toDestroy.Add(prefab1);
            _toDestroy.Add(prefab2);

            int loadCalls = 0;
            var cache = new PlayModeTestCache(maxSize: 4, destroyPoolOnUnload: true);
            cache.Loaders["hero"] = () =>
            {
                loadCalls++;
                return UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(loadCalls == 1 ? prefab1 : prefab2, null);
            };

            Task<ProbeBehaviour> firstTask = cache.LoadAsync("hero");
            while (!firstTask.IsCompleted) yield return null;
            Assert.That(firstTask.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(firstTask.Result, Is.SameAs(comp1));

            Object.DestroyImmediate(prefab1);
            Assert.That(comp1 == null, Is.True);

            Task<ProbeBehaviour> reloadTask = cache.LoadAsync("hero");
            int safetyFrames = 0;
            while (!reloadTask.IsCompleted && safetyFrames < 10)
            {
                safetyFrames++;
                yield return null;
            }

            Assert.That(reloadTask.Status, Is.EqualTo(TaskStatus.RanToCompletion), "ReloadDestroyedAsync must terminate deterministically.");
            Assert.That(safetyFrames, Is.LessThanOrEqualTo(3), "Should finish within 1-2 frames after Update flush.");
            Assert.That(reloadTask.Result, Is.SameAs(comp2));
            Assert.That(cache.ReleaseCount, Is.EqualTo(1));

            cache.ResetSession();
        }

        [UnityTest]
        public IEnumerator ResourceCache_DeliveryPinExpiresAtPostLateUpdate_AndTriggersBudgetTrim()
        {
            var prefabA = new GameObject("PinPrefabA");
            prefabA.AddComponent<ProbeBehaviour>();
            var prefabB = new GameObject("PinPrefabB");
            prefabB.AddComponent<ProbeBehaviour>();
            _toDestroy.Add(prefabA);
            _toDestroy.Add(prefabB);

            var cache = new PlayModeTestCache(maxSize: 2, destroyPoolOnUnload: true);
            cache.Loaders["a"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabA, null);
            cache.Loaders["b"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);

            var tA = cache.LoadAsync("a");
            var tB = cache.LoadAsync("b");
            while (!tA.IsCompleted || !tB.IsCompleted) yield return null;

            cache.SetMaxCacheSize(1);
            Assert.That(cache.CacheCount, Is.EqualTo(2), "Same-frame delivery pin must protect freshly delivered entries.");

            yield return null;
            yield return null;

            Assert.That(cache.CacheCount, Is.EqualTo(1), "PostLateUpdate must drop delivery pin and trim cache back to maxSize.");
            Assert.That(cache.TryTouchLoaded("b"), Is.True, "More recently used entry 'b' must survive.");
            Assert.That(cache.ReleaseCount, Is.EqualTo(1), "Evicted entry 'a' handle must be deferred-released on Update.");

            cache.ResetSession();
        }

        [UnityTest]
        public IEnumerator ResourceCache_InFlightDeduplication_InvalidateSession_AndWaitForPendingLoads()
        {
            var prefab = new GameObject("AsyncDedupPrefab");
            var comp = prefab.AddComponent<ProbeBehaviour>();
            _toDestroy.Add(prefab);

            var op1 = new ManualPendingOp();
            var op2 = new ManualPendingOp();
            int starts = 0;
            var cache = new PlayModeTestCache(maxSize: 4, destroyPoolOnUnload: true);
            cache.Loaders["async.hero"] = () =>
            {
                starts++;
                return UnityAddressables.ResourceManager.StartOperation(starts == 1 ? op1 : op2, default);
            };

            // 1) Two concurrent loads share a single underlying operation.
            var t1 = cache.LoadAsync("async.hero");
            var t2 = cache.LoadAsync("async.hero");
            Assert.That(starts, Is.EqualTo(1), "Concurrent loads must deduplicate.");
            Assert.That(cache.HasPendingLoads, Is.True);
            Assert.That(cache.PendingLoadKeys, Does.Contain("async.hero"));

            // 2) InvalidateSession while op1 is in-flight, then start a new load (op2) and wait pending.
            cache.InvalidateSession();
            var tFresh = cache.LoadAsync("async.hero");
            Assert.That(starts, Is.EqualTo(2), "Post-invalidation load must start a new operation.");

            var waitTask = cache.WaitForPendingLoadsAsync();
            Assert.That(waitTask.IsCompleted, Is.False);

            op1.FinishSuccess(prefab);
            op2.FinishSuccess(prefab);
            for (int f = 0; f < 5 && (!t1.IsCompleted || !t2.IsCompleted || !tFresh.IsCompleted || !waitTask.IsCompleted); f++)
                yield return null;

            Assert.That(t1.Result, Is.Null, "Stale session caller 1 must receive null.");
            Assert.That(t2.Result, Is.Null, "Stale session caller 2 must receive null.");
            Assert.That(tFresh.Result, Is.SameAs(comp), "Current session load must succeed.");
            Assert.That(waitTask.IsCompleted, Is.True);
            Assert.That(cache.HasPendingLoads, Is.False);
            Assert.That(cache.ReleaseCount, Is.EqualTo(1), "Stale unretained op1 handle must be released.");

            cache.ResetSession();
        }

        [UnityTest]
        public IEnumerator RetireOwner_PlayMode_DestroysIdleClonesOnce_WithoutDoubleDestroyOrDoubleCount()
        {
            var root = new GameObject("PlayRetireRoot");
            var container = new GameObject("PlayRetireContainer");
            container.transform.SetParent(root.transform, false);
            var prefab = new GameObject("PlayRetirePrefab");
            _toDestroy.Add(root); _toDestroy.Add(prefab);

            var pool = new ManagedObjectPool(root.transform);
            pool.BindCategoryContainer(1, container.transform);
            pool.SetCategoryEvictable(1, true);
            int destroyHookCalls = 0;
            pool.OnBeforeDestroyInstance = (_, _) => destroyHookCalls++;

            var registry = new ResourceOwnerRegistry(pool);
            var hOwner = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefab, null);
            _handles.Add(hOwner);
            var owner = registry.RegisterAddressableOwner(prefab, hOwner, "play.retire");

            var c1 = pool.Spawn(prefab, Vector3.zero, Quaternion.identity, container.transform, category: 1, ownerId: owner.OwnerId);
            var c2 = pool.Spawn(prefab, Vector3.zero, Quaternion.identity, container.transform, category: 1, ownerId: owner.OwnerId);
            UnityAddressables.ResourceManager.Acquire(hOwner);
            AddressableCloneLease.AttachShared(c1, hOwner, owner, registry, pool, trackForPoolRetirement: true);
            UnityAddressables.ResourceManager.Acquire(hOwner);
            AddressableCloneLease.AttachShared(c2, hOwner, owner, registry, pool, trackForPoolRetirement: true);
            pool.Return(c1, setParentToPool: true);
            pool.Return(c2, setParentToPool: true);

            // Also track one unpooled inactive residual clone under root.
            var unpooled = new GameObject("ResidualClone");
            unpooled.transform.SetParent(root.transform, false);
            unpooled.SetActive(false);
            _toDestroy.Add(unpooled);
            registry.TrackOwnedClone(owner, unpooled);

            int destroyed = registry.RetireOwner(owner, destroyIdleClones: true, ownerRoot: root.transform);
            Assert.That(destroyed, Is.EqualTo(3), "PlayMode RetireOwner must count 2 pooled + 1 residual exactly once (never 2*N).");
            Assert.That(destroyHookCalls, Is.EqualTo(3), "OnBeforeDestroyInstance must fire exactly once per destroyed clone.");

            yield return null;
            Assert.That(c1 == null && c2 == null && unpooled == null, Is.True);
            pool.Dispose();
            registry.Clear();
        }

        [UnityTest]
        public IEnumerator CloneLease_TickUpdate_HandlesResetSessionStateReentrancySafely()
        {
            var template = new GameObject("ReentrantTemplate");
            template.SetActive(false);
            _toDestroy.Add(template);

            var c1 = Object.Instantiate(template);
            var c2 = Object.Instantiate(template);
            _toDestroy.Add(c1); _toDestroy.Add(c2);

            var h1 = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(template, null);
            var h2 = UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(template, null);
            _handles.Add(h1); _handles.Add(h2);

            AddressableCloneLease.DiagnosticKeyResolver = _ => "reentrant";
            AddressableCloneLease.RecordHandleCallback = (stage, _, _, _, _) =>
            {
                if (stage == "lease.shared.release-scheduled") AddressableCloneLease.ResetSessionState(clearSharedLeaseLookup: true);
            };
            try
            {
                AddressableCloneLease.AttachShared(c1, h1, new ResourceOwnerHandle(h1, "r1", template), trackForPoolRetirement: false);
                AddressableCloneLease.AttachShared(c2, h2, new ResourceOwnerHandle(h2, "r2", template), trackForPoolRetirement: false);
                Object.Destroy(c1);
                Object.Destroy(c2);
                yield return null;
                yield return null;
            }
            finally
            {
                AddressableCloneLease.RecordHandleCallback = null;
                AddressableCloneLease.DiagnosticKeyResolver = null;
            }
        }

        [UnityTest]
        public IEnumerator ResourceCache_QuitDuringDestroyedReload_AndIsQuittingWithoutCanStartNewLoad_NeverHang()
        {
            // I3-a: Quitting while ReloadDestroyedAsync awaits WaitForPostLateUpdateAsync completes both LoadAsync and WaitForPendingLoadsAsync immediately.
            var prefab1 = new GameObject("I3_Destroyed1");
            prefab1.AddComponent<ProbeBehaviour>();
            _toDestroy.Add(prefab1);

            var cache = new PlayModeTestCache(maxSize: 4, destroyPoolOnUnload: true);
            cache.Loaders["hero"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefab1, null);
            var initial = cache.LoadAsync("hero");
            while (!initial.IsCompleted) yield return null;

            Object.DestroyImmediate(prefab1);
            try
            {
                var reloadTask = cache.LoadAsync("hero");
                var waitTask = cache.WaitForPendingLoadsAsync();
                Assert.That(reloadTask.IsCompleted, Is.False);

                AddressableCacheSessionRegistry.SimulatePlayerLoopQuittingForTests(true);
                yield return null;

                Assert.That(reloadTask.IsCompleted, Is.True, "Quit must immediately complete WaitForPostLateUpdateAsync waiters.");
                Assert.That(reloadTask.Result, Is.Null);
                Assert.That(waitTask.IsCompleted, Is.True, "WaitForPendingLoadsAsync must not hang on quit.");
            }
            finally
            {
                AddressableCacheSessionRegistry.SimulatePlayerLoopQuittingForTests(false);
                cache.ResetSession();
            }

            // I3-b: Subclass with IsQuitting==true (without overriding CanStartNewLoad=>false) terminates reload and clears _destroyedReleases on Update tick.
            var prefab2 = new GameObject("I3_Destroyed2");
            prefab2.AddComponent<ProbeBehaviour>();
            _toDestroy.Add(prefab2);

            var cache2 = new PlayModeTestCache(maxSize: 4, destroyPoolOnUnload: true);
            cache2.Loaders["hero2"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefab2, null);
            var initial2 = cache2.LoadAsync("hero2");
            while (!initial2.IsCompleted) yield return null;

            Object.DestroyImmediate(prefab2);
            var reload2 = cache2.LoadAsync("hero2");
            cache2.Quitting = true;

            int safety = 0;
            while (!reload2.IsCompleted && safety < 5) { safety++; yield return null; }
            Assert.That(reload2.IsCompleted, Is.True, "IsCurrentLoad must stop reload loop when IsQuitting is true.");
            Assert.That(reload2.Result, Is.Null);
            Assert.That(cache2.DestroyedReleaseCount, Is.Zero, "TickDeferredReleases must clear _destroyedReleases on quit.");

            // New LoadAsync while IsQuitting is true returns null immediately without starting a load.
            var blocked = cache2.LoadAsync("hero2");
            Assert.That(blocked.IsCompleted && blocked.Result == null, Is.True);
            cache2.ResetSession();
        }

        [UnityTest]
        public IEnumerator PoolManager_AddressableHandleCleanup_ReleasesFailedAndToleratesClearAllPoolsRace()
        {
            // I8-2: Verify PoolManager cleans up failed handles without stranding and tolerates ClearAllPools mid-flight.
            var mgrGo = new GameObject("I8_PoolManager");
            var mgr = mgrGo.AddComponent<PoolManager>();
            yield return null;
            try
            {
                const System.Reflection.BindingFlags PrivInst = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var handlesField = typeof(PoolManager).GetField("_addressableHandles", PrivInst);
                var releaseFailed = typeof(PoolManager).GetMethod("ReleaseFailedAddressableHandle", PrivInst);
                var tryCache = typeof(PoolManager).GetMethod("TryCacheLoadedAddressableHandle", PrivInst);
                if (handlesField == null || releaseFailed == null || tryCache == null) yield break;

                var handles = (Dictionary<string, AsyncOperationHandle<GameObject>>)handlesField.GetValue(mgr);
                var failedHandle = UnityAddressables.ResourceManager.CreateCompletedOperation<GameObject>(null, "simulated-load-failure");
                handles["bad.key"] = failedHandle;

                var cacheArgs = new object[] { "bad.key", failedHandle, null };
                Assert.That((bool)tryCache.Invoke(mgr, cacheArgs), Is.False, "Failed handle must never be cached.");
                releaseFailed.Invoke(mgr, new object[] { "bad.key", failedHandle });
                Assert.That(handles.ContainsKey("bad.key"), Is.False, "Failed handle must be evicted from _addressableHandles.");
                Assert.That(failedHandle.IsValid(), Is.False, "Failed handle must be released once.");

                // ClearAllPools race: release handle first, then verify TryCache + ReleaseFailed are safe no-ops on invalid handle.
                var prefab = new GameObject("I8_RacePrefab");
                _toDestroy.Add(prefab);
                var racedHandle = UnityAddressables.ResourceManager.CreateCompletedOperation(prefab, null);
                handles["race.key"] = racedHandle;
                mgr.ClearAllPools();
                Assert.That(racedHandle.IsValid(), Is.False);
                Assert.That((bool)tryCache.Invoke(mgr, new object[] { "race.key", racedHandle, null }), Is.False);
                Assert.DoesNotThrow(() => releaseFailed.Invoke(mgr, new object[] { "race.key", racedHandle }));
            }
            finally
            {
                Object.DestroyImmediate(mgrGo);
            }
        }

        [UnityTest]
        public IEnumerator PlayerLoop_QuitDuringPostLateUpdate_StillResolvesRemainingWaiters()
        {
            // R2-I1: Two ReloadDestroyedAsync waiters due on the same PostLateUpdate frame;
            // waiter 0's synchronous continuation triggers quit -> waiter 1 must STILL resolve with false (never orphaned/hung).
            var prefabA = new GameObject("R2I1_PrefabA");
            prefabA.AddComponent<ProbeBehaviour>();
            var prefabA2 = new GameObject("R2I1_PrefabA2");
            prefabA2.AddComponent<ProbeBehaviour>();
            var prefabB = new GameObject("R2I1_PrefabB");
            prefabB.AddComponent<ProbeBehaviour>();
            _toDestroy.Add(prefabA); _toDestroy.Add(prefabA2); _toDestroy.Add(prefabB);

            var cacheA = new PlayModeTestCache(maxSize: 4, destroyPoolOnUnload: true);
            var cacheB = new PlayModeTestCache(maxSize: 4, destroyPoolOnUnload: true);
            int loadA = 0;
            cacheA.Loaders["a"] = () =>
            {
                loadA++;
                if (loadA == 2) AddressableCacheSessionRegistry.SimulatePlayerLoopQuittingForTests(true);
                return UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(loadA == 1 ? prefabA : prefabA2, null);
            };
            cacheB.Loaders["b"] = () => UnityAddressables.ResourceManager.CreateCompletedOperation<Object>(prefabB, null);

            var initA = cacheA.LoadAsync("a");
            var initB = cacheB.LoadAsync("b");
            while (!initA.IsCompleted || !initB.IsCompleted) yield return null;

            Object.DestroyImmediate(prefabA);
            Object.DestroyImmediate(prefabB);
            try
            {
                var reloadA = cacheA.LoadAsync("a");
                var reloadB = cacheB.LoadAsync("b");
                var waitB = cacheB.WaitForPendingLoadsAsync();

                int safety = 0;
                while ((!reloadA.IsCompleted || !reloadB.IsCompleted || !waitB.IsCompleted) && safety < 6)
                { safety++; yield return null; }

                Assert.That(loadA, Is.EqualTo(2), "Waiter 0 continuation must have executed during PostLateUpdate.");
                Assert.That(reloadB.IsCompleted, Is.True, "Waiter 1 must NOT be orphaned when waiter 0 triggers quit during OnPostLateUpdate.");
                Assert.That(reloadB.Result, Is.Null, "Waiter 1 must resolve with false/null after quit.");
                Assert.That(waitB.IsCompleted, Is.True, "WaitForPendingLoadsAsync on cacheB must not hang.");
            }
            finally
            {
                AddressableCacheSessionRegistry.SimulatePlayerLoopQuittingForTests(false);
                cacheA.ResetSession();
                cacheB.ResetSession();
            }
        }
    }
}
