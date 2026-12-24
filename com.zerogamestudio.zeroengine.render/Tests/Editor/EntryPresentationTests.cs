using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render;
using ZeroEngine.Render.Entry;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class EntryPresentationTests
    {
        private readonly List<Object> created = new();

        private T Track<T>(T value) where T : Object
        {
            if (value) created.Add(value);
            return value;
        }

        [TearDown]
        public void TearDown()
        {
            SpriteEntryFragments.ResetGeometryCache();
            MeshPoseProjection.ClearPersistentCache();
            MeshEntryReconstruction.ClearPersistentCache();
            EntryGridShardView.ResetSharedMeshes();
            for (int i = created.Count - 1; i >= 0; i--)
                if (created[i]) Object.DestroyImmediate(created[i]);
            created.Clear();
        }

        private Sprite CreateSprite(int size = 16)
        {
            var tex = Track(new Texture2D(size, size, TextureFormat.RGBA32, false));
            var pixels = new Color32[size * size];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(220, 40, 60, 255);
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return Track(Sprite.Create(tex, new Rect(0f, 0f, size, size), Vector2.one * 0.5f, 16f, 0, SpriteMeshType.FullRect));
        }

        private Shader CreateSyntheticEntryShader()
        {
            const string code = @"
Shader ""Hidden/ZeroEngine/Tests/SyntheticEntry""
{
    Properties
    {
        _MainTex (""Tex"", 2D) = ""white"" {}
        _EntryMode (""Entry Mode"", Float) = 1
        _ReconstructStyle (""Style"", Float) = 1
        _FlowGather (""Flow Gather"", Float) = 1
        _FlowCraft (""Flow Craft"", Float) = 0
        _FlowTiming (""Flow Timing"", Vector) = (0.42, 0.39, 0.05, 0.12)
        _GatherChunks (""Chunks"", Float) = 0
        _GatherProgress (""Progress"", Float) = 0
        _GatherSeconds (""Seconds"", Float) = 0.56
        _BodyRevealAt (""Body Reveal At"", Float) = 0.365
        _EntrySettleAt (""Settle At"", Float) = 0.90
        _EntryGridTiming (""Grid Timing"", Vector) = (0.16, 0.68, 0.14, 0.12)
        _GridStyle (""Grid Style"", Float) = 1
        _GridCondense (""Grid Condense"", Float) = 0
        _GridSettleFlash (""Grid Settle Flash"", Float) = 0
        _GridSparkle (""Grid Sparkle"", Float) = 0
        _GridBoss (""Grid Boss"", Float) = 0
        _GatherGpuProjection (""Gpu"", Float) = 0
        _VisualPaletteMode (""Palette Mode"", Float) = 0
        _VisualPaletteInk (""Palette Ink"", Vector) = (0.2, 0.22, 0.25, 1)
    }
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include ""UnityCG.cginc""
            struct v2f { float4 pos : SV_POSITION; };
            v2f vert(float4 v : POSITION) { v2f o; o.pos = UnityObjectToClipPos(v); return o; }
            fixed4 frag(v2f i) : SV_Target { return fixed4(1, 0, 0, 1); }
            ENDCG
        }
    }
}";
            return Track(UnityEditor.ShaderUtil.CreateShaderAsset(code, false));
        }

        private sealed class FakeHost : ISpriteEntryFragmentHost
        {
            public SpriteEntryFragments RetainedEntryFragments { get; set; }
        }

        [Test]
        public void EntryPresentationShaderIds_ReadsOverlayAndOpaqueShellContractsFromMaterial()
        {
            var shader = CreateSyntheticEntryShader();
            var mat = Track(new Material(shader));

            Assert.That(EntryPresentationShaderIds.SupportsFragments(mat), Is.True);
            Assert.That(EntryPresentationShaderIds.ReadEntryMode(mat), Is.EqualTo(EntryPresentationShaderIds.ModeOverlaySlashRift));
            Assert.That(EntryPresentationShaderIds.UsesFastBodyReveal(mat), Is.True);
            Assert.That(EntryPresentationShaderIds.ReadBodyRevealAt(mat), Is.EqualTo(0.365f).Within(0.0001f));
            Assert.That(EntryPresentationShaderIds.ReadSettleAt(mat), Is.EqualTo(0.90f).Within(0.0001f));
            Assert.That(EntryPresentationShaderIds.ReadDuration(mat), Is.EqualTo(0.56f).Within(0.0001f));

            mat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeOpaqueShellSlashRift);
            mat.SetFloat(EntryPresentationShaderIds.BodyRevealAt, 0.62f);
            mat.SetFloat(EntryPresentationShaderIds.EntrySettleAt, 0.95f);
            Assert.That(EntryPresentationShaderIds.ReadEntryMode(mat), Is.EqualTo(EntryPresentationShaderIds.ModeOpaqueShellSlashRift));
            Assert.That(EntryPresentationShaderIds.ReadBodyRevealAt(mat), Is.EqualTo(0.62f).Within(0.0001f));
            Assert.That(EntryPresentationShaderIds.ReadSettleAt(mat), Is.EqualTo(0.95f).Within(0.0001f));

            mat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            Assert.That(EntryPresentationShaderIds.UsesFastBodyReveal(mat), Is.False);
        }

        [Test]
        public void SpriteEntryFragments_FastRevealRevealsOriginalSpriteAtMaterialThresholdWithForegroundDepthAndPalette()
        {
            var shader = CreateSyntheticEntryShader();
            var entryMat = Track(new Material(shader));
            entryMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeOverlaySlashRift);
            entryMat.SetFloat(EntryPresentationShaderIds.BodyRevealAt, 0.365f);
            entryMat.SetFloat(EntryPresentationShaderIds.EntrySettleAt, 0.90f);

            var bodyMat = Track(new Material(Shader.Find("Sprites/Default")));
            var go = Track(new GameObject("SpriteHost"));
            var sr = go.AddComponent<SpriteRenderer>();
            var originalSprite = CreateSprite();
            sr.sprite = originalSprite;
            sr.sharedMaterial = bodyMat;
            sr.sortingOrder = 10;

            using var fragments = SpriteEntryFragments.TryCreate(sr, entryMat, bodyMat);
            Assert.That(fragments, Is.Not.Null);
            Assert.That(fragments.UsesFastBodyReveal, Is.True);
            Assert.That(fragments.BodyRevealAt, Is.EqualTo(0.365f).Within(0.0001f));
            Assert.That(fragments.FragmentRenderer.sortingOrder, Is.EqualTo(11));

            fragments.SetDepthOffset(-0.08f);
            var palette = new VisualPalette(true, new Color(0.2f, 0.22f, 0.25f, 1f));
            fragments.Apply(0.20f, palette);

            Assert.That(fragments.NativeBodyRenderer.enabled, Is.False);
            Assert.That(fragments.FragmentRenderer.transform.localPosition.z, Is.EqualTo(-0.08f).Within(0.0001f));

            var block = new MaterialPropertyBlock();
            fragments.FragmentRenderer.GetPropertyBlock(block);
            Assert.That(block.GetFloat("_VisualPaletteMode"), Is.EqualTo(1f).Within(0.0001f));

            fragments.Apply(0.37f, palette);
            Assert.That(fragments.NativeBodyRenderer.enabled, Is.True);
            Assert.That(fragments.NativeBodyRenderer.sprite, Is.SameAs(originalSprite));
            Assert.That(fragments.BodySettled(0.89f), Is.False);
            Assert.That(fragments.BodySettled(0.90f), Is.True);
        }

        [Test]
        public void SpriteEntryFragments_PrepareInstanceRetainsAndReusesAcrossHostLifecycle()
        {
            var shader = CreateSyntheticEntryShader();
            var entryMat = Track(new Material(shader));
            var bodyMat = Track(new Material(Shader.Find("Sprites/Default")));

            var go = Track(new GameObject("PooledSpriteHost"));
            go.SetActive(false);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = CreateSprite();
            sr.sharedMaterial = bodyMat;

            var host = new FakeHost();
            Assert.That(SpriteEntryFragments.PrepareInstance(sr, entryMat, host), Is.True);
            Assert.That(host.RetainedEntryFragments, Is.Not.Null);
            var prepared = host.RetainedEntryFragments;

            go.SetActive(true);
            var rented = SpriteEntryFragments.TryCreate(sr, entryMat, bodyMat, host);
            Assert.That(rented, Is.SameAs(prepared));
            rented.Dispose();
            Assert.That(host.RetainedEntryFragments, Is.SameAs(prepared));
            Assert.That(prepared.IsInactiveOwnedRenderer(prepared.FragmentRenderer), Is.True);
        }

        [Test]
        public void SpriteEntryFragments_ReleaseRetainedDestroysParkedViewsAndAllowsRepeatedPrepare()
        {
            var shader = CreateSyntheticEntryShader();
            var entryMat = Track(new Material(shader));
            entryMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            var bodyMat = Track(new Material(Shader.Find("Sprites/Default")));

            var go = Track(new GameObject("RepeatablePooledHost"));
            go.SetActive(false);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = CreateSprite();
            sr.sharedMaterial = bodyMat;

            var host = new FakeHost();
            Assert.That(SpriteEntryFragments.PrepareInstance(sr, entryMat, host), Is.True);
            var first = host.RetainedEntryFragments;
            Assert.That(first, Is.Not.Null);
            var firstFrag = first.FragmentRenderer;
            var firstBody = first.NativeBodyRenderer;
            var firstNativeSprite = firstBody.sprite;
            Assert.That(firstFrag, Is.Not.Null);
            Assert.That(firstBody, Is.Not.Null);
            Assert.That(firstNativeSprite, Is.Not.SameAs(sr.sprite));

            first.ReleaseRetained();
            first.ReleaseRetained(); // Idempotent
            Assert.That(host.RetainedEntryFragments, Is.Null);
            Assert.That(firstFrag == null, Is.True, "Hidden fragment view must be destroyed immediately on ReleaseRetained.");
            Assert.That(firstBody == null, Is.True, "Hidden native body view must be destroyed immediately on ReleaseRetained.");
            Assert.That(firstNativeSprite == null, Is.True, "Cloned native sprite must be destroyed immediately on ReleaseRetained.");

            Assert.That(SpriteEntryFragments.PrepareInstance(sr, entryMat, host), Is.True);
            var second = host.RetainedEntryFragments;
            Assert.That(second, Is.Not.Null);
            Assert.That(second, Is.Not.SameAs(first));
            second.ReleaseRetained();
            Assert.That(host.RetainedEntryFragments, Is.Null);
        }

        [Test]
        public void SpriteEntryFragments_NeverActivatedDestroyedHostIsPrunedCleanly()
        {
            var shader = CreateSyntheticEntryShader();
            var entryMat = Track(new Material(shader));
            entryMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            var bodyMat = Track(new Material(Shader.Find("Sprites/Default")));

            var go = new GameObject("NeverActivatedPooledHost");
            go.SetActive(false);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = CreateSprite();
            sr.sharedMaterial = bodyMat;

            var host = new FakeHost();
            Assert.That(SpriteEntryFragments.PrepareInstance(sr, entryMat, host), Is.True);
            var prepared = host.RetainedEntryFragments;
            var clonedSprite = prepared.NativeBodyRenderer.sprite;
            Assert.That(clonedSprite, Is.Not.SameAs(sr.sprite));

            Object.DestroyImmediate(go); // Never activated -> Unity does not invoke OnDestroy on MonoBehaviours.
            int pruned = SpriteEntryFragments.PruneDestroyedPrepared();
            Assert.That(pruned, Is.GreaterThanOrEqualTo(1));
            Assert.That(host.RetainedEntryFragments, Is.Null);
            Assert.That(clonedSprite == null, Is.True, "Cloned native sprite of never-activated destroyed host must be freed.");
        }

        [Test]
        public void SpriteEntryFragments_ReusedCacheResetsVisualPaletteToDefaultWithoutResidue()
        {
            var shader = CreateSyntheticEntryShader();
            var entryMat = Track(new Material(shader));
            var bodyMat = Track(new Material(Shader.Find("Sprites/Default")));

            var go = Track(new GameObject("PaletteReuseHost"));
            go.SetActive(false);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = CreateSprite();
            sr.sharedMaterial = bodyMat;

            var host = new FakeHost();
            Assert.That(SpriteEntryFragments.PrepareInstance(sr, entryMat, host), Is.True);
            go.SetActive(true);

            var block = new MaterialPropertyBlock();
            using (var first = SpriteEntryFragments.TryCreate(sr, entryMat, bodyMat, host))
            {
                first.Apply(0.25f, new VisualPalette(true, new Color(0.15f, 0.17f, 0.2f, 1f)));
                first.FragmentRenderer.GetPropertyBlock(block);
                Assert.That(block.GetFloat("_VisualPaletteMode"), Is.EqualTo(1f).Within(0.0001f));
            }

            using (var second = SpriteEntryFragments.TryCreate(sr, entryMat, bodyMat, host))
            {
                Assert.That(second, Is.SameAs(host.RetainedEntryFragments));
                second.Apply(0.25f, default);
                second.FragmentRenderer.GetPropertyBlock(block);
                Assert.That(block.GetFloat("_VisualPaletteMode"), Is.EqualTo(0f).Within(0.0001f));
            }
        }

        [Test]
        public void MeshEntryReconstruction_FastRevealSkipsCellCuttingAndRevealsOriginalMeshAtConfiguredThreshold()
        {
            var go = Track(new GameObject("MeshHost"));
            var filter = go.AddComponent<MeshFilter>();
            var mesh = Track(new Mesh());
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f)
            };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = Track(new Material(Shader.Find("Sprites/Default")));

            using var recon = MeshEntryReconstruction.TryCreate(renderer, prepareCellCut: false);
            Assert.That(recon, Is.Not.Null);
            Assert.That(recon.CellCount, Is.EqualTo(0), "Fast-reveal mode must skip triangle cell-cutting.");

            recon.Apply(0.30f, style: 1, fastReveal: true, revealAt: 0.365f);
            Assert.That(recon.Renderer.enabled, Is.False);

            recon.Apply(0.37f, style: 1, fastReveal: true, revealAt: 0.365f);
            Assert.That(recon.Renderer.enabled, Is.True);
            Assert.That(recon.BodySettled, Is.True);
            Assert.That(recon.Renderer.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
        }

        [Test]
        public void MeshPoseProjection_IsolatesAndRestoresGlobalFogAndProjectionParameters()
        {
            var go = Track(new GameObject("FoggedMeshHost"));
            var filter = go.AddComponent<MeshFilter>();
            var mesh = Track(new Mesh());
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, -0.2f),
                new Vector3(0.5f, -0.5f, 0.2f),
                new Vector3(0.5f, 0.5f, 0.2f),
                new Vector3(-0.5f, 0.5f, -0.2f)
            };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = Track(new Material(Shader.Find("Sprites/Default")));

            var fogLinear = GlobalKeyword.Create("FOG_LINEAR");
            bool prevFog = Shader.IsKeywordEnabled(fogLinear);
            int projId = Shader.PropertyToID("_ProjectionParams");
            int orthoId = Shader.PropertyToID("unity_OrthoParams");
            var prevProj = Shader.GetGlobalVector(projId);
            var prevOrtho = Shader.GetGlobalVector(orthoId);
            var sentinelProj = new Vector4(1f, 0.3f, 999f, 1f / 999f);
            var sentinelOrtho = new Vector4(12f, 7f, 0f, 1f);

            try
            {
                Shader.EnableKeyword(fogLinear);
                Shader.SetGlobalVector(projId, sentinelProj);
                Shader.SetGlobalVector(orthoId, sentinelOrtho);

                var presentationMat = Track(new Material(Shader.Find("Sprites/Default")));
                using var projection = new MeshPoseProjection(renderer, presentationMat);
                Assert.That(projection.Capture(), Is.True);
                Assert.That(Vector3.Distance(projection.Renderer.transform.position, projection.WorldBounds.center), Is.LessThan(0.001f));
                Assert.That(projection.ComputeForegroundDepthOffset(0.02f), Is.LessThan(-0.21f));

                Assert.That(Shader.IsKeywordEnabled(fogLinear), Is.True, "Global FOG_LINEAR keyword must be restored after capture.");
                Assert.That(Shader.GetGlobalVector(projId), Is.EqualTo(sentinelProj));
                Assert.That(Shader.GetGlobalVector(orthoId), Is.EqualTo(sentinelOrtho));
            }
            finally
            {
                if (prevFog) Shader.EnableKeyword(fogLinear);
                else Shader.DisableKeyword(fogLinear);
                Shader.SetGlobalVector(projId, prevProj);
                Shader.SetGlobalVector(orthoId, prevOrtho);
            }
        }

        [Test]
        public void EntryPresentationShaderIds_ReadsFlowCraftAndTimingContract()
        {
            var shader = CreateSyntheticEntryShader();
            var mat = Track(new Material(shader));

            Assert.That(EntryPresentationShaderIds.UsesFlowCraft(mat), Is.False);
            Assert.That(EntryPresentationShaderIds.ReadFlowTiming(mat), Is.EqualTo(EntryPresentationShaderIds.DefaultLegacyFlowTiming));

            mat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            mat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);
            mat.SetVector(EntryPresentationShaderIds.FlowTiming, EntryPresentationShaderIds.DefaultFlowCraftTiming);

            Assert.That(EntryPresentationShaderIds.UsesFlowCraft(mat), Is.True);
            Assert.That(EntryPresentationShaderIds.UsesFastBodyReveal(mat), Is.False);
            Assert.That(EntryPresentationShaderIds.ReadFlowTiming(mat), Is.EqualTo(EntryPresentationShaderIds.DefaultFlowCraftTiming));

            float arrival = EntryPresentationShaderIds.ComputeFlowArrival(0f, 0f, EntryPresentationShaderIds.DefaultFlowCraftTiming);
            Assert.That(arrival, Is.EqualTo(0.22f).Within(0.0001f));
            float launch = EntryPresentationShaderIds.ComputeFlowLaunch(arrival, 0f, 0.1f, 0.2f, true, EntryPresentationShaderIds.DefaultFlowCraftTiming);
            Assert.That(launch, Is.LessThan(arrival));
        }

        [Test]
        public void MeshEntryReconstruction_TwoStreamPartialUploadMatchesExactFormulaForwardBackwardAndCustomTiming()
        {
            var go = Track(new GameObject("StreamedMeshHost"));
            var filter = go.AddComponent<MeshFilter>();
            var mesh = Track(new Mesh());
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f)
            };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.tangents = new[] { new Vector4(1, 0, 0, -1), new Vector4(1, 0, 0, -1), new Vector4(1, 0, 0, -1), new Vector4(1, 0, 0, -1) };
            mesh.colors = new[] { Color.red, Color.green, Color.blue, Color.white };
            mesh.SetUVs(0, new List<Vector4> { new(0, 0, 1, 2), new(0, 1, 1, 2), new(1, 1, 1, 2), new(1, 0, 1, 2) });
            mesh.SetUVs(3, new List<Vector4> { new(0, 0, 3, 5), new(0, 1, 3, 5), new(1, 1, 3, 5), new(1, 0, 3, 5) });
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 0, 2, 3 }, 1);
            mesh.RecalculateBounds();
            filter.sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = Track(new Material(Shader.Find("Sprites/Default")));

            var timing = EntryPresentationShaderIds.DefaultFlowCraftTiming;
            using var recon = MeshEntryReconstruction.TryCreate(renderer, prepareCellCut: true);
            Assert.That(recon, Is.Not.Null);
            Assert.That(recon.CellCount, Is.GreaterThan(10));

            // Early lead-in (< 0.20) is hidden; 0.28 already reveals bottom cells under R8 timing (unlike legacy 0.42).
            recon.Apply(0.18f, style: 1, fastReveal: false, revealAt: 0.365f, flowTiming: timing);
            Assert.That(recon.Renderer.enabled, Is.False);

            float[] sequence = { 0.28f, 0.45f, 0.62f, 0.78f, 0.50f, 0.35f, 0.72f };
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var centers = (List<Vector3>)typeof(MeshEntryReconstruction).GetField("cellCenters", flags).GetValue(recon);
            var ends = (List<int>)typeof(MeshEntryReconstruction).GetField("cellVertexEnds", flags).GetValue(recon);
            var rest = (List<Vector3>)typeof(MeshEntryReconstruction).GetField("restPositions", flags).GetValue(recon);
            var worldBounds = recon.WorldBounds;

            foreach (float p in sequence)
            {
                recon.Apply(p, style: 1, fastReveal: false, revealAt: 0.365f, flowTiming: timing);
                Assert.That(recon.Renderer.enabled, Is.True);
                var rendered = recon.Renderer.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(rendered, Is.Not.SameAs(mesh));
                Assert.That(rendered.vertexBufferCount, Is.EqualTo(2), "Position stream 0 and static attributes stream 1 must remain split.");
                Assert.That(rendered.HasVertexAttribute(VertexAttribute.TexCoord1), Is.False);
                Assert.That(rendered.HasVertexAttribute(VertexAttribute.TexCoord3), Is.True);
                var uv3 = new List<Vector4>();
                rendered.GetUVs(3, uv3);
                Assert.That(uv3.Count, Is.EqualTo(rest.Count));
                Assert.That(uv3[0].z, Is.EqualTo(3f).Within(0.0001f));

                var actual = rendered.vertices;
                int cell = 0;
                for (int i = 0; i < rest.Count; i++)
                {
                    while (i >= ends[cell]) cell++;
                    Vector3 center = centers[cell];
                    float row = Mathf.Clamp01((renderer.transform.TransformPoint(center).y - worldBounds.min.y) / Mathf.Max(0.001f, worldBounds.size.y));
                    float seed = Mathf.Repeat(Mathf.Sin(center.x * 127.1f + center.y * 311.7f) * 43758.5453f, 1f);
                    float arrival = timing.x + row * timing.y + seed * timing.z;
                    float landed = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(arrival - 0.02f, arrival + 0.025f, p));
                    Vector3 expected = Vector3.LerpUnclamped(center, rest[i], landed);
                    Assert.That(System.BitConverter.SingleToInt32Bits(actual[i].x), Is.EqualTo(System.BitConverter.SingleToInt32Bits(expected.x)), $"x mismatch at p={p}, i={i}");
                    Assert.That(System.BitConverter.SingleToInt32Bits(actual[i].y), Is.EqualTo(System.BitConverter.SingleToInt32Bits(expected.y)), $"y mismatch at p={p}, i={i}");
                    Assert.That(System.BitConverter.SingleToInt32Bits(actual[i].z), Is.EqualTo(System.BitConverter.SingleToInt32Bits(expected.z)), $"z mismatch at p={p}, i={i}");
                }
            }

            recon.Apply(0.88f, style: 1, fastReveal: false, revealAt: 0.365f, flowTiming: timing);
            Assert.That(recon.BodySettled, Is.True);
            Assert.That(recon.Renderer.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
        }

        [Test]
        public void SpriteEntryFragments_FlowCraftTimingSeparatesCacheKeysAndInterleavedMultiInstancePosesStayExact()
        {
            var shader = CreateSyntheticEntryShader();
            var r8Mat = Track(new Material(shader));
            r8Mat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            r8Mat.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            r8Mat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);
            r8Mat.SetVector(EntryPresentationShaderIds.FlowTiming, EntryPresentationShaderIds.DefaultFlowCraftTiming);

            var legacyMat = Track(new Material(shader));
            legacyMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            legacyMat.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            legacyMat.SetFloat(EntryPresentationShaderIds.FlowCraft, 0f);
            legacyMat.SetVector(EntryPresentationShaderIds.FlowTiming, EntryPresentationShaderIds.DefaultLegacyFlowTiming);

            var bodyMat = Track(new Material(Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default")));
            var sprite = CreateSprite(16);

            var goA = Track(new GameObject("FlowCraftA"));
            var srA = goA.AddComponent<SpriteRenderer>();
            srA.sprite = sprite;
            srA.sharedMaterial = bodyMat;

            var goB = Track(new GameObject("FlowCraftB"));
            var srB = goB.AddComponent<SpriteRenderer>();
            srB.sprite = sprite;
            srB.sharedMaterial = bodyMat;

            var goLegacy = Track(new GameObject("LegacySprite"));
            var srLegacy = goLegacy.AddComponent<SpriteRenderer>();
            srLegacy.sprite = sprite;
            srLegacy.sharedMaterial = bodyMat;

            using var fragA = SpriteEntryFragments.TryCreate(srA, r8Mat, bodyMat);
            using var fragB = SpriteEntryFragments.TryCreate(srB, r8Mat, bodyMat);
            using var fragLegacy = SpriteEntryFragments.TryCreate(srLegacy, legacyMat, bodyMat);
            Assert.That(fragA.UsesFastBodyReveal, Is.False);
            Assert.That(fragA.BodySettled(0.87f), Is.True);
            Assert.That(fragLegacy.BodySettled(0.87f), Is.False, "Legacy timing settles later than R8 FlowCraft timing.");

            // Interleave forward/backward phases across two instances sharing PreparedCells.
            fragA.Apply(0.55f);
            fragB.Apply(0.32f);
            fragA.Apply(0.62f);
            fragB.Apply(0.40f);
            Assert.That(fragA.NativeBodyRenderer.enabled, Is.True);
            Assert.That(fragB.NativeBodyRenderer.enabled, Is.True);
            Assert.That(fragA.NativeBodyRenderer.sprite, Is.Not.SameAs(sprite));
            Assert.That(fragB.NativeBodyRenderer.sprite, Is.Not.SameAs(sprite));

            fragA.Apply(0.90f);
            Assert.That(fragA.NativeBodyRenderer.sprite, Is.SameAs(sprite));
        }

        private Shader CreateSyntheticGpuGridBodyShader()
        {
            const string code = @"
Shader ""Hidden/ZeroEngine/Tests/SyntheticGpuGridBody""
{
    Properties
    {
        _MainTex (""Tex"", 2D) = ""white"" {}
        _AlphaClip (""Alpha Clip"", Float) = 1
        _OutlineThickness (""Outline"", Float) = 0
        _EntryGridState (""Grid State"", Vector) = (0,0,0,0)
        _EntryGridBounds (""Grid Bounds"", Vector) = (0,0,0,0)
        _EntryGridTiming (""Grid Timing"", Vector) = (0,0,0,0)
        _EntryGridPrimaryColor (""Grid Primary"", Vector) = (0,0,0,0)
        _EntryGridHotColor (""Grid Hot"", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include ""Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl""
            #include ""Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/EntryGridReconstruction.hlsl""
            float4 _EntryGridState, _EntryGridBounds, _EntryGridTiming, _EntryGridPrimaryColor, _EntryGridHotColor;
            struct appdata { float4 pos : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; };
            v2f vert(appdata v)
            {
                v2f o;
                o.wp = v.pos.xyz;
                o.pos = v.pos;
                return o;
            }
            half4 frag(v2f i) : SV_Target
            {
                float3 ob, oe;
                float oa;
                ZEApplyEntryGrid_float(float3(1,1,1), float3(0,0,0), 1.0, i.wp.xy,
                    _EntryGridState, _EntryGridBounds, _EntryGridTiming, _EntryGridPrimaryColor, _EntryGridHotColor,
                    ob, oe, oa);
                clip(oa - 0.01);
                return half4(ob + oe, oa);
            }
            ENDHLSL
        }
    }
}";
            return Track(UnityEditor.ShaderUtil.CreateShaderAsset(code, false));
        }

        [Test]
        public void EntryGridBodyDriver_DetectsCapabilityMergesAndRestoresMpbAndTracksFlipAndInkPalette()
        {
            var bodyShader = CreateSyntheticGpuGridBodyShader();
            Assert.That(UnityEditor.ShaderUtil.ShaderHasError(bodyShader), Is.False,
                "EntryGridReconstruction.hlsl must compile cleanly inside a consumer shader.");
            var gridBodyMat = Track(new Material(bodyShader));
            var legacyBodyMat = Track(new Material(Shader.Find("Sprites/Default")));
            var styleShader = CreateSyntheticEntryShader();
            var styleMat = Track(new Material(styleShader));
            styleMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);

            Assert.That(EntryPresentationShaderIds.SupportsGpuEntryGrid(gridBodyMat), Is.True);
            Assert.That(EntryPresentationShaderIds.SupportsGpuEntryGrid(legacyBodyMat), Is.False);
            gridBodyMat.SetFloat("_AlphaClip", 0f);
            Assert.That(EntryPresentationShaderIds.SupportsGpuEntryGrid(gridBodyMat), Is.False,
                "Material with AlphaClip disabled must fall back out of GPU Entry Grid.");
            gridBodyMat.SetFloat("_AlphaClip", 1f);

            var go = Track(new GameObject("GpuGridSprite"));
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = CreateSprite(64);
            sr.sharedMaterial = gridBodyMat;

            // Pre-existing outline property on renderer MPB must survive render-window apply + restore.
            var outlineBlock = new MaterialPropertyBlock();
            outlineBlock.SetFloat("_OutlineThickness", 2.5f);
            sr.SetPropertyBlock(outlineBlock);

            Assert.That(EntryPresentationShaderIds.UsesGpuEntryGrid(styleMat, sr), Is.True);

            using var driver = EntryGridBodyDriver.TryCreate(sr, styleMat);
            Assert.That(driver, Is.Not.Null);
            Assert.That(driver.HasLockedGeometry, Is.True);
            Assert.That(driver.FacingSign, Is.EqualTo(1f));
            Assert.That(driver.CurrentTiming.x, Is.EqualTo(EntryPresentationShaderIds.DefaultGpuGridTiming.x).Within(0.0001f));

            // Material-configured _EntryGridTiming overrides default while clamping safely inside SettleAt.
            var customTimingMat = Track(new Material(styleShader));
            customTimingMat.SetVector(EntryPresentationShaderIds.EntryGridTiming, new Vector4(0.28f, 0.72f, 0.12f, 0.08f));
            var readTiming = EntryPresentationShaderIds.ReadGpuGridTiming(customTimingMat);
            Assert.That(readTiming.x, Is.EqualTo(0.28f).Within(0.0001f));
            Assert.That(readTiming.y, Is.EqualTo(0.72f).Within(0.0001f));

            var inkPalette = new VisualPalette(true, new Color(0.2f, 0.22f, 0.25f, 1f));
            driver.Update(0.45f, inkPalette);
            Assert.That(driver.CurrentPrimaryColor.z, Is.LessThanOrEqualTo(0.016f),
                "InkBlack entry glow must respect linear blue channel cap.");
            Assert.That(driver.CurrentHotColor.z, Is.LessThanOrEqualTo(0.016f));

            driver.ApplyToRenderWindow();
            Assert.That(driver.IsWindowApplied, Is.True);
            var activeBlock = new MaterialPropertyBlock();
            sr.GetPropertyBlock(activeBlock);
            Assert.That(activeBlock.GetFloat("_OutlineThickness"), Is.EqualTo(2.5f).Within(0.0001f));
            Assert.That(activeBlock.GetVector(EntryPresentationShaderIds.EntryGridState).x, Is.EqualTo(1f).Within(0.0001f));
            Assert.That(activeBlock.GetVector(EntryPresentationShaderIds.EntryGridState).y, Is.EqualTo(0.45f).Within(0.0001f));

            driver.RestoreFromRenderWindow();
            Assert.That(driver.IsWindowApplied, Is.False);
            var restoredBlock = new MaterialPropertyBlock();
            sr.GetPropertyBlock(restoredBlock);
            Assert.That(restoredBlock.GetFloat("_OutlineThickness"), Is.EqualTo(2.5f).Within(0.0001f));
            Assert.That(restoredBlock.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False,
                "Restored MPB must not retain transient _EntryGridState keys.");

            // Flip facing and verify mirror sign + origin shift.
            float unflippedOriginX = driver.OriginWorld.x;
            sr.flipX = true;
            driver.Update(0.50f);
            Assert.That(driver.FacingSign, Is.EqualTo(-1f));
            Assert.That(driver.OriginWorld.x, Is.GreaterThan(unflippedOriginX));

            // Cleared SpriteRenderer MPB must not retain any transient _EntryGridState keys after restore.
            sr.SetPropertyBlock(null);
            driver.ApplyToRenderWindow();
            driver.RestoreFromRenderWindow();
            var spriteEmptyCheck = new MaterialPropertyBlock();
            sr.GetPropertyBlock(spriteEmptyCheck);
            Assert.That(spriteEmptyCheck.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False);
            Assert.That(spriteEmptyCheck.HasFloat("_OutlineThickness"), Is.False);

            // MeshRenderer with originally empty MPB must restore via SetPropertyBlock(null) (SRP Batcher clean).
            var meshGo = Track(GameObject.CreatePrimitive(PrimitiveType.Quad));
            var mr = meshGo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = gridBodyMat;
            mr.SetPropertyBlock(null);
            Assert.That(mr.HasPropertyBlock(), Is.False);
            using (var meshDriver = EntryGridBodyDriver.TryCreate(mr, styleMat))
            {
                Assert.That(meshDriver, Is.Not.Null);
                meshDriver.Update(0.40f);
                meshDriver.ApplyToRenderWindow();
                Assert.That(mr.HasPropertyBlock(), Is.True);
                meshDriver.RestoreFromRenderWindow();
                Assert.That(mr.HasPropertyBlock(), Is.False, "MeshRenderer with originally empty MPB must restore via SetPropertyBlock(null).");
            }

            // Overlay view uses a single 2-quad static resident mesh (8 vertices, 0 CPU cut, 0 texture reads),
            // stays active through crown closure (0.84) across all 4 procedural styles, and turns off cleanly at SettleAt (.94).
            using var shards = EntryGridShardView.TryCreate(sr, driver, styleMat);
            Assert.That(shards, Is.Not.Null);
            var sharedMesh = shards.ShardRenderer.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(sharedMesh.vertexCount, Is.EqualTo(EntryGridShardView.OverlayVertexCount));
            shards.Apply(0.30f, inkPalette);
            Assert.That(shards.ShardRenderer.enabled, Is.True);
            var shardBlock = new MaterialPropertyBlock();
            shards.ShardRenderer.GetPropertyBlock(shardBlock);
            var gridFx = shardBlock.GetVector(EntryPresentationShaderIds.GridFx);
            Assert.That(gridFx.x, Is.GreaterThan(0f), "_GridFx.x must carry positive zBackRel behind body.");
            Assert.That(gridFx.y, Is.LessThan(0f), "_GridFx.y must carry negative zFrontRel in front of body.");
            Assert.That(gridFx.w, Is.GreaterThanOrEqualTo(7f), "_GridFx.w must carry bounded art-pixel radius R.");
            shards.Apply(0.84f, inkPalette);
            Assert.That(shards.ShardRenderer.enabled, Is.True, "Procedural overlay must stay active through 0.84.");
            shards.Apply(driver.SettleAt, inkPalette);
            Assert.That(shards.ShardRenderer.enabled, Is.False, "Procedural overlay must stop drawing once settled at 0.94.");
        }

        [Test]
        public void EntryGridBodyDriver_SingleMaterialSlot0MpbReceivesGridStateAndRestoresOnEndAndDispose()
        {
            var bodyShader = CreateSyntheticGpuGridBodyShader();
            var gridBodyMat = Track(new Material(bodyShader));
            var styleShader = CreateSyntheticEntryShader();
            var styleMat = Track(new Material(styleShader));
            styleMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);

            var meshGo = Track(GameObject.CreatePrimitive(PrimitiveType.Quad));
            var mr = meshGo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = gridBodyMat;

            var authoredSlot0 = new MaterialPropertyBlock();
            authoredSlot0.SetFloat("_OutlineThickness", 3.25f);
            mr.SetPropertyBlock(authoredSlot0, 0);

            var probe = new MaterialPropertyBlock();
            using (var driver = EntryGridBodyDriver.TryCreate(mr, styleMat))
            {
                Assert.That(driver, Is.Not.Null);
                driver.Update(0.42f);

                // 1) Normal render window apply -> restore must write into slot 0 and restore exact original slot 0 values.
                driver.ApplyToRenderWindow();
                probe.Clear();
                mr.GetPropertyBlock(probe, 0);
                Assert.That(probe.GetFloat("_OutlineThickness"), Is.EqualTo(3.25f).Within(0.0001f));
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).x, Is.EqualTo(1f).Within(0.0001f),
                    "Single-material renderer with pre-existing slot-0 MPB must receive _EntryGridState on slot 0.");
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).y, Is.EqualTo(0.42f).Within(0.0001f));

                driver.RestoreFromRenderWindow();
                probe.Clear();
                mr.GetPropertyBlock(probe, 0);
                Assert.That(probe.GetFloat("_OutlineThickness"), Is.EqualTo(3.25f).Within(0.0001f));
                Assert.That(probe.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False,
                    "Slot-0 MPB must not retain transient _EntryGridState after render window ends.");

                // 2) Dispose while render window is still applied must also cleanly restore slot 0.
                driver.Update(0.55f);
                driver.ApplyToRenderWindow();
                probe.Clear();
                mr.GetPropertyBlock(probe, 0);
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).y, Is.EqualTo(0.55f).Within(0.0001f));
            }

            probe.Clear();
            mr.GetPropertyBlock(probe, 0);
            Assert.That(probe.GetFloat("_OutlineThickness"), Is.EqualTo(3.25f).Within(0.0001f));
            Assert.That(probe.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False,
                "Dispose() while active must restore original slot-0 MPB without transient _EntryGridState.");
        }

        [Test]
        public void EntryGridShardView_CondenseModeUses34QuadMeshAppliesNeighborClampAndRespectsSettledGuard()
        {
            var bodyShader = CreateSyntheticGpuGridBodyShader();
            var gridBodyMat = Track(new Material(bodyShader));
            var styleShader = CreateSyntheticEntryShader();
            var styleMat = Track(new Material(styleShader));
            styleMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, 1f);
            styleMat.SetVector(EntryPresentationShaderIds.EntryGridTiming, new Vector4(0.26f, 0.68f, 0.14f, 0.12f));

            var camRt = Track(new RenderTexture(1920, 1080, 0));
            var camGo = Track(new GameObject("OrthoCam"));
            camGo.transform.position = new Vector3(0f, 0.5f, -10f);
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 4f;
            cam.cameraType = CameraType.Game;
            cam.cullingMask = ~0;
            cam.targetTexture = camRt;

            var sprite = CreateSprite(64); // 4u x 4u at 16 PPU
            var goLeft = Track(new GameObject("LeftEnemy"));
            goLeft.transform.position = new Vector3(-0.6f, 0f, 0f);
            goLeft.transform.localScale = new Vector3(0.35f, 0.35f, 1f);
            var srLeft = goLeft.AddComponent<SpriteRenderer>();
            srLeft.sprite = sprite;
            srLeft.sharedMaterial = gridBodyMat;

            var goRight = Track(new GameObject("RightEnemy"));
            goRight.transform.position = new Vector3(0.6f, 0f, 0f);
            goRight.transform.localScale = new Vector3(0.35f, 0.35f, 1f);
            var srRight = goRight.AddComponent<SpriteRenderer>();
            srRight.sprite = sprite;
            srRight.sharedMaterial = gridBodyMat;
            srRight.flipX = true;

            using var driverL = EntryGridBodyDriver.TryCreate(srLeft, styleMat);
            using var driverR = EntryGridBodyDriver.TryCreate(srRight, styleMat);
            Assert.That(driverL, Is.Not.Null);
            Assert.That(driverR, Is.Not.Null);

            driverL.Update(0.15f);
            driverR.Update(0.15f);

            using var viewL = EntryGridShardView.TryCreate(srLeft, driverL, styleMat);
            using var viewR = EntryGridShardView.TryCreate(srRight, driverR, styleMat);
            Assert.That(viewL, Is.Not.Null);
            Assert.That(viewR, Is.Not.Null);

            var meshL = viewL.ShardRenderer.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(meshL.vertexCount, Is.EqualTo(EntryGridShardView.TotalVertexCount));
            Assert.That(meshL.triangles.Length, Is.EqualTo(EntryGridShardView.TotalIndexCount));
            Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(styleMat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBalanced));
            Assert.That(EntryPresentationShaderIds.ReadGridSparkle(styleMat), Is.EqualTo(EntryPresentationShaderIds.GridSparkleOff));

            // Verify PureBlood style lifts sortingOrder above owner so foreground blood & sparkle particles render unoccluded,
            // while legacy RitualPillar stays behind owner.
            styleMat.SetFloat(EntryPresentationShaderIds.GridStyle, EntryPresentationShaderIds.GridStylePureBlood);
            viewL.Apply(0.15f);
            Assert.That(viewL.ShardRenderer.sortingOrder, Is.EqualTo(srLeft.sortingOrder + 1));
            styleMat.SetFloat(EntryPresentationShaderIds.GridStyle, EntryPresentationShaderIds.GridStyleRitualPillar);
            viewL.Apply(0.15f);
            Assert.That(viewL.ShardRenderer.sortingOrder, Is.EqualTo(srLeft.sortingOrder - 1));

            // Verify higher blood-condensation tiers widen gatherR monotonically while still obeying strict neighbor clamping.
            viewL.Apply(0.15f);
            float tier1R = viewL.EffectiveRPlus;
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseBloodSurge);
            Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(styleMat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBloodSurge));
            viewL.Apply(0.15f);
            float tier2R = viewL.EffectiveRPlus;
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseBloodVortexBurst);
            Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(styleMat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBloodVortexBurst));
            viewL.Apply(0.15f);
            float tier3R = viewL.EffectiveRPlus;
            Assert.That(tier2R, Is.GreaterThanOrEqualTo(tier1R));
            Assert.That(tier3R, Is.GreaterThanOrEqualTo(tier2R));
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseBalanced);

            viewL.Apply(0.15f);
            viewR.Apply(0.15f);
            float initialPlusL = viewL.EffectiveRPlus;
            float initialMinusR = viewR.EffectiveRMinus;

            // Place enemies very close so their neighbors strictly tighten facing sides (srRight is flipX => Rminus points world-left toward LeftEnemy? No: flipX => +localX is world-left, so Rplus points world-left toward LeftEnemy!).
            goLeft.transform.position = new Vector3(-0.22f, 0f, 0f);
            goRight.transform.position = new Vector3(0.22f, 0f, 0f);
            driverL.Update(0.18f);
            driverR.Update(0.18f);
            viewL.Apply(0.18f);
            viewR.Apply(0.18f);

            EntryGridShardView.ApplyNeighborClampForCamera(cam);
            Assert.That(viewL.EffectiveRPlus, Is.LessThan(initialPlusL), "Right neighbor must tighten LeftEnemy's right condense bound.");
            Assert.That(viewR.EffectiveRPlus, Is.LessThan(initialMinusR), "Flipped RightEnemy's +localX faces left toward LeftEnemy and must tighten Rplus.");

            var blockL = new MaterialPropertyBlock();
            viewL.ShardRenderer.GetPropertyBlock(blockL);
            var bodyRect = blockL.GetVector(EntryPresentationShaderIds.BodyRect);
            Assert.That(bodyRect.y, Is.EqualTo(viewL.EffectiveRPlus).Within(0.001f));
            Assert.That(bodyRect.w, Is.EqualTo(1f).Within(0.001f));

            // Settled driver must skip writing transient MPB even before Dispose().
            driverL.Update(driverL.SettleAt);
            Assert.That(driverL.IsSettled, Is.True);
            srLeft.SetPropertyBlock(null);
            driverL.ApplyToRenderWindow();
            Assert.That(driverL.IsWindowApplied, Is.False);
            var settledCheck = new MaterialPropertyBlock();
            srLeft.GetPropertyBlock(settledCheck);
            Assert.That(settledCheck.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False,
                "Settled driver must never write _EntryGridState into renderer MPB.");
            Assert.That(driverL.CurrentPrimaryColor.z, Is.LessThanOrEqualTo(EntryPresentationShaderIds.EntryBlueCap));
            Assert.That(driverL.CurrentHotColor.z, Is.LessThanOrEqualTo(EntryPresentationShaderIds.EntryBlueCap));
            cam.targetTexture = null;
        }

        [Test]
        public void EntryGridShardView_ContinuousEdges_OverlappingAxes_StaggeredOccluder_DualCameraIsolation_AndScratchRelease()
        {
            var bodyShader = CreateSyntheticGpuGridBodyShader();
            var gridBodyMat = Track(new Material(bodyShader));
            var styleShader = CreateSyntheticEntryShader();
            var styleMat = Track(new Material(styleShader));
            styleMat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowGather, 1f);
            styleMat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, 1f);
            styleMat.SetVector(EntryPresentationShaderIds.EntryGridTiming, new Vector4(0.26f, 0.68f, 0.14f, 0.12f));

            // Exact 3 screen pixels per 48-PPU art pixel on 1920x1080 ortho camera: 1080 / (2 * 180) = 3.0 px/art-px.
            var camRt = Track(new RenderTexture(1920, 1080, 0));
            var camAllGo = Track(new GameObject("CamAll"));
            camAllGo.transform.position = new Vector3(0f, 0f, -10f);
            var camAll = camAllGo.AddComponent<Camera>();
            camAll.orthographic = true;
            camAll.orthographicSize = 180f / 48f;
            camAll.cameraType = CameraType.Game;
            camAll.cullingMask = ~0;
            camAll.targetTexture = camRt;

            var camLeftOnlyGo = Track(new GameObject("CamLeftOnly"));
            camLeftOnlyGo.transform.position = new Vector3(0f, 0f, -10f);
            var camLeftOnly = camLeftOnlyGo.AddComponent<Camera>();
            camLeftOnly.orthographic = true;
            camLeftOnly.orthographicSize = 180f / 48f;
            camLeftOnly.cameraType = CameraType.Game;
            camLeftOnly.cullingMask = 1 << 0;
            camLeftOnly.targetTexture = camRt;

            // Exact 64x64 solid sprite at 48 PPU (Astra I3 flipped counterexample: 40 art-px root spacing).
            var tex64 = Track(new Texture2D(64, 64, TextureFormat.RGBA32, false));
            var solid = new Color32[64 * 64];
            for (int i = 0; i < solid.Length; i++) solid[i] = new Color32(255, 255, 255, 255);
            tex64.SetPixels32(solid);
            tex64.Apply();
            var sprite64 = Track(Sprite.Create(tex64, new Rect(0f, 0f, 64f, 64f), new Vector2(0.5f, 0.5f), 48f, 0, SpriteMeshType.FullRect));

            var goLeft = Track(new GameObject("Left64"));
            goLeft.layer = 0;
            goLeft.transform.position = new Vector3(0f, 0f, 0f);
            var srLeft = goLeft.AddComponent<SpriteRenderer>();
            srLeft.sprite = sprite64;
            srLeft.sharedMaterial = gridBodyMat;

            var goRight = Track(new GameObject("Right64Flipped"));
            goRight.layer = 1;
            goRight.transform.position = new Vector3(40f / 48f, 0f, 0f);
            var srRight = goRight.AddComponent<SpriteRenderer>();
            srRight.sprite = sprite64;
            srRight.sharedMaterial = gridBodyMat;
            srRight.flipX = true;

            try
            {
                using (var driverL = EntryGridBodyDriver.TryCreate(srLeft, styleMat))
                using (var driverR = EntryGridBodyDriver.TryCreate(srRight, styleMat))
                using (var viewL = EntryGridShardView.TryCreate(srLeft, driverL, styleMat))
                using (var viewR = EntryGridShardView.TryCreate(srRight, driverR, styleMat))
                {
                    driverL.Update(0.03f);
                    driverR.Update(0.03f);
                    viewL.Apply(0.03f);
                    viewR.Apply(0.03f);

                    float unClampedR = viewL.EffectiveRPlus;

                    // 1) I3-1: Flipped 64x64 counterexample at 40 art-px spacing -> continuous left edge of Right64 is at +8 art-px.
                    // With 1 screen-px gap and 0.5 art-px conservative margin, Left64 EffectiveRPlus must be <= 7 (preventing 8th-column bleed).
                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRPlus, Is.LessThanOrEqualTo(7f),
                        "Continuous body edge + half-art-px margin must clamp Left64 Rplus to <= 7 against flipped Right64 at 40 art-px spacing.");
                    Assert.That(viewL.EffectiveScreenClip.z, Is.EqualTo(1f).Within(0.001f));
                    float rightTrueLeftPx = camAll.WorldToScreenPoint(new Vector3((40f - 32f) / 48f, 0f, 0f)).x;
                    Assert.That(viewL.EffectiveScreenClip.y * 1920f, Is.LessThanOrEqualTo(rightTrueLeftPx - 0.95f),
                        "Final screen-space horizontal clip must stay >= 1 screen px clear of Right64's continuous true left edge.");

                    // 2) M1: Dual Game camera order independence (camAll must not permanently tighten camLeftOnly).
                    EntryGridShardView.ApplyNeighborClampForCamera(camLeftOnly);
                    float leftOnlyAfterAll = viewL.EffectiveRPlus;
                    Vector4 leftOnlyClipAfterAll = viewL.EffectiveScreenClip;
                    Assert.That(leftOnlyAfterAll, Is.EqualTo(unClampedR).Within(0.001f),
                        "CamLeftOnly (which hides Right64) must recover full un-clamped R regardless of prior CamAll render.");
                    Assert.That(leftOnlyClipAfterAll.z, Is.EqualTo(0f).Within(0.001f));

                    // Reverse camera order and verify identical results.
                    EntryGridShardView.ApplyNeighborClampForCamera(camLeftOnly);
                    Assert.That(viewL.EffectiveRPlus, Is.EqualTo(leftOnlyAfterAll).Within(0.001f));
                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRPlus, Is.LessThanOrEqualTo(7f));

                    // 3) I3-3: Staggered spawn occluder (Right64 at p=0.78 > ShardCutoff 0.68 still occludes Left64 at p=0.05).
                    driverR.Update(0.78f);
                    viewR.Apply(0.78f);
                    driverL.Update(0.05f);
                    viewL.Apply(0.05f);
                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRPlus, Is.LessThanOrEqualTo(7f),
                        "Staggered neighbor past ShardCutoff (0.68) but before SettleAt (0.94) must still occlude newly spawning actor.");

                    // 4) I3-2: Overlapping axes (same X, same facing) -> both sides clamp to 0 and external VFX clip becomes empty.
                    goRight.transform.position = Vector3.zero;
                    srRight.flipX = false;
                    driverR.TryLockGeometry();
                    driverR.Update(0.10f);
                    viewR.Apply(0.10f);
                    driverL.Update(0.10f);
                    viewL.Apply(0.10f);
                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRMinus, Is.EqualTo(0f).Within(0.001f));
                    Assert.That(viewL.EffectiveRPlus, Is.EqualTo(0f).Within(0.001f));
                    Assert.That(viewL.EffectiveScreenClip.z, Is.EqualTo(1f).Within(0.001f));
                    Assert.That(viewL.EffectiveScreenClip.x, Is.GreaterThan(viewL.EffectiveScreenClip.y),
                        "Overlapping axes must emit an empty screen-space clip interval to disable external procedural VFX on both sides.");

                    // 4b) M1 near-clip camera isolation: after camAll wrote an empty overlap clip, a camera whose nearClipPlane
                    // cuts through the actor body must reset to camera-local fallback instead of inheriting camAll's empty clip.
                    var camNearGo = Track(new GameObject("CamNearClip"));
                    camNearGo.transform.position = new Vector3(0f, 0f, -0.5f);
                    var camNear = camNearGo.AddComponent<Camera>();
                    camNear.orthographic = false;
                    camNear.nearClipPlane = 1.0f; // Places body at z=0 behind nearClipPlane (TryProjectView returns false).
                    camNear.cameraType = CameraType.Game;
                    camNear.cullingMask = 1 << 0;
                    camNear.targetTexture = camRt;
                    try
                    {
                        EntryGridShardView.ApplyNeighborClampForCamera(camNear);
                        Assert.That(viewL.EffectiveRPlus, Is.EqualTo(unClampedR).Within(0.001f),
                            "Near-clipped camera must reset view bounds rather than inheriting prior camera's overlap clamp.");
                        Assert.That(viewL.EffectiveScreenClip.z, Is.EqualTo(0f).Within(0.001f));
                    }
                    finally
                    {
                        camNear.targetTexture = null;
                    }
                }

                // 5) M2: Disposing all active views must immediately clear static scratchProjections & active registry.
                Assert.That(EntryGridShardView.ActiveEntryViewCount, Is.EqualTo(0));
                Assert.That(EntryGridShardView.ScratchProjectionCount, Is.EqualTo(0));
            }
            finally
            {
                camAll.targetTexture = null;
                camLeftOnly.targetTexture = null;
            }
        }
    }
}
