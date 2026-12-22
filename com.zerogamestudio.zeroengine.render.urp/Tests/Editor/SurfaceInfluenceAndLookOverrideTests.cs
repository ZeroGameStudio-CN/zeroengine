using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class SurfaceInfluenceAndLookOverrideTests
    {
        [Test]
        public void SurfaceInfluenceMap_MergesAnchorRules_LocalSpots_AndDynamicWorldEmitters()
        {
            var roomGo = new GameObject("RoomOrigin");
            roomGo.transform.position = new Vector3(10f, 0f, 5f);
            try
            {
                var rect = new Rect(-10f, -10f, 40f, 30f);
                var anchors = new[]
                {
                    new SurfaceInfluenceAnchor("tree_center", "hero_tree", new Vector3(12f, 0f, 6f))
                };
                var rules = new[]
                {
                    new SurfaceInfluenceRule
                    {
                        anchorTag = "hero_tree",
                        contactAO = 0.8f,
                        aoRadiusXZ = new Vector2(2f, 2f),
                        coverageRemoval = 0.9f,
                        removalRadiusXZ = new Vector2(2.5f, 2.5f),
                        innerBounceColor = new Color(1f, 0.7f, 0.3f, 1f),
                        innerBounceIntensity = 1.2f,
                        innerBounceRadiusXZ = new Vector2(3f, 3f)
                    }
                };
                var localSpots = new[]
                {
                    new SurfaceInfluenceEmitter
                    {
                        emitterId = "static_lantern",
                        positionXZ = new Vector2(-4f, 0f), // world (6, 5)
                        coverageAddition = 0.75f,
                        additionRadiusXZ = new Vector2(2f, 2f)
                    }
                };
                var worldDecorEmitters = new[]
                {
                    new SurfaceInfluenceEmitter
                    {
                        emitterId = "personal_brazier",
                        positionXZ = new Vector2(20f, 10f), // world (20, 10)
                        contactAO = 0.65f,
                        aoRadiusXZ = new Vector2(1.8f, 1.8f),
                        coverageRemoval = 0.85f,
                        removalRadiusXZ = new Vector2(2f, 2f),
                        bounceColor = new Color(1f, 0.5f, 0.2f, 1f),
                        bounceIntensity = 1.0f,
                        bounceRadiusXZ = new Vector2(2.5f, 2.5f)
                    }
                };

                SurfaceInfluenceBakeSettings settings = SurfaceInfluenceBakeSettings.Default;
                settings.textureWidth = 128;
                settings.textureHeight = 64;

                using (SurfaceInfluenceMap map = SurfaceInfluenceMap.Bake(
                           rect, anchors, rules, localSpots, worldDecorEmitters, settings, roomGo.transform))
                {
                    Assert.IsNotNull(map.BounceAOTexture);
                    Assert.IsNotNull(map.InfluenceTexture);
                    Assert.That(map.BounceAOTexture.width, Is.EqualTo(128));
                    Assert.That(map.InfluenceTexture.height, Is.EqualTo(64));

                    // Anchor rule melted snow & cast AO at (12, 6)
                    Assert.That(map.SampleCoverageRemoval(12f, 6f), Is.GreaterThan(0.75f));
                    Assert.That(map.SampleContactAO(12f, 6f), Is.GreaterThan(0.65f));

                    // Local static spot added coverage at roomOrigin + (-4, 0) = (6, 5)
                    Assert.That(map.SampleCoverageAddition(6f, 5f), Is.GreaterThan(0.55f));

                    // Dynamic placed personal decoration melted snow & cast AO at world (20, 10)
                    Assert.That(map.SampleCoverageRemoval(20f, 10f), Is.GreaterThan(0.70f));
                    Assert.That(map.SampleContactAO(20f, 10f), Is.GreaterThan(0.50f));

                    // Far away stays zero
                    Assert.That(map.SampleCoverageRemoval(-9f, -9f), Is.LessThan(0.05f));

                    map.PushGlobalShaderProperties();
                    Assert.That(Shader.GetGlobalVector(SurfaceInfluenceMap.InfluenceBoundsId), Is.EqualTo(map.ShaderBoundsVector));
                }

                SurfaceInfluenceMap.ClearGlobalShaderProperties();
                Assert.That(Shader.GetGlobalVector(SurfaceInfluenceMap.InfluenceBoundsId), Is.EqualTo(Vector4.zero));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(roomGo);
            }
        }

        [Test]
        public void SceneLookOverrideLease_ClonesWithoutMutatingAssets_AndRestoresCleanlyOnDispose()
        {
            var lightGo = new GameObject("TestMainLight");
            var light = lightGo.AddComponent<Light>();
            light.color = Color.cyan;
            light.intensity = 1.5f;

            var volumeGo = new GameObject("TestRoomVolume");
            var volume = volumeGo.AddComponent<Volume>();
            var originalProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            var originalBloom = ScriptableObject.CreateInstance<Bloom>();
            originalBloom.intensity.Override(0.25f);
            originalProfile.components.Add(originalBloom);
            volume.profile = originalProfile;

            var baseRim = ScriptableObject.CreateInstance<SpriteRimLightingProfile>();
            baseRim.Strength = 0.8f;
            baseRim.EdgeTint = Color.white;

            AmbientMode savedMode = RenderSettings.ambientMode;
            Color savedSky = RenderSettings.ambientSkyColor;
            Color savedEq = RenderSettings.ambientEquatorColor;
            Color savedGround = RenderSettings.ambientGroundColor;

            SpriteRimLightingProfile appliedRim = null;
            SpriteRimLightingProfile clearedRim = null;

            try
            {
                SceneLookOverrides ov = SceneLookOverrides.Identity;
                ov.overrideKeyLight = true;
                ov.keyLightColor = Color.red;
                ov.keyLightIntensityMultiplier = 0.5f;
                ov.overrideAmbient = true;
                ov.ambientSkyColor = new Color(0.1f, 0.2f, 0.3f, 1f);
                ov.overrideBloom = true;
                ov.bloomIntensity = 1.8f;
                ov.overrideRim = true;
                ov.rimStrengthMultiplier = 0.5f;
                ov.rimEdgeTint = Color.yellow;

                var target = new SceneLookOverrideTarget(
                    light,
                    volume,
                    baseRim,
                    applyRimProfile: p => appliedRim = p,
                    clearRimProfile: p => clearedRim = p,
                    applySceneLightingAndVolume: true);

                var lease = SceneLookOverrideLease.Apply(ov, target);

                // Verify live overrides applied on clones, original assets untouched
                Assert.IsTrue(lease.IsActive);
                Assert.That(light.color, Is.EqualTo(Color.red));
                Assert.That(light.intensity, Is.EqualTo(0.75f).Within(0.001f));
                Assert.That(volume.profile, Is.Not.SameAs(originalProfile));
                Assert.IsTrue(volume.profile.TryGet(out Bloom runtimeBloom));
                Assert.That(runtimeBloom.intensity.value, Is.EqualTo(1.8f).Within(0.001f));
                Assert.That(originalBloom.intensity.value, Is.EqualTo(0.25f).Within(0.001f), "Source Volume asset must never be mutated.");
                Assert.IsNotNull(appliedRim);
                Assert.That(appliedRim, Is.Not.SameAs(baseRim));
                Assert.That(appliedRim.Strength, Is.EqualTo(0.4f).Within(0.001f));
                Assert.That(baseRim.Strength, Is.EqualTo(0.8f).Within(0.001f), "Source Rim asset must never be mutated.");

                // Dispose must restore everything cleanly & be idempotent
                lease.Dispose();
                lease.Dispose();

                Assert.IsFalse(lease.IsActive);
                Assert.That(light.color, Is.EqualTo(Color.cyan));
                Assert.That(light.intensity, Is.EqualTo(1.5f).Within(0.001f));
                Assert.That(volume.profile, Is.SameAs(originalProfile));
                Assert.That(RenderSettings.ambientMode, Is.EqualTo(savedMode));
                Assert.That(RenderSettings.ambientSkyColor, Is.EqualTo(savedSky));
                Assert.That(clearedRim, Is.SameAs(appliedRim));
            }
            finally
            {
                RenderSettings.ambientMode = savedMode;
                RenderSettings.ambientSkyColor = savedSky;
                RenderSettings.ambientEquatorColor = savedEq;
                RenderSettings.ambientGroundColor = savedGround;
                UnityEngine.Object.DestroyImmediate(lightGo);
                UnityEngine.Object.DestroyImmediate(volumeGo);
                UnityEngine.Object.DestroyImmediate(originalBloom);
                UnityEngine.Object.DestroyImmediate(originalProfile);
                UnityEngine.Object.DestroyImmediate(baseRim);
            }
        }
    }
}
