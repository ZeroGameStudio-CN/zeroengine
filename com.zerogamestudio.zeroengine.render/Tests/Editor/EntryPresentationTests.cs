using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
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
        _GatherSeconds (""Seconds"", Float) = 0.56
        _EntryGridTiming (""Grid Timing"", Vector) = (0.16, 0.68, 0.14, 0.12)
        _GridCondense (""Grid Condense"", Float) = 2
        _GridBoss (""Grid Boss"", Float) = 0
        _EdgeColor (""Edge"", Color) = (1.35, 0.018, 0.004, 1)
        _FlashColor (""Flash"", Color) = (3.10, 0.72, 0.008, 1)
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
        public void EntryPresentationShaderIds_ReadsPureGpuContractAndClampsBlueAndTiming()
        {
            var shader = CreateSyntheticEntryShader();
            var mat = Track(new Material(shader));

            Assert.That(EntryPresentationShaderIds.SupportsGpuEntryStyle(mat), Is.True);
            Assert.That(EntryPresentationShaderIds.ReadDuration(mat), Is.EqualTo(0.56f).Within(0.0001f));
            Assert.That(EntryPresentationShaderIds.UsesGridCondense(mat), Is.True);
            Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(mat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBloodSurge));

            mat.SetFloat(EntryPresentationShaderIds.GridCondense, 0f);
            Assert.That(EntryPresentationShaderIds.UsesGridCondense(mat), Is.False);
            mat.SetFloat(EntryPresentationShaderIds.GridCondense, 99f);
            Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(mat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBloodSurge));

            mat.SetVector(EntryPresentationShaderIds.EdgeColor, new Vector4(1.2f, 0.5f, 1.5f, 1f));
            mat.SetVector(EntryPresentationShaderIds.FlashColor, new Vector4(2.5f, 1.2f, 0.9f, 1f));
            EntryPresentationShaderIds.ReadGpuGridColors(mat, default, out var primary, out var hot);
            Assert.That(primary.z, Is.LessThanOrEqualTo(EntryPresentationShaderIds.EntryBlueCap));
            Assert.That(hot.z, Is.LessThanOrEqualTo(EntryPresentationShaderIds.EntryBlueCap));

            var legacyMat = Track(new Material(Shader.Find("Sprites/Default")));
            Assert.That(EntryPresentationShaderIds.SupportsGpuEntryStyle(legacyMat), Is.False);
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

            var outlineBlock = new MaterialPropertyBlock();
            outlineBlock.SetFloat("_OutlineThickness", 2.5f);
            sr.SetPropertyBlock(outlineBlock);

            Assert.That(EntryPresentationShaderIds.UsesGpuEntryGrid(styleMat, sr), Is.True);

            using var driver = EntryGridBodyDriver.TryCreate(sr, styleMat);
            Assert.That(driver, Is.Not.Null);
            Assert.That(driver.HasLockedGeometry, Is.True);
            Assert.That(driver.FacingSign, Is.EqualTo(1f));
            Assert.That(driver.CurrentTiming.x, Is.EqualTo(EntryPresentationShaderIds.DefaultGpuGridTiming.x).Within(0.0001f));

            var customTimingMat = Track(new Material(styleShader));
            customTimingMat.SetVector(EntryPresentationShaderIds.EntryGridTiming, new Vector4(0.28f, 0.72f, 0.12f, 0.08f));
            var readTiming = EntryPresentationShaderIds.ReadGpuGridTiming(customTimingMat);
            Assert.That(readTiming.x, Is.EqualTo(0.28f).Within(0.0001f));
            Assert.That(readTiming.y, Is.EqualTo(0.72f).Within(0.0001f));

            var inkPalette = new VisualPalette(true, new Color(0.2f, 0.22f, 0.25f, 1f));
            driver.Update(0.45f, inkPalette);
            Assert.That(driver.CurrentPrimaryColor.z, Is.LessThanOrEqualTo(EntryPresentationShaderIds.EntryBlueCap));
            Assert.That(driver.CurrentHotColor.z, Is.LessThanOrEqualTo(EntryPresentationShaderIds.EntryBlueCap));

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

            float unflippedOriginX = driver.OriginWorld.x;
            sr.flipX = true;
            driver.Update(0.50f);
            Assert.That(driver.FacingSign, Is.EqualTo(-1f));
            Assert.That(driver.OriginWorld.x, Is.GreaterThan(unflippedOriginX));

            sr.SetPropertyBlock(null);
            driver.ApplyToRenderWindow();
            driver.RestoreFromRenderWindow();
            var spriteEmptyCheck = new MaterialPropertyBlock();
            sr.GetPropertyBlock(spriteEmptyCheck);
            Assert.That(spriteEmptyCheck.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False);
            Assert.That(spriteEmptyCheck.HasFloat("_OutlineThickness"), Is.False);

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

            // When _GridCondense == 0 (e.g. NPC), EntryGridShardView skips creating any GameObject/MeshRenderer.
            var npcStyleMat = Track(new Material(styleShader));
            npcStyleMat.SetFloat(EntryPresentationShaderIds.GridCondense, 0f);
            Assert.That(EntryGridShardView.TryCreate(sr, driver, npcStyleMat), Is.Null);

            // When _GridCondense > 0, EntryGridShardView shares the 232-quad mesh, renders before ShardCutoff,
            // disables the MeshRenderer at ShardCutoff (avoiding empty draw calls), and unregisters at SettleAt.
            using var shards = EntryGridShardView.TryCreate(sr, driver, styleMat);
            Assert.That(shards, Is.Not.Null);
            var sharedMesh = shards.ShardRenderer.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(sharedMesh.vertexCount, Is.EqualTo(EntryGridShardView.TotalVertexCount));
            Assert.That(sharedMesh.triangles.Length, Is.EqualTo(EntryGridShardView.TotalIndexCount));
            shards.Apply(0.30f, inkPalette);
            Assert.That(shards.ShardRenderer.enabled, Is.True);
            var shardBlock = new MaterialPropertyBlock();
            shards.ShardRenderer.GetPropertyBlock(shardBlock);
            var gridFx = shardBlock.GetVector(EntryPresentationShaderIds.GridFx);
            Assert.That(gridFx.x, Is.GreaterThan(0f));
            Assert.That(gridFx.y, Is.LessThan(0f));
            Assert.That(gridFx.w, Is.GreaterThanOrEqualTo(7f));

            shards.Apply(driver.ShardCutoff, inkPalette);
            Assert.That(shards.ShardRenderer.enabled, Is.False, "Droplet renderer should turn off at ShardCutoff while staying an occluder.");
            Assert.That(EntryGridShardView.ActiveEntryViewCount, Is.EqualTo(1));

            shards.Apply(driver.SettleAt, inkPalette);
            Assert.That(shards.ShardRenderer.enabled, Is.False);
            Assert.That(EntryGridShardView.ActiveEntryViewCount, Is.EqualTo(0));
        }

        [Test]
        public void EntryGridBodyDriver_SingleMaterialSlot0MpbReceivesGridStateAndRestoresOnEndAndDispose()
        {
            var bodyShader = CreateSyntheticGpuGridBodyShader();
            var gridBodyMat = Track(new Material(bodyShader));
            var styleShader = CreateSyntheticEntryShader();
            var styleMat = Track(new Material(styleShader));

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

                driver.ApplyToRenderWindow();
                probe.Clear();
                mr.GetPropertyBlock(probe, 0);
                Assert.That(probe.GetFloat("_OutlineThickness"), Is.EqualTo(3.25f).Within(0.0001f));
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).x, Is.EqualTo(1f).Within(0.0001f));
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).y, Is.EqualTo(0.42f).Within(0.0001f));

                driver.RestoreFromRenderWindow();
                probe.Clear();
                mr.GetPropertyBlock(probe, 0);
                Assert.That(probe.GetFloat("_OutlineThickness"), Is.EqualTo(3.25f).Within(0.0001f));
                Assert.That(probe.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False);

                driver.Update(0.55f);
                driver.ApplyToRenderWindow();
                probe.Clear();
                mr.GetPropertyBlock(probe, 0);
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).y, Is.EqualTo(0.55f).Within(0.0001f));
            }

            probe.Clear();
            mr.GetPropertyBlock(probe, 0);
            Assert.That(probe.GetFloat("_OutlineThickness"), Is.EqualTo(3.25f).Within(0.0001f));
            Assert.That(probe.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False);
        }

        [Test]
        public void EntryGridShardView_CondenseModeUses232QuadMeshAppliesNeighborClampAndRespectsSettledGuard()
        {
            var bodyShader = CreateSyntheticGpuGridBodyShader();
            var gridBodyMat = Track(new Material(bodyShader));
            var styleShader = CreateSyntheticEntryShader();
            var styleMat = Track(new Material(styleShader));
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

            var sprite = CreateSprite(64);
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

            viewL.Apply(0.15f);
            Assert.That(viewL.ShardRenderer.sortingOrder, Is.EqualTo(srLeft.sortingOrder + 1));

            float tier1R = viewL.EffectiveRPlus;
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseBloodSurge);
            viewL.Apply(0.15f);
            float tier2R = viewL.EffectiveRPlus;
            Assert.That(tier2R, Is.GreaterThanOrEqualTo(tier1R));
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseBalanced);

            viewL.Apply(0.15f);
            viewR.Apply(0.15f);
            float initialPlusL = viewL.EffectiveRPlus;
            float initialMinusR = viewR.EffectiveRMinus;

            goLeft.transform.position = new Vector3(-0.22f, 0f, 0f);
            goRight.transform.position = new Vector3(0.22f, 0f, 0f);
            driverL.Update(0.18f);
            driverR.Update(0.18f);
            viewL.Apply(0.18f);
            viewR.Apply(0.18f);

            EntryGridShardView.ApplyNeighborClampForCamera(cam);
            Assert.That(viewL.EffectiveRPlus, Is.LessThan(initialPlusL));
            Assert.That(viewR.EffectiveRPlus, Is.LessThan(initialMinusR));

            var blockL = new MaterialPropertyBlock();
            viewL.ShardRenderer.GetPropertyBlock(blockL);
            var bodyRect = blockL.GetVector(EntryPresentationShaderIds.BodyRect);
            Assert.That(bodyRect.y, Is.EqualTo(viewL.EffectiveRPlus).Within(0.001f));
            Assert.That(bodyRect.w, Is.EqualTo(1f).Within(0.001f));

            driverL.Update(driverL.SettleAt);
            Assert.That(driverL.IsSettled, Is.True);
            srLeft.SetPropertyBlock(null);
            driverL.ApplyToRenderWindow();
            Assert.That(driverL.IsWindowApplied, Is.False);
            var settledCheck = new MaterialPropertyBlock();
            srLeft.GetPropertyBlock(settledCheck);
            Assert.That(settledCheck.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False);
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
            styleMat.SetFloat(EntryPresentationShaderIds.GridCondense, 1f);
            styleMat.SetVector(EntryPresentationShaderIds.EntryGridTiming, new Vector4(0.26f, 0.68f, 0.14f, 0.12f));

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

                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRPlus, Is.LessThanOrEqualTo(7f));
                    Assert.That(viewL.EffectiveScreenClip.z, Is.EqualTo(1f).Within(0.001f));
                    float rightTrueLeftPx = camAll.WorldToScreenPoint(new Vector3((40f - 32f) / 48f, 0f, 0f)).x;
                    Assert.That(viewL.EffectiveScreenClip.y * 1920f, Is.LessThanOrEqualTo(rightTrueLeftPx - 0.95f));

                    EntryGridShardView.ApplyNeighborClampForCamera(camLeftOnly);
                    float leftOnlyAfterAll = viewL.EffectiveRPlus;
                    Assert.That(leftOnlyAfterAll, Is.EqualTo(unClampedR).Within(0.001f));
                    Assert.That(viewL.EffectiveScreenClip.z, Is.EqualTo(0f).Within(0.001f));

                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRPlus, Is.LessThanOrEqualTo(7f));

                    // Staggered spawn occluder: Right64 at p=0.78 > ShardCutoff (0.68) disables its own MeshRenderer
                    // yet STILL occludes newly spawning Left64 at p=0.05 until SettleAt (0.94).
                    driverR.Update(0.78f);
                    viewR.Apply(0.78f);
                    Assert.That(viewR.ShardRenderer.enabled, Is.False);
                    driverL.Update(0.05f);
                    viewL.Apply(0.05f);
                    EntryGridShardView.ApplyNeighborClampForCamera(camAll);
                    Assert.That(viewL.EffectiveRPlus, Is.LessThanOrEqualTo(7f));

                    // Overlapping axes -> clamp to 0 and empty screen-space clip interval.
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
                    Assert.That(viewL.EffectiveScreenClip.x, Is.GreaterThan(viewL.EffectiveScreenClip.y));

                    var camNearGo = Track(new GameObject("CamNearClip"));
                    camNearGo.transform.position = new Vector3(0f, 0f, -0.5f);
                    var camNear = camNearGo.AddComponent<Camera>();
                    camNear.orthographic = false;
                    camNear.nearClipPlane = 1.0f;
                    camNear.cameraType = CameraType.Game;
                    camNear.cullingMask = 1 << 0;
                    camNear.targetTexture = camRt;
                    try
                    {
                        EntryGridShardView.ApplyNeighborClampForCamera(camNear);
                        Assert.That(viewL.EffectiveRPlus, Is.EqualTo(unClampedR).Within(0.001f));
                        Assert.That(viewL.EffectiveScreenClip.z, Is.EqualTo(0f).Within(0.001f));
                    }
                    finally
                    {
                        camNear.targetTexture = null;
                    }
                }

                Assert.That(EntryGridShardView.ActiveEntryViewCount, Is.EqualTo(0));
                Assert.That(EntryGridShardView.ScratchProjectionCount, Is.EqualTo(0));
            }
            finally
            {
                camAll.targetTexture = null;
                camLeftOnly.targetTexture = null;
            }
        }

        [Test]
        public void OverlappingBodyDriversOnSameRenderer_RestoreLifoWithoutLeakingEntryGridMpb()
        {
            var bodyMat = Track(new Material(CreateSyntheticGpuGridBodyShader()));
            var styleMat = Track(new Material(CreateSyntheticEntryShader()));
            var go = Track(GameObject.CreatePrimitive(PrimitiveType.Quad));
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = bodyMat;
            mr.SetPropertyBlock(null);
            Assert.That(mr.HasPropertyBlock(), Is.False);

            var beginHook = typeof(EntryGridBodyDriver).GetMethod(
                "HandleBeginContextRendering", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var endHook = typeof(EntryGridBodyDriver).GetMethod(
                "HandleEndContextRendering", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.That(beginHook != null && endHook != null, Is.True);

            var probe = new MaterialPropertyBlock();
            using (var driverA = EntryGridBodyDriver.TryCreate(mr, styleMat))
            using (var driverB = EntryGridBodyDriver.TryCreate(mr, styleMat))
            {
                Assert.That(driverA != null && driverB != null, Is.True);
                driverA.Update(0.25f);
                driverB.Update(0.40f);

                beginHook.Invoke(null, new object[] { default(UnityEngine.Rendering.ScriptableRenderContext), null });
                Assert.That(mr.HasPropertyBlock(), Is.True);
                mr.GetPropertyBlock(probe);
                Assert.That(probe.GetVector(EntryPresentationShaderIds.EntryGridState).y, Is.EqualTo(0.40f).Within(0.0001f));

                endHook.Invoke(null, new object[] { default(UnityEngine.Rendering.ScriptableRenderContext), null });

                Assert.That(mr.HasPropertyBlock(), Is.False,
                    "Overlapping drivers on the same renderer must restore cleanly via SetPropertyBlock(null) with zero MPB leak.");
                probe.Clear();
                mr.GetPropertyBlock(probe);
                Assert.That(probe.HasVector(EntryPresentationShaderIds.EntryGridState), Is.False);
            }
        }

        [Test]
        public void ShardView_ResetSharedMeshes_DisposesUndisposedActiveHosts()
        {
            var bodyMat = Track(new Material(CreateSyntheticGpuGridBodyShader()));
            var styleMat = Track(new Material(CreateSyntheticEntryShader()));
            var go = Track(new GameObject("ResetHostActor"));
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = CreateSprite(32);
            sr.sharedMaterial = bodyMat;

            using var driver = EntryGridBodyDriver.TryCreate(sr, styleMat);
            var view = EntryGridShardView.TryCreate(sr, driver, styleMat);
            Assert.That(view, Is.Not.Null);
            driver.Update(0.15f);
            view.Apply(0.15f);
            var hostGo = view.ShardRenderer.gameObject;
            Assert.That(hostGo != null, Is.True);
            Assert.That(EntryGridShardView.ActiveEntryViewCount, Is.EqualTo(1));

            EntryGridShardView.ResetSharedMeshes();
            Assert.That(hostGo == null, Is.True, "ResetSharedMeshes must destroy undisposed active shard host GameObjects.");
            Assert.That(EntryGridShardView.ActiveEntryViewCount, Is.EqualTo(0));
            view.Dispose();
        }
    }
}
