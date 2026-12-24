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

        [Test]
        public void CompactHitTuning_SkipsWorldSplatters_BoundsDropsAndClearsPromptly()
        {
            var room = new GameObject("ZE_CompactHitRoom");
            var floor = new GameObject("ZE_CompactHitFloor");
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.AddComponent<BoxCollider2D>().size = new Vector2(20f, 1f);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.SetParent(room.transform, false);
            wall.transform.position = new Vector3(0f, 1.5f, 2.0f);
            wall.transform.localScale = new Vector3(10f, 4f, 0.25f);
            var opaqueMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            wall.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;
            var host = new GameObject("ZE_CompactHitHost");
            host.transform.position = new Vector3(0f, 0.8f, 0f);
            var view = host.AddComponent<BloodImpactView>();
            Physics.SyncTransforms();
            Physics2D.SyncTransforms();

            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
            };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                var tuning = new BloodImpactTuning(
                    spawnWorldSplatter: false,
                    dropScale: 0.58f,
                    sprayScale: 0f,
                    groundHoldSeconds: 1.2f,
                    strandLifeScale: 0f,
                    compactLowIntensity: true);
                view.Play(
                    context,
                    death: false,
                    seed: 101u,
                    pixelSize: new Vector2(0.0625f, 0.0625f),
                    direction: Vector2.right,
                    sourceClock: () => 0f,
                    intensity: 0.28f,
                    lease: null,
                    style: BloodImpactStyle.Original,
                    triggerLensOverlay: false,
                    in tuning);

                Assert.That(context.ActiveFloorPuddles, Is.Zero, "Compact enemy hits must not spawn big floor puddles.");
                Assert.That(context.ActiveWallSplatters, Is.Zero, "Compact enemy hits must not spawn wall splatters.");
                Assert.That(context.IsLensOverlayPlaying, Is.False);

                int activeDrops = 0;
                foreach (var filter in view.VisualRoot.GetComponentsInChildren<MeshFilter>())
                    if (filter.name == "Pixel player blood" && filter.gameObject.activeSelf) activeDrops++;
                Assert.That(activeDrops, Is.InRange(3, 6), "Slimmed enemy hits should stay compact and restrained.");

                var strandRenderer = view.VisualRoot.Find("Short pixel blood strands")?.GetComponent<MeshRenderer>();
                Assert.That(strandRenderer == null || !strandRenderer.enabled, Is.True, "Zero strandLifeScale disables thick hit strands.");

                for (int i = 0; i < 60; i++) view.Advance(0.05f);
                Assert.That(view.Playing, Is.False, "Compact hit drops must clear promptly after their short hold.");
            }
            finally
            {
                if (view) view.Stop();
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(opaqueMat);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void KatanaCrispSurfaceBlood_MatchesOriginalBaselinePixelForPixel()
        {
            const int size = 32;
            var shader = Shader.Find("Hidden/ZeroEngine/Blood/Surface");
            Assert.That(shader && shader.isSupported, Is.True);
            var material = new Material(shader);
            var lookup = new Texture2D(64, 64, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            var body = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var read = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            try
            {
                var dye = new Color32[4096];
                for (int i = 0; i < dye.Length; i++) dye[i] = new Color32(128, 128, 128, 210);
                lookup.SetPixels32(dye);
                lookup.Apply(false, false);

                var src = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        bool isEye = (y >= 21 && y <= 22) && ((x >= 11 && x <= 13) || (x >= 18 && x <= 20));
                        // Golden irises + dark lashes in eye slit; neutral light fabric/skin elsewhere.
                        src[y * size + x] = isEye
                            ? (y == 22 ? new Color32(28, 22, 24, 255) : new Color32(235, 175, 42, 255))
                            : new Color32((byte)(185 + (x % 4) * 14), (byte)(165 + (y % 4) * 14), (byte)(160 + ((x + y) % 4) * 12), 255);
                    }
                }
                body.SetPixels32(src);
                body.Apply();

                var profile = BloodArtProfile.For(BloodArtDirection.KatanaCrisp);
                var katanaParams = new Vector4(profile.HeadProtect, profile.LowerWeight, 0f, profile.StyleId);
                material.SetTexture("_BloodMask", lookup);
                material.SetColor("_BloodColor", new Color(0.9f, 0.012f, 0.032f, 1f));
                material.SetColor("_Color", Color.white);
                material.SetVector("_StainFlip", Vector4.one);
                material.SetVector("_BloodSourceTexel", new Vector4(1f / size, 1f / size, size, size));
                material.SetVector("_StainSpriteBounds", new Vector4(0f, 1f, 0f, 1f));
                material.SetFloat("_StainOpacity", 1f);

                Color32[] Sample(float load)
                {
                    material.SetFloat("_StainLoad", load);
                    RenderTexture.active = rt;
                    GL.Clear(true, true, Color.clear);
                    Graphics.Blit(body, rt, material);
                    read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    read.Apply();
                    return read.GetPixels32();
                }

                long prevAlphaSum = 0;
                foreach (float load in new[] { 0.18f, 0.53f, 0.98f })
                {
                    material.SetVector("_StainArtParams", Vector4.zero);
                    var baseline = Sample(load);

                    material.SetVector("_StainArtParams", katanaParams);
                    var upgraded = Sample(load);

                    CollectionAssert.AreEqual(baseline, upgraded,
                        $"KatanaCrisp must match pure Baseline pixel-for-pixel at load={load:F2}.");
                    long alphaSum = 0;
                    int visible = 0;
                    float maxUnpremulRed = 0f;
                    foreach (var p in baseline)
                    {
                        alphaSum += p.a;
                        if (p.a > 0) visible++;
                        if (p.a >= 64)
                        {
                            // Blend SrcAlpha OneMinusSrcAlpha over Color.clear writes out.rgb = frag.rgb * frag.a, out.a = frag.a * frag.a.
                            float fragA = Mathf.Sqrt(p.a / 255f);
                            float unpremulR = (p.r / 255f) / fragA;
                            if (unpremulR > maxUnpremulRed) maxUnpremulRed = unpremulR;
                        }
                    }
                    Assert.That(visible, Is.GreaterThan(size * size / 4),
                        $"Baseline stain must cover a broad visible subset at load={load:F2}.");
                    Assert.That(maxUnpremulRed, Is.InRange(0.70f, 0.96f),
                        $"Pure Baseline un-premultiplied peak red must match pigment=1.0 * 0.9 * (0.82+0.18*light) at load={load:F2}.");
                    Assert.That(alphaSum, Is.GreaterThanOrEqualTo(prevAlphaSum),
                        $"Total stain alpha must grow monotonically with load={load:F2}.");
                    prevAlphaSum = alphaSum;
                }

                material.SetFloat("_StainOpacity", 0f);
                material.SetVector("_StainArtParams", katanaParams);
                Assert.That(System.Array.Exists(Sample(0.98f), p => p.a != 0), Is.False,
                    "Zero opacity must emit no stain pixels.");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(read);
                Object.DestroyImmediate(body);
                Object.DestroyImmediate(lookup);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void WallProbeTuning_RespectsConfiguredMaxDistanceFadeEndAndMultiSplatter()
        {
            var room = new GameObject("ZE_MidWallRoom");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "RecessedBrickWall";
            wall.transform.SetParent(room.transform, false);
            wall.transform.position = new Vector3(0f, 1.5f, 9.0f);
            wall.transform.localScale = new Vector3(14f, 6f, 0.3f);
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
                context.OnDeathBurst(new Vector3(0f, 1.2f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 31u);
                Assert.That(context.ActiveWallSplatters, Is.Zero, "Default 6.5m probe must stay near-wall only.");

                context.WallProbeMaxDistance = 10.5f;
                context.WallDepthFadeEnd = 12.5f;
                context.WallProbeFallbackOffsets = true;
                context.DeathWallSplatterCount = 2;
                context.OnDeathBurst(new Vector3(0f, 1.2f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 31u);
                Assert.That(context.ActiveWallSplatters, Is.EqualTo(2), "Extended Z probe + twin splatter must reach recessed 9m wall.");

                var pool = room.GetComponentInChildren<BloodWorldSplatterPool>(true);
                var decal = pool.transform.Find("WallSplatter_0").GetComponent<MeshRenderer>();
                var props = new MaterialPropertyBlock();
                decal.GetPropertyBlock(props);
                Assert.That(props.GetVector("_WallDepthParams").w, Is.EqualTo(12.5f).Within(0.01f));
            }
            finally
            {
                Object.DestroyImmediate(opaqueMat);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void FloorDepthSpread_ScattersDeathPuddlesInFrontAndBehindTheActor()
        {
            var room = new GameObject("ZE_DepthFloorRoom");
            var floor = new GameObject("ZE_DepthFloor");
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
                context.OnDeathBurst(new Vector3(0f, 0.5f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 55u);
                int legacy = context.ActiveFloorPuddles;
                context.ClearWorldSplatters();

                context.FloorDepthSpread = 1.2f;
                context.OnDeathBurst(new Vector3(0f, 0.5f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 55u);
                Assert.That(context.ActiveFloorPuddles, Is.EqualTo(legacy + 2), "Depth spread adds one front and one rear satellite pool.");

                var pool = room.GetComponentInChildren<BloodWorldSplatterPool>(true);
                float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
                foreach (var mr in pool.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (!mr.enabled || !mr.name.StartsWith("FloorPuddle_")) continue;
                    minZ = Mathf.Min(minZ, mr.transform.position.z);
                    maxZ = Mathf.Max(maxZ, mr.transform.position.z);
                }
                Assert.That(minZ, Is.LessThan(-0.5f), "A satellite pool must land in front of the actor plane.");
                Assert.That(maxZ, Is.GreaterThan(0.5f), "A satellite pool must land behind the actor plane.");
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void HitDepthScale_WidensDropDepthWithoutChangingDropCount()
        {
            var host = new GameObject("ZE_DepthHitHost");
            host.transform.position = new Vector3(0f, 0.8f, 0f);
            var view = host.AddComponent<BloodImpactView>();
            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { TerrainMask = 0 };
            try
            {
                float Spread(float depthScale, out int drops)
                {
                    var tuning = new BloodImpactTuning(
                        spawnWorldSplatter: false,
                        dropScale: 0.70f,
                        sprayScale: 0.60f,
                        groundHoldSeconds: 1.8f,
                        strandLifeScale: 0.10f,
                        depthScale: depthScale,
                        compactLowIntensity: true);
                    view.Play(context, false, 77u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.36f, null,
                        BloodImpactStyle.Original, false, in tuning);
                    for (int i = 0; i < 12; i++) view.Advance(0.05f);
                    float min = float.PositiveInfinity, max = float.NegativeInfinity;
                    drops = 0;
                    foreach (var filter in view.VisualRoot.GetComponentsInChildren<MeshFilter>())
                    {
                        if (filter.name != "Pixel player blood" || !filter.gameObject.activeSelf) continue;
                        drops++;
                        min = Mathf.Min(min, filter.transform.position.z);
                        max = Mathf.Max(max, filter.transform.position.z);
                    }
                    return max - min;
                }
                float flat = Spread(1f, out int flatDrops);
                float deep = Spread(1.8f, out int deepDrops);
                Assert.That(deepDrops, Is.EqualTo(flatDrops));
                Assert.That(deep, Is.GreaterThan(flat * 1.2f), "Depth scale must visibly widen the Z spread of hit drops.");
            }
            finally
            {
                if (view) view.Stop();
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void HitArcJitter_LobsDropsHigherAndLessUniform_WithSameDropCount()
        {
            var template = new GameObject("ZE_ArcSprayTemplate");
            var ps = template.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            template.GetComponent<ParticleSystemRenderer>().renderMode = ParticleSystemRenderMode.Billboard;
            var host = new GameObject("ZE_ArcHitHost");
            host.transform.position = new Vector3(0f, 0.8f, 0f);
            var view = host.AddComponent<BloodImpactView>();
            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { TerrainMask = 0 };
            context.Resources.AuthoredSprayTemplate = ps;
            try
            {
                float Peak(float arcScale, float arcJitter, out int drops, out float ySpread)
                {
                    var tuning = new BloodImpactTuning(
                        spawnWorldSplatter: false,
                        dropScale: 0.70f,
                        sprayScale: 0.60f,
                        groundHoldSeconds: 1.8f,
                        strandLifeScale: 0.10f,
                        depthScale: 1.6f,
                        arcScale: arcScale,
                        arcJitter: arcJitter,
                        compactLowIntensity: true);
                    view.Play(context, false, 91u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.36f, null,
                        BloodImpactStyle.Viscous, false, in tuning);
                    for (int i = 0; i < 4; i++) view.Advance(0.05f);
                    float maxY = float.NegativeInfinity, minY = float.PositiveInfinity;
                    drops = 0;
                    foreach (var filter in view.VisualRoot.GetComponentsInChildren<MeshFilter>())
                    {
                        if (filter.name != "Pixel player blood" || !filter.gameObject.activeSelf) continue;
                        drops++;
                        maxY = Mathf.Max(maxY, filter.transform.position.y);
                        minY = Mathf.Min(minY, filter.transform.position.y);
                    }
                    ySpread = maxY - minY;
                    return maxY - host.transform.position.y;
                }
                float flat = Peak(1f, 0f, out int flatDrops, out float flatSpread);
                float lob = Peak(1.35f, 0.8f, out int lobDrops, out float lobSpread);
                Assert.That(lobDrops, Is.EqualTo(flatDrops));
                Assert.That(lob, Is.GreaterThan(flat + 0.15f), "Arc jitter must lob at least one jet clearly higher.");
                Assert.That(lobSpread, Is.GreaterThan(flatSpread), "Arc jitter must break the even vertical fan.");
            }
            finally
            {
                if (view) view.Stop();
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void BloodImpactView_PreservesLegacyTenParamSignature_LowIntensityCount_DenseBounds_AndZeroSpray()
        {
            var legacyPlay = typeof(BloodImpactView).GetMethod(
                "Play",
                new[]
                {
                    typeof(BloodVisualContext), typeof(bool), typeof(uint), typeof(Vector2), typeof(Vector2),
                    typeof(System.Func<float>), typeof(float), typeof(System.IDisposable),
                    typeof(BloodImpactStyle), typeof(bool),
                });
            Assert.That(legacyPlay, Is.Not.Null, "Legacy 10-parameter Play signature must remain intact for binary/reflection compatibility.");

            var template = new GameObject("ZE_CompatSprayTemplate");
            var ps = template.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            template.GetComponent<ParticleSystemRenderer>().renderMode = ParticleSystemRenderMode.Billboard;
            var host = new GameObject("ZE_CompatHitHost");
            var view = host.AddComponent<BloodImpactView>();
            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { TerrainMask = 0 };
            context.Resources.AuthoredSprayTemplate = ps;
            try
            {
                int ActiveDrops()
                {
                    int n = 0;
                    foreach (var filter in view.VisualRoot.GetComponentsInChildren<MeshFilter>())
                        if (filter.name == "Pixel player blood" && filter.gameObject.activeSelf) n++;
                    return n;
                }

                // I5: Legacy low-intensity 0.20f keeps legacy minDrops=6; compact mode drops to 4.
                view.Play(context, false, 91u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.20f, null, BloodImpactStyle.Viscous, false);
                Assert.That(ActiveDrops(), Is.EqualTo(6), "Legacy 10-param Play must preserve baseline minDrops=6 at intensity=0.20.");

                var compactTuning = new BloodImpactTuning(spawnWorldSplatter: false, sprayScale: 0f, compactLowIntensity: true);
                context.Resources.AuthoredSprayTemplate = null;
                // M8 (cold): Fresh Composite instance with sprayScale=0 succeeds cleanly without AuthoredSprayTemplate.
                var freshHost = new GameObject("ZE_FreshZeroSprayHost");
                var freshView = freshHost.AddComponent<BloodImpactView>();
                int prepareCalls = 0;
                context.PrepareAuthoredSpray = _ => prepareCalls++;
                try
                {
                    freshView.Play(context, false, 91u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.20f, null, BloodImpactStyle.Viscous, false, in compactTuning);
                    freshView.PrepareForRender();
                    freshView.Advance(0.05f);
                    Assert.That(prepareCalls, Is.Zero, "Cold zero-spray playback must not invoke PrepareAuthoredSpray.");
                    int freshDrops = 0;
                    foreach (var filter in freshView.VisualRoot.GetComponentsInChildren<MeshFilter>())
                        if (filter.name == "Pixel player blood" && filter.gameObject.activeSelf) freshDrops++;
                    Assert.That(freshDrops, Is.EqualTo(4), "Compact low-intensity tuning lowers 0.20 Viscous to 4 drops without requiring a spray template.");

                    // M8 (same-frame reuse): Positive spray followed immediately by sprayScale=0 must not trigger deferred prepare.
                    context.Resources.AuthoredSprayTemplate = ps;
                    freshView.Play(context, false, 91u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.50f, null, BloodImpactStyle.Viscous, false);
                    context.Resources.AuthoredSprayTemplate = null;
                    freshView.Play(context, false, 91u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.20f, null, BloodImpactStyle.Viscous, false, in compactTuning);
                    freshView.PrepareForRender();
                    freshView.Advance(0.05f);
                    Assert.That(prepareCalls, Is.Zero, "Same-frame reuse to zero spray must not invoke previous deferred PrepareAuthoredSpray.");
                }
                finally
                {
                    context.PrepareAuthoredSpray = null;
                    if (freshView) freshView.Stop();
                    Object.DestroyImmediate(freshHost);
                }

                // I6: All styles survive extreme & non-finite intensities without IndexOutOfRangeException.
                context.Resources.AuthoredSprayTemplate = ps;
                foreach (var style in new[] { BloodImpactStyle.Original, BloodImpactStyle.Dense, BloodImpactStyle.Viscous, BloodImpactStyle.Spatial })
                {
                    foreach (float intensity in new[] { 0f, 1f, 1.034f, 1.2f, 100f, float.NaN, float.PositiveInfinity })
                    {
                        view.Play(context, false, 91u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, intensity, null, style, false);
                        int drops = ActiveDrops();
                        int maxExpected = style == BloodImpactStyle.Dense ? 15 : style == BloodImpactStyle.Original ? 18 : 20;
                        Assert.That(drops, Is.InRange(6, maxExpected), $"style={style} intensity={intensity}");
                    }
                }
            }
            finally
            {
                if (view) view.Stop();
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void WallProbeFallback_HitsNarrowPillarWhenPrimaryRayMisses_AndMatchesPhysicsCutoff()
        {
            var room = new GameObject("ZE_NarrowWallRoom");
            // Offset pillar sits to the right of the primary probe target so center probe misses and fallback offset hits.
            var pillar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pillar.name = "ConcretePillar";
            pillar.transform.SetParent(room.transform, false);
            pillar.transform.position = new Vector3(1.90f, 1.8f, 8.0f);
            pillar.transform.localScale = new Vector3(0.90f, 4.5f, 0.3f);
            // Wall whose front face is at z=15.05 (> 15.00m maxDist) must be rejected even with a 3D collider.
            var beyondWall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            beyondWall.name = "FarBrickWall";
            beyondWall.transform.SetParent(room.transform, false);
            beyondWall.transform.position = new Vector3(-10f, 1.5f, 15.20f);
            beyondWall.transform.localScale = new Vector3(10f, 6f, 0.3f);
            var opaqueMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            pillar.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;
            beyondWall.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;
            Physics.SyncTransforms();

            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
                WallProbeMaxDistance = 15.0f,
                WallDepthFadeEnd = 18.0f,
                DeathWallSplatterCount = 1,
            };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                Assert.That(context.TryProbeBackdrop(new Vector3(-10f, 1.5f, 0f), 15.0f, out _), Is.False,
                    "Physics wall at z=15.05 must respect actor-relative 15.0m cutoff.");

                context.WallProbeFallbackOffsets = false;
                context.OnDeathBurst(new Vector3(0f, 1.0f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 19u);
                int withoutFallback = context.ActiveWallSplatters;
                context.ClearWorldSplatters();

                context.WallProbeFallbackOffsets = true;
                context.OnDeathBurst(new Vector3(0f, 1.0f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 19u);
                Assert.That(withoutFallback, Is.Zero, "Primary probe should miss the offset pillar when fallback is off.");
                Assert.That(context.ActiveWallSplatters, Is.EqualTo(1), "XY fallback offsets must catch the adjacent pillar.");
            }
            finally
            {
                Object.DestroyImmediate(opaqueMat);
                Object.DestroyImmediate(room);
            }
        }

        private sealed class ReentrantLease : System.IDisposable
        {
            public int Disposals;
            public System.Action OnDispose;
            public void Dispose() { Disposals++; OnDispose?.Invoke(); }
        }

        [Test]
        public void BloodBurstView_Finish_ReleasesLeaseOnceUnderReentrantStopAndReentrantPlay()
        {
            var host = new GameObject("ZE_ReentrantBurstHost");
            var view = host.AddComponent<BloodBurstView>();
            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { TerrainMask = 0 };
            try
            {
                // 1) Re-entrant Stop() inside Dispose() must dispose exactly once and keep ActiveBursts == 0.
                var lease1 = new ReentrantLease();
                lease1.OnDispose = () => view.Stop();
                view.Play(context, lease1, 11u, new Vector2(0.0625f, 0.0625f), Vector2.right);
                view.Stop();
                Assert.That(lease1.Disposals, Is.EqualTo(1));
                Assert.That(context.ActiveBursts, Is.Zero);

                // 2) Re-entrant Play(nextLease) inside Dispose() must preserve nextLease & active visuals, then dispose nextLease once on Stop().
                var lease2 = new ReentrantLease();
                var lease3 = new ReentrantLease();
                lease2.OnDispose = () => view.Play(context, lease3, 22u, new Vector2(0.0625f, 0.0625f), Vector2.left);
                view.Play(context, lease2, 12u, new Vector2(0.0625f, 0.0625f), Vector2.right);
                view.Stop();
                Assert.That(lease2.Disposals, Is.EqualTo(1));
                Assert.That(lease3.Disposals, Is.Zero, "Next lease started inside Dispose must remain active.");
                Assert.That(view.Playing, Is.True);
                Assert.That(context.ActiveBursts, Is.EqualTo(1));
                view.Stop();
                Assert.That(lease3.Disposals, Is.EqualTo(1));
                Assert.That(context.ActiveBursts, Is.Zero);

                // 3) Replacing Play(A) with Play(B) when A.Dispose() re-enters Play(C) must dispose A and B once, keep C active with ActiveBursts==1, and dispose C once on final Stop().
                var leaseA = new ReentrantLease();
                var leaseB = new ReentrantLease();
                var leaseC = new ReentrantLease();
                leaseA.OnDispose = () => view.Play(context, leaseC, 33u, new Vector2(0.0625f, 0.0625f), Vector2.left);
                view.Play(context, leaseA, 31u, new Vector2(0.0625f, 0.0625f), Vector2.right);
                view.Play(context, leaseB, 32u, new Vector2(0.0625f, 0.0625f), Vector2.right);
                Assert.That(leaseA.Disposals, Is.EqualTo(1));
                Assert.That(leaseB.Disposals, Is.EqualTo(1), "Superseded outer Play(B) lease must be disposed once.");
                Assert.That(leaseC.Disposals, Is.Zero, "Re-entrant Play(C) lease must stay owned.");
                Assert.That(view.Playing, Is.True);
                Assert.That(context.ActiveBursts, Is.EqualTo(1), "ActiveBursts must not double-count on replacement re-entrancy.");
                view.Stop();
                Assert.That(leaseC.Disposals, Is.EqualTo(1));
                Assert.That(context.ActiveBursts, Is.Zero);

                // 4) Sibling BloodImpactView replacement re-entrancy must also dispose A and B once and retain C until Stop().
                var impactHost = new GameObject("ZE_ReentrantImpactHost");
                var impact = impactHost.AddComponent<BloodImpactView>();
                try
                {
                    var impA = new ReentrantLease();
                    var impB = new ReentrantLease();
                    var impC = new ReentrantLease();
                    var tuning = new BloodImpactTuning(spawnWorldSplatter: false, sprayScale: 0f);
                    impA.OnDispose = () => impact.Play(context, false, 43u, new Vector2(0.0625f, 0.0625f), Vector2.left, () => 0f, 0.4f, impC, BloodImpactStyle.Original, false, in tuning);
                    impact.Play(context, false, 41u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.4f, impA, BloodImpactStyle.Original, false, in tuning);
                    impact.Play(context, false, 42u, new Vector2(0.0625f, 0.0625f), Vector2.right, () => 0f, 0.4f, impB, BloodImpactStyle.Original, false, in tuning);
                    Assert.That(impA.Disposals, Is.EqualTo(1));
                    Assert.That(impB.Disposals, Is.EqualTo(1));
                    Assert.That(impC.Disposals, Is.Zero);
                    Assert.That(impact.Playing, Is.True);
                    impact.Stop();
                    Assert.That(impC.Disposals, Is.EqualTo(1));
                }
                finally
                {
                    if (impact) impact.Stop();
                    Object.DestroyImmediate(impactHost);
                }
            }
            finally
            {
                if (view) view.Stop();
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void Pixel16Shader_SurfaceQueries_ZeroLegacyDeathWalls_AndFloorWetness_WorkCleanly()
        {
            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load());
            Assert.That(context.Resources.Pixel16Shader, Is.Not.Null, "BloodVisualResourcesLoader must load PixelBlood16 shader.");
            Assert.That(context.Resources.Pixel16Shader.isSupported, Is.True);
            Assert.That(context.Resources.Pixel16Shader.renderQueue, Is.InRange(2501, 2999),
                "PixelBlood16 wall decals must render after opaque walls/AlphaTest entities and strictly before Queue=3000 transparent entities/VFX.");
            Assert.That(context.Resources.DecalShader.renderQueue, Is.InRange(2501, 2999),
                "BloodDecal world splatters must render after opaque geometry and strictly before Queue=3000 transparent entities/VFX.");

            var room = new GameObject("ZE_Stage2BloodQueryRoom");
            var farWall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            farWall.name = "FarBackdropWall";
            farWall.transform.SetParent(room.transform, false);
            farWall.transform.position = new Vector3(1.2f, 1.5f, 12.5f);
            farWall.transform.localScale = new Vector3(8f, 6f, 0.4f);

            var floor = new GameObject("FloorCollider2D");
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            var floorCol = floor.AddComponent<BoxCollider2D>();
            floorCol.size = new Vector2(20f, 1f);

            try
            {
                context.ResidueParent = room.transform;
                context.TerrainMask = ~0;
                context.ExcludedWallMask = 0;
                context.WallProbeMaxDistance = 15f;
                context.WallProbeFallbackOffsets = true;
                context.DeathWallSplatterCount = 0;
                context.FloorDepthSpread = 0.9f;
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);

                // 1) DeathWallSplatterCount == 0 skips procedural wall decals while keeping floor puddles.
                context.OnDeathBurst(new Vector3(0f, 0.8f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 501u);
                Assert.That(context.ActiveWallSplatters, Is.Zero, "DeathWallSplatterCount=0 must skip legacy procedural wall decals.");
                Assert.That(context.ActiveFloorPuddles, Is.GreaterThanOrEqualTo(1), "Floor puddles must still spawn when legacy wall decals are delegated.");

                // 2) Floor blood proximity query detects active floor puddles and rejects distant spots.
                Assert.That(context.HasFloorBloodNear(new Vector2(0.3f, 0f), 0.45f), Is.True);
                Assert.That(context.HasFloorBloodNear(new Vector2(8.5f, 0f), 0.25f), Is.False);

                // 3) Unified wall/backdrop surface queries find the 12.5m wall and reject open air.
                bool foundWall = context.TryProbeWallSurface(new Vector3(0f, 1.0f, 0f), Vector2.right, 15f, true,
                    out var hitPoint, out var hitNormal, out _, out var clipRect);
                Assert.That(foundWall, Is.True);
                Assert.That(hitPoint.z, Is.InRange(12.0f, 12.6f));
                Assert.That(hitNormal.z, Is.LessThan(-0.5f));
                Assert.That(clipRect.z - clipRect.x, Is.GreaterThan(4f));

                bool foundOpen = context.TryProbeBackdropSurface(new Vector3(18f, 1.0f, 0f), 15f, out _, out _, out _, out _);
                Assert.That(foundOpen, Is.False);

                // 4) ClearScope clears floor puddles so wetness immediately returns false.
                context.ClearScope();
                Assert.That(context.HasFloorBloodNear(new Vector2(0.3f, 0f), 0.45f), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }
    }
}
