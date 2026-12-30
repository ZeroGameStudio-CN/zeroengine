using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    [TestFixture]
    public sealed class UrpEnvironmentSceneBlenderTests
    {
        private GameObject _root;
        private GameObject _backdrop;
        private Light _sun;
        private Volume _targetVolume;
        private Volume _transitionSourceVolume;
        private VolumeProfile _sourceVolumeProfile;
        private VolumeProfile _targetVolumeProfile;
        private UrpEnvironmentSceneBlender _blender;
        private UrpEnvironmentSceneBlender.Snapshot _baseline;
        private Material _sourceSkybox;
        private Material _targetSkybox;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("ZE_EnvironmentBlenderTestRoot");
            _sun = _root.AddComponent<Light>();
            _sun.type = LightType.Directional;

            _targetVolume = _root.AddComponent<Volume>();
            _targetVolume.isGlobal = true;
            _targetVolume.priority = 10f;
            _targetVolume.weight = 1f;

            _transitionSourceVolume = _root.AddComponent<Volume>();
            _transitionSourceVolume.isGlobal = true;
            _transitionSourceVolume.priority = 9f;
            _transitionSourceVolume.enabled = false;
            _transitionSourceVolume.weight = 0f;

            _sourceVolumeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            _targetVolumeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            _targetVolume.sharedProfile = _sourceVolumeProfile;

            _blender = new UrpEnvironmentSceneBlender(new UrpEnvironmentSceneBindings(
                _root.transform, _sun, _targetVolume, _transitionSourceVolume));
            _baseline = _blender.CaptureState();

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            EnableGaussianDepthOfField(_sourceVolumeProfile);
            EnableGaussianDepthOfField(_targetVolumeProfile);
        }

        [TearDown]
        public void TearDown()
        {
            if (_blender != null)
            {
                if (_baseline != null) _blender.Restore(_baseline);
                _blender.Dispose();
                _blender = null;
            }

            DestroyIfAlive(_backdrop, _root, _sourceSkybox, _targetSkybox);
            DestroyVolumeProfile(_targetVolumeProfile);
            DestroyVolumeProfile(_sourceVolumeProfile);
        }

        [TestCase(-0.45f)]
        [TestCase(1.35f)]
        public void ExposureAdaptation_PeaksAndSettlesWithoutMutatingAuthoredProfiles(float pulse)
        {
            var (source, target) = SetupExposureProfiles();
            var targets = CreateTargets(_targetVolumeProfile);
            var blend = new EnvironmentBlendParameters(EnvironmentBlendStyle.EaseInOutSine, 0.55f, pulse);

            _blender.BeginTransition(targets, blend);
            _blender.ApplyTransition(0f);
            Assert.That(ReadCurrentExposure(), Is.Zero.Within(0.0001f));

            _blender.ApplyTransition(0.65f);
            Assert.That(ReadCurrentExposure(), Is.EqualTo(0.65f + pulse).Within(0.0001f));
            Assert.That(source.postExposure.value, Is.Zero);
            Assert.That(target.postExposure.value, Is.EqualTo(1f));

            _blender.ApplyTransition(1f);
            Assert.That(ReadCurrentExposure(), Is.EqualTo(1f).Within(0.0001f));
            Assert.That(_targetVolume.sharedProfile, Is.SameAs(_targetVolumeProfile));
        }

        [Test]
        public void ExposureAdaptation_RetargetAndRestore_PreserveMidTransitionExposure()
        {
            SetupExposureProfiles();
            var targets = CreateTargets(_targetVolumeProfile);
            var blend = new EnvironmentBlendParameters(EnvironmentBlendStyle.EaseInOutSine, 0.55f, 1.35f);

            _blender.BeginTransition(targets, blend);
            _blender.ApplyTransition(0.65f);
            float current = ReadCurrentExposure();
            var captured = _blender.CaptureState();

            var reverseTargets = CreateTargets(_sourceVolumeProfile);
            var reverseBlend = new EnvironmentBlendParameters(EnvironmentBlendStyle.EaseInOutSine, 0.45f, -0.45f);
            _blender.BeginTransition(reverseTargets, reverseBlend);
            _blender.ApplyTransition(0f);
            Assert.That(ReadCurrentExposure(), Is.EqualTo(current).Within(0.0001f));

            _blender.ApplyTransition(0.65f);
            _blender.Restore(captured);
            Assert.That(ReadCurrentExposure(), Is.EqualTo(current).Within(0.0001f));

            _blender.ApplyTransition(0.65f);
            Assert.That(ReadCurrentExposure(), Is.EqualTo(current).Within(0.0001f));

            _blender.ApplyTransition(1f);
            Assert.That(ReadCurrentExposure(), Is.EqualTo(1f).Within(0.0001f));
        }

        [Test]
        public void ExposureAdaptation_EarlySettlement_HoldsTargetThroughCompletion()
        {
            SetupExposureProfiles();
            var targets = CreateTargets(_targetVolumeProfile);
            var blend = new EnvironmentBlendParameters(EnvironmentBlendStyle.EaseInOutSine, 0.55f, 1.35f, 0.15f, 0.4f);

            _blender.BeginTransition(targets, blend);
            _blender.ApplyTransition(0.15f);
            Assert.That(ReadCurrentExposure(), Is.GreaterThan(1f));

            foreach (float p in new[] { 0.4f, 0.6f, 0.99f, 1f })
            {
                _blender.ApplyTransition(p);
                Assert.That(ReadCurrentExposure(), Is.EqualTo(1f).Within(0.0001f));
            }

            Assert.That(_targetVolume.sharedProfile, Is.SameAs(_targetVolumeProfile));
        }

        [Test]
        public void VolumeCrossFade_PreservesExactNonUnitCoefficients_AndConsolidatesRepeatedRetargets()
        {
            _sourceVolumeProfile.Add<Bloom>(true).intensity.Override(0f);
            _targetVolumeProfile.Add<Bloom>(true).intensity.Override(10f);

            _targetVolume.weight = 0.4f;
            var nonUnitTargets = CreateTargets(_targetVolumeProfile, volumeWeight: 0.6f);
            var blend = new EnvironmentBlendParameters(EnvironmentBlendStyle.Linear, 0.5f);
            _blender.BeginTransition(nonUnitTargets, blend);
            _blender.ApplyTransition(0.5f);
            Assert.That(_targetVolume.weight, Is.EqualTo(0.3f).Within(0.0001f));
            Assert.That(_transitionSourceVolume.weight * (1f - _targetVolume.weight), Is.EqualTo(0.2f).Within(0.0001f));

            // Reset to unit weights and verify 2x mid-flight ping-pong consolidation.
            _blender.Restore(_baseline);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            var forward = CreateTargets(_targetVolumeProfile, volumeWeight: 1f);
            _blender.BeginTransition(forward, blend);
            _blender.ApplyTransition(0.4f);

            var reverse = CreateTargets(_sourceVolumeProfile, volumeWeight: 1f);
            _blender.BeginTransition(reverse, blend);
            _blender.ApplyTransition(0f);
            Assert.That(_transitionSourceVolume.sharedProfile, Is.Not.SameAs(_sourceVolumeProfile));
            Assert.That(_transitionSourceVolume.sharedProfile, Is.Not.SameAs(_targetVolumeProfile));
            Assert.That(_transitionSourceVolume.sharedProfile.TryGet(out Bloom blendedOnce), Is.True);
            Assert.That(blendedOnce.intensity.value, Is.EqualTo(4f).Within(0.0001f));

            _blender.ApplyTransition(0.5f);
            var thirdProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            try
            {
                EnableGaussianDepthOfField(thirdProfile);
                thirdProfile.Add<Bloom>(true).intensity.Override(8f);
                _blender.BeginTransition(CreateTargets(thirdProfile, volumeWeight: 1f), blend);
                _blender.ApplyTransition(0f);
                Assert.That(_transitionSourceVolume.sharedProfile.TryGet(out Bloom blendedTwice), Is.True);
                Assert.That(blendedTwice.intensity.value, Is.EqualTo(2f).Within(0.0001f));
            }
            finally
            {
                _blender.Restore(_baseline);
                DestroyVolumeProfile(thirdProfile);
            }
        }

        [Test]
        public void Validation_RejectsPriorityInversion_IncompatibleSchema_DepthOfFieldMismatch_AndBackdropOwnership()
        {
            var blend = new EnvironmentBlendParameters(EnvironmentBlendStyle.Linear, 0.4f);

            _transitionSourceVolume.priority = _targetVolume.priority;
            Assert.That(_blender.TryValidate(CreateTargets(_targetVolumeProfile), blend, out string err), Is.False);
            Assert.That(err, Does.Contain("priority"));
            _transitionSourceVolume.priority = 9f;

            var mismatchProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            try
            {
                EnableGaussianDepthOfField(mismatchProfile);
                mismatchProfile.Add<Bloom>(true);
                Assert.That(_blender.TryValidate(CreateTargets(mismatchProfile), blend, out err), Is.False);
                Assert.That(err, Does.Contain("component schema"));
            }
            finally
            {
                DestroyVolumeProfile(mismatchProfile);
            }

            var noDofProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            try
            {
                var dofTarget = CreateTargets(noDofProfile);
                dofTarget.ValidateDepthOfField = true;
                dofTarget.DepthOfFieldEnabled = true;
                Assert.That(UrpVolumeTransitionBlender.TryValidateDepthOfField(noDofProfile, true, out err), Is.False);
                Assert.That(err, Does.Contain("DepthOfField"));
            }
            finally
            {
                DestroyVolumeProfile(noDofProfile);
            }

            var backdropMissingTarget = CreateTargets(_targetVolumeProfile);
            backdropMissingTarget.BackdropEnabled = true;
            Assert.That(_blender.TryValidate(backdropMissingTarget, blend, out err), Is.False);
            Assert.That(err, Does.Contain("backdrop binding is missing"));

            using var owningBackdropBlender = new UrpEnvironmentSceneBlender(new UrpEnvironmentSceneBindings(
                _root.transform, _sun, _targetVolume, _transitionSourceVolume, backdropRoot: _root));
            Assert.That(owningBackdropBlender.TryValidate(backdropMissingTarget, blend, out err), Is.False);
            Assert.That(err, Does.Contain("must not own"));
        }

        [Test]
        public void ProceduralSkybox_InterpolatesWithoutMutatingBorrowedMaterials_AndRestoresCleanly()
        {
            Shader procedural = Shader.Find(ProceduralSkyboxValues.ProceduralSkyboxShaderName);
            Assert.That(procedural, Is.Not.Null, "Built-in Skybox/Procedural shader is required.");
            _sourceSkybox = new Material(procedural);
            _targetSkybox = new Material(procedural);
            _sourceSkybox.SetFloat("_Exposure", 1f);
            _targetSkybox.SetFloat("_Exposure", 2f);
            RenderSettings.skybox = _sourceSkybox;

            var targets = CreateTargets(_targetVolumeProfile);
            targets.SkyboxMaterial = _targetSkybox;
            var blend = new EnvironmentBlendParameters(EnvironmentBlendStyle.Linear, 0.5f);

            _blender.BeginTransition(targets, blend);
            _blender.ApplyTransition(0.25f);
            Material runtimeMat = RenderSettings.skybox;
            Assert.That(runtimeMat, Is.Not.SameAs(_sourceSkybox));
            Assert.That(runtimeMat, Is.Not.SameAs(_targetSkybox));
            Assert.That(runtimeMat.GetFloat("_Exposure"), Is.EqualTo(1.25f).Within(0.0001f));
            Assert.That(_sourceSkybox.GetFloat("_Exposure"), Is.EqualTo(1f).Within(0.0001f));

            var midSnapshot = _blender.CaptureState();
            _blender.ApplyTransition(0.8f);
            Assert.That(runtimeMat.GetFloat("_Exposure"), Is.EqualTo(1.8f).Within(0.0001f));

            _blender.Restore(midSnapshot);
            Assert.That(RenderSettings.skybox, Is.SameAs(runtimeMat));
            Assert.That(runtimeMat.GetFloat("_Exposure"), Is.EqualTo(1.25f).Within(0.0001f));

            _blender.ApplyTransition(1f);
            Assert.That(RenderSettings.skybox, Is.SameAs(_targetSkybox));
        }

        [Test]
        public void InheritedSkyAndFog_PreserveSourceBackdropSkyboxAndFogState()
        {
            _backdrop = new GameObject("ZE_TestBackdrop");
            _backdrop.SetActive(true);
            _blender.Restore(_baseline);
            _blender.Dispose();
            _blender = new UrpEnvironmentSceneBlender(new UrpEnvironmentSceneBindings(
                _root.transform, _sun, _targetVolume, _transitionSourceVolume, backdropRoot: _backdrop));
            _baseline = _blender.CaptureState();
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.fogMode = FogMode.ExponentialSquared;

            Shader procedural = Shader.Find(ProceduralSkyboxValues.ProceduralSkyboxShaderName);
            _sourceSkybox = new Material(procedural);
            _targetSkybox = new Material(procedural);
            RenderSettings.skybox = _sourceSkybox;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.2f, 0.3f, 0.4f, 1f);
            RenderSettings.fogDensity = 0.008f;

            var targets = CreateTargets(_targetVolumeProfile);
            targets.SkyboxMaterial = _targetSkybox;
            targets.BackdropEnabled = false;
            targets.FogEnabled = false;
            targets.FogDensity = 0.05f;
            targets.InheritedChannels = EnvironmentInheritedChannels.Sky | EnvironmentInheritedChannels.Fog;

            _blender.BeginTransition(targets, new EnvironmentBlendParameters(EnvironmentBlendStyle.Linear, 0.4f));
            foreach (float p in new[] { 0f, 0.5f, 1f })
            {
                _blender.ApplyTransition(p);
                Assert.That(RenderSettings.skybox, Is.SameAs(_sourceSkybox));
                Assert.That(_backdrop.activeSelf, Is.True);
                Assert.That(RenderSettings.fog, Is.True);
                Assert.That(RenderSettings.fogDensity, Is.EqualTo(0.008f).Within(0.0001f));
            }
        }

        [Test]
        public void SkyboxTransitionBlender_ValidatesCrossfadeShaderRequirementAndFaceRotations()
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            Assert.That(unlit, Is.Not.Null);
            var nonProcedural = new Material(unlit);
            try
            {
                Assert.That(UrpSkyboxTransitionBlender.RequiresCapturedCrossfade(nonProcedural, nonProcedural), Is.True);
                Assert.That(_blender.SkyboxBlender.TryValidateTarget(nonProcedural, isCutTransition: false, out string err), Is.False);
                Assert.That(err, Does.Contain("cross-fade Shader"));
                Assert.That(_blender.SkyboxBlender.TryValidateTarget(nonProcedural, isCutTransition: true, out _), Is.True);

                Assert.That(UrpSkyboxTransitionBlender.GetCubemapFaceRotation(CubemapFace.PositiveZ), Is.EqualTo(Quaternion.identity));
                Assert.That(UrpSkyboxTransitionBlender.GetCubemapFaceRotation(CubemapFace.PositiveX) * Vector3.forward,
                    Is.EqualTo(Vector3.right).Using<Vector3>((a, b) => Vector3.Distance(a, b) < 0.0001f ? 0 : 1));
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    UrpSkyboxTransitionBlender.GetCubemapFaceRotation((CubemapFace)99));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(nonProcedural);
            }
        }

        [Test]
        public void EnvironmentBlendParameters_EvaluatesCurvesAndCutExposureRules()
        {
            var cut = new EnvironmentBlendParameters(EnvironmentBlendStyle.Cut, 0.5f, 1.2f);
            Assert.That(cut.EvaluateProgress(0f), Is.EqualTo(1f));
            Assert.That(cut.EvaluateExposureAdaptation(0.5f), Is.Zero);

            var zeroDuration = new EnvironmentBlendParameters(EnvironmentBlendStyle.Linear, 0f, 1.2f);
            Assert.That(zeroDuration.EvaluateExposureAdaptation(0.5f), Is.Zero);

            var sine = new EnvironmentBlendParameters(EnvironmentBlendStyle.EaseInOutSine, 1f);
            Assert.That(sine.EvaluateProgress(0f), Is.Zero.Within(0.0001f));
            Assert.That(sine.EvaluateProgress(0.5f), Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(sine.EvaluateProgress(1f), Is.EqualTo(1f).Within(0.0001f));
        }

        private (ColorAdjustments source, ColorAdjustments target) SetupExposureProfiles()
        {
            var s = _sourceVolumeProfile.Add<ColorAdjustments>(true);
            s.postExposure.Override(0f);
            var t = _targetVolumeProfile.Add<ColorAdjustments>(true);
            t.postExposure.Override(1f);
            return (s, t);
        }

        private static EnvironmentSceneTargets CreateTargets(VolumeProfile volumeProfile, float volumeWeight = 1f) => new()
        {
            AmbientMode = AmbientMode.Trilight,
            AmbientSkyColor = Color.white,
            AmbientEquatorColor = Color.gray,
            AmbientGroundColor = Color.black,
            AmbientIntensity = 1f,
            ReflectionIntensity = 1f,
            SunEnabled = true,
            SunColor = Color.white,
            SunIntensity = 1f,
            SunRotation = Quaternion.Euler(45f, -30f, 0f),
            FogEnabled = true,
            FogMode = FogMode.ExponentialSquared,
            FogColor = Color.gray,
            FogDensity = 0.01f,
            FogStartDistance = 0f,
            FogEndDistance = 300f,
            VolumeProfile = volumeProfile,
            VolumeWeight = volumeWeight,
            ValidateDepthOfField = true,
            DepthOfFieldEnabled = true
        };

        private float ReadCurrentExposure()
        {
            float exp = 0f;
            foreach (Volume v in new[] { _transitionSourceVolume, _targetVolume })
            {
                if (v.enabled && v.sharedProfile != null && v.sharedProfile.TryGet(out ColorAdjustments c))
                    exp = Mathf.Lerp(exp, c.postExposure.value, v.weight);
            }

            return exp;
        }

        private static void EnableGaussianDepthOfField(VolumeProfile profile)
        {
            var dof = profile.Add<DepthOfField>(true);
            dof.active = true;
            dof.mode.Override(DepthOfFieldMode.Gaussian);
        }

        private static void DestroyIfAlive(params UnityEngine.Object[] objects)
        {
            for (int i = 0; i < objects.Length; i++)
            {
                if (objects[i] != null) UnityEngine.Object.DestroyImmediate(objects[i]);
            }
        }

        private static void DestroyVolumeProfile(VolumeProfile profile)
        {
            if (profile == null) return;
            for (int i = profile.components.Count - 1; i >= 0; i--)
                UnityEngine.Object.DestroyImmediate(profile.components[i]);
            UnityEngine.Object.DestroyImmediate(profile);
        }
    }
}
