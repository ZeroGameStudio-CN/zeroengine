using NUnit.Framework;
using TMPro;
using UnityEngine;
using ZeroEngine.GameFeel;
using ZeroEngine.Testing.Allocations;

namespace ZeroEngine.FloatingText.Tests
{
    [TestFixture]
    public sealed class FloatingTextAllocationTests
    {
        private sealed class NullDrawTarget : IFloatingTextDrawTarget
        {
            public int DrawCalls;

            public bool Draw(FloatingTextStyle style, FloatingTextGeometry.SubMesh subMesh, in Matrix4x4 localToWorld,
                float alpha, float uv1YScale = 1f)
            {
                DrawCalls++;
                return true;
            }
        }

        private TMP_FontAsset font;
        private FloatingTextStyle style;
        private GameObject cameraObject;
        private Camera camera;
        private FloatingTextRenderer renderer;

        [SetUp]
        public void SetUp()
        {
            font = TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
            font.hideFlags = HideFlags.HideAndDontSave;
            style = ScriptableObject.CreateInstance<FloatingTextStyle>();
            style.hideFlags = HideFlags.HideAndDontSave;
            style.Font = font;
            style.Lifetime = 10f;
            style.ShortenNumbers = true;
            style.ShortenThreshold = 1000d;
            style.ShortenDecimals = 1;
            cameraObject = new GameObject("FloatingTextAllocCamera") { hideFlags = HideFlags.HideAndDontSave };
            camera = cameraObject.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 5f;
            camera.transform.position = new Vector3(0f, 0f, -10f);
            renderer = new FloatingTextRenderer(8, 128) { Camera = camera };
            renderer.EnsureCapacity(64, prewarmGeometry: true);
            renderer.SetClock(0d, 0d);
        }

        [TearDown]
        public void TearDown()
        {
            renderer?.Dispose();
            if (cameraObject) Object.DestroyImmediate(cameraObject);
            if (style) Object.DestroyImmediate(style);
            if (font) Object.DestroyImmediate(font);
        }

        [Test]
        public void FixedContentAnimationAndSampling_AllocateZero()
        {
            var handles = new FloatingTextHandle[16];
            for (int i = 0; i < handles.Length; i++)
            {
                Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, new Vector3(i * 0.25f, 0f, 0f)), 1234 + i, out handles[i]), Is.True);
            }

            Assert.That(renderer.CapacityGrowths, Is.Zero, "EnsureCapacity must prevent runtime capacity growth.");

            var target = new NullDrawTarget();
            double clock = 0.1d;
            AllocationAssert.Zero(() =>
            {
                for (int frame = 0; frame < 32; frame++)
                {
                    clock += 0.016d;
                    renderer.SetClock(clock, clock);
                    for (int i = 0; i < handles.Length; i++)
                        renderer.TrySample(handles[i], out _);
                    renderer.Draw(target);
                }
            }, operations: 32, warmupIterations: 4, message: "FloatingText fixed-content TrySample + Draw must allocate 0 B.");

            Assert.That(target.DrawCalls, Is.GreaterThan(0));
        }

        [Test]
        public void UnchangedHashShortenedMerge_SkipsTmpRebuildAndAllocatesZero()
        {
            // 1,200,000 formats as "1.2M"; small increments stay "1.2M" and must skip TMP rebuild at 0 B.
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1_200_000d, out var handle), Is.True);
            long buildsBefore = renderer.GeometryBuilds;
            long skipsBefore = renderer.GeometryHashSkips;

            double value = 1_200_000d;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 64; i++)
                {
                    value += 1d;
                    renderer.TryUpdateNumber(handle, value, pulse: false);
                }
            }, operations: 64, warmupIterations: 4, message: "FloatingText unchanged-hash shortened merge must allocate 0 B.");

            Assert.That(renderer.GeometryBuilds, Is.EqualTo(buildsBefore), "Shortened text remained '1.2M' so TMP rebuild must be skipped.");
            Assert.That(renderer.GeometryHashSkips, Is.GreaterThanOrEqualTo(skipsBefore + 64));
        }
    }
}
