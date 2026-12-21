#if ZE_MULTIPLAYER_HAS_RENDER
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Render;

namespace ZeroEngine.Multiplayer.Tests.Render
{
    public sealed class ReplicatedParticleBurstPlayerTests
    {
        [Test]
        public void InspectPrefab_DistinguishesOneShotEligibleFromLoopingAndCustomSpace()
        {
            var oneShot = new GameObject("OneShotCuePrefab");
            var looping = new GameObject("LoopingLeasePrefab");
            try
            {
                var ps1 = oneShot.AddComponent<ParticleSystem>();
                var main1 = ps1.main;
                main1.loop = false;
                main1.simulationSpace = ParticleSystemSimulationSpace.World;
                main1.duration = 0.8f;

                var ps2 = looping.AddComponent<ParticleSystem>();
                var main2 = ps2.main;
                main2.loop = true;

                ReplicatedParticlePrefabMeta m1 = ReplicatedParticleBurstPlayer.InspectPrefab(oneShot);
                ReplicatedParticlePrefabMeta m2 = ReplicatedParticleBurstPlayer.InspectPrefab(looping);

                Assert.That(m1.SystemCount, Is.EqualTo(1));
                Assert.That(m1.EligibleForOneShotCue, Is.True);
                Assert.That(m2.AnyLooping, Is.True);
                Assert.That(m2.EligibleForOneShotCue, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(oneShot);
                Object.DestroyImmediate(looping);
            }
        }

        [Test]
        public void ApplyDeterministicSeeds_SetsDistinctNonAutoSeedsPerChildSystem()
        {
            var root = new GameObject("SeedRoot");
            var child = new GameObject("SeedChild");
            child.transform.SetParent(root.transform, false);
            try
            {
                var psA = root.AddComponent<ParticleSystem>();
                var psB = child.AddComponent<ParticleSystem>();

                ReplicatedParticleBurstPlayer.ApplyDeterministicSeeds(root, 4242u);

                Assert.That(psA.useAutoRandomSeed, Is.False);
                Assert.That(psB.useAutoRandomSeed, Is.False);
                Assert.That(psA.randomSeed, Is.EqualTo(WorldPresentationCause.DeriveDeterministicSeed(4242u, 0u)));
                Assert.That(psB.randomSeed, Is.EqualTo(WorldPresentationCause.DeriveDeterministicSeed(4242u, 1u)));
                Assert.That(psA.randomSeed, Is.Not.EqualTo(psB.randomSeed));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void PoseConversion_RoundTripsPositionRotationAndScale()
        {
            var pos = new Vector3(1.5f, -2.25f, 0.5f);
            var rot = Quaternion.Euler(0f, 0f, 45f);
            var scale = new Vector3(1.2f, 1.2f, 1f);

            WorldPresentationPose pose = ReplicatedParticleBurstPlayer.ToPose(pos, rot, scale);
            Assert.That(pose.IsValid, Is.True);
            Assert.That(ReplicatedParticleBurstPlayer.ToPosition(pose), Is.EqualTo(pos));
            Assert.That(Quaternion.Dot(ReplicatedParticleBurstPlayer.ToRotation(pose), rot), Is.GreaterThan(0.9999f));
            Assert.That(ReplicatedParticleBurstPlayer.ToScale(pose), Is.EqualTo(scale));
        }
    }
}
#endif
