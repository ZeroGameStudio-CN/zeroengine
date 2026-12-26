using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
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

        [Test]
        public void BodyVisibleBounds_ResolveLayoutFormat_CachesAcrossRepeatedReads()
        {
            BodyVisibleBounds.ResetStaticCacheForTest();
            Assert.That(BodyVisibleBounds.LayoutFormatQueryCountForTest, Is.EqualTo(0));
            var first = BodyVisibleBounds.ResolveLayoutFormat();
            Assert.That(BodyVisibleBounds.LayoutFormatQueryCountForTest, Is.EqualTo(1));

            // Positive control: prove Unity's native GC allocation constraint actively detects managed allocations.
            Assert.That(() =>
            {
                var probe = new byte[128];
                GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(),
                "Unity GC allocation constraint must actively detect known managed allocations.");

            bool allEqual = true;
            Assert.That(() =>
            {
                for (int i = 0; i < 64; i++)
                    if (BodyVisibleBounds.ResolveLayoutFormat() != first) allEqual = false;
            }, AllocIs.Not.AllocatingGCMemory(),
                "Cached BodyVisibleBounds.ResolveLayoutFormat must allocate 0 managed bytes.");

            Assert.That(allEqual, Is.True);
            Assert.That(BodyVisibleBounds.LayoutFormatQueryCountForTest, Is.EqualTo(1),
                "Repeated ResolveLayoutFormat reads on the same graphics device must hit the static cache without re-querying SystemInfo.");

            // Reset invalidates the cache so count drops to 0 and the next read re-queries SystemInfo exactly once.
            BodyVisibleBounds.ResetStaticCacheForTest();
            Assert.That(BodyVisibleBounds.LayoutFormatQueryCountForTest, Is.EqualTo(0),
                "ResetStaticCacheForTest must reset the query counter to 0 before re-querying.");
            Assert.That(BodyVisibleBounds.ResolveLayoutFormat(), Is.EqualTo(first));
            Assert.That(BodyVisibleBounds.LayoutFormatQueryCountForTest, Is.EqualTo(1));
        }

        [Test]
        public void RenderPoseSnapshot_ReadableMeshCapture_ReusesPooledMeshAndPreservesMultiSubmeshData()
        {
            var meshGo = new GameObject("MeshPoseSource");
            meshGo.transform.SetParent(root.transform, false);
            var mf = meshGo.AddComponent<MeshFilter>();
            var mr = meshGo.AddComponent<MeshRenderer>();
            var srcMesh = new Mesh { name = "LiveSpineLikeMesh" };
            var mat0 = new Material(Shader.Find("Sprites/Default")) { mainTexture = texture };
            var mat1 = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
            using var snapshot = new RenderPoseSnapshot();
            try
            {
                srcMesh.vertices = new[]
                {
                    new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f),
                    new Vector3(2f, 0f, 0f), new Vector3(3f, 0f, 0f), new Vector3(2f, 1f, 0f),
                };
                srcMesh.normals = new[]
                {
                    Vector3.back, Vector3.back, Vector3.back,
                    Vector3.back, Vector3.back, Vector3.back,
                };
                srcMesh.uv = new[]
                {
                    new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f),
                    new Vector2(0.25f, 0.25f), new Vector2(0.75f, 0.25f), new Vector2(0.25f, 0.75f),
                };
                srcMesh.colors32 = new[]
                {
                    new Color32(255, 10, 20, 255), new Color32(20, 255, 30, 255), new Color32(30, 40, 255, 255),
                    new Color32(100, 110, 120, 200), new Color32(130, 140, 150, 200), new Color32(160, 170, 180, 200),
                };
                srcMesh.subMeshCount = 2;
                srcMesh.SetTriangles(new[] { 0, 1, 2 }, 0);
                srcMesh.SetTriangles(new[] { 3, 4, 5 }, 1);
                srcMesh.RecalculateBounds();
                mf.sharedMesh = srcMesh;
                mr.sharedMaterials = new[] { mat0, mat1 };

                Assert.That(snapshot.TryCapture(mr, root.transform), Is.True);
                Assert.That(snapshot.Layers.Count, Is.EqualTo(1));
                var firstMesh = snapshot.Layers[0].Mesh;
                var firstTextures = snapshot.Layers[0].Textures;
                Assert.That(firstMesh, Is.Not.Null);
                Assert.That(firstMesh, Is.Not.SameAs(srcMesh));
                Assert.That(firstMesh.vertexCount, Is.EqualTo(6));
                Assert.That(firstMesh.subMeshCount, Is.EqualTo(2));
                Assert.That(firstMesh.GetTriangles(0), Is.EqualTo(new[] { 0, 1, 2 }));
                Assert.That(firstMesh.GetTriangles(1), Is.EqualTo(new[] { 3, 4, 5 }));
                Assert.That(firstMesh.colors32[0], Is.EqualTo(new Color32(255, 10, 20, 255)));
                Assert.That(firstTextures.Count, Is.EqualTo(2));
                Assert.That(firstTextures[0], Is.SameAs(texture));
                Assert.That(firstTextures[1], Is.SameAs(Texture2D.whiteTexture));

                // Mutate live source mesh BEFORE Clear -> snapshot must remain independent!
                var verts = srcMesh.vertices;
                verts[0] = new Vector3(0.5f, 0.25f, 0f);
                srcMesh.vertices = verts;
                srcMesh.RecalculateBounds();
                Assert.That(firstMesh.vertices[0], Is.EqualTo(Vector3.zero),
                    "Mutating live source mesh must not alter already-captured snapshot geometry.");

                snapshot.Clear();
                Assert.That(snapshot.TryCapture(mr, root.transform), Is.True);
                var secondMesh = snapshot.Layers[0].Mesh;
                Assert.That(secondMesh, Is.SameAs(firstMesh),
                    "Reusable RenderPoseSnapshot must recycle its pooled Mesh across Clear/TryCapture frames.");
                Assert.That(snapshot.Layers[0].Textures, Is.SameAs(firstTextures),
                    "Reusable RenderPoseSnapshot must recycle its pooled Texture[] across Clear/TryCapture frames.");
                Assert.That(secondMesh.vertices[0], Is.EqualTo(new Vector3(0.5f, 0.25f, 0f)));

                // Use a fresh RenderPoseSnapshot (no pre-existing length-2 entry!) to prove full-pool LRU eviction works
                // both for homogeneous saturation (16x len-1 -> len-2) and mixed-size order preservation (len-1, 14x len-2, len-3).
                var singleSubmesh = new Mesh { name = "SingleSubmesh" };
                var threeSubmesh = new Mesh { name = "ThreeSubmesh" };
                var fourSubmesh = new Mesh { name = "FourSubmesh" };
                var zeroSubmesh = new Mesh { name = "ZeroSubmeshWithVertices" };
                var nonReadableMesh = new Mesh { name = "NonReadableMesh" };
                var mat2 = new Material(Shader.Find("Sprites/Default")) { mainTexture = texture };
                var mat3 = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
                using var saturatedSnapshot = new RenderPoseSnapshot();
                using var mixedOrderSnapshot = new RenderPoseSnapshot();
                try
                {
                    singleSubmesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                    singleSubmesh.triangles = new[] { 0, 1, 2 };
                    threeSubmesh.vertices = singleSubmesh.vertices;
                    threeSubmesh.subMeshCount = 3;
                    for (int s = 0; s < 3; s++) threeSubmesh.SetTriangles(new[] { 0, 1, 2 }, s);
                    fourSubmesh.vertices = singleSubmesh.vertices;
                    fourSubmesh.subMeshCount = 4;
                    for (int s = 0; s < 4; s++) fourSubmesh.SetTriangles(new[] { 0, 1, 2 }, s);

                    // 1) Pure homogeneous 16x length-1 saturation -> switch to length-2 must evict oldest and reuse length-2.
                    mf.sharedMesh = singleSubmesh;
                    mr.sharedMaterials = new[] { mat0 };
                    for (int i = 0; i < 16; i++)
                        Assert.That(saturatedSnapshot.TryCapture(mr, root.transform), Is.True);
                    saturatedSnapshot.Clear();

                    mf.sharedMesh = srcMesh;
                    mr.sharedMaterials = new[] { mat0, mat1 };
                    Assert.That(saturatedSnapshot.TryCapture(mr, root.transform), Is.True);
                    var switchedTexArr = saturatedSnapshot.Layers[0].Textures;
                    saturatedSnapshot.Clear();
                    Assert.That(saturatedSnapshot.TryCapture(mr, root.transform), Is.True);
                    Assert.That(saturatedSnapshot.Layers[0].Textures, Is.SameAs(switchedTexArr),
                        "Fresh full-pool texture array cache must evict oldest stale-length entry so new layout is reused.");

                    // 2) Mixed-size LRU order: fill pool with [len-1, 14x len-2, len-3], then rent len-1 + len-4 -> Clear -> len-3 must still be cached!
                    mf.sharedMesh = singleSubmesh; mr.sharedMaterials = new[] { mat0 };
                    Assert.That(mixedOrderSnapshot.TryCapture(mr, root.transform), Is.True);
                    mf.sharedMesh = srcMesh; mr.sharedMaterials = new[] { mat0, mat1 };
                    for (int i = 0; i < 14; i++)
                        Assert.That(mixedOrderSnapshot.TryCapture(mr, root.transform), Is.True);
                    mf.sharedMesh = threeSubmesh; mr.sharedMaterials = new[] { mat0, mat1, mat2 };
                    Assert.That(mixedOrderSnapshot.TryCapture(mr, root.transform), Is.True);
                    var keptLen3 = mixedOrderSnapshot.Layers[15].Textures;
                    mixedOrderSnapshot.Clear();

                    mf.sharedMesh = singleSubmesh; mr.sharedMaterials = new[] { mat0 };
                    Assert.That(mixedOrderSnapshot.TryCapture(mr, root.transform), Is.True);
                    mf.sharedMesh = fourSubmesh; mr.sharedMaterials = new[] { mat0, mat1, mat2, mat3 };
                    Assert.That(mixedOrderSnapshot.TryCapture(mr, root.transform), Is.True);
                    mixedOrderSnapshot.Clear();

                    mf.sharedMesh = threeSubmesh; mr.sharedMaterials = new[] { mat0, mat1, mat2 };
                    Assert.That(mixedOrderSnapshot.TryCapture(mr, root.transform), Is.True);
                    Assert.That(mixedOrderSnapshot.Layers[0].Textures, Is.SameAs(keptLen3),
                        "RentTextureArray must preserve strict FIFO/LRU order (RemoveAt, not swap-remove) so recent len-3 is not evicted.");

                    // 3) Readable mesh with vertices > 0 and subMeshCount == 0 must preserve vertex data via Instantiate fallback.
                    zeroSubmesh.vertices = new[] { new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f), new Vector3(7f, 8f, 9f) };
                    zeroSubmesh.subMeshCount = 0;
                    mf.sharedMesh = zeroSubmesh;
                    mr.sharedMaterials = new[] { mat0 };
                    snapshot.Clear();
                    Assert.That(snapshot.TryCapture(mr, root.transform), Is.True);
                    Assert.That(snapshot.Layers[0].Mesh.vertexCount, Is.EqualTo(3));

                    // 4) Non-readable mesh fallback must destroy its clone on Clear() instead of poisoning the reusable pool.
                    nonReadableMesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                    nonReadableMesh.triangles = new[] { 0, 1, 2 };
                    nonReadableMesh.UploadMeshData(markNoLongerReadable: true);
                    Assert.That(nonReadableMesh.isReadable, Is.False);

                    snapshot.Clear();
                    mf.sharedMesh = nonReadableMesh;
                    Assert.That(snapshot.TryCapture(mr, root.transform), Is.True);
                    var nonReadableClone = snapshot.Layers[0].Mesh;
                    Assert.That(nonReadableClone, Is.Not.SameAs(firstMesh));
                    Assert.That(nonReadableClone.isReadable, Is.False);

                    snapshot.Clear();
                    Assert.That(nonReadableClone == null, Is.True,
                        "Non-readable fallback mesh must be destroyed on Clear() instead of recycled into meshPool.");
                    mf.sharedMesh = srcMesh;
                    mr.sharedMaterials = new[] { mat0, mat1 };
                    Assert.That(snapshot.TryCapture(mr, root.transform), Is.True);
                    Assert.That(snapshot.Layers[0].Mesh.isReadable, Is.True);
                }
                finally
                {
                    Object.DestroyImmediate(singleSubmesh);
                    Object.DestroyImmediate(threeSubmesh);
                    Object.DestroyImmediate(fourSubmesh);
                    Object.DestroyImmediate(zeroSubmesh);
                    Object.DestroyImmediate(nonReadableMesh);
                    Object.DestroyImmediate(mat2);
                    Object.DestroyImmediate(mat3);
                }
            }
            finally
            {
                Object.DestroyImmediate(srcMesh);
                Object.DestroyImmediate(mat0);
                Object.DestroyImmediate(mat1);
                Object.DestroyImmediate(meshGo);
            }
        }
    }

}
