using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BleedWorldDropsTests
    {
        private GameObject host;
        private Shader shader;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("SyntheticBleedActor");
            shader = BodyVisualResourcesLoader.LoadBleedWorldDrops();
            Assert.That(shader, Is.Not.Null, "BleedWorldDrops shader must load from Resources.");
            Assert.That(shader.isSupported && !ShaderUtil.ShaderHasError(shader), Is.True, "BleedWorldDrops shader must compile without errors.");
        }

        [Test]
        public void BleedWorldDrops_IsCoreRenderOwned_WithoutUrpOrEditorDependency()
        {
            var assembly = typeof(BleedWorldDrops).Assembly;
            Assert.That(assembly.GetName().Name, Is.EqualTo("ZeroEngine.Render"));
            Assert.That(assembly.GetReferencedAssemblies().Select(a => a.Name),
                Does.Not.Contain("ZeroEngine.Render.Urp").And.Not.Contain("UnityEditor"));
        }

        [TearDown]
        public void TearDown()
        {
            if (host) Object.DestroyImmediate(host);
        }

        [Test]
        public void AirborneActor_DropsFallToRealPlatformBelow_NeverLeaveMidAirStains()
        {
            const float realFloorY = 0f;
            bool ProbeFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = new BleedWorldDrops.GroundSurface(realFloorY, Vector2.up);
                return startY >= realFloorY;
            }

            using var drops = new BleedWorldDrops(host.transform, shader, ProbeFloor);
            host.transform.position = new Vector3(2f, 4f, 0f);
            float clock = 0f;
            for (int f = 0; f < 45; f++)
            {
                clock += 0.033f;
                drops.Advance(clock, 0.033f, new Vector2(2f, 4.8f), 0.35f, 4.0f, 1.6f, true, 0.8f, 1.15f);
            }

            Assert.That(drops.ActiveStainCount, Is.GreaterThan(0), "Drops falling from airborne actor must stamp stains on the real floor below.");
            for (int i = 0; i < drops.ActiveStainCount; i++)
                Assert.That(drops.GetStainWorldPosition(i).y, Is.EqualTo(realFloorY).Within(0.01f),
                    "Every ground stain must sit on the real terrain surface, never floating at mid-air boots.");
        }

        [Test]
        public void OverPit_NoFloorHit_ProducesZeroFloatingStains_AndExpiresCleanly()
        {
            bool NoFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = default;
                return false;
            }

            using var drops = new BleedWorldDrops(host.transform, shader, NoFloor);
            float clock = 0f;
            for (int f = 0; f < 40; f++)
            {
                clock += 0.033f;
                drops.Advance(clock, 0.033f, new Vector2(0f, 3f), 0.35f, 2.2f, 1.6f, true, 0.8f, 1.15f);
            }

            Assert.That(drops.ActiveStainCount, Is.EqualTo(0), "No stains may appear when there is no real floor underneath.");
        }

        [Test]
        public void GroundStains_StayFixedInWorldSpace_WhenActorMovesAndFlips()
        {
            bool FlatFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = new BleedWorldDrops.GroundSurface(0f, Vector2.up);
                return true;
            }

            using var drops = new BleedWorldDrops(host.transform, shader, FlatFloor);
            float clock = 0f;
            for (int f = 0; f < 25; f++)
            {
                clock += 0.033f;
                drops.Advance(clock, 0.033f, new Vector2(1f, 0.8f), 0.35f, 0f, 1.6f, true, 0.8f, 1.15f);
            }
            Assert.That(drops.ActiveStainCount, Is.GreaterThan(0));
            Vector2 firstStainWorld = drops.GetStainWorldPosition(0);

            host.transform.position = new Vector3(8f, 2.5f, 0f);
            host.transform.localScale = new Vector3(-1f, 1f, 1f);
            drops.Advance(clock + 0.033f, 0.033f, new Vector2(8f, 3.3f), 0.35f, 2.5f, 1.6f, false, 0.8f, 1.15f);

            Assert.That(drops.GetStainWorldPosition(0), Is.EqualTo(firstStainWorld),
                "Stamped ground blood stains must remain anchored in world space when the actor runs away or flips.");
        }

        [Test]
        public void StopEmitting_FadesOutDropsAndStainsCleanly_ToZeroParticles()
        {
            bool FlatFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = new BleedWorldDrops.GroundSurface(0f, Vector2.up);
                return true;
            }

            using var drops = new BleedWorldDrops(host.transform, shader, FlatFloor);
            float clock = 0f;
            for (int f = 0; f < 20; f++)
            {
                clock += 0.033f;
                drops.Advance(clock, 0.033f, new Vector2(0f, 0.8f), 0.35f, 0f, 1.6f, true, 0.8f, 1.15f);
            }
            Assert.That(drops.HasActiveParticles, Is.True);

            for (int f = 0; f < 180; f++)
            {
                clock += 0.05f;
                drops.Advance(clock, 0.05f, new Vector2(0f, 0.8f), 0.35f, 0f, 1.6f, false, 0.8f, 1.15f);
            }
            Assert.That(drops.HasActiveParticles, Is.False, "All drops, splashes, and ground stains must fade out and clear cleanly.");
        }

        [Test]
        public void WoundSites_SpawnsDropsDirectlyFromProvidedWounds_NeverOutsideBody()
        {
            bool FlatFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = new BleedWorldDrops.GroundSurface(0f, Vector2.up);
                return true;
            }

            var wounds = new[]
            {
                new Vector2(3.10f, 1.45f),
                new Vector2(2.85f, 1.15f)
            };
            using var drops = new BleedWorldDrops(host.transform, shader, FlatFloor);
            host.transform.position = new Vector3(3f, 1f, 0f);
            float clock = 0.35f;
            drops.Advance(clock, 0.033f, new Vector2(3f, 1.3f), 0.70f, 0f, 2.5f, true, 0.8f, 1.15f, wounds);
            clock += 0.033f;
            drops.Advance(clock, 0.033f, new Vector2(3f, 1.3f), 0.70f, 0f, 2.5f, true, 0.8f, 1.15f, wounds);

            Assert.That(drops.ActiveDropCount, Is.GreaterThan(0), "Continuous drop must spawn from live wound sites.");
            for (int i = 0; i < drops.ActiveDropCount; i++)
            {
                Vector2 p = drops.GetDropWorldPosition(i);
                float minDist = Mathf.Min(Vector2.Distance(p, wounds[0]), Vector2.Distance(p, wounds[1]));
                Assert.That(minDist, Is.LessThan(BleedWorldDrops.WorldPixel * 2.5f),
                    "Every spawned drop must originate directly from a live body wound anchor, never outside the body.");
            }
        }

        [Test]
        public void LedgeCrossingAt120Hz_DropsReprobeAcrossEdge_NeverStampOverPit()
        {
            const float ledgeEndX = 0.35f;
            bool LedgeFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                if (x <= ledgeEndX && startY >= 0f)
                {
                    s = new BleedWorldDrops.GroundSurface(0f, Vector2.up);
                    return true;
                }
                s = default;
                return false;
            }

            using var drops = new BleedWorldDrops(host.transform, shader, LedgeFloor);
            const float dt = 1f / 120f;
            float clock = 0f;
            float actorX = 0.0f;
            for (int f = 0; f < 160; f++)
            {
                clock += dt;
                actorX += 4.5f * dt;
                host.transform.position = new Vector3(actorX, 1.4f, 0f);
                drops.Advance(clock, dt, new Vector2(actorX, 2.2f), 0.30f, 1.4f, 1.6f, f < 40, 0.8f, 1.15f);
            }

            for (int i = 0; i < drops.ActiveStainCount; i++)
            {
                Vector2 pos = drops.GetStainWorldPosition(i);
                Assert.That(pos.x, Is.LessThanOrEqualTo(ledgeEndX + BleedWorldDrops.WorldPixel),
                    $"Stain at {pos} stamped over open pit past ledgeEndX={ledgeEndX} at 120Hz.");
            }
        }

        [Test]
        public void RenderedMeshWorldCorners_StayAnchoredAcrossMoveRotateAndFlip()
        {
            bool FlatFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = new BleedWorldDrops.GroundSurface(0f, Vector2.up);
                return true;
            }

            using var drops = new BleedWorldDrops(host.transform, shader, FlatFloor);
            host.transform.position = new Vector3(1.5f, 0.5f, 0f);
            float clock = 0f;
            for (int f = 0; f < 30; f++)
            {
                clock += 0.033f;
                drops.Advance(clock, 0.033f, new Vector2(1.5f, 1.2f), 0.35f, 0f, 1.6f, true, 0.8f, 1.15f);
            }
            for (int f = 0; f < 30; f++)
            {
                clock += 0.033f;
                drops.Advance(clock, 0.033f, new Vector2(1.5f, 1.2f), 0.35f, 0f, 1.6f, false, 0.8f, 1.15f);
            }
            Assert.That(drops.ActiveStainCount, Is.GreaterThan(0));
            Assert.That(drops.Mesh, Is.Not.Null);
            Assert.That(drops.Renderer, Is.Not.Null);

            Vector3[] vertsBefore = drops.Mesh.vertices;
            Matrix4x4 l2wBefore = host.transform.localToWorldMatrix;
            var worldBefore = vertsBefore.Select(v => l2wBefore.MultiplyPoint3x4(v)).ToArray();
            Bounds boundsBefore = drops.Renderer.bounds;

            host.transform.position = new Vector3(12f, 4.5f, 0f);
            host.transform.rotation = Quaternion.Euler(0f, 0f, 25f);
            host.transform.localScale = new Vector3(-1f, 1f, 1f);
            drops.Advance(clock + 0.001f, 0.001f, new Vector2(12f, 5.2f), 0.35f, 4.5f, 1.6f, false, 0.8f, 1.15f);

            Vector3[] vertsAfter = drops.Mesh.vertices;
            Matrix4x4 l2wAfter = host.transform.localToWorldMatrix;
            Assert.That(vertsAfter.Length, Is.EqualTo(vertsBefore.Length));
            for (int i = 0; i < vertsAfter.Length; i++)
            {
                Vector3 wAfter = l2wAfter.MultiplyPoint3x4(vertsAfter[i]);
                Assert.That(Vector3.Distance(wAfter, worldBefore[i]), Is.LessThan(0.01f),
                    $"Rendered quad vertex {i} drifted in world space after actor move/rotate/flip.");
            }
            Assert.That(Vector3.Distance(drops.Renderer.bounds.center, boundsBefore.center), Is.LessThan(0.05f),
                "Renderer world bounds must remain anchored over the world stains.");
        }

        [Test]
        public void WoundSlotLossDuringGather_DetachesInPlaceWithoutJumpingToOtherWound()
        {
            bool FlatFloor(float x, float startY, out BleedWorldDrops.GroundSurface s)
            {
                s = new BleedWorldDrops.GroundSurface(0f, Vector2.up);
                return true;
            }

            var site0 = new Vector2(1.0f, 2.0f);
            var site1 = new Vector2(5.0f, 2.0f);
            var sitesBoth = new[]
            {
                new BleedWorldDrops.WoundSite(site0, true),
                new BleedWorldDrops.WoundSite(site1, true)
            };
            var sitesLost0 = new[]
            {
                new BleedWorldDrops.WoundSite(site0, false),
                new BleedWorldDrops.WoundSite(site1, true)
            };

            using var drops = new BleedWorldDrops(host.transform, shader, FlatFloor);
            host.transform.position = new Vector3(3f, 1f, 0f);
            float clock = 0.35f;
            for (int f = 0; f < 3; f++)
            {
                clock += 0.02f;
                drops.Advance(clock, 0.02f, new Vector2(3f, 2f), 0.5f, 0f, 2.2f, true, 0.8f, 1.15f, sitesBoth);
            }
            Assert.That(drops.ActiveDropCount, Is.GreaterThan(0));
            var posBefore = new Vector2[drops.ActiveDropCount];
            for (int i = 0; i < drops.ActiveDropCount; i++) posBefore[i] = drops.GetDropWorldPosition(i);

            clock += 0.02f;
            drops.Advance(clock, 0.02f, new Vector2(3f, 2f), 0.5f, 0f, 2.2f, true, 0.8f, 1.15f, sitesLost0);
            for (int i = 0; i < posBefore.Length && i < drops.ActiveDropCount; i++)
            {
                float jump = Vector2.Distance(drops.GetDropWorldPosition(i), posBefore[i]);
                Assert.That(jump, Is.LessThan(0.35f),
                    $"Bead {i} jumped by {jump:F3} units when a wound slot was invalidated during gather.");
            }
        }
    }
}
