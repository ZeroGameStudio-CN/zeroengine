using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class BodyVisualSamplerTests
    {
        [Test]
        public void FragmentProbes_ShareSurfaceSelectionAndRespectDistinctWallCutoffs()
        {
            var box = new GameObject("Fragment probe surface") { layer = 30, hideFlags = HideFlags.HideAndDontSave };
            try
            {
                box.transform.position = new Vector3(100, 1, 2);
                box.AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                const int mask = 1 << 30;
                var origin = box.transform.position + Vector3.up;
                Assert.IsTrue(IceShellFragments.CreatePhysics3DFloorProbe(mask)(origin, out var ice));
                Assert.IsTrue(BleedWorldDrops.CreatePhysics3DFloorProbe(mask)(origin, out var drop));
                Assert.AreEqual(ice.Point, drop.Point);
                Assert.AreEqual(1.5f, ice.Point.y, .0001f);
                origin = box.transform.position - Vector3.right * .504f;
                Assert.IsTrue(BleedWorldDrops.CreatePhysics3DWallProbe(mask)(origin, Vector3.right, .008f, out _));
                var wall = IceShellFragments.CreatePhysics3DWallProbe(mask);
                Assert.IsFalse(wall(origin, Vector3.right, .008f, out _));
                Assert.IsTrue(wall(origin, Vector3.right, .02f, out _));
            }
            finally { Object.DestroyImmediate(box); }
        }

        [TestCase(19)]
        [TestCase(43)]
        public void TiltedSharedEdgesAndRotatedUvsMatchTheOrderedPointTest(int seed)
        {
            float[] xs = Enumerable.Range(0, 57).Select(i => (i - 19) * .125f).ToArray();
            float[] ys = Enumerable.Range(0, 41).Select(i => (i - 15) * .125f).ToArray();
            var random = new System.Random(seed);
            var vertices = new Vector2[96];
            var uvs = new Vector2[vertices.Length];
            var triangles = new ushort[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = new Vector2(random.Next(-16, 32) * .125f, random.Next(-16, 24) * .125f);
                uvs[i] = new Vector2(random.Next(0, 256) / 255f, random.Next(0, 256) / 255f);
                triangles[i] = (ushort)i;
            }

            // Two oppositely wound triangles cover the same places but map to different UVs.
            vertices[0] = vertices[3] = new Vector2(-1, -1);
            vertices[1] = vertices[5] = new Vector2(2, -.5f);
            vertices[2] = vertices[4] = new Vector2(-.5f, 2);
            uvs[0] = new Vector2(.6f, .1f);
            uvs[1] = new Vector2(.6f, .8f);
            uvs[2] = new Vector2(.2f, .1f);

            // A nearly degenerate triangle tests the legacy threshold on either side of a tile edge.
            vertices[6] = new Vector2(2f, 0f);
            vertices[7] = new Vector2(3.5f, 1f);
            vertices[8] = new Vector2(5f, 2.000001f);

            var result = new Vector2[xs.Length * ys.Length];
            var covered = new bool[result.Length];
            var rasterize = typeof(BodyVisualSampler).GetMethod("RasterizeUvs", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(rasterize, Is.Not.Null);
            rasterize.Invoke(null, new object[] { vertices, uvs, triangles, xs, ys, result, covered });

            for (int y = 0; y < ys.Length; y++)
            {
                for (int x = 0; x < xs.Length; x++)
                {
                    int index = y * xs.Length + x;
                    bool expected = ReferenceUv(new Vector2(xs[x], ys[y]), vertices, uvs, triangles, out Vector2 uv);
                    Assert.That(covered[index], Is.EqualTo(expected), $"Coverage at {x}, {y}");
                    if (!expected) continue;
                    Assert.That(BitConverter.SingleToInt32Bits(result[index].x), Is.EqualTo(BitConverter.SingleToInt32Bits(uv.x)));
                    Assert.That(BitConverter.SingleToInt32Bits(result[index].y), Is.EqualTo(BitConverter.SingleToInt32Bits(uv.y)));
                }
            }
        }

        [Test]
        public void SpriteSamplesKeepScanOrderAndDoNotLeakPooledCoverage()
        {
            var texture = new Texture2D(12, 10, TextureFormat.RGBA32, false);
            Sprite sprite = null;
            Sprite empty = null;
            try
            {
                texture.SetPixels(new Color[120]);
                texture.SetPixel(2, 2, Color.red);
                texture.SetPixel(9, 2, Color.green);
                texture.SetPixel(5, 7, Color.blue);
                texture.Apply();
                sprite = Sprite.Create(texture, new Rect(1, 1, 10, 8), new Vector2(.25f, .75f), 8f, 0,
                    SpriteMeshType.FullRect);
                empty = Sprite.Create(texture, new Rect(0, 0, 1, 1), Vector2.zero, 1, 0, SpriteMeshType.FullRect);
                bool readNested = false;
                Color[] colors = BodyVisualSampler.ReadSprite(sprite, sample =>
                {
                    if (!readNested)
                    {
                        readNested = true;
                        Assert.That(BodyVisualSampler.ReadSprite(empty), Is.Empty);
                    }
                    return sample.color;
                });
                Assert.That(colors, Is.EqualTo(new[] { Color.red, Color.green, Color.blue }));
                Assert.That(BodyVisualSampler.ReadSprite(empty), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(empty);
                Object.DestroyImmediate(texture);
            }
        }

        private static bool ReferenceUv(Vector2 sample, Vector2[] vertices, Vector2[] uvs,
            ushort[] triangles, out Vector2 result)
        {
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                Vector2 ab = vertices[b] - vertices[a], ac = vertices[c] - vertices[a];
                float denominator = Cross(ab, ac);
                if (Mathf.Abs(denominator) < .0000001f) continue;
                float u = Cross(sample - vertices[a], ac) / denominator;
                float v = Cross(ab, sample - vertices[a]) / denominator;
                if (u < -.00001f || v < -.00001f || u + v > 1.00001f) continue;
                result = uvs[a] + u * (uvs[b] - uvs[a]) + v * (uvs[c] - uvs[a]);
                return true;
            }
            result = default;
            return false;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }
}
