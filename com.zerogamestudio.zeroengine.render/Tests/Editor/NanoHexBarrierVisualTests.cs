using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Render.Tests
{
    public sealed class NanoHexBarrierVisualTests
    {
        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int RimTintId = Shader.PropertyToID("_RimTint");
        private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        private static readonly int ClockId = Shader.PropertyToID("_Clock");
        private static readonly int HitClockId = Shader.PropertyToID("_HitClock");
        private static readonly int HitDirId = Shader.PropertyToID("_HitDir");
        private static readonly int DepthLayerId = Shader.PropertyToID("_DepthLayer");

        private GameObject host;
        private SpriteRenderer targetRenderer;
        private Shader testShader;

        [SetUp]
        public void SetUp()
        {
            host = new GameObject("BarrierHost");
            host.transform.localScale = new Vector3(-2f, 2f, 1f);
            targetRenderer = host.AddComponent<SpriteRenderer>();
            targetRenderer.sortingOrder = 10;
            testShader = Shader.Find("Sprites/Default") ?? Shader.Find("Hidden/Internal-Colored");
            Assert.That(testShader, Is.Not.Null, "A built-in Unity test shader must be available.");
        }

        [TearDown]
        public void TearDown()
        {
            if (host) Object.DestroyImmediate(host);
            NanoHexBarrierVisual.ResetSharedResources();
        }

        [Test]
        public void NanoHexBarrierVisual_IsCoreRenderOwned_WithoutUrpOrEditorDependency()
        {
            var assembly = typeof(NanoHexBarrierVisual).Assembly;
            Assert.That(assembly.GetName().Name, Is.EqualTo("ZeroEngine.Render"));
            Assert.That(assembly.GetReferencedAssemblies().Select(a => a.Name),
                Does.Not.Contain("ZeroEngine.Render.Urp").And.Not.Contain("UnityEditor"));
        }

        [Test]
        public void Show_CreatesDepthSortedFrontAndBackQuads_WithExpectedPropertyBlock()
        {
            float clock = 1.25f;
            var tint = new Color(0.75f, 0.10f, 0.12f, 0.90f);
            var rimTint = new Color(0.95f, 0.25f, 0.18f, 1.00f);

            var visual = NanoHexBarrierVisual.Show(
                host: host,
                targetRenderer: targetRenderer,
                tint: tint,
                rimTint: rimTint,
                pixelsPerUnit: 16f,
                opacity: 0.85f,
                centerProvider: () => new Vector3(3f, 4f, 99f),
                sizeProvider: () => new Vector2(1f, 2f),
                clockProvider: () => clock,
                shader: testShader);

            Assert.That(visual, Is.Not.Null);
            Assert.That(visual.IsActive, Is.True);
            Assert.That(visual.BackRenderer, Is.Not.Null);
            Assert.That(visual.FrontRenderer, Is.Not.Null);
            Assert.That(visual.BackRenderer.sortingOrder, Is.EqualTo(9));
            Assert.That(visual.FrontRenderer.sortingOrder, Is.EqualTo(13));

            var backBlock = new MaterialPropertyBlock();
            var frontBlock = new MaterialPropertyBlock();
            visual.BackRenderer.GetPropertyBlock(backBlock);
            visual.FrontRenderer.GetPropertyBlock(frontBlock);

            Assert.That(backBlock.GetFloat(DepthLayerId), Is.EqualTo(-1f).Within(0.001f));
            Assert.That(frontBlock.GetFloat(DepthLayerId), Is.EqualTo(1f).Within(0.001f));
            AssertColorClose(frontBlock.GetColor(TintId), tint);
            AssertColorClose(frontBlock.GetColor(RimTintId), rimTint);
            Assert.That(frontBlock.GetFloat(OpacityId), Is.EqualTo(0.85f).Within(0.001f));
            Assert.That(frontBlock.GetFloat(ClockId), Is.EqualTo(1.25f).Within(0.001f));
            Assert.That(visual.FrontRenderer.transform.position.z, Is.EqualTo(targetRenderer.transform.position.z).Within(0.001f));
        }

        private static void AssertColorClose(Color actual, Color expected, float tolerance = 0.001f)
        {
            Assert.That(actual.r, Is.EqualTo(expected.r).Within(tolerance));
            Assert.That(actual.g, Is.EqualTo(expected.g).Within(tolerance));
            Assert.That(actual.b, Is.EqualTo(expected.b).Within(tolerance));
            Assert.That(actual.a, Is.EqualTo(expected.a).Within(tolerance));
        }

        [Test]
        public void TriggerHit_UpdatesHitClockAndDirection_FromSuppliedClock()
        {
            float clock = 4.5f;
            var visual = NanoHexBarrierVisual.Show(
                host: host,
                targetRenderer: targetRenderer,
                tint: NanoHexBarrierVisual.DefaultTint,
                rimTint: NanoHexBarrierVisual.DefaultRimTint,
                clockProvider: () => clock,
                shader: testShader);

            Assert.That(visual, Is.Not.Null);
            clock = 6.75f;
            visual.TriggerHit(-3);

            Assert.That(visual.LastHitClock, Is.EqualTo(6.75f).Within(0.001f));
            Assert.That(visual.LastHitDir, Is.EqualTo(-1f).Within(0.001f));

            var frontBlock = new MaterialPropertyBlock();
            visual.FrontRenderer.GetPropertyBlock(frontBlock);
            Assert.That(frontBlock.GetFloat(HitClockId), Is.EqualTo(6.75f).Within(0.001f));
            Assert.That(frontBlock.GetFloat(HitDirId), Is.EqualTo(-1f).Within(0.001f));
        }

        [Test]
        public void HideAndInvalidInputs_AreHandledSafely()
        {
            Assert.That(NanoHexBarrierVisual.Show(null, targetRenderer, Color.white, Color.white, shader: testShader), Is.Null);
            Assert.That(NanoHexBarrierVisual.Show(host, null, Color.white, Color.white, shader: testShader), Is.Null);

            host.SetActive(false);
            Assert.That(NanoHexBarrierVisual.Show(host, targetRenderer, Color.white, Color.white, shader: testShader), Is.Null);
            host.SetActive(true);

            var visual = NanoHexBarrierVisual.Show(
                host: host,
                targetRenderer: targetRenderer,
                tint: Color.white,
                rimTint: Color.white,
                pixelsPerUnit: float.NaN,
                opacity: float.PositiveInfinity,
                centerProvider: () => new Vector3(float.NaN, 1f, 0f),
                sizeProvider: () => new Vector2(float.NaN, -1f),
                clockProvider: () => float.NaN,
                shader: testShader);

            Assert.That(visual, Is.Not.Null);
            Assert.That(visual.IsActive, Is.True);

            var block = new MaterialPropertyBlock();
            visual.FrontRenderer.GetPropertyBlock(block);
            Assert.That(block.GetFloat(OpacityId), Is.EqualTo(1f).Within(0.001f));
            Assert.That(block.GetFloat(ClockId), Is.EqualTo(0f).Within(0.001f));

            visual.Hide();
            Assert.That(visual.IsActive, Is.False);
            Assert.That(visual.FrontRenderer.gameObject.activeSelf, Is.False);
            Assert.That(visual.BackRenderer.gameObject.activeSelf, Is.False);
        }
    }
}
