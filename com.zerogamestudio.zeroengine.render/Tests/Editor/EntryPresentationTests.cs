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
        _GatherChunks (""Chunks"", Float) = 0
        _GatherProgress (""Progress"", Float) = 0
        _GatherSeconds (""Seconds"", Float) = 0.56
        _BodyRevealAt (""Body Reveal At"", Float) = 0.365
        _EntrySettleAt (""Settle At"", Float) = 0.90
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
    }
}
