using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Caller-supplied scene handles for applying <see cref="SceneLookOverrides"/> reversibly.
    /// Keeps <see cref="SceneLookOverrideLease"/> decoupled from project-specific singletons.
    /// </summary>
    public readonly struct SceneLookOverrideTarget
    {
        public readonly Light MainLight;
        public readonly Volume RoomVolume;
        public readonly SpriteRimLightingProfile BaseRimProfile;
        public readonly Action<SpriteRimLightingProfile> ApplyRimProfile;
        public readonly Action<SpriteRimLightingProfile> ClearRimProfile;
        public readonly bool ApplySceneLightingAndVolume;

        public SceneLookOverrideTarget(
            Light mainLight,
            Volume roomVolume,
            SpriteRimLightingProfile baseRimProfile = null,
            Action<SpriteRimLightingProfile> applyRimProfile = null,
            Action<SpriteRimLightingProfile> clearRimProfile = null,
            bool applySceneLightingAndVolume = true)
        {
            MainLight = mainLight;
            RoomVolume = roomVolume;
            BaseRimProfile = baseRimProfile;
            ApplyRimProfile = applyRimProfile;
            ClearRimProfile = clearRimProfile;
            ApplySceneLightingAndVolume = applySceneLightingAndVolume;
        }
    }

    /// <summary>
    /// Zero-residue reversible runtime lease for <see cref="SceneLookOverrides"/>.
    /// Clones only runtime <see cref="HideFlags.DontSave"/> VolumeProfile/Components and
    /// <see cref="SpriteRimLightingProfile"/> instances so serialized assets are never mutated,
    /// and restores original light, ambient, volume, and rim state cleanly on <see cref="Dispose"/>.
    /// </summary>
    public sealed class SceneLookOverrideLease : IDisposable
    {
        private readonly List<VolumeComponent> _clonedVolumeComponents = new List<VolumeComponent>();
        private Volume _targetVolume;
        private VolumeProfile _originalVolumeProfile;
        private VolumeProfile _runtimeVolumeProfile;
        private bool _hasSavedVolumeProfile;

        private Light _targetLight;
        private Color _originalLightColor;
        private float _originalLightIntensity;
        private bool _overrodeLight;

        private AmbientMode _originalAmbientMode;
        private Color _originalAmbientSky;
        private Color _originalAmbientEquator;
        private Color _originalAmbientGround;
        private bool _overrodeAmbient;

        private SpriteRimLightingProfile _clonedRimProfile;
        private Action<SpriteRimLightingProfile> _clearRimProfile;
        private bool _disposed;

        public bool IsActive => !_disposed && (_overrodeLight || _overrodeAmbient || _hasSavedVolumeProfile || _clonedRimProfile != null);
        public bool AppliedLightOrAmbientOrVolume => _overrodeLight || _overrodeAmbient || _hasSavedVolumeProfile;
        public VolumeProfile RuntimeVolumeProfile => _runtimeVolumeProfile;
        public SpriteRimLightingProfile RuntimeRimProfile => _clonedRimProfile;

        public static SceneLookOverrideLease Apply(in SceneLookOverrides overrides, in SceneLookOverrideTarget target)
        {
            var lease = new SceneLookOverrideLease();
            lease.ApplyInternal(overrides, target);
            return lease;
        }

        private SceneLookOverrideLease()
        {
        }

        private void ApplyInternal(in SceneLookOverrides ov, in SceneLookOverrideTarget target)
        {
            if (!ov.HasAnyOverride)
                return;

            if (ov.overrideRim)
            {
                _clonedRimProfile = target.BaseRimProfile != null
                    ? Object.Instantiate(target.BaseRimProfile)
                    : ScriptableObject.CreateInstance<SpriteRimLightingProfile>();
                _clonedRimProfile.name = "ZeroEngineRuntimeRimProfile (Runtime)";
                _clonedRimProfile.hideFlags = HideFlags.DontSave;
                _clonedRimProfile.Strength = Mathf.Clamp01(_clonedRimProfile.Strength * ov.rimStrengthMultiplier);
                _clonedRimProfile.EdgeTint = ov.rimEdgeTint;
                _clearRimProfile = target.ClearRimProfile;
                target.ApplyRimProfile?.Invoke(_clonedRimProfile);
            }

            if (!target.ApplySceneLightingAndVolume)
                return;

            if (ov.overrideKeyLight && target.MainLight != null)
            {
                _targetLight = target.MainLight;
                _originalLightColor = _targetLight.color;
                _originalLightIntensity = _targetLight.intensity;
                _targetLight.color = ov.keyLightColor;
                _targetLight.intensity = Mathf.Max(0f, _originalLightIntensity * ov.keyLightIntensityMultiplier);
                _overrodeLight = true;
            }

            if (ov.overrideAmbient)
            {
                _originalAmbientMode = RenderSettings.ambientMode;
                _originalAmbientSky = RenderSettings.ambientSkyColor;
                _originalAmbientEquator = RenderSettings.ambientEquatorColor;
                _originalAmbientGround = RenderSettings.ambientGroundColor;

                RenderSettings.ambientMode = AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = ov.ambientSkyColor;
                RenderSettings.ambientEquatorColor = ov.ambientEquatorColor;
                RenderSettings.ambientGroundColor = ov.ambientGroundColor;
                DynamicGI.UpdateEnvironment();
                _overrodeAmbient = true;
            }

            if (ov.HasAnyVolumeOverride && target.RoomVolume != null)
            {
                Volume vol = target.RoomVolume;
                VolumeProfile baseProfile = vol.profile != null ? vol.profile : vol.sharedProfile;
                if (baseProfile != null)
                {
                    _targetVolume = vol;
                    _originalVolumeProfile = baseProfile;
                    _hasSavedVolumeProfile = true;

                    _runtimeVolumeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
                    _runtimeVolumeProfile.name = baseProfile.name + " (LookOverrideRuntime)";
                    _runtimeVolumeProfile.hideFlags = HideFlags.DontSave;

                    if (baseProfile.components != null)
                    {
                        for (int i = 0; i < baseProfile.components.Count; i++)
                        {
                            VolumeComponent src = baseProfile.components[i];
                            if (src == null)
                                continue;

                            VolumeComponent clone = Object.Instantiate(src);
                            clone.hideFlags = HideFlags.DontSave;
                            _clonedVolumeComponents.Add(clone);
                            _runtimeVolumeProfile.components.Add(clone);
                        }
                    }

                    ApplyVolumeComponentOverrides(_runtimeVolumeProfile, ov);
                    vol.profile = _runtimeVolumeProfile;
                }
            }
        }

        private void ApplyVolumeComponentOverrides(VolumeProfile profile, in SceneLookOverrides ov)
        {
            if (ov.overrideBloom)
            {
                Bloom bloom = GetOrAddClonedComponent<Bloom>(profile);
                bloom.active = true;
                bloom.threshold.Override(ov.bloomThreshold);
                bloom.intensity.Override(ov.bloomIntensity);
                bloom.scatter.Override(ov.bloomScatter);
                bloom.tint.Override(ov.bloomTint);
            }

            if (ov.overrideVignette)
            {
                Vignette vig = GetOrAddClonedComponent<Vignette>(profile);
                vig.active = true;
                vig.intensity.Override(ov.vignetteIntensity);
                vig.smoothness.Override(ov.vignetteSmoothness);
            }

            if (ov.overrideFilmGrain)
            {
                FilmGrain grain = GetOrAddClonedComponent<FilmGrain>(profile);
                grain.active = true;
                grain.intensity.Override(ov.filmGrainIntensity);
            }

            if (ov.overrideChromaticAberration)
            {
                ChromaticAberration ca = GetOrAddClonedComponent<ChromaticAberration>(profile);
                ca.active = true;
                ca.intensity.Override(ov.chromaticAberrationIntensity);
            }

            if (ov.overrideMidtones)
            {
                ShadowsMidtonesHighlights smh = GetOrAddClonedComponent<ShadowsMidtonesHighlights>(profile);
                smh.active = true;
                smh.midtones.Override(ov.midtonesTint);
            }

            if (ov.overrideColorAdjustments)
            {
                ColorAdjustments ca = GetOrAddClonedComponent<ColorAdjustments>(profile);
                ca.active = true;
                ca.postExposure.Override(ov.postExposure);
                ca.contrast.Override(ov.contrast);
                ca.saturation.Override(ov.saturation);
                ca.colorFilter.Override(ov.colorFilter);
            }
        }

        private T GetOrAddClonedComponent<T>(VolumeProfile profile) where T : VolumeComponent
        {
            if (profile.TryGet(out T existing) && existing != null)
                return existing;

            T created = ScriptableObject.CreateInstance<T>();
            created.hideFlags = HideFlags.DontSave;
            _clonedVolumeComponents.Add(created);
            profile.components.Add(created);
            return created;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            // Restore Volume only if no newer lease replaced it on the same frame.
            if (_hasSavedVolumeProfile && _targetVolume != null &&
                ReferenceEquals(_targetVolume.profile, _runtimeVolumeProfile))
            {
                _targetVolume.profile = _originalVolumeProfile;
            }
            _hasSavedVolumeProfile = false;
            _targetVolume = null;
            _originalVolumeProfile = null;

            for (int i = _clonedVolumeComponents.Count - 1; i >= 0; i--)
            {
                if (_clonedVolumeComponents[i] != null)
                    DestroyRuntimeObject(_clonedVolumeComponents[i]);
            }
            _clonedVolumeComponents.Clear();

            if (_runtimeVolumeProfile != null)
            {
                DestroyRuntimeObject(_runtimeVolumeProfile);
                _runtimeVolumeProfile = null;
            }

            if (_overrodeLight && _targetLight != null)
            {
                _targetLight.color = _originalLightColor;
                _targetLight.intensity = _originalLightIntensity;
            }
            _overrodeLight = false;
            _targetLight = null;

            if (_overrodeAmbient)
            {
                RenderSettings.ambientMode = _originalAmbientMode;
                RenderSettings.ambientSkyColor = _originalAmbientSky;
                RenderSettings.ambientEquatorColor = _originalAmbientEquator;
                RenderSettings.ambientGroundColor = _originalAmbientGround;
                DynamicGI.UpdateEnvironment();
            }
            _overrodeAmbient = false;

            if (_clonedRimProfile != null)
            {
                _clearRimProfile?.Invoke(_clonedRimProfile);
                DestroyRuntimeObject(_clonedRimProfile);
                _clonedRimProfile = null;
            }
            _clearRimProfile = null;
        }

        private static void DestroyRuntimeObject(Object obj)
        {
            if (obj == null)
                return;
            if (Application.isPlaying)
                Object.Destroy(obj);
            else
                Object.DestroyImmediate(obj);
        }
    }
}
