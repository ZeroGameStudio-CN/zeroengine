using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Scripting.APIUpdating;

namespace ZeroEngine.Render.Urp
{
    [MovedFrom(true, "POB", "POB.Rendering", "SpriteRimReferenceRendererFeature")]
    public sealed class SpriteRimRendererFeature : ScriptableRendererFeature
    {
        private RimPass pass;
        private OutlinePass outlinePass;
        public override void Create()
        {
            pass ??= new RimPass();
            outlinePass ??= new OutlinePass();
        }
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!Application.isPlaying || renderingData.cameraData.cameraType != CameraType.Game ||
                renderingData.cameraData.renderType != CameraRenderType.Base) return;
            pass ??= new RimPass();
            if (pass.Prepare(renderer, renderingData.cameraData.camera, renderingData.lightData)) renderer.EnqueuePass(pass);
            if (SpriteSilhouetteOutlineRegistry.ActiveCount > 0)
            {
                outlinePass ??= new OutlinePass();
                if (outlinePass.Prepare(renderingData.cameraData.camera, renderingData.lightData)) renderer.EnqueuePass(outlinePass);
                else SpriteSilhouetteOutlineRegistry.LastDrawnCount = 0;
            }
            else
            {
                SpriteSilhouetteOutlineRegistry.LastDrawnCount = 0;
            }
        }
        protected override void Dispose(bool disposing)
        {
            pass?.Dispose(); pass = null;
            outlinePass?.Dispose(); outlinePass = null;
        }

        private sealed class RimPass : ScriptableRenderPass
        {
            private readonly List<SpriteRimDraw> draws = new();
            private readonly List<SpriteRimNativeSource> nativeSources = new();
            private readonly Plane[] planes = new Plane[6];
            private static readonly int SceneColorId = Shader.PropertyToID("_RimEnhanceSceneColor");
            private static readonly int SceneScaleId = Shader.PropertyToID("_RimEnhanceSceneScaleBias");
            private static readonly int ShadowDistanceSqId = Shader.PropertyToID("_RimEnhanceAdditionalShadowDistanceSq");

            internal RimPass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques + 1;
                ConfigureInput(ScriptableRenderPassInput.Depth);
                requiresIntermediateTexture = true;
            }
            internal bool Prepare(ScriptableRenderer renderer, Camera camera, LightData lightData)
            {
                nativeSources.Clear();
                NativeArray<VisibleLight> lights = lightData.visibleLights;
                bool useShadowIndices = HasPackedShadowIndices(renderer);
                for (int i = 0; i < lights.Length; i++)
                {
                    var light = lights[i].light;
                    if (!light || !light.isActiveAndEnabled || !float.IsFinite(light.intensity) || light.intensity <= 0 ||
                        (light.type != LightType.Point && light.type != LightType.Spot)) continue;
                    if (!light.TryGetComponent<SpriteRimLightSource>(out var source) || !source.isActiveAndEnabled) continue;
                    // URP packs forward shadow parameters in visible-light order, skipping the main light.
                    int index = i - (lightData.mainLightIndex >= 0 && i > lightData.mainLightIndex ? 1 : 0);
                    int shadowIndex = useShadowIndices && i != lightData.mainLightIndex &&
                        index < lightData.additionalLightsCount && light.shadows != LightShadows.None && light.shadowStrength > 0
                        ? index : -1;
                    nativeSources.Add(new SpriteRimNativeSource(light, source, shadowIndex));
                }
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
                SpriteRimRegistry.Collect(camera, planes, nativeSources, draws);
                return draws.Count > 0;
            }

            private static bool HasPackedShadowIndices(ScriptableRenderer renderer)
            {
                var asset = UniversalRenderPipeline.asset;
                if (!asset || !asset.supportsAdditionalLightShadows) return false;
                var renderers = asset.renderers;
                var data = asset.rendererDataList;
                for (int i = 0; i < renderers.Length && i < data.Length; i++)
                {
                    if (renderers[i] != renderer || data[i] is not UniversalRendererData universal) continue;
                    // Deferred without transparent shadow receiving packs only shadow casters.
                    return universal.renderingMode == RenderingMode.Forward ||
                        universal.renderingMode == RenderingMode.ForwardPlus || universal.shadowTransparentReceive;
                }
                return false;
            }

            private sealed class PassData
            {
                internal TextureHandle Source, Destination;
                internal readonly List<SpriteRimDraw> Draws = new();
                internal Rect FullViewport, ActorViewport;
                internal float AdditionalShadowDistanceSq;
            }
            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var camera = frameData.Get<UniversalCameraData>();
                if (resources.isActiveTargetBackBuffer || !resources.cameraDepthTexture.IsValid()) return;
                var source = resources.activeColorTexture;
                var desc = renderGraph.GetTextureDesc(source);
                desc.name = "Pixel rim camera color"; desc.clearBuffer = false;
                var destination = renderGraph.CreateTexture(desc);
                var size = desc.CalculateFinalDimensions(); var rect = camera.camera.rect;
                using (var builder = renderGraph.AddRasterRenderPass<PassData>("Pixel rim: multi-light composite", out var data))
                {
                    data.Source = source; data.Destination = destination;
                    data.Draws.Clear();
                    data.Draws.AddRange(draws);
                    data.FullViewport = new Rect(0, 0, size.x, size.y);
                    data.ActorViewport = new Rect(rect.x * size.x, rect.y * size.y, rect.width * size.x, rect.height * size.y);
                    builder.UseTexture(source, AccessFlags.Read);
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    var shadowAtlas = resources.additionalShadowsTexture;
                    if (shadowAtlas.IsValid())
                    {
                        data.AdditionalShadowDistanceSq = camera.maxShadowDistance * camera.maxShadowDistance;
                        builder.UseTexture(shadowAtlas, AccessFlags.Read);
                    }
                    foreach (var draw in data.Draws) builder.UseTexture(renderGraph.ImportTexture(draw.Silhouette.ReferenceHandle), AccessFlags.Read);
                    builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    {
                        RTHandle handle = data.Source;
                        Vector2 scale = handle.useScaling ? new Vector2(handle.rtHandleProperties.rtHandleScale.x, handle.rtHandleProperties.rtHandleScale.y) : Vector2.one;
                        bool flip = context.GetTextureUVOrigin(in data.Source) != context.GetTextureUVOrigin(in data.Destination);
                        var bias = flip ? new Vector4(scale.x, -scale.y, 0, scale.y) : new Vector4(scale.x, scale.y, 0, 0);
                        context.cmd.SetViewport(data.FullViewport);
                        Blitter.BlitTexture(context.cmd, handle, bias, 0f, false);
                        context.cmd.SetGlobalTexture(SceneColorId, data.Source); context.cmd.SetGlobalVector(SceneScaleId, bias);
                        context.cmd.SetGlobalFloat(ShadowDistanceSqId, data.AdditionalShadowDistanceSq);
                        context.cmd.SetViewport(data.ActorViewport);
                        foreach (var draw in data.Draws)
                            if (draw.Renderer && draw.Renderer.enabled)
                                for (int i = 0; i < draw.Materials.Count && i < draw.SubmeshIndices.Count; i++)
                                    context.cmd.DrawRenderer(draw.Renderer, draw.Materials[i], draw.SubmeshIndices[i], 0);
                        data.Draws.Clear();
                    });
                }
                resources.cameraColor = destination;
            }
            internal void Dispose()
            {
                nativeSources.Clear();
                draws.Clear();
            }
        }

        private sealed class OutlinePass : ScriptableRenderPass
        {
            private readonly List<SpriteSilhouetteOutlineRegistry.OutlineEntry> entries = new();
            private readonly Plane[] planes = new Plane[6];
            private Material material;
            private Mesh quadMesh;

            internal OutlinePass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques + 2;
                ConfigureInput(ScriptableRenderPassInput.Depth);
                requiresIntermediateTexture = true;
            }

            internal bool Prepare(Camera camera, LightData lightData)
            {
                entries.Clear();
                if (!camera || !EnsureResources()) return false;
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
                SpriteSilhouetteOutlineRegistry.Collect(camera, planes, lightData, entries);
                return entries.Count > 0;
            }

            private bool EnsureResources()
            {
                if (!material)
                {
                    var shader = Resources.Load<Shader>("ZeroEngine/SpriteSilhouetteOutline");
                    if (!shader || !shader.isSupported) return false;
                    material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
                if (!quadMesh)
                {
                    quadMesh = new Mesh { name = "ZeroEngineSilhouetteOutlineQuad", hideFlags = HideFlags.HideAndDontSave };
                    quadMesh.SetVertices(new[]
                    {
                        new Vector3(0f, 0f, 0f),
                        new Vector3(1f, 0f, 0f),
                        new Vector3(1f, 1f, 0f),
                        new Vector3(0f, 1f, 0f)
                    });
                    quadMesh.SetUVs(0, new[]
                    {
                        new Vector2(0f, 0f),
                        new Vector2(1f, 0f),
                        new Vector2(1f, 1f),
                        new Vector2(0f, 1f)
                    });
                    quadMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
                    quadMesh.UploadMeshData(markNoLongerReadable: true);
                }
                return true;
            }

            private sealed class PassData
            {
                internal readonly List<SpriteSilhouetteOutlineRegistry.OutlineEntry> Entries = new();
                internal Material Material;
                internal Mesh QuadMesh;
                internal Rect ActorViewport;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (entries.Count == 0 || !material || !quadMesh) return;
                var resources = frameData.Get<UniversalResourceData>();
                var camera = frameData.Get<UniversalCameraData>();
                if (resources.isActiveTargetBackBuffer || !resources.cameraDepthTexture.IsValid()) return;

                var colorTarget = resources.activeColorTexture;
                var desc = renderGraph.GetTextureDesc(colorTarget);
                var size = desc.CalculateFinalDimensions();
                var rect = camera.camera.rect;

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("Pixel silhouette: exterior outline", out var data))
                {
                    data.Entries.Clear();
                    data.Entries.AddRange(entries);
                    data.Material = material;
                    data.QuadMesh = quadMesh;
                    data.ActorViewport = new Rect(rect.x * size.x, rect.y * size.y, rect.width * size.x, rect.height * size.y);

                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    if (resources.mainShadowsTexture.IsValid())
                        builder.UseTexture(resources.mainShadowsTexture, AccessFlags.Read);
                    if (resources.additionalShadowsTexture.IsValid())
                        builder.UseTexture(resources.additionalShadowsTexture, AccessFlags.Read);
                    for (int i = 0; i < data.Entries.Count; i++)
                    {
                        var handle = data.Entries[i].Silhouette?.ReferenceHandle;
                        if (handle != null)
                            builder.UseTexture(renderGraph.ImportTexture(handle), AccessFlags.Read);
                    }
                    builder.SetRenderAttachment(colorTarget, 0, AccessFlags.Write);
                    builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    {
                        context.cmd.SetViewport(data.ActorViewport);
                        int drawn = 0;
                        for (int i = 0; i < data.Entries.Count; i++)
                        {
                            var entry = data.Entries[i];
                            if (!entry.Renderer || !entry.Renderer.enabled || entry.Silhouette == null || !entry.Silhouette.Texture)
                                continue;
                            context.cmd.DrawMesh(data.QuadMesh, entry.QuadMatrix, data.Material, 0, 0, entry.PropertyBlock);
                            drawn++;
                        }
                        SpriteSilhouetteOutlineRegistry.LastDrawnCount = drawn;
                        data.Entries.Clear();
                    });
                }
            }

            internal void Dispose()
            {
                entries.Clear();
                if (material) Object.DestroyImmediate(material);
                if (quadMesh) Object.DestroyImmediate(quadMesh);
                material = null;
                quadMesh = null;
            }
        }
    }
}
