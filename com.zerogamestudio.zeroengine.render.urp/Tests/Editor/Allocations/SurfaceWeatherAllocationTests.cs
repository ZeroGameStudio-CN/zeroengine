using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Render.Urp.Weather;
using ZeroEngine.Render.Weather;
using ZeroEngine.Testing.Allocations;

namespace ZeroEngine.Render.Tests
{
    [TestFixture]
    public sealed class SurfaceWeatherAllocationTests
    {
        private SurfaceWeatherSceneProfileSO profile;
        private Material transparentLit;
        private Material transparentUnlit;

        [SetUp]
        public void SetUp()
        {
            profile = ScriptableObject.CreateInstance<SurfaceWeatherSceneProfileSO>();
            profile.hideFlags = HideFlags.HideAndDontSave;

            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
            Shader unlitShader = Shader.Find("Sprites/Default") ?? litShader;

            transparentLit = new Material(litShader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3000 };
            transparentUnlit = new Material(unlitShader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3000 };
        }

        [TearDown]
        public void TearDown()
        {
            if (transparentLit) Object.DestroyImmediate(transparentLit);
            if (transparentUnlit) Object.DestroyImmediate(transparentUnlit);
            if (profile) Object.DestroyImmediate(profile);
        }

        [Test]
        public void CanOcclude_OnTransparentMaterials_CachesShaderClassificationAndAllocatesZero()
        {
            // Warm shader classification cache once.
            bool litOccludes = profile.CanOcclude(transparentLit);
            bool unlitOccludes = profile.CanOcclude(transparentUnlit);

            int trues = 0;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 128; i++)
                {
                    if (profile.CanOcclude(transparentLit)) trues++;
                    if (profile.CanOcclude(transparentUnlit)) trues++;
                }
            }, operations: 256, warmupIterations: 4, message: "SurfaceWeatherSceneProfileSO.CanOcclude must not allocate shader.name strings.");

            int expected = 5 * ((litOccludes ? 128 : 0) + (unlitOccludes ? 128 : 0));
            Assert.That(trues, Is.EqualTo(expected));

            // Dynamic renderQueue mutation must still be observed live (not cached away).
            transparentUnlit.renderQueue = 2000;
            Assert.That(profile.CanOcclude(transparentUnlit), Is.True);
        }

        [Test]
        public void ExposureFrameStaticSample_MatchesInstanceSampleAndAllocatesZero()
        {
            var bounds = new Bounds(Vector3.zero, new Vector3(10f, 10f, 10f));
            var projection = new SurfaceWeatherProjection(bounds, Vector3.up, 32, 0.04f);
            var depths = new float[32 * 32];
            for (int i = 0; i < depths.Length; i++) depths[i] = 1f;
            var frame = new SurfaceWeatherExposureFrame(projection, depths);

            Vector3 samplePos = new Vector3(0.5f, 2f, -0.5f);
            Assert.That(
                SurfaceWeatherExposureFrame.Sample(in projection, depths, samplePos),
                Is.EqualTo(frame.Sample(samplePos)).Within(1e-6f));

            float acc = 0f;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 256; i++)
                    acc += SurfaceWeatherExposureFrame.Sample(in projection, depths, samplePos);
            }, operations: 256, warmupIterations: 4, message: "SurfaceWeatherExposureFrame.Sample must allocate 0 B.");

            Assert.That(acc, Is.GreaterThan(0f));
        }
    }
}
