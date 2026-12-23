using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp.Tests
{
    public sealed class UrpIdleRenderOptimizationTests
    {
        [Test]
        public void CameraOptimizationScope_CapturesAndRestoresIdempotently()
        {
            var go = new GameObject("TestUrpOptCam");
            try
            {
                var cam = go.AddComponent<Camera>();
                var data = go.AddComponent<UniversalAdditionalCameraData>();
                data.requiresDepthOption = CameraOverrideOption.On;
                data.requiresColorOption = CameraOverrideOption.On;
                data.renderPostProcessing = true;
                data.renderShadows = true;
                cam.allowMSAA = true;

                var scope = new UrpCameraOptimizationScope();
                scope.Apply(cam, new UrpCameraOptimizationOptions(
                    requiresDepthOption: CameraOverrideOption.Off,
                    requiresOpaqueOption: CameraOverrideOption.Off,
                    renderPostProcessing: false,
                    renderShadows: false,
                    allowMsaa: false));

                Assert.That(data.requiresDepthOption, Is.EqualTo(CameraOverrideOption.Off));
                Assert.That(data.requiresColorOption, Is.EqualTo(CameraOverrideOption.Off));
                Assert.That(data.renderPostProcessing, Is.False);
                Assert.That(data.renderShadows, Is.False);
                Assert.That(cam.allowMSAA, Is.False);

                // Calling Apply a second time must not overwrite the original snapshot.
                scope.Apply(cam, new UrpCameraOptimizationOptions(renderPostProcessing: true));

                scope.RestoreAll();
                scope.RestoreAll();

                Assert.That(data.requiresDepthOption, Is.EqualTo(CameraOverrideOption.On));
                Assert.That(data.requiresColorOption, Is.EqualTo(CameraOverrideOption.On));
                Assert.That(data.renderPostProcessing, Is.True);
                Assert.That(data.renderShadows, Is.True);
                Assert.That(cam.allowMSAA, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void SceneDemandScanner_DetectsDepthOfFieldAndLeavesPlainOpaqueRoomWithoutCopies()
        {
            var root = new GameObject("TestDemandRoot");
            VolumeProfile profile = null;
            try
            {
                UrpSceneRenderDemand emptyDemand = UrpSceneDemandScanner.ScanRoot(root.transform);
                Assert.That(emptyDemand.RequiresDepthTexture, Is.False);
                Assert.That(emptyDemand.RequiresOpaqueTexture, Is.False);

                var vol = root.AddComponent<Volume>();
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                var dof = profile.Add<DepthOfField>(overrides: true);
                dof.mode.Override(DepthOfFieldMode.Bokeh);
                vol.sharedProfile = profile;

                UrpSceneRenderDemand dofDemand = UrpSceneDemandScanner.ScanRoot(root.transform);
                Assert.That(dofDemand.RequiresDepthTexture, Is.True);
                Assert.That(dofDemand.RequiresOpaqueTexture, Is.False);

                // Also verify runtime-instantiated Volume.profile on an extra global Volume is detected!
                var extraGo = new GameObject("ExtraGlobalVol");
                var extraVol = extraGo.AddComponent<Volume>();
                extraVol.isGlobal = true;
                extraVol.profile = profile;
                try
                {
                    var plainRoot = new GameObject("PlainRoomRoot");
                    try
                    {
                        UrpSceneRenderDemand extraDemand = UrpSceneDemandScanner.ScanRoot(
                            plainRoot.transform,
                            extraVolumes: new[] { extraVol });
                        Assert.That(extraDemand.RequiresDepthTexture, Is.True);
                    }
                    finally
                    {
                        Object.DestroyImmediate(plainRoot);
                    }
                }
                finally
                {
                    Object.DestroyImmediate(extraGo);
                }
            }
            finally
            {
                if (profile != null) Object.DestroyImmediate(profile);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void StaticBackdropCompositeShader_LoadsFromResources()
        {
            Shader shader = Resources.Load<Shader>("ZeroEngine/StaticBackdropComposite");
            Assert.That(shader, Is.Not.Null);
        }

        [Test]
        public void LowQualityPostBudgetScope_AndPresetTokenMatching_WorkAndReleaseIdempotently()
        {
            using var scope = new UrpLowQualityPostBudgetScope();
            Assert.That(scope.IsActive, Is.False);

            scope.Sync(shouldApply: true);
            Assert.That(scope.IsActive, Is.True);

            scope.Sync(shouldApply: false);
            Assert.That(scope.IsActive, Is.False);

            scope.Release();
            Assert.That(scope.IsActive, Is.False);

            var preset = ScriptableObject.CreateInstance<UrpIdlePipelinePreset>();
            try
            {
                Assert.That(UrpIdlePipelinePreset.MatchesAnyToken("PixelTransitionBlit", preset.gatedIdleFeatureNameTokens), Is.True);
                Assert.That(UrpIdlePipelinePreset.MatchesAnyToken("UnrelatedFeature", preset.gatedIdleFeatureNameTokens), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(preset);
            }
        }
    }
}
