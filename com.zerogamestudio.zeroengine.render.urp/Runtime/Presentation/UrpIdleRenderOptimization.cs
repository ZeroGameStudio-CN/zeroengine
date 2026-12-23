using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    public readonly struct UrpSceneRenderDemand : IEquatable<UrpSceneRenderDemand>
    {
        public UrpSceneRenderDemand(bool requiresDepthTexture, bool requiresOpaqueTexture, int scannedRendererCount, int scannedVolumeCount)
        {
            RequiresDepthTexture = requiresDepthTexture;
            RequiresOpaqueTexture = requiresOpaqueTexture;
            ScannedRendererCount = scannedRendererCount;
            ScannedVolumeCount = scannedVolumeCount;
        }

        public bool RequiresDepthTexture { get; }
        public bool RequiresOpaqueTexture { get; }
        public int ScannedRendererCount { get; }
        public int ScannedVolumeCount { get; }

        public bool Equals(UrpSceneRenderDemand other) =>
            RequiresDepthTexture == other.RequiresDepthTexture
            && RequiresOpaqueTexture == other.RequiresOpaqueTexture;

        public override bool Equals(object obj) => obj is UrpSceneRenderDemand other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(RequiresDepthTexture, RequiresOpaqueTexture);
    }

    public readonly struct UrpCameraOptimizationOptions
    {
        public UrpCameraOptimizationOptions(
            CameraOverrideOption? requiresDepthOption = null,
            CameraOverrideOption? requiresOpaqueOption = null,
            bool? renderPostProcessing = null,
            bool? renderShadows = null,
            AntialiasingMode? antialiasing = null,
            bool? allowMsaa = null,
            bool? allowHdr = null)
        {
            RequiresDepthOption = requiresDepthOption;
            RequiresOpaqueOption = requiresOpaqueOption;
            RenderPostProcessing = renderPostProcessing;
            RenderShadows = renderShadows;
            Antialiasing = antialiasing;
            AllowMsaa = allowMsaa;
            AllowHdr = allowHdr;
        }

        public CameraOverrideOption? RequiresDepthOption { get; }
        public CameraOverrideOption? RequiresOpaqueOption { get; }
        public bool? RenderPostProcessing { get; }
        public bool? RenderShadows { get; }
        public AntialiasingMode? Antialiasing { get; }
        public bool? AllowMsaa { get; }
        public bool? AllowHdr { get; }
    }

    /// <summary>
    /// Idempotent URP renderScale session scope. Captures the original pipeline renderScale once on first apply
    /// and restores it cleanly on Restore() / exit / exception.
    /// </summary>
    public sealed class UrpRenderScaleScope
    {
        private UniversalRenderPipelineAsset _capturedAsset;
        private float _capturedScale = 1f;
        private bool _hasCaptured;

        public bool IsActive => _hasCaptured;
        public float CapturedOriginalScale => _capturedScale;

        public float Apply(float targetRenderScale)
        {
            UniversalRenderPipelineAsset asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset
                ?? QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            if (!asset)
                return 1f;

            if (_hasCaptured && _capturedAsset != asset)
            {
                // Quality level switched underneath us: restore old asset first, then capture the new one.
                if (_capturedAsset)
                    _capturedAsset.renderScale = _capturedScale;
                _hasCaptured = false;
            }

            if (!_hasCaptured)
            {
                _capturedAsset = asset;
                _capturedScale = asset.renderScale;
                _hasCaptured = true;
            }

            float clamped = Mathf.Clamp(targetRenderScale, 0.25f, 2.0f);
            asset.renderScale = clamped;
            return asset.renderScale;
        }

        public void Restore()
        {
            if (!_hasCaptured)
                return;

            UniversalRenderPipelineAsset asset = _capturedAsset;
            float original = _capturedScale;
            _capturedAsset = null;
            _hasCaptured = false;

            if (asset)
                asset.renderScale = original;
        }
    }

    /// <summary>
    /// Idempotent per-camera URP optimization scope (CopyDepth / CopyOpaque / PostProcessing / Shadows / MSAA).
    /// Captures exact original values once per camera and restores them on RestoreAll().
    /// </summary>
    public sealed class UrpCameraOptimizationScope
    {
        private readonly struct CameraState
        {
            public CameraState(
                CameraOverrideOption requiresDepth,
                CameraOverrideOption requiresColor,
                bool renderPostProcessing,
                bool renderShadows,
                AntialiasingMode antialiasing,
                bool allowMsaa,
                bool allowHdr)
            {
                RequiresDepth = requiresDepth;
                RequiresColor = requiresColor;
                RenderPostProcessing = renderPostProcessing;
                RenderShadows = renderShadows;
                Antialiasing = antialiasing;
                AllowMsaa = allowMsaa;
                AllowHdr = allowHdr;
            }

            public CameraOverrideOption RequiresDepth { get; }
            public CameraOverrideOption RequiresColor { get; }
            public bool RenderPostProcessing { get; }
            public bool RenderShadows { get; }
            public AntialiasingMode Antialiasing { get; }
            public bool AllowMsaa { get; }
            public bool AllowHdr { get; }
        }

        private readonly Dictionary<Camera, CameraState> _snapshots = new();

        public int TrackedCameraCount => _snapshots.Count;

        public void Apply(Camera camera, UrpCameraOptimizationOptions options)
        {
            if (!camera)
                return;

            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            if (!data)
                return;

            if (!_snapshots.ContainsKey(camera))
            {
                _snapshots[camera] = new CameraState(
                    data.requiresDepthOption,
                    data.requiresColorOption,
                    data.renderPostProcessing,
                    data.renderShadows,
                    data.antialiasing,
                    camera.allowMSAA,
                    camera.allowHDR);
            }

            if (options.RequiresDepthOption.HasValue)
                data.requiresDepthOption = options.RequiresDepthOption.Value;
            if (options.RequiresOpaqueOption.HasValue)
                data.requiresColorOption = options.RequiresOpaqueOption.Value;
            if (options.RenderPostProcessing.HasValue)
                data.renderPostProcessing = options.RenderPostProcessing.Value;
            if (options.RenderShadows.HasValue)
                data.renderShadows = options.RenderShadows.Value;
            if (options.Antialiasing.HasValue)
                data.antialiasing = options.Antialiasing.Value;
            if (options.AllowMsaa.HasValue)
                camera.allowMSAA = options.AllowMsaa.Value;
            if (options.AllowHdr.HasValue)
                camera.allowHDR = options.AllowHdr.Value;
        }

        public void Restore(Camera camera)
        {
            if (!camera || !_snapshots.TryGetValue(camera, out CameraState state))
                return;

            _snapshots.Remove(camera);
            RestoreCamera(camera, state);
        }

        public void RestoreAll()
        {
            if (_snapshots.Count == 0)
                return;

            foreach (KeyValuePair<Camera, CameraState> pair in _snapshots)
            {
                if (pair.Key)
                    RestoreCamera(pair.Key, pair.Value);
            }
            _snapshots.Clear();
        }

        private static void RestoreCamera(Camera camera, CameraState state)
        {
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            if (data)
            {
                data.requiresDepthOption = state.RequiresDepth;
                data.requiresColorOption = state.RequiresColor;
                data.renderPostProcessing = state.RenderPostProcessing;
                data.renderShadows = state.RenderShadows;
                data.antialiasing = state.Antialiasing;
            }
            camera.allowMSAA = state.AllowMsaa;
            camera.allowHDR = state.AllowHdr;
        }
    }

    /// <summary>
    /// Idempotent URP ScriptableRendererFeature gate scope. Captures original isActive once per feature
    /// and restores cleanly on RestoreAll().
    /// </summary>
    public sealed class UrpRendererFeatureGateScope
    {
        private readonly Dictionary<ScriptableRendererFeature, bool> _originalStates = new();

        public int GatedFeatureCount => _originalStates.Count;

        public void SetFeatureActive(ScriptableRendererFeature feature, bool active)
        {
            if (!feature)
                return;

            if (!_originalStates.ContainsKey(feature))
                _originalStates[feature] = feature.isActive;

            if (feature.isActive != active)
                feature.SetActive(active);
        }

        public void RestoreAll()
        {
            if (_originalStates.Count == 0)
                return;

            foreach (KeyValuePair<ScriptableRendererFeature, bool> pair in _originalStates)
            {
                if (pair.Key && pair.Key.isActive != pair.Value)
                    pair.Key.SetActive(pair.Value);
            }
            _originalStates.Clear();
        }
    }

    /// <summary>
    /// Generic URP hierarchy scanner that inspects active renderers, materials, shaders, and Volume profiles
    /// under any scene root to determine exact _CameraDepthTexture and _CameraOpaqueTexture demand.
    /// </summary>
    public static class UrpSceneDemandScanner
    {
        private static readonly int SoftParticlesEnabledId = Shader.PropertyToID("_SoftParticlesEnabled");
        private static readonly List<Renderer> RendererBuffer = new(256);
        private static readonly List<Material> MaterialBuffer = new(8);
        private static readonly List<Volume> VolumeBuffer = new(16);
        private static readonly Dictionary<Shader, (bool needsDepth, bool needsOpaque)> ShaderDemandCache = new();

        public static UrpSceneRenderDemand ScanRoot(
            Transform root,
            Func<Material, bool> extraDepthCheck = null,
            Func<Material, bool> extraOpaqueCheck = null,
            IReadOnlyList<Volume> extraVolumes = null)
        {
            if (!root)
                return new UrpSceneRenderDemand(true, true, 0, 0);

            bool needsDepth = false;
            bool needsOpaque = false;

            RendererBuffer.Clear();
            root.GetComponentsInChildren(includeInactive: false, RendererBuffer);
            int rendererCount = RendererBuffer.Count;

            for (int i = 0; i < rendererCount; i++)
            {
                Renderer r = RendererBuffer[i];
                if (!r || !r.enabled)
                    continue;

                MaterialBuffer.Clear();
                r.GetSharedMaterials(MaterialBuffer);
                for (int m = 0; m < MaterialBuffer.Count; m++)
                {
                    Material mat = MaterialBuffer[m];
                    if (!mat)
                        continue;

                    if (!needsDepth && (MaterialNeedsDepth(mat) || (extraDepthCheck != null && extraDepthCheck(mat))))
                        needsDepth = true;
                    if (!needsOpaque && (MaterialNeedsOpaque(mat) || (extraOpaqueCheck != null && extraOpaqueCheck(mat))))
                        needsOpaque = true;

                    if (needsDepth && needsOpaque)
                        break;
                }

                if (needsDepth && needsOpaque)
                    break;
            }
            RendererBuffer.Clear();

            VolumeBuffer.Clear();
            root.GetComponentsInChildren(includeInactive: false, VolumeBuffer);
            if (extraVolumes != null)
            {
                for (int i = 0; i < extraVolumes.Count; i++)
                {
                    Volume extra = extraVolumes[i];
                    if (extra && extra.isActiveAndEnabled && !VolumeBuffer.Contains(extra))
                        VolumeBuffer.Add(extra);
                }
            }
            int volumeCount = VolumeBuffer.Count;
            if (!needsDepth)
            {
                for (int i = 0; i < volumeCount; i++)
                {
                    Volume vol = VolumeBuffer[i];
                    if (!vol || !vol.enabled)
                        continue;
                    VolumeProfile profile = vol.HasInstantiatedProfile() ? vol.profile : vol.sharedProfile;
                    if (!profile)
                        continue;
                    if (profile.TryGet(out DepthOfField dof) && dof != null && dof.active && dof.mode.value != DepthOfFieldMode.Off)
                    {
                        needsDepth = true;
                        break;
                    }
                    // Check custom volume components whose type name indicates volumetric clouds or depth fog.
                    List<VolumeComponent> comps = profile.components;
                    for (int c = 0; c < comps.Count; c++)
                    {
                        VolumeComponent comp = comps[c];
                        if (!comp || !comp.active)
                            continue;
                        if (comp is IPostProcessComponent pp && !pp.IsActive())
                            continue;
                        string typeName = comp.GetType().Name;
                        if (typeName.IndexOf("VolumetricClouds", StringComparison.OrdinalIgnoreCase) >= 0
                            || typeName.IndexOf("DepthFog", StringComparison.OrdinalIgnoreCase) >= 0
                            || typeName.IndexOf("ScreenSpaceAmbientOcclusion", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            needsDepth = true;
                            break;
                        }
                    }
                    if (needsDepth)
                        break;
                }
            }
            VolumeBuffer.Clear();

            return new UrpSceneRenderDemand(needsDepth, needsOpaque, rendererCount, volumeCount);
        }

        private static bool MaterialNeedsDepth(Material mat)
        {
            if (mat.HasProperty(SoftParticlesEnabledId) && mat.GetFloat(SoftParticlesEnabledId) > 0.5f)
                return true;

            if (mat.IsKeywordEnabled("_SOFTPARTICLES_ON") || mat.IsKeywordEnabled("SOFTPARTICLES_ON"))
                return true;

            Shader shader = mat.shader;
            if (!shader)
                return false;

            (bool needsDepth, _) = InspectShader(shader);
            return needsDepth;
        }

        private static bool MaterialNeedsOpaque(Material mat)
        {
            if (mat.IsKeywordEnabled("_DISTORTION_ON"))
                return true;

            Shader shader = mat.shader;
            if (!shader)
                return false;

            (_, bool needsOpaque) = InspectShader(shader);
            return needsOpaque;
        }

        private static (bool needsDepth, bool needsOpaque) InspectShader(Shader shader)
        {
            if (ShaderDemandCache.TryGetValue(shader, out (bool, bool) cached))
                return cached;

            bool depth = false;
            bool opaque = false;
            string name = shader.name ?? string.Empty;

            if (name.IndexOf("SyntyStudios/Water", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("WaterShader", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("SkyStar", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("VolumetricCloud", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                depth = true;
            }

            if (name.IndexOf("Refract", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Distort", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Grab", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("LiquidGlass", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Translucent", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                opaque = true;
            }

            int propCount = shader.GetPropertyCount();
            for (int i = 0; i < propCount; i++)
            {
                string propName = shader.GetPropertyName(i);
                if (string.Equals(propName, "_CameraDepthTexture", StringComparison.Ordinal))
                    depth = true;
                else if (string.Equals(propName, "_CameraOpaqueTexture", StringComparison.Ordinal))
                    opaque = true;
            }

            var result = (depth, opaque);
            ShaderDemandCache[shader] = result;
            return result;
        }
    }
}
