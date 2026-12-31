using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.Pool;
using ZeroEngine.Pool.Core;
using ZeroEngine.Testing.Allocations;
using Object = UnityEngine.Object;

namespace ZeroEngine.Pool.Tests
{
    public sealed class ManagedObjectPoolPlayModeTests
    {
        private sealed class ChildrenChangedProbe : MonoBehaviour
        {
            public Action Callback;
            private void OnTransformChildrenChanged() => Callback?.Invoke();
        }

        private GameObject _rootGo;
        private GameObject _containerGo;
        private GameObject _prefab;
        private ManagedObjectPool _pool;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Assert.That(Application.isPlaying, Is.True);
            _rootGo = new GameObject("PlayModePoolRoot");
            _containerGo = new GameObject("PlayModeContainer");
            _containerGo.transform.SetParent(_rootGo.transform, false);
            _prefab = new GameObject("PlayModePrefab");
            _prefab.SetActive(false);

            _pool = new ManagedObjectPool(_rootGo.transform);
            _pool.BindCategoryContainer(1, _containerGo.transform);
            _pool.SetCategoryEvictable(1, true);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            _pool?.Dispose();
            if (_prefab) Object.DestroyImmediate(_prefab);
            if (_rootGo) Object.DestroyImmediate(_rootGo);
            yield return null;
        }

        [UnityTest]
        public IEnumerator PlayModeEviction_UsesDeferredDestroy_AndUpdatesTelemetry()
        {
            float now = 1f;
            _pool.TimeProvider = () => now;
            var a = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
            var b = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
            _pool.Return(a, setParentToPool: true);
            _pool.Return(b, setParentToPool: true);

            now = 20f;
            var policy = new PoolEvictionPolicy
            {
                MaxTotalIdle = 1,
                MinAgeBeforeEviction = 0f,
                MaxAgeBeforeEviction = float.MaxValue,
                BatchSize = 2,
                NoCandidateRetrySeconds = 1f,
            };

            int destroyed = _pool.TryEvictOldest(policy, ownerRoot: _rootGo.transform);
            Assert.That(destroyed, Is.EqualTo(1));
            Assert.That(_pool.EvictionCount, Is.EqualTo(1));
            Assert.That(_pool.EvictedInstanceCount, Is.EqualTo(1));

            // PlayMode Object.Destroy takes effect at end of frame.
            yield return null;
            Assert.That(a == null, Is.True, "Oldest FIFO clone should be destroyed after frame ends.");
            Assert.That(b != null, Is.True, "Second clone should remain pooled.");

            _pool.ResetTelemetryCounters();
            Assert.That(_pool.EvictionCount, Is.Zero);
            Assert.That(_pool.EvictedInstanceCount, Is.Zero);
        }

        [Test]
        public void PlayMode_SteadyState_ManagedObjectPool_AndDeferredReleaseQueue_AllocateZeroBytes()
        {
            int listenerCount = 0;
            Action<GameObject> listener = _ => listenerCount++;

            var warm = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
            _pool.Return(warm, setParentToPool: true);

            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 32; i++)
                {
                    var inst = _pool.Spawn(_prefab, Vector3.right, Quaternion.identity, _containerGo.transform, category: 1);
                    _pool.AddReturnListener(inst, listener);
                    _pool.Return(inst, setParentToPool: true);
                }
            }, operations: 32, warmupIterations: 4, message: "PlayMode ManagedObjectPool Spawn/Return must allocate 0 B.");

            Assert.That(listenerCount, Is.GreaterThanOrEqualTo(32));

            int released = 0;
            Action<int> release = _ => released++;
            Action<int> onReleased = _ => { };
            Func<bool> neverAbort = static () => false;
            var queue = new DeferredResourceReleaseQueue<int>(release);
            long gen = queue.CurrentGeneration;

            for (int w = 0; w < 4; w++)
            {
                queue.Enqueue(1, 1);
                queue.FlushReady(2, gen, neverAbort, onReleased);
            }

            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 16; i++)
                {
                    queue.Enqueue(i, 10);
                    queue.FlushReady(11, gen, neverAbort, onReleased);
                }
            }, operations: 16, warmupIterations: 4, message: "PlayMode DeferredResourceReleaseQueue FlushReady must allocate 0 B.");

            Assert.That(released, Is.GreaterThanOrEqualTo(16));
        }

        [UnityTest]
        public IEnumerator PoolManager_SteadyStateSpawnDespawn_AllocatesZeroBytes()
        {
            var managerGo = new GameObject("PlayModePoolManager");
            var manager = managerGo.AddComponent<PoolManager>();
            yield return null;
            try
            {
                var warm = manager.Spawn(_prefab, Vector3.zero, Quaternion.identity, PoolType.VFX);
                manager.Despawn(warm);

                AllocationAssert.Zero(() =>
                {
                    for (int i = 0; i < 32; i++)
                    {
                        var inst = manager.Spawn(_prefab, Vector3.one, Quaternion.identity, PoolType.VFX);
                        manager.Despawn(inst);
                    }
                }, operations: 32, warmupIterations: 4, message: "PlayMode PoolManager Spawn/Despawn must allocate 0 B.");
            }
            finally
            {
                Object.DestroyImmediate(managerGo);
            }
        }

        [UnityTest]
        public IEnumerator ReturnListener_ClearSpawnReturn_AndEnqueueExternalIdle_NeverDoubleEnqueueOrDoubleCheckout()
        {
            // C1-a: Return listener calls Clear() + Spawn(prefab2) + Return(go2) in PlayMode (deferred Destroy keeps go1 truthy).
            var prefab2 = new GameObject("PlayModePrefab2");
            prefab2.SetActive(false);
            try
            {
                var go1 = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                GameObject go2 = null;
                _pool.AddReturnListener(go1, _ =>
                {
                    _pool.Clear(destroyActive: true);
                    go2 = _pool.Spawn(prefab2, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                    Assert.That(_pool.Return(go2, setParentToPool: true), Is.True);
                });

                Assert.That(_pool.Return(go1, setParentToPool: true), Is.False);
                Assert.That(_pool.Buckets.TotalIdleCount, Is.EqualTo(1), "Recycled slot must not be double-enqueued.");
                Assert.That(_pool.Slots.Count, Is.EqualTo(1));

                var s1 = _pool.Spawn(prefab2, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                var s2 = _pool.Spawn(prefab2, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                Assert.That(s1, Is.SameAs(go2));
                Assert.That(ReferenceEquals(s1, s2), Is.False, "Double-checkout of the same live GameObject must never happen.");
                Assert.That(_pool.Buckets.ValidateInvariants(out var err), Is.True, err);

                // C1-b: EnqueueExternalIdle during return listener must be rejected while Returning flag is set.
                _pool.Clear(destroyActive: true);
                var go3 = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                Assert.That(_pool.TryGetBucketId(go3, out int bucketId), Is.True);
                int externalEnqueueResult = 0;
                _pool.AddReturnListener(go3, g => externalEnqueueResult = _pool.EnqueueExternalIdle(bucketId, g, g, 1f));
                Assert.That(_pool.Return(go3, setParentToPool: true), Is.True);
                Assert.That(externalEnqueueResult, Is.EqualTo(-1), "BindExternalSlot must reject slots with Returning flag.");
                Assert.That(_pool.Buckets.TotalIdleCount, Is.EqualTo(1));
                Assert.That(_pool.Buckets.ValidateInvariants(out err), Is.True, err);
                yield return null;
            }
            finally
            {
                if (prefab2) Object.DestroyImmediate(prefab2);
            }
        }

        [UnityTest]
        public IEnumerator OnBeforeDestroyInstance_ClearAndSpawn_DoesNotCorruptRecycledSlots()
        {
            // C2: OnBeforeDestroyInstance calls Clear() and spawns active go2 (slot 0) + idle go3 (slot 1).
            var prefab2 = new GameObject("PlayModePrefab2_C2");
            prefab2.SetActive(false);
            try
            {
                var go1a = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                var go1b = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                Assert.That(_pool.Return(go1a, setParentToPool: true), Is.True);
                Assert.That(_pool.Return(go1b, setParentToPool: true), Is.True);

                GameObject go2 = null, go3 = null;
                bool triggered = false;
                _pool.OnBeforeDestroyInstance = (go, _) =>
                {
                    if (triggered || go != go1a) return;
                    triggered = true;
                    _pool.Clear(destroyActive: true);
                    go2 = _pool.Spawn(prefab2, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                    go3 = _pool.Spawn(prefab2, Vector3.zero, Quaternion.identity, _containerGo.transform, category: 1);
                    _pool.Return(go3, setParentToPool: true);
                };

                _pool.DestroyBucketsByName(_prefab.name, ownerRoot: _rootGo.transform);

                Assert.That(triggered, Is.True);
                Assert.That(go2 != null && _pool.IsActive(go2), Is.True, "Recycled active slot 0 must stay tracked and active.");
                Assert.That(go3 != null, Is.True, "Recycled idle slot 1 must not be destroyed by pre-Clear detached batch.");
                Assert.That(_pool.Slots.Count, Is.EqualTo(2));
                Assert.That(_pool.Buckets.TotalActiveCount, Is.EqualTo(1));
                Assert.That(_pool.Buckets.TotalIdleCount, Is.EqualTo(1));
                Assert.That(_pool.Buckets.ValidateInvariants(out var err), Is.True, err);

                yield return null;
                Assert.That(go1a == null && go1b == null, Is.True);
                Assert.That(go2 != null && go3 != null, Is.True);
                Assert.That(_pool.Return(go2, setParentToPool: true), Is.True);
                Assert.That(_pool.Buckets.TotalIdleCount, Is.EqualTo(2));
            }
            finally
            {
                _pool.OnBeforeDestroyInstance = null;
                if (prefab2) Object.DestroyImmediate(prefab2);
            }
        }

        [UnityTest]
        public IEnumerator Return_SetParentCallbackRetiringBucketOrReactivating_IsGuardedInPlayMode()
        {
            // R2-I2b: In PlayMode, SetParent(container) synchronously fires container's OnTransformChildrenChanged.
            var foreign = new GameObject("PlayModeForeignRoot");
            var probe = _containerGo.AddComponent<ChildrenChangedProbe>();
            try
            {
                var inst = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, foreign.transform, category: 1);
                int cbFired = 0;
                probe.Callback = () => { cbFired++; _pool.DestroyBucketsByName(_prefab.name, _rootGo.transform); };
                bool returned = false;
                Assert.DoesNotThrow(() => returned = _pool.Return(inst, setParentToPool: true));
                probe.Callback = null;
                Assert.That(cbFired, Is.EqualTo(1), "PlayMode SetParent must synchronously invoke OnTransformChildrenChanged.");
                Assert.That(returned, Is.False);
                Assert.That(_pool.Slots.Count, Is.Zero);
                Assert.That(_pool.Buckets.TotalIdleCount, Is.Zero);
                Assert.That(_pool.Buckets.ValidateInvariants(out var err), Is.True, err);

                // Re-activating inside SetParent callback releases slot without enqueuing an active object.
                var inst2 = _pool.Spawn(_prefab, Vector3.zero, Quaternion.identity, foreign.transform, category: 1);
                cbFired = 0;
                probe.Callback = () => { cbFired++; inst2.SetActive(true); };
                Assert.That(_pool.Return(inst2, setParentToPool: true), Is.False);
                probe.Callback = null;
                Assert.That(cbFired, Is.EqualTo(1));
                Assert.That(inst2 != null && inst2.activeSelf, Is.True);
                Assert.That(_pool.Slots.Count, Is.Zero);
                Assert.That(_pool.Buckets.TotalIdleCount, Is.Zero);

                yield return null;
                Assert.That(inst == null, Is.True, "Retired-during-SetParent clone must be destroyed after frame ends.");
                if (inst2) Object.DestroyImmediate(inst2);
            }
            finally
            {
                if (probe) Object.DestroyImmediate(probe);
                if (foreign) Object.DestroyImmediate(foreign);
            }
        }
    }
}
