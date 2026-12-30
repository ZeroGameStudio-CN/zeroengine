using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Reusable dual-Volume URP transition blender with schema validation, zero-weight-gap crossfading,
    /// mid-flight retarget consolidation (via ping-pong runtime <see cref="VolumeProfile"/>s),
    /// non-destructive exposure adaptation overlays, and full state capture/restore.
    /// </summary>
    public sealed class UrpVolumeTransitionBlender : IDisposable
    {
        private const float WeightEpsilon = 0.0001f;

        private readonly Volume _targetVolume;
        private readonly Volume _transitionSourceVolume;

        private VolumeProfile _runtimeBlendProfileA;
        private VolumeProfile _runtimeBlendProfileB;
        private VolumeProfile _runtimeAdaptationProfile;
        private int _activeRuntimeBlendProfileIndex = -1;

        public UrpVolumeTransitionBlender(Volume targetVolume, Volume transitionSourceVolume)
        {
            _targetVolume = targetVolume;
            _transitionSourceVolume = transitionSourceVolume;
        }

        public Volume TargetVolume => _targetVolume;
        public Volume TransitionSourceVolume => _transitionSourceVolume;

        /// <summary>
        /// Validates that the bound global target and transition-source <see cref="Volume"/>s and
        /// <paramref name="targetProfile"/> satisfy all continuous blending invariants.
        /// </summary>
        public bool TryValidateBindings(
            VolumeProfile targetProfile,
            bool requireContinuousSchemaCompatibility,
            bool requireExposureAdaptationOverride,
            out string error)
        {
            if (_targetVolume == null || targetProfile == null)
                return Fail("The global Volume and target VolumeProfile bindings are required.", out error);
            if (_transitionSourceVolume == null || ReferenceEquals(_transitionSourceVolume, _targetVolume)
                || !_targetVolume.isGlobal || !_transitionSourceVolume.isGlobal)
                return Fail("Volume transitions require distinct global source and target Volume bindings.", out error);
            if (_transitionSourceVolume.gameObject.layer != _targetVolume.gameObject.layer)
                return Fail("The source and target Volumes must use the same layer.", out error);
            if (!_targetVolume.gameObject.activeSelf || !_transitionSourceVolume.gameObject.activeSelf)
                return Fail("The source and target Volume GameObjects must be authored active.", out error);
            if (_transitionSourceVolume.priority >= _targetVolume.priority)
                return Fail("The source Volume priority must be lower than the target Volume priority.", out error);
            if (_targetVolume.HasInstantiatedProfile() || _transitionSourceVolume.HasInstantiatedProfile())
                return Fail("Environment Volumes must use sharedProfile; instantiated Volume.profile bindings are not supported.", out error);
            if (requireExposureAdaptationOverride
                && (!targetProfile.TryGet(out ColorAdjustments adaptationColor)
                    || !adaptationColor.active || !adaptationColor.postExposure.overrideState))
                return Fail("Exposure adaptation requires an active post-exposure override.", out error);

            if (requireContinuousSchemaCompatibility && !TryValidateTransitionSchemas(targetProfile, out error))
                return false;

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Verifies whether <paramref name="profile"/>'s <see cref="DepthOfField"/> override state matches
        /// <paramref name="expectedEnabled"/>.
        /// </summary>
        public static bool TryValidateDepthOfField(VolumeProfile profile, bool expectedEnabled, out string error)
        {
            if (profile == null)
                return Fail("A VolumeProfile is required to validate DepthOfField.", out error);

            bool enablesDof = profile.TryGet(out DepthOfField dof)
                && dof.active && dof.mode.overrideState && dof.mode.value != DepthOfFieldMode.Off;
            if (expectedEnabled != enablesDof)
            {
                return Fail(expectedEnabled
                    ? "The selected VolumeProfile has no enabled DepthOfField mode override."
                    : "The selected VolumeProfile enables DepthOfField while the target disables it.", out error);
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Validates that any currently active profile on the source or target <see cref="Volume"/>
        /// shares a compatible ordered component/parameter override schema with <paramref name="targetProfile"/>.
        /// </summary>
        public bool TryValidateTransitionSchemas(VolumeProfile targetProfile, out string error)
        {
            if (!TryValidateBoundProfileSchema(_transitionSourceVolume, targetProfile, out error)
                || !TryValidateBoundProfileSchema(_targetVolume, targetProfile, out error))
                return false;

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Validates that two <see cref="VolumeProfile"/>s share identical ordered components, active flags,
        /// parameter types, and parameter override states for continuous blending.
        /// </summary>
        public static bool TryValidateCompatibleSchemas(VolumeProfile first, VolumeProfile second, out string error)
        {
            if (first == null || second == null)
                return Fail("Continuous Volume profiles cannot be null.", out error);
            if (first.components.Count != second.components.Count)
                return Fail("Continuous Volume profiles must use the same component schema.", out error);

            for (int c = 0; c < first.components.Count; c++)
            {
                VolumeComponent a = first.components[c];
                VolumeComponent b = second.components[c];
                if (a == null || b == null || a.GetType() != b.GetType() || a.active != b.active
                    || a.parameters.Count != b.parameters.Count)
                {
                    return Fail("Continuous Volume profiles must use matching ordered components and active states.", out error);
                }

                for (int p = 0; p < a.parameters.Count; p++)
                {
                    if (a.parameters[p].GetType() != b.parameters[p].GetType()
                        || a.parameters[p].overrideState != b.parameters[p].overrideState)
                    {
                        return Fail("Continuous Volume profiles must use matching parameter override schemas.", out error);
                    }
                }
            }

            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Consolidates the currently active lower-priority source Volume and higher-priority target Volume
        /// into a single effective <see cref="VolumeProfile"/> and weight, baking into an inactive runtime
        /// ping-pong profile when two distinct profiles are active or when freezing an active exposure adaptation profile.
        /// </summary>
        public void ConsolidateCurrentVolumes(out VolumeProfile profile, out float effectiveWeight)
        {
            VolumeProfile lowProfile = GetActiveProfile(_transitionSourceVolume);
            float lowWeight = GetActiveWeight(_transitionSourceVolume);
            VolumeProfile highProfile = GetActiveProfile(_targetVolume);
            float highWeight = GetActiveWeight(_targetVolume);

            if (lowProfile == null || lowWeight <= WeightEpsilon)
            {
                profile = highProfile;
                effectiveWeight = highProfile != null ? highWeight : 0f;
            }
            else if (highProfile == null || highWeight <= WeightEpsilon)
            {
                profile = lowProfile;
                effectiveWeight = lowWeight;
            }
            else
            {
                float lowCoefficient = lowWeight * (1f - highWeight);
                effectiveWeight = lowCoefficient + highWeight;
                if (ReferenceEquals(lowProfile, highProfile))
                {
                    profile = lowProfile;
                }
                else
                {
                    if (!TryValidateCompatibleSchemas(lowProfile, highProfile, out string error))
                        throw new InvalidOperationException(error);

                    VolumeProfile runtimeProfile = GetInactiveRuntimeBlendProfile(lowProfile);
                    BlendProfiles(lowProfile, highProfile, highWeight / effectiveWeight, runtimeProfile);
                    _activeRuntimeBlendProfileIndex = ReferenceEquals(runtimeProfile, _runtimeBlendProfileA) ? 0 : 1;
                    profile = runtimeProfile;
                }
            }

            if (profile != null && ReferenceEquals(profile, _runtimeAdaptationProfile))
            {
                VolumeProfile frozen = GetInactiveRuntimeBlendProfile(profile);
                BlendProfiles(profile, profile, 0f, frozen);
                _activeRuntimeBlendProfileIndex = ReferenceEquals(frozen, _runtimeBlendProfileA) ? 0 : 1;
                profile = frozen;
            }
        }

        /// <summary>
        /// Applies an exact zero-weight-gap cross-fade between <paramref name="sourceProfile"/> and
        /// <paramref name="targetProfile"/> across the two bound Volumes.
        /// </summary>
        public void ApplyVolumeTransition(
            VolumeProfile sourceProfile,
            bool sourceEnabled,
            float sourceWeight,
            VolumeProfile targetProfile,
            float targetWeight,
            float progress)
        {
            float clampedProgress = Mathf.Clamp01(progress);
            float clampedSourceWeight = sourceEnabled ? Mathf.Clamp01(sourceWeight) : 0f;
            float clampedTargetWeight = Mathf.Clamp01(targetWeight);

            _targetVolume.enabled = true;
            _targetVolume.sharedProfile = targetProfile;

            if (ReferenceEquals(sourceProfile, targetProfile))
            {
                ResetTransitionSourceVolume();
                _targetVolume.weight = Mathf.Lerp(clampedSourceWeight, clampedTargetWeight, clampedProgress);
                return;
            }

            float highWeight = clampedProgress * clampedTargetWeight;
            float remaining = 1f - highWeight;
            float lowWeight = remaining > WeightEpsilon
                ? Mathf.Clamp01((1f - clampedProgress) * clampedSourceWeight / remaining)
                : 0f;

            _targetVolume.weight = highWeight;
            bool sourceActive = sourceProfile != null && lowWeight > WeightEpsilon && clampedProgress < 1f;
            _transitionSourceVolume.enabled = sourceActive;
            _transitionSourceVolume.sharedProfile = sourceActive ? sourceProfile : null;
            _transitionSourceVolume.weight = sourceActive ? lowWeight : 0f;
        }

        /// <summary>
        /// Applies a non-destructive post-exposure adaptation overlay on a runtime <see cref="VolumeProfile"/>
        /// without mutating <paramref name="targetProfile"/>.
        /// </summary>
        public void ApplyExposureAdaptation(
            VolumeProfile sourceProfile,
            float sourceWeight,
            VolumeProfile targetProfile,
            float targetWeight,
            float progress,
            float adaptationOffset,
            float exposureProgress)
        {
            float offset = adaptationOffset;
            if (sourceProfile != null && targetProfile != null
                && Mathf.Approximately(sourceWeight, targetWeight)
                && sourceProfile.TryGet(out ColorAdjustments srcExp)
                && targetProfile.TryGet(out ColorAdjustments dstExp))
            {
                offset += (dstExp.postExposure.value - srcExp.postExposure.value)
                    * Mathf.Clamp01(targetWeight) * (exposureProgress - progress);
            }

            if (Mathf.Abs(offset) <= WeightEpsilon || _targetVolume == null || _targetVolume.weight <= WeightEpsilon)
                return;

            if (targetProfile == null || !targetProfile.TryGet(out ColorAdjustments targetColor))
                return;

            EnsureRuntimeBlendProfile(ref _runtimeAdaptationProfile, "ZeroEngine Environment Exposure Adaptation");
            EnsureRuntimeProfileSchema(_runtimeAdaptationProfile, targetProfile);
            for (int i = 0; i < targetProfile.components.Count; i++)
                CopyComponent(targetProfile.components[i], _runtimeAdaptationProfile.components[i]);

            _runtimeAdaptationProfile.TryGet(out ColorAdjustments runtimeColor);
            runtimeColor.postExposure.value = targetColor.postExposure.value + offset / _targetVolume.weight;
            _targetVolume.sharedProfile = _runtimeAdaptationProfile;
        }

        public void ResetTransitionSourceVolume()
        {
            if (_transitionSourceVolume == null) return;
            _transitionSourceVolume.enabled = false;
            _transitionSourceVolume.weight = 0f;
            _transitionSourceVolume.sharedProfile = null;
        }

        public Snapshot CaptureState() => new(
            VolumeValues.Capture(_targetVolume),
            VolumeValues.Capture(_transitionSourceVolume),
            RuntimeVolumeProfileSnapshot.Capture(_runtimeBlendProfileA),
            RuntimeVolumeProfileSnapshot.Capture(_runtimeBlendProfileB),
            RuntimeVolumeProfileSnapshot.Capture(_runtimeAdaptationProfile),
            _activeRuntimeBlendProfileIndex);

        public void Restore(Snapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));

            RestoreRuntimeProfile(snapshot.RuntimeProfileA, ref _runtimeBlendProfileA, "ZeroEngine Environment Blend A");
            RestoreRuntimeProfile(snapshot.RuntimeProfileB, ref _runtimeBlendProfileB, "ZeroEngine Environment Blend B");
            RestoreRuntimeProfile(snapshot.RuntimeAdaptationProfile, ref _runtimeAdaptationProfile, "ZeroEngine Environment Exposure Adaptation");
            snapshot.TargetVolume.Apply(_targetVolume);
            snapshot.TransitionSourceVolume.Apply(_transitionSourceVolume);
            _activeRuntimeBlendProfileIndex = snapshot.ActiveRuntimeBlendProfileIndex;
        }

        public void Dispose()
        {
            UnbindRuntimeProfile(_runtimeBlendProfileA);
            UnbindRuntimeProfile(_runtimeBlendProfileB);
            UnbindRuntimeProfile(_runtimeAdaptationProfile);
            DestroyRuntimeProfile(ref _runtimeBlendProfileA);
            DestroyRuntimeProfile(ref _runtimeBlendProfileB);
            DestroyRuntimeProfile(ref _runtimeAdaptationProfile);
            _activeRuntimeBlendProfileIndex = -1;
        }

        private static bool TryValidateBoundProfileSchema(Volume volume, VolumeProfile targetProfile, out string error)
        {
            if (volume == null || !volume.enabled || volume.weight <= WeightEpsilon
                || volume.sharedProfile == null || ReferenceEquals(volume.sharedProfile, targetProfile))
            {
                error = string.Empty;
                return true;
            }

            return TryValidateCompatibleSchemas(volume.sharedProfile, targetProfile, out error);
        }

        private static VolumeProfile GetActiveProfile(Volume volume) =>
            volume != null && volume.enabled && volume.weight > WeightEpsilon ? volume.sharedProfile : null;

        private static float GetActiveWeight(Volume volume) =>
            GetActiveProfile(volume) != null ? Mathf.Clamp01(volume.weight) : 0f;

        private VolumeProfile GetInactiveRuntimeBlendProfile(VolumeProfile schema)
        {
            EnsureRuntimeBlendProfile(ref _runtimeBlendProfileA, "ZeroEngine Environment Blend A");
            EnsureRuntimeBlendProfile(ref _runtimeBlendProfileB, "ZeroEngine Environment Blend B");
            VolumeProfile selected = IsProfileBound(_runtimeBlendProfileA) ? _runtimeBlendProfileB
                : IsProfileBound(_runtimeBlendProfileB) ? _runtimeBlendProfileA
                : _activeRuntimeBlendProfileIndex == 0 ? _runtimeBlendProfileB : _runtimeBlendProfileA;
            EnsureRuntimeProfileSchema(selected, schema);
            return selected;
        }

        private bool IsProfileBound(VolumeProfile profile) =>
            profile != null
            && ((_targetVolume != null && ReferenceEquals(_targetVolume.sharedProfile, profile))
                || (_transitionSourceVolume != null && ReferenceEquals(_transitionSourceVolume.sharedProfile, profile)));

        private static void EnsureRuntimeBlendProfile(ref VolumeProfile profile, string profileName)
        {
            if (profile != null) return;
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = profileName;
            profile.hideFlags = HideFlags.HideAndDontSave;
        }

        private static void EnsureRuntimeProfileSchema(VolumeProfile destination, VolumeProfile schema)
        {
            bool matches = destination.components.Count == schema.components.Count;
            for (int i = 0; matches && i < schema.components.Count; i++)
            {
                if (destination.components[i] == null || schema.components[i] == null
                    || destination.components[i].GetType() != schema.components[i].GetType())
                    matches = false;
            }

            if (matches) return;

            DestroyRuntimeProfileComponents(destination);
            for (int i = 0; i < schema.components.Count; i++)
                destination.Add(schema.components[i].GetType(), false).hideFlags = HideFlags.HideAndDontSave;
        }

        private static void BlendProfiles(VolumeProfile low, VolumeProfile high, float highFactor, VolumeProfile destination)
        {
            for (int i = 0; i < low.components.Count; i++)
            {
                VolumeComponent lowComp = low.components[i];
                VolumeComponent dstComp = destination.components[i];
                CopyComponent(lowComp, dstComp);
                high.components[i].Override(dstComp, highFactor);
                dstComp.active = lowComp.active;
            }
        }

        private static void CopyComponent(VolumeComponent source, VolumeComponent destination)
        {
            destination.active = source.active;
            for (int i = 0; i < source.parameters.Count; i++)
            {
                destination.parameters[i].SetValue(source.parameters[i]);
                destination.parameters[i].overrideState = source.parameters[i].overrideState;
            }
        }

        private static void RestoreRuntimeProfile(RuntimeVolumeProfileSnapshot snapshot, ref VolumeProfile profile, string name)
        {
            if (snapshot == null) return;
            EnsureRuntimeBlendProfile(ref profile, name);
            snapshot.Apply(profile);
        }

        private void UnbindRuntimeProfile(VolumeProfile profile)
        {
            if (profile == null) return;
            if (_targetVolume != null && ReferenceEquals(_targetVolume.sharedProfile, profile))
            {
                _targetVolume.sharedProfile = null;
                _targetVolume.weight = 0f;
            }

            if (_transitionSourceVolume != null && ReferenceEquals(_transitionSourceVolume.sharedProfile, profile))
                ResetTransitionSourceVolume();
        }

        private static void DestroyRuntimeProfile(ref VolumeProfile profile)
        {
            if (profile == null) return;
            DestroyRuntimeProfileComponents(profile);
            CoreUtils.Destroy(profile);
            profile = null;
        }

        private static void DestroyRuntimeProfileComponents(VolumeProfile profile)
        {
            for (int i = profile.components.Count - 1; i >= 0; i--)
                CoreUtils.Destroy(profile.components[i]);
            profile.components.Clear();
        }

        private static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }

        public sealed class Snapshot
        {
            internal VolumeValues TargetVolume { get; }
            internal VolumeValues TransitionSourceVolume { get; }
            internal RuntimeVolumeProfileSnapshot RuntimeProfileA { get; }
            internal RuntimeVolumeProfileSnapshot RuntimeProfileB { get; }
            internal RuntimeVolumeProfileSnapshot RuntimeAdaptationProfile { get; }
            internal int ActiveRuntimeBlendProfileIndex { get; }

            internal Snapshot(
                VolumeValues targetVolume,
                VolumeValues transitionSourceVolume,
                RuntimeVolumeProfileSnapshot runtimeProfileA,
                RuntimeVolumeProfileSnapshot runtimeProfileB,
                RuntimeVolumeProfileSnapshot runtimeAdaptationProfile,
                int activeRuntimeBlendProfileIndex)
            {
                TargetVolume = targetVolume;
                TransitionSourceVolume = transitionSourceVolume;
                RuntimeProfileA = runtimeProfileA;
                RuntimeProfileB = runtimeProfileB;
                RuntimeAdaptationProfile = runtimeAdaptationProfile;
                ActiveRuntimeBlendProfileIndex = activeRuntimeBlendProfileIndex;
            }
        }

        internal sealed class VolumeValues
        {
            private bool Enabled { get; set; }
            private VolumeProfile Profile { get; set; }
            private float Weight { get; set; }

            public static VolumeValues Capture(Volume volume) => new()
            {
                Enabled = volume != null && volume.enabled,
                Profile = volume != null ? volume.sharedProfile : null,
                Weight = volume != null ? volume.weight : 0f
            };

            public void Apply(Volume volume)
            {
                if (volume == null) return;
                volume.enabled = Enabled;
                volume.sharedProfile = Profile;
                volume.weight = Weight;
            }
        }

        internal sealed class RuntimeVolumeProfileSnapshot
        {
            private readonly RuntimeVolumeComponentSnapshot[] _components;

            private RuntimeVolumeProfileSnapshot(RuntimeVolumeComponentSnapshot[] components) =>
                _components = components;

            public static RuntimeVolumeProfileSnapshot Capture(VolumeProfile profile)
            {
                if (profile == null) return null;
                var components = new RuntimeVolumeComponentSnapshot[profile.components.Count];
                for (int i = 0; i < profile.components.Count; i++)
                    components[i] = RuntimeVolumeComponentSnapshot.Capture(profile.components[i]);
                return new RuntimeVolumeProfileSnapshot(components);
            }

            public void Apply(VolumeProfile profile)
            {
                if (_components.Length == 0)
                {
                    DestroyRuntimeProfileComponents(profile);
                    return;
                }

                bool matches = profile.components.Count == _components.Length;
                for (int i = 0; matches && i < _components.Length; i++)
                {
                    if (profile.components[i] == null || profile.components[i].GetType() != _components[i].Type)
                        matches = false;
                }

                if (!matches)
                {
                    DestroyRuntimeProfileComponents(profile);
                    for (int i = 0; i < _components.Length; i++)
                        profile.Add(_components[i].Type, false).hideFlags = HideFlags.HideAndDontSave;
                }

                for (int i = 0; i < _components.Length; i++)
                    _components[i].Apply(profile.components[i]);
            }
        }

        private sealed class RuntimeVolumeComponentSnapshot
        {
            private readonly bool _active;
            private readonly VolumeParameter[] _parameters;
            public Type Type { get; }

            private RuntimeVolumeComponentSnapshot(Type type, bool active, VolumeParameter[] parameters)
                => (Type, _active, _parameters) = (type, active, parameters);

            public static RuntimeVolumeComponentSnapshot Capture(VolumeComponent component)
            {
                var parameters = new VolumeParameter[component.parameters.Count];
                for (int i = 0; i < component.parameters.Count; i++)
                    parameters[i] = (VolumeParameter)component.parameters[i].Clone();
                return new RuntimeVolumeComponentSnapshot(component.GetType(), component.active, parameters);
            }

            public void Apply(VolumeComponent component)
            {
                if (component.parameters.Count != _parameters.Length)
                    throw new InvalidOperationException("The runtime Volume snapshot parameter schema changed.");

                component.active = _active;
                for (int i = 0; i < _parameters.Length; i++)
                {
                    component.parameters[i].SetValue(_parameters[i]);
                    component.parameters[i].overrideState = _parameters[i].overrideState;
                }
            }
        }
    }
}
