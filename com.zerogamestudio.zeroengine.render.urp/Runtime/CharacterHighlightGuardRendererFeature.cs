using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Softly compresses neutral/white highlight peaks on registered actors before Bloom to prevent
    /// white hair/clothes blowout, and optionally restores the subtracted brightness after PostProcessing
    /// with URP PaniniProjection and LensDistortion UV alignment so actor brightness stays consistent
    /// across heavy-Bloom, mild-Bloom, and non-Bloom rooms without altering scene lights or actor shaders.
    /// </summary>
    public sealed class CharacterHighlightGuardRendererFeature : ScriptableRendererFeature
    {
        public const string DefaultShaderName = "Hidden/ZeroEngine/CharacterHighlightGuard";
        public const string DefaultShaderResourcePath = "ZeroEngine/CharacterHighlightGuard";

        [SerializeField] private Shader guardShader;
        [SerializeField] private string[] supportedShaderNames = Array.Empty<string>();
        [SerializeField, Range(0.2f, 0.9f)] private float kneeThresholdRatio = 0.50f;
        [SerializeField, Range(0.6f, 1.3f)] private float ceilingThresholdRatio = 1.025f;
        [SerializeField] private bool protectChromaticHighlights = true;
        [SerializeField, Min(0f)] private float minBloomIntensity = 1.5f;
        [SerializeField, Min(0f)] private float fullBloomIntensity = 3.0f;
        [SerializeField] private bool restoreAfterPostProcess = true;
        [SerializeField, Range(0f, 1f)] private float restoreStrength = 1.0f;
        [SerializeField, Range(0.5f, 1.5f)] private float restoreMaxGain = 1.05f;

        private Shader cachedDefaultShader;
        private GuardPass guardPass;
        private RestorePass restorePass;

        public Shader GuardShader => guardShader;
        public IReadOnlyList<string> SupportedShaderNames => supportedShaderNames ?? Array.Empty<string>();
        public float KneeThresholdRatio => kneeThresholdRatio;
        public float CeilingThresholdRatio => ceilingThresholdRatio;
        public bool ProtectChromaticHighlights => protectChromaticHighlights;
        public float MinBloomIntensity => minBloomIntensity;
        public float FullBloomIntensity => fullBloomIntensity;
        public bool RestoreAfterPostProcess => restoreAfterPostProcess;
        public float RestoreStrength => restoreStrength;
        public float RestoreMaxGain => restoreMaxGain;
        public static int LastDrawnRendererCount { get; private set; }
        public static bool LastRestoreApplied { get; private set; }

        public static float ComputeIntensityStrength(
            float bloomIntensity,
            float minIntensity,
            float fullIntensity)
        {
            float low = Mathf.Max(0f, minIntensity);
            if (bloomIntensity <= low) return 0f;
            float high = Mathf.Max(low, fullIntensity);
            if (high <= low + 1e-4f || bloomIntensity >= high) return 1f;
            float t = Mathf.Clamp01((bloomIntensity - low) / (high - low));
            return t * t * (3f - 2f * t);
        }

        public static Vector4 ComputeGuardParams(
            float bloomThresholdGamma,
            float kneeRatio,
            float ceilingRatio,
            bool chromaProtect,
            float strength = 1f)
        {
            float linearThreshold = Mathf.GammaToLinearSpace(Mathf.Max(bloomThresholdGamma, 0.01f));
            float clampedKneeRatio = Mathf.Clamp(kneeRatio, 0.1f, 0.95f);
            float clampedCeilingRatio = Mathf.Max(ceilingRatio, clampedKneeRatio + 0.05f);
            float knee = Mathf.Max(0.05f, linearThreshold * clampedKneeRatio);
            float ceiling = Mathf.Max(knee + 0.05f, linearThreshold * clampedCeilingRatio);
            return new Vector4(Mathf.Clamp01(strength), knee, ceiling, chromaProtect ? 1f : 0f);
        }

        public static bool CanUseRestoreMrt(
            bool restoreRequested,
            float strength,
            int msaaSamples,
            bool renderSupported,
            bool sampleSupported,
            bool linearSupported,
            int supportedRenderTargets)
        {
            return restoreRequested &&
                   strength > 0.001f &&
                   msaaSamples <= 1 &&
                   supportedRenderTargets >= 2 &&
                   renderSupported &&
                   sampleSupported &&
                   linearSupported;
        }

        public static Vector4 ComputePaniniParams(
            float fieldOfView,
            int width,
            int height,
            float distance,
            float cropToFit)
        {
            if (distance <= 1e-5f || width <= 0 || height <= 0)
                return Vector4.zero;

            float fovY = fieldOfView * Mathf.Deg2Rad;
            float aspect = width / (float)height;
            float viewExtY = Mathf.Tan(0.5f * fovY);
            float viewExtX = aspect * viewExtY;

            float viewDist = 1f + distance;
            float projHyp = Mathf.Sqrt(viewExtX * viewExtX + 1f);
            float cylDistMinusD = 1f / projHyp;
            float cylDist = cylDistMinusD + distance;
            float cropScale = (cylDistMinusD * viewDist) / cylDist;
            float cropExtX = viewExtX * cropScale;
            float cropExtY = viewExtY * cropScale;

            float scaleF = Mathf.Min(cropExtX / Mathf.Max(viewExtX, 1e-5f), cropExtY / Mathf.Max(viewExtY, 1e-5f));
            float paniniS = Mathf.Lerp(1f, Mathf.Clamp01(scaleF), Mathf.Clamp01(cropToFit));
            return new Vector4(viewExtX, viewExtY, distance, paniniS);
        }

        public static void ComputeLensDistortionParams(
            float intensity,
            Vector2 center,
            float xMultiplier,
            float yMultiplier,
            float scale,
            out Vector4 params1,
            out Vector4 params2)
        {
            if (Mathf.Abs(intensity) <= 1e-5f)
            {
                params1 = Vector4.zero;
                params2 = Vector4.zero;
                return;
            }

            float amount = 1.6f * Mathf.Max(Mathf.Abs(intensity * 100f), 1f);
            float theta = Mathf.Deg2Rad * Mathf.Min(160f, amount);
            float sigma = 2f * Mathf.Tan(theta * 0.5f);
            Vector2 c = center * 2f - Vector2.one;
            params1 = new Vector4(
                c.x,
                c.y,
                Mathf.Max(xMultiplier, 1e-4f),
                Mathf.Max(yMultiplier, 1e-4f));
            params2 = new Vector4(
                intensity >= 0f ? theta : 1f / theta,
                sigma,
                1f / Mathf.Max(scale, 1e-4f),
                intensity * 100f);
        }

        public Shader ResolveShader()
        {
            if (guardShader) return guardShader;
            if (!cachedDefaultShader)
                cachedDefaultShader = Resources.Load<Shader>(DefaultShaderResourcePath) ?? Shader.Find(DefaultShaderName);
            return cachedDefaultShader;
        }

        public override void Create()
        {
            guardPass ??= new GuardPass();
            restorePass ??= new RestorePass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!Application.isPlaying ||
                renderingData.cameraData.cameraType != CameraType.Game ||
                renderingData.cameraData.renderType != CameraRenderType.Base ||
                !renderingData.cameraData.postProcessEnabled ||
                (renderingData.cameraData.xr != null && renderingData.cameraData.xr.enabled))
            {
                return;
            }

            if (!CharacterHighlightGuardRegistry.IsEffectivelyEnabled)
            {
                LastDrawnRendererCount = 0;
                LastRestoreApplied = false;
                return;
            }

            int msaaSamples = renderingData.cameraData.cameraTargetDescriptor.msaaSamples;
            if (msaaSamples > 1)
            {
                LastDrawnRendererCount = 0;
                LastRestoreApplied = false;
                return;
            }

            var bloom = VolumeManager.instance.stack.GetComponent<Bloom>();
            if (!bloom || !bloom.IsActive())
            {
                LastDrawnRendererCount = 0;
                LastRestoreApplied = false;
                return;
            }

            float strength = ComputeIntensityStrength(bloom.intensity.value, minBloomIntensity, fullBloomIntensity);
            if (strength <= 0.001f)
            {
                LastDrawnRendererCount = 0;
                LastRestoreApplied = false;
                return;
            }

            var shader = ResolveShader();
            if (!shader || !shader.isSupported)
            {
                LastDrawnRendererCount = 0;
                LastRestoreApplied = false;
                return;
            }

            bool restoreRequested = CharacterHighlightGuardRegistry.IsRestoreEffectivelyEnabled(restoreAfterPostProcess) &&
                                    restoreStrength > 0.001f;
            bool shouldRestore = CanUseRestoreMrt(
                restoreRequested,
                restoreStrength,
                msaaSamples,
                SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render),
                SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Sample),
                SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Linear),
                SystemInfo.supportedRenderTargetCount);

            if (restoreRequested && !shouldRestore)
            {
                LastDrawnRendererCount = 0;
                LastRestoreApplied = false;
                return;
            }

            guardPass ??= new GuardPass();
            restorePass ??= new RestorePass();

            var guardParams = ComputeGuardParams(
                bloom.threshold.value,
                kneeThresholdRatio,
                ceilingThresholdRatio,
                protectChromaticHighlights,
                strength);

            if (guardPass.Prepare(renderingData.cameraData.camera, shader, guardParams, shouldRestore, supportedShaderNames))
            {
                renderer.EnqueuePass(guardPass);
                if (shouldRestore && restorePass.Prepare(shader, restoreStrength, restoreMaxGain))
                {
                    renderer.EnqueuePass(restorePass);
                }
                else
                {
                    LastRestoreApplied = false;
                }
            }
            else
            {
                LastRestoreApplied = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            guardPass?.Dispose();
            guardPass = null;
            restorePass?.Dispose();
            restorePass = null;
            cachedDefaultShader = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetPlay()
        {
            LastDrawnRendererCount = 0;
            LastRestoreApplied = false;
        }

        private sealed class RestoreFrameData : ContextItem
        {
            internal TextureHandle RestoreDelta;
            internal Vector2Int DeltaSize;

            public override void Reset()
            {
                RestoreDelta = TextureHandle.nullHandle;
                DeltaSize = Vector2Int.zero;
            }
        }

        private readonly struct DrawItem
        {
            internal readonly Renderer Renderer;
            internal readonly Material Material;
            internal readonly int SubmeshIndex;

            internal DrawItem(Renderer renderer, Material material, int submeshIndex)
            {
                Renderer = renderer;
                Material = material;
                SubmeshIndex = submeshIndex;
            }
        }

        private sealed class GuardPass : ScriptableRenderPass
        {
            private const int GuardSinglePassIndex = 0;
            private const int GuardMrtPassIndex = 1;
            private const int MaxCachedFeatureShaders = 256;

            private static readonly int ActorTexId = Shader.PropertyToID("_GuardActorTex");
            private static readonly int ActorStId = Shader.PropertyToID("_GuardActorST");
            private static readonly int SceneColorId = Shader.PropertyToID("_GuardSceneColor");
            private static readonly int SceneScaleId = Shader.PropertyToID("_GuardSceneScaleBias");
            private static readonly int GuardParamsId = Shader.PropertyToID("_ZeroCharWhiteGuard");
            private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
            private static readonly int MainTexId = Shader.PropertyToID("_MainTex");

            private readonly Plane[] frustumPlanes = new Plane[6];
            private readonly List<Renderer> visibleRenderers = new();
            private readonly List<Material> sharedMaterials = new(4);
            private readonly List<Material> materialPool = new();
            private readonly List<DrawItem> draws = new();
            private readonly Dictionary<Shader, bool> featureShaderCache = new();
            private string[] cachedShaderFilter;
            private int cachedShaderFilterHash;
            private Vector4 activeGuardParams;
            private bool captureRestoreDelta;

            internal GuardPass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques + 2;
                ConfigureInput(ScriptableRenderPassInput.Depth);
                requiresIntermediateTexture = true;
            }

            internal bool Prepare(
                Camera camera,
                Shader shader,
                Vector4 guardParams,
                bool recordRestoreDelta,
                string[] featureShaderFilter)
            {
                draws.Clear();
                activeGuardParams = guardParams;
                captureRestoreDelta = recordRestoreDelta;
                SyncFeatureShaderFilter(featureShaderFilter);

                GeometryUtility.CalculateFrustumPlanes(camera, frustumPlanes);
                CharacterHighlightGuardRegistry.CollectVisible(camera, frustumPlanes, visibleRenderers);

                int poolIndex = 0;
                for (int r = 0; r < visibleRenderers.Count; r++)
                {
                    var renderer = visibleRenderers[r];
                    if (!renderer) continue;

                    sharedMaterials.Clear();
                    renderer.GetSharedMaterials(sharedMaterials);
                    for (int submesh = 0; submesh < sharedMaterials.Count; submesh++)
                    {
                        var srcMat = sharedMaterials[submesh];
                        if (!CharacterHighlightGuardRegistry.IsSupportedMaterial(srcMat)) continue;
                        if (!MatchesFeatureShaderFilter(srcMat.shader)) continue;
                        if (!TryResolveActorTexture(renderer, srcMat, out Texture actorTex, out Vector4 actorST)) continue;

                        Material guardMat = RentMaterial(poolIndex++, shader);
                        guardMat.SetTexture(ActorTexId, actorTex);
                        guardMat.SetVector(ActorStId, actorST);
                        draws.Add(new DrawItem(renderer, guardMat, submesh));
                    }
                }

                for (int i = poolIndex; i < materialPool.Count; i++)
                {
                    if (materialPool[i]) materialPool[i].SetTexture(ActorTexId, null);
                }

                sharedMaterials.Clear();
                visibleRenderers.Clear();
                LastDrawnRendererCount = draws.Count;
                return draws.Count > 0;
            }

            private void SyncFeatureShaderFilter(string[] filter)
            {
                int hash = ComputeFilterHash(filter);
                if (!ReferenceEquals(cachedShaderFilter, filter) || cachedShaderFilterHash != hash)
                {
                    cachedShaderFilter = filter;
                    cachedShaderFilterHash = hash;
                    featureShaderCache.Clear();
                }
            }

            private static int ComputeFilterHash(string[] filter)
            {
                if (filter == null || filter.Length == 0) return 0;
                int hash = filter.Length;
                for (int i = 0; i < filter.Length; i++)
                {
                    unchecked { hash = hash * 31 + (filter[i] != null ? StringComparer.Ordinal.GetHashCode(filter[i]) : 0); }
                }
                return hash;
            }

            private bool MatchesFeatureShaderFilter(Shader shader)
            {
                if (cachedShaderFilter == null || cachedShaderFilter.Length == 0) return true;
                if (!shader) return false;
                if (featureShaderCache.TryGetValue(shader, out bool matched)) return matched;

                bool hasAnyNonEmpty = false;
                string shaderName = shader.name;
                matched = false;
                for (int i = 0; i < cachedShaderFilter.Length; i++)
                {
                    string entry = cachedShaderFilter[i];
                    if (string.IsNullOrWhiteSpace(entry)) continue;
                    hasAnyNonEmpty = true;
                    if (string.Equals(shaderName, entry, StringComparison.Ordinal))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!hasAnyNonEmpty) matched = true;
                if (featureShaderCache.Count >= MaxCachedFeatureShaders) featureShaderCache.Clear();
                featureShaderCache[shader] = matched;
                return matched;
            }

            private Material RentMaterial(int index, Shader shader)
            {
                while (materialPool.Count <= index)
                {
                    materialPool.Add(new Material(shader) { hideFlags = HideFlags.HideAndDontSave });
                }

                var mat = materialPool[index];
                if (!mat)
                {
                    mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    materialPool[index] = mat;
                }
                else if (mat.shader != shader)
                {
                    mat.shader = shader;
                }

                return mat;
            }

            private static bool TryResolveActorTexture(
                Renderer renderer,
                Material sourceMaterial,
                out Texture texture,
                out Vector4 st)
            {
                if (renderer is SpriteRenderer spriteRenderer && spriteRenderer.sprite && spriteRenderer.sprite.texture)
                {
                    texture = spriteRenderer.sprite.texture;
                    st = new Vector4(1f, 1f, 0f, 0f);
                    return true;
                }

                if (sourceMaterial.HasProperty(BaseMapId))
                {
                    texture = sourceMaterial.GetTexture(BaseMapId);
                    if (texture)
                    {
                        Vector2 scale = sourceMaterial.GetTextureScale(BaseMapId);
                        Vector2 offset = sourceMaterial.GetTextureOffset(BaseMapId);
                        st = new Vector4(scale.x, scale.y, offset.x, offset.y);
                        return true;
                    }
                }

                if (sourceMaterial.HasProperty(MainTexId))
                {
                    texture = sourceMaterial.GetTexture(MainTexId);
                    if (texture)
                    {
                        Vector2 scale = sourceMaterial.GetTextureScale(MainTexId);
                        Vector2 offset = sourceMaterial.GetTextureOffset(MainTexId);
                        st = new Vector4(scale.x, scale.y, offset.x, offset.y);
                        return true;
                    }
                }

                texture = sourceMaterial.mainTexture;
                st = new Vector4(1f, 1f, 0f, 0f);
                return texture != null;
            }

            private sealed class CopyPassData
            {
                internal TextureHandle Source;
                internal TextureHandle Destination;
                internal Rect FullViewport;
            }

            private sealed class DrawPassData
            {
                internal TextureHandle Source;
                internal TextureHandle Destination;
                internal readonly List<DrawItem> Draws = new();
                internal Rect ActorViewport;
                internal Vector4 GuardParams;
                internal int ShaderPassIndex;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (resources.isActiveTargetBackBuffer || !resources.cameraDepthTexture.IsValid() || draws.Count == 0)
                    return;

                var source = resources.activeColorTexture;
                if (!source.IsValid()) return;

                var desc = renderGraph.GetTextureDesc(source);
                if (desc.msaaSamples != MSAASamples.None)
                    return;

                desc.name = "ZeroEngine Character Highlight Guard Color";
                desc.clearBuffer = false;
                var destination = renderGraph.CreateTexture(desc);
                var size = desc.CalculateFinalDimensions();

                using (var copyBuilder = renderGraph.AddRasterRenderPass<CopyPassData>("ZeroEngine Character Highlight Guard Copy", out var copyData))
                {
                    copyData.Source = source;
                    copyData.Destination = destination;
                    copyData.FullViewport = new Rect(0, 0, size.x, size.y);

                    copyBuilder.UseTexture(source, AccessFlags.Read);
                    copyBuilder.SetRenderAttachment(destination, 0, AccessFlags.WriteAll);

                    copyBuilder.SetRenderFunc(static (CopyPassData data, RasterGraphContext context) =>
                    {
                        RTHandle handle = data.Source;
                        Vector2 scale = handle.useScaling
                            ? new Vector2(handle.rtHandleProperties.rtHandleScale.x, handle.rtHandleProperties.rtHandleScale.y)
                            : Vector2.one;
                        bool flip = context.GetTextureUVOrigin(in data.Source) != context.GetTextureUVOrigin(in data.Destination);
                        var bias = flip ? new Vector4(scale.x, -scale.y, 0f, scale.y) : new Vector4(scale.x, scale.y, 0f, 0f);

                        context.cmd.SetViewport(data.FullViewport);
                        Blitter.BlitTexture(context.cmd, handle, bias, 0f, false);
                    });
                }

                bool useRestoreMrt = captureRestoreDelta;
                TextureHandle restoreDelta = TextureHandle.nullHandle;
                if (useRestoreMrt)
                {
                    var deltaDesc = desc;
                    deltaDesc.name = "ZeroEngine Character Highlight Restore Delta";
                    deltaDesc.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
                    deltaDesc.clearBuffer = true;
                    deltaDesc.clearColor = Color.clear;
                    deltaDesc.filterMode = FilterMode.Bilinear;
                    deltaDesc.wrapMode = TextureWrapMode.Clamp;
                    deltaDesc.msaaSamples = MSAASamples.None;
                    restoreDelta = renderGraph.CreateTexture(deltaDesc);

                    var restoreFrameData = frameData.GetOrCreate<RestoreFrameData>();
                    restoreFrameData.RestoreDelta = restoreDelta;
                    restoreFrameData.DeltaSize = size;
                }

                using (var builder = renderGraph.AddRasterRenderPass<DrawPassData>("ZeroEngine Character Highlight Guard", out var data))
                {
                    data.Source = source;
                    data.Destination = destination;
                    data.Draws.Clear();
                    data.Draws.AddRange(draws);
                    data.ActorViewport = new Rect(0, 0, size.x, size.y);
                    data.GuardParams = activeGuardParams;
                    data.ShaderPassIndex = useRestoreMrt ? GuardMrtPassIndex : GuardSinglePassIndex;

                    builder.UseTexture(source, AccessFlags.Read);
                    builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                    builder.SetRenderAttachment(destination, 0, AccessFlags.Write);
                    if (useRestoreMrt)
                    {
                        builder.SetRenderAttachment(restoreDelta, 1, AccessFlags.Write);
                    }
                    builder.AllowGlobalStateModification(true);

                    builder.SetRenderFunc(static (DrawPassData data, RasterGraphContext context) =>
                    {
                        RTHandle handle = data.Source;
                        Vector2 scale = handle.useScaling
                            ? new Vector2(handle.rtHandleProperties.rtHandleScale.x, handle.rtHandleProperties.rtHandleScale.y)
                            : Vector2.one;
                        bool flip = context.GetTextureUVOrigin(in data.Source) != context.GetTextureUVOrigin(in data.Destination);
                        var bias = flip ? new Vector4(scale.x, -scale.y, 0f, scale.y) : new Vector4(scale.x, scale.y, 0f, 0f);

                        context.cmd.SetGlobalTexture(SceneColorId, data.Source);
                        context.cmd.SetGlobalVector(SceneScaleId, bias);
                        context.cmd.SetGlobalVector(GuardParamsId, data.GuardParams);
                        context.cmd.SetViewport(data.ActorViewport);

                        for (int i = 0; i < data.Draws.Count; i++)
                        {
                            var item = data.Draws[i];
                            if (item.Renderer && item.Renderer.enabled && item.Material)
                                context.cmd.DrawRenderer(item.Renderer, item.Material, item.SubmeshIndex, data.ShaderPassIndex);
                        }

                        data.Draws.Clear();
                    });
                }

                resources.cameraColor = destination;
            }

            internal void Dispose()
            {
                draws.Clear();
                visibleRenderers.Clear();
                sharedMaterials.Clear();
                featureShaderCache.Clear();
                cachedShaderFilter = null;
                cachedShaderFilterHash = 0;
                for (int i = 0; i < materialPool.Count; i++)
                {
                    if (materialPool[i]) CoreUtils.Destroy(materialPool[i]);
                }
                materialPool.Clear();
            }
        }

        private sealed class RestorePass : ScriptableRenderPass
        {
            private const int RestorePassIndex = 2;

            private static readonly int RestoreDeltaId = Shader.PropertyToID("_GuardRestoreDelta");
            private static readonly int PostScaleId = Shader.PropertyToID("_GuardPostScaleBias");
            private static readonly int PostTexelHalfId = Shader.PropertyToID("_GuardPostTexelHalf");
            private static readonly int RestoreScaleId = Shader.PropertyToID("_GuardRestoreScaleBias");
            private static readonly int RestoreTexelHalfId = Shader.PropertyToID("_GuardRestoreTexelHalf");
            private static readonly int RestoreParamsId = Shader.PropertyToID("_GuardRestoreParams");
            private static readonly int RestorePaniniId = Shader.PropertyToID("_GuardRestorePanini");
            private static readonly int RestoreDistort1Id = Shader.PropertyToID("_GuardRestoreDistort1");
            private static readonly int RestoreDistort2Id = Shader.PropertyToID("_GuardRestoreDistort2");

            private Material restoreMaterial;
            private Vector4 activeRestoreParams;

            internal RestorePass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            }

            internal bool Prepare(Shader shader, float strength, float maxGain)
            {
                if (!shader) return false;
                if (!restoreMaterial)
                {
                    restoreMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
                else if (restoreMaterial.shader != shader)
                {
                    restoreMaterial.shader = shader;
                }

                activeRestoreParams = new Vector4(Mathf.Clamp01(strength), Mathf.Max(maxGain, 0f), 0f, 0f);
                return restoreMaterial != null;
            }

            private sealed class CopyPassData
            {
                internal TextureHandle Source;
                internal TextureHandle Destination;
                internal Rect FullViewport;
            }

            private sealed class RestorePassData
            {
                internal TextureHandle PostColor;
                internal TextureHandle RestoreDelta;
                internal TextureHandle Destination;
                internal Material Material;
                internal Rect FullViewport;
                internal Vector4 RestoreParams;
                internal Vector4 PostTexelHalf;
                internal Vector4 TexelHalf;
                internal Vector4 PaniniParams;
                internal Vector4 Distort1;
                internal Vector4 Distort2;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (!restoreMaterial || !frameData.Contains<RestoreFrameData>())
                {
                    LastRestoreApplied = false;
                    return;
                }

                var restoreFrameData = frameData.Get<RestoreFrameData>();
                var resources = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                if (!restoreFrameData.RestoreDelta.IsValid() ||
                    resources.isActiveTargetBackBuffer ||
                    !resources.activeColorTexture.IsValid())
                {
                    LastRestoreApplied = false;
                    return;
                }

                var activeColor = resources.activeColorTexture;
                var postDesc = renderGraph.GetTextureDesc(activeColor);
                var postSize = postDesc.CalculateFinalDimensions();

                Vector4 paniniParams = Vector4.zero;
                var panini = VolumeManager.instance.stack.GetComponent<PaniniProjection>();
                if (panini && panini.IsActive() && !cameraData.isSceneViewCamera)
                {
                    paniniParams = ComputePaniniParams(
                        cameraData.camera.fieldOfView,
                        restoreFrameData.DeltaSize.x,
                        restoreFrameData.DeltaSize.y,
                        panini.distance.value,
                        panini.cropToFit.value);
                }

                Vector4 distort1 = Vector4.zero;
                Vector4 distort2 = Vector4.zero;
                var lensDistortion = VolumeManager.instance.stack.GetComponent<LensDistortion>();
                if (lensDistortion && lensDistortion.IsActive() && !cameraData.isSceneViewCamera)
                {
                    ComputeLensDistortionParams(
                        lensDistortion.intensity.value,
                        lensDistortion.center.value,
                        lensDistortion.xMultiplier.value,
                        lensDistortion.yMultiplier.value,
                        lensDistortion.scale.value,
                        out distort1,
                        out distort2);
                }

                TextureHandle readColor;
                TextureHandle writeColor;
                bool swapCameraColor;

                if (cameraData.resolveFinalTarget)
                {
                    var destDesc = postDesc;
                    destDesc.name = "ZeroEngine Character Highlight Restored Color";
                    destDesc.clearBuffer = false;
                    readColor = activeColor;
                    writeColor = renderGraph.CreateTexture(destDesc);
                    swapCameraColor = true;
                }
                else
                {
                    var tempDesc = postDesc;
                    tempDesc.name = "ZeroEngine Character Highlight Post Copy";
                    tempDesc.clearBuffer = false;
                    var tempCopy = renderGraph.CreateTexture(tempDesc);
                    using (var copyBuilder = renderGraph.AddRasterRenderPass<CopyPassData>("ZeroEngine Character Highlight Post Copy", out var copyData))
                    {
                        copyData.Source = activeColor;
                        copyData.Destination = tempCopy;
                        copyData.FullViewport = new Rect(0, 0, postSize.x, postSize.y);

                        copyBuilder.UseTexture(activeColor, AccessFlags.Read);
                        copyBuilder.SetRenderAttachment(tempCopy, 0, AccessFlags.WriteAll);

                        copyBuilder.SetRenderFunc(static (CopyPassData data, RasterGraphContext context) =>
                        {
                            RTHandle handle = data.Source;
                            Vector2 scale = handle.useScaling
                                ? new Vector2(handle.rtHandleProperties.rtHandleScale.x, handle.rtHandleProperties.rtHandleScale.y)
                                : Vector2.one;
                            bool flip = context.GetTextureUVOrigin(in data.Source) != context.GetTextureUVOrigin(in data.Destination);
                            var bias = flip ? new Vector4(scale.x, -scale.y, 0f, scale.y) : new Vector4(scale.x, scale.y, 0f, 0f);
                            context.cmd.SetViewport(data.FullViewport);
                            Blitter.BlitTexture(context.cmd, handle, bias, 0f, false);
                        });
                    }

                    readColor = tempCopy;
                    writeColor = activeColor;
                    swapCameraColor = false;
                }

                using (var builder = renderGraph.AddRasterRenderPass<RestorePassData>("ZeroEngine Character Highlight Restore", out var data))
                {
                    data.PostColor = readColor;
                    data.RestoreDelta = restoreFrameData.RestoreDelta;
                    data.Destination = writeColor;
                    data.Material = restoreMaterial;
                    data.FullViewport = new Rect(0, 0, postSize.x, postSize.y);
                    data.RestoreParams = activeRestoreParams;
                    data.PostTexelHalf = new Vector4(
                        0.5f / Mathf.Max(postSize.x, 1),
                        0.5f / Mathf.Max(postSize.y, 1),
                        0f,
                        0f);
                    data.TexelHalf = new Vector4(
                        0.5f / Mathf.Max(restoreFrameData.DeltaSize.x, 1),
                        0.5f / Mathf.Max(restoreFrameData.DeltaSize.y, 1),
                        0f,
                        0f);
                    data.PaniniParams = paniniParams;
                    data.Distort1 = distort1;
                    data.Distort2 = distort2;

                    builder.UseTexture(readColor, AccessFlags.Read);
                    builder.UseTexture(restoreFrameData.RestoreDelta, AccessFlags.Read);
                    builder.SetRenderAttachment(writeColor, 0, AccessFlags.WriteAll);

                    builder.SetRenderFunc(static (RestorePassData data, RasterGraphContext context) =>
                    {
                        RTHandle postHandle = data.PostColor;
                        Vector2 postScale = postHandle.useScaling
                            ? new Vector2(postHandle.rtHandleProperties.rtHandleScale.x, postHandle.rtHandleProperties.rtHandleScale.y)
                            : Vector2.one;
                        bool postFlip = context.GetTextureUVOrigin(in data.PostColor) != context.GetTextureUVOrigin(in data.Destination);
                        var postBias = postFlip ? new Vector4(postScale.x, -postScale.y, 0f, postScale.y) : new Vector4(postScale.x, postScale.y, 0f, 0f);

                        RTHandle deltaHandle = data.RestoreDelta;
                        Vector2 deltaScale = deltaHandle.useScaling
                            ? new Vector2(deltaHandle.rtHandleProperties.rtHandleScale.x, deltaHandle.rtHandleProperties.rtHandleScale.y)
                            : Vector2.one;
                        bool deltaFlip = context.GetTextureUVOrigin(in data.RestoreDelta) != context.GetTextureUVOrigin(in data.Destination);
                        var deltaBias = deltaFlip ? new Vector4(deltaScale.x, -deltaScale.y, 0f, deltaScale.y) : new Vector4(deltaScale.x, deltaScale.y, 0f, 0f);

                        data.Material.SetTexture(RestoreDeltaId, deltaHandle);
                        data.Material.SetVector(PostScaleId, postBias);
                        data.Material.SetVector(PostTexelHalfId, data.PostTexelHalf);
                        data.Material.SetVector(RestoreScaleId, deltaBias);
                        data.Material.SetVector(RestoreTexelHalfId, data.TexelHalf);
                        data.Material.SetVector(RestoreParamsId, data.RestoreParams);
                        data.Material.SetVector(RestorePaniniId, data.PaniniParams);
                        data.Material.SetVector(RestoreDistort1Id, data.Distort1);
                        data.Material.SetVector(RestoreDistort2Id, data.Distort2);

                        context.cmd.SetViewport(data.FullViewport);
                        Blitter.BlitTexture(context.cmd, postHandle, postBias, data.Material, RestorePassIndex);
                    });
                }

                if (swapCameraColor)
                {
                    resources.cameraColor = writeColor;
                }

                LastRestoreApplied = true;
            }

            internal void Dispose()
            {
                if (restoreMaterial)
                {
                    CoreUtils.Destroy(restoreMaterial);
                    restoreMaterial = null;
                }
            }
        }
    }
}
