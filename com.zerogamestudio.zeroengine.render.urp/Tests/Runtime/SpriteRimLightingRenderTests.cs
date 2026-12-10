#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using ZeroEngine.Render.Urp;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Runtime
{
    /// <summary>Core contract: the actual Render Graph route works on an unchanged opaque shader and restores the original image.</summary>
    public sealed class SpriteRimLightingRenderTests
    {
        [UnityTest]
        public IEnumerator MultiLight_KeepsOpposedContoursStableAndRestoresOriginalMaterials() => VerifyComposite();

        [UnityTest]
        public IEnumerator InnerWrap_FadesAcrossArtCellsWithoutChangingTheOuterRim() => VerifyComposite(true);

        [UnityTest]
        public IEnumerator SpatialVisibility_PreservesPivotsWorldDirectionAndTransparentSources() => VerifyComposite(true, true);

        [UnityTest]
        public IEnumerator SceneLights_IgnoreSkyDirectional_KeepLocalPointSpotAndCullingMasks() => VerifyComposite(false, false, true);

        [UnityTest]
        public IEnumerator NativeContourCore_LightsInnerGapsAndIslandsWithoutBodyFillOrExtraHdr() => VerifyComposite(false, false, true, true);

        [UnityTest]
        public IEnumerator ReferenceEdges_PreserveSceneBody_KeepOpposedSides_AndFadeOnlyNearTheContour() => VerifyComposite(true, true, false, false, true);

        [UnityTest]
        public IEnumerator MixedSubmeshMesh_LightsOpaqueSubmeshesAndSkipsTransparentSubmeshes()
        {
            Assert.That(Application.isPlaying, Is.True);
            RenderPipelineAsset previous = QualitySettings.renderPipeline;
            UniversalRenderPipelineAsset pipeline = null;
            ScriptableRendererData rendererData = null;
            SpriteRimRendererFeature feature = null;
            Scene preview = default;
            GameObject cameraHost = null, actorHost = null, lampHost = null, backdrop = null;
            Texture2D bodyTex = null, flareTex = null;
            Material opaqueMat = null, transparentMat = null, backdropMat = null;
            Mesh mixedMesh = null, reversedMesh = null, opaqueOnlyMesh = null;
            SpriteRimLightingProfile profile = null;
            var images = new List<Texture2D>();
            try
            {
                var original = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var rendererField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                if (original)
                {
                    var sourceData = (ScriptableRendererData[])rendererField.GetValue(original);
                    Assert.That(sourceData, Is.Not.Null.And.Not.Empty);
                    pipeline = Object.Instantiate(original);
                    rendererData = Object.Instantiate(sourceData[0]);
                }
                else
                {
                    rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                    pipeline = UniversalRenderPipelineAsset.Create(rendererData);
                }
                rendererData.rendererFeatures.Clear();
                feature = ScriptableObject.CreateInstance<SpriteRimRendererFeature>();
                feature.Create();
                rendererData.rendererFeatures.Add(feature);
                rendererField.SetValue(pipeline, new[] { rendererData });
                pipeline.supportsCameraDepthTexture = true;
                pipeline.supportsCameraOpaqueTexture = false;
                pipeline.supportsHDR = false;
                pipeline.msaaSampleCount = 1;
                pipeline.renderScale = 1f;
                QualitySettings.renderPipeline = pipeline;

                preview = SceneManager.CreateScene("Synthetic mixed submesh rim " + Guid.NewGuid().ToString("N"));
                cameraHost = new GameObject("Synthetic mixed camera");
                SceneManager.MoveGameObjectToScene(cameraHost, preview);
                var camera = cameraHost.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = preview;
                camera.orthographic = true;
                camera.orthographicSize = .5f;
                camera.aspect = 1;
                camera.nearClipPlane = .1f;
                camera.farClipPlane = 10;
                camera.cullingMask = 1 << 30;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.07f, .05f, .03f, 1);
                camera.transform.position = new Vector3(0, 0, -2);
                camera.transform.rotation = Quaternion.identity;
                var additionalType = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime", true);
                var additional = cameraHost.AddComponent(additionalType);
                additionalType.GetProperty("renderPostProcessing").SetValue(additional, false);
                var depthOption = additionalType.GetProperty("requiresDepthOption");
                if (depthOption != null) depthOption.SetValue(additional, Enum.Parse(depthOption.PropertyType, "On"));

                bodyTex = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                flareTex = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                var whitePixels = new Color[256];
                for (int i = 0; i < whitePixels.Length; i++) whitePixels[i] = Color.white;
                bodyTex.SetPixels(whitePixels); bodyTex.Apply();
                flareTex.SetPixels(whitePixels); flareTex.Apply();

                var opaqueShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.zerogamestudio.zeroengine.render.urp/Tests/Runtime/SpriteRimOpaqueTest.shader");
                opaqueMat = new Material(opaqueShader) { renderQueue = (int)RenderQueue.AlphaTest };
                opaqueMat.SetVector("_BaseColor", new Vector4(.2f, .2f, .2f, 1));
                opaqueMat.mainTexture = bodyTex;

                transparentMat = new Material(opaqueShader) { renderQueue = (int)RenderQueue.Transparent };
                transparentMat.SetVector("_BaseColor", new Vector4(.8f, .1f, .1f, .5f));
                transparentMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                transparentMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                transparentMat.SetInt("_ZWrite", 0);
                transparentMat.mainTexture = flareTex;

                // Backdrop coplanar behind the transparent flare quad to ensure transparent submesh never recolors background.
                backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
                SceneManager.MoveGameObjectToScene(backdrop, preview);
                backdrop.layer = 30;
                backdrop.transform.position = new Vector3(.25f, 0, .05f);
                backdrop.transform.localScale = new Vector3(.35f, .35f, 1);
                backdropMat = new Material(opaqueShader);
                backdropMat.SetVector("_BaseColor", new Vector4(.15f, .15f, .15f, 1));
                backdropMat.mainTexture = Texture2D.whiteTexture;
                backdrop.GetComponent<Renderer>().sharedMaterial = backdropMat;

                Mesh CreateQuadPairMesh(bool transparentFirst)
                {
                    var mesh = new Mesh { name = transparentFirst ? "ReversedMixedQuadMesh" : "MixedQuadMesh" };
                    // Body quad: x in [-0.3125, 0.0625], y in [-0.25, 0.25] (6x8 art cells at 16 PPU).
                    // Transparent flare quad: x in [0.1875, 0.375], y in [-0.125, 0.125] (separated on right).
                    var vertices = new[]
                    {
                        new Vector3(-.3125f, -.25f, 0), new Vector3(.0625f, -.25f, 0), new Vector3(.0625f, .25f, 0), new Vector3(-.3125f, .25f, 0),
                        new Vector3(.1875f, -.125f, 0), new Vector3(.375f, -.125f, 0), new Vector3(.375f, .125f, 0), new Vector3(.1875f, .125f, 0)
                    };
                    var uvs = new[]
                    {
                        new Vector2(0, 0), new Vector2(.375f, 0), new Vector2(.375f, .5f), new Vector2(0, .5f),
                        new Vector2(0, 0), new Vector2(.1875f, 0), new Vector2(.1875f, .25f), new Vector2(0, .25f)
                    };
                    mesh.vertices = vertices;
                    mesh.uv = uvs;
                    mesh.subMeshCount = 2;
                    int[] bodyTris = { 0, 2, 1, 0, 3, 2 };
                    int[] flareTris = { 4, 6, 5, 4, 7, 6 };
                    mesh.SetTriangles(transparentFirst ? flareTris : bodyTris, 0);
                    mesh.SetTriangles(transparentFirst ? bodyTris : flareTris, 1);
                    mesh.RecalculateBounds();
                    return mesh;
                }

                opaqueOnlyMesh = new Mesh { name = "OpaqueOnlyQuadMesh" };
                opaqueOnlyMesh.vertices = new[]
                {
                    new Vector3(-.3125f, -.25f, 0), new Vector3(.0625f, -.25f, 0), new Vector3(.0625f, .25f, 0), new Vector3(-.3125f, .25f, 0)
                };
                opaqueOnlyMesh.uv = new[] { new Vector2(0, 0), new Vector2(.375f, 0), new Vector2(.375f, .5f), new Vector2(0, .5f) };
                opaqueOnlyMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
                opaqueOnlyMesh.RecalculateBounds();

                mixedMesh = CreateQuadPairMesh(transparentFirst: false);
                reversedMesh = CreateQuadPairMesh(transparentFirst: true);

                actorHost = new GameObject("Synthetic mixed Spine-like actor");
                SceneManager.MoveGameObjectToScene(actorHost, preview);
                actorHost.layer = 30;
                var filter = actorHost.AddComponent<MeshFilter>();
                var actor = actorHost.AddComponent<MeshRenderer>();
                filter.sharedMesh = opaqueOnlyMesh;
                actor.sharedMaterials = new[] { opaqueMat };

                lampHost = new GameObject("Synthetic mixed light");
                SceneManager.MoveGameObjectToScene(lampHost, preview);
                var light = lampHost.AddComponent<SpriteRimLight>();
                light.Radius = Vector2.one * 2;
                light.LightColor = new Color(.15f, .85f, .25f, 1);
                light.Intensity = 1;
                lampHost.transform.position = new Vector3(-.6f, 0, 0);

                profile = ScriptableObject.CreateInstance<SpriteRimLightingProfile>();
                profile.InnerWrapStrength = 0;
                profile.Strength = 1;
                profile.WeakDistance = 2;
                profile.StrongDistance = 1;
                profile.StrongScale = 0;
                profile.MinimumExposure = 1;
                profile.MaximumLight = 3;
                profile.GammaBlend = true;
                profile.LimitAddedHdr = true;
                profile.ReferenceEdgeResponse = true;

                var lighting = actorHost.AddComponent<SpriteRimLighting>();
                lighting.enabled = false;
                lighting.Configure(new Renderer[] { actor }, new[] { light }, profile);
                yield return null;

                Texture2D Capture() { var tex = Render(camera); images.Add(tex); return tex; }

                // 1. Opaque-only baseline vs lit (matches Spine frame when transparent flare slot is hidden).
                var opaqueUnlit = Capture();
                lighting.enabled = true;
                lighting.UpdateLighting();
                Assert.That(lighting.ActiveTargetCount, Is.EqualTo(1));
                var opaqueLit = Capture();
                // Left edge of body quad (x = -0.3125 -> pixel x = 12..15, center y = 32).
                var bodyEdgeUnlit = opaqueUnlit.GetPixel(13, 32);
                var bodyEdgeLit = opaqueLit.GetPixel(13, 32);
                Assert.That(bodyEdgeLit.g, Is.GreaterThan(bodyEdgeUnlit.g + .1f), "Opaque-only body left edge must receive green rim light.");

                // 2. [Opaque, Transparent] (matches QR6 when transparent flare slot becomes visible).
                filter.sharedMesh = mixedMesh;
                actor.sharedMaterials = new[] { opaqueMat, transparentMat };
                lighting.enabled = false;
                var mixedUnlit = Capture();
                lighting.enabled = true;
                lighting.UpdateLighting();
                Assert.That(lighting.ActiveTargetCount, Is.EqualTo(1), "Appending a transparent submesh must not disable rim lighting on opaque submeshes.");
                var mixedLit = Capture();
                var mixedBodyEdge = mixedLit.GetPixel(13, 32);
                Assert.That(mixedBodyEdge.g, Is.GreaterThan(bodyEdgeUnlit.g + .1f), "Opaque body submesh must remain rim-lit while a transparent submesh is active.");
                Assert.That(mixedBodyEdge.g, Is.EqualTo(bodyEdgeLit.g).Within(.05f), "Toggling a transparent submesh must not drop or flicker the opaque body's rim light.");
                // Transparent flare pixel (x in [0.1875, 0.375] -> pixel x = 49, y = 32) must remain unchanged by rim lighting.
                var flareUnlit = mixedUnlit.GetPixel(49, 32);
                var flareLit = mixedLit.GetPixel(49, 32);
                Assert.That(Mathf.Abs(flareLit.r - flareUnlit.r), Is.LessThan(.004f), "Transparent submesh must retain its own blending without rim recolor.");
                Assert.That(Mathf.Abs(flareLit.g - flareUnlit.g), Is.LessThan(.004f));
                Assert.That(Mathf.Abs(flareLit.b - flareUnlit.b), Is.LessThan(.004f));

                // 3. [Transparent, Opaque] (transparent submesh at index 0, opaque body at index 1).
                filter.sharedMesh = reversedMesh;
                actor.sharedMaterials = new[] { transparentMat, opaqueMat };
                lighting.enabled = false;
                var reversedUnlit = Capture();
                lighting.enabled = true;
                lighting.UpdateLighting();
                Assert.That(lighting.ActiveTargetCount, Is.EqualTo(1), "Opaque submesh at non-zero index must still be rim-lit when submesh 0 is transparent.");
                Assert.That(lighting.GetPixelStep(actor).x, Is.GreaterThan(0f), "Pixel grid measurement must use the first eligible opaque submesh.");
                var reversedLit = Capture();
                var reversedBodyEdge = reversedLit.GetPixel(13, 32);
                Assert.That(reversedBodyEdge.g, Is.EqualTo(mixedBodyEdge.g).Within(.01f), "Non-zero opaque submesh must render identically to submesh 0.");
                var reversedFlareUnlit = reversedUnlit.GetPixel(49, 32);
                var reversedFlareLit = reversedLit.GetPixel(49, 32);
                Assert.That(Mathf.Abs(reversedFlareLit.g - reversedFlareUnlit.g), Is.LessThan(.004f));

                // 4. All transparent submeshes must still be skipped completely.
                actor.sharedMaterials = new[] { transparentMat, transparentMat };
                lighting.enabled = false;
                var allTransUnlit = Capture();
                lighting.enabled = true;
                lighting.UpdateLighting();
                Assert.That(lighting.ActiveTargetCount, Is.Zero, "A renderer with only transparent submeshes must be skipped.");
                var allTransLit = Capture();
                AssertSameImage(allTransUnlit, allTransLit, "Fully transparent multi-submesh renderers must not paint a rim.");
            }
            finally
            {
                foreach (var img in images) if (img) Object.DestroyImmediate(img);
                if (actorHost) Object.DestroyImmediate(actorHost);
                if (lampHost) Object.DestroyImmediate(lampHost);
                if (backdrop) Object.DestroyImmediate(backdrop);
                if (cameraHost) Object.DestroyImmediate(cameraHost);
                if (mixedMesh) Object.DestroyImmediate(mixedMesh);
                if (reversedMesh) Object.DestroyImmediate(reversedMesh);
                if (opaqueOnlyMesh) Object.DestroyImmediate(opaqueOnlyMesh);
                if (opaqueMat) Object.DestroyImmediate(opaqueMat);
                if (transparentMat) Object.DestroyImmediate(transparentMat);
                if (backdropMat) Object.DestroyImmediate(backdropMat);
                if (bodyTex) Object.DestroyImmediate(bodyTex);
                if (flareTex) Object.DestroyImmediate(flareTex);
                if (profile) Object.DestroyImmediate(profile);
                if (preview.IsValid()) SceneManager.UnloadSceneAsync(preview);
                QualitySettings.renderPipeline = previous;
                if (feature) Object.DestroyImmediate(feature);
                if (rendererData) Object.DestroyImmediate(rendererData);
                if (pipeline) Object.DestroyImmediate(pipeline);
            }
        }

        [UnityTest]
        public IEnumerator SilhouetteOutline_DrawsOnlyExteriorContour_SkipsInternalSeamsAndTransparentSubmeshes()
        {
            Assert.That(Application.isPlaying, Is.True);
            RenderPipelineAsset previous = QualitySettings.renderPipeline;
            UniversalRenderPipelineAsset pipeline = null; ScriptableRendererData rendererData = null; SpriteRimRendererFeature feature = null;
            Scene preview = default;
            GameObject cameraHost = null, backdrop = null, actorHost = null;
            Mesh mixedMesh = null;
            Material backdropMat = null, opaqueMat = null, transparentMat = null;
            Texture2D bodyTex = null, flareTex = null;
            var images = new List<Texture2D>();
            try
            {
                var original = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var rendererField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                if (original)
                {
                    var sourceData = (ScriptableRendererData[])rendererField.GetValue(original);
                    pipeline = Object.Instantiate(original);
                    rendererData = Object.Instantiate(sourceData[0]);
                }
                else
                {
                    rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                    pipeline = UniversalRenderPipelineAsset.Create(rendererData);
                }
                var featuresField = typeof(ScriptableRendererData).GetField("m_RendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic);
                var list = new List<ScriptableRendererFeature>((List<ScriptableRendererFeature>)featuresField.GetValue(rendererData));
                list.RemoveAll(item => item is SpriteRimRendererFeature);
                feature = ScriptableObject.CreateInstance<SpriteRimRendererFeature>();
                list.Add(feature); featuresField.SetValue(rendererData, list);
                rendererData.SetDirty();
                rendererField.SetValue(pipeline, new[] { rendererData });
                pipeline.supportsHDR = true;
                pipeline.supportsCameraDepthTexture = true;
                QualitySettings.renderPipeline = pipeline;

                preview = SceneManager.CreateScene("SpriteSilhouetteOutlineRenderPreview");
                cameraHost = new GameObject("Outline camera"); SceneManager.MoveGameObjectToScene(cameraHost, preview);
                cameraHost.transform.position = new Vector3(0, 0, -5);
                var camera = cameraHost.AddComponent<Camera>();
                camera.orthographic = true; camera.orthographicSize = .5f; camera.nearClipPlane = .1f; camera.farClipPlane = 20;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.01f, .01f, .01f, 1);
                camera.allowHDR = true; camera.allowMSAA = false;
                var cameraData = camera.GetUniversalAdditionalCameraData();
                cameraData.renderPostProcessing = false; cameraData.requiresDepthTexture = true; cameraData.SetRenderer(0);

                var unlit = Shader.Find("Universal Render Pipeline/Unlit");
                Assert.That(unlit, Is.Not.Null);
                backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad); SceneManager.MoveGameObjectToScene(backdrop, preview);
                backdrop.transform.position = new Vector3(0, 0, .4f); backdrop.transform.localScale = Vector3.one * 4;
                backdropMat = new Material(unlit) { color = new Color(.01f, .01f, .01f, 1) };
                backdrop.GetComponent<Renderer>().sharedMaterial = backdropMat;

                // 20x20 part texture: 2px transparent border around a 16x16 opaque body (like Spine atlas regions).
                bodyTex = new Texture2D(20, 20, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < 20; y++)
                    for (int x = 0; x < 20; x++)
                        bodyTex.SetPixel(x, y, x >= 2 && x < 18 && y >= 2 && y < 18 ? new Color(.12f, .12f, .12f, 1) : Color.clear);
                bodyTex.Apply();

                flareTex = new Texture2D(8, 8, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                        flareTex.SetPixel(x, y, new Color(.8f, .1f, .1f, .5f));
                flareTex.Apply();

                opaqueMat = new Material(unlit);
                opaqueMat.SetTexture("_BaseMap", bodyTex); opaqueMat.SetTexture("_MainTex", bodyTex);
                opaqueMat.SetColor("_BaseColor", Color.white);
                opaqueMat.SetFloat("_AlphaClip", 1); opaqueMat.SetFloat("_Cutoff", .5f);
                opaqueMat.EnableKeyword("_ALPHATEST_ON");
                opaqueMat.renderQueue = (int)RenderQueue.AlphaTest;

                transparentMat = new Material(unlit);
                transparentMat.SetTexture("_BaseMap", flareTex); transparentMat.SetTexture("_MainTex", flareTex);
                transparentMat.SetColor("_BaseColor", Color.white);
                transparentMat.SetFloat("_Surface", 1);
                transparentMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                transparentMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                transparentMat.SetInt("_ZWrite", 0);
                transparentMat.renderQueue = (int)RenderQueue.Transparent;

                // Submesh 0: two overlapping opaque Spine-like quads; Submesh 1: transparent flare sticking out on the right.
                // 64px viewport spans [-0.5, +0.5], 1px = 1/64 = 0.015625.
                // Part A: x in [-16/64, +4/64] (opaque x = 18..33), Part B: x in [-4/64, +16/64] (opaque x = 30..45).
                // Combined opaque silhouette spans x = 18..45, y = 24..39; internal seam sits at x = 29..33.
                const float px = 1f / 64f;
                mixedMesh = new Mesh
                {
                    vertices = new[]
                    {
                        // Part A
                        new Vector3(-16 * px, -10 * px, 0f), new Vector3(4 * px, -10 * px, 0f),
                        new Vector3(4 * px, 10 * px, 0f),    new Vector3(-16 * px, 10 * px, 0f),
                        // Part B (overlapping right on top of Part A)
                        new Vector3(-4 * px, -10 * px, -0.001f), new Vector3(16 * px, -10 * px, -0.001f),
                        new Vector3(16 * px, 10 * px, -0.001f),  new Vector3(-4 * px, 10 * px, -0.001f),
                        // Transparent flare sticking out to the right (x = 50..57)
                        new Vector3(18 * px, -4 * px, -0.002f), new Vector3(26 * px, -4 * px, -0.002f),
                        new Vector3(26 * px, 4 * px, -0.002f),  new Vector3(18 * px, 4 * px, -0.002f),
                    },
                    uv = new[]
                    {
                        new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                        new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                        new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                    },
                    colors = new[]
                    {
                        Color.white, Color.white, Color.white, Color.white,
                        Color.white, Color.white, Color.white, Color.white,
                        Color.white, Color.white, Color.white, Color.white,
                    },
                    subMeshCount = 2
                };
                mixedMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 }, 0);
                mixedMesh.SetTriangles(new[] { 8, 10, 9, 8, 11, 10 }, 1);
                mixedMesh.RecalculateBounds();

                actorHost = new GameObject("Overlapping Spine actor"); SceneManager.MoveGameObjectToScene(actorHost, preview);
                var filter = actorHost.AddComponent<MeshFilter>(); filter.sharedMesh = mixedMesh;
                var actor = actorHost.AddComponent<MeshRenderer>(); actor.sharedMaterials = new[] { opaqueMat, transparentMat };
                yield return null;

                Texture2D Capture() { var image = Render(camera); images.Add(image); return image; }

                SpriteSilhouetteOutlineRegistry.ClearAll();
                var baseline = Capture();

                // Activate silhouette outline with NO rim lights in the scene (proving independence from SpriteRimLighting).
                var hdrBlue = new Color(0.25f, 1.3f, 2.8f, 1f);
                SpriteSilhouetteOutlineRegistry.SetOutline(actor, hdrBlue, pixelWidth: 1);
                var outlined = Capture();
                Assert.That(SpriteSilhouetteOutlineRegistry.LastDrawnCount, Is.EqualTo(1));

                // 1. Exterior pixels just outside the unified opaque silhouette (x = 17 and x = 46, y = 32) must receive HDR blue outline.
                var leftOuter = outlined.GetPixel(17, 32);
                var rightOuter = outlined.GetPixel(46, 32);
                Assert.That(leftOuter.b, Is.GreaterThan(1.5f), "Left exterior silhouette pixel must receive HDR blue outline.");
                Assert.That(rightOuter.b, Is.GreaterThan(1.5f), "Right exterior silhouette pixel must receive HDR blue outline.");

                // 2. Internal overlapping part-seam pixels (x = 29, 30, 33, y = 32) must stay completely untouched (no internal outline!).
                foreach (int seamX in new[] { 29, 30, 33 })
                {
                    var basePx = baseline.GetPixel(seamX, 32);
                    var outPx = outlined.GetPixel(seamX, 32);
                    Assert.That(Mathf.Abs(outPx.b - basePx.b), Is.LessThan(.005f),
                        $"Internal Spine seam at x={seamX} must NOT be outlined.");
                }

                // 3. Exterior pixel right beside the transparent flare submesh (x = 58, y = 32) must NOT be outlined.
                var flareOuterBase = baseline.GetPixel(58, 32);
                var flareOuter = outlined.GetPixel(58, 32);
                Assert.That(Mathf.Abs(flareOuter.b - flareOuterBase.b), Is.LessThan(.005f),
                    "Transparent submesh must not generate a silhouette outline.");

                // 4. Clearing outline restores exact baseline.
                SpriteSilhouetteOutlineRegistry.ClearOutline(actor);
                var cleared = Capture();
                Assert.That(SpriteSilhouetteOutlineRegistry.LastDrawnCount, Is.EqualTo(0));
                AssertSameImage(baseline, cleared, "Clearing silhouette outline must restore exact baseline image.");
            }
            finally
            {
                SpriteSilhouetteOutlineRegistry.ClearAll();
                foreach (var img in images) if (img) Object.DestroyImmediate(img);
                if (actorHost) Object.DestroyImmediate(actorHost);
                if (backdrop) Object.DestroyImmediate(backdrop);
                if (cameraHost) Object.DestroyImmediate(cameraHost);
                if (mixedMesh) Object.DestroyImmediate(mixedMesh);
                if (opaqueMat) Object.DestroyImmediate(opaqueMat);
                if (transparentMat) Object.DestroyImmediate(transparentMat);
                if (backdropMat) Object.DestroyImmediate(backdropMat);
                if (bodyTex) Object.DestroyImmediate(bodyTex);
                if (flareTex) Object.DestroyImmediate(flareTex);
                if (preview.IsValid()) SceneManager.UnloadSceneAsync(preview);
                QualitySettings.renderPipeline = previous;
                if (feature) Object.DestroyImmediate(feature);
                if (rendererData) Object.DestroyImmediate(rendererData);
                if (pipeline) Object.DestroyImmediate(pipeline);
            }
        }

        [UnityTest]
        public IEnumerator SilhouetteOutline_LitMode_MatchesUrpLitSurfaceUnderAmbientMainAndAdditionalLights()
        {
            Assert.That(Application.isPlaying, Is.True);
            RenderPipelineAsset previous = QualitySettings.renderPipeline;
            AmbientMode previousAmbientMode = RenderSettings.ambientMode;
            Color previousAmbientLight = RenderSettings.ambientLight;
            UniversalRenderPipelineAsset pipeline = null; ScriptableRendererData rendererData = null; SpriteRimRendererFeature feature = null;
            Scene preview = default;
            GameObject cameraHost = null, backdrop = null, actorHost = null, refQuad = null, mainLightObj = null, pointLightObj = null;
            Mesh actorMesh = null;
            Material backdropMat = null, actorMat = null, refLitMat = null;
            Texture2D bodyTex = null;
            var images = new List<Texture2D>();
            try
            {
                var original = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var rendererField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                if (original)
                {
                    var sourceData = (ScriptableRendererData[])rendererField.GetValue(original);
                    pipeline = Object.Instantiate(original);
                    rendererData = Object.Instantiate(sourceData[0]);
                }
                else
                {
                    rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                    pipeline = UniversalRenderPipelineAsset.Create(rendererData);
                }
                var featuresField = typeof(ScriptableRendererData).GetField("m_RendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic);
                var list = new List<ScriptableRendererFeature>((List<ScriptableRendererFeature>)featuresField.GetValue(rendererData));
                list.RemoveAll(item => item is SpriteRimRendererFeature);
                feature = ScriptableObject.CreateInstance<SpriteRimRendererFeature>();
                list.Add(feature); featuresField.SetValue(rendererData, list);
                rendererData.SetDirty();
                rendererField.SetValue(pipeline, new[] { rendererData });
                pipeline.supportsHDR = true;
                pipeline.supportsCameraDepthTexture = true;
                typeof(UniversalRenderPipelineAsset).GetField("m_MainLightRenderingMode", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(pipeline, LightRenderingMode.PerPixel);
                typeof(UniversalRenderPipelineAsset).GetField("m_AdditionalLightsRenderingMode", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(pipeline, LightRenderingMode.PerPixel);
                pipeline.maxAdditionalLightsCount = 8;
                QualitySettings.renderPipeline = pipeline;

                preview = SceneManager.CreateScene("SpriteSilhouetteOutlineLitParity");
                SceneManager.SetActiveScene(preview);
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.21f, 0.23f, 0.26f, 1f);

                cameraHost = new GameObject("Lit parity camera"); SceneManager.MoveGameObjectToScene(cameraHost, preview);
                cameraHost.transform.position = new Vector3(0, 0, -5);
                var camera = cameraHost.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = preview;
                camera.orthographic = true; camera.orthographicSize = .5f; camera.aspect = 1f; camera.nearClipPlane = .1f; camera.farClipPlane = 20;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.01f, .01f, .01f, 1);
                camera.allowHDR = true; camera.allowMSAA = false;
                camera.cullingMask = 1 << 30;
                var cameraData = camera.GetUniversalAdditionalCameraData();
                cameraData.renderPostProcessing = false; cameraData.requiresDepthTexture = true; cameraData.SetRenderer(0);

                var unlit = Shader.Find("Universal Render Pipeline/Unlit");
                var urpLit = Shader.Find("Universal Render Pipeline/Lit");
                Assert.That(unlit, Is.Not.Null);
                Assert.That(urpLit, Is.Not.Null);

                backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad); SceneManager.MoveGameObjectToScene(backdrop, preview);
                backdrop.layer = 30;
                backdrop.transform.position = new Vector3(0, 0, .4f); backdrop.transform.localScale = Vector3.one * 4;
                backdropMat = new Material(unlit) { color = new Color(.01f, .01f, .01f, 1) };
                backdrop.GetComponent<Renderer>().sharedMaterial = backdropMat;

                bodyTex = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                        bodyTex.SetPixel(x, y, x >= 2 && x < 14 && y >= 2 && y < 14 ? new Color(.1f, .1f, .1f, 1) : Color.clear);
                bodyTex.Apply();

                actorMat = new Material(unlit);
                actorMat.SetTexture("_BaseMap", bodyTex); actorMat.SetTexture("_MainTex", bodyTex);
                actorMat.SetColor("_BaseColor", Color.white);
                actorMat.SetFloat("_AlphaClip", 1); actorMat.SetFloat("_Cutoff", .5f);
                actorMat.EnableKeyword("_ALPHATEST_ON");
                actorMat.renderQueue = (int)RenderQueue.AlphaTest;

                // Actor centered at x = 0; opaque body spans x in [-6/64, +6/64] (pixels 26..37),
                // so right exterior outline pixel is at x = 38 (world x ≈ +0.1016, y = 0).
                const float px = 1f / 64f;
                actorMesh = new Mesh
                {
                    vertices = new[]
                    {
                        new Vector3(-8 * px, -8 * px, 0f), new Vector3(8 * px, -8 * px, 0f),
                        new Vector3(8 * px, 8 * px, 0f),   new Vector3(-8 * px, 8 * px, 0f),
                    },
                    uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) },
                    normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back },
                    colors = new[] { Color.white, Color.white, Color.white, Color.white },
                };
                actorMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
                actorMesh.RecalculateBounds();

                actorHost = new GameObject("Lit outline actor"); SceneManager.MoveGameObjectToScene(actorHost, preview);
                actorHost.layer = 30;
                var filter = actorHost.AddComponent<MeshFilter>(); filter.sharedMesh = actorMesh;
                var actor = actorHost.AddComponent<MeshRenderer>(); actor.sharedMaterial = actorMat;

                // Exact POB SuperArmorLevel.I HDR blue and OutlineThickness = 0.5.
                var superArmorBlue = new Color(0.266666651f, 0.6770314f, 2.99607849f, 1f);
                const float outlineThickness = 0.5f;

                // Reference URP Lit quad configured identically to POBLit (Specular workflow, Specular=(0,0,0), Smoothness=0,
                // Albedo = superArmorBlue.linear * outlineThickness) placed right beside the right outline edge at x = +10/64 (pixel 42).
                refQuad = GameObject.CreatePrimitive(PrimitiveType.Quad); SceneManager.MoveGameObjectToScene(refQuad, preview);
                refQuad.layer = 30;
                refQuad.transform.position = new Vector3(10 * px, 0f, 0f);
                refQuad.transform.localScale = new Vector3(4 * px, 12 * px, 1f);
                refLitMat = new Material(urpLit);
                refLitMat.SetFloat("_WorkflowMode", 0f); // Specular
                refLitMat.EnableKeyword("_SPECULAR_SETUP");
                refLitMat.SetColor("_SpecColor", Color.black);
                refLitMat.SetFloat("_Smoothness", 0f);
                refLitMat.SetFloat("_EnvironmentReflections", 0f);
                refLitMat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
                refLitMat.SetFloat("_SpecularHighlights", 0f);
                refLitMat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                Color scaledBaseColor = QualitySettings.activeColorSpace == ColorSpace.Linear
                    ? (superArmorBlue.linear * outlineThickness).gamma
                    : superArmorBlue * outlineThickness;
                scaledBaseColor.a = 1f;
                refLitMat.SetColor("_BaseColor", scaledBaseColor);
                refQuad.GetComponent<Renderer>().sharedMaterial = refLitMat;

                // Main directional light illuminating the front (-Z) face.
                mainLightObj = new GameObject("Main light"); SceneManager.MoveGameObjectToScene(mainLightObj, preview);
                var mainLight = mainLightObj.AddComponent<Light>();
                mainLight.type = LightType.Directional;
                mainLight.color = new Color(0.95f, 0.92f, 1f, 1f);
                mainLight.intensity = 0.25f;
                mainLight.shadows = LightShadows.None;
                mainLight.cullingMask = 1 << 30;
                mainLightObj.transform.rotation = Quaternion.Euler(20f, 0f, 0f);

                // Additional point light centered right between the outline pixel (x = +6.5/64) and reference quad (x = +10/64).
                pointLightObj = new GameObject("Point light"); SceneManager.MoveGameObjectToScene(pointLightObj, preview);
                var pointLight = pointLightObj.AddComponent<Light>();
                pointLight.type = LightType.Point;
                pointLight.color = new Color(0.8f, 0.95f, 1f, 1f);
                pointLight.intensity = 0.6f;
                pointLight.range = 4f;
                pointLight.shadows = LightShadows.None;
                pointLight.cullingMask = 1 << 30;
                pointLightObj.transform.position = new Vector3(8.25f * px, 0f, -1.2f);
                yield return null;

                Texture2D Capture() { var image = Render(camera); images.Add(image); return image; }

                SpriteSilhouetteOutlineRegistry.ClearAll();

                // 1. Lit mode with colorScale = 0.5 must match the adjacent URP Lit reference quad under ambient + main + point light.
                SpriteSilhouetteOutlineRegistry.SetOutline(actor, superArmorBlue, pixelWidth: 1, lit: true, colorScale: outlineThickness);
                var litWithPoint = Capture();
                var outlinePx = litWithPoint.GetPixel(38, 32);
                var refPx = litWithPoint.GetPixel(42, 32);
                Assert.That(outlinePx.b, Is.GreaterThan(0.5f), "Lit outline should still render clearly visible blue.");
                Assert.That(outlinePx.r, Is.EqualTo(refPx.r).Within(0.01f), $"Lit outline R ({outlinePx.r}) must match URP Lit R ({refPx.r}).");
                Assert.That(outlinePx.g, Is.EqualTo(refPx.g).Within(0.01f), $"Lit outline G ({outlinePx.g}) must match URP Lit G ({refPx.g}).");
                Assert.That(outlinePx.b, Is.EqualTo(refPx.b).Within(0.02f), $"Lit outline B ({outlinePx.b}) must match URP Lit B ({refPx.b}).");

                // 2. Disabling the additional point light must dim both the outline and the URP Lit quad together.
                pointLight.enabled = false;
                yield return null;
                var litNoPoint = Capture();
                var outlineNoPoint = litNoPoint.GetPixel(38, 32);
                var refNoPoint = litNoPoint.GetPixel(42, 32);
                Assert.That(outlineNoPoint.b, Is.LessThan(outlinePx.b * 0.85f), "Additional point light must contribute to lit silhouette outline.");
                Assert.That(outlineNoPoint.r, Is.EqualTo(refNoPoint.r).Within(0.005f), $"Without point light, outline R ({outlineNoPoint.r}) must match URP Lit R ({refNoPoint.r}).");
                Assert.That(outlineNoPoint.g, Is.EqualTo(refNoPoint.g).Within(0.005f), $"Without point light, outline G ({outlineNoPoint.g}) must match URP Lit G ({refNoPoint.g}).");
                Assert.That(outlineNoPoint.b, Is.EqualTo(refNoPoint.b).Within(0.01f), $"Without point light, outline B ({outlineNoPoint.b}) must match URP Lit B ({refNoPoint.b}).");

                // 3. Unlit mode remains much brighter than lit scaled mode (confirming root cause of previous HDR blowout).
                SpriteSilhouetteOutlineRegistry.SetOutline(actor, superArmorBlue, pixelWidth: 1, lit: false, colorScale: 1f);
                var unlitFrame = Capture();
                var unlitPx = unlitFrame.GetPixel(38, 32);
                Assert.That(unlitPx.b, Is.GreaterThan(outlinePx.b * 2.0f), "Unlit HDR outline should stay significantly brighter than scene-lit scaled outline.");
                Assert.That(unlitPx.b, Is.GreaterThan(outlineNoPoint.b * 3.5f), "Unlit HDR outline should stay far brighter than ambient+main lit outline.");
            }
            finally
            {
                SpriteSilhouetteOutlineRegistry.ClearAll();
                RenderSettings.ambientMode = previousAmbientMode;
                RenderSettings.ambientLight = previousAmbientLight;
                foreach (var img in images) if (img) Object.DestroyImmediate(img);
                if (actorHost) Object.DestroyImmediate(actorHost);
                if (refQuad) Object.DestroyImmediate(refQuad);
                if (mainLightObj) Object.DestroyImmediate(mainLightObj);
                if (pointLightObj) Object.DestroyImmediate(pointLightObj);
                if (backdrop) Object.DestroyImmediate(backdrop);
                if (cameraHost) Object.DestroyImmediate(cameraHost);
                if (actorMesh) Object.DestroyImmediate(actorMesh);
                if (actorMat) Object.DestroyImmediate(actorMat);
                if (refLitMat) Object.DestroyImmediate(refLitMat);
                if (backdropMat) Object.DestroyImmediate(backdropMat);
                if (bodyTex) Object.DestroyImmediate(bodyTex);
                if (preview.IsValid()) SceneManager.UnloadSceneAsync(preview);
                QualitySettings.renderPipeline = previous;
                if (feature) Object.DestroyImmediate(feature);
                if (rendererData) Object.DestroyImmediate(rendererData);
                if (pipeline) Object.DestroyImmediate(pipeline);
            }
        }

        [UnityTest]
        public IEnumerator DistantPerspective_OccludedRimOutlineAndHighlightGuard_NeverBleedThroughForegroundActor()
        {
            Assert.That(Application.isPlaying, Is.True);
            RenderPipelineAsset previous = QualitySettings.renderPipeline;
            UniversalRenderPipelineAsset pipeline = null;
            ScriptableRendererData rendererData = null;
            SpriteRimRendererFeature rimFeature = null;
            CharacterHighlightGuardRendererFeature guardFeature = null;
            Scene preview = default;
            GameObject cameraHost = null, fgHost = null, bgHost = null, lampHost = null, volumeHost = null;
            Texture2D tex = null;
            Sprite sprite = null;
            Material fgMat = null, bgMat = null;
            SpriteRimLightingProfile profile = null;
            VolumeProfile volumeProfile = null;
            var images = new List<Texture2D>();
            try
            {
                var original = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var rendererField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                if (original)
                {
                    var sourceData = (ScriptableRendererData[])rendererField.GetValue(original);
                    pipeline = Object.Instantiate(original);
                    rendererData = Object.Instantiate(sourceData[0]);
                }
                else
                {
                    var universalData = ScriptableObject.CreateInstance<UniversalRendererData>();
                    universalData.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>("Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset");
                    rendererData = universalData;
                    pipeline = UniversalRenderPipelineAsset.Create(rendererData);
                }
                if (rendererData is UniversalRendererData urd && !urd.postProcessData)
                    urd.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>("Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset");
                var featuresField = typeof(ScriptableRendererData).GetField("m_RendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic);
                var list = new List<ScriptableRendererFeature>((List<ScriptableRendererFeature>)featuresField.GetValue(rendererData));
                list.RemoveAll(item => item is SpriteRimRendererFeature || item is CharacterHighlightGuardRendererFeature);
                rimFeature = ScriptableObject.CreateInstance<SpriteRimRendererFeature>();
                guardFeature = ScriptableObject.CreateInstance<CharacterHighlightGuardRendererFeature>();
                typeof(CharacterHighlightGuardRendererFeature).GetField("restoreAfterPostProcess", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(guardFeature, false);
                rimFeature.Create();
                guardFeature.Create();
                list.Add(rimFeature);
                list.Add(guardFeature);
                featuresField.SetValue(rendererData, list);
                rendererData.SetDirty();
                rendererField.SetValue(pipeline, new[] { rendererData });
                pipeline.supportsHDR = true;
                pipeline.supportsCameraDepthTexture = true;
                pipeline.msaaSampleCount = 1;
                QualitySettings.renderPipeline = pipeline;

                preview = SceneManager.CreateScene("DistantPerspectiveOcclusion " + Guid.NewGuid().ToString("N"));
                cameraHost = new GameObject("Distant perspective camera");
                SceneManager.MoveGameObjectToScene(cameraHost, preview);
                // Matches POB's real distant perspective camera (near=0.01, far=500, distance=50, fov=25).
                cameraHost.transform.position = new Vector3(0f, 0f, -50f);
                var camera = cameraHost.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = preview;
                camera.orthographic = false;
                camera.fieldOfView = 25f;
                camera.aspect = 1f;
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = 500f;
                camera.cullingMask = 1 << 30;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.02f, 0.02f, 0.03f, 1f);
                camera.allowHDR = true;
                camera.allowMSAA = false;
                var cameraData = camera.GetUniversalAdditionalCameraData();
                cameraData.renderPostProcessing = false;
                cameraData.requiresDepthTexture = true;
                cameraData.SetRenderer(0);

                tex = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                var whitePixels = new Color[256];
                for (int i = 0; i < whitePixels.Length; i++) whitePixels[i] = Color.white;
                tex.SetPixels(whitePixels);
                tex.Apply();
                // 16px at PPU=2 => 8x8 world units (each art pixel = 0.5 world units, ~1.4 screen pixels at d=50).
                sprite = Sprite.Create(tex, new Rect(0, 0, 16, 16), new Vector2(0.5f, 0.5f), 2f);

                var opaqueShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.zerogamestudio.zeroengine.render.urp/Tests/Runtime/SpriteRimOpaqueTest.shader");
                Assert.That(opaqueShader, Is.Not.Null);
                fgMat = new Material(opaqueShader) { renderQueue = (int)RenderQueue.AlphaTest };
                fgMat.SetVector("_BaseColor", new Vector4(0.18f, 0.18f, 0.18f, 1f));
                bgMat = new Material(opaqueShader) { renderQueue = (int)RenderQueue.AlphaTest };
                bgMat.SetVector("_BaseColor", new Vector4(0.18f, 0.18f, 0.18f, 1f));

                // Foreground covers x in [-6, +2], background covers x in [-2, +6] -> overlap in [-2, +2].
                fgHost = new GameObject("Foreground actor");
                SceneManager.MoveGameObjectToScene(fgHost, preview);
                fgHost.layer = 30;
                fgHost.transform.position = new Vector3(-2f, 0f, 0f);
                var fgRenderer = fgHost.AddComponent<SpriteRenderer>();
                fgRenderer.sprite = sprite;
                fgRenderer.sharedMaterial = fgMat;

                bgHost = new GameObject("Background actor");
                SceneManager.MoveGameObjectToScene(bgHost, preview);
                bgHost.layer = 30;
                bgHost.transform.position = new Vector3(2f, 0f, 2f);
                var bgRenderer = bgHost.AddComponent<SpriteRenderer>();
                bgRenderer.sprite = sprite;
                bgRenderer.sharedMaterial = bgMat;

                lampHost = new GameObject("Red rim light");
                SceneManager.MoveGameObjectToScene(lampHost, preview);
                var rimLight = lampHost.AddComponent<SpriteRimLight>();
                rimLight.Shape = LightType.Point;
                rimLight.Radius = new Vector2(20f, 20f);
                rimLight.LightColor = new Color(1f, 0.12f, 0.06f, 1f);
                rimLight.Intensity = 2f;
                lampHost.transform.position = new Vector3(-6f, 0f, 1.5f);

                profile = ScriptableObject.CreateInstance<SpriteRimLightingProfile>();
                profile.Strength = 1f;
                profile.WeakDistance = 2f;
                profile.StrongDistance = 2f;
                profile.InnerWrapStrength = 0f;

                var bgRim = bgHost.AddComponent<SpriteRimLighting>();
                bgRim.Configure(new Renderer[] { bgRenderer }, new[] { rimLight }, profile);
                bgRim.enabled = false;
                yield return null;

                Texture2D Capture() { var image = Render(camera); images.Add(image); return image; }

                // Verify both BaseShip NPC spacing (z=2.0) and close combat spacing (z=0.025).
                foreach (float bgZ in new[] { 2.0f, 0.025f })
                {
                    bgHost.transform.position = new Vector3(2f, 0f, bgZ);
                    bgRim.enabled = false;
                    SpriteSilhouetteOutlineRegistry.ClearAll();
                    CharacterHighlightGuardRegistry.ResetPlay();
                    yield return null;
                    var baseline = Capture();

                    // 1. Rim light on the LEFT of bg (occluded by fg across x in [-2, +2]) must NOT bleed onto fg.
                    lampHost.transform.position = new Vector3(-6f, 0f, bgZ);
                    bgRim.enabled = true;
                    bgRim.UpdateLighting();
                    var rimLeft = Capture();

                    float maxFgRimDelta = 0f;
                    for (int x = 18; x <= 35; x++)
                        maxFgRimDelta = Mathf.Max(maxFgRimDelta, Mathf.Abs(rimLeft.GetPixel(x, 32).r - baseline.GetPixel(x, 32).r));
                    Assert.That(maxFgRimDelta, Is.LessThan(0.005f),
                        $"Background rim at z={bgZ} must not bleed through foreground actor under distant near=0.01 perspective (maxFgRimDelta={maxFgRimDelta}).");

                    // Rim light on the RIGHT of bg (unoccluded right edge) MUST still render.
                    lampHost.transform.position = new Vector3(10f, 0f, bgZ);
                    bgRim.UpdateLighting();
                    var rimRight = Capture();
                    float maxBgVisibleRimDelta = 0f;
                    for (int x = 44; x <= 51; x++)
                        maxBgVisibleRimDelta = Mathf.Max(maxBgVisibleRimDelta, rimRight.GetPixel(x, 32).r - baseline.GetPixel(x, 32).r);
                    Assert.That(maxBgVisibleRimDelta, Is.GreaterThan(0.15f),
                        $"Background visible right edge at z={bgZ} must still receive rim lighting (delta={maxBgVisibleRimDelta}).");

                    // 2. Silhouette outline on bg must NOT bleed onto fg, while its visible right exterior outline MUST render.
                    bgRim.enabled = false;
                    var hdrBlue = new Color(0.25f, 1.3f, 2.8f, 1f);
                    SpriteSilhouetteOutlineRegistry.SetOutline(bgRenderer, hdrBlue, pixelWidth: 2);
                    var outlined = Capture();
                    Assert.That(SpriteSilhouetteOutlineRegistry.LastDrawnCount, Is.EqualTo(1));

                    float maxFgOutlineDelta = 0f;
                    for (int x = 18; x <= 35; x++)
                        maxFgOutlineDelta = Mathf.Max(maxFgOutlineDelta, Mathf.Abs(outlined.GetPixel(x, 32).b - baseline.GetPixel(x, 32).b));
                    Assert.That(maxFgOutlineDelta, Is.LessThan(0.005f),
                        $"Background silhouette outline at z={bgZ} must not bleed through foreground actor (maxFgOutlineDelta={maxFgOutlineDelta}).");

                    float maxBgVisibleOutlineBlue = 0f;
                    for (int x = 47; x <= 55; x++)
                        maxBgVisibleOutlineBlue = Mathf.Max(maxBgVisibleOutlineBlue, outlined.GetPixel(x, 32).b - baseline.GetPixel(x, 32).b);
                    Assert.That(maxBgVisibleOutlineBlue, Is.GreaterThan(1.0f),
                        $"Background visible right exterior silhouette outline at z={bgZ} must render (deltaB={maxBgVisibleOutlineBlue}).");

                    SpriteSilhouetteOutlineRegistry.ClearAll();
                }

                // 3. Highlight guard registered ONLY on background actor at z=2 must NOT compress an unguarded bright-white foreground actor at z=0.
                bgHost.transform.position = new Vector3(2f, 0f, 2f);
                fgMat.SetVector("_BaseColor", new Vector4(2.5f, 2.5f, 2.5f, 1f));
                bgMat.SetVector("_BaseColor", new Vector4(2.5f, 2.5f, 2.5f, 1f));
                volumeHost = new GameObject("Bloom volume");
                SceneManager.MoveGameObjectToScene(volumeHost, preview);
                var volume = volumeHost.AddComponent<Volume>();
                volume.isGlobal = true;
                volume.priority = 100f;
                volumeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
                var bloom = volumeProfile.Add<Bloom>(true);
                bloom.active = true;
                bloom.intensity.Override(3.5f);
                bloom.threshold.Override(0.8f);
                bloom.scatter.Override(0f);
                bloom.maxIterations.Override(1);
                volume.sharedProfile = volumeProfile;
                cameraData.renderPostProcessing = true;
                CharacterHighlightGuardRegistry.ResetPlay();
                CharacterHighlightGuardRegistry.ClearSupportedShaderNames();
                yield return null;
                VolumeManager.instance.Update(camera.transform, cameraData.volumeLayerMask);

                var unguardedPost = Capture();
                CharacterHighlightGuardRegistry.Register(bgRenderer);
                var guardedPost = Capture();
                Assert.That(CharacterHighlightGuardRendererFeature.LastDrawnRendererCount, Is.EqualTo(1));

                float fgOverlapDelta = Mathf.Abs(guardedPost.GetPixel(29, 32).r - unguardedPost.GetPixel(29, 32).r);
                Assert.That(fgOverlapDelta, Is.LessThan(0.02f),
                    $"Background highlight guard must not compress overlapping unguarded foreground pixels (delta={fgOverlapDelta}).");

                float bgVisibleDrop = unguardedPost.GetPixel(44, 32).r - guardedPost.GetPixel(44, 32).r;
                Assert.That(bgVisibleDrop, Is.GreaterThan(0.15f),
                    $"Guarded background actor's visible pixels must still be compressed (drop={bgVisibleDrop}).");
            }
            finally
            {
                SpriteSilhouetteOutlineRegistry.ClearAll();
                CharacterHighlightGuardRegistry.ResetPlay();
                foreach (var img in images) if (img) Object.DestroyImmediate(img);
                if (volumeHost) Object.DestroyImmediate(volumeHost);
                if (volumeProfile) Object.DestroyImmediate(volumeProfile);
                if (lampHost) Object.DestroyImmediate(lampHost);
                if (bgHost) Object.DestroyImmediate(bgHost);
                if (fgHost) Object.DestroyImmediate(fgHost);
                if (cameraHost) Object.DestroyImmediate(cameraHost);
                if (profile) Object.DestroyImmediate(profile);
                if (fgMat) Object.DestroyImmediate(fgMat);
                if (bgMat) Object.DestroyImmediate(bgMat);
                if (sprite) Object.DestroyImmediate(sprite);
                if (tex) Object.DestroyImmediate(tex);
                if (preview.IsValid()) SceneManager.UnloadSceneAsync(preview);
                QualitySettings.renderPipeline = previous;
                if (rimFeature) Object.DestroyImmediate(rimFeature);
                if (guardFeature) Object.DestroyImmediate(guardFeature);
                if (rendererData) Object.DestroyImmediate(rendererData);
                if (pipeline) Object.DestroyImmediate(pipeline);
            }
        }

        [UnityTest]
        public IEnumerator ObliqueReflectionPerspective_OccludedRimAndOutline_ClipForegroundAndRenderAgainstSkybox()
        {
            Assert.That(Application.isPlaying, Is.True);
            RenderPipelineAsset previous = QualitySettings.renderPipeline;
            UniversalRenderPipelineAsset pipeline = null;
            ScriptableRendererData rendererData = null;
            SpriteRimRendererFeature rimFeature = null;
            Scene preview = default;
            GameObject cameraHost = null, fgHost = null, bgHost = null, lampHost = null;
            Texture2D tex = null;
            Sprite sprite = null;
            Material fgMat = null, bgMat = null;
            SpriteRimLightingProfile profile = null;
            var images = new List<Texture2D>();
            try
            {
                var original = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var rendererField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                if (original)
                {
                    var sourceData = (ScriptableRendererData[])rendererField.GetValue(original);
                    pipeline = Object.Instantiate(original);
                    rendererData = Object.Instantiate(sourceData[0]);
                }
                else
                {
                    rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                    pipeline = UniversalRenderPipelineAsset.Create(rendererData);
                }
                var featuresField = typeof(ScriptableRendererData).GetField("m_RendererFeatures", BindingFlags.Instance | BindingFlags.NonPublic);
                var list = new List<ScriptableRendererFeature>((List<ScriptableRendererFeature>)featuresField.GetValue(rendererData));
                list.RemoveAll(item => item is SpriteRimRendererFeature);
                rimFeature = ScriptableObject.CreateInstance<SpriteRimRendererFeature>();
                list.Add(rimFeature);
                featuresField.SetValue(rendererData, list);
                rendererData.SetDirty();
                rendererField.SetValue(pipeline, new[] { rendererData });
                pipeline.supportsHDR = true;
                pipeline.supportsCameraDepthTexture = true;
                pipeline.msaaSampleCount = 1;
                QualitySettings.renderPipeline = pipeline;

                preview = SceneManager.CreateScene("ObliqueReflectionOcclusion " + Guid.NewGuid().ToString("N"));
                cameraHost = new GameObject("Oblique reflection camera");
                SceneManager.MoveGameObjectToScene(cameraHost, preview);
                // Match PlaneReflection.cs: mirrored camera sits below the water plane (y = -2, normal +Y) looking slightly up at actors centered at y = 3.
                cameraHost.transform.position = new Vector3(0f, -5f, -45f);
                cameraHost.transform.LookAt(new Vector3(0f, 3f, 0f), Vector3.up);
                var camera = cameraHost.AddComponent<Camera>();
                camera.enabled = false;
                camera.scene = preview;
                camera.orthographic = false;
                camera.fieldOfView = 25f;
                camera.aspect = 1f;
                camera.nearClipPlane = 0.03f;
                camera.farClipPlane = 500f;
                camera.cullingMask = 1 << 30;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.02f, 0.02f, 0.03f, 1f);
                camera.allowHDR = true;
                camera.allowMSAA = false;
                var cameraData = camera.GetUniversalAdditionalCameraData();
                cameraData.renderPostProcessing = false;
                cameraData.requiresDepthTexture = true;
                cameraData.SetRenderer(0);

                // Apply oblique near clip plane matching PlaneReflection.cs (plane y = -2, normal +Y, camera below plane so clipPlane.w < 0).
                var viewPos = camera.worldToCameraMatrix.MultiplyPoint(new Vector3(0f, -2f, 0f));
                var viewNormal = camera.worldToCameraMatrix.MultiplyVector(Vector3.up).normalized;
                var clipPlane = new Vector4(viewNormal.x, viewNormal.y, viewNormal.z, -Vector3.Dot(viewPos, viewNormal));
                camera.projectionMatrix = camera.CalculateObliqueMatrix(clipPlane);

                tex = new Texture2D(16, 16, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                var whitePixels = new Color[256];
                for (int i = 0; i < whitePixels.Length; i++) whitePixels[i] = Color.white;
                tex.SetPixels(whitePixels);
                tex.Apply();
                sprite = Sprite.Create(tex, new Rect(0, 0, 16, 16), new Vector2(0.5f, 0.5f), 2f);

                var opaqueShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.zerogamestudio.zeroengine.render.urp/Tests/Runtime/SpriteRimOpaqueTest.shader");
                Assert.That(opaqueShader, Is.Not.Null);
                fgMat = new Material(opaqueShader) { renderQueue = (int)RenderQueue.AlphaTest };
                fgMat.SetVector("_BaseColor", new Vector4(0.18f, 0.18f, 0.18f, 1f));
                bgMat = new Material(opaqueShader) { renderQueue = (int)RenderQueue.AlphaTest };
                bgMat.SetVector("_BaseColor", new Vector4(0.18f, 0.18f, 0.18f, 1f));

                fgHost = new GameObject("Foreground actor");
                SceneManager.MoveGameObjectToScene(fgHost, preview);
                fgHost.layer = 30;
                fgHost.transform.position = new Vector3(-2f, 3f, 0f);
                var fgRenderer = fgHost.AddComponent<SpriteRenderer>();
                fgRenderer.sprite = sprite;
                fgRenderer.sharedMaterial = fgMat;

                bgHost = new GameObject("Background actor");
                SceneManager.MoveGameObjectToScene(bgHost, preview);
                bgHost.layer = 30;
                bgHost.transform.position = new Vector3(2f, 3f, 2f);
                var bgRenderer = bgHost.AddComponent<SpriteRenderer>();
                bgRenderer.sprite = sprite;
                bgRenderer.sharedMaterial = bgMat;

                lampHost = new GameObject("Red rim light");
                SceneManager.MoveGameObjectToScene(lampHost, preview);
                var rimLight = lampHost.AddComponent<SpriteRimLight>();
                rimLight.Shape = LightType.Point;
                rimLight.Radius = new Vector2(20f, 20f);
                rimLight.LightColor = new Color(1f, 0.12f, 0.06f, 1f);
                rimLight.Intensity = 2f;
                lampHost.transform.position = new Vector3(-6f, 3f, 2f);

                profile = ScriptableObject.CreateInstance<SpriteRimLightingProfile>();
                profile.Strength = 1f;
                profile.WeakDistance = 2f;
                profile.StrongDistance = 2f;
                profile.InnerWrapStrength = 0f;

                var bgRim = bgHost.AddComponent<SpriteRimLighting>();
                bgRim.Configure(new Renderer[] { bgRenderer }, new[] { rimLight }, profile);
                bgRim.enabled = false;
                yield return null;

                Texture2D Capture() { var image = Render(camera); images.Add(image); return image; }

                SpriteSilhouetteOutlineRegistry.ClearAll();
                var baseline = Capture();

                // 1. Rim light on left of bg must not bleed through fg in oblique reflection camera.
                bgRim.enabled = true;
                bgRim.UpdateLighting();
                var rimLeft = Capture();
                float maxFgRimDelta = 0f;
                for (int x = 18; x <= 35; x++)
                    maxFgRimDelta = Mathf.Max(maxFgRimDelta, Mathf.Abs(rimLeft.GetPixel(x, 32).r - baseline.GetPixel(x, 32).r));
                Assert.That(maxFgRimDelta, Is.LessThan(0.005f),
                    $"Oblique reflection camera must not bleed background rim onto foreground actor (delta={maxFgRimDelta}).");

                // Visible right rim of bg MUST still render cleanly under oblique reflection projection.
                lampHost.transform.position = new Vector3(10f, 3f, 2f);
                bgRim.UpdateLighting();
                var rimRight = Capture();
                float maxBgVisibleRimDelta = 0f;
                for (int x = 44; x <= 55; x++)
                    maxBgVisibleRimDelta = Mathf.Max(maxBgVisibleRimDelta, rimRight.GetPixel(x, 32).r - baseline.GetPixel(x, 32).r);
                Assert.That(maxBgVisibleRimDelta, Is.GreaterThan(0.15f),
                    $"Oblique reflection camera must still render unoccluded background rim (delta={maxBgVisibleRimDelta}).");

                // 2. Silhouette outline must not bleed onto fg, AND must still draw against cleared skybox depth (no backdrop).
                bgRim.enabled = false;
                var hdrBlue = new Color(0.25f, 1.3f, 2.8f, 1f);
                SpriteSilhouetteOutlineRegistry.SetOutline(bgRenderer, hdrBlue, pixelWidth: 2);
                var outlined = Capture();

                float maxFgOutlineDelta = 0f;
                for (int x = 18; x <= 35; x++)
                    maxFgOutlineDelta = Mathf.Max(maxFgOutlineDelta, Mathf.Abs(outlined.GetPixel(x, 32).b - baseline.GetPixel(x, 32).b));
                Assert.That(maxFgOutlineDelta, Is.LessThan(0.005f),
                    $"Oblique reflection camera must not bleed background silhouette outline onto foreground actor (delta={maxFgOutlineDelta}).");

                float maxSkyboxOutlineBlue = 0f;
                for (int x = 44; x <= 58; x++)
                    maxSkyboxOutlineBlue = Mathf.Max(maxSkyboxOutlineBlue, outlined.GetPixel(x, 32).b - baseline.GetPixel(x, 32).b);
                Assert.That(maxSkyboxOutlineBlue, Is.GreaterThan(1.0f),
                    $"Oblique reflection silhouette outline must still draw cleanly over cleared skybox depth (deltaB={maxSkyboxOutlineBlue}).");
            }
            finally
            {
                SpriteSilhouetteOutlineRegistry.ClearAll();
                foreach (var img in images) if (img) Object.DestroyImmediate(img);
                if (lampHost) Object.DestroyImmediate(lampHost);
                if (bgHost) Object.DestroyImmediate(bgHost);
                if (fgHost) Object.DestroyImmediate(fgHost);
                if (cameraHost) Object.DestroyImmediate(cameraHost);
                if (profile) Object.DestroyImmediate(profile);
                if (fgMat) Object.DestroyImmediate(fgMat);
                if (bgMat) Object.DestroyImmediate(bgMat);
                if (sprite) Object.DestroyImmediate(sprite);
                if (tex) Object.DestroyImmediate(tex);
                if (preview.IsValid()) SceneManager.UnloadSceneAsync(preview);
                QualitySettings.renderPipeline = previous;
                if (rimFeature) Object.DestroyImmediate(rimFeature);
                if (rendererData) Object.DestroyImmediate(rendererData);
                if (pipeline) Object.DestroyImmediate(pipeline);
            }
        }

        private IEnumerator VerifyComposite(bool verifyWrap = false, bool verifySpatial = false, bool verifyNative = false, bool verifyContour = false, bool verifyReference = false)
        {
            Assert.That(Application.isPlaying, Is.True);
            RenderPipelineAsset previous = QualitySettings.renderPipeline;
            UniversalRenderPipelineAsset pipeline = null; ScriptableRendererData renderer = null; SpriteRimRendererFeature feature = null;
            Scene preview = default;
            GameObject cameraHost = null, actorHost = null, lampHost = null, occluder = null;
            Texture2D texture = null, baseline = null, lit = null, upper = null, restored = null;
            Sprite sprite = null; Material material = null, occluderMaterial = null; SpriteRimLightingProfile profile = null;
            try
            {
                var original = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var rendererField = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", BindingFlags.Instance | BindingFlags.NonPublic);
                if (original)
                {
                    var sourceData = (ScriptableRendererData[])rendererField.GetValue(original);
                    Assert.That(sourceData, Is.Not.Null.And.Not.Empty);
                    pipeline = Object.Instantiate(original);
                    renderer = Object.Instantiate(sourceData[0]);
                }
                else
                {
                    renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                    pipeline = UniversalRenderPipelineAsset.Create(renderer);
                }
                renderer.rendererFeatures.Clear();
                feature = ScriptableObject.CreateInstance<SpriteRimRendererFeature>();
                feature.Create();
                renderer.rendererFeatures.Add(feature);
                rendererField.SetValue(pipeline, new[] { renderer });
                pipeline.supportsCameraDepthTexture = true;
                pipeline.supportsCameraOpaqueTexture = false;
                pipeline.supportsHDR = false;
                pipeline.msaaSampleCount = 1;
                pipeline.renderScale = 1f;
                if (verifyNative)
                {
                    typeof(UniversalRenderPipelineAsset).GetProperty(nameof(UniversalRenderPipelineAsset.supportsAdditionalLightShadows))
                        .SetValue(pipeline, true);
                    pipeline.shadowDistance = 10f;
                }
                QualitySettings.renderPipeline = pipeline;
                preview = SceneManager.CreateScene("Synthetic rim runtime " + Guid.NewGuid().ToString("N"));
                cameraHost = new GameObject("Synthetic reference camera"); SceneManager.MoveGameObjectToScene(cameraHost, preview); var camera = cameraHost.AddComponent<Camera>();
                camera.enabled = false; camera.scene = preview; camera.orthographic = true; camera.orthographicSize = .5f; camera.aspect = 1;
                camera.nearClipPlane = .1f; camera.farClipPlane = 10; camera.cullingMask = 1 << 30;
                camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.07f,.05f,.03f,1);
                camera.transform.position = new Vector3(0,0,-2); camera.transform.rotation = Quaternion.identity;
                var additionalType = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime", true);
                var additional = cameraHost.AddComponent(additionalType);
                additionalType.GetProperty("renderPostProcessing").SetValue(additional, false);
                var depthOption=additionalType.GetProperty("requiresDepthOption"); if(depthOption!=null) depthOption.SetValue(additional, Enum.Parse(depthOption.PropertyType,"On"));
                texture = new Texture2D(16,16,TextureFormat.RGBA32,false,true) {filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                var colors = new Color[256];
                for(int y=0;y<16;y++)for(int x=0;x<16;x++) colors[y*16+x]=(x>=3&&x<=10&&y>=2&&y<=11)?Color.white:Color.clear;
                texture.SetPixels(colors);texture.Apply();
                sprite=Sprite.Create(texture,new Rect(0,0,16,16),Vector2.one*.5f,16,0,SpriteMeshType.FullRect);
                actorHost=new GameObject("Synthetic reference actor");SceneManager.MoveGameObjectToScene(actorHost, preview);actorHost.layer=30;
                var actor=actorHost.AddComponent<SpriteRenderer>();actor.sprite=sprite;
                material=new Material(AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.zerogamestudio.zeroengine.render.urp/Tests/Runtime/SpriteRimOpaqueTest.shader"));
                material.SetVector("_BaseColor",new Vector4(.2f,.2f,.2f,1));material.mainTexture=texture;actor.sharedMaterial=material;
                Assert.That(material.HasProperty("_RimPreviewMask"),Is.False,"The test shader must have no old tint hooks.");
                occluder=GameObject.CreatePrimitive(PrimitiveType.Quad);SceneManager.MoveGameObjectToScene(occluder, preview);occluder.name="Synthetic foreground occluder";occluder.layer=30;
                occluder.transform.position=new Vector3(-.3f,-.25f,-.3f);occluder.transform.localScale=new Vector3(.16f,.18f,1);
                occluderMaterial=new Material(material);occluderMaterial.mainTexture=Texture2D.whiteTexture;
                occluderMaterial.SetVector("_BaseColor",new Vector4(.4f,.1f,.1f,1));occluder.GetComponent<Renderer>().sharedMaterial=occluderMaterial;

                var properties=new MaterialPropertyBlock();int otherId=Shader.PropertyToID("_OtherVisualLease");properties.SetFloat(otherId,7);actor.SetPropertyBlock(properties);
                lampHost=new GameObject("Synthetic 2D field light");SceneManager.MoveGameObjectToScene(lampHost, preview);var light=lampHost.AddComponent<SpriteRimLight>();
                light.Radius=Vector2.one*2;light.LightColor=new Color(.15f,.85f,.25f,1);light.Intensity=1;lampHost.transform.position=new Vector3(-.5f,0,0);
                profile=ScriptableObject.CreateInstance<SpriteRimLightingProfile>();profile.InnerWrapStrength=0;profile.Strength=1;
                profile.WeakDistance=4;profile.StrongDistance=1.5f;profile.ResponsePower=.5f;
                profile.StrongScale=-.05f;profile.MinimumExposure=.9f;profile.MaximumLight=3;
                profile.GammaBlend=true;profile.LimitAddedHdr=true;
                profile.ReferenceEdgeResponse=verifyReference;
                var lighting=actorHost.AddComponent<SpriteRimLighting>();lighting.enabled=false;
                lighting.Configure(new Renderer[]{actor},new[]{light},profile);
                yield return null;
                baseline=Render(camera);
                lighting.enabled=true;lighting.UpdateLighting();
                Assert.That(lighting.ActiveTargetCount,Is.EqualTo(1));
                lit=Render(camera);
                Color edge=lit.GetPixel(13,28),inside=lit.GetPixel(29,28);
                var expectedEdge = ExpectedReferenceEdge(baseline.GetPixel(13,28),13,28,light,profile);
                Assert.That(edge.r,Is.EqualTo(expectedEdge.r).Within(.004f));
                Assert.That(edge.g,Is.EqualTo(expectedEdge.g).Within(.004f),"The rendered contour must match the recovered light-field and Gamma blend formula.");
                Assert.That(edge.g,Is.GreaterThan(edge.r+.02f),"The chosen green light must visibly tint the contour.");
                if(verifyReference)
                {
                    var body=baseline.GetPixel(29,28);
                    Assert.That(inside.r,Is.EqualTo(body.r).Within(.0001f));
                    Assert.That(inside.g,Is.EqualTo(body.g).Within(.0001f));
                    Assert.That(inside.b,Is.EqualTo(body.b).Within(.0001f),
                        "White source art on a dark material must retain its shaded body, even when a rim is active.");
                    VerifyReferenceDarkContours(camera,actor,material,lighting,light,profile);
                }
                else Assert.That(inside.g,Is.LessThan(baseline.GetPixel(29,28).g),"The legacy local exposure remains compatible for custom profiles.");
                Assert.That(lit.GetPixel(5,5).r,Is.EqualTo(baseline.GetPixel(5,5).r).Within(.001f),"Background pixels must not be recolored.");
                Assert.That(lit.GetPixel(13,16).g,Is.EqualTo(baseline.GetPixel(13,16).g).Within(.001f),"A foreground occluder must not receive the hidden actor's rim.");
                lampHost.transform.position=new Vector3(0,.5f,0);lighting.UpdateLighting();upper=Render(camera);
                var expectedUpper = ExpectedReferenceEdge(baseline.GetPixel(29,45),29,45,light,profile);
                Assert.That(upper.GetPixel(29,45).g,Is.EqualTo(expectedUpper.g).Within(.004f),"Upper-world field/depth UVs must stay aligned.");
                Assert.That(upper.GetPixel(29,45).g,Is.GreaterThan(upper.GetPixel(29,9).g+.02f),"Upper-world light must reach the upper contour.");
                if (verifyWrap)
                {
                    profile.WeakDistance=profile.StrongDistance=1;profile.StrongScale=0;
                    profile.InnerWrapWidth=2;profile.InnerWrapStrength=0;
                    lighting.UpdateLighting();var sharp=Render(camera);Texture2D wrapped=null,offAgain=null;
                    try
                    {
                        profile.InnerWrapStrength=.15f;lighting.UpdateLighting();wrapped=Render(camera);
                        Assert.That(wrapped.GetPixel(29,45).g,Is.EqualTo(sharp.GetPixel(29,45).g).Within(.001f),
                            "The bright outer rim must retain its original color and width.");
                        float near=wrapped.GetPixel(29,41).g-sharp.GetPixel(29,41).g;
                        float next=wrapped.GetPixel(29,37).g-sharp.GetPixel(29,37).g;
                        Assert.That(near,Is.GreaterThan(next+.0001f),"Light wrap must fade inward across art cells.");
                        Assert.That(next,Is.GreaterThan(.0001f),"The second art cell must receive a weak transition.");
                        Assert.That(wrapped.GetPixel(29,33).g,Is.EqualTo(sharp.GetPixel(29,33).g).Within(.001f),
                            "The deep interior must retain its original artwork shading.");
                        profile.InnerWrapStrength=0;lighting.UpdateLighting();offAgain=Render(camera);
                        AssertSameImage(sharp,offAgain,"Disabling only inner wrap must restore the sharp-rim image in the same frame.");
                    }
                    finally {Object.DestroyImmediate(sharp);if(wrapped)Object.DestroyImmediate(wrapped);if(offAgain)Object.DestroyImmediate(offAgain);}
                    profile.InnerWrapStrength=.15f;lighting.UpdateLighting();
                    Object.DestroyImmediate(upper);upper=Render(camera);
                }
                if(verifySpatial) VerifySpatialAndTransparentSources(camera,actor,occluder,lighting,light,profile,texture,material);
                var scaledSprite=Sprite.Create(texture,new Rect(0,0,16,16),Vector2.one*.5f,32,0,SpriteMeshType.FullRect);
                var enlarged=new Texture2D(32,32,TextureFormat.RGBA32,false,true){filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                var enlargedColors=new Color[1024];for(int y=0;y<32;y++)for(int x=0;x<32;x++)enlargedColors[y*32+x]=colors[(y/2)*16+x/2];enlarged.SetPixels(enlargedColors);enlarged.Apply();
                var enlargedSprite=Sprite.Create(enlarged,new Rect(0,0,32,32),Vector2.one*.5f,32,0,SpriteMeshType.FullRect);
                Texture2D scaledImage=null,enlargedImage=null;SpriteRimPixelGrid artGrid=null;
                try {
                    actor.sprite=scaledSprite;actorHost.transform.localScale=Vector3.one*2;lighting.UpdateLighting();scaledImage=Render(camera);
                    AssertSameImage(upper,scaledImage,"Changing Sprite PPU and compensating object scale must preserve the art-pixel rim.");
                    actorHost.transform.localScale=Vector3.one;actor.sprite=enlargedSprite;material.mainTexture=enlarged;
                    artGrid=actorHost.AddComponent<SpriteRimPixelGrid>();artGrid.TextureTexelsPerArtPixel=Vector2Int.one*2;lighting.UpdateLighting();enlargedImage=Render(camera);
                    AssertSameImage(upper,enlargedImage,"A 2x enlarged source texture must preserve one art-pixel sampling with explicit grid metadata.");
                } finally {
                    actor.sprite=sprite;material.mainTexture=texture;actorHost.transform.localScale=Vector3.one;
                    if(artGrid)Object.DestroyImmediate(artGrid);if(scaledImage)Object.DestroyImmediate(scaledImage);if(enlargedImage)Object.DestroyImmediate(enlargedImage);
                    Object.DestroyImmediate(scaledSprite);Object.DestroyImmediate(enlargedSprite);Object.DestroyImmediate(enlarged);lighting.UpdateLighting();
                }

                {
                    // Regression: a tiny strongest-light change must not move all tint to the opposite contour.
                    var secondLamp=new GameObject("Synthetic opposing blue light");SceneManager.MoveGameObjectToScene(secondLamp,preview);
                    Texture2D balanced=null,crossed=null,directional=null,spot=null,saturated=null;
                    try
                    {
                        var blue=secondLamp.AddComponent<SpriteRimLight>();blue.Radius=Vector2.one*2;
                        blue.LightColor=new Color(.05f,.05f,.85f,1);secondLamp.transform.position=new Vector3(.501f,0,0);
                        light.LightColor=new Color(.85f,.05f,.05f,1);lampHost.transform.position=new Vector3(-.499f,0,0);
                        profile.WeakDistance=profile.StrongDistance=1;profile.StrongScale=0;
                        lighting.Configure(new Renderer[]{actor},new[]{light,blue},profile);lighting.UpdateLighting();
                        balanced=Render(camera);
                        var left=balanced.GetPixel(13,28);var right=balanced.GetPixel(42,28);
                        Assert.That(left.r,Is.GreaterThan(left.b+.02f),"The left contour must receive the red light rather than the opposing blue field.");
                        Assert.That(right.b,Is.GreaterThan(right.r+.02f),"Both opposed contours must remain lit at the same time.");
                        lampHost.transform.position=new Vector3(-.501f,0,0);secondLamp.transform.position=new Vector3(.499f,0,0);
                        lighting.UpdateLighting();crossed=Render(camera);
                        AssertImageDelta(balanced,crossed,.01f,"Crossing the old strongest-light boundary must not flip either contour.");
                        blue.enabled=false;light.Shape=LightType.Directional;light.LightColor=new Color(.15f,.85f,.25f,1);
                        lampHost.transform.position=new Vector3(0,.5f,0);lighting.UpdateLighting();directional=Render(camera);
                        var top=directional.GetPixel(29,45);
                        Assert.That(top.g,Is.GreaterThan(top.r+.02f),"The directional half-field must reach the upper art contour.");
                        light.Shape=LightType.Spot;light.Intensity=1; // Keep the cone-direction check below color saturation.
                        lampHost.transform.position=new Vector3(0,.5f,0);
                        Assert.That(light.TryGetInfluence(Vector3.zero,out _,out _),Is.True,
                            "Selection must use the same bright cone center as the rendered light.");
                        lighting.UpdateLighting();spot=Render(camera);top=spot.GetPixel(31,45);
                        Assert.That(top.g,Is.GreaterThan(top.r+.02f),"The bright spot center axis must receive light on the enhanced route.");
                        Assert.That(float.IsFinite(top.r)&&float.IsFinite(top.g)&&float.IsFinite(top.b),Is.True);
                        light.Shape=LightType.Point;light.Intensity=4;light.LightColor=Color.blue;
                        lampHost.transform.position=new Vector3(-.5f,0,0);lighting.UpdateLighting();saturated=Render(camera);
                        var blueEdge=saturated.GetPixel(13,28);
                        Assert.That(blueEdge.b,Is.GreaterThan(blueEdge.r+.1f),"A saturated blue contour must use its blue channel instead of the reference shader's red-channel substitution.");
                    }
                    finally
                    {
                        if(balanced)Object.DestroyImmediate(balanced);if(crossed)Object.DestroyImmediate(crossed);
                        if(directional)Object.DestroyImmediate(directional);if(spot)Object.DestroyImmediate(spot);
                        if(saturated)Object.DestroyImmediate(saturated);
                        Object.DestroyImmediate(secondLamp);
                    }
                }

                if (verifyNative)
                {
                    lampHost.SetActive(false);
                    lighting.Configure(new Renderer[] { actor }, profile);
                    profile.MinimumExposure=1;profile.InnerWrapStrength=0;
                    var nativeHost=new GameObject("Synthetic native scene light");SceneManager.MoveGameObjectToScene(nativeHost,preview);
                    var native=nativeHost.AddComponent<Light>();native.type=LightType.Point;native.color=Color.green;
                    native.range=4;native.intensity=1;native.cullingMask=1<<30;native.renderMode=LightRenderMode.ForcePixel;
                    nativeHost.transform.position=new Vector3(-.5f,0,-.4f);
                    Texture2D nativeImage=null,maskedImage=null,offImage=null,directionalImage=null,spotImage=null,unmarkedImage=null,unselectedImage=null,hdrImage=null;
                    try
                    {
                        unmarkedImage=Render(camera);
                        Assert.That(lighting.ActiveTargetCount,Is.Zero,"An ordinary native light must not create an implicit actor rim.");
                        AssertSameImage(baseline,unmarkedImage,"Unmarked scene lighting must retain the original image.");
                        var participation=nativeHost.AddComponent<SpriteRimLightSource>();
                        nativeImage=Render(camera);
                        Assert.That(lighting.ActiveTargetCount,Is.EqualTo(1),"Native URP visible lights enroll the actor without a 2D-light component.");
                        Assert.That(nativeImage.GetPixel(13,28).g,Is.GreaterThan(nativeImage.GetPixel(13,28).r+.01f),"A native point light must tint the near contour.");
                        VerifyDarkEdgeFill(camera, material, native, participation, profile);
                        VerifyNativeOverlap(camera, material, native, participation, profile);
                        yield return VerifyReferenceKeyFill(camera, actor, material, native, participation, profile);
                        VerifyNativeBacklight(camera, actor, native, participation, profile);
                        VerifyRearContourWrap(camera, actor, material, native, participation, profile, pipeline);
                        VerifyLocalShadows(camera, material, native, participation, profile, pipeline);
                        VerifyDarkContourStyle(camera, material, native, participation, profile);
                        if (verifyContour) VerifyContourCore(camera, actor, texture, material, native, participation, profile, pipeline);
                        participation.enabled=false;unselectedImage=Render(camera);
                        Assert.That(lighting.ActiveTargetCount,Is.Zero,"The source component checkbox must remove participation immediately.");
                        AssertSameImage(baseline,unselectedImage,"Disabling rim participation must leave native source lighting alone.");
                        participation.enabled=true;
                        native.cullingMask=0;maskedImage=Render(camera);
                        Assert.That(lighting.ActiveTargetCount,Is.Zero,"The native light's culling mask must be honored.");
                        AssertSameImage(baseline,maskedImage,"Masked scene lights must leave the source image unchanged.");
                        native.cullingMask=1<<30;native.type=LightType.Directional;
                        native.color=Color.white;native.intensity=4;
                        // Regression: global daylight must never create a persistent actor rim.
                        foreach(var direction in new[]{new Vector3(-1,0,1),new Vector3(1,1,1)})
                        {
                            nativeHost.transform.rotation=Quaternion.LookRotation(direction);
                            directionalImage=Render(camera);
                            Assert.That(lighting.ActiveTargetCount,Is.Zero,"Directional sky light is excluded from local rim lighting.");
                            AssertSameImage(baseline,directionalImage,"Even strong white daylight must preserve the source image without adding a rim.");
                            Object.DestroyImmediate(directionalImage);directionalImage=null;
                        }
                        native.type=LightType.Spot;native.color=Color.green;native.intensity=1;native.spotAngle=70;native.innerSpotAngle=50;
                        nativeHost.transform.position=new Vector3(0,.7f,-.7f);
                        nativeHost.transform.rotation=Quaternion.LookRotation(-nativeHost.transform.position);
                        spotImage=Render(camera);Assert.That(lighting.ActiveTargetCount,Is.EqualTo(1));
                        Assert.That(spotImage.GetPixel(31,45).g,Is.GreaterThan(spotImage.GetPixel(31,45).r+.01f),"A native spot cone must light its center axis.");
                        native.type=LightType.Point;native.color=new Color(.1f,.4f,1);native.intensity=40;
                        nativeHost.transform.position=new Vector3(-.5f,0,-.4f);
                        hdrImage=Render(camera);var hdrEdge=hdrImage.GetPixel(13,28);
                        Assert.That(lighting.ActiveTargetCount,Is.EqualTo(1));
                        Assert.That(hdrEdge.b,Is.GreaterThan(hdrEdge.r+.05f),"Strong blue light must remain blue instead of saturating every channel to white.");
                        Object.DestroyImmediate(participation);participation=null;
                        var removed=Render(camera);
                        try{Assert.That(lighting.ActiveTargetCount,Is.Zero);AssertSameImage(baseline,removed,"Removing the marker must restore ordinary scene lighting.");}
                        finally{Object.DestroyImmediate(removed);}
                        native.enabled=false;offImage=Render(camera);
                        Assert.That(lighting.ActiveTargetCount,Is.Zero);AssertSameImage(baseline,offImage,"Disabling a scene light removes its rim in the same frame.");
                    }
                    finally
                    {
                        if(nativeImage)Object.DestroyImmediate(nativeImage);if(maskedImage)Object.DestroyImmediate(maskedImage);
                        if(unmarkedImage)Object.DestroyImmediate(unmarkedImage);if(unselectedImage)Object.DestroyImmediate(unselectedImage);if(hdrImage)Object.DestroyImmediate(hdrImage);
                        if(directionalImage)Object.DestroyImmediate(directionalImage);if(spotImage)Object.DestroyImmediate(spotImage);if(offImage)Object.DestroyImmediate(offImage);
                        Object.DestroyImmediate(nativeHost);
                    }
                }

                actor.GetPropertyBlock(properties);Assert.That(properties.GetFloat(otherId),Is.EqualTo(7));
                Assert.That(properties.HasFloat(Shader.PropertyToID("_RimPreviewEnabled")),Is.False,"An unrelated shader must not receive old tint properties.");
                lighting.enabled=false;restored=Render(camera);
                var before=baseline.GetPixels();var after=restored.GetPixels();
                for(int i=0;i<before.Length;i++)
                {
                    Assert.That(after[i].r,Is.EqualTo(before[i].r).Within(.001f));Assert.That(after[i].g,Is.EqualTo(before[i].g).Within(.001f));
                    Assert.That(after[i].b,Is.EqualTo(before[i].b).Within(.001f));
                }
                Assert.That(actor.sharedMaterial,Is.SameAs(material));
            }
            finally
            {
                if(occluder)Object.DestroyImmediate(occluder);if(actorHost)Object.DestroyImmediate(actorHost);if(lampHost)Object.DestroyImmediate(lampHost);if(cameraHost)Object.DestroyImmediate(cameraHost);
                if (preview.IsValid() && preview.isLoaded) SceneManager.UnloadSceneAsync(preview);
                QualitySettings.renderPipeline=previous;
                if(occluderMaterial)Object.Destroy(occluderMaterial);if(profile)Object.Destroy(profile);if(material)Object.Destroy(material);if(sprite)Object.Destroy(sprite);if(texture)Object.Destroy(texture);
                if(feature)Object.DestroyImmediate(feature);if(renderer)Object.DestroyImmediate(renderer);if(pipeline)Object.DestroyImmediate(pipeline);
                if(baseline)Object.Destroy(baseline);if(lit)Object.Destroy(lit);if(upper)Object.Destroy(upper);if(restored)Object.Destroy(restored);
            }
            yield return null;
        }
        private static void VerifyLocalShadows(Camera camera, Material material, Light light,
            SpriteRimLightSource source, SpriteRimLightingProfile profile, UniversalRenderPipelineAsset pipeline)
        {
            var position = light.transform.position;
            var rotation = light.transform.rotation;
            var oldColor = material.GetVector("_BaseColor");
            float fill = source.DarkEdgeFill, exposure = profile.MinimumExposure;
            var caster = GameObject.CreatePrimitive(PrimitiveType.Cube);
            SceneManager.MoveGameObjectToScene(caster, camera.scene);
            caster.name = "Opaque door between light and actor";
            caster.layer = 30;
            caster.transform.position = new Vector3(-.28f, -.02f, .5f);
            caster.transform.localScale = new Vector3(.85f, 1.1f, .08f);
            var mesh = caster.GetComponent<MeshRenderer>();
            var shadowMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mesh.sharedMaterial = shadowMaterial;
            mesh.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            Texture2D unmarked = null;
            var realtimeShadows = typeof(UniversalRenderPipelineAsset).GetProperty(nameof(UniversalRenderPipelineAsset.supportsAdditionalLightShadows));
            try
            {
                // Keep the full synthetic receiver on one point-shadow face.
                light.transform.position = new Vector3(-.55f, .06f, 1f);
                light.transform.rotation = Quaternion.LookRotation(-light.transform.position);
                light.shadows = LightShadows.Hard;
                light.shadowStrength = 1;
                light.shadowBias = .02f;
                light.shadowNormalBias = .02f;
                light.shadowNearPlane = .05f;
                light.spotAngle = 90;
                light.innerSpotAngle = 76;
                source.DarkEdgeFill = .18f;
                profile.MinimumExposure = .85f;
                material.SetVector("_BaseColor", new Vector4(.06f, .06f, .06f, 1));

                source.enabled = false;
                unmarked = Render(camera);
                source.enabled = true;
                foreach (bool useRealtime in new[] { true, false })
                {
                    realtimeShadows.SetValue(pipeline, useRealtime);
                    source.FallbackOccluder = useRealtime ? null : mesh;
                    foreach (var type in new[] { LightType.Point, LightType.Spot })
                    {
                        light.type = type;
                        Texture2D open = null, closed = null, opened = null;
                        try
                        {
                            caster.SetActive(false);
                            open = Render(camera);
                            Assert.That(open.GetPixel(13, 28).g, Is.GreaterThan(unmarked.GetPixel(13, 28).g + .01f),
                                "A clear path from the " + type + " light must add visible dark-edge fill.");
                            caster.SetActive(true);
                            closed = Render(camera);
                            float clearGain = open.GetPixel(13, 28).g - unmarked.GetPixel(13, 28).g;
                            float blockedGain = Mathf.Abs(closed.GetPixel(13, 28).g - unmarked.GetPixel(13, 28).g);
                            Assert.That(blockedGain, Is.LessThan(clearGain * .15f),
                                $"The covered {type} contour must return close to its unmarked color (clear {clearGain}, covered {blockedGain}).");
                            float clearChange = MeanColorChange(unmarked, open);
                            float blockedChange = MeanColorChange(unmarked, closed);
                            Assert.That(blockedChange, Is.LessThan(clearChange * .2f),
                                $"The {type} wall must remove most of the rim across the sprite (clear {clearChange}, covered {blockedChange}).");
                            caster.SetActive(false);
                            opened = Render(camera);
                            AssertSameImage(open, opened, "Opening the light path must restore the same rim immediately.");
                        }
                        finally
                        {
                            if (open) Object.DestroyImmediate(open);
                            if (closed) Object.DestroyImmediate(closed);
                            if (opened) Object.DestroyImmediate(opened);
                        }
                    }
                }
            }
            finally
            {
                realtimeShadows.SetValue(pipeline, true);
                source.FallbackOccluder = null;
                if (unmarked) Object.DestroyImmediate(unmarked);
                Object.DestroyImmediate(caster);
                Object.DestroyImmediate(shadowMaterial);
                light.type = LightType.Point;
                light.shadows = LightShadows.None;
                light.transform.SetPositionAndRotation(position, rotation);
                source.enabled = true;
                source.DarkEdgeFill = fill;
                profile.MinimumExposure = exposure;
                material.SetVector("_BaseColor", oldColor);
            }
        }

        private static void VerifyDarkContourStyle(Camera camera, Material material, Light light,
            SpriteRimLightSource source, SpriteRimLightingProfile profile)
        {
            var oldColor = material.GetVector("_BaseColor");
            var oldLightColor = light.color;
            float intensity = light.intensity, fill = source.DarkEdgeFill;
            float cap = profile.DarkEdgeBrightness, wrap = profile.InnerWrapStrength;
            float weak = profile.WeakDistance, strong = profile.StrongDistance;
            float scale = profile.StrongScale, exposure = profile.MinimumExposure;
            Texture2D old = null, brighter = null, wrapped = null, brightBase = null, brightLit = null;
            try
            {
                material.SetVector("_BaseColor", new Vector4(.025f, .025f, .025f, 1));
                light.color = new Color(1f, .45f, .1f);
                light.intensity = 5f;
                source.DarkEdgeFill = .18f;
                profile.WeakDistance = profile.StrongDistance = 1;
                profile.StrongScale = 0;
                profile.MinimumExposure = 1;
                profile.InnerWrapStrength = 0;
                profile.DarkEdgeBrightness = .25f;
                old = Render(camera);
                profile.DarkEdgeBrightness = .42f;
                brighter = Render(camera);
                Assert.That(brighter.GetPixel(13, 28).r, Is.GreaterThan(old.GetPixel(13, 28).r + .05f),
                    "The configurable dark-art cap must visibly brighten the same native-light contour.");
                profile.InnerWrapStrength = .22f;
                wrapped = Render(camera);
                float near = wrapped.GetPixel(17, 28).r - brighter.GetPixel(17, 28).r;
                float next = wrapped.GetPixel(21, 28).r - brighter.GetPixel(21, 28).r;
                Assert.That(near, Is.GreaterThan(next + .0001f), "Warm light must fade inward from the first art cell.");
                Assert.That(next, Is.GreaterThan(.0001f), "The second art cell must receive a visible inward contribution.");
                Assert.That(wrapped.GetPixel(29, 28).r, Is.EqualTo(brighter.GetPixel(29, 28).r).Within(.001f),
                    "The deeper interior must retain its original shading.");

                material.SetVector("_BaseColor", new Vector4(.92f, .92f, .92f, 1));
                source.enabled = false;
                brightBase = Render(camera);
                source.enabled = true;
                brightLit = Render(camera);
                Color before = brightBase.GetPixel(13, 28), after = brightLit.GetPixel(13, 28);
                Assert.That(Mathf.Max(after.r, Mathf.Max(after.g, after.b)),
                    Is.LessThanOrEqualTo(Mathf.Max(before.r, Mathf.Max(before.g, before.b)) + .004f),
                    "The brighter dark contour must retain the original peak of bright hair or clothing.");
            }
            finally
            {
                if (old) Object.DestroyImmediate(old);
                if (brighter) Object.DestroyImmediate(brighter);
                if (wrapped) Object.DestroyImmediate(wrapped);
                if (brightBase) Object.DestroyImmediate(brightBase);
                if (brightLit) Object.DestroyImmediate(brightLit);
                material.SetVector("_BaseColor", oldColor);
                light.color = oldLightColor;
                light.intensity = intensity;
                source.DarkEdgeFill = fill;
                source.enabled = true;
                profile.DarkEdgeBrightness = cap;
                profile.InnerWrapStrength = wrap;
                profile.WeakDistance = weak;
                profile.StrongDistance = strong;
                profile.StrongScale = scale;
                profile.MinimumExposure = exposure;
            }
        }

        private static void VerifyContourCore(Camera camera, Renderer actor, Texture2D texture, Material material,
            Light light, SpriteRimLightSource source, SpriteRimLightingProfile profile, UniversalRenderPipelineAsset pipeline)
        {
            var pixels = texture.GetPixels(); var oldColor = material.GetVector("_BaseColor");
            var position = light.transform.position; var color = light.color;
            float intensity = light.intensity, fill = source.DarkEdgeFill;
            float coreStrength = profile.ContourStrength, wrap = profile.InnerWrapStrength;
            float weak = profile.WeakDistance, strong = profile.StrongDistance, scale = profile.StrongScale;
            bool hdr = pipeline.supportsHDR;
            Texture2D soft = null, crisp = null, restored = null, hdrBase = null, hdrLit = null;
            try
            {
                pipeline.supportsHDR = true;
                material.SetVector("_BaseColor", new Vector4(.1f, .1f, .1f, 1));
                light.transform.position = actor.bounds.center + new Vector3(-.4f, 0, .3f);
                light.color = Color.green; light.intensity = 1.3f; source.DarkEdgeFill = 0;
                profile.WeakDistance = profile.StrongDistance = 1; profile.StrongScale = 0;
                profile.InnerWrapStrength = 0; profile.ContourStrength = 0;
                var detail = (Color[])pixels.Clone();
                for (int y = 2; y <= 6; y++) detail[y * 16 + 7] = Color.clear;
                detail[9 * 16 + 13] = Color.white;
                texture.SetPixels(detail); texture.Apply();
                soft = Render(camera);
                profile.ContourStrength = .85f; crisp = Render(camera);
                Assert.That(crisp.GetPixel(34, 18).g, Is.GreaterThan(soft.GetPixel(34, 18).g + .05f),
                    "The inner edge of a separated leg must receive a clear art-cell contour.");
                Assert.That(crisp.GetPixel(54, 38).g, Is.GreaterThan(soft.GetPixel(54, 38).g + .05f),
                    "An isolated art cell must not disappear into the filtered weak-light response.");
                Assert.That(crisp.GetPixel(26, 34).g, Is.EqualTo(soft.GetPixel(26, 34).g).Within(.003f),
                    "The clear contour must not spread into the opaque body interior.");
                Assert.That(crisp.GetPixel(30, 18).g, Is.EqualTo(soft.GetPixel(30, 18).g).Within(.003f),
                    "The transparent gap itself must retain the background.");
                foreach (var pixel in crisp.GetPixels())
                    Assert.That(Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b)), Is.LessThanOrEqualTo(1.001f),
                        "A clear contour adds no new HDR energy to LDR art.");
                profile.ContourStrength = 0; restored = Render(camera);
                AssertSameImage(soft, restored, "Zero contour strength must restore the previous soft response.");

                profile.ContourStrength = .85f;
                VerifyContourMaterialValues(camera, material, light);
                VerifyNativeContourEnergy(camera, material, light, source);
                VerifyNativeContourColorHandoff(camera, material, light, source);
                material.SetVector("_BaseColor", new Vector4(2.4f, .6f, .1f, 1));
                source.enabled = false; hdrBase = Render(camera); source.enabled = true; hdrLit = Render(camera);
                Assert.That(hdrBase.GetPixel(34, 18).r, Is.GreaterThan(1.5f), "The test must contain actual incoming HDR.");
                Assert.That(hdrLit.GetPixel(34, 18).r, Is.EqualTo(hdrBase.GetPixel(34, 18).r).Within(.015f),
                    "The contour must preserve the existing HDR source instead of adding emission to it.");

                texture.SetPixels(pixels); texture.Apply();
                material.SetVector("_BaseColor", new Vector4(.04f, .04f, .04f, 1));
                VerifyNativeBacklight(camera, actor, light, source, profile);
                VerifyLocalShadows(camera, material, light, source, profile, pipeline);
            }
            finally
            {
                texture.SetPixels(pixels); texture.Apply(); material.SetVector("_BaseColor", oldColor);
                light.transform.position = position; light.color = color; light.intensity = intensity;
                source.enabled = true; source.DarkEdgeFill = fill;
                profile.ContourStrength = coreStrength; profile.InnerWrapStrength = wrap;
                profile.WeakDistance = weak; profile.StrongDistance = strong; profile.StrongScale = scale;
                pipeline.supportsHDR = hdr;
                foreach (var image in new[] { soft, crisp, restored, hdrBase, hdrLit }) if (image) Object.DestroyImmediate(image);
            }
        }

        private static void VerifyNativeContourEnergy(Camera camera, Material material, Light light, SpriteRimLightSource source)
        {
            var savedColor = material.GetVector("_BaseColor"); var savedLight = light.color;
            float savedIntensity = light.intensity;
            Texture2D baseline = null, weak = null, duplicate = null, opposed = null;
            GameObject duplicateHost = null;
            try
            {
                // The shader Color property is converted from sRGB: .35 reads back
                // near .1 linear. Verify that this is a midtone, not the dark-art case.
                material.SetVector("_BaseColor", new Vector4(.35f, .35f, .35f, 1));
                light.color = Color.green; light.intensity = .35f;
                source.enabled = false; baseline = Render(camera); source.enabled = true; weak = Render(camera);
                Assert.That(baseline.GetPixel(34, 18).g, Is.InRange(.08f, .15f), "Calibrate the weak-core fixture to a linear midtone.");
                Assert.That(weak.GetPixel(34, 18).g, Is.GreaterThan(baseline.GetPixel(34, 18).g + .025f),
                    "Weak native light must retain a readable core without repeated energy attenuation.");
                Assert.That(weak.GetPixel(26, 34).g, Is.EqualTo(baseline.GetPixel(26, 34).g).Within(.003f),
                    "Core brightness must not raise the opaque body interior.");

                duplicateHost = new GameObject("Duplicate native contour light");
                SceneManager.MoveGameObjectToScene(duplicateHost, light.gameObject.scene);
                var second = duplicateHost.AddComponent<Light>(); second.type = light.type;
                second.transform.SetPositionAndRotation(light.transform.position, light.transform.rotation);
                second.range = light.range; second.color = light.color; second.intensity = light.intensity;
                second.cullingMask = light.cullingMask; second.shadows = LightShadows.None;
                duplicateHost.AddComponent<SpriteRimLightSource>(); duplicate = Render(camera);
                AssertSameImage(weak, duplicate, "Duplicating a native light must not double the core or wash its color out.");

                light.intensity = second.intensity = 1.3f; second.color = Color.blue;
                second.transform.position += Vector3.right * .8f; opposed = Render(camera);
                int colored = 0;
                for (int y = 0; y < opposed.height; y++) for (int x = 0; x < opposed.width; x++)
                {
                    var value = opposed.GetPixel(x, y); var original = baseline.GetPixel(x, y);
                    Assert.That(Mathf.Max(value.r, Mathf.Max(value.g, value.b)), Is.LessThanOrEqualTo(1.001f),
                        "Opposing colored cores must remain bounded for LDR art.");
                    Assert.That(value.r, Is.LessThanOrEqualTo(original.r + .006f),
                        "Green and blue lights must not introduce a white red-channel contribution.");
                    if (value.g + value.b > original.g + original.b + .05f) colored++;
                }
                Assert.That(colored, Is.GreaterThan(3), "The opposing-light check must contain actual illuminated contour pixels.");
            }
            finally
            {
                if (duplicateHost) Object.DestroyImmediate(duplicateHost);
                material.SetVector("_BaseColor", savedColor); light.color = savedLight; light.intensity = savedIntensity;
                source.enabled = true;
                foreach (var image in new[] { baseline, weak, duplicate, opposed }) if (image) Object.DestroyImmediate(image);
            }
        }

        private static void VerifyNativeContourColorHandoff(Camera camera, Material material, Light light,
            SpriteRimLightSource source)
        {
            var savedColor = material.GetVector("_BaseColor"); var savedLight = light.color;
            float savedIntensity = light.intensity, savedFill = source.DarkEdgeFill;
            var hosts = new List<GameObject>(); var extraLights = new List<Light>();
            var extraSources = new List<SpriteRimLightSource>(); var images = new List<Texture2D>();
            Texture2D Capture() { var image = Render(camera); images.Add(image); return image; }
            try
            {
                material.SetVector("_BaseColor", new Vector4(.35f, .35f, .35f, 1));
                light.color = Color.green; light.intensity = 1.3f; source.DarkEdgeFill = 0;
                for (int i = 0; i < 3; i++)
                {
                    var host = new GameObject("Native color handoff " + i); hosts.Add(host);
                    SceneManager.MoveGameObjectToScene(host, light.gameObject.scene);
                    var extra = host.AddComponent<Light>(); extra.type = light.type;
                    extra.transform.SetPositionAndRotation(light.transform.position, light.transform.rotation);
                    extra.range = light.range; extra.cullingMask = light.cullingMask; extra.shadows = LightShadows.None;
                    var participation = host.AddComponent<SpriteRimLightSource>(); participation.enabled = false;
                    extraLights.Add(extra); extraSources.Add(participation);
                }
                var green = Capture();
                extraLights[0].color = Color.blue; extraSources[0].enabled = true;
                float previousBlue = green.GetPixel(34, 18).b;
                for (int i = 0; i <= 5; i++)
                {
                    extraLights[0].intensity = .065f * i;
                    var mixed = Capture(); var cell = mixed.GetPixel(34, 18);
                    Assert.That(cell.b, Is.GreaterThanOrEqualTo(previousBlue - .001f),
                        "A weaker colored lamp must enter continuously without a reverse color step.");
                    Assert.That(cell.b - previousBlue, Is.LessThan(.02f),
                        "Adjacent light strengths must not cause an abrupt color handoff.");
                    Assert.That(cell.g, Is.GreaterThanOrEqualTo(green.GetPixel(34, 18).g - .003f),
                        "A weaker blue lamp must not dim the dominant green core.");
                    previousBlue = cell.b;
                }
                Assert.That(previousBlue, Is.GreaterThan(green.GetPixel(34, 18).b + .018f),
                    "A quarter-strength secondary color must remain visible on the same contour cell.");

                extraLights[1].color = Color.red; extraLights[1].intensity = .39f;
                extraLights[2].color = new Color(.25f, .05f, 1f); extraLights[2].intensity = .2f;
                extraSources[1].enabled = extraSources[2].enabled = true;
                var four = Capture();
                var firstColor = light.color; float firstIntensity = light.intensity;
                light.color = extraLights[2].color; light.intensity = extraLights[2].intensity;
                extraLights[2].color = firstColor; extraLights[2].intensity = firstIntensity;
                var secondColor = extraLights[0].color; float secondIntensity = extraLights[0].intensity;
                extraLights[0].color = extraLights[1].color; extraLights[0].intensity = extraLights[1].intensity;
                extraLights[1].color = secondColor; extraLights[1].intensity = secondIntensity;
                var reordered = Capture();
                AssertSameImage(four, reordered, "The same four colored lamps must keep their result when light order changes.");
                Assert.That(four.GetPixel(26, 34).b, Is.EqualTo(green.GetPixel(26, 34).b).Within(.003f),
                    "The multi-light color handoff must leave the deeper body interior unchanged.");
                foreach (var pixel in four.GetPixels())
                    Assert.That(Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b)), Is.LessThanOrEqualTo(1.001f),
                        "Four colored cores must not add HDR emission to LDR art.");
            }
            finally
            {
                foreach (var host in hosts) if (host) Object.DestroyImmediate(host);
                foreach (var image in images) if (image) Object.DestroyImmediate(image);
                material.SetVector("_BaseColor", savedColor); light.color = savedLight;
                light.intensity = savedIntensity; source.DarkEdgeFill = savedFill;
            }
        }

        private static void VerifyContourMaterialValues(Camera camera, Material material, Light light)
        {
            var savedColor = material.GetVector("_BaseColor"); var savedLight = light.color;
            float savedIntensity = light.intensity;
            Texture2D black = null, dark = null, pale = null, painted = null;
            try
            {
                light.color = Color.white;
                material.SetVector("_BaseColor", new Vector4(0, 0, 0, 1)); black = Render(camera);
                material.SetVector("_BaseColor", new Vector4(.003f, .003f, .003f, 1)); dark = Render(camera);
                material.SetVector("_BaseColor", new Vector4(.12f, .12f, .12f, 1)); pale = Render(camera);
                light.intensity = .65f;
                material.SetVector("_BaseColor", new Vector4(.2f, .03f, .003f, 1)); painted = Render(camera);
                var zero = black.GetPixel(34, 18); var low = dark.GetPixel(34, 18);
                var high = pale.GetPixel(34, 18); var hue = painted.GetPixel(34, 18);
                Assert.That(zero.g, Is.InRange(.02f, .035f), "Black art needs a readable bounded floor, distinct from pale material.");
                Assert.That(low.g, Is.LessThan(high.g * .35f), "Dark and pale cloth must retain visibly different contour values under identical light.");
                Assert.That(hue.r, Is.GreaterThan(hue.g * 1.5f), "Neutral light must retain the painted red channel.");
                Assert.That(hue.g, Is.GreaterThan(hue.b * 1.5f), "A dark blue channel must not become a uniform bright white contour.");
            }
            finally
            {
                material.SetVector("_BaseColor", savedColor); light.color = savedLight; light.intensity = savedIntensity;
                foreach (var image in new[] { black, dark, pale, painted }) if (image) Object.DestroyImmediate(image);
            }
        }

        private static float MeanColorChange(Texture2D before, Texture2D after)
        {
            var source = before.GetPixels();
            var result = after.GetPixels();
            float sum = 0;
            for (int i = 0; i < source.Length; i++)
                sum += Mathf.Abs(result[i].r - source[i].r) + Mathf.Abs(result[i].g - source[i].g) +
                    Mathf.Abs(result[i].b - source[i].b);
            return sum / source.Length;
        }

        private static IEnumerator VerifyReferenceKeyFill(Camera camera, Renderer actor, Material material,
            Light light, SpriteRimLightSource source, SpriteRimLightingProfile profile)
        {
            var position=light.transform.position;var color=light.color;var baseColor=material.GetVector("_BaseColor");
            float intensity=light.intensity,range=light.range,fill=source.DarkEdgeFill;
            var shadows=light.shadows;bool reference=profile.ReferenceEdgeResponse;
            float weak=profile.WeakDistance,strong=profile.StrongDistance,scale=profile.StrongScale;
            float wrap=profile.InnerWrapStrength,strength=profile.Strength,maximum=profile.MaximumLight,exposure=profile.MinimumExposure;
            GameObject otherHost=null;var images=new List<Texture2D>();
            Texture2D Capture(){var image=Render(camera);images.Add(image);return image;}
            try
            {
                profile.ReferenceEdgeResponse=true;profile.WeakDistance=profile.StrongDistance=1;
                profile.StrongScale=0;profile.InnerWrapStrength=0;profile.Strength=1;profile.MaximumLight=profile.MinimumExposure=1;
                light.color=Color.white;light.intensity=.9f;light.range=4;light.shadows=LightShadows.None;source.DarkEdgeFill=0;
                light.transform.position=actor.bounds.center+new Vector3(-.5f,0,2);
                material.SetVector("_BaseColor",new Vector4(.2f,.2f,.2f,1));
                source.enabled=false;var baseline=Capture();source.enabled=true;var single=Capture();
                Assert.That(single.GetPixel(29,9).r,Is.EqualTo(baseline.GetPixel(29,9).r).Within(.0001f),
                    "A horizontal rear light must not paint the underside of an opaque foot.");
                otherHost=new GameObject("Equal reference fill light");SceneManager.MoveGameObjectToScene(otherHost,light.gameObject.scene);
                var other=otherHost.AddComponent<Light>();other.type=LightType.Point;other.color=Color.white;
                other.intensity=light.intensity;other.range=light.range;other.cullingMask=light.cullingMask;other.renderMode=LightRenderMode.ForcePixel;
                otherHost.transform.position=actor.bounds.center+new Vector3(.5f,0,2);otherHost.AddComponent<SpriteRimLightSource>();
                var pair=Capture();
                float left=pair.GetPixel(13,28).r-baseline.GetPixel(13,28).r;
                float right=pair.GetPixel(42,28).r-baseline.GetPixel(42,28).r;
                Assert.That(left,Is.GreaterThan(right*1.5f),"Equal opposed lamps must retain a visibly stronger key side.");
                Assert.That(right,Is.GreaterThan(left*.2f),"The opposite contour remains a readable fill.");
                Assert.That(pair.GetPixel(29,9).r,Is.EqualTo(baseline.GetPixel(29,9).r).Within(.0001f));
                foreach(float multiplier in new[]{1.04f,.96f,1.03f})
                {
                    other.intensity=light.intensity*multiplier;yield return null;var stable=Capture();
                    float l=stable.GetPixel(13,28).r-baseline.GetPixel(13,28).r;
                    float r=stable.GetPixel(42,28).r-baseline.GetPixel(42,28).r;
                    Assert.That(l,Is.GreaterThan(r*1.3f),"Small intensity crossings must not exchange the key and fill sides.");
                }
                other.intensity=light.intensity*1.5f;Capture();yield return new WaitForSecondsRealtime(.2f);var promoted=Capture();
                Assert.That(promoted.GetPixel(42,28).r-baseline.GetPixel(42,28).r,
                    Is.GreaterThan((promoted.GetPixel(13,28).r-baseline.GetPixel(13,28).r)*1.5f),
                    "A clearly stronger source must take over after the short key-light handoff.");
                other.enabled=false;var restored=Capture();
                AssertSameImage(single,restored,"Removing the key immediately restores the remaining single-lamp response.");
                light.transform.position=actor.bounds.center+Vector3.forward*2;var centered=Capture();
                left=centered.GetPixel(13,28).r-baseline.GetPixel(13,28).r;
                right=centered.GetPixel(42,28).r-baseline.GetPixel(42,28).r;
                Assert.That(left,Is.GreaterThan(right*1.5f));Assert.That(right,Is.GreaterThan(.0001f));
                Assert.That(centered.GetPixel(29,9).r,Is.EqualTo(baseline.GetPixel(29,9).r).Within(.0001f));
                foreach(float x in new[]{-.005f,.005f})
                {
                    light.transform.position=actor.bounds.center+new Vector3(x,0,2);var nearby=Capture();
                    Assert.That(nearby.GetPixel(13,28).r,Is.EqualTo(centered.GetPixel(13,28).r).Within(.015f));
                    Assert.That(nearby.GetPixel(42,28).r,Is.EqualTo(centered.GetPixel(42,28).r).Within(.015f));
                }
                light.transform.position=actor.bounds.center+new Vector3(0,-.5f,2);var below=Capture();
                Assert.That(below.GetPixel(29,9).r,Is.GreaterThan(baseline.GetPixel(29,9).r+.001f),
                    "A source genuinely below the actor may illuminate the underside; this must not be a height-based foot exclusion.");
                VerifyFourLightSideBalance(camera, actor, material, light, baseline);
                VerifyReferenceContourOverlap(actor, material, light, source, other, profile, Capture);
            }
            finally
            {
                if(otherHost)Object.DestroyImmediate(otherHost);foreach(var image in images)if(image)Object.DestroyImmediate(image);
                light.transform.position=position;light.color=color;light.intensity=intensity;light.range=range;light.shadows=shadows;
                source.enabled=true;source.DarkEdgeFill=fill;material.SetVector("_BaseColor",baseColor);
                profile.ReferenceEdgeResponse=reference;profile.WeakDistance=weak;profile.StrongDistance=strong;profile.StrongScale=scale;
                profile.InnerWrapStrength=wrap;profile.Strength=strength;profile.MaximumLight=maximum;profile.MinimumExposure=exposure;
            }
        }

        private static void VerifyReferenceContourOverlap(Renderer actor, Material material, Light key,
            SpriteRimLightSource keySource, Light fill, SpriteRimLightingProfile profile, Func<Texture2D> capture)
        {
            var texture = (Texture2D)material.mainTexture;
            var original = texture.GetPixels();
            var detail = (Color[])original.Clone();
            for (int y = 5; y <= 9; y++)
            {
                detail[y * 16 + 6] = Color.clear;
                detail[y * 16 + 8] = Color.clear;
            }

            try
            {
                // One isolated art-cell strip is exposed to both directions.
                texture.SetPixels(detail);
                texture.Apply();
                material.SetVector("_BaseColor", new Vector4(.08f, .064f, .077f, 1));
                profile.InnerWrapStrength = 0;
                var center = actor.bounds.center;
                key.transform.position = center + new Vector3(-.5f, 0, 2);
                fill.transform.position = center + new Vector3(.5f, 0, 2);
                key.color = new Color(1, .18f, .075f);
                fill.color = new Color(.09f, .4f, 1);
                key.intensity = .86f;
                fill.intensity = .78f;
                keySource.enabled = false;
                fill.enabled = false;
                var off = capture();
                keySource.enabled = true;
                var withoutWrap = capture();
                profile.InnerWrapStrength = .08f;
                var single = capture();
                fill.enabled = true;
                var dual = capture();
                Color unlit = off.GetPixel(30, 30);
                Color keyColor = single.GetPixel(30, 30);
                Assert.That(keyColor.r, Is.GreaterThan(unlit.r + .002f), "The test strand must receive the red key.");
                int wrapPixels = 0;
                // The synthetic camera is centered at x = 32. The far half has its own support check below.
                for (int x = 13; x < 32; ++x)
                {
                    Color primary = single.GetPixel(x, 30);
                    bool wrapped = primary.r > withoutWrap.GetPixel(x, 30).r + .00005f;
                    if (wrapped) wrapPixels++;
                    if (!wrapped && x != 13 && x != 30) continue;
                    Color both = dual.GetPixel(x, 30);
                    Assert.That(both.r, Is.EqualTo(primary.r).Within(.0001f), "The primary red level is preserved.");
                    Assert.That(both.g, Is.EqualTo(primary.g).Within(.0001f), "The primary green level is preserved.");
                    Assert.That(both.b, Is.EqualTo(primary.b).Within(.0001f), "The primary blue level is preserved.");
                }
                Assert.That(wrapPixels, Is.GreaterThan(0), "The test must sample the faint wrap behind the primary contour.");
                const int backX = 38, backY = 42;
                Color unwrappedBack = withoutWrap.GetPixel(backX, backY);
                Color reflectedBack = single.GetPixel(backX, backY);
                Color combinedBack = dual.GetPixel(backX, backY);
                Assert.That(reflectedBack.r, Is.GreaterThan(unwrappedBack.r + .002f),
                    "A single red rear key must reach the inner edge on the far side.");
                Assert.That(reflectedBack.r - unwrappedBack.r, Is.GreaterThan(reflectedBack.b - unwrappedBack.b + .001f),
                    "The far edge must retain the red source hue.");
                Color support = combinedBack - reflectedBack;
                Assert.That(support.r, Is.GreaterThan(.001f), "The opposing field should strengthen the far inner contour.");
                Assert.That(support.r, Is.GreaterThan(Mathf.Max(support.g, support.b) + .001f),
                    "The extra light carries the key hue.");
                const int fillX = 42, fillY = 42; // This row retains the sprite's full width.
                Assert.That(single.GetPixel(fillX, fillY).r, Is.EqualTo(off.GetPixel(fillX, fillY).r).Within(.0001f),
                    "The fill probe must lie outside the key's contour and inner wrap.");
                Assert.That(dual.GetPixel(fillX, fillY).b, Is.GreaterThan(single.GetPixel(fillX, fillY).b + .008f),
                    "The uncovered side still receives blue fill.");
            }
            finally
            {
                texture.SetPixels(original);
                texture.Apply();
            }
        }

        private static void VerifyFourLightSideBalance(Camera camera, Renderer actor, Material material, Light main, Texture2D baseline)
        {
            var center = actor.bounds.center;
            var previousPosition = main.transform.position;
            var previousColor = main.color;
            var previousPaint = material.GetVector("_BaseColor");
            float previousIntensity = main.intensity;
            var hosts = new List<GameObject>();
            var lamps = new Light[3];
            Texture2D darkBaseline = null;

            void CheckEdges(int brightX, int dimX, float maximumRatio, bool hasOpposingLight)
            {
                var frame = Render(camera);
                try
                {
                    float bright = frame.GetPixel(brightX, 28).r - baseline.GetPixel(brightX, 28).r;
                    float dim = frame.GetPixel(dimX, 28).r - baseline.GetPixel(dimX, 28).r;
                    Assert.That(bright, Is.GreaterThan(.03f), "The side facing the group must receive light.");
                    Assert.That(dim, Is.LessThan(bright * maximumRatio), "The far edge must read below the illuminated edge.");
                    if (hasOpposingLight) Assert.That(dim, Is.GreaterThan(.0001f), "A real opposing lamp must retain a faint fill.");
                    Assert.That(frame.GetPixel(29, 28).r, Is.EqualTo(baseline.GetPixel(29, 28).r).Within(.0001f));
                    Assert.That(frame.GetPixel(29, 9).r, Is.EqualTo(baseline.GetPixel(29, 9).r).Within(.0001f));
                }
                finally { Object.DestroyImmediate(frame); }
            }

            try
            {
                main.intensity = 1.2f;
                for (int i = 0; i < lamps.Length; i++)
                {
                    var host = new GameObject("Lateral group light");
                    hosts.Add(host);
                    SceneManager.MoveGameObjectToScene(host, main.gameObject.scene);
                    var lamp = host.AddComponent<Light>();
                    lamp.type = LightType.Point;
                    lamp.range = main.range;
                    lamp.color = Color.white;
                    lamp.intensity = .8f;
                    lamp.cullingMask = main.cullingMask;
                    lamp.renderMode = LightRenderMode.ForcePixel;
                    host.AddComponent<SpriteRimLightSource>();
                    lamps[i] = lamp;
                }

                foreach (int side in new[] { 1, -1 })
                {
                    int brightX = side > 0 ? 13 : 42;
                    int dimX = side > 0 ? 42 : 13;
                    foreach (var lamp in lamps) lamp.enabled = false;
                    main.transform.position = center + new Vector3(.6f * side, 0, 2);
                    Object.DestroyImmediate(Render(camera)); // Approach the brightest lamp from its other side.
                    for (int i = 0; i < lamps.Length; i++)
                    {
                        lamps[i].transform.position = center + new Vector3(-side * (.65f + .2f * i), 0, 2);
                        lamps[i].enabled = true;
                    }
                    CheckEdges(brightX, dimX, .43f, true);
                    main.transform.position = center + new Vector3(-.015f * side, 0, 2);
                    CheckEdges(brightX, dimX, .15f, false);
                }

                material.SetVector("_BaseColor", new Vector4(.012f, .009f, .02f, 1));
                foreach (var lamp in lamps) lamp.enabled = false;
                main.enabled = false;
                darkBaseline = Render(camera);
                main.enabled = true;
                VerifyStrongNativeColors(camera, darkBaseline, center, main, lamps);
                main.color = new Color(.08f, .66f, 1);
                main.intensity = .92f;
                foreach (var lamp in lamps) lamp.intensity = .8f;
                lamps[0].color = new Color(.9f, .25f, .05f);
                lamps[1].color = new Color(.1f, .9f, 1);
                lamps[2].color = new Color(.55f, .18f, .8f);
                foreach (int side in new[] { 1, -1 })
                {
                    int nearX = side > 0 ? 13 : 42;
                    foreach (var lamp in lamps) lamp.enabled = false;
                    main.transform.position = center + new Vector3(-side * .65f, 0, 2);
                    AssertNativeCompatibilityEdge(camera, darkBaseline, center, nearX, 28, main);
                    for (int i = 0; i < lamps.Length; i++)
                    {
                        lamps[i].transform.position = center + new Vector3(-side * (1f + .25f * i), 0, 1);
                        lamps[i].enabled = true;
                    }
                    AssertNativeCompatibilityEdge(camera, darkBaseline, center, nearX, 28, main, lamps[0], lamps[1], lamps[2]);
                }
            }
            finally
            {
                main.transform.position = previousPosition;
                main.color = previousColor;
                main.intensity = previousIntensity;
                main.enabled = true;
                material.SetVector("_BaseColor", previousPaint);
                if (darkBaseline) Object.DestroyImmediate(darkBaseline);
                foreach (var host in hosts) Object.DestroyImmediate(host);
            }
        }

        private static void VerifyStrongNativeColors(Camera camera, Texture2D baseline, Vector3 center, Light main, Light[] lamps)
        {
            // Use the authored BaseShip pillar colors and intensity.
            var warm = new Color(1, .18f, .075f);
            var cool = new Color(.09f, .4f, 1);
            var cases = new[] { (color: warm, direction: -1, edge: 13, channel: 0),
                (color: cool, direction: 1, edge: 42, channel: 2) };
            foreach (var test in cases)
            {
                foreach (var lamp in lamps) lamp.enabled = false;
                main.color = test.color;
                main.intensity = 2.6f;
                main.transform.position = center + new Vector3(test.direction * 1.05f, 0, 2);
                AssertNativeHue(camera, baseline, test.edge, test.channel);
                for (int i = 0; i < lamps.Length; i++)
                {
                    lamps[i].color = test.color;
                    lamps[i].intensity = 2.6f;
                    lamps[i].transform.position = center + new Vector3(test.direction * (1.25f + .25f * i), 0, 1);
                    lamps[i].enabled = true;
                }
                AssertNativeHue(camera, baseline, test.edge, test.channel);
            }
        }

        private static void AssertNativeHue(Camera camera, Texture2D baseline, int x, int channel)
        {
            var rendered = Render(camera);
            try
            {
                Color gain = rendered.GetPixel(x, 28) - baseline.GetPixel(x, 28);
                Assert.That(gain[channel], Is.GreaterThan(.02f), "The saturated pillar must visibly light the near edge.");
                Assert.That(gain[channel], Is.GreaterThan(1.5f * Mathf.Max(gain[1], gain[2 - channel])),
                    "The authored red or blue channel must dominate the added rim under strong light.");
            }
            finally { Object.DestroyImmediate(rendered); }
        }

        private static void AssertNativeCompatibilityEdge(Camera camera, Texture2D baseline, Vector3 center, int x, int y, params Light[] lamps)
        {
            // Evaluate the native field for this orthographic fixture, then apply the compatibility mask once.
            float Unorm(float value) => Mathf.Round(Mathf.Clamp01(value) * 255) / 255;
            float Half(float value) => Mathf.HalfToFloat(Mathf.FloatToHalf(value));
            Vector3 BoundRgb(Vector3 value) => value / Mathf.Max(1, Mathf.Max(value.x, Mathf.Max(value.y, value.z)));
            var position = new Vector2((x + .5f) / 64 - .5f, (y + .5f) / 64 - .5f);
            var field = Vector4.zero;
            float key = 0;
            foreach (var lamp in lamps)
            {
                float falloff = Mathf.Clamp01(1 - Vector2.Distance(position, lamp.transform.position) / lamp.range);
                float alpha = falloff * lamp.intensity;
                var lampColor = lamp.color;
                var tint = BoundRgb(new Vector3(lampColor.r, lampColor.g, lampColor.b) * (lamp.intensity * alpha));
                float sourceAlpha = Unorm(alpha);
                field += new Vector4(Unorm(Unorm(tint.x) * sourceAlpha), Unorm(Unorm(tint.y) * sourceAlpha),
                    Unorm(Unorm(tint.z) * sourceAlpha), Unorm(sourceAlpha * sourceAlpha));
                key = Mathf.Max(key, Mathf.Clamp01((1 - Vector2.Distance(center, lamp.transform.position) / lamp.range) * lamp.intensity));
            }
            var bounded = BoundRgb(new Vector3(field.x, field.y, field.z)) * Mathf.Sqrt(key);
            var response = new Vector3(Half(bounded.x), Half(bounded.y), Half(bounded.z));
            var source = baseline.GetPixel(x, y);
            bool gammaBlend = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (gammaBlend) source = source.gamma;
            var dodge = new Vector3(response.x >= 1 ? response.x : source.r / (1 - response.x),
                response.y >= 1 ? response.y : source.g / (1 - response.y),
                response.z >= 1 ? response.z : source.b / (1 - response.z));
            var color = Vector3.Lerp(new Vector3(source.r, source.g, source.b), dodge, Half(Mathf.Clamp01(field.w)));
            var expected = new Color(Mathf.Clamp01(color.x), Mathf.Clamp01(color.y), Mathf.Clamp01(color.z));
            if (gammaBlend) expected = expected.linear;
            var image = Render(camera);
            try
            {
                var actual = image.GetPixel(x, y);
                Assert.That(actual.r, Is.EqualTo(expected.r).Within(.004f), "The single-side field must preserve the compatibility red response.");
                Assert.That(actual.g, Is.EqualTo(expected.g).Within(.004f), "The single-side field must preserve the compatibility green response.");
                Assert.That(actual.b, Is.EqualTo(expected.b).Within(.004f), "The single-side field must preserve the compatibility blue response.");
            }
            finally { Object.DestroyImmediate(image); }
        }

        private static void VerifyNativeBacklight(Camera camera, Renderer actor, Light light, SpriteRimLightSource source, SpriteRimLightingProfile profile)
        {
            var position = light.transform.position;
            var color = light.color;
            var fill = source.DarkEdgeFill;
            var exposure = profile.MinimumExposure;
            var brightness = profile.DarkEdgeBrightness;
            Texture2D baseline = null, back = null;
            try
            {
                light.color = Color.green;
                profile.DarkEdgeBrightness = .25f;
                profile.MinimumExposure = 1;
                source.DarkEdgeFill = .22f;
                source.enabled = false;
                baseline = Render(camera);
                source.enabled = true;
                light.transform.position = actor.bounds.center + Vector3.forward * .7f;
                back = Render(camera);
                float left = back.GetPixel(13, 28).g - baseline.GetPixel(13, 28).g;
                float right = back.GetPixel(42, 28).g - baseline.GetPixel(42, 28).g;
                Assert.That(left, Is.GreaterThan(.01f), "A projected-center rear light keeps the left contour.");
                Assert.That(right, Is.GreaterThan(.01f), "A projected-center rear light keeps the right contour.");
                Assert.That(Mathf.Abs(left - right), Is.LessThan(.01f), "Backlight must not choose an arbitrary side at XY=0.");
                Assert.That(back.GetPixel(29, 28).g, Is.EqualTo(baseline.GetPixel(29, 28).g).Within(.004f), "The opaque body remains unchanged behind its contour.");
                foreach (float x in new[] { -.005f, .005f })
                {
                    light.transform.position = actor.bounds.center + new Vector3(x, 0, .7f);
                    var image = Render(camera);
                    try
                    {
                        Assert.That(image.GetPixel(13, 28).g, Is.EqualTo(back.GetPixel(13, 28).g).Within(.015f));
                        Assert.That(image.GetPixel(42, 28).g, Is.EqualTo(back.GetPixel(42, 28).g).Within(.015f));
                    }
                    finally { Object.DestroyImmediate(image); }
                }
                light.transform.position = actor.bounds.center + Vector3.back * .7f;
                var front = Render(camera);
                try
                {
                    Assert.That(front.GetPixel(13, 28).g - baseline.GetPixel(13, 28).g, Is.LessThan(left * .25f), "A centered front light is not a rear silhouette light.");
                    Assert.That(front.GetPixel(42, 28).g - baseline.GetPixel(42, 28).g, Is.LessThan(right * .25f));
                }
                finally { Object.DestroyImmediate(front); }
            }
            finally
            {
                source.enabled = true;
                source.DarkEdgeFill = fill;
                profile.MinimumExposure = exposure;
                profile.DarkEdgeBrightness = brightness;
                light.color = color;
                light.transform.position = position;
                if (baseline) Object.DestroyImmediate(baseline);
                if (back) Object.DestroyImmediate(back);
            }
        }

        private static void VerifyRearContourWrap(Camera camera, Renderer actor, Material material, Light light, SpriteRimLightSource source, SpriteRimLightingProfile profile, UniversalRenderPipelineAsset pipeline)
        {
            var position = light.transform.position; var color = light.color;
            float intensity = light.intensity, fill = source.DarkEdgeFill;
            var baseColor = material.GetVector("_BaseColor");
            float wrap = profile.InnerWrapStrength, cap = profile.DarkEdgeBrightness, exposure = profile.MinimumExposure;
            int width = profile.InnerWrapWidth;
            bool additionalShadows = pipeline.supportsAdditionalLightShadows;
            var realtimeShadows = typeof(UniversalRenderPipelineAsset).GetProperty(nameof(UniversalRenderPipelineAsset.supportsAdditionalLightShadows));
            Texture2D baseline = null, core = null, wrapped = null, singleSide = null, opposed = null, blocked = null, blockedOnly = null;
            GameObject opposedHost = null, caster = null;
            try
            {
                light.transform.position = actor.bounds.center + Vector3.forward * .7f;
                light.color = Color.green; light.intensity = 2.6f; source.DarkEdgeFill = .22f;
                material.SetVector("_BaseColor", new Vector4(.04f, .04f, .04f, 1));
                profile.MinimumExposure = 1; profile.DarkEdgeBrightness = .56f;
                profile.InnerWrapWidth = 2; profile.InnerWrapStrength = 0;
                source.enabled = false; baseline = Render(camera); source.enabled = true;
                core = Render(camera);
                profile.InnerWrapStrength = .32f; wrapped = Render(camera);
                float edgeGain = wrapped.GetPixel(13, 28).g - baseline.GetPixel(13, 28).g;
                Assert.That(edgeGain, Is.GreaterThan(.1f));
                float corePeak = Mathf.Max(core.GetPixel(13, 28).g, core.GetPixel(42, 28).g);
                float wrappedPeak = Mathf.Max(wrapped.GetPixel(13, 28).g, wrapped.GetPixel(42, 28).g);
                Assert.That(wrappedPeak, Is.EqualTo(corePeak).Within(.004f), "Reducing rear wrap must preserve the bright contour peak.");
                Assert.That(wrapped.GetPixel(13, 28).g, Is.GreaterThanOrEqualTo(core.GetPixel(13, 28).g - .004f), "A partially covered boundary cell may receive wrap, but must not be dimmed.");
                Assert.That(wrapped.GetPixel(17, 28).g - baseline.GetPixel(17, 28).g, Is.LessThan(edgeGain * .1f), "The symmetric rear transition is faint beside the one-cell core.");
                Assert.That(wrapped.GetPixel(21, 28).g, Is.EqualTo(baseline.GetPixel(21, 28).g).Within(.004f), "Rear wrap must not reach the third art cell inside the body.");
                // Several lights on opposite sides must not reconstruct a broad body fill
                // from individually valid directional transitions.
                light.transform.position = actor.bounds.center + new Vector3(-.6f, 0, -.4f);
                singleSide = Render(camera);
                Assert.That(singleSide.GetPixel(17, 28).g - baseline.GetPixel(17, 28).g, Is.GreaterThan(edgeGain * .1f), "Keep the existing one-sided transition.");
                opposedHost = new GameObject("Synthetic opposed light");
                SceneManager.MoveGameObjectToScene(opposedHost, light.gameObject.scene);
                opposedHost.transform.position = actor.bounds.center + new Vector3(.6f, 0, -.4f);
                var other = opposedHost.AddComponent<Light>(); other.type = LightType.Point;
                other.color = light.color; other.intensity = light.intensity; other.range = light.range;
                other.cullingMask = light.cullingMask; other.renderMode = LightRenderMode.ForcePixel;
                var otherSource = opposedHost.AddComponent<SpriteRimLightSource>();
                otherSource.DarkEdgeFill = source.DarkEdgeFill;
                opposed = Render(camera);
                Assert.That(opposed.GetPixel(13, 28).g - baseline.GetPixel(13, 28).g, Is.GreaterThan(.1f));
                Assert.That(opposed.GetPixel(42, 28).g - baseline.GetPixel(42, 28).g, Is.GreaterThan(.1f));
                Assert.That(opposed.GetPixel(17, 28).g - baseline.GetPixel(17, 28).g, Is.LessThan(edgeGain * .1f), "Opposed lights keep the inward transition faint.");
                Assert.That(opposed.GetPixel(21, 28).g, Is.EqualTo(baseline.GetPixel(21, 28).g).Within(.004f), "Opposed wrap stays out of the body interior.");
                // Shadowing must affect the style mix as well as the light color. Otherwise an
                // invisible opposing source still removes the visible side's inward transition.
                realtimeShadows.SetValue(pipeline, false);
                caster = GameObject.CreatePrimitive(PrimitiveType.Cube);
                SceneManager.MoveGameObjectToScene(caster, camera.scene);
                caster.layer = 29;
                caster.transform.position = opposedHost.transform.position;
                caster.transform.localScale = Vector3.one * .15f;
                other.shadows = LightShadows.Hard; other.shadowStrength = 1;
                otherSource.FallbackOccluder = caster.GetComponent<MeshRenderer>();
                blocked = Render(camera);
                AssertSameImage(singleSide, blocked, "A fully blocked opposing light must preserve the visible side's contour style.");
                source.enabled = false;
                blockedOnly = Render(camera);
                AssertSameImage(baseline, blockedOnly, "The style comparison must use a completely occluded opposing source.");
            }
            finally
            {
                source.enabled = true; source.DarkEdgeFill = fill; light.transform.position = position;
                light.color = color; light.intensity = intensity; material.SetVector("_BaseColor", baseColor);
                profile.InnerWrapStrength = wrap; profile.InnerWrapWidth = width;
                profile.DarkEdgeBrightness = cap; profile.MinimumExposure = exposure;
                realtimeShadows.SetValue(pipeline, additionalShadows);
                if (caster) Object.DestroyImmediate(caster);
                if (opposedHost) Object.DestroyImmediate(opposedHost);
                foreach (var image in new[] { baseline, core, wrapped, singleSide, opposed, blocked, blockedOnly }) if (image) Object.DestroyImmediate(image);
            }
        }

        private static void VerifyNativeOverlap(Camera camera, Material material, Light primary, SpriteRimLightSource source,
            SpriteRimLightingProfile profile)
        {
            var baseColor = material.GetVector("_BaseColor");
            var originalColor = primary.color;
            float originalIntensity = primary.intensity;
            float originalCap = profile.DarkEdgeBrightness;
            var host = new GameObject("Synthetic same-side local light");
            SceneManager.MoveGameObjectToScene(host, primary.gameObject.scene);
            host.transform.SetPositionAndRotation(primary.transform.position, primary.transform.rotation);
            var secondary = host.AddComponent<Light>();
            secondary.type = LightType.Point;
            secondary.range = primary.range;
            secondary.cullingMask = primary.cullingMask;
            secondary.renderMode = primary.renderMode;
            secondary.enabled = false;
            host.AddComponent<SpriteRimLightSource>().DarkEdgeFill = .18f;
            Texture2D single = null, duplicate = null;
            try
            {
                profile.DarkEdgeBrightness = .25f;
                material.SetVector("_BaseColor", new Vector4(.035f, .035f, .035f, 1f));
                source.DarkEdgeFill = .18f;
                primary.color = new Color(1f, .5f, .12f);
                primary.intensity = .7f;
                single = Render(camera);
                secondary.color = primary.color;
                secondary.intensity = primary.intensity;
                secondary.enabled = true;
                duplicate = Render(camera);
                AssertSameImage(single, duplicate, "Equal same-side lights must share the single-light brightness budget.");

                secondary.color = new Color(.08f, .66f, 1f);
                float lastWarmth = float.PositiveInfinity;
                for (int i = 0; i <= 4; i++)
                {
                    float t = i / 4f;
                    primary.intensity = Mathf.Lerp(1.35f, .25f, t);
                    secondary.intensity = Mathf.Lerp(.25f, 1.35f, t);
                    var image = Render(camera);
                    try
                    {
                        var edge = image.GetPixel(13, 28);
                        float warmth = edge.r - edge.b;
                        Assert.That(warmth, Is.LessThan(lastWarmth), "Changing the stronger light must smoothly transfer its hue.");
                        if (i == 0) Assert.That(warmth, Is.GreaterThan(.06f));
                        if (i == 4) Assert.That(warmth, Is.LessThan(-.06f));
                        lastWarmth = warmth;
                        Assert.That(Mathf.Max(edge.r, Mathf.Max(edge.g, edge.b)), Is.LessThanOrEqualTo(.251f));
                    }
                    finally { Object.DestroyImmediate(image); }
                }
            }
            finally
            {
                primary.intensity = originalIntensity;
                profile.DarkEdgeBrightness = originalCap;
                primary.color = originalColor;
                source.DarkEdgeFill = 0f;
                material.SetVector("_BaseColor", baseColor);
                if (single) Object.DestroyImmediate(single);
                if (duplicate) Object.DestroyImmediate(duplicate);
                Object.DestroyImmediate(host);
            }
        }

        private static void VerifyDarkEdgeFill(Camera camera, Material material, Light light, SpriteRimLightSource source,
            SpriteRimLightingProfile profile)
        {
            var baseColor = material.GetVector("_BaseColor");
            var lightColor = light.color;
            var position = light.transform.position;
            float intensity = light.intensity;
            float originalCap = profile.DarkEdgeBrightness;
            Texture2D legacy = null, near = null, far = null, whiteLegacy = null, whiteFilled = null;
            try
            {
                profile.DarkEdgeBrightness = .25f;
                light.color = new Color(1f, .5f, .12f);
                light.intensity = .65f;
                material.SetVector("_BaseColor", new Vector4(0f, 0f, 0f, 1f));
                Assert.That(source.DarkEdgeFill, Is.Zero, "Existing marked lights keep their current response.");
                legacy = Render(camera);
                source.DarkEdgeFill = .18f;
                near = Render(camera);
                var edge = near.GetPixel(13, 28);
                Assert.That(edge.r, Is.GreaterThan(legacy.GetPixel(13, 28).r + .05f));
                Assert.That(edge.r, Is.GreaterThan(edge.g).And.LessThanOrEqualTo(.251f), "Dark contour fill is colored and bounded.");
                Assert.That(near.GetPixel(29, 28).r, Is.EqualTo(legacy.GetPixel(29, 28).r).Within(.004f), "Dark fill stays out of the interior.");
                Assert.That(near.GetPixel(13, 16).r, Is.EqualTo(legacy.GetPixel(13, 16).r).Within(.004f), "Occluded art does not get colored.");
                light.transform.position = new Vector3(-2.6f, position.y, position.z);
                far = Render(camera);
                Assert.That(far.GetPixel(13, 28).r, Is.InRange(.01f, edge.r - .01f), "The added color fades with distance.");

                light.transform.position = position;
                material.SetVector("_BaseColor", Vector4.one);
                source.DarkEdgeFill = 0f;
                whiteLegacy = Render(camera);
                source.DarkEdgeFill = .18f;
                whiteFilled = Render(camera);
                AssertSameImage(whiteLegacy, whiteFilled, "Dark fill must leave bright source pixels unchanged.");
            }
            finally
            {
                source.DarkEdgeFill = 0f;
                light.color = lightColor;
                light.intensity = intensity;
                profile.DarkEdgeBrightness = originalCap;
                light.transform.position = position;
                material.SetVector("_BaseColor", baseColor);
                foreach (var image in new[] { legacy, near, far, whiteLegacy, whiteFilled })
                    if (image) Object.DestroyImmediate(image);
            }
        }

        private static void VerifySpatialAndTransparentSources(Camera camera, SpriteRenderer actor, GameObject occluder,
            SpriteRimLighting lighting, SpriteRimLight light, SpriteRimLightingProfile profile, Texture2D texture, Material material)
        {
            var originalSprite=actor.sprite;var originalPosition=actor.transform.position;
            var originalRotation=actor.transform.rotation;var originalScale=actor.transform.localScale;
            bool originalFlip=actor.flipX,occluderEnabled=occluder.activeSelf;
            var occluderPosition=occluder.transform.position;var occluderScale=occluder.transform.localScale;
            var lampPosition=light.transform.position;var lampColor=light.LightColor;var radius=light.Radius;
            float weak=profile.WeakDistance,strong=profile.StrongDistance,scale=profile.StrongScale,exposure=profile.MinimumExposure;
            int queue=material.renderQueue;var baseColor=material.GetVector("_BaseColor");
            Sprite pivotSprite=null;Texture2D originImage=null,pivotImage=null;
            try
            {
                occluder.SetActive(false);light.Shape=LightType.Point;light.LightColor=Color.green;light.Radius=Vector2.one*4;
                profile.WeakDistance=profile.StrongDistance=1;profile.StrongScale=0;profile.MinimumExposure=1;
                light.transform.position=actor.bounds.center+Vector3.left;
                lighting.UpdateLighting();originImage=Render(camera);
                pivotSprite=Sprite.Create(texture,new Rect(0,0,16,16),new Vector2(.15f,.8f),16,0,SpriteMeshType.FullRect);
                actor.sprite=pivotSprite;actor.transform.position=originalPosition+new Vector3(-.35f,.3f,0);
                lighting.UpdateLighting();pivotImage=Render(camera);
                AssertSameImage(originImage,pivotImage,"Changing only the pivot, with the visible sprite fixed in world space, must not change the selected light or rim.");
                actor.sprite=originalSprite;actor.transform.position=originalPosition;
                AssertWorldSideLighting(camera,actor,lighting,light,"center pivot");
                actor.flipX=true;AssertWorldSideLighting(camera,actor,lighting,light,"sprite flip");actor.flipX=false;
                actor.transform.rotation=Quaternion.Euler(0,0,90);AssertWorldSideLighting(camera,actor,lighting,light,"90-degree rotation");
                actor.transform.rotation=Quaternion.Euler(0,0,37);actor.transform.localScale=new Vector3(1.25f,.75f,1);
                AssertWorldSideLighting(camera,actor,lighting,light,"rotation with non-uniform scale");
                actor.transform.rotation=Quaternion.identity;actor.transform.localScale=new Vector3(-1.25f,.75f,1);
                AssertWorldSideLighting(camera,actor,lighting,light,"mirrored non-uniform scale");
                actor.transform.rotation=originalRotation;actor.transform.localScale=originalScale;

                // A transparent source over a coplanar opaque surface must never recolor that surface.
                // Queue-based filtering keeps the source's own alpha blend; it does not replace its material.
                occluder.SetActive(true);occluder.transform.position=originalPosition;occluder.transform.localScale=Vector3.one;
                material.renderQueue=(int)RenderQueue.Transparent;material.SetInt("_SrcBlend",(int)BlendMode.SrcAlpha);
                material.SetInt("_DstBlend",(int)BlendMode.OneMinusSrcAlpha);material.SetInt("_ZWrite",0);
                foreach(float alpha in new[]{.5f,0f})
                {
                    material.SetVector("_BaseColor",new Vector4(.2f,.2f,.2f,alpha));
                    Texture2D unlit=null,enabled=null;
                    try
                    {
                        lighting.enabled=false;unlit=Render(camera);lighting.enabled=true;lighting.UpdateLighting();enabled=Render(camera);
                        Assert.That(lighting.ActiveTargetCount,Is.Zero,"Transparent source materials are preserved rather than post-composited.");
                        AssertSameImage(unlit,enabled,"A translucent or fully faded source must not paint a rim onto a coplanar background.");
                        Assert.That(actor.sharedMaterial,Is.SameAs(material));
                    }
                    finally{if(unlit)Object.DestroyImmediate(unlit);if(enabled)Object.DestroyImmediate(enabled);}
                }
            }
            finally
            {
                actor.sprite=originalSprite;actor.transform.SetPositionAndRotation(originalPosition,originalRotation);
                actor.transform.localScale=originalScale;actor.flipX=originalFlip;
                material.renderQueue=queue;material.SetVector("_BaseColor",baseColor);material.SetInt("_SrcBlend",1);material.SetInt("_DstBlend",0);material.SetInt("_ZWrite",1);
                light.transform.position=lampPosition;light.LightColor=lampColor;light.Radius=radius;
                profile.WeakDistance=weak;profile.StrongDistance=strong;profile.StrongScale=scale;profile.MinimumExposure=exposure;
                occluder.transform.position=occluderPosition;occluder.transform.localScale=occluderScale;occluder.SetActive(occluderEnabled);
                lighting.enabled=true;lighting.UpdateLighting();
                if(pivotSprite)Object.DestroyImmediate(pivotSprite);if(originImage)Object.DestroyImmediate(originImage);if(pivotImage)Object.DestroyImmediate(pivotImage);
            }
        }

        private static void AssertWorldSideLighting(Camera camera, SpriteRenderer actor, SpriteRimLighting lighting, SpriteRimLight light, string scenario)
        {
            light.transform.position=actor.bounds.center+Vector3.left;
            Texture2D baseline=null,lit=null;
            try
            {
                lighting.enabled=false;baseline=Render(camera);lighting.enabled=true;lighting.UpdateLighting();lit=Render(camera);
                Assert.That(lighting.ActiveTargetCount,Is.EqualTo(1),scenario);
                float background=baseline.GetPixel(0,0).r,total=0,moment=0,bodyMoment=0;int bodyPixels=0;
                for(int y=0;y<64;y++)for(int x=0;x<64;x++)
                {
                    var source=baseline.GetPixel(x,y);
                    if(Mathf.Abs(source.r-background)>.02f){bodyMoment+=x;bodyPixels++;}
                    float gain=Mathf.Max(0,lit.GetPixel(x,y).g-source.g);
                    total+=gain;moment+=gain*x;
                }
                Assert.That(bodyPixels,Is.GreaterThan(10),scenario+": source visible");
                Assert.That(total,Is.GreaterThan(.05f),scenario+": light visible");
                Assert.That(moment/total,Is.LessThan(bodyMoment/bodyPixels-.5f),scenario+": a world-left lamp must continue to illuminate the world-left contour");
            }
            finally{if(baseline)Object.DestroyImmediate(baseline);if(lit)Object.DestroyImmediate(lit);}
        }

        private static void VerifyReferenceDarkContours(Camera camera, Renderer actor, Material material,
            SpriteRimLighting lighting, SpriteRimLight light, SpriteRimLightingProfile profile)
        {
            var color=material.GetVector("_BaseColor");var lightColor=light.LightColor;
            var position=light.transform.position;var shape=light.Shape;float intensity=light.Intensity;
            float weak=profile.WeakDistance,strong=profile.StrongDistance,scale=profile.StrongScale;
            float wrap=profile.InnerWrapStrength,strength=profile.Strength,exposure=profile.MinimumExposure,maximum=profile.MaximumLight;
            var edgeTint=profile.EdgeTint;
            var images=new List<Texture2D>();GameObject secondHost=null;
            var extraHosts=new List<GameObject>();
            Texture2D Capture(){var image=Render(camera);images.Add(image);return image;}
            try
            {
                profile.WeakDistance=profile.StrongDistance=1;profile.StrongScale=0;
                profile.InnerWrapStrength=0;profile.Strength=1;profile.MinimumExposure=1;profile.MaximumLight=1;
                material.SetVector("_BaseColor",new Vector4(0,0,0,1));
                light.Shape=LightType.Point;
                light.transform.position=new Vector3(-.5f,0,0);

                light.LightColor = new Color(.08f, .66f, 1, 1);
                light.Intensity = 0;
                lighting.UpdateLighting();
                var blackUnlit = Capture();
                light.Intensity = .6f;
                lighting.UpdateLighting();
                var weakBlue = Capture();
                light.Intensity = .8f;
                lighting.UpdateLighting();
                var risingBlue = Capture();
                light.Intensity = 1;
                lighting.UpdateLighting();
                var ordinaryBlue = Capture();
                var blueContour = ordinaryBlue.GetPixel(13, 28);
                Assert.That(blackUnlit.GetPixel(13, 28).maxColorComponent, Is.LessThan(.0001f));
                Assert.That(weakBlue.GetPixel(13, 28).b, Is.LessThan(.002f));
                Assert.That(risingBlue.GetPixel(13, 28).b, Is.InRange(.002f, blueContour.b * .6f),
                    "Blue reflection should become visible before ordinary intensity and rise with the light.");
                Assert.That(blueContour.b, Is.InRange(.015f, .07f),
                    "Black cloth must show a readable edge under a single ordinary blue lamp.");
                Assert.That(blueContour.r, Is.LessThan(blueContour.b * .1f));
                Assert.That(ordinaryBlue.GetPixel(29, 28).maxColorComponent, Is.LessThan(.0001f),
                    "Light on the silhouette must leave the black body interior dark.");

                light.LightColor = new Color(1, .3f, .1f, 1);
                lighting.UpdateLighting();
                var amberContour = Capture().GetPixel(13, 28);
                Assert.That(amberContour.r, Is.InRange(.015f, .07f),
                    "A warm lamp at the same ordinary intensity must also light the dark edge.");
                Assert.That(amberContour.b, Is.LessThan(amberContour.r * .1f));
                light.LightColor = Color.white;
                lighting.UpdateLighting();
                var single = Capture();

                secondHost=new GameObject("Reference-field opposing light");
                SceneManager.MoveGameObjectToScene(secondHost,actor.gameObject.scene);
                var second=secondHost.AddComponent<SpriteRimLight>();second.Radius=light.Radius;
                second.LightColor=Color.white;second.Intensity=1;secondHost.transform.position=new Vector3(.5f,0,0);
                lighting.Configure(new[]{actor},new[]{light,second},profile);lighting.UpdateLighting();var black=Capture();
                float ordinaryKey = black.GetPixel(13, 28).b;
                Assert.That(ordinaryKey, Is.InRange(single.GetPixel(13, 28).b + .005f, .11f),
                    "Opposed ordinary lights must preserve a readable key edge with bounded brightness.");
                float ordinaryFill = black.GetPixel(42, 28).b;
                Assert.That(ordinaryFill, Is.InRange(.008f, ordinaryKey * .7f));
                Assert.That(ordinaryFill, Is.LessThan(single.GetPixel(13, 28).b * .85f),
                    "Limited field sharing must keep the secondary edge below a single key.");
                light.LightColor=second.LightColor=new Color(.02f,.3f,1,1);
                light.Intensity=second.Intensity=2;
                lighting.UpdateLighting();var mixedBlack=Capture();var mixedEdge=mixedBlack.GetPixel(13,28);
                Assert.That(mixedEdge.b,Is.GreaterThan(.002f),
                    "A saturated blue field with a weaker red field must reveal a colored black contour.");
                Assert.That(mixedEdge.b,Is.LessThan(.16f),
                    "The recovered mixed-field branch must keep black detail below a white/neon contour.");
                Assert.That(mixedEdge.r,Is.LessThan(mixedEdge.b*.08f),
                    "A trace of red must not turn a cool reflected edge white.");
                light.LightColor=second.LightColor=Color.white;
                light.Intensity=second.Intensity=1;
                material.SetVector("_BaseColor",new Vector4(.002f,.004f,.012f,1));
                profile.Strength=0;lighting.UpdateLighting();var bodyBase=Capture();profile.Strength=1;
                second.enabled=false;lighting.UpdateLighting();var darkSingle=Capture();
                second.enabled=true;lighting.UpdateLighting();var combined=Capture();
                float keyGain=combined.GetPixel(13,28).b-bodyBase.GetPixel(13,28).b;
                float fillGain=combined.GetPixel(42,28).b-bodyBase.GetPixel(42,28).b;
                Assert.That(keyGain,Is.GreaterThan(darkSingle.GetPixel(13,28).b-bodyBase.GetPixel(13,28).b+.0005f),
                    "Opposed light fields retain the reference's readable response on dark key-side material.");
                Assert.That(fillGain,Is.InRange(.00005f,keyGain*.7f),
                    "The colored dark edge must remain visible on the opposed contour.");
                var body=combined.GetPixel(29,28);var unlitBody=bodyBase.GetPixel(29,28);
                Assert.That(body.r,Is.EqualTo(unlitBody.r).Within(.0001f));
                Assert.That(body.g,Is.EqualTo(unlitBody.g).Within(.0001f));
                Assert.That(body.b,Is.EqualTo(unlitBody.b).Within(.0001f),
                    "The dark body between the contours must retain its scene shading.");
                second.enabled=false;lighting.UpdateLighting();var removed=Capture();
                AssertSameImage(darkSingle,removed,"Disabling the extra field must immediately restore the single-light image.");

                second.enabled=true;secondHost.transform.position=light.transform.position;
                lighting.UpdateLighting();var overlap=Capture();
                float singleGain=darkSingle.GetPixel(13,28).b-bodyBase.GetPixel(13,28).b;
                float overlapGain=overlap.GetPixel(13,28).b-bodyBase.GetPixel(13,28).b;
                Assert.That(singleGain,Is.GreaterThan(.00005f));
                Assert.That(overlapGain,Is.InRange(singleGain,singleGain*1.08f),
                    "A duplicate lamp may gently increase the edge response without triggering a shared Color Dodge singularity.");
                var overlappingLights=new List<SpriteRimLight>{light,second};
                for(int i=0;i<2;i++)
                {
                    var host=new GameObject("Additional overlapping reference light");extraHosts.Add(host);
                    SceneManager.MoveGameObjectToScene(host,actor.gameObject.scene);host.transform.position=light.transform.position;
                    var extra=host.AddComponent<SpriteRimLight>();extra.Radius=light.Radius;
                    extra.LightColor=Color.white;extra.Intensity=light.Intensity;overlappingLights.Add(extra);
                }
                lighting.Configure(new[]{actor},overlappingLights.ToArray(),profile);lighting.UpdateLighting();var four=Capture();
                float fourGain=four.GetPixel(13,28).b-bodyBase.GetPixel(13,28).b;
                Assert.That(fourGain,Is.InRange(overlapGain,singleGain*1.1f),
                    "One key and three fills must remain below 1.1 times the single-lamp added response.");
                Assert.That(four.GetPixel(29,28).b,Is.EqualTo(unlitBody.b).Within(.0001f));
                foreach(var host in extraHosts)Object.DestroyImmediate(host);extraHosts.Clear();
                secondHost.transform.position=new Vector3(.5f,0,0);
                lighting.Configure(new[]{actor},new[]{light,second},profile);

                second.enabled=false;profile.EdgeTint=new Color(2,2,2,1);
                lighting.UpdateLighting();var tinted=Capture();
                Assert.That(tinted.GetPixel(13,28).b,Is.InRange(darkSingle.GetPixel(13,28).b,.1f),
                    "HDR tint must retain the single-light mask bound instead of saturating a dark material to white.");
                profile.EdgeTint=edgeTint;

                second.enabled=true;secondHost.transform.position=light.transform.position;
                light.Intensity=second.Intensity=2;
                light.LightColor=new Color(1,.3f,.1f,1);second.LightColor=new Color(.08f,.66f,1,1);
                material.SetVector("_BaseColor",new Vector4(.12f,.2f,.3f,1));
                profile.Strength=0;lighting.UpdateLighting();var colorBase=Capture();
                profile.Strength=1;lighting.UpdateLighting();var colorMix=Capture();
                var colorEdge=colorMix.GetPixel(13,28);var baseEdge=colorBase.GetPixel(13,28);
                Assert.That(colorEdge.r-baseEdge.r,Is.GreaterThan(colorEdge.g-baseEdge.g),
                    "Strong warm/cool overlap must retain the dominant warm hue instead of the reference saturation branch's green cast.");
                Assert.That(colorEdge.b,Is.GreaterThan(baseEdge.b+.005f),
                    "The cool lamp must still contribute blue when its reference saturated branch would borrow a darker red channel.");
                var colorBody=colorMix.GetPixel(29,28);var baseBody=colorBase.GetPixel(29,28);
                Assert.That(colorBody.r,Is.EqualTo(baseBody.r).Within(.0001f));
                Assert.That(colorBody.g,Is.EqualTo(baseBody.g).Within(.0001f));
                Assert.That(colorBody.b,Is.EqualTo(baseBody.b).Within(.0001f));
                light.LightColor=second.LightColor=Color.white;secondHost.transform.position=new Vector3(.5f,0,0);

                material.SetVector("_BaseColor",new Vector4(0,0,0,1));
                second.enabled=true;light.Intensity=second.Intensity=2;
                lighting.UpdateLighting();var intense=Capture();
                float blackKey=intense.GetPixel(13,28).b;
                float blackFill=intense.GetPixel(42,28).b;
                Assert.That(blackKey,Is.InRange(.07f,.15f),
                    "Strong white light must produce a readable dark contour without flattening it into a white rim.");
                Assert.That(blackKey, Is.GreaterThan(ordinaryKey));
                Assert.That(blackFill,Is.InRange(.035f,blackKey*.7f),"Keep the strong-light fill below the key.");
                body=intense.GetPixel(29,28);
                Assert.That(Mathf.Max(body.r,Mathf.Max(body.g,body.b)),Is.LessThan(.0001f));

                second.enabled=false;
                light.Intensity=1.30f;lighting.UpdateLighting();var nearSaturation=Capture();
                light.Intensity=1.36f;lighting.UpdateLighting();var saturated=Capture();
                Assert.That(saturated.GetPixel(13,28).b,Is.EqualTo(nearSaturation.GetPixel(13,28).b).Within(.006f),
                    "Near-black art must not flash when the quantized field reaches saturation.");
                material.SetVector("_BaseColor",new Vector4(.15f,.3f,.5f,1));
                lighting.UpdateLighting();var lightPaint=Capture();
                Assert.That(lightPaint.GetPixel(13,28).b,Is.GreaterThan(blackKey*3),
                    "Dark and bright painted edges must remain distinct under the same strong field.");

                light.Intensity = 2;
                material.SetVector("_BaseColor", new Vector4(.012f, .001f, .003f, 1));
                profile.Strength = 0;
                lighting.UpdateLighting();
                var redUnlit = Capture();
                profile.Strength = 1;
                lighting.UpdateLighting();
                var redPaint = Capture();
                material.SetVector("_BaseColor", new Vector4(.003f, .001f, .012f, 1));
                profile.Strength = 0;
                lighting.UpdateLighting();
                var blueUnlit = Capture();
                profile.Strength = 1;
                lighting.UpdateLighting();
                var bluePaint = Capture();
                var redDetail = redPaint.GetPixel(13, 28);
                var blueDetail = bluePaint.GetPixel(13, 28);
                Assert.That(redDetail.r, Is.GreaterThan(blackKey), "Painted dark accents should read above black cloth.");
                Assert.That(redDetail.r, Is.GreaterThan(redDetail.b * 1.7f));
                Assert.That(blueDetail.b, Is.EqualTo(redDetail.r).Within(.001f));
                Assert.That(blueDetail.b, Is.GreaterThan(blueDetail.r * 1.7f));
                Assert.That(redPaint.GetPixel(29, 28).r, Is.EqualTo(redUnlit.GetPixel(29, 28).r).Within(.0001f));
                Assert.That(bluePaint.GetPixel(29, 28).b, Is.EqualTo(blueUnlit.GetPixel(29, 28).b).Within(.0001f));

                second.enabled=false;material.SetVector("_BaseColor",new Vector4(.002f,.004f,.012f,1));
                light.LightColor=Color.blue;light.Intensity=1.2f;
                lighting.UpdateLighting();var blue=Capture();var blueEdge=blue.GetPixel(13,28);
                Assert.That(blueEdge.b,Is.GreaterThan(.01f),"Bright blue light must reveal dark blue material detail.");
                Assert.That(blueEdge.b,Is.GreaterThan(blueEdge.r*20),"The bright-dark response must preserve the incident color.");

                light.Intensity=.65f;material.SetVector("_BaseColor",new Vector4(.002f,.004f,.012f,1));
                profile.Strength=0;lighting.UpdateLighting();var darkBase=Capture();
                profile.Strength=1;lighting.UpdateLighting();var dark=Capture();
                float darkGain=dark.GetPixel(13,28).b-darkBase.GetPixel(13,28).b;
                Assert.That(darkGain,Is.GreaterThan(darkBase.GetPixel(13,28).b*.03f+.000001f),
                    "Unsaturated dark blue must still receive a color-dependent edge response.");
                var originalBody=darkBase.GetPixel(29,28);var litBody=dark.GetPixel(29,28);
                Assert.That(litBody.r,Is.EqualTo(originalBody.r).Within(.0001f));
                Assert.That(litBody.g,Is.EqualTo(originalBody.g).Within(.0001f));
                Assert.That(litBody.b,Is.EqualTo(originalBody.b).Within(.0001f));
                material.SetVector("_BaseColor",new Vector4(.08f,.1f,.12f,1));
                profile.Strength=0;lighting.UpdateLighting();var paleBase=Capture();
                profile.Strength=1;lighting.UpdateLighting();var pale=Capture();
                float paleEdge = pale.GetPixel(13, 28).b;
                float paleGain = paleEdge - paleBase.GetPixel(13, 28).b;
                Assert.That(paleGain, Is.GreaterThan(darkGain),
                    "A pale material should retain a stronger rim response under the same weak lamp.");
                Assert.That(paleEdge, Is.GreaterThan(dark.GetPixel(13, 28).b * 4),
                    "The shaded edge must retain clear brightness separation between pale and dark artwork.");

                material.SetVector("_BaseColor", new Vector4(.012f, .001f, .003f, 1));
                light.LightColor = new Color(1, .3f, .1f, 1);
                light.Intensity = 1.3f;
                lighting.UpdateLighting();
                var paintedKey = Capture().GetPixel(13, 28);
                var referenceKey = ExpectedReferenceEdge(redUnlit.GetPixel(13, 28), 13, 28, light, profile);
                Assert.That(referenceKey.r, Is.GreaterThan(blackKey * 2));
                Assert.That(paintedKey.r, Is.EqualTo(referenceKey.r).Within(.006f),
                    "The key must retain the compatibility response on strongly lit dark paint.");
                Assert.That(paintedKey.g, Is.EqualTo(referenceKey.g).Within(.006f));
                Assert.That(paintedKey.b, Is.EqualTo(referenceKey.b).Within(.006f));
            }
            finally
            {
                if(secondHost)Object.DestroyImmediate(secondHost);
                foreach(var host in extraHosts)if(host)Object.DestroyImmediate(host);
                foreach(var image in images)Object.DestroyImmediate(image);
                material.SetVector("_BaseColor",color);light.LightColor=lightColor;light.Intensity=intensity;
                light.Shape=shape;light.transform.position=position;
                profile.WeakDistance=weak;profile.StrongDistance=strong;profile.StrongScale=scale;
                profile.InnerWrapStrength=wrap;profile.Strength=strength;profile.MinimumExposure=exposure;profile.MaximumLight=maximum;
                profile.EdgeTint=edgeTint;
                lighting.Configure(new[]{actor},new[]{light},profile);lighting.UpdateLighting();
            }
        }

        private static Color ExpectedReferenceEdge(Color source,int x,int y,SpriteRimLight light,SpriteRimLightingProfile profile)
        {
            var position=new Vector3((x+.5f)/64f-.5f,(y+.5f)/64f-.5f,0);
            var q=light.transform.InverseTransformPoint(position);q.x/=light.Radius.x;q.y/=light.Radius.y;
            float falloff=Mathf.Pow(Mathf.Max(0,1-new Vector2(q.x,q.y).magnitude),light.LightPower);
            float alpha=falloff*light.LightColor.a*light.Intensity;
            float Quantize(float value)=>Mathf.Round(Mathf.Clamp01(value)*255)/255;
            float fieldAlpha=profile.ReferenceEdgeResponse?Quantize(Quantize(alpha)*Quantize(alpha)):Mathf.Clamp01(alpha*alpha);
            Assert.That(light.TryGetInfluence(Vector3.zero,out _,out float intensity),Is.True);
            float response=Mathf.Pow(intensity,profile.ResponsePower);
            float exposure=Mathf.Lerp(1,profile.MinimumExposure*light.MinimumGlobalExposure,intensity);
            float blend=fieldAlpha*profile.Strength;
            Color input=profile.GammaBlend && QualitySettings.activeColorSpace==ColorSpace.Linear?source.gamma:source;
            float[] b={input.r,input.g,input.b},c={light.LightColor.r,light.LightColor.g,light.LightColor.b};
            float[] value=new float[3];
            for(int i=0;i<3;i++){
                float incident=profile.ReferenceEdgeResponse?Quantize(Quantize(c[i]*light.Intensity*alpha)*Quantize(alpha)):Mathf.Clamp01(c[i]*light.Intensity*fieldAlpha);
                float f=incident*response;
                float red=Quantize(Quantize(c[0]*light.Intensity*alpha)*Quantize(alpha))*response;
                float saturated=profile.ReferenceEdgeResponse&&i>0&&red>0?red:f;
                float dodge=f>=1?saturated:b[i]/(1-f);
                value[i]=Mathf.Min(Mathf.Lerp(b[i],dodge,blend),profile.MaximumLight)*(profile.ReferenceEdgeResponse?1:exposure);
            }
            var result=new Color(value[0],value[1],value[2],source.a);
            if(profile.ReferenceEdgeResponse&&profile.LimitAddedHdr)result=new Color(Mathf.Clamp01(result.r),Mathf.Clamp01(result.g),Mathf.Clamp01(result.b),source.a);
            if(profile.GammaBlend && QualitySettings.activeColorSpace==ColorSpace.Linear)result=result.linear;
            if(!profile.ReferenceEdgeResponse)return result;
            return new Color(source.r+Mathf.Max(0,result.r-source.r)*exposure,
                source.g+Mathf.Max(0,result.g-source.g)*exposure,source.b+Mathf.Max(0,result.b-source.b)*exposure,source.a);
        }
        private static void AssertSameImage(Texture2D expected,Texture2D actual,string reason) => AssertImageDelta(expected,actual,.004f,reason);
        private static void AssertImageDelta(Texture2D expected,Texture2D actual,float tolerance,string reason)
        {
            var a=expected.GetPixels();var b=actual.GetPixels();float maximum=0;
            for(int i=0;i<a.Length;i++)maximum=Mathf.Max(maximum,Mathf.Abs(a[i].r-b[i].r),Mathf.Abs(a[i].g-b[i].g),Mathf.Abs(a[i].b-b[i].b));
            Assert.That(maximum,Is.LessThanOrEqualTo(tolerance),reason);
        }
        private static Texture2D Render(Camera camera)
        {
            var target=new RenderTexture(64,64,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();var previous=RenderTexture.active;
            try
            {
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                RenderPipeline.SubmitRenderRequest(camera, request);
                RenderTexture.active=target;var image=new Texture2D(64,64,TextureFormat.RGBAFloat,false,true);image.ReadPixels(new Rect(0,0,64,64),0,0);image.Apply();return image;
            }
            finally {RenderTexture.active=previous;target.Release();Object.DestroyImmediate(target);}
        }
    }
}
#endif
