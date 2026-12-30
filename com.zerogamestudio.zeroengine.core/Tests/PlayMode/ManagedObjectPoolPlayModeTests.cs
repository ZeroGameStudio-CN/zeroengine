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
    }
}
