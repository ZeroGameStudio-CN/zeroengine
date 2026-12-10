using System;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BodyVisualHd2DTests
    {
        private Texture2D texture;
        private Sprite sprite;

        [SetUp]
        public void SetUp()
        {
            texture = new Texture2D(16, 24, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var pixels = new Color32[16 * 24];
            for (int y = 2; y < 22; y++)
                for (int x = 3; x < 13; x++)
                    pixels[y * 16 + x] = new Color32(255, 255, 255, 255);
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            sprite = Sprite.Create(texture, new Rect(0, 0, 16, 24), new Vector2(0.5f, 0f), 16f);
        }

        [TearDown]
        public void TearDown()
        {
            if (sprite) UnityEngine.Object.DestroyImmediate(sprite);
            if (texture) UnityEngine.Object.DestroyImmediate(texture);
        }

        [Test]
        public void ResourcesLoader_PopulatesCompleteSevenShaderBundle()
        {
            var res = BodyVisualResourcesLoader.Load();
            Assert.That(res.Body, Is.Not.Null);
            Assert.That(res.Surface, Is.Not.Null);
            Assert.That(res.Specks, Is.Not.Null);
            Assert.That(res.VisibleStatus, Is.Not.Null);
            Assert.That(res.MaskReduction, Is.Not.Null);
            Assert.That(res.BleedSurface, Is.Not.Null);
            Assert.That(res.BleedWorldDrops, Is.Not.Null);
        }

        [Test]
        public void BodyVisualHost_AutoWiresVisibleStatusBounds_AndBleedWorldDrops_ZeroGlue()
        {
            var root = new GameObject("HD2DAutoHost");
            var sr = root.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            var source = root.AddComponent<RenderPoseSource>();
            source.Configure(sr);
            float clock = 0f;

            bool floorHit = false;
            bool Probe3D(Vector3 originPos, out BleedWorldDrops.GroundSurface3D surf)
            {
                floorHit = true;
                surf = new BleedWorldDrops.GroundSurface3D(new Vector3(originPos.x, 0f, originPos.z), Vector3.up);
                return true;
            }

            var host = new BodyVisualHost(root.transform, () => sr, _ => source, () => clock, BodyVisualResourcesLoader.Load());
            try
            {
                host.ConfigureTerrain3D(customFloorProbe: Probe3D, overlayDepthOffset: 0.02f);

                var weak = host.Play(BodyVisualSettings.For(BodyVisualKind.Weakened));
                var res = host.Play(BodyVisualSettings.For(BodyVisualKind.Resonating));
                var bleed = host.Play(BodyVisualSettings.For(BodyVisualKind.Bleeding));
                Assert.That(weak, Is.Not.Null);
                Assert.That(res, Is.Not.Null);
                Assert.That(bleed, Is.Not.Null);

                // Verify BodyVisibleStatus + GPU BodyVisibleBounds auto-bound
                var visibleStatusShader = BodyVisualResourcesLoader.LoadVisibleStatus();
                bool foundVisibleStatus = false;
                bool foundBoundExtent = false;
                for (int i = 0; i < root.transform.childCount; i++)
                {
                    if (!root.transform.GetChild(i).TryGetComponent<Renderer>(out var childRend)) continue;
                    var mat = childRend.sharedMaterial;
                    if (!mat || mat.shader != visibleStatusShader) continue;
                    foundVisibleStatus = true;
                    var tex = mat.GetTexture("_BodyVisibleBoundsTex");
                    if (tex is RenderTexture rt && rt.width == 1 && rt.height == 1 && rt.IsCreated())
                        foundBoundExtent = true;
                }
                Assert.That(foundVisibleStatus, Is.True, "BodyVisualHost must automatically select BodyVisibleStatus for Weakened/Resonating.");
                Assert.That(foundBoundExtent, Is.True, "BodyVisualHost must automatically compute and bind 1x1 GPU _BodyVisibleBoundsTex.");

                // Advance clock to trigger onset drops + 3D floor landing stains
                for (int step = 0; step < 30; step++)
                {
                    clock += 0.04f;
                    host.Advance();
                }

                Assert.That(floorHit, Is.True, "BodyVisualHost must invoke configured 3D FloorProbe3D for BleedWorldDrops.");
                Assert.That(host.HasPendingTail, Is.True, "Active bleed drops/stains or visible bounds must report HasPendingTail.");
            }
            finally
            {
                host.Dispose();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [TestCase(45f)]
        [TestCase(90f)]
        public void RotatedHd2DBillboard_PreservesFullSilhouetteAndAtmosphereAlignment_WithDepthOffset(float yawDegrees)
        {
            var root = new GameObject("HD2DActorRoot");
            root.transform.position = new Vector3(5f, 0f, 12f);
            var billboard = new GameObject("PixelCharacterBillboard");
            billboard.transform.SetParent(root.transform, false);
            billboard.transform.localRotation = Quaternion.Euler(0f, yawDegrees, 0f);
            var sr = billboard.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            var source = root.AddComponent<RenderPoseSource>();
            source.Configure(sr);
            float clock = 0f;

            var host = new BodyVisualHost(root.transform, () => sr, _ => source, () => clock, BodyVisualResourcesLoader.Load());
            try
            {
                const float depthBias = 0.02f;
                host.SetDepthOffset(depthBias);
                var lease = host.Play(BodyVisualSettings.For(BodyVisualKind.Weakened));
                Assert.That(lease, Is.Not.Null);
                clock = 0.1f;
                host.Advance();

                Transform atmTransform = null;
                Transform styleTransform = null;
                for (int i = 0; i < root.transform.childCount; i++)
                {
                    var child = root.transform.GetChild(i);
                    if (child.name == "BodyVisualAtmosphere") atmTransform = child;
                    else if (child.name == "BodyVisual_Weakened") styleTransform = child;
                }

                Assert.That(atmTransform, Is.Not.Null, "Expected atmosphere quad.");
                Assert.That(styleTransform, Is.Not.Null, "Expected style overlay root.");

                // 1) Atmosphere forward must align with the rotated billboard plane (not stay stuck on world +Z)
                float forwardDot = Vector3.Dot(atmTransform.forward.normalized, billboard.transform.forward.normalized);
                Assert.That(forwardDot, Is.GreaterThan(0.999f),
                    $"Atmosphere quad must rotate with HD-2D billboard at yaw={yawDegrees} (got dot={forwardDot:F4}).");

                // 2) Bounds must NOT collapse along X even at yaw=90
                var atmMat = atmTransform.GetComponent<Renderer>().sharedMaterial;
                Vector4 bounds = atmMat.GetVector("_BodyBounds");
                float measuredWidth = 1f / Mathf.Max(bounds.z, 1e-5f);
                Assert.That(measuredWidth, Is.GreaterThan(0.8f),
                    $"Rotated billboard silhouette width must not collapse at yaw={yawDegrees} (got {measuredWidth:F4}).");

                // 3) Depth offset shifts both style and atmosphere toward camera (-billboard.forward)
                Vector3 fwd = billboard.transform.forward.normalized;
                float styleDepth = Vector3.Dot(styleTransform.position - root.transform.position, -fwd);
                Assert.That(styleDepth, Is.GreaterThanOrEqualTo(depthBias * 0.9f),
                    $"Style overlay must offset toward camera by depthOffset (got {styleDepth:F5}).");
            }
            finally
            {
                host.Dispose();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void BleedWorldDrops_Billboard3D_LandsFlatPuddlesOn3DGround_AtRotatedYaw()
        {
            var shader = BodyVisualResourcesLoader.LoadBleedWorldDrops();
            Assert.That(shader && shader.isSupported, Is.True);

            var root = new GameObject("HD2DBleedHost");
            root.transform.position = new Vector3(4f, 0f, 9f);
            const float floorY = 0f;
            Vector3 planeRight = Quaternion.Euler(0f, 90f, 0f) * Vector3.right; // world -Z!

            bool ProbeFloor3D(Vector3 pos, out BleedWorldDrops.GroundSurface3D surf)
            {
                surf = new BleedWorldDrops.GroundSurface3D(new Vector3(pos.x, floorY, pos.z), Vector3.up);
                return true;
            }

            using var drops = new BleedWorldDrops(root.transform, shader, BleedWorldDrops.WorldSpaceMode.Billboard3D, ProbeFloor3D);
            try
            {
                var sites = new System.Collections.Generic.List<BleedWorldDrops.WoundSite3D>();
                Vector3 torso = new(4f, 0.8f, 9f);
                BleedWorldDrops.BuildCanonicalWoundSites3D(torso, planeRight, 0.30f, floorY, 1.5f, 1f, sites);
                Assert.That(sites.Count, Is.EqualTo(3));

                // Wound sites must spread along Z (planeRight) rather than collapsing onto world X
                float zSpread = Mathf.Abs(sites[0].Position.z - sites[1].Position.z);
                Assert.That(zSpread, Is.GreaterThan(0.1f), "3D wound sites must spread along billboard planeRight.");

                for (int i = 0; i < 40; i++)
                    drops.Advance3D(i * 0.03f, 0.03f, torso, planeRight, 0.30f, floorY, 1.5f, true, 1f, 0.8f, sites);

                Assert.That(drops.ActiveStainCount, Is.GreaterThan(0), "3D drops must land and form 3D ground puddles.");
                Vector3 stainPos = drops.GetStainWorldPosition3D(0);
                Assert.That(stainPos.y, Is.EqualTo(floorY).Within(0.02f));
                Assert.That(Mathf.Abs(stainPos.z - 9f), Is.LessThan(2.5f), "3D puddle must anchor near actor's world Z.");

                // Verify mesh contains kind=3 flat 3D puddle vertices lying horizontally above floorY
                var metas = new System.Collections.Generic.List<Vector4>();
                var verts = new System.Collections.Generic.List<Vector3>();
                drops.Mesh.GetUVs(1, metas);
                drops.Mesh.GetVertices(verts);
                bool foundFlat3DPuddle = false;
                for (int i = 0; i + 3 < metas.Count; i += 4)
                {
                    if (metas[i].x < 2.5f) continue;
                    foundFlat3DPuddle = true;
                    Vector3 w0 = root.transform.TransformPoint(verts[i]);
                    Vector3 w3 = root.transform.TransformPoint(verts[i + 3]);
                    Assert.That(Mathf.Abs(w0.y - w3.y), Is.LessThan(0.002f), "3D flat ground puddle quad must lie horizontally on floor.");
                    Assert.That(w0.y, Is.GreaterThan(floorY + 0.005f), "3D puddle must sit slightly above floor to prevent Z-fighting.");
                    break;
                }
                Assert.That(foundFlat3DPuddle, Is.True, "Expected kind=3 flat 3D puddle quads in mesh.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void IceShellFragments_Capture3D_ShattersRotatedHd2DBillboard_WithoutCollapsing()
        {
            var shader = BodyVisualResourcesLoader.LoadIceFragments();
            Assert.That(shader && shader.isSupported, Is.True);

            var root = new GameObject("HD2DIceRoot");
            root.transform.position = new Vector3(3f, 0f, 7f);
            var billboard = new GameObject("RotatedIceBillboard");
            billboard.transform.SetParent(root.transform, false);
            billboard.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
            var sr = billboard.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;

            var shellObj = new GameObject("IceShellOut");
            shellObj.transform.SetParent(root.transform, false);
            var mf = shellObj.AddComponent<MeshFilter>();
            var mr = shellObj.AddComponent<MeshRenderer>();
            var mat = new Material(shader);
            mr.sharedMaterial = mat;

            bool probed3D = false;
            bool Probe3D(Vector3 pos, out IceShellFragments.GroundSurface3D surf)
            {
                probed3D = true;
                surf = new IceShellFragments.GroundSurface3D(new Vector3(pos.x, 0f, pos.z), Vector3.up);
                return true;
            }

            using var shell = new IceShellFragments(mf, mr);
            try
            {
                bool ok = shell.Capture3D(sr, 16, 1.5f, new Vector3(3f, 0.7f, 7f), Probe3D, null, groundLinger: true, depthOffset: 0.015f);
                Assert.That(ok, Is.True, "Capture3D must succeed on a 90-degree Y-rotated HD-2D billboard.");
                Assert.That(probed3D, Is.True, "Capture3D must query FloorProbe3D.");
                Assert.That(shell.PieceCount, Is.InRange(4, IceShellFragments.MaximumPieces));

                shell.Step(0.35f);
                var bounds = mr.bounds;
                Assert.That(bounds.size.z, Is.GreaterThan(0.5f),
                    $"Shattered fragments of a 90-degree billboard must spread along billboard plane (world Z), got size={bounds.size}.");
                Assert.That(bounds.min.y, Is.GreaterThanOrEqualTo(-0.05f),
                    "Fragments must stay supported by the 3D ground plane.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
