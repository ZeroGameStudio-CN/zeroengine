using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Urp
{
    public enum EnvironmentBlendStyle
    {
        Cut = 0,
        Linear = 1,
        SmoothStep = 2,
        EaseInOutSine = 3
    }

    [Flags]
    public enum EnvironmentInheritedChannels
    {
        None = 0,
        Sky = 1 << 0,
        Fog = 1 << 1
    }

    /// <summary>
    /// Curve and exposure-adaptation parameters for an environment scene transition.
    /// </summary>
    [Serializable]
    public struct EnvironmentBlendParameters
    {
        public EnvironmentBlendStyle Style;
        public float Duration;
        public float ExposureAdaptationStops;
        public float ExposureAdaptationPeakProgress;
        public float ExposureAdaptationEndProgress;

        public EnvironmentBlendParameters(
            EnvironmentBlendStyle style,
            float duration,
            float exposureAdaptationStops = 0f,
            float exposureAdaptationPeakProgress = 0.65f,
            float exposureAdaptationEndProgress = 1f)
        {
            Style = style;
            Duration = Mathf.Max(0f, duration);
            ExposureAdaptationStops = Mathf.Clamp(exposureAdaptationStops, -2f, 2f);
            ExposureAdaptationEndProgress = Mathf.Clamp(exposureAdaptationEndProgress, 0.02f, 1f);
            ExposureAdaptationPeakProgress = Mathf.Clamp(
                exposureAdaptationPeakProgress, 0.01f, ExposureAdaptationEndProgress - 0.01f);
        }

        public float ClampedDuration => Mathf.Max(0f, Duration);
        public float ClampedExposureAdaptationStops => Mathf.Clamp(ExposureAdaptationStops, -2f, 2f);
        public float ClampedExposureEndProgress => Mathf.Clamp(ExposureAdaptationEndProgress <= 0f ? 1f : ExposureAdaptationEndProgress, 0.02f, 1f);
        public float ClampedExposurePeakProgress => Mathf.Clamp(
            ExposureAdaptationPeakProgress <= 0f ? 0.65f : ExposureAdaptationPeakProgress,
            0.01f,
            ClampedExposureEndProgress - 0.01f);

        public float EvaluateProgress(float normalizedTime)
        {
            float time = Mathf.Clamp01(normalizedTime);
            return Style switch
            {
                EnvironmentBlendStyle.Cut => 1f,
                EnvironmentBlendStyle.Linear => time,
                EnvironmentBlendStyle.SmoothStep => Mathf.SmoothStep(0f, 1f, time),
                EnvironmentBlendStyle.EaseInOutSine => -(Mathf.Cos(Mathf.PI * time) - 1f) * 0.5f,
                _ => time
            };
        }

        public float EvaluateExposureAdaptation(float progress)
        {
            if (Style == EnvironmentBlendStyle.Cut || ClampedDuration <= 0f)
                return 0f;

            float time = Mathf.Clamp01(progress);
            float peakProgress = ClampedExposurePeakProgress;
            float endProgress = ClampedExposureEndProgress;
            if (time >= endProgress) return 0f;

            float envelope = time <= peakProgress
                ? Mathf.SmoothStep(0f, 1f, time / peakProgress)
                : Mathf.SmoothStep(1f, 0f, (time - peakProgress) / (endProgress - peakProgress));
            return ClampedExposureAdaptationStops * envelope;
        }

        public float EvaluateExposureProgress(float progress)
        {
            float time = Mathf.Clamp01(progress);
            float endProgress = ClampedExposureEndProgress;
            if (Mathf.Approximately(ClampedExposureAdaptationStops, 0f) || endProgress >= 1f)
                return time;

            return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(time / endProgress));
        }
    }

    /// <summary>
    /// Project-agnostic target state for global URP environment scene blending (skybox, backdrop,
    /// ambient lighting, directional sun light, fog, and global post-processing Volume).
    /// </summary>
    public struct EnvironmentSceneTargets
    {
        public EnvironmentInheritedChannels InheritedChannels;
        public Material SkyboxMaterial;
        public bool BackdropEnabled;

        public AmbientMode AmbientMode;
        public Color AmbientSkyColor;
        public Color AmbientEquatorColor;
        public Color AmbientGroundColor;
        public float AmbientIntensity;
        public float ReflectionIntensity;

        public bool SunEnabled;
        public Color SunColor;
        public float SunIntensity;
        public Quaternion SunRotation;

        public bool FogEnabled;
        public FogMode FogMode;
        public Color FogColor;
        public float FogDensity;
        public float FogStartDistance;
        public float FogEndDistance;

        public VolumeProfile VolumeProfile;
        public float VolumeWeight;
        public bool ValidateDepthOfField;
        public bool DepthOfFieldEnabled;
    }

    /// <summary>
    /// Scene object bindings supplied by a consumer to <see cref="UrpEnvironmentSceneBlender"/>.
    /// </summary>
    public readonly struct UrpEnvironmentSceneBindings
    {
        public Transform Owner { get; }
        public Light SunLight { get; }
        public Volume TargetVolume { get; }
        public Volume TransitionSourceVolume { get; }
        public GameObject BackdropRoot { get; }
        public Shader SkyboxCrossfadeShader { get; }
        public int SkyboxCaptureResolution { get; }
        public int SkyboxCaptureRendererIndex { get; }

        public UrpEnvironmentSceneBindings(
            Transform owner,
            Light sunLight,
            Volume targetVolume,
            Volume transitionSourceVolume,
            GameObject backdropRoot = null,
            Shader skyboxCrossfadeShader = null,
            int skyboxCaptureResolution = 128,
            int skyboxCaptureRendererIndex = 1)
        {
            Owner = owner;
            SunLight = sunLight;
            TargetVolume = targetVolume;
            TransitionSourceVolume = transitionSourceVolume;
            BackdropRoot = backdropRoot;
            SkyboxCrossfadeShader = skyboxCrossfadeShader;
            SkyboxCaptureResolution = skyboxCaptureResolution;
            SkyboxCaptureRendererIndex = skyboxCaptureRendererIndex;
        }
    }

    /// <summary>
    /// Reusable, project-agnostic URP global environment transition engine combining skybox crossfade,
    /// directional sun, ambient/fog <see cref="RenderSettings"/>, optional backdrop activation, and
    /// dual-Volume post-processing + exposure adaptation with full rollback support.
    /// </summary>
    public sealed class UrpEnvironmentSceneBlender : IDisposable
    {
        private readonly Transform _owner;
        private readonly Light _sunLight;
        private readonly GameObject _backdropRoot;
        private readonly UrpVolumeTransitionBlender _volumeBlender;
        private readonly UrpSkyboxTransitionBlender _skyboxBlender;

        private SceneValues _transitionSource;
        private EnvironmentSceneTargets _transitionTarget;
        private EnvironmentBlendParameters _transitionBlend;
        private bool _hasTransition;
        private float _transitionProgress = 1f;

        public UrpEnvironmentSceneBlender(UrpEnvironmentSceneBindings bindings)
        {
            _owner = bindings.Owner;
            _sunLight = bindings.SunLight;
            _backdropRoot = bindings.BackdropRoot;
            _volumeBlender = new UrpVolumeTransitionBlender(bindings.TargetVolume, bindings.TransitionSourceVolume);
            _skyboxBlender = new UrpSkyboxTransitionBlender(
                bindings.Owner,
                bindings.SkyboxCrossfadeShader,
                bindings.SkyboxCaptureResolution,
                bindings.SkyboxCaptureRendererIndex);
        }

        public UrpVolumeTransitionBlender VolumeBlender => _volumeBlender;
        public UrpSkyboxTransitionBlender SkyboxBlender => _skyboxBlender;
        public float TransitionProgress => _transitionProgress;

        public bool TryValidate(in EnvironmentSceneTargets targets, in EnvironmentBlendParameters blend, out string error)
        {
            bool inheritsSky = Inherits(targets.InheritedChannels, EnvironmentInheritedChannels.Sky);
            if (targets.BackdropEnabled && !inheritsSky && _backdropRoot == null)
                return Fail("The requested world backdrop binding is missing.", out error);
            if (_backdropRoot != null && _owner != null && _owner.IsChildOf(_backdropRoot.transform))
                return Fail("The world backdrop must not own the environment blender or its ancestors.", out error);
            if (_sunLight == null)
                return Fail("The environment sun light binding is missing.", out error);

            bool isCut = blend.Style == EnvironmentBlendStyle.Cut;
            bool requiresExposureOverride = !Mathf.Approximately(blend.ClampedExposureAdaptationStops, 0f);
            if (!_volumeBlender.TryValidateBindings(
                targets.VolumeProfile,
                requireContinuousSchemaCompatibility: !isCut,
                requireExposureAdaptationOverride: requiresExposureOverride,
                out error))
            {
                return false;
            }

            if (targets.ValidateDepthOfField
                && !UrpVolumeTransitionBlender.TryValidateDepthOfField(
                    targets.VolumeProfile, targets.DepthOfFieldEnabled, out error))
            {
                return false;
            }

            if (!inheritsSky && !_skyboxBlender.TryValidateTarget(targets.SkyboxMaterial, isCut, out error))
                return false;

            error = string.Empty;
            return true;
        }

        public Snapshot CaptureState() => new(
            SceneValues.Capture(_sunLight, _volumeBlender.TargetVolume, _backdropRoot),
            _volumeBlender.CaptureState(),
            _skyboxBlender.CaptureState(),
            _transitionSource,
            _transitionTarget,
            _transitionBlend,
            _hasTransition,
            _transitionProgress);

        public void BeginTransition(in EnvironmentSceneTargets targets, in EnvironmentBlendParameters blend)
        {
            if (!TryValidate(targets, blend, out string error))
                throw new InvalidOperationException(error);

            bool isCut = blend.Style == EnvironmentBlendStyle.Cut;
            bool inheritsSky = Inherits(targets.InheritedChannels, EnvironmentInheritedChannels.Sky);
            bool inheritsFog = Inherits(targets.InheritedChannels, EnvironmentInheritedChannels.Fog);

            if (!isCut
                && (RenderSettings.ambientMode != targets.AmbientMode
                    || (!inheritsFog && RenderSettings.fogMode != targets.FogMode)))
            {
                throw new InvalidOperationException("Continuous environment blends require matching ambient and fog modes.");
            }

            if (!inheritsSky)
            {
                Quaternion targetSunRotation = targets.SunRotation;
                Color targetSunColor = targets.SunColor;
                float targetSunIntensity = Mathf.Max(0f, targets.SunIntensity);
                bool targetSunEnabled = targets.SunEnabled;

                Quaternion prevRotation = _sunLight.transform.rotation;
                Color prevColor = _sunLight.color;
                float prevIntensity = _sunLight.intensity;
                bool prevEnabled = _sunLight.enabled;
                Light prevRenderSun = RenderSettings.sun;

                _skyboxBlender.BeginTransition(
                    RenderSettings.skybox,
                    targets.SkyboxMaterial,
                    isCut,
                    () =>
                    {
                        RenderSettings.sun = _sunLight;
                        _sunLight.transform.rotation = targetSunRotation;
                        _sunLight.color = targetSunColor;
                        _sunLight.intensity = targetSunIntensity;
                        _sunLight.enabled = targetSunEnabled;
                    },
                    () =>
                    {
                        RenderSettings.sun = prevRenderSun;
                        if (_sunLight == null) return;
                        _sunLight.transform.rotation = prevRotation;
                        _sunLight.color = prevColor;
                        _sunLight.intensity = prevIntensity;
                        _sunLight.enabled = prevEnabled;
                    });
            }

            SceneValues current = SceneValues.Capture(_sunLight, _volumeBlender.TargetVolume, _backdropRoot);
            _volumeBlender.ConsolidateCurrentVolumes(out VolumeProfile sourceProfile, out float sourceWeight);
            current.VolumeEnabled = sourceProfile != null;
            current.VolumeProfile = sourceProfile ?? targets.VolumeProfile;
            current.VolumeWeight = sourceWeight;

            _volumeBlender.ResetTransitionSourceVolume();
            _transitionSource = current;
            _transitionTarget = targets;
            _transitionBlend = blend;
            _hasTransition = true;
            _transitionProgress = 0f;
        }

        public void ApplyTransition(float progress)
        {
            if (!_hasTransition || _transitionSource == null)
                throw new InvalidOperationException("The environment transition has not been initialized.");

            _transitionProgress = Mathf.Clamp01(progress);
            ApplyInterpolated(_transitionSource, _transitionTarget, _transitionProgress);

            float adaptationOffset = _transitionBlend.EvaluateExposureAdaptation(_transitionProgress);
            float exposureProgress = _transitionBlend.EvaluateExposureProgress(_transitionProgress);
            _volumeBlender.ApplyExposureAdaptation(
                _transitionSource.VolumeProfile,
                _transitionSource.VolumeWeight,
                _transitionTarget.VolumeProfile,
                _transitionTarget.VolumeWeight,
                _transitionProgress,
                adaptationOffset,
                exposureProgress);
        }

        public void Restore(Snapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));

            _volumeBlender.Restore(snapshot.VolumeSnapshot);
            _skyboxBlender.Restore(snapshot.SkyboxSnapshot);
            snapshot.Current.Apply(_sunLight, _backdropRoot);
            _transitionSource = snapshot.TransitionSource;
            _transitionTarget = snapshot.TransitionTarget;
            _transitionBlend = snapshot.TransitionBlend;
            _hasTransition = snapshot.HasTransition;
            _transitionProgress = snapshot.TransitionProgress;
        }

        public void Dispose()
        {
            _skyboxBlender.Dispose();
            _volumeBlender.Dispose();
            _transitionSource = null;
            _hasTransition = false;
        }

        private void ApplyInterpolated(SceneValues source, in EnvironmentSceneTargets target, float progress)
        {
            bool atEnd = progress >= 1f;
            bool inheritsSky = Inherits(target.InheritedChannels, EnvironmentInheritedChannels.Sky);
            bool inheritsFog = Inherits(target.InheritedChannels, EnvironmentInheritedChannels.Fog);

            if (inheritsSky)
                RenderSettings.skybox = source.Skybox;
            else
                _skyboxBlender.ApplyTransition(source.Skybox, source.SkyboxValues, target.SkyboxMaterial, progress);

            if (_backdropRoot != null)
            {
                bool backdropEnabled = !atEnd || inheritsSky ? source.BackdropEnabled : target.BackdropEnabled;
                if (_backdropRoot.activeSelf != backdropEnabled)
                    _backdropRoot.SetActive(backdropEnabled);
            }

            RenderSettings.ambientMode = atEnd ? target.AmbientMode : source.AmbientMode;
            RenderSettings.ambientSkyColor = Color.Lerp(source.AmbientSkyColor, target.AmbientSkyColor, progress);
            RenderSettings.ambientEquatorColor = Color.Lerp(source.AmbientEquatorColor, target.AmbientEquatorColor, progress);
            RenderSettings.ambientGroundColor = Color.Lerp(source.AmbientGroundColor, target.AmbientGroundColor, progress);
            RenderSettings.ambientIntensity = Mathf.Lerp(source.AmbientIntensity, Mathf.Max(0f, target.AmbientIntensity), progress);
            RenderSettings.reflectionIntensity = Mathf.Lerp(source.ReflectionIntensity, Mathf.Clamp01(target.ReflectionIntensity), progress);

            RenderSettings.sun = _sunLight;
            _sunLight.enabled = progress < 1f ? source.SunEnabled || target.SunEnabled : target.SunEnabled;
            _sunLight.color = Color.Lerp(source.SunColor, target.SunColor, progress);
            _sunLight.intensity = Mathf.Lerp(
                source.SunEnabled ? source.SunIntensity : 0f,
                target.SunEnabled ? Mathf.Max(0f, target.SunIntensity) : 0f,
                progress);
            _sunLight.transform.rotation = Quaternion.Slerp(source.SunRotation, target.SunRotation, progress);

            if (inheritsFog)
            {
                RenderSettings.fog = source.FogEnabled;
                RenderSettings.fogMode = source.FogMode;
                RenderSettings.fogColor = source.FogColor;
                RenderSettings.fogDensity = source.FogDensity;
                RenderSettings.fogStartDistance = source.FogStartDistance;
                RenderSettings.fogEndDistance = source.FogEndDistance;
            }
            else
            {
                RenderSettings.fog = progress < 1f ? source.FogEnabled || target.FogEnabled : target.FogEnabled;
                RenderSettings.fogMode = atEnd ? target.FogMode : source.FogMode;
                RenderSettings.fogColor = Color.Lerp(source.FogColor, target.FogColor, progress);
                RenderSettings.fogDensity = Mathf.Lerp(
                    source.FogEnabled ? source.FogDensity : 0f,
                    target.FogEnabled ? Mathf.Max(0f, target.FogDensity) : 0f,
                    progress);
                RenderSettings.fogStartDistance = Mathf.Lerp(source.FogStartDistance, Mathf.Max(0f, target.FogStartDistance), progress);
                RenderSettings.fogEndDistance = Mathf.Lerp(source.FogEndDistance, Mathf.Max(target.FogStartDistance, target.FogEndDistance), progress);
            }

            _volumeBlender.ApplyVolumeTransition(
                source.VolumeProfile,
                source.VolumeEnabled,
                source.VolumeWeight,
                target.VolumeProfile,
                target.VolumeWeight,
                progress);
        }

        private static bool Inherits(EnvironmentInheritedChannels channels, EnvironmentInheritedChannels flag) =>
            (channels & flag) == flag;

        private static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }

        public sealed class Snapshot
        {
            internal SceneValues Current { get; }
            internal UrpVolumeTransitionBlender.Snapshot VolumeSnapshot { get; }
            internal UrpSkyboxTransitionBlender.Snapshot SkyboxSnapshot { get; }
            internal SceneValues TransitionSource { get; }
            internal EnvironmentSceneTargets TransitionTarget { get; }
            internal EnvironmentBlendParameters TransitionBlend { get; }
            internal bool HasTransition { get; }
            internal float TransitionProgress { get; }

            internal Snapshot(
                SceneValues current,
                UrpVolumeTransitionBlender.Snapshot volumeSnapshot,
                UrpSkyboxTransitionBlender.Snapshot skyboxSnapshot,
                SceneValues transitionSource,
                EnvironmentSceneTargets transitionTarget,
                EnvironmentBlendParameters transitionBlend,
                bool hasTransition,
                float transitionProgress)
            {
                Current = current;
                VolumeSnapshot = volumeSnapshot;
                SkyboxSnapshot = skyboxSnapshot;
                TransitionSource = transitionSource;
                TransitionTarget = transitionTarget;
                TransitionBlend = transitionBlend;
                HasTransition = hasTransition;
                TransitionProgress = transitionProgress;
            }
        }

        internal sealed class SceneValues
        {
            public Material Skybox;
            public bool BackdropEnabled;
            public bool SunEnabled;
            public bool FogEnabled;
            public bool VolumeEnabled;
            public ProceduralSkyboxValues SkyboxValues;
            public AmbientMode AmbientMode;
            public Color AmbientSkyColor;
            public Color AmbientEquatorColor;
            public Color AmbientGroundColor;
            public Color SunColor;
            public Color FogColor;
            public float AmbientIntensity;
            public float ReflectionIntensity;
            public float SunIntensity;
            public float FogDensity;
            public float FogStartDistance;
            public float FogEndDistance;
            public float VolumeWeight;
            public Light RenderSettingsSun;
            public Quaternion SunRotation;
            public FogMode FogMode;
            public VolumeProfile VolumeProfile;

            public static SceneValues Capture(Light sunLight, Volume targetVolume, GameObject backdropRoot) => new()
            {
                Skybox = RenderSettings.skybox,
                BackdropEnabled = backdropRoot != null && backdropRoot.activeSelf,
                SkyboxValues = ProceduralSkyboxValues.Capture(RenderSettings.skybox),
                AmbientMode = RenderSettings.ambientMode,
                AmbientSkyColor = RenderSettings.ambientSkyColor,
                AmbientEquatorColor = RenderSettings.ambientEquatorColor,
                AmbientGroundColor = RenderSettings.ambientGroundColor,
                AmbientIntensity = RenderSettings.ambientIntensity,
                ReflectionIntensity = RenderSettings.reflectionIntensity,
                RenderSettingsSun = RenderSettings.sun,
                SunEnabled = sunLight != null && sunLight.enabled,
                SunColor = sunLight != null ? sunLight.color : Color.white,
                SunIntensity = sunLight != null ? sunLight.intensity : 0f,
                SunRotation = sunLight != null ? sunLight.transform.rotation : Quaternion.identity,
                FogEnabled = RenderSettings.fog,
                FogMode = RenderSettings.fogMode,
                FogColor = RenderSettings.fogColor,
                FogDensity = RenderSettings.fogDensity,
                FogStartDistance = RenderSettings.fogStartDistance,
                FogEndDistance = RenderSettings.fogEndDistance,
                VolumeEnabled = targetVolume != null && targetVolume.enabled,
                VolumeProfile = targetVolume != null ? targetVolume.sharedProfile : null,
                VolumeWeight = targetVolume != null ? targetVolume.weight : 0f
            };

            public void Apply(Light sunLight, GameObject backdropRoot)
            {
                RenderSettings.skybox = Skybox;
                if (backdropRoot != null)
                    backdropRoot.SetActive(BackdropEnabled);
                RenderSettings.ambientMode = AmbientMode;
                RenderSettings.ambientSkyColor = AmbientSkyColor;
                RenderSettings.ambientEquatorColor = AmbientEquatorColor;
                RenderSettings.ambientGroundColor = AmbientGroundColor;
                RenderSettings.ambientIntensity = AmbientIntensity;
                RenderSettings.reflectionIntensity = ReflectionIntensity;
                RenderSettings.sun = RenderSettingsSun;

                if (sunLight != null)
                {
                    sunLight.enabled = SunEnabled;
                    sunLight.color = SunColor;
                    sunLight.intensity = SunIntensity;
                    sunLight.transform.rotation = SunRotation;
                }

                RenderSettings.fog = FogEnabled;
                RenderSettings.fogMode = FogMode;
                RenderSettings.fogColor = FogColor;
                RenderSettings.fogDensity = FogDensity;
                RenderSettings.fogStartDistance = FogStartDistance;
                RenderSettings.fogEndDistance = FogEndDistance;
            }
        }
    }
}
