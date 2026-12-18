using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class SharedParticleBurstPoolTests
    {
        private readonly List<Object> created = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            SharedParticleBurstPool.Shutdown();
        }

        [TearDown]
        public void TearDown()
        {
            SharedParticleBurstPool.Shutdown();
            for (int i = 0; i < created.Count; i++)
            {
                if (created[i]) Object.DestroyImmediate(created[i]);
            }
            created.Clear();
        }

        private GameObject CreateBurstPrefab(string name, int burstCount = 5, float burstTime = 0f, float startDelay = 0f)
        {
            var go = new GameObject(name);
            created.Add(go);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = true;
            main.duration = 0.5f;
            main.startLifetime = 1.0f;
            main.startSpeed = 0f;
            main.startDelay = startDelay;
            main.maxParticles = Mathf.Max(20, burstCount);

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(burstTime, (short)burstCount) });
            return go;
        }

        [Test]
        public void EligiblePrefab_MultipleEmits_ShareSingleHostAndPreserveExactParticleCount()
        {
            var prefab = CreateBurstPrefab("BurstOk", burstCount: 6);

            Assert.That(SharedParticleBurstPool.IsEligible(prefab, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.right * 3f, Quaternion.Euler(0f, 0f, 90f), Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.left * 2f, Quaternion.Euler(0f, 0f, 180f), Vector3.one), Is.True);

            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(18));

            // A distinct runtime scale isolates into its own scale bucket without retroactively resizing earlier live particles.
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.up, Quaternion.identity, Vector3.one * 0.75f), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(2));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(24));
        }

        [Test]
        public void IneligibleFeatures_RejectAndReturnFalseWithoutCreatingHost()
        {
            var looping = CreateBurstPrefab("Looping");
            var lMain = looping.GetComponent<ParticleSystem>().main;
            lMain.loop = true;
            Assert.That(SharedParticleBurstPool.IsEligible(looping, null, out var loopReason), Is.False);
            Assert.That(loopReason, Is.EqualTo("looping"));

            var withTrails = CreateBurstPrefab("RibbonTrails");
            var trails = withTrails.GetComponent<ParticleSystem>().trails;
            trails.enabled = true;
            trails.mode = ParticleSystemTrailMode.Ribbon;
            Assert.That(SharedParticleBurstPool.IsEligible(withTrails, null, out var trailReason), Is.False);
            Assert.That(trailReason, Is.EqualTo("trails_ribbon_mode"));

            var withOrbital = CreateBurstPrefab("Orbital");
            var vel = withOrbital.GetComponent<ParticleSystem>().velocityOverLifetime;
            vel.enabled = true;
            vel.orbitalZ = -0.3f;
            Assert.That(SharedParticleBurstPool.IsEligible(withOrbital, null, out var orbReason), Is.False);
            Assert.That(orbReason, Is.EqualTo("orbital_or_radial_velocity"));

            Assert.That(SharedParticleBurstPool.TryEmit(withOrbital, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.False);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(0));
        }

        [Test]
        public void ZeroForceAndBakedConstantVelocity_AreAccepted()
        {
            var slash = CreateBurstPrefab("StretchedSlash", burstCount: 4);
            var ps = slash.GetComponent<ParticleSystem>();
            var frc = ps.forceOverLifetime;
            frc.enabled = true;
            frc.space = ParticleSystemSimulationSpace.Local;
            frc.x = 0f;
            frc.y = 0f;
            frc.z = 0f;

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.Local;
            vel.y = 2.0f;

            Assert.That(SharedParticleBurstPool.IsEligible(slash, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(slash, 0, Vector3.zero, Quaternion.Euler(0f, 0f, 180f), Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(slash, 0), Is.EqualTo(4));
            var buf = new ParticleSystem.Particle[4];
            int count = SharedParticleBurstPool.CopyLiveParticles(slash, 0, 0, buf, 1f);
            Assert.That(count, Is.EqualTo(4));
            // Rotated 180 deg around Z turns local +Y(2) into world -Y(-2), never squared to -4.
            Assert.That(buf[0].velocity.y, Is.EqualTo(-2.0f).Within(0.05f));
        }

        [Test]
        public void NegativeOrNonUniformRuntimeScale_FallsBackCleanly()
        {
            var prefab = CreateBurstPrefab("ScaleGuard", burstCount: 3);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, new Vector3(-1f, 1f, 1f)), Is.False);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, new Vector3(1f, 2f, 1f)), Is.False);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(0));
        }

        [Test]
        public void DelayedBurstAndConstantRateOverTime_TickAndClearCleanly()
        {
            var prefab = CreateBurstPrefab("DelayedRate", burstCount: 3, burstTime: 0.2f);
            var ps = prefab.GetComponent<ParticleSystem>();
            var em = ps.emission;
            em.rateOverTime = 10f; // 0.5s duration => 5 particles at 0.05, 0.15, 0.25, 0.35, 0.45

            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 1, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 1), Is.EqualTo(0));
            Assert.That(SharedParticleBurstPool.PendingScheduledEmitCount, Is.EqualTo(2));

            // Group frozen => scheduled emits do not fire.
            SharedParticleBurstPool.SetGroupTimeScale(1, 0f);
            SharedParticleBurstPool.TickScheduled(0.3f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 1), Is.EqualTo(0));

            // Resume group and advance past full duration.
            SharedParticleBurstPool.SetGroupTimeScale(1, 1f);
            SharedParticleBurstPool.TickScheduled(0.6f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 1), Is.EqualTo(8));
            Assert.That(SharedParticleBurstPool.PendingScheduledEmitCount, Is.EqualTo(0));

            // Room exit clears active particles.
            SharedParticleBurstPool.ClearActiveParticles();
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 1), Is.EqualTo(0));
        }

        [Test]
        public void CapacityAutoExpands_NeverDropsParticlesUnderHeavyBurstStorm()
        {
            var prefab = CreateBurstPrefab("HeavyStorm", burstCount: 40);
            for (int i = 0; i < 20; i++)
                Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.right * i, Quaternion.identity, Vector3.one), Is.True);

            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(800));
        }

        [Test]
        public void ScaledRootWithChildOffset_EmitsParticlesAtExactBaselineOffset()
        {
            var root = new GameObject("ScaledRoot");
            created.Add(root);
            root.transform.localScale = Vector3.one * 2f;

            var child = new GameObject("ChildBurst");
            child.transform.SetParent(root.transform, false);
            child.transform.localPosition = new Vector3(1f, 0f, 0f);
            var ps = child.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = true;
            main.duration = 0.5f;
            main.startLifetime = 1f;
            main.startSpeed = 0f;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            var shape = ps.shape;
            shape.enabled = false;
            var em = ps.emission;
            em.enabled = true;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });

            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, new Vector3(10f, 0f, 0f), Quaternion.identity, Vector3.one * 1.5f), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(root, 0), Is.EqualTo(1));
            var buf = new ParticleSystem.Particle[4];
            int count = SharedParticleBurstPool.CopyLiveParticles(root, 0, 0, buf, 1.5f);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(buf[0].position.x, Is.EqualTo(13f).Within(0.01f));
            // Verify host world scale equals rootScale(2) * runtimeScale(1.5) = 3 (never squared to 6).
            var scale15 = SharedParticleBurstPool.GetHostChildLossyScale(root, 0, 0, 1.5f);
            Assert.That(scale15.x, Is.EqualTo(3f).Within(0.02f));
            Assert.That(scale15.y, Is.EqualTo(3f).Within(0.02f));

            // Emitting a different runtime scale uses a separate scale-bucket host so earlier live particles keep scale 3.
            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, Vector3.zero, Quaternion.identity, Vector3.one * 0.5f), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(2));
            Assert.That(SharedParticleBurstPool.GetHostChildLossyScale(root, 0, 0, 1.5f).x, Is.EqualTo(3f).Within(0.02f));
            Assert.That(SharedParticleBurstPool.GetHostChildLossyScale(root, 0, 0, 0.5f).x, Is.EqualTo(1f).Within(0.02f));
        }

        [Test]
        public void LocalRendererAlignment_OnBillboardOrMesh_UsesFixedHostRotationAndRejectsArbitraryAngles()
        {
            var meshPrefab = CreateBurstPrefab("LocalMesh", burstCount: 2);
            var psr = meshPrefab.GetComponent<ParticleSystemRenderer>();
            psr.renderMode = ParticleSystemRenderMode.Mesh;
            psr.alignment = ParticleSystemRenderSpace.Local;

            Assert.That(SharedParticleBurstPool.IsEligible(meshPrefab, null, out var reason), Is.True, reason);
            // Arbitrary non-discrete rotation must fail closed without creating a host.
            Assert.That(SharedParticleBurstPool.TryEmit(meshPrefab, 0, Vector3.zero, Quaternion.Euler(0f, 0f, 37f), Vector3.one), Is.False);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(0));

            // Identity and 180-deg Z rotations get isolated fixed-rotation hosts whose rotation never changes.
            Assert.That(SharedParticleBurstPool.TryEmit(meshPrefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.TryEmit(meshPrefab, 0, Vector3.right * 4f, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));
            Assert.That(Quaternion.Angle(SharedParticleBurstPool.GetHostChildRotation(meshPrefab, 0, 0), Quaternion.identity), Is.LessThan(0.1f));

            Assert.That(SharedParticleBurstPool.TryEmit(meshPrefab, 0, Vector3.left * 2f, Quaternion.Euler(0f, 0f, 180f), Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(2));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(meshPrefab, 0), Is.EqualTo(6));
        }

        [Test]
        public void LoopingEmptyContainerRoot_IsSkippedWhileEmittingChildrenBatchCleanly()
        {
            var root = new GameObject("LoopingEmptyRoot");
            created.Add(root);
            var rootPs = root.AddComponent<ParticleSystem>();
            var rMain = rootPs.main;
            rMain.loop = true;
            rMain.playOnAwake = true;
            var rEm = rootPs.emission;
            rEm.enabled = false;

            var child = CreateBurstPrefab("BurstChild", burstCount: 3);
            child.transform.SetParent(root.transform, false);

            Assert.That(SharedParticleBurstPool.IsEligible(root, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(root, 0), Is.EqualTo(3));
        }

        [Test]
        public void PlaybackSpeedBucketing_ScalesScheduledTimingAndIsolatesSpeeds()
        {
            var prefab = CreateBurstPrefab("SpeedBucketedBurst", burstCount: 3, burstTime: 0.2f);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one, playbackSpeed: 2.0f), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(0));

            // At playbackSpeed=2.0, 0.2s burst fires after 0.1s real deltaTime.
            SharedParticleBurstPool.TickScheduled(0.05f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(0));
            SharedParticleBurstPool.TickScheduled(0.06f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(3));

            // Distinct playback speed allocates its own bucket.
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.right, Quaternion.identity, Vector3.one, playbackSpeed: 1.0f), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(2));
        }

        [Test]
        public void EmissionCountScale_ScalesMultiParticleBurstsWithoutDroppingSingleParticles()
        {
            var multi = CreateBurstPrefab("MultiBurst", burstCount: 8);
            var single = CreateBurstPrefab("SingleBurst", burstCount: 1);

            SharedParticleBurstPool.EmissionCountScale = 0.5f;
            Assert.That(SharedParticleBurstPool.TryEmit(multi, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.TryEmit(single, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);

            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(multi, 0), Is.EqualTo(4));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(single, 0), Is.EqualTo(1),
                "Single-particle effects must never be dropped to 0 by EmissionCountScale.");

            SharedParticleBurstPool.EmissionCountScale = 1f;
        }

        [Test]
        public void ReleaseHosts_DestroysHostsAndRetainsGroupTimeScales()
        {
            var prefab = CreateBurstPrefab("ReleaseHostsBurst", burstCount: 3);
            SharedParticleBurstPool.SetGroupTimeScale(7, 0.25f);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 7, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));

            SharedParticleBurstPool.ReleaseHosts();
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(0));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 7), Is.EqualTo(0));

            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 7, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));
        }

        [Test]
        public void NullLightReference_IsAcceptedAndLightsDisabledOnHost()
        {
            var prefab = CreateBurstPrefab("NullLightBurst", burstCount: 3);
            var ps = prefab.GetComponent<ParticleSystem>();
            var lights = ps.lights;
            lights.enabled = true;
            lights.light = null;
            lights.ratio = 1f;

            Assert.That(SharedParticleBurstPool.IsEligible(prefab, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(3));

            // Real non-null light with positive ratio must still be rejected.
            var realLightGo = new GameObject("RealLightPrefab");
            created.Add(realLightGo);
            var realLight = realLightGo.AddComponent<Light>();
            var withLight = CreateBurstPrefab("RealLightBurst", burstCount: 2);
            var wLights = withLight.GetComponent<ParticleSystem>().lights;
            wLights.enabled = true;
            wLights.light = realLight;
            wLights.ratio = 0.5f;
            Assert.That(SharedParticleBurstPool.IsEligible(withLight, null, out var rejectReason), Is.False);
            Assert.That(rejectReason, Is.EqualTo("lights_enabled"));
        }

        [Test]
        public void InactiveRootPrefab_IsAcceptedWhileInactiveChildIsSkipped()
        {
            var root = CreateBurstPrefab("InactiveRootBurst", burstCount: 4);
            var inactiveChild = new GameObject("InactiveChild");
            inactiveChild.transform.SetParent(root.transform, false);
            var childPs = inactiveChild.AddComponent<ParticleSystem>();
            var childMain = childPs.main;
            childMain.loop = true; // Would reject if visited; must be ignored because child is inactive.
            inactiveChild.SetActive(false);

            root.SetActive(false);

            Assert.That(SharedParticleBurstPool.IsEligible(root, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(root, 0), Is.EqualTo(4));
        }

        [Test]
        public void PreflightCapacityOverflow_ReturnsFalseAtomicallyWithoutPartialEmit()
        {
            var root = new GameObject("AtomicCapPrefab");
            created.Add(root);

            var childA = new GameObject("SmallChild");
            childA.transform.SetParent(root.transform, false);
            var psA = childA.AddComponent<ParticleSystem>();
            var mainA = psA.main;
            mainA.loop = false;
            mainA.playOnAwake = true;
            mainA.duration = 0.5f;
            mainA.startLifetime = 5f;
            mainA.maxParticles = 100;
            var emA = psA.emission;
            emA.enabled = true;
            emA.rateOverTime = 0f;
            emA.SetBursts(new[] { new ParticleSystem.Burst(0f, 5) });

            var childB = new GameObject("HugeChild");
            childB.transform.SetParent(root.transform, false);
            var psB = childB.AddComponent<ParticleSystem>();
            var mainB = psB.main;
            mainB.loop = false;
            mainB.playOnAwake = true;
            mainB.duration = 0.5f;
            mainB.startLifetime = 5f;
            mainB.maxParticles = 10000;
            var emB = psB.emission;
            emB.enabled = true;
            emB.rateOverTime = 0f;
            emB.SetBursts(new[] { new ParticleSystem.Burst(0f, 10000) });

            // First emit fits (5 + 10000 <= 16384).
            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(root, 0), Is.EqualTo(10005));

            // Second emit would push childB to 20000 > 16384 -> must fail BEFORE emitting into childA.
            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, Vector3.one, Quaternion.identity, Vector3.one), Is.False);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(root, 0), Is.EqualTo(10005));
        }

        [Test]
        public void NonUnitSimulationSpeed_ScalesDelayedBurstTiming()
        {
            var prefab = CreateBurstPrefab("FastSimBurst", burstCount: 3, burstTime: 0.2f);
            var ps = prefab.GetComponent<ParticleSystem>();
            var main = ps.main;
            main.simulationSpeed = 2f;

            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(0));

            // At simulationSpeed=2, 0.2s burst time elapses after 0.1s real deltaTime.
            SharedParticleBurstPool.TickScheduled(0.05f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(0));

            SharedParticleBurstPool.TickScheduled(0.06f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(3));
        }

        [Test]
        public void MultiStepDelayedBurst_AdvancesAcrossManyTicksWithoutStalling()
        {
            var prefab = CreateBurstPrefab("MultiStepDelay", burstCount: 4, burstTime: 0.25f);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);

            for (int i = 0; i < 4; i++)
            {
                SharedParticleBurstPool.TickScheduled(0.05f);
                Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(0));
            }

            SharedParticleBurstPool.TickScheduled(0.06f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(4));
            Assert.That(SharedParticleBurstPool.PendingScheduledEmitCount, Is.EqualTo(0));
        }

        [Test]
        public void PendingDelayedCapacity_IsReservedAcrossConsecutiveEmits()
        {
            var prefab = CreateBurstPrefab("HugeDelayed", burstCount: 10000, burstTime: 0.5f);
            var ps = prefab.GetComponent<ParticleSystem>();
            var main = ps.main;
            main.maxParticles = 10000;
            main.duration = 1.0f;

            // First emit reserves 10,000 pending particles -> accepted.
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            // Second emit would commit 20,000 > 16,384 -> must reject atomically BEFORE firing.
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.one, Quaternion.identity, Vector3.one), Is.False);

            SharedParticleBurstPool.TickScheduled(0.6f);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(10000));
            Assert.That(SharedParticleBurstPool.PendingScheduledEmitCount, Is.EqualTo(0));
        }

        [Test]
        public void RepeatingBurst_IsClippedToAuthoredDuration()
        {
            var prefab = CreateBurstPrefab("ClippedRepeat", burstCount: 2, burstTime: 0.1f);
            var ps = prefab.GetComponent<ParticleSystem>();
            var main = ps.main;
            main.duration = 0.5f;
            var em = ps.emission;
            // Requests 10 cycles every 0.2s starting at 0.1s -> only t=0.1, 0.3, 0.5 (3 cycles) fit inside duration=0.5s.
            em.SetBursts(new[] { new ParticleSystem.Burst(0.1f, 2, 2, 10, 0.2f) });

            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            for (int i = 0; i < 15; i++)
                SharedParticleBurstPool.TickScheduled(0.15f);

            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(6));
            Assert.That(SharedParticleBurstPool.PendingScheduledEmitCount, Is.EqualTo(0));
        }

        [Test]
        public void PerParticleTrails_AreAcceptedForceWorldSpaceAndKeepEarlierBurstAnchored()
        {
            var prefab = CreateBurstPrefab("PerParticleTrails", burstCount: 3);
            var ps = prefab.GetComponent<ParticleSystem>();
            var shape = ps.shape;
            shape.enabled = false;
            var trails = ps.trails;
            trails.enabled = true;
            trails.mode = ParticleSystemTrailMode.PerParticle;
            trails.worldSpace = false;
            trails.ratio = 1f;
            trails.lifetime = 0.25f;

            Assert.That(SharedParticleBurstPool.IsEligible(prefab, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetHostChildTrailsWorldSpace(prefab, 0, 0), Is.True,
                "Cloned host must force world-space trails so moving the host between bursts never shifts existing trails.");

            // Emit a second burst at a distant rotated position and verify the first burst's particles remain anchored at origin.
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, new Vector3(12f, 4f, 0f), Quaternion.Euler(0f, 0f, 90f), Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.ActiveHostCount, Is.EqualTo(1));
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(6));

            var buf = new ParticleSystem.Particle[6];
            int count = SharedParticleBurstPool.CopyLiveParticles(prefab, 0, 0, buf);
            Assert.That(count, Is.EqualTo(6));
            int nearOrigin = 0, nearTarget = 0;
            for (int i = 0; i < count; i++)
            {
                if (Vector3.Distance(buf[i].position, Vector3.zero) < 0.05f) nearOrigin++;
                else if (Vector3.Distance(buf[i].position, new Vector3(12f, 4f, 0f)) < 0.05f) nearTarget++;
            }
            Assert.That(nearOrigin, Is.EqualTo(3));
            Assert.That(nearTarget, Is.EqualTo(3));
        }

        [Test]
        public void WorldCollisionWithoutMessages_IsAcceptedWhilePlanesAndMessagesReject()
        {
            var worldCol = CreateBurstPrefab("WorldCollisionBurst", burstCount: 4);
            var col = worldCol.GetComponent<ParticleSystem>().collision;
            col.enabled = true;
            col.type = ParticleSystemCollisionType.World;
            col.mode = ParticleSystemCollisionMode.Collision3D;
            col.quality = ParticleSystemCollisionQuality.High;
            col.sendCollisionMessages = false;

            Assert.That(SharedParticleBurstPool.IsEligible(worldCol, null, out var worldReason), Is.True, worldReason);
            Assert.That(SharedParticleBurstPool.TryEmit(worldCol, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(worldCol, 0), Is.EqualTo(4));

            var planesCol = CreateBurstPrefab("PlanesCollisionBurst", burstCount: 2);
            var pCol = planesCol.GetComponent<ParticleSystem>().collision;
            pCol.enabled = true;
            pCol.type = ParticleSystemCollisionType.Planes;
            Assert.That(SharedParticleBurstPool.IsEligible(planesCol, null, out var planesReason), Is.False);
            Assert.That(planesReason, Is.EqualTo("collision_planes_mode"));

            var msgCol = CreateBurstPrefab("MessageCollisionBurst", burstCount: 2);
            var mCol = msgCol.GetComponent<ParticleSystem>().collision;
            mCol.enabled = true;
            mCol.type = ParticleSystemCollisionType.World;
            mCol.quality = ParticleSystemCollisionQuality.High;
            mCol.sendCollisionMessages = true;
            Assert.That(SharedParticleBurstPool.IsEligible(msgCol, null, out var msgReason), Is.False);
            Assert.That(msgReason, Is.EqualTo("collision_messages_enabled"));

            var medCol = CreateBurstPrefab("MediumQualityCollisionBurst", burstCount: 2);
            var qCol = medCol.GetComponent<ParticleSystem>().collision;
            qCol.enabled = true;
            qCol.type = ParticleSystemCollisionType.World;
            qCol.quality = ParticleSystemCollisionQuality.Medium;
            qCol.sendCollisionMessages = false;
            Assert.That(SharedParticleBurstPool.IsEligible(medCol, null, out var qualReason), Is.False);
            Assert.That(qualReason, Is.EqualTo("collision_non_high_quality"));

            var unscaledTrail = CreateBurstPrefab("UnscaledLocalTrail", burstCount: 2);
            var ut = unscaledTrail.GetComponent<ParticleSystem>().trails;
            ut.enabled = true;
            ut.mode = ParticleSystemTrailMode.PerParticle;
            ut.worldSpace = false;
            ut.sizeAffectsWidth = false;
            Assert.That(SharedParticleBurstPool.IsEligible(unscaledTrail, null, out var utReason), Is.False);
            Assert.That(utReason, Is.EqualTo("trails_local_unscaled_width"));

            var outliveTrail = CreateBurstPrefab("OutliveTrail", burstCount: 2);
            var ot = outliveTrail.GetComponent<ParticleSystem>().trails;
            ot.enabled = true;
            ot.mode = ParticleSystemTrailMode.PerParticle;
            ot.worldSpace = true;
            ot.dieWithParticles = false;
            Assert.That(SharedParticleBurstPool.IsEligible(outliveTrail, null, out var otReason), Is.False);
            Assert.That(otReason, Is.EqualTo("trails_outlive_particles"));
        }

        [Test]
        public void ScaledLocalSimulation_CompensatesClampVelocityNoiseAndTrailVertexDistance()
        {
            var prefab = CreateBurstPrefab("ScaledLocalSim", burstCount: 3);
            prefab.transform.localScale = Vector3.one * 2f;
            var ps = prefab.GetComponent<ParticleSystem>();
            var main = ps.main;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Local;

            var lim = ps.limitVelocityOverLifetime;
            lim.enabled = true;
            lim.limit = new ParticleSystem.MinMaxCurve(2f, 5f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = new ParticleSystem.MinMaxCurve(0.3f, 0.7f);
            noise.frequency = 1.0f;

            var trails = ps.trails;
            trails.enabled = true;
            trails.mode = ParticleSystemTrailMode.PerParticle;
            trails.worldSpace = false;
            trails.sizeAffectsWidth = true;
            trails.dieWithParticles = true;
            trails.minVertexDistance = 0.1f;

            Assert.That(SharedParticleBurstPool.IsEligible(prefab, null, out var reason), Is.True, reason);
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);

            var hostPs = SharedParticleBurstPool.GetHostChildSystemForTests(prefab, 0, 0);
            Assert.That(hostPs, Is.Not.Null);
            Assert.That(hostPs.main.loop, Is.True);
            Assert.That(hostPs.limitVelocityOverLifetime.limit.constantMin, Is.EqualTo(4f).Within(0.01f));
            Assert.That(hostPs.limitVelocityOverLifetime.limit.constantMax, Is.EqualTo(10f).Within(0.01f));
            Assert.That(hostPs.noise.strength.constantMin, Is.EqualTo(0.6f).Within(0.01f));
            Assert.That(hostPs.noise.strength.constantMax, Is.EqualTo(1.4f).Within(0.01f));
            Assert.That(hostPs.noise.frequency, Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(hostPs.trails.worldSpace, Is.True);
            Assert.That(hostPs.trails.minVertexDistance, Is.EqualTo(0.2f).Within(0.005f));
        }

        [Test]
        public void LocalScalingChild_ShapeScalingAndZeroScale_CompensateOrRejectAccurately()
        {
            // Non-root ScalingMode.Local child ignores root/bucket scale for simulation modules.
            var root = CreateBurstPrefab("ScaledParent", burstCount: 1);
            root.transform.localScale = Vector3.one * 3f;
            var childGo = CreateBurstPrefab("LocalScaledChild", burstCount: 2);
            childGo.transform.SetParent(root.transform, false);
            childGo.transform.localScale = Vector3.one * 2f;
            var childPs = childGo.GetComponent<ParticleSystem>();
            var cMain = childPs.main;
            cMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            cMain.scalingMode = ParticleSystemScalingMode.Local;
            var cNoise = childPs.noise;
            cNoise.enabled = true;
            cNoise.strength = new ParticleSystem.MinMaxCurve(0.3f, 0.7f);
            cNoise.frequency = 1.0f;

            Assert.That(SharedParticleBurstPool.IsEligible(root, null, out var localReason), Is.True, localReason);
            Assert.That(SharedParticleBurstPool.TryEmit(root, 0, Vector3.zero, Quaternion.identity, Vector3.one * 0.75f), Is.True);
            var localHostChild = SharedParticleBurstPool.GetHostChildSystemForTests(root, 0, 1, scaleMultiplier: 0.75f);
            Assert.That(localHostChild, Is.Not.Null);
            Assert.That(localHostChild.noise.strength.constantMin, Is.EqualTo(0.6f).Within(0.01f));
            Assert.That(localHostChild.noise.strength.constantMax, Is.EqualTo(1.4f).Within(0.01f));
            Assert.That(localHostChild.noise.frequency, Is.EqualTo(0.5f).Within(0.01f));

            // ScalingMode.Shape leaves simulation modules unscaled.
            var shapePrefab = CreateBurstPrefab("ShapeScaledSim", burstCount: 2);
            shapePrefab.transform.localScale = Vector3.one * 2f;
            var shapePs = shapePrefab.GetComponent<ParticleSystem>();
            var sMain = shapePs.main;
            sMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            sMain.scalingMode = ParticleSystemScalingMode.Shape;
            var sNoise = shapePs.noise;
            sNoise.enabled = true;
            sNoise.strength = new ParticleSystem.MinMaxCurve(0.3f, 0.7f);
            sNoise.frequency = 1.0f;

            Assert.That(SharedParticleBurstPool.IsEligible(shapePrefab, null, out var shapeReason), Is.True, shapeReason);
            Assert.That(SharedParticleBurstPool.TryEmit(shapePrefab, 0, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            var shapeHost = SharedParticleBurstPool.GetHostChildSystemForTests(shapePrefab, 0, 0);
            Assert.That(shapeHost.noise.strength.constantMin, Is.EqualTo(0.3f).Within(0.01f));
            Assert.That(shapeHost.noise.strength.constantMax, Is.EqualTo(0.7f).Within(0.01f));
            Assert.That(shapeHost.noise.frequency, Is.EqualTo(1.0f).Within(0.01f));

            // Zero scale rejects world conversion cleanly instead of dividing by zero.
            var zeroPrefab = CreateBurstPrefab("ZeroScaledSim", burstCount: 2);
            zeroPrefab.transform.localScale = Vector3.zero;
            var zeroPs = zeroPrefab.GetComponent<ParticleSystem>();
            var zMain = zeroPs.main;
            zMain.simulationSpace = ParticleSystemSimulationSpace.Local;
            zMain.scalingMode = ParticleSystemScalingMode.Local;
            var zNoise = zeroPs.noise;
            zNoise.enabled = true;
            Assert.That(SharedParticleBurstPool.IsEligible(zeroPrefab, null, out var zeroReason), Is.False);
            Assert.That(zeroReason, Is.EqualTo("zero_scale_for_world_conversion"));

            // Frozen group timeScale keeps newly created host paused on EmitOnce.
            var frozenPrefab = CreateBurstPrefab("FrozenGroupBurst", burstCount: 2);
            SharedParticleBurstPool.SetGroupTimeScale(7, 0f);
            Assert.That(SharedParticleBurstPool.TryEmit(frozenPrefab, 7, Vector3.zero, Quaternion.identity, Vector3.one), Is.True);
            var frozenHost = SharedParticleBurstPool.GetHostChildSystemForTests(frozenPrefab, 7, 0);
            Assert.That(frozenHost, Is.Not.Null);
            Assert.That(frozenHost.isPlaying, Is.False);
            Assert.That(frozenHost.isPaused, Is.True);
            SharedParticleBurstPool.SetGroupTimeScale(7, 1f);
            Assert.That(frozenHost.isPlaying, Is.True);
        }

        [Test]
        public void DisabledLocalAlignmentRenderer_DoesNotForceFixedHostRotation()
        {
            var prefab = CreateBurstPrefab("DisabledLocalRenderer", burstCount: 2);
            var psr = prefab.GetComponent<ParticleSystemRenderer>();
            psr.renderMode = ParticleSystemRenderMode.Billboard;
            psr.alignment = ParticleSystemRenderSpace.Local;
            psr.enabled = false;

            Assert.That(SharedParticleBurstPool.IsEligible(prefab, null, out var reason), Is.True, reason);
            // Arbitrary non-discrete rotation succeeds when the Local-aligned renderer is disabled.
            Assert.That(SharedParticleBurstPool.TryEmit(prefab, 0, Vector3.zero, Quaternion.Euler(0f, 0f, 37f), Vector3.one), Is.True);
            Assert.That(SharedParticleBurstPool.GetTotalLiveParticleCount(prefab, 0), Is.EqualTo(2));
        }
    }
}
