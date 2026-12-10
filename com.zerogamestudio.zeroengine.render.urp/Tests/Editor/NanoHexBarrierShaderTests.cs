using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class NanoHexBarrierShaderTests
    {
        private GameObject host;
        private SpriteRenderer targetRenderer;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("UrpBarrierHost");
            targetRenderer = host.AddComponent<SpriteRenderer>();
        }

        [TearDown]
        public void TearDown()
        {
            if (host) Object.DestroyImmediate(host);
            NanoHexBarrierVisual.ResetSharedResources();
        }

        [Test]
        public void LoadNanoHexBarrier_ResolvesSupportedErrorFreeUrpShader_AndDrivesBarrierVisual()
        {
            var shader = BodyVisualResourcesLoader.LoadNanoHexBarrier();
            Assert.That(shader, Is.Not.Null, "NanoHexBarrier shader must load from URP Resources.");
            Assert.That(shader.isSupported && !ShaderUtil.ShaderHasError(shader), Is.True,
                "NanoHexBarrier shader must compile without errors.");

            var visual = NanoHexBarrierVisual.Show(
                host: host,
                targetRenderer: targetRenderer,
                tint: NanoHexBarrierVisual.DefaultTint,
                rimTint: NanoHexBarrierVisual.DefaultRimTint,
                clockProvider: () => 2.5f);

            Assert.That(visual, Is.Not.Null);
            Assert.That(visual.IsActive, Is.True);
            Assert.That(visual.FrontRenderer.sharedMaterial.shader, Is.EqualTo(shader));
            Assert.That(visual.BackRenderer.sharedMaterial.shader, Is.EqualTo(shader));
        }
    }
}
