using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Pool;
using ZeroEngine.Pool.Core;
using ZeroEngine.Testing.Allocations;
using Object = UnityEngine.Object;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class ManagedObjectPoolEditModeTests
    {
        private sealed class ProbeComponent : MonoBehaviour
        {
            public int Value;
        }

        private sealed class RecordingLifecycle : IPoolLifecycle
        {
            public readonly List<string> Events = new List<string>();
            public void PrepareSpawn(GameObject instance) => Events.Add("PrepareSpawn:" + instance.activeSelf);
            public void PrepareReturn(GameObject instance) => Events.Add("PrepareReturn:" + instance.activeSelf);
        }

        private GameObject _rootGo;
        private GameObject _catEvictableGo;
        private GameObject _catKeepGo;
        private GameObject _foreignGo;
        private GameObject _prefabA;
        private GameObject _prefabB;
        private ManagedObjectPool _pool;
        private float _now;

        [SetUp]
        public void SetUp()
        {
            _now = 1f;
            _rootGo = new GameObject("PoolRoot");
            _catEvictableGo = new GameObject("EvictablePool");
            _catEvictableGo.transform.SetParent(_rootGo.transform, false);
            _catKeepGo = new GameObject("KeepPool");
            _catKeepGo.transform.SetParent(_rootGo.transform, false);
            _foreignGo = new GameObject("ForeignRoot");

            _prefabA = new GameObject("PrefabA");
            _prefabA.AddComponent<ProbeComponent>();
            _prefabB = new GameObject("PrefabB");

            _pool = new ManagedObjectPool(_rootGo.transform) { TimeProvider = () => _now };
            _pool.BindCategoryContainer(1, _catEvictableGo.transform);
            _pool.BindCategoryContainer(2, _catKeepGo.transform);
            _pool.SetCategoryEvictable(1, true);
            _pool.SetCategoryEvictable(2, false);
        }

        [TearDown]
        public void TearDown()
        {
            _pool?.Dispose();
            if (_prefabA) Object.DestroyImmediate(_prefabA);
            if (_prefabB) Object.DestroyImmediate(_prefabB);
            if (_foreignGo) Object.DestroyImmediate(_foreignGo);
            if (_rootGo) Object.DestroyImmediate(_rootGo);
        }

        [Test]
        public void NormalizeSourcePrefab_SharesCanonicalBucketBetweenGameObjectAndComponent()
        {
            var probePrefab = _prefabA.GetComponent<ProbeComponent>();
            Assert.That(ManagedObjectPool.NormalizeSourcePrefab(probePrefab), Is.SameAs(_prefabA));
            Assert.That(ManagedObjectPool.NormalizeSourcePrefab(_prefabA), Is.SameAs(_prefabA));

            var spawnedComp = _pool.Spawn(probePrefab, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            Assert.That(spawnedComp, Is.Not.Null);
            Assert.That(_pool.Return(spawnedComp.gameObject, setParentToPool: true), Is.True);

            var reusedGo = _pool.Spawn(_prefabA, Vector3.one, Quaternion.identity, _catEvictableGo.transform, category: 1);
            Assert.That(reusedGo, Is.SameAs(spawnedComp.gameObject));
            Assert.That(_pool.Buckets.LiveBucketCount, Is.EqualTo(1));
        }

        [Test]
        public void SpawnAndReturn_ExactHookOrder_AndDeactivateSkipsReturnCleanup()
        {
            var log = new List<string>();
            var lifecycle = new RecordingLifecycle();
            _pool.RegisterLifecycle(lifecycle);

            _pool.OnColdCreate = (go, src) =>
            {
                log.Add("ColdCreate:parent=" + go.transform.parent.name + ":activeInHierarchy=" + go.activeInHierarchy);
            };
            _pool.OnRentBeforeInitialize = (go, src) => log.Add("RentBeforeInit:active=" + go.activeSelf);
            _pool.OnBeforeReturnCleanup = (go, tweenFree) => log.Add("BeforeReturnCleanup:active=" + go.activeSelf + ":tweenFree=" + tweenFree);

            // Cold spawn
            var instance = _pool.Spawn<GameObject, List<string>>(
                _prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform,
                category: 1, ownerId: 0, explicitKey: null, activateOnSpawn: true,
                state: log, initialize: static (go, l) => l.Add("Init:active=" + go.activeSelf), knownTweenFree: true);

            Assert.That(instance.activeSelf, Is.True);
            Assert.That(log, Is.EqualTo(new[]
            {
                "ColdCreate:parent=InactiveSpawnStaging:activeInHierarchy=False",
                "Init:active=False"
            }));
            Assert.That(lifecycle.Events, Is.EqualTo(new[] { "PrepareSpawn:False" }));

            // Deactivate must NOT call OnBeforeReturnCleanup and must NOT change ownership.
            log.Clear();
            lifecycle.Events.Clear();
            _pool.Deactivate(instance);
            Assert.That(instance.activeSelf, Is.False);
            Assert.That(_pool.IsActive(instance), Is.True);
            Assert.That(log, Is.Empty, "Deactivate must not invoke OnBeforeReturnCleanup.");
            Assert.That(lifecycle.Events, Is.EqualTo(new[] { "PrepareReturn:False" }));

            // Full Return invokes OnBeforeReturnCleanup and PrepareReturn.
            lifecycle.Events.Clear();
            Assert.That(_pool.Return(instance, setParentToPool: true, allowInactive: true), Is.True);
            Assert.That(_pool.IsActive(instance), Is.False);
            Assert.That(log, Is.EqualTo(new[] { "BeforeReturnCleanup:active=False:tweenFree=True" }));
            Assert.That(lifecycle.Events, Is.EqualTo(new[] { "PrepareReturn:False" }));

            // Warm reuse: OnRentBeforeInitialize runs strictly before initialize, then PrepareSpawn, then activateOnSpawn=false.
            log.Clear();
            lifecycle.Events.Clear();
            var reused = _pool.Spawn<GameObject, List<string>>(
                _prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform,
                category: 1, ownerId: 0, explicitKey: null, activateOnSpawn: false,
                state: log, initialize: static (go, l) => l.Add("Init:active=" + go.activeSelf));

            Assert.That(reused, Is.SameAs(instance));
            Assert.That(reused.activeSelf, Is.False);
            Assert.That(log, Is.EqualTo(new[]
            {
                "RentBeforeInit:active=False",
                "Init:active=False"
            }));
            Assert.That(lifecycle.Events, Is.EqualTo(new[] { "PrepareSpawn:False" }));
        }

        [Test]
        public void ReturnOrDeactivate_UntrackedObject_GuardsReentrancy()
        {
            var sceneObj = new GameObject("SceneUntracked");
            try
            {
                int cleanupCalls = 0;
                _pool.OnBeforeReturnCleanup = (go, _) =>
                {
                    cleanupCalls++;
                    // Re-entrant ReturnOrDeactivate on the same untracked object must be a no-op.
                    _pool.ReturnOrDeactivate(go, allowInactive: true);
                };

                Assert.That(_pool.ReturnOrDeactivate(sceneObj), Is.False);
                Assert.That(sceneObj.activeSelf, Is.False);
                Assert.That(cleanupCalls, Is.EqualTo(1));
            }
            finally
            {
                if (sceneObj) Object.DestroyImmediate(sceneObj);
            }
        }

        [Test]
        public void PreAndPostDestroyValidation_BlocksDestructionIfHookReactivatesOrReparents()
        {
            var a = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var b = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var foreign = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.Return(a, setParentToPool: true);
            _pool.Return(b, setParentToPool: true);
            _pool.Return(foreign, setParentToPool: true);

            // Move foreign outside pool container so pre-hook validation rejects it.
            foreign.transform.SetParent(_foreignGo.transform, false);

            int destroyHookCount = 0;
            _pool.OnBeforeDestroyInstance = (go, _) =>
            {
                destroyHookCount++;
                // Simulate DOTween OnKill callback re-activating `a` and reparenting `b` out of pool.
                if (go == a) go.SetActive(true);
                else if (go == b) go.transform.SetParent(_foreignGo.transform, false);
            };

            _now = 100f;
            var policy = new PoolEvictionPolicy
            {
                MaxTotalIdle = 0,
                MinAgeBeforeEviction = 0f,
                MaxAgeBeforeEviction = 10f,
                BatchSize = 8,
                NoCandidateRetrySeconds = 1f,
            };

            int destroyed = _pool.TryEvictOldest(policy, ownerRoot: _rootGo.transform);
            Assert.That(destroyed, Is.Zero);
            Assert.That(destroyHookCount, Is.EqualTo(2), "Hook runs on owned `a` and `b`, never on foreign `foreign`.");
            Assert.That(a != null && a.activeSelf, Is.True, "Re-activated object must NOT be destroyed.");
            Assert.That(b != null && b.transform.parent == _foreignGo.transform, Is.True, "Reparented object must NOT be destroyed.");
            Assert.That(foreign != null, Is.True, "Foreign object must NOT be destroyed.");

            // Clean up rescued test objects.
            Object.DestroyImmediate(a);
            Object.DestroyImmediate(b);
            Object.DestroyImmediate(foreign);
        }

        [Test]
        public void TrimForMemoryPressure_TrimsProtectedIdleCopiesAndDetachesUnprotectedBuckets()
        {
            var a1 = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var a2 = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var b1 = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var keep1 = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catKeepGo.transform, category: 2, explicitKey: "keep");

            // Keep a1 active (protects bucket A), return a2 (idle copy of protected bucket), return b1 (unprotected), return keep1 (non-evictable).
            _pool.Return(a2, setParentToPool: true);
            _pool.Return(b1, setParentToPool: true);
            _pool.Return(keep1, setParentToPool: true);

            int destroyed = _pool.TrimForMemoryPressure(_rootGo.transform, cat => cat == 1);
            Assert.That(destroyed, Is.EqualTo(2));
            Assert.That(a1 != null && _pool.IsActive(a1), Is.True);
            Assert.That(a2 == null, Is.True, "Idle copy of active-protected bucket trimmed.");
            Assert.That(b1 == null, Is.True, "Unprotected bucket destroyed.");
            Assert.That(keep1 != null, Is.True, "Non-evictable category preserved.");
            Assert.That(_pool.GetIdleCountByName("PrefabA"), Is.Zero);
            Assert.That(_pool.Buckets.GetBucketsByName("PrefabA"), Has.Count.EqualTo(1), "Protected bucket key retained.");
            Assert.That(_pool.Buckets.GetBucketsByName("PrefabB"), Is.Empty, "Unprotected bucket key detached.");

            // Active a1 can still return after pressure passes.
            Assert.That(_pool.Return(a1, setParentToPool: true), Is.True);
            Assert.That(_pool.GetIdleCountByName("PrefabA"), Is.EqualTo(1));
        }

        [Test]
        public void RetireBucketsMatching_RetiresEligibleBucketsAndHonorsKeepPredicate()
        {
            var a1 = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var b1 = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.Return(a1, setParentToPool: true);
            _pool.Return(b1, setParentToPool: true);

            int retired = _pool.RetireBucketsMatching(
                _rootGo.transform,
                category: 1,
                shouldRetireBucketKey: key => key == "PrefabA" || key == "PrefabB",
                shouldKeepIdleInstance: go => go == b1);

            Assert.That(retired, Is.EqualTo(1));
            Assert.That(a1 == null, Is.True);
            Assert.That(b1 != null, Is.True, "shouldKeepIdleInstance must prevent retirement.");
            Assert.That(_pool.Buckets.GetBucketsByName("PrefabA"), Is.Empty);
            Assert.That(_pool.Buckets.GetBucketsByName("PrefabB"), Has.Count.EqualTo(1));
        }

        [Test]
        public void RetireOwner_DetachesOwnedBuckets_AndInvalidatedActiveReturnDestroysClone()
        {
            var o1Idle = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1, ownerId: 10);
            var o1Active = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1, ownerId: 10);
            var o2Idle = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1, ownerId: 20);
            _pool.Return(o1Idle, setParentToPool: true);
            _pool.Return(o2Idle, setParentToPool: true);

            int destroyed = _pool.RetireOwner(ownerId: 10, destroyIdleClones: true, ownerRoot: _rootGo.transform);
            Assert.That(destroyed, Is.EqualTo(1));
            Assert.That(o1Idle == null, Is.True);
            Assert.That(o2Idle != null, Is.True);
            Assert.That(_pool.Buckets.GetOwnerBuckets(10), Is.Empty);

            // Returning the still-active clone of the retired owner destroys it instead of re-pooling.
            int beforeDestroyCalls = 0;
            _pool.OnBeforeDestroyInstance = (_, __) => beforeDestroyCalls++;
            Assert.That(_pool.Return(o1Active, setParentToPool: true), Is.False);
            Assert.That(o1Active == null, Is.True);
            Assert.That(beforeDestroyCalls, Is.EqualTo(1));
        }

        [Test]
        public void MigrateSlotBucket_AndPruneDestroyedSlots_AndDiagnosticsSnapshot()
        {
            var go = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1, ownerId: 0);
            int prefabKey = _pool.TryGetPrefabKey(_prefabA);
            int targetBucket = _pool.Buckets.GetOrCreate(prefabKey, 0, ownerId: 77, category: 1, "PrefabA", _now, out _);

            Assert.That(_pool.MigrateSlotBucket(go, targetBucket, newOwnerId: 77), Is.True);
            Assert.That(_pool.Buckets.GetActiveCount(targetBucket), Is.EqualTo(1));

            Object.DestroyImmediate(go);
            Assert.That(_pool.PruneDestroyedSlots(), Is.EqualTo(1));
            Assert.That(_pool.Buckets.GetActiveCount(targetBucket), Is.Zero);
            Assert.That(_pool.Slots.Count, Is.Zero);
            Assert.That(_pool.Buckets.Lru.PartitionOf(targetBucket), Is.EqualTo(LruPartition.EvictableIdleEmpty));

            var snap = _pool.CaptureDiagnosticsSnapshot();
            Assert.That(snap.TotalActiveCount, Is.Zero);
            Assert.That(snap.AllocatedSlotCount, Is.Zero);
            Assert.That(snap.EvictableIdleEmptyBucketCount, Is.EqualTo(2));
        }

        [Test]
        public void SteadyStateSpawnReturnAndEvictCheck_AllocatesZeroBytes()
        {
            int returnListenerCalls = 0;
            Action<GameObject> listener = _ => returnListenerCalls++;
            var policy = new PoolEvictionPolicy
            {
                MaxTotalIdle = 16,
                MinAgeBeforeEviction = 0f,
                MaxAgeBeforeEviction = 1000f,
                BatchSize = 2,
                NoCandidateRetrySeconds = 1f,
            };
            _pool.EvictionPolicy = policy;

            var probePrefab = _prefabA.GetComponent<ProbeComponent>();
            // Warm up pool with 4 idle clones and calibrate caches.
            var warm = new ProbeComponent[4];
            for (int i = 0; i < 4; i++)
                warm[i] = _pool.Spawn(probePrefab, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            for (int i = 0; i < 4; i++)
                _pool.Return(warm[i].gameObject, setParentToPool: true);

            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 16; i++)
                {
                    _now += 0.01f;
                    var comp = _pool.Spawn(probePrefab, Vector3.one, Quaternion.identity, _catEvictableGo.transform, category: 1);
                    _pool.AddReturnListener(comp.gameObject, listener);
                    _pool.Return(comp.gameObject, setParentToPool: true);
                }
            }, operations: 16, warmupIterations: 4, message: "ManagedObjectPool steady-state Spawn/Return/Listener/EvictCheck must allocate 0 B.");

            Assert.That(returnListenerCalls, Is.GreaterThanOrEqualTo(16));
        }

        [Test]
        public void PreHookRescue_AndReturnListenerDestroy_DoNotLeakZombieSlots()
        {
            // 1) Pre-hook rescue in a detached batch: clone 0's OnBeforeDestroyInstance activates clone 1.
            var a = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var b = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.Return(a, setParentToPool: true);
            _pool.Return(b, setParentToPool: true);

            _pool.OnBeforeDestroyInstance = (go, _) => { if (go == a && b) b.SetActive(true); };
            _now = 100f;
            var policy = new PoolEvictionPolicy { MaxTotalIdle = 0, MaxAgeBeforeEviction = 10f, BatchSize = 4, NoCandidateRetrySeconds = 1f };
            Assert.That(_pool.TryEvictOldest(policy, ownerRoot: _rootGo.transform), Is.EqualTo(1));
            Assert.That(a == null, Is.True);
            Assert.That(b != null && b.activeSelf, Is.True, "Rescued clone must survive.");
            Assert.That(_pool.Slots.Count, Is.Zero, "Rescued detached slot must not leak as a zombie.");
            Assert.That(_pool.TryGetSlotIndex(b, out _), Is.False);
            Object.DestroyImmediate(b);

            // 2) Return listener destroys the returning object -> slot must be released immediately.
            _pool.OnBeforeDestroyInstance = null;
            var c = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.AddReturnListener(c, Object.DestroyImmediate);
            Assert.That(_pool.Return(c, setParentToPool: true), Is.False);
            Assert.That(_pool.Slots.Count, Is.Zero, "Destroyed-in-listener slot must be released immediately.");
        }

        [Test]
        public void DestroyRetiredClones_DoesNotStripForeignOrActiveClones_AndTrimMemoryPressurePreservesMixedBucket()
        {
            var owned = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var foreign = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var active = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.Return(owned, setParentToPool: true);
            _pool.Return(foreign, setParentToPool: true);
            foreign.transform.SetParent(_foreignGo.transform, false);

            // DestroyRetiredClones must NOT strip foreign or active clones from their buckets/active sets.
            Assert.That(_pool.DestroyRetiredClones(new[] { foreign, active }, _rootGo.transform), Is.Zero);
            Assert.That(_pool.GetIdleCountByName("PrefabA"), Is.EqualTo(2));
            Assert.That(_pool.IsActive(active), Is.True);

            // TrimForMemoryPressure on mixed unprotected bucket trims owned prefix and keeps bucket key + foreign clone.
            Assert.That(_pool.TrimForMemoryPressure(_rootGo.transform, cat => cat == 1), Is.EqualTo(1));
            Assert.That(owned == null, Is.True);
            Assert.That(foreign != null, Is.True);
            Assert.That(_pool.Buckets.GetBucketsByName("PrefabA"), Has.Count.EqualTo(1));
            Assert.That(_pool.GetIdleCountByName("PrefabA"), Is.EqualTo(1));
        }

        [Test]
        public void Spawn_WithDestroyedParent_StillAppliesPose_AndCheckoutReservationGuardsSlot()
        {
            var doomed = new GameObject("DoomedParent");
            var doomedTransform = doomed.transform;
            Object.DestroyImmediate(doomed);

            var targetPos = new Vector3(3f, 4f, 5f);
            var targetRot = Quaternion.Euler(0f, 90f, 0f);
            var inst = _pool.Spawn(_prefabA, targetPos, targetRot, parent: doomedTransform, category: 1);
            Assert.That(inst, Is.Not.Null);
            Assert.That(inst.transform.position, Is.EqualTo(targetPos));
            Assert.That(Quaternion.Angle(inst.transform.rotation, targetRot), Is.LessThan(0.01f));

            // CheckoutReservation blocks Return and eviction until ended.
            Assert.That(_pool.BeginCheckoutReservation(inst), Is.True);
            Assert.That(_pool.IsActiveOrReserved(inst), Is.True);
            Assert.That(_pool.Return(inst, setParentToPool: true), Is.False);
            _pool.EndCheckoutReservation(inst);
            Assert.That(_pool.Return(inst, setParentToPool: true), Is.True);

            // Warm reuse with destroyed parent also updates pose without throwing.
            var pos2 = new Vector3(-2f, 7f, 1f);
            var reused = _pool.Spawn(_prefabA, pos2, Quaternion.identity, parent: doomedTransform, category: 1);
            Assert.That(reused, Is.SameAs(inst));
            Assert.That(reused.transform.position, Is.EqualTo(pos2));
        }

        [Test]
        public void ZombieSlotAndDeadBucketGuards_ReleaseSlotsOnReactivateDestroyActiveIdleAndDeadTrackExternalActive()
        {
            // I5-1: Return listener re-activates object -> slot must be released (no zombie slot).
            var reactivated = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.AddReturnListener(reactivated, go => go.SetActive(true));
            Assert.That(_pool.Return(reactivated, setParentToPool: true), Is.False);
            Assert.That(_pool.Slots.Count, Is.Zero);
            Assert.That(_pool.Buckets.TotalActiveCount, Is.Zero);
            Assert.That(reactivated != null && reactivated.activeSelf, Is.True);
            Object.DestroyImmediate(reactivated);

            // I5-2: DestroyImmediate inside initialize without throwing -> ActiveCount & slot cleaned up.
            var destroyedInInit = _pool.Spawn<GameObject, byte>(
                _prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform,
                category: 1, ownerId: 0, explicitKey: null, activateOnSpawn: true,
                state: 0, initialize: static (go, _) => Object.DestroyImmediate(go));
            Assert.That(destroyedInInit, Is.Null);
            Assert.That(_pool.Slots.Count, Is.Zero);
            Assert.That(_pool.Buckets.TotalActiveCount, Is.Zero);
            Assert.That(_pool.Buckets.ValidateInvariants(out var err), Is.True, err);

            // I5-3: Externally activated idle slot skipped in TryPeekCompatible -> slot released immediately.
            var extActive = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            Assert.That(_pool.Return(extActive, setParentToPool: true), Is.True);
            Assert.That(_pool.TryGetBucketId(extActive, out int bucketId), Is.True);
            extActive.SetActive(true);
            Assert.That(_pool.TryPeekCompatible<GameObject>(bucketId, isRetiredOrStale: _ => false), Is.Null);
            Assert.That(_pool.Slots.Count, Is.Zero);
            Assert.That(_pool.Buckets.TotalIdleCount, Is.Zero);
            Object.DestroyImmediate(extActive);

            // I5-4: TrackExternalActive with non-live bucketId must normalize to -1 and never corrupt a recycled bucket.
            int deadBucket = _pool.EnsureNamedBucket("TempDead", category: 1, now: _now);
            _pool.Buckets.RemoveBucket(deadBucket, null);
            var extGo = new GameObject("ExternalDeadBucket");
            Assert.That(_pool.TrackExternalActive(deadBucket, extGo, extGo), Is.GreaterThan(0));
            int recycledBucket = _pool.EnsureNamedBucket("RecycledLive", category: 1, now: _now);
            Assert.That(recycledBucket, Is.EqualTo(deadBucket));
            Assert.That(_pool.Return(extGo, setParentToPool: true), Is.False);
            Assert.That(extGo == null, Is.True, "Unattached external object must be destroyed on return.");
            Assert.That(_pool.Buckets.GetIdleCount(recycledBucket), Is.Zero, "Recycled live bucket must not be polluted.");
            Assert.That(_pool.Buckets.GetActiveCount(recycledBucket), Is.Zero);
            Assert.That(_pool.Buckets.ValidateInvariants(out err), Is.True, err);
        }

        [Test]
        public void TryPeekAndTrySpawnFromBucket_ResolveComponentAcrossGameObjectPrewarm_AndUpgradeTypedReturnObject()
        {
            // I6: Prewarm as GameObject, then peek & spawn as ProbeComponent, then verify return notify sees ProbeComponent.
            var prewarmed = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            Assert.That(_pool.Return(prewarmed, setParentToPool: true), Is.True);
            int bucketId = _pool.Buckets.Find(_pool.TryGetPrefabKey(_prefabA), 0, 0);

            var peekedComp = _pool.TryPeekCompatible<ProbeComponent>(bucketId, isRetiredOrStale: _ => false);
            Assert.That(peekedComp, Is.Not.Null);
            Assert.That(peekedComp.gameObject, Is.SameAs(prewarmed));

            var spawnedComp = _pool.TrySpawnFromBucket<ProbeComponent, byte>(
                bucketId, Vector3.zero, Quaternion.identity, _catEvictableGo.transform,
                activateOnSpawn: true, state: 0, initialize: null, sourceForHooks: _prefabA,
                lease: out _, isRetiredOrStale: _ => false);
            Assert.That(spawnedComp, Is.SameAs(peekedComp));

            Object notifiedObj = null;
            _pool.OnBeforeReturnNotify = (_, typed) => notifiedObj = typed;
            Assert.That(_pool.Return(spawnedComp.gameObject, setParentToPool: true), Is.True);
            Assert.That(notifiedObj, Is.SameAs(spawnedComp), "CompleteCheckout must promote TypedReturnObject to Component for return hooks.");

            // Reverse: Peek<GameObject> works on Component-cached slot and Spawn<GameObject> does not downgrade TypedReturnObject.
            Assert.That(_pool.TryPeekCompatible<GameObject>(bucketId, isRetiredOrStale: _ => false), Is.SameAs(prewarmed));
            var reusedGo = _pool.TrySpawnFromBucket<GameObject, byte>(
                bucketId, Vector3.zero, Quaternion.identity, _catEvictableGo.transform,
                activateOnSpawn: true, state: 0, initialize: null, sourceForHooks: _prefabA,
                lease: out _, isRetiredOrStale: _ => false);
            Assert.That(reusedGo, Is.SameAs(prewarmed));
            notifiedObj = null;
            Assert.That(_pool.Return(reusedGo, setParentToPool: true), Is.True);
            Assert.That(notifiedObj, Is.SameAs(spawnedComp), "GameObject checkout must preserve promoted Component TypedReturnObject.");
        }

        [Test]
        public void RunPrepareSpawnHooks_ReadsPostMigrationBucketCategory()
        {
            // M4: OnRentBeforeInitialize migrates slot from category 1 bucket to category 2 bucket.
            var inst = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1, ownerId: 0);
            Assert.That(_pool.Return(inst, setParentToPool: true), Is.True);
            int targetBucket = _pool.Buckets.GetOrCreate(_pool.TryGetPrefabKey(_prefabA), 0, ownerId: 55, category: 2, "PrefabA", _now, out _);

            int reportedCategory = -1;
            _pool.OnRentBeforeInitialize = (go, _) => _pool.MigrateSlotBucket(go, targetBucket, newOwnerId: 55);
            _pool.OnAfterPrepareSpawn = (_, __, cat) => reportedCategory = cat;

            var reused = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catKeepGo.transform, category: 1, ownerId: 0);
            Assert.That(reused, Is.SameAs(inst));
            Assert.That(reportedCategory, Is.EqualTo(2), "OnAfterPrepareSpawn must receive post-migration bucket category.");
        }

        [Test]
        public void Return_OnBeforeReturnNotifyClearReuse_DoesNotFireOrClearRecycledSlotListeners()
        {
            // R2-I2a: OnBeforeReturnNotify clears & spawns go2 into the same slot with listener L2; L2 must NOT fire with go1 or be cleared.
            var go1 = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            GameObject go2 = null;
            int l1Fired = 0, l2Fired = 0;
            _pool.AddReturnListener(go1, _ => l1Fired++);
            _pool.OnBeforeReturnNotify = (g, _) =>
            {
                if (g != go1) return;
                _pool.Clear(destroyActive: false);
                go2 = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
                _pool.AddReturnListener(go2, _ => l2Fired++);
            };
            Assert.That(_pool.Return(go1, setParentToPool: true), Is.False);
            Assert.That(l1Fired, Is.Zero);
            Assert.That(l2Fired, Is.Zero, "Recycled slot listener L2 must not fire during go1 return.");
            _pool.OnBeforeReturnNotify = null;
            Assert.That(_pool.Return(go2, setParentToPool: true), Is.True);
            Assert.That(l2Fired, Is.EqualTo(1), "Recycled slot listener L2 must survive go1 return and fire on go2 return.");
            Object.DestroyImmediate(go1);
        }

        [Test]
        public void DestroyDetachedBatch_PreservesRePooledIdleSlot_AndCreateColdSlotGuardsRetiredBucket()
        {
            // R2-I3a: beforeDestroy(go0) re-pools go1 into another live bucket via EnqueueExternalIdle (without Clear);
            // iteration i=1 must NOT clear Idle or destroy live idle go1.
            var go0 = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            var go1 = _pool.Spawn(_prefabA, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            Assert.That(_pool.Return(go0, setParentToPool: true), Is.True);
            Assert.That(_pool.Return(go1, setParentToPool: true), Is.True);
            int safeBucket = _pool.EnsureNamedBucket("SafeKeepBucket", category: 2, now: _now);

            _pool.OnBeforeDestroyInstance = (go, _) =>
            {
                if (go == go0 && go1) _pool.EnqueueExternalIdle(safeBucket, go1, go1, _now);
            };
            int destroyed = _pool.DestroyBucketsByName(_prefabA.name, ownerRoot: _rootGo.transform);
            _pool.OnBeforeDestroyInstance = null;

            Assert.That(destroyed, Is.EqualTo(1));
            Assert.That(go0 == null, Is.True);
            Assert.That(go1 != null, Is.True, "Re-pooled live idle go1 must NOT be destroyed by pre-re-pool detached batch.");
            Assert.That(_pool.Buckets.GetIdleCount(safeBucket), Is.EqualTo(1));
            Assert.That(_pool.Slots.Count, Is.EqualTo(1));
            Assert.That(_pool.Buckets.ValidateInvariants(out var err), Is.True, err);

            // R2-I3b: OnColdCreate retires the target bucket -> CreateColdSlot aborts cleanly without IncrementActive on freed bucket.
            _pool.Clear(destroyActive: true);
            _pool.OnColdCreate = (_, __) =>
            {
                int b = _pool.Buckets.Find(_pool.TryGetPrefabKey(_prefabB), 0, 0);
                if (b >= 0) _pool.RetireBucket(b, _rootGo.transform);
            };
            var spawned = _pool.Spawn(_prefabB, Vector3.zero, Quaternion.identity, _catEvictableGo.transform, category: 1);
            _pool.OnColdCreate = null;
            Assert.That(spawned, Is.Null);
            Assert.That(_pool.Slots.Count, Is.Zero);
            Assert.That(_pool.Buckets.TotalActiveCount, Is.Zero);
            Assert.That(_pool.Buckets.ValidateInvariants(out err), Is.True, err);
        }
    }
}
