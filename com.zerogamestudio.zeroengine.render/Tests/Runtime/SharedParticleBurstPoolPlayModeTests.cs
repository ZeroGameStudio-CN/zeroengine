using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Runtime
{
    public sealed class SharedParticleBurstPoolPlayModeTests
    {
        private sealed class StrippedPoolScript : MonoBehaviour
        {
            public static int EnableCount;
            public static int StartCount;
            public static int UpdateCount;

            private void OnEnable() => EnableCount++;
            private void Start() => StartCount++;
            private void Update() => UpdateCount++;
        }

        private sealed class TriggerEmitProbe : MonoBehaviour
        {
            public GameObject Prefab;
            public bool Triggered;
            public bool EmitResult;
            public GameObject HostRoot;

            private void OnTriggerEnter2D(Collider2D other)
            {
                if (Triggered || !Prefab) return;
                Triggered = true;
                EmitResult = SharedParticleBurstPool.TryEmit(
                    Prefab,
                    0,
                    Vector3.zero,
                    Quaternion.identity,
                    Vector3.one,
                    static mb => mb is StrippedPoolScript,
                    (_, hostRoot) => HostRoot = hostRoot);
            }
        }

        private readonly List<Object> created = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            SharedParticleBurstPool.Shutdown();
            StrippedPoolScript.EnableCount = 0;
            StrippedPoolScript.StartCount = 0;
            StrippedPoolScript.UpdateCount = 0;
        }

        [TearDown]
        public void TearDown()
        {
            SharedParticleBurstPool.Shutdown();
            for (int i = 0; i < created.Count; i++)
            {
                if (created[i]) Object.Destroy(created[i]);
            }
            created.Clear();
        }

        private GameObject CreateBurstPrefabWithAllowedScripts(string name, int rootBurstCount, int childBurstCount)
        {
            var root = new GameObject(name);
            root.SetActive(false);
            created.Add(root);

            var rootPs = root.AddComponent<ParticleSystem>();
            ConfigureBurstSystem(rootPs, rootBurstCount);
            root.AddComponent<StrippedPoolScript>();

            var child = new GameObject("ChildBurst");
            child.transform.SetParent(root.transform, false);
            var childPs = child.AddComponent<ParticleSystem>();
            ConfigureBurstSystem(childPs, childBurstCount);
            child.AddComponent<StrippedPoolScript>();

            return root;
        }

        private static void ConfigureBurstSystem(ParticleSystem ps, int burstCount)
        {
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = true;
            main.duration = 0.5f;
            main.startLifetime = 1.0f;
            main.startSpeed = 0f;
            main.maxParticles = Mathf.Max(20, burstCount);

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)burstCount) });
        }

        [UnityTest]
        public IEnumerator TryEmit_InsidePhysics2DTriggerCallback_StripsBehavioursWithoutError()
        {
            var prefab = CreateBurstPrefabWithAllowedScripts("TriggerBurstPrefab", rootBurstCount: 4, childBurstCount: 3);

            var triggerGo = new GameObject("TriggerEmitter");
            created.Add(triggerGo);
            var rb = triggerGo.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Dynamic;
            rb.gravityScale = 0f;
            var triggerCol = triggerGo.AddComponent<BoxCollider2D>();
            triggerCol.isTrigger = true;
            var probe = triggerGo.AddComponent<TriggerEmitProbe>();
            probe.Prefab = prefab;

            var targetGo = new GameObject("TriggerTarget");
            created.Add(targetGo);
            targetGo.AddComponent<BoxCollider2D>();

            for (int i = 0; i < 10 && !probe.Triggered; i++)
                yield return new WaitForFixedUpdate();

            Assert.That(probe.Triggered, Is.True, "Expected OnTriggerEnter2D to fire for overlapping 2D colliders.");
            Assert.That(probe.EmitResult, Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));
            Assert.That(probe.HostRoot, Is.Not.Null);

            int liveParticles = 0;
            var hostSystems = probe.HostRoot.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < hostSystems.Length; i++)
                liveParticles += hostSystems[i].particleCount;
            Assert.That(liveParticles, Is.EqualTo(7));

            // Allow deferred PlayMode Object.Destroy(mb) to complete on the shared host.
            yield return null;

            Assert.That(StrippedPoolScript.EnableCount, Is.EqualTo(0));
            Assert.That(StrippedPoolScript.StartCount, Is.EqualTo(0));
            Assert.That(StrippedPoolScript.UpdateCount, Is.EqualTo(0));
            Assert.That(probe.HostRoot.GetComponentsInChildren<StrippedPoolScript>(true), Is.Empty);
        }
    }
}
