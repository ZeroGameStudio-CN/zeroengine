using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Immutable snapshot of Unity's built-in <c>Skybox/Procedural</c> shader parameters for
    /// non-destructive skybox interpolation and rollback.
    /// </summary>
    public readonly struct ProceduralSkyboxValues
    {
        public const string ProceduralSkyboxShaderName = "Skybox/Procedural";

        private static readonly int SunDiskId = Shader.PropertyToID("_SunDisk");
        private static readonly int SunSizeId = Shader.PropertyToID("_SunSize");
        private static readonly int SunSizeConvergenceId = Shader.PropertyToID("_SunSizeConvergence");
        private static readonly int AtmosphereThicknessId = Shader.PropertyToID("_AtmosphereThickness");
        private static readonly int SkyTintId = Shader.PropertyToID("_SkyTint");
        private static readonly int GroundColorId = Shader.PropertyToID("_GroundColor");
        private static readonly int ExposureId = Shader.PropertyToID("_Exposure");

        private const string SunDiskNoneKeyword = "_SUNDISK_NONE";
        private const string SunDiskSimpleKeyword = "_SUNDISK_SIMPLE";
        private const string SunDiskHighQualityKeyword = "_SUNDISK_HIGH_QUALITY";

        public bool Valid { get; }
        public float SunDisk { get; }
        public float SunSize { get; }
        public float SunSizeConvergence { get; }
        public float AtmosphereThickness { get; }
        public Color SkyTint { get; }
        public Color GroundColor { get; }
        public float Exposure { get; }

        private ProceduralSkyboxValues(
            bool valid,
            float sunDisk,
            float sunSize,
            float sunSizeConvergence,
            float atmosphereThickness,
            Color skyTint,
            Color groundColor,
            float exposure)
        {
            Valid = valid;
            SunDisk = sunDisk;
            SunSize = sunSize;
            SunSizeConvergence = sunSizeConvergence;
            AtmosphereThickness = atmosphereThickness;
            SkyTint = skyTint;
            GroundColor = groundColor;
            Exposure = exposure;
        }

        public static bool IsProceduralSkybox(Material material) =>
            material != null && material.shader != null
            && string.Equals(material.shader.name, ProceduralSkyboxShaderName, StringComparison.Ordinal);

        public static int GetSunDiskMode(Material material) =>
            IsProceduralSkybox(material) ? Mathf.Clamp(Mathf.RoundToInt(material.GetFloat(SunDiskId)), 0, 2) : -1;

        public static ProceduralSkyboxValues Capture(Material material) =>
            !IsProceduralSkybox(material)
                ? default
                : new ProceduralSkyboxValues(
                    true,
                    material.GetFloat(SunDiskId),
                    material.GetFloat(SunSizeId),
                    material.GetFloat(SunSizeConvergenceId),
                    material.GetFloat(AtmosphereThicknessId),
                    material.GetColor(SkyTintId),
                    material.GetColor(GroundColorId),
                    material.GetFloat(ExposureId));

        public static ProceduralSkyboxValues Lerp(ProceduralSkyboxValues source, ProceduralSkyboxValues target, float progress)
        {
            if (!source.Valid || !target.Valid)
                throw new InvalidOperationException("Procedural skybox transition values are unavailable.");

            float t = Mathf.Clamp01(progress);
            return new ProceduralSkyboxValues(
                true,
                source.SunDisk,
                Mathf.Lerp(source.SunSize, target.SunSize, t),
                Mathf.Lerp(source.SunSizeConvergence, target.SunSizeConvergence, t),
                Mathf.Lerp(source.AtmosphereThickness, target.AtmosphereThickness, t),
                Color.Lerp(source.SkyTint, target.SkyTint, t),
                Color.Lerp(source.GroundColor, target.GroundColor, t),
                Mathf.Lerp(source.Exposure, target.Exposure, t));
        }

        public void Apply(Material material)
        {
            if (!Valid || material == null) return;
            material.SetFloat(SunDiskId, SunDisk);
            int mode = GetSunDiskMode(material);
            CoreUtils.SetKeyword(material, SunDiskNoneKeyword, mode == 0);
            CoreUtils.SetKeyword(material, SunDiskSimpleKeyword, mode == 1);
            CoreUtils.SetKeyword(material, SunDiskHighQualityKeyword, mode == 2);
            material.SetFloat(SunSizeId, SunSize);
            material.SetFloat(SunSizeConvergenceId, SunSizeConvergence);
            material.SetFloat(AtmosphereThicknessId, AtmosphereThickness);
            material.SetColor(SkyTintId, SkyTint);
            material.SetColor(GroundColorId, GroundColor);
            material.SetFloat(ExposureId, Exposure);
        }
    }

    /// <summary>
    /// Reusable URP skybox transition controller supporting both direct <c>Skybox/Procedural</c>
    /// parameter interpolation and offscreen cubemap-captured cross-fading between arbitrary skybox shaders.
    /// Never mutates caller-owned source or target skybox <see cref="Material"/>s.
    /// </summary>
    public sealed class UrpSkyboxTransitionBlender : IDisposable
    {
        private static readonly CubemapFace[] CubemapFaces =
        {
            CubemapFace.PositiveX,
            CubemapFace.NegativeX,
            CubemapFace.PositiveY,
            CubemapFace.NegativeY,
            CubemapFace.PositiveZ,
            CubemapFace.NegativeZ
        };

        private static readonly int SourceSkyId = Shader.PropertyToID("_SourceSky");
        private static readonly int TargetSkyId = Shader.PropertyToID("_TargetSky");
        private static readonly int SkyBlendId = Shader.PropertyToID("_SkyBlend");

        private readonly Transform _owner;
        private readonly Shader _crossfadeShader;
        private readonly int _captureResolution;
        private readonly int _captureRendererIndex;
        private readonly List<RenderTexture> _captures = new(4);

        private Material _runtimeProceduralMaterial;
        private Material _lastStableSkybox;

        private Camera _captureCamera;
        private Skybox _captureCameraSkybox;
        private Material _crossfadeMaterial;
        private Material _capturedTargetMaterial;
        private Material _capturedLastStableMaterial;
        private RenderTexture _capturedSource;
        private RenderTexture _capturedTarget;
        private float _capturedProgress = 1f;

        public UrpSkyboxTransitionBlender(
            Transform owner,
            Shader crossfadeShader = null,
            int captureResolution = 128,
            int captureRendererIndex = 1)
        {
            _owner = owner;
            _crossfadeShader = crossfadeShader;
            _captureResolution = Mathf.Clamp(captureResolution, 16, 256);
            _captureRendererIndex = captureRendererIndex;
        }

        public int CaptureResolution => _captureResolution;
        public int CaptureRendererIndex => _captureRendererIndex;

        public static bool RequiresCapturedCrossfade(Material source, Material target) =>
            !ProceduralSkyboxValues.IsProceduralSkybox(source)
            || !ProceduralSkyboxValues.IsProceduralSkybox(target)
            || ProceduralSkyboxValues.GetSunDiskMode(source) != ProceduralSkyboxValues.GetSunDiskMode(target);

        public static Quaternion GetCubemapFaceRotation(CubemapFace face) => face switch
        {
            CubemapFace.PositiveX => Quaternion.LookRotation(Vector3.right, Vector3.up),
            CubemapFace.NegativeX => Quaternion.LookRotation(Vector3.left, Vector3.up),
            CubemapFace.PositiveY => Quaternion.LookRotation(Vector3.up, Vector3.back),
            CubemapFace.NegativeY => Quaternion.LookRotation(Vector3.down, Vector3.forward),
            CubemapFace.PositiveZ => Quaternion.identity,
            CubemapFace.NegativeZ => Quaternion.LookRotation(Vector3.back, Vector3.up),
            _ => throw new ArgumentOutOfRangeException(nameof(face))
        };

        public bool TryValidateTarget(Material targetSkybox, bool isCutTransition, out string error)
        {
            if (targetSkybox != null && !isCutTransition
                && !ProceduralSkyboxValues.IsProceduralSkybox(targetSkybox)
                && (_crossfadeShader == null || !_crossfadeShader.isSupported))
            {
                error = "This skybox material requires an explicitly bound, supported cross-fade Shader.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        public void BeginTransition(
            Material sourceSkybox,
            Material targetSkybox,
            bool isCutTransition,
            Action prepareTargetLighting = null,
            Action restoreLighting = null)
        {
            if (sourceSkybox != null
                && !ReferenceEquals(sourceSkybox, _runtimeProceduralMaterial)
                && !ReferenceEquals(sourceSkybox, _crossfadeMaterial))
            {
                _lastStableSkybox = sourceSkybox;
            }

            if (isCutTransition || targetSkybox == null || !RequiresCapturedCrossfade(sourceSkybox, targetSkybox))
                return;

            if (sourceSkybox == null || _crossfadeShader == null || !_crossfadeShader.isSupported)
                throw new InvalidOperationException("Different skybox materials require an explicitly bound, supported cross-fade Shader.");

            EnsureCaptureCamera();
            RenderTexture nextSource = GetAvailableCapture(null);
            RenderTexture nextTarget = GetAvailableCapture(nextSource);
            CaptureSky(sourceSkybox, nextSource);
            try
            {
                prepareTargetLighting?.Invoke();
                CaptureSky(targetSkybox, nextTarget);
            }
            finally
            {
                restoreLighting?.Invoke();
            }

            if (!ReferenceEquals(sourceSkybox, _crossfadeMaterial))
                _capturedLastStableMaterial = sourceSkybox;

            _capturedSource = nextSource;
            _capturedTarget = nextTarget;
            _capturedTargetMaterial = targetSkybox;
            _capturedProgress = 0f;
        }

        public void ApplyTransition(
            Material sourceSkybox,
            ProceduralSkyboxValues sourceProceduralValues,
            Material targetSkybox,
            float progress)
        {
            Material resolvedTarget = targetSkybox != null ? targetSkybox : sourceSkybox;
            if (ReferenceEquals(sourceSkybox, resolvedTarget) || resolvedTarget == null)
            {
                RenderSettings.skybox = resolvedTarget;
                return;
            }

            if (HasCapturedTarget(resolvedTarget) && RequiresCapturedCrossfade(sourceSkybox, resolvedTarget))
            {
                ApplyCapturedCrossfade(progress);
                return;
            }

            float clamped = Mathf.Clamp01(progress);
            if (clamped >= 1f)
            {
                RenderSettings.skybox = resolvedTarget;
                if (!ReferenceEquals(resolvedTarget, _runtimeProceduralMaterial))
                    _lastStableSkybox = resolvedTarget;
                return;
            }

            EnsureRuntimeProceduralMaterial(resolvedTarget.shader);
            ProceduralSkyboxValues.Lerp(sourceProceduralValues, ProceduralSkyboxValues.Capture(resolvedTarget), clamped)
                .Apply(_runtimeProceduralMaterial);
            RenderSettings.skybox = _runtimeProceduralMaterial;
        }

        public Snapshot CaptureState() => new(
            ProceduralSkyboxValues.Capture(_runtimeProceduralMaterial),
            _lastStableSkybox,
            _capturedTargetMaterial,
            _capturedLastStableMaterial,
            _capturedSource,
            _capturedTarget,
            _capturedProgress);

        public void Restore(Snapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));

            snapshot.RuntimeProceduralValues.Apply(_runtimeProceduralMaterial);
            _lastStableSkybox = snapshot.LastStableSkybox;
            _capturedTargetMaterial = snapshot.CapturedTargetMaterial;
            _capturedLastStableMaterial = snapshot.CapturedLastStableMaterial;
            _capturedSource = snapshot.CapturedSource;
            _capturedTarget = snapshot.CapturedTarget;
            _capturedProgress = snapshot.CapturedProgress;
            if (_crossfadeMaterial != null)
                ApplyCrossfadeMaterialState();
        }

        public void Dispose()
        {
            if (_crossfadeMaterial != null && ReferenceEquals(RenderSettings.skybox, _crossfadeMaterial))
                RenderSettings.skybox = _capturedLastStableMaterial;
            if (_runtimeProceduralMaterial != null && ReferenceEquals(RenderSettings.skybox, _runtimeProceduralMaterial))
                RenderSettings.skybox = ReferenceEquals(_lastStableSkybox, _runtimeProceduralMaterial) ? null : _lastStableSkybox;

            CoreUtils.Destroy(_crossfadeMaterial);
            CoreUtils.Destroy(_runtimeProceduralMaterial);
            if (_captureCamera != null)
                CoreUtils.Destroy(_captureCamera.gameObject);

            for (int i = 0; i < _captures.Count; i++)
            {
                if (_captures[i] == null) continue;
                _captures[i].Release();
                CoreUtils.Destroy(_captures[i]);
            }

            _captures.Clear();
            _crossfadeMaterial = null;
            _runtimeProceduralMaterial = null;
            _captureCamera = null;
            _captureCameraSkybox = null;
            _capturedTargetMaterial = null;
            _capturedSource = null;
            _capturedTarget = null;
        }

        private bool HasCapturedTarget(Material target) =>
            target != null && ReferenceEquals(_capturedTargetMaterial, target);

        private void ApplyCapturedCrossfade(float progress)
        {
            if (_capturedSource == null || _capturedTarget == null || _capturedTargetMaterial == null)
                throw new InvalidOperationException("The captured skybox transition is not initialized.");

            _capturedProgress = Mathf.Clamp01(progress);
            if (_capturedProgress >= 1f)
            {
                RenderSettings.skybox = _capturedTargetMaterial;
                _capturedLastStableMaterial = _capturedTargetMaterial;
                _lastStableSkybox = _capturedTargetMaterial;
                return;
            }

            if (_crossfadeMaterial == null)
            {
                _crossfadeMaterial = new Material(_crossfadeShader)
                {
                    name = "ZeroEngine Skybox Cross-fade",
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            ApplyCrossfadeMaterialState();
            RenderSettings.skybox = _crossfadeMaterial;
        }

        private void ApplyCrossfadeMaterialState()
        {
            _crossfadeMaterial.SetTexture(SourceSkyId, _capturedSource);
            _crossfadeMaterial.SetTexture(TargetSkyId, _capturedTarget);
            _crossfadeMaterial.SetFloat(SkyBlendId, _capturedProgress);
        }

        private void EnsureRuntimeProceduralMaterial(Shader shader)
        {
            if (_runtimeProceduralMaterial != null && ReferenceEquals(_runtimeProceduralMaterial.shader, shader))
                return;
            if (_runtimeProceduralMaterial != null)
                CoreUtils.Destroy(_runtimeProceduralMaterial);

            _runtimeProceduralMaterial = new Material(shader)
            {
                name = "ZeroEngine Procedural Skybox Blend",
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        private void EnsureCaptureCamera()
        {
            if (_captureCamera != null) return;

            var root = new GameObject("ZeroEngine Sky Capture") { hideFlags = HideFlags.HideAndDontSave };
            if (_owner != null)
                root.transform.SetParent(_owner, false);

            _captureCamera = root.AddComponent<Camera>();
            _captureCamera.enabled = false;
            _captureCamera.cullingMask = 0;
            _captureCamera.clearFlags = CameraClearFlags.Skybox;
            _captureCamera.allowHDR = true;
            _captureCamera.allowMSAA = false;

            var data = _captureCamera.GetUniversalAdditionalCameraData();
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline
                || _captureRendererIndex < 0
                || ReferenceEquals(pipeline.GetRenderer(_captureRendererIndex), pipeline.scriptableRenderer))
            {
                CoreUtils.Destroy(root);
                _captureCamera = null;
                throw new InvalidOperationException("Sky capture requires its registered, separate Forward renderer.");
            }

            data.SetRenderer(_captureRendererIndex);
            data.renderPostProcessing = false;
            data.renderShadows = false;
            data.volumeLayerMask = 0;
            data.requiresColorOption = CameraOverrideOption.Off;
            data.requiresDepthOption = CameraOverrideOption.Off;
            _captureCameraSkybox = root.AddComponent<Skybox>();
        }

        private RenderTexture GetAvailableCapture(RenderTexture reserved)
        {
            for (int i = 0; i < _captures.Count; i++)
            {
                RenderTexture capture = _captures[i];
                if (!ReferenceEquals(capture, _capturedSource)
                    && !ReferenceEquals(capture, _capturedTarget)
                    && !ReferenceEquals(capture, reserved))
                    return capture;
            }

            if (_captures.Count >= 4)
                throw new InvalidOperationException("All owned sky captures are still in use.");

            var result = new RenderTexture(_captureResolution, _captureResolution, 24, RenderTextureFormat.ARGBHalf)
            {
                name = "ZeroEngine Sky Capture " + _captures.Count,
                dimension = TextureDimension.Cube,
                hideFlags = HideFlags.HideAndDontSave,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!result.Create())
            {
                CoreUtils.Destroy(result);
                throw new InvalidOperationException("The current device cannot create the sky capture texture.");
            }

            _captures.Add(result);
            return result;
        }

        private void CaptureSky(Material sky, RenderTexture destination)
        {
            _captureCamera.transform.rotation = Quaternion.identity;
            _captureCameraSkybox.material = sky;
            try
            {
                _captureCamera.fieldOfView = 90f;
                _captureCamera.aspect = 1f;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = destination };
                if (!RenderPipeline.SupportsRenderRequest(_captureCamera, request))
                    throw new InvalidOperationException("The current render pipeline rejected the skybox render request.");

                for (int i = 0; i < CubemapFaces.Length; i++)
                {
                    CubemapFace face = CubemapFaces[i];
                    _captureCamera.transform.rotation = GetCubemapFaceRotation(face);
                    request.face = face;
                    RenderPipeline.SubmitRenderRequest(_captureCamera, request);
                }
            }
            finally
            {
                _captureCameraSkybox.material = null;
            }
        }

        public sealed class Snapshot
        {
            internal ProceduralSkyboxValues RuntimeProceduralValues { get; }
            internal Material LastStableSkybox { get; }
            internal Material CapturedTargetMaterial { get; }
            internal Material CapturedLastStableMaterial { get; }
            internal RenderTexture CapturedSource { get; }
            internal RenderTexture CapturedTarget { get; }
            internal float CapturedProgress { get; }

            internal Snapshot(
                ProceduralSkyboxValues runtimeProceduralValues,
                Material lastStableSkybox,
                Material capturedTargetMaterial,
                Material capturedLastStableMaterial,
                RenderTexture capturedSource,
                RenderTexture capturedTarget,
                float capturedProgress)
            {
                RuntimeProceduralValues = runtimeProceduralValues;
                LastStableSkybox = lastStableSkybox;
                CapturedTargetMaterial = capturedTargetMaterial;
                CapturedLastStableMaterial = capturedLastStableMaterial;
                CapturedSource = capturedSource;
                CapturedTarget = capturedTarget;
                CapturedProgress = capturedProgress;
            }
        }
    }
}
