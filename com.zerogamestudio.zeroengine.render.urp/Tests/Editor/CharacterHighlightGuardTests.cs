using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.Render.Urp;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests
{
    public sealed class CharacterHighlightGuardTests
    {
        [SetUp]
        public void SetUp()
        {
            CharacterHighlightGuardRegistry.ResetPlay();
            CharacterHighlightGuardRegistry.ClearSupportedShaderNames();
        }

        [TearDown]
        public void TearDown()
        {
            CharacterHighlightGuardRegistry.ResetPlay();
            CharacterHighlightGuardRegistry.ClearSupportedShaderNames();
        }

        [Test]
        public void DefaultShaderResource_LoadsFromPackageResources()
        {
            var shader = Resources.Load<Shader>(CharacterHighlightGuardRendererFeature.DefaultShaderResourcePath);
            Assert.That(shader, Is.Not.Null);
            Assert.That(shader.name, Is.EqualTo(CharacterHighlightGuardRendererFeature.DefaultShaderName));
        }

        [Test]
        public void ComputeGuardParams_AdaptsLinearShoulderToActiveBloomThreshold()
        {
            var heavyRoom = CharacterHighlightGuardRendererFeature.ComputeGuardParams(0.8f, 0.50f, 1.025f, true);
            Assert.That(heavyRoom.x, Is.EqualTo(1f));
            Assert.That(heavyRoom.y, Is.EqualTo(0.3019f).Within(0.002f));
            Assert.That(heavyRoom.z, Is.EqualTo(0.6189f).Within(0.002f));
            Assert.That(heavyRoom.w, Is.EqualTo(1f));

            var neutralRoom = CharacterHighlightGuardRendererFeature.ComputeGuardParams(1.0f, 0.50f, 1.025f, false, 0.5f);
            Assert.That(neutralRoom.x, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(neutralRoom.y, Is.EqualTo(0.50f).Within(0.002f));
            Assert.That(neutralRoom.z, Is.EqualTo(1.025f).Within(0.002f));
            Assert.That(neutralRoom.w, Is.EqualTo(0f));
        }

        [Test]
        public void ComputeIntensityStrength_SkipsMildBloomAndRampsSmoothlyForHeavyBloom()
        {
            Assert.That(CharacterHighlightGuardRendererFeature.ComputeIntensityStrength(0f, 1.5f, 3.0f), Is.EqualTo(0f));
            Assert.That(CharacterHighlightGuardRendererFeature.ComputeIntensityStrength(1.0f, 1.5f, 3.0f), Is.EqualTo(0f));
            Assert.That(CharacterHighlightGuardRendererFeature.ComputeIntensityStrength(1.5f, 1.5f, 3.0f), Is.EqualTo(0f));
            Assert.That(CharacterHighlightGuardRendererFeature.ComputeIntensityStrength(2.25f, 1.5f, 3.0f), Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(CharacterHighlightGuardRendererFeature.ComputeIntensityStrength(3.0f, 1.5f, 3.0f), Is.EqualTo(1f));
            Assert.That(CharacterHighlightGuardRendererFeature.ComputeIntensityStrength(11.02f, 1.5f, 3.0f), Is.EqualTo(1f));
        }

        [Test]
        public void ComputePaniniAndLensDistortionParams_MatchUrpFormulas()
        {
            Assert.That(
                CharacterHighlightGuardRendererFeature.ComputePaniniParams(60f, 1920, 1080, 0f, 1f),
                Is.EqualTo(Vector4.zero));

            var panini = CharacterHighlightGuardRendererFeature.ComputePaniniParams(60f, 1920, 1080, 0.1f, 1f);
            float expectedViewY = Mathf.Tan(30f * Mathf.Deg2Rad);
            float expectedViewX = (1920f / 1080f) * expectedViewY;
            Assert.That(panini.x, Is.EqualTo(expectedViewX).Within(0.0005f));
            Assert.That(panini.y, Is.EqualTo(expectedViewY).Within(0.0005f));
            Assert.That(panini.z, Is.EqualTo(0.1f).Within(0.0001f));
            Assert.That(panini.w, Is.GreaterThan(0.9f).And.LessThanOrEqualTo(1f));

            CharacterHighlightGuardRendererFeature.ComputeLensDistortionParams(
                0f, new Vector2(0.5f, 0.5f), 1f, 1f, 1f, out var zeroP1, out var zeroP2);
            Assert.That(zeroP1, Is.EqualTo(Vector4.zero));
            Assert.That(zeroP2, Is.EqualTo(Vector4.zero));

            CharacterHighlightGuardRendererFeature.ComputeLensDistortionParams(
                -0.25f, new Vector2(0.5f, 0.5f), 1f, 1f, 1f, out var negP1, out var negP2);
            Assert.That(negP1.x, Is.EqualTo(0f).Within(0.0001f));
            Assert.That(negP1.y, Is.EqualTo(0f).Within(0.0001f));
            Assert.That(negP2.w, Is.EqualTo(-25f).Within(0.001f));
        }

        [Test]
        public void CanUseRestoreMrt_RequiresFormatSampleLinearMrtAndSingleSample()
        {
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 1f, 1, true, true, true, 4), Is.True);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(false, 1f, 1, true, true, true, 4), Is.False);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 0f, 1, true, true, true, 4), Is.False);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 1f, 4, true, true, true, 4), Is.False);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 1f, 1, false, true, true, 4), Is.False);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 1f, 1, true, false, true, 4), Is.False);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 1f, 1, true, true, false, 4), Is.False);
            Assert.That(CharacterHighlightGuardRendererFeature.CanUseRestoreMrt(true, 1f, 1, true, true, true, 1), Is.False);
        }

        [Test]
        public void Registry_SupportsRefCountingOverridesAndOptionalShaderAllowlist()
        {
            var shaderA = Shader.Find("Sprites/Default");
            var shaderB = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            Assert.That(shaderA, Is.Not.Null);
            Assert.That(shaderB, Is.Not.Null);

            var opaqueA = new Material(shaderA) { renderQueue = (int)RenderQueue.AlphaTest };
            var transparentA = new Material(shaderA) { renderQueue = (int)RenderQueue.Transparent };
            var opaqueB = new Material(shaderB) { renderQueue = (int)RenderQueue.Geometry };
            var go = new GameObject("HighlightGuardRegistryTest");
            try
            {
                var sr = go.AddComponent<SpriteRenderer>();
                CharacterHighlightGuardRegistry.Register(sr);
                CharacterHighlightGuardRegistry.Register(sr);
                Assert.That(CharacterHighlightGuardRegistry.RegisteredCount, Is.EqualTo(1));

                Assert.That(CharacterHighlightGuardRegistry.HasShaderFilter, Is.False);
                Assert.That(CharacterHighlightGuardRegistry.IsSupportedMaterial(opaqueA), Is.True);
                Assert.That(CharacterHighlightGuardRegistry.IsSupportedMaterial(opaqueB), Is.True);
                Assert.That(CharacterHighlightGuardRegistry.IsSupportedMaterial(transparentA), Is.False);

                CharacterHighlightGuardRegistry.SetSupportedShaderNames(new[] { shaderA.name });
                Assert.That(CharacterHighlightGuardRegistry.HasShaderFilter, Is.True);
                Assert.That(CharacterHighlightGuardRegistry.IsSupportedMaterial(opaqueA), Is.True);
                Assert.That(CharacterHighlightGuardRegistry.IsSupportedMaterial(opaqueB), Is.False);

                CharacterHighlightGuardRegistry.ClearSupportedShaderNames();
                Assert.That(CharacterHighlightGuardRegistry.IsSupportedMaterial(opaqueB), Is.True);

                Assert.That(CharacterHighlightGuardRegistry.IsRestoreEffectivelyEnabled(true), Is.True);
                CharacterHighlightGuardRegistry.SessionRestoreEnabledOverride = false;
                Assert.That(CharacterHighlightGuardRegistry.IsRestoreEffectivelyEnabled(true), Is.False);

                CharacterHighlightGuardRegistry.Unregister(sr);
                Assert.That(CharacterHighlightGuardRegistry.RegisteredCount, Is.EqualTo(1));
                CharacterHighlightGuardRegistry.Unregister(sr);
                Assert.That(CharacterHighlightGuardRegistry.RegisteredCount, Is.EqualTo(0));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(opaqueA);
                Object.DestroyImmediate(transparentA);
                Object.DestroyImmediate(opaqueB);
            }
        }

        [Test]
        public void Binding_ReRegistersAfterResetPlayAndAllocatesZeroInSteadyState()
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.That(shader, Is.Not.Null);

            var go = new GameObject("HighlightGuardBindingTest");
            var tex = new Texture2D(4, 4);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 16f);
            var mat = new Material(shader) { renderQueue = (int)RenderQueue.AlphaTest };
            try
            {
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sprite;
                sr.sharedMaterial = mat;

                var binding = CharacterHighlightGuardBinding.Bind(sr);
                Assert.That(binding, Is.Not.Null);
                Assert.That(CharacterHighlightGuardRegistry.RegisteredCount, Is.EqualTo(1));

                int genBefore = CharacterHighlightGuardRegistry.Generation;
                CharacterHighlightGuardRegistry.ResetPlay();
                Assert.That(CharacterHighlightGuardRegistry.Generation, Is.Not.EqualTo(genBefore));
                Assert.That(CharacterHighlightGuardRegistry.RegisteredCount, Is.EqualTo(0));

                binding.Refresh();
                Assert.That(CharacterHighlightGuardRegistry.RegisteredCount, Is.EqualTo(1));

                for (int i = 0; i < 3; i++) binding.Refresh();
                Assert.That(() =>
                {
                    var probe = new byte[256];
                    GC.KeepAlive(probe);
                }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");
                Assert.That(() =>
                {
                    for (int i = 0; i < 100; i++) binding.Refresh();
                }, AllocIs.Not.AllocatingGCMemory(), "Steady-state binding refresh must allocate zero managed bytes.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(tex);
            }
        }
    }
}
