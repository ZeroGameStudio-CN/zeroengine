using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BloodPresentationSuiteTests
    {
        [Test]
        public void LoaderSuppliesAllFourSupportedBloodShaders_AndContextDefaultsToBaseline()
        {
            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load());
            Assert.That(context.Resources.SurfaceShader && context.Resources.SurfaceShader.isSupported, Is.True);
            Assert.That(context.Resources.DropMaterial.shader.isSupported, Is.True);
            Assert.That(context.Resources.DecalShader && context.Resources.DecalShader.isSupported, Is.True);
            Assert.That(context.Resources.DeathLensShader && context.Resources.DeathLensShader.isSupported, Is.True);
            Assert.That(context.WorldEnabled, Is.False);
            Assert.That(context.ArtDirection, Is.EqualTo(BloodArtDirection.Baseline));
            Assert.That(context.TryProbeBackdrop(Vector3.zero, 5f, out _), Is.False);
            Assert.That(context.AllocatedSplatterSlotObjects, Is.Zero);
        }

        [Test]
        public void FinalFallingDripLanding_KeepsSplatterPoolEnabledAndFadesMicroPuddle()
        {
            var room = new GameObject("ZE_BloodTestRoom");
            var floor = new GameObject("ZE_BloodTestFloor");
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            var col = floor.AddComponent<BoxCollider2D>();
            col.size = new Vector2(20f, 1f);
            Physics2D.SyncTransforms();

            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
            };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                context.SpawnBodyDrip(new Vector3(0f, 0.45f, 0f), new Vector2(0.0625f, 0.0625f), 42u);

                Assert.That(context.ActiveDrips, Is.EqualTo(1));
                Assert.That(context.AllocatedSplatterSlotObjects, Is.LessThan(4));

                var pool = room.GetComponentInChildren<BloodWorldSplatterPool>(true);
                Assert.That(pool, Is.Not.Null);

                bool landed = false;
                for (int i = 0; i < 40; i++)
                {
                    pool.Advance(0.05f);
                    if (context.ActiveDrips == 0 && context.ActiveFloorPuddles == 1)
                    {
                        landed = true;
                        break;
                    }
                }
                Assert.That(landed, Is.True, "Falling drip must land and create a round micro-puddle.");
                Assert.That(pool.enabled, Is.True, "Splatter pool must remain enabled after the final drip lands.");

                for (int i = 0; i < 200; i++)
                    pool.Advance(0.05f);
                Assert.That(context.ActiveFloorPuddles, Is.Zero);
                Assert.That(pool.enabled, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void PaletteGlobalAndArtDirectionBaselineClear_StaySynchronized()
        {
            var room = new GameObject("ZE_PaletteRoom");
            var floor = new GameObject("ZE_PaletteFloor");
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.AddComponent<BoxCollider2D>().size = new Vector2(20f, 1f);
            Physics2D.SyncTransforms();

            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
            };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                context.OnDeathBurst(new Vector3(0f, 0.5f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 77u);
                Assert.That(context.ActiveFloorPuddles, Is.GreaterThanOrEqualTo(1));

                context.UseInkPalette = true;
                context.RefreshPalette();
                Assert.That(Shader.GetGlobalFloat("_ZeroBloodPalette"), Is.GreaterThan(0.5f));
                context.UseInkPalette = false;
                context.RefreshPalette();
                Assert.That(Shader.GetGlobalFloat("_ZeroBloodPalette"), Is.LessThan(0.5f));

                context.SetArtDirection(BloodArtDirection.Baseline);
                Assert.That(context.ActiveFloorPuddles, Is.Zero);
                Assert.That(context.AllocatedSplatterSlotObjects, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void Slanted3DWall_PreservesExactRotationAndProjectsDecalOntoWallPlane()
        {
            var room = new GameObject("ZE_SlantedRoom");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "SlantedBrickWall";
            wall.transform.SetParent(room.transform, false);
            wall.transform.position = new Vector3(0f, 1.5f, 2.5f);
            wall.transform.rotation = Quaternion.Euler(0f, 28f, 0f);
            wall.transform.localScale = new Vector3(6f, 4f, 0.25f);
            var opaqueMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            wall.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;
            Physics.SyncTransforms();

            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
            };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                context.OnDeathBurst(new Vector3(0f, 1.2f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 19u);
                Assert.That(context.ActiveWallSplatters, Is.EqualTo(1));

                var pool = room.GetComponentInChildren<BloodWorldSplatterPool>(true);
                Transform wallDecal = pool.transform.Find("WallSplatter_0");
                Assert.That(wallDecal, Is.Not.Null);
                float angleFromFlat = Quaternion.Angle(wallDecal.rotation, Quaternion.identity);
                Assert.That(angleFromFlat, Is.GreaterThan(15f), "Slanted 3D wall normal must not be overwritten by its own AABB.");
            }
            finally
            {
                Object.DestroyImmediate(opaqueMat);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void DisposedContextAndInactiveRoom_DoNotCreateHostsOrLeakLookups()
        {
            var inactiveRoom = new GameObject("ZE_InactiveRoom");
            inactiveRoom.SetActive(false);
            var resources = BloodVisualResourcesLoader.Load();
            var context = new BloodVisualContext(resources) { ResidueParent = inactiveRoom.transform, TerrainMask = ~0 };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                context.SpawnBodyDrip(Vector3.up, new Vector2(0.0625f, 0.0625f), 5u);
                Assert.That(inactiveRoom.GetComponentInChildren<BloodWorldSplatterPool>(true), Is.Null, "Inactive pooled room must not receive new splatter hosts.");

                var lookup = resources.TakeLookup();
                context.Dispose();
                Assert.That(context.IsDisposed, Is.True);
                Assert.That(context.ArtDirection, Is.EqualTo(BloodArtDirection.Baseline));
                resources.ReturnLookup(lookup);
                Assert.That(lookup == null, Is.True, "Lookup returned after Dispose must be destroyed rather than retained.");
                var reboundMat = resources.DropMaterial;
                Assert.That(reboundMat != null, Is.True);
                context.Dispose();
                Assert.That(reboundMat == null, Is.True, "Repeat Dispose must reclaim any late re-allocated native materials.");

                inactiveRoom.SetActive(true);
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                context.SpawnBodyDrip(Vector3.up, new Vector2(0.0625f, 0.0625f), 6u);
                Assert.That(inactiveRoom.GetComponentInChildren<BloodWorldSplatterPool>(true), Is.Null, "Disposed context must never recreate hosts.");
            }
            finally
            {
                context.Dispose();
                Object.DestroyImmediate(inactiveRoom);
            }
        }

        [Test]
        public void Pure3DFloorCollider_CatchesFallingDrips_AndPerContextPaletteIsolatesSessions()
        {
            var room = new GameObject("ZE_Pure3DRoom");
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(12f, 1f, 4f);
            Physics.SyncTransforms();

            using var redContext = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { ResidueParent = room.transform, TerrainMask = ~0 };
            using var inkContext = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { ResidueParent = room.transform, TerrainMask = ~0, UseInkPalette = true };
            try
            {
                redContext.SetArtDirection(BloodArtDirection.KatanaCrisp);
                redContext.SpawnBodyDrip(new Vector3(0f, 0.45f, 0f), new Vector2(0.0625f, 0.0625f), 91u);
                var pool = room.GetComponentInChildren<BloodWorldSplatterPool>(true);
                Assert.That(pool, Is.Not.Null);
                for (int i = 0; i < 40 && redContext.ActiveFloorPuddles == 0; i++)
                    pool.Advance(0.05f);
                Assert.That(redContext.ActiveFloorPuddles, Is.EqualTo(1), "Pure 3D floor collider must catch falling drips.");

                var puddleRenderer = pool.transform.Find("FloorPuddle_0").GetComponent<MeshRenderer>();
                var props = new MaterialPropertyBlock();
                puddleRenderer.GetPropertyBlock(props);
                Assert.That(props.GetVector("_WallDepthParams").z, Is.LessThan(-0.5f), "Red context must pass explicit per-context Red override even while another context enabled Ink.");
                Assert.That(Shader.GetGlobalFloat("_ZeroBloodPalette"), Is.GreaterThan(0.5f));
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }
    }
}
