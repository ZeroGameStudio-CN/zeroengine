using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class BodyVisualBoundsCacheTests
    {
        private GameObject root;
        private Texture2D texture;
        private Sprite first, second;
        private SpriteRenderer renderer;
        [SetUp] public void Setup()
        {
            root = new GameObject("BodyBoundsCacheTest");
            texture = new Texture2D(16, 16);
            first = Sprite.Create(texture, new Rect(0, 0, 16, 16), new Vector2(.2f, .35f), 16, 0, SpriteMeshType.FullRect);
            second = Sprite.Create(texture, new Rect(0, 0, 16, 16), new Vector2(.7f, .15f), 24, 0, SpriteMeshType.FullRect);
            renderer = root.AddComponent<SpriteRenderer>(); renderer.sprite = first;
        }
        [TearDown] public void Cleanup()
        {
            Object.DestroyImmediate(root); Object.DestroyImmediate(first);
            Object.DestroyImmediate(second); Object.DestroyImmediate(texture);
        }
        private static void EqualBits(Vector3 expected, Vector3 actual)
        {
            Assert.That(BitConverter.ToInt32(BitConverter.GetBytes(actual.x), 0), Is.EqualTo(BitConverter.ToInt32(BitConverter.GetBytes(expected.x), 0)));
            Assert.That(BitConverter.ToInt32(BitConverter.GetBytes(actual.y), 0), Is.EqualTo(BitConverter.ToInt32(BitConverter.GetBytes(expected.y), 0)));
            Assert.That(BitConverter.ToInt32(BitConverter.GetBytes(actual.z), 0), Is.EqualTo(BitConverter.ToInt32(BitConverter.GetBytes(expected.z), 0)));
        }
        [Test] public void EligibleSprite_ReusesExactNativeCenterWithinOnePassOnly()
        {
            var cache = new BodyVisualBoundsCache(); cache.SetEligibility(_ => true);
            var expected = renderer.bounds.center;
            for (int i = 0; i < 8; i++) EqualBits(expected, cache.GetCenter(renderer));
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(1));
            cache.BeginPass(); EqualBits(renderer.bounds.center, cache.GetCenter(renderer));
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(1));
        }
        [Test] public void TransformSpriteFlipSizeAndLocalBoundsChanges_InvalidateImmediately()
        {
            var cache = new BodyVisualBoundsCache(); cache.SetEligibility(_ => true);
            cache.GetCenter(renderer); int reads = 1;
            Action[] changes = {
                () => root.transform.localPosition = new Vector3(3, 5, 1),
                () => root.transform.localRotation = Quaternion.Euler(0, 0, 39),
                () => root.transform.localScale = new Vector3(-2f, .6f, 1),
                () => renderer.flipX = !renderer.flipX,
                () => renderer.flipY = !renderer.flipY,
                () => renderer.sprite = second,
                () => renderer.drawMode = SpriteDrawMode.Sliced,
                () => renderer.size = new Vector2(3, 4),
                () => renderer.localBounds = new Bounds(new Vector3(.2f, .7f, 0), new Vector3(2, 3, .1f))
            };
            foreach (var change in changes)
            {
                change(); var actual = cache.GetCenter(renderer);
                var expected = renderer.bounds.center;
                EqualBits(expected, actual); reads++;
                Assert.That(cache.NativeReadsThisPass, Is.EqualTo(reads));
                EqualBits(expected, cache.GetCenter(renderer));
                Assert.That(cache.NativeReadsThisPass, Is.EqualTo(reads));
            }
        }
        [Test] public void DefaultAndLiveOptOut_PreserveCustomWorldBoundsOnEveryRead()
        {
            var cache = new BodyVisualBoundsCache();
            renderer.bounds = new Bounds(new Vector3(10, 20, 30), Vector3.one);
            EqualBits(renderer.bounds.center, cache.GetCenter(renderer));
            renderer.bounds = new Bounds(new Vector3(4, 5, 6), Vector3.one);
            EqualBits(renderer.bounds.center, cache.GetCenter(renderer));
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(2));
            bool eligible = true; renderer.ResetBounds(); cache.SetEligibility(_ => eligible);
            cache.GetCenter(renderer); eligible = false;
            renderer.bounds = new Bounds(new Vector3(7, 8, 9), Vector3.one);
            EqualBits(renderer.bounds.center, cache.GetCenter(renderer));
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(2));
        }
        [Test] public void DifferentRendererAndPolicyChange_CannotReuseAnotherInput()
        {
            var child = new GameObject("Other"); child.transform.SetParent(root.transform, false);
            var other = child.AddComponent<SpriteRenderer>(); other.sprite = second;
            var cache = new BodyVisualBoundsCache(); cache.SetEligibility(_ => true);
            cache.GetCenter(renderer); EqualBits(other.bounds.center, cache.GetCenter(other));
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(2));
            cache.SetEligibility(null); cache.GetCenter(other); cache.GetCenter(other);
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(2));
        }
        [Test] public void NonSpriteRenderer_NeverUsesTheSpriteCacheEvenWhenOptedIn()
        {
            var child = new GameObject("MeshBody"); child.transform.SetParent(root.transform, false);
            var body = child.AddComponent<MeshRenderer>();
            var cache = new BodyVisualBoundsCache(); cache.SetEligibility(_ => true);
            body.bounds = new Bounds(new Vector3(1, 2, 3), Vector3.one);
            EqualBits(body.bounds.center, cache.GetCenter(body));
            body.bounds = new Bounds(new Vector3(7, 8, 9), Vector3.one);
            EqualBits(body.bounds.center, cache.GetCenter(body));
            Assert.That(cache.NativeReadsThisPass, Is.EqualTo(2));
        }

        [Test]
        public void BodyVisualHost_DisposingLeaseWhileOriginInactive_ClearsWithoutCreatingReplacementVisual()
        {
            const string minimalBodyVisualShader = @"
Shader ""Hidden/ZeroEngine/Tests/MinimalBodyVisual""
{
    Properties
    {
        _BodyClock (""Clock"", Float) = 0
        _Mode (""Mode"", Float) = 0
        _Tint (""Tint"", Color) = (1,1,1,1)
        _Intensity (""Intensity"", Float) = 1
        _Opacity (""Opacity"", Float) = 1
        _MotionSpeed (""MotionSpeed"", Float) = 1
        _DripPeriod (""DripPeriod"", Float) = 1
        _BodyRetiring (""Retiring"", Float) = 0
    }
    SubShader
    {
        Pass { }
        Pass { }
    }
}";
            var shader = UnityEditor.ShaderUtil.CreateShaderAsset(minimalBodyVisualShader, false);
            Assert.That(shader, Is.Not.Null);
            var poseSource = root.AddComponent<RenderPoseSource>();
            poseSource.Configure(renderer);
            int sourceFactoryCalls = 0;
            var resources = new BodyVisualResources(shader, shader, shader);
            var host = new BodyVisualHost(
                root.transform,
                () => renderer,
                _ => { sourceFactoryCalls++; return poseSource; },
                () => 0f,
                resources);
            try
            {
                var firstSettings = BodyVisualSettings.For(BodyVisualKind.Bleeding);
                firstSettings.Intensity = 1f;
                firstSettings.IncludeWeapons = true;
                var secondSettings = BodyVisualSettings.For(BodyVisualKind.Bleeding);
                secondSettings.Intensity = 0.5f;
                secondSettings.IncludeWeapons = false;
                var firstLease = host.Play(firstSettings);
                var secondLease = host.Play(secondSettings);
                Assert.That(firstLease, Is.Not.Null);
                Assert.That(secondLease, Is.Not.Null);

                int callsBeforeDeactivate = sourceFactoryCalls;
                root.SetActive(false);

                // Disposing the higher-intensity lease while origin is inactive must NOT attempt to build
                // a replacement BodyVisual for secondLease (which would call SetParent on a deactivating parent).
                firstLease.Dispose();
                Assert.That(sourceFactoryCalls, Is.EqualTo(callsBeforeDeactivate));
                Assert.That(host.ActiveCount, Is.EqualTo(0));
                Assert.That(host.RenderedCount, Is.EqualTo(0));
                UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                host.Dispose();
                Object.DestroyImmediate(shader);
            }
        }

        [Test]
        public void BodyVisualHost_DisposingInactiveLease_IsolatesSiblingEndedExceptionAndCompletesCleanup()
        {
            const string minimalBodyVisualShader = @"
Shader ""Hidden/ZeroEngine/Tests/MinimalBodyVisualExceptionIsolation""
{
    Properties
    {
        _BodyClock (""Clock"", Float) = 0
        _Mode (""Mode"", Float) = 0
        _Tint (""Tint"", Color) = (1,1,1,1)
        _Intensity (""Intensity"", Float) = 1
        _Opacity (""Opacity"", Float) = 1
        _MotionSpeed (""MotionSpeed"", Float) = 1
        _DripPeriod (""DripPeriod"", Float) = 1
        _BodyRetiring (""Retiring"", Float) = 0
    }
    SubShader
    {
        Pass { }
        Pass { }
    }
}";
            var shader = UnityEditor.ShaderUtil.CreateShaderAsset(minimalBodyVisualShader, false);
            Assert.That(shader, Is.Not.Null);
            var poseSource = root.AddComponent<RenderPoseSource>();
            poseSource.Configure(renderer);
            var resources = new BodyVisualResources(shader, shader, shader);
            var host = new BodyVisualHost(root.transform, () => renderer, _ => poseSource, () => 0f, resources);
            try
            {
                bool resourceReleased = false;
                bool firstEnded = false;
                bool thirdEnded = false;

                var s1 = BodyVisualSettings.For(BodyVisualKind.Bleeding);
                s1.Intensity = 1f;
                var s2 = BodyVisualSettings.For(BodyVisualKind.Bleeding);
                s2.Intensity = 0.7f;
                var s3 = BodyVisualSettings.For(BodyVisualKind.Frozen);
                s3.Intensity = 0.5f;

                var first = host.Play(s1, retainResources: () => () => resourceReleased = true);
                var second = host.Play(s2);
                var third = host.Play(s3);
                Assert.That(first, Is.Not.Null);
                Assert.That(second, Is.Not.Null);
                Assert.That(third, Is.Not.Null);

                first.Ended += () => firstEnded = true;
                second.Ended += () => throw new System.InvalidOperationException("sibling ended boom");
                third.Ended += () => thirdEnded = true;

                root.SetActive(false);

                Assert.Throws<System.InvalidOperationException>(() => first.Dispose());
                Assert.That(firstEnded, Is.True);
                Assert.That(thirdEnded, Is.True);
                Assert.That(resourceReleased, Is.True);
                Assert.That(host.ActiveCount, Is.EqualTo(0));
                Assert.That(host.RenderedCount, Is.EqualTo(0));
            }
            finally
            {
                host.Dispose();
                Object.DestroyImmediate(shader);
            }
        }
    }

}
