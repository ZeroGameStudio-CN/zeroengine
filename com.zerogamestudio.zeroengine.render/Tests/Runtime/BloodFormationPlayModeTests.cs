using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Runtime
{
    public sealed class BloodFormationPlayModeTests
    {
        private static int CountViews() => Resources.FindObjectsOfTypeAll<GameObject>().Count(go => go &&
            (go.name == "Blood formation particles" || go.name == "Temporary profiled blood sprite surface" ||
             go.name == "Temporary coagulated blood surface"));

        [UnityTest]
        public IEnumerator ColdSessionWarmsBeforeFirstPoseAndReturnsEveryOwnedView()
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.IsTrue(shader && shader.isSupported);
            int views = CountViews();
            var service = new BloodFormation(shader, Texture2D.whiteTexture, Texture2D.whiteTexture,
                Color.black, Color.red, readyPhase: .97f);
            var request = new BodyVisualSampleCache();
            Texture2D texture = null;
            Sprite sprite = null;
            try
            {
                // No caller sprite, scene avatar or equipment may be required during early startup.
                var times = new double[6];
                for (int i = 0; i < times.Length; i++)
                {
                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    service.AdvanceWarmup();
                    times[i] = (System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                        1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    yield return null;
                }
                Assert.IsTrue(service.IsWarm);
                Assert.Zero(service.ActiveEffectCount);
                Assert.AreEqual(2, service.IdleBatchCount);
                Assert.AreEqual(views + 2, CountViews());
                texture = new Texture2D(64, 32, TextureFormat.RGBA32, false);
                var pixels = new Color32[64 * 32];
                for (int i = 0; i < pixels.Length; i++)
                    if (i / 64 >= 10 && i / 64 <= 16) pixels[i] = new Color32(140, 42, 12, 255);
                texture.SetPixels32(pixels);
                texture.Apply(false, SystemInfo.supportsAsyncGPUReadback);
                sprite = Sprite.Create(texture, new Rect(0, 0, 64, 32), Vector2.one * .5f, 16, 0, SpriteMeshType.FullRect);
                request.Request(sprite, true);
                for (int i = 0; i < 300 && request.PendingCount != 0; i++)
                {
                    request.Pump(Time.frameCount);
                    yield return null;
                }

                Assert.IsTrue(request.TryGetValue(sprite, out var points));
                Assert.AreEqual(448, points.Length);
                var pose = new BloodFormation.Pose { sprite = sprite, size = sprite.bounds.size,
                    color = Color.white, rotation = Quaternion.identity, scale = Vector3.one, renderMask = 1 };
                var profile = new BloodFormation.Profile { directionalFlow = 1, contactReveal = .91f,
                    incomingEmphasis = .63f, streamCohesion = .64f };
                var layer = service.CreateCache();
                var outline = BloodFormation.Outline.Measure(points);
                int surfaces = service.CreatedSurfaces, meshes = service.CreatedMeshes;
                for (uint round = 1; round <= 3; round++)
                {
                    using (var arrival = service.Gather(pose, points, round, 0, Vector3.down, profile, layer, outline, .52f))
                    {
                        arrival.Draw(pose, points, .04f, .02f);
                        Assert.Greater(arrival.VisibleCount, 0);
                        yield return null;
                        arrival.Draw(pose, points, .34f, .17f);
                        Assert.Greater(arrival.SurfaceVisibleCells, 0);
                        yield return null;
                        arrival.Draw(pose, points, .98f, .5f);
                        Assert.AreEqual(1f, arrival.BodyCoverage, .001f);
                        Assert.Zero(arrival.SurfaceVisibleCells);
                    }
                    using (var release = service.Disperse(pose, points, round, .6f, Vector3.down))
                    {
                        release.Draw(.19f);
                        Assert.Greater(release.VisibleCount, 0);
                        yield return null;
                        release.Draw(release.Duration + .01f);
                        Assert.Zero(release.VisibleCount);
                    }
                    Assert.AreEqual(0, service.ActiveEffectCount);
                }
                Assert.AreEqual(2, service.CreatedBatches);
                Assert.AreEqual(1, service.CreatedSurfaces - surfaces);
                Assert.AreEqual(1, service.CreatedMeshes - meshes);
                Debug.Log("BloodFormation loading step milliseconds: " + string.Join(", ", times.Select(t =>
                    t.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))));
            }
            finally
            {
                service.Dispose();
                request.Dispose();
                if (sprite) Object.Destroy(sprite);
                if (texture) Object.Destroy(texture);
            }
            yield return null;
            yield return null;
            Assert.AreEqual(views, CountViews());
        }
    }
}
