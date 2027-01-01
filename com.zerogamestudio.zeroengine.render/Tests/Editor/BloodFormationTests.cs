using System;
using System.Collections;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class BloodFormationTests
    {
        private Sprite sprite;
        private Texture2D texture;
        private BodyVisualSample[] points;
        private BloodFormation.Pose pose;
        private BloodFormation.Profile profile;

        [SetUp]
        public void Setup()
        {
            texture = new Texture2D(32, 24, TextureFormat.RGBA32, false);
            var pixels = new Color32[32 * 24];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(120, 25, 88, (byte)(i % 5 == 0 ? 0 : i % 3 == 0 ? 170 : 255));
            texture.SetPixels32(pixels);
            texture.Apply();
            sprite = Sprite.Create(texture, new Rect(3, 4, 22, 13), new Vector2(.3f, .6f), 16, 0, SpriteMeshType.FullRect);
            pose = new BloodFormation.Pose { sprite = sprite, rotation = Quaternion.identity,
                scale = Vector3.one, size = sprite.bounds.size, color = Color.white, renderMask = 1 };
            points = BodyVisualSampler.ReadSprite(sprite);
            profile = new BloodFormation.Profile { contactReveal = .91f, directionalFlow = 1, streamCohesion = .64f, incomingEmphasis = .63f };
        }

        [TearDown]
        public void Teardown()
        {
            Object.DestroyImmediate(sprite);
            Object.DestroyImmediate(texture);
        }

        private BloodFormation Make(int maxIdle = 4, Func<Color, Color> map = null)
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.IsTrue(shader && shader.isSupported, "Need a render-capable Unity host");
            return new BloodFormation(shader, texture, texture, Color.black, Color.red, map,
                readyPhase: .97f, maxIdleBatches: maxIdle);
        }

        private BloodFormation.Arrival Start(BloodFormation owner, BloodFormation.SurfaceCache cache, uint seed = 1) =>
            owner.Gather(pose, points, seed, 0, Vector3.down, profile, cache, BloodFormation.Outline.Measure(points), .52f);

        [Test]
        public void EmptyHandedWarmupIsBoundedHiddenAndIdempotent()
        {
            using var fx = Make();
            var started = UnityEngine.Random.state;
            for (int i = 0; i < 6; i++)
            {
                Assert.AreEqual(i == 5, fx.AdvanceWarmup());
                var visible = Resources.FindObjectsOfTypeAll<Renderer>().Where(renderer =>
                    renderer && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                    (renderer.name == "Temporary profiled blood sprite surface" ||
                     renderer.name == "Temporary coagulated blood surface" ||
                     renderer.transform.parent && renderer.transform.parent.name == "Blood formation particles"));
                Assert.That(visible, Is.Empty);
            }
            Assert.IsTrue(fx.IsWarm);
            Assert.IsTrue(fx.AdvanceWarmup());
            Assert.AreEqual(0, fx.ActiveEffectCount);
            Assert.AreEqual(2, fx.IdleBatchCount);
            Assert.AreEqual(2, fx.CreatedBatches);
            Assert.AreEqual(started, UnityEngine.Random.state);
            var batchRoots = Resources.FindObjectsOfTypeAll<GameObject>().Where(go => go && go.name == "Blood formation particles").ToArray();
            Assert.GreaterOrEqual(batchRoots.Length, 2);
            foreach (var root in batchRoots)
            {
                Assert.AreEqual(HideFlags.HideAndDontSave, root.hideFlags);
                for (int child = 0; child < root.transform.childCount; child++)
                    Assert.AreEqual(HideFlags.HideAndDontSave, root.transform.GetChild(child).gameObject.hideFlags);
            }
            using var cache = fx.CreateCache();
            using var first = Start(fx, cache);
            first.Draw(pose, points, .4f, .14f);
            Assert.AreEqual(2, fx.CreatedBatches);
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(5)]
        public void DisposingDuringWarmupDoesNotLeakOrDeleteBorrowedAssets(int steps)
        {
            var fx = Make();
            for (int i = 0; i < steps; i++) fx.AdvanceWarmup();
            fx.Dispose();
            fx.Dispose();
            Assert.AreEqual(0, fx.ActiveEffectCount + fx.IdleBatchCount);
            Assert.IsTrue(texture && sprite);
            Assert.Throws<ObjectDisposedException>(() => fx.AdvanceWarmup());
        }

        [Test]
        public void ARepeatedPoseSharesGeometryButRetainsIndependentFlights()
        {
            using var fx = Make();
            using var cache = fx.CreateCache();
            int count = 0;
            for (uint i = 1; i <= 16; i++)
            {
                using var a = Start(fx, cache, i);
                a.Draw(pose, points, .02f, .01f);
                a.Draw(pose, points, .31f, .15f);
                count += a.VisibleCount;
                Assert.Greater(a.SurfaceVisibleCells, 0);
                a.Draw(pose, points, .62f, .26f);
                Assert.AreEqual(1, a.BodyCoverage, .0001f);
                a.Draw(pose, points, 1f, .52f);
                Assert.AreEqual(0, a.SurfaceVisibleCells);
            }
            Assert.Greater(count, 0);
            Assert.AreEqual(1, fx.CreatedMeshes);
            Assert.AreEqual(1, fx.CreatedSurfaces);
            Assert.AreEqual(1, fx.CreatedBatches);
            using var active = Start(fx, cache);
            using var parallel = Start(fx, cache);
            Assert.AreEqual(2, fx.CreatedBatches);
            Assert.AreEqual(2, fx.CreatedSurfaces);
            active.Draw(pose, points, .32f, .16f);
            int cells = active.SurfaceVisibleCells;
            parallel.Draw(pose, points, .83f, .46f);
            Assert.Greater(cells, 0);
            Assert.AreEqual(cells, active.SurfaceVisibleCells);
        }

        [Test]
        public void AReleasedTrailOwnsItsClockAndCannotBorrowAnotherSessionsPool()
        {
            using var fx = Make(1);
            using var other = Make();
            using var cache = fx.CreateCache();
            Assert.Throws<ArgumentException>(() => Start(other, cache));
            var a = fx.Disperse(pose, points, 13, 7f, Vector3.down);
            var b = fx.Disperse(pose, points, 14, 7f, Vector3.down);
            a.Draw(.22f);
            Assert.Greater(a.VisibleCount, 0);
            int count = a.VisibleCount;
            a.Draw(.22f);
            Assert.AreEqual(count, a.VisibleCount);
            a.Draw(a.Duration + .01f);
            Assert.AreEqual(0, a.VisibleCount);
            a.Dispose();
            b.Dispose();
            Assert.AreEqual(1, fx.IdleBatchCount);
            Assert.AreEqual(0, other.IdleBatchCount);
            Assert.AreEqual(0, fx.ActiveEffectCount);
        }

        [Test]
        public void InvalidProfileAndUnsupportedPosesDoNotHideASource()
        {
            using var fx = Make();
            using var cache = fx.CreateCache();
            pose.mode = SpriteDrawMode.Tiled;
            Assert.False(BloodFormation.Supports(pose));
            profile.bloodOpacity = float.NaN;
            Assert.Throws<ArgumentException>(() => Start(fx, cache));
            Assert.Zero(fx.CreatedBatches);
            Assert.Zero(fx.ActiveEffectCount);
        }

        [Test]
        public void PaletteFailureReleasesTheBorrowedBatch()
        {
            using var fx = Make(2, _ => throw new InvalidOperationException("palette"));
            Assert.Throws<InvalidOperationException>(() => fx.Disperse(pose, points, 3, 0, Vector3.zero));
            Assert.Zero(fx.ActiveEffectCount);
            Assert.Zero(fx.IdleBatchCount);
        }

        private static void AssertCoverage(BodyVisualSample[] a, BodyVisualSample[] b)
        {
            Assert.AreEqual(a.Length, b.Length);
            for (int i = 0; i < a.Length; i++)
            {
                Assert.AreEqual(a[i].point, b[i].point);
                Assert.AreEqual(a[i].size, b[i].size);
                Assert.AreEqual(a[i].color.a, b[i].color.a, .0001f);
                Assert.AreEqual(a[i].height, b[i].height);
                Assert.AreEqual(a[i].phase, b[i].phase);
            }
        }

        [UnityTest]
        public IEnumerator PackedCropReadbackDoesNotRequireAReadableTexture()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("No asynchronous GPU readback support.");
            texture.Apply(false, true);
            var previous = RenderTexture.active;
            var pending = BodyVisualSampler.ReadSpriteAsync(sprite);
            Assert.AreSame(previous, RenderTexture.active);
            for (int i = 0; i < 300 && !pending.IsCompleted; i++) yield return null;
            Assert.True(pending.IsCompleted);
            AssertCoverage(points, pending.GetAwaiter().GetResult());
        }

        [UnityTest]
        public IEnumerator SnapshotIsWorkerSafeAndReusesTheLargeSpriteStride()
        {
            var source = new Texture2D(512, 512, TextureFormat.RGBA32, false);
            var data = new Color32[512 * 512];
            for (int i = 0; i < data.Length; i += 19) data[i].a = 255;
            source.SetPixels32(data);
            source.Apply();
            var large = Sprite.Create(source, new Rect(0, 0, 512, 512), Vector2.one * .5f, 16, 0, SpriteMeshType.FullRect);
            try
            {
                var reference = BodyVisualSampler.ReadSprite(large);
                Assert.Greater(reference.Length, 0);
                var result = BodyVisualSampler.ReadSpriteAsync(large);
                for (int i = 0; i < 500 && !result.IsCompleted; i++) yield return null;
                Assert.True(result.IsCompleted);
                AssertCoverage(reference, result.GetAwaiter().GetResult());
            }
            finally { Object.DestroyImmediate(large); Object.DestroyImmediate(source); }
        }

        [UnityTest]
        public IEnumerator CachePrioritizesCurrentFramesAndRejectsLateReads()
        {
            using var cache = new BodyVisualSampleCache(2, 1);
            var second = Sprite.Create(texture, new Rect(0, 0, 3, 4), Vector2.zero, 16, 0, SpriteMeshType.FullRect);
            try
            {
                cache.Request(second);
                cache.Request(sprite);
                cache.Request(sprite, true);
                Assert.AreEqual(2, cache.PendingCount);
                cache.Pump(10);
                cache.Pump(10);
                Assert.Zero(cache.Count);
                for (int i = 11; i < 400 && cache.Count == 0; i++) { yield return null; cache.Pump(i); }
                Assert.True(cache.TryGetValue(sprite, out var sample));
                AssertCoverage(points, sample);
                cache.Clear();
                yield return null;
                cache.Pump(401);
                Assert.AreEqual(0, cache.PendingCount + cache.Count + cache.SampleCount);
                Assert.False(cache.TryGetValue(second, out _));
            }
            finally { Object.DestroyImmediate(second); }
        }

        [Test]
        public void NullCancelledAndOversizedReadsDoNotStartGraphicsWork()
        {
            Assert.IsEmpty(BodyVisualSampler.ReadSpriteAsync(null).Result);
            Assert.True(BodyVisualSampler.ReadSpriteAsync(sprite, new CancellationToken(true)).IsCanceled);
            Assert.IsEmpty(BodyVisualSampler.ReadSpriteAsync(sprite, maxPixels: 4).Result);
        }

        [Test]
        public void ThinFilmStartsDenseThenRevealsTheNativePalette()
        {
            Assert.AreEqual(.736f, profile.FilmWeight(0), .0001f);
            Assert.AreEqual(1f, profile.FilmReveal(.60f));
            Assert.AreEqual(.3864f, profile.FilmWeight(.60f), .0001f);
            Assert.Zero(profile.FilmWeight(1));
            float previous = 1;
            for (int i = 0; i <= 200; ++i)
            {
                float a = profile.FilmWeight(i / 200f);
                Assert.LessOrEqual(a, previous + .00001f);
                previous = a;
            }
            profile.peelFrom = profile.peelTo;
            Assert.Throws<ArgumentException>(() => profile.Validate());
        }

        [Test]
        public void RebindingAndDisposingAChannelDoesNotReviveAParkedMesh()
        {
            using var fx = Make();
            var cache = fx.CreateCache();
            using (var a = Start(fx, cache))
            {
                a.Draw(pose, points, .32f, .2f);
                Assert.Greater(a.SurfaceVisibleCells, 0);
                a.Suspend();
                Assert.Zero(a.SurfaceVisibleCells);
                a.Draw(pose, points, .32f, .2f);
                Assert.Greater(a.SurfaceVisibleCells, 0);
            }
            cache.Clear();
            var b = Start(fx, cache);
            b.Draw(pose, points, .32f, .2f);
            Assert.AreEqual(2, fx.CreatedMeshes);
            cache.Dispose();
            b.Dispose();
            Assert.Throws<ArgumentException>(() => Start(fx, cache));
            fx.Dispose();
            Assert.IsTrue(sprite && texture);
        }

        [UnityTest]
        public IEnumerator LimitedCacheEvictsAndDoesNotQueueDuplicates()
        {
            using var cache = new BodyVisualSampleCache(1, 1);
            var tile = Sprite.Create(texture, new Rect(0, 0, 8, 8), Vector2.zero, 16, 0, SpriteMeshType.FullRect);
            try
            {
                cache.Request(tile);
                cache.Request(sprite, true);
                for (int i = 0; i < 200 && cache.Count == 0; i++)
                {
                    cache.Pump(i);
                    cache.Request(sprite, true);
                    Assert.LessOrEqual(cache.PendingCount, 1);
                    yield return null;
                }
                Assert.IsTrue(cache.TryGetValue(sprite, out _));
                cache.Request(tile);
                for (int i = 200; i < 400 && cache.PendingCount != 0; i++)
                {
                    cache.Pump(i);
                    yield return null;
                }
                Assert.IsTrue(cache.TryGetValue(tile, out var other));
                Assert.AreEqual(other.Length, cache.SampleCount);
                Assert.IsFalse(cache.TryGetValue(sprite, out _));
                Assert.Zero(cache.Failures);
                cache.Dispose();
                Assert.Throws<ObjectDisposedException>(() => cache.Pump(401));
            }
            finally { Object.DestroyImmediate(tile); }
        }

        [UnityTest]
        public IEnumerator CacheEvictsLeastRecentlyUsedAndSkipsDestroyedQueuedSprites()
        {
            using var cache = new BodyVisualSampleCache(2, 1);
            var second = Sprite.Create(texture, new Rect(0, 0, 8, 8), Vector2.zero, 16, 0, SpriteMeshType.FullRect);
            var third = Sprite.Create(texture, new Rect(8, 0, 8, 8), Vector2.zero, 16, 0, SpriteMeshType.FullRect);
            var dead = Sprite.Create(texture, new Rect(0, 8, 8, 8), Vector2.zero, 16, 0, SpriteMeshType.FullRect);
            try
            {
                cache.Request(dead, true);
                cache.Request(sprite);
                Object.DestroyImmediate(dead);
                cache.Pump(1);
                Assert.AreEqual(1, cache.PendingCount, "Destroyed queued sprite must not consume the frame dispatch budget.");
                for (int i = 2; i < 200 && cache.Count < 1; i++) { yield return null; cache.Pump(i); }
                Assert.IsTrue(cache.TryGetValue(sprite, out _));

                cache.Request(second);
                for (int i = 200; i < 400 && cache.Count < 2; i++) { yield return null; cache.Pump(i); }
                Assert.IsTrue(cache.TryGetValue(second, out _));

                // Re-access the early entry sprite so speculative loads evict `second` instead.
                Assert.IsTrue(cache.TryGetValue(sprite, out _));
                cache.Request(third);
                for (int i = 400; i < 600 && cache.PendingCount != 0; i++) { yield return null; cache.Pump(i); }
                Assert.IsTrue(cache.TryGetValue(sprite, out _));
                Assert.IsTrue(cache.TryGetValue(third, out _));
                Assert.IsFalse(cache.TryGetValue(second, out _));
            }
            finally
            {
                if (dead) Object.DestroyImmediate(dead);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(third);
            }
        }

        [Test]
        public void StandaloneGatherDropsAndDispersalEnforceModeSeparation()
        {
            using var fx = Make();
            using var cache = fx.CreateCache();
            var outline = BloodFormation.Outline.Measure(points);
            using (var arrival = Start(fx, cache))
            {
                Assert.IsFalse(arrival.CanContinueWithoutOutline(pose));
                arrival.Draw(pose, points, .15f, .05f);
                Assert.IsTrue(arrival.CanContinueWithoutOutline(pose));
            }
            using (var drops = fx.GatherDrops(pose, points, 19, 0, Vector3.down, outline, .72f, .55f, followEmitter: true, compact: true))
            {
                Assert.Throws<InvalidOperationException>(() => drops.Draw(.1f));
                drops.DrawGather(.35f, .1f, pose, points, .60f);
                Assert.Greater(drops.VisibleCount, 0);
            }
            using (var tail = fx.Disperse(pose, points, 23, 0, Vector3.down, compact: true))
            {
                Assert.Throws<InvalidOperationException>(() => tail.DrawGather(.35f, .1f, pose, points, .60f));
                tail.Draw(.15f);
                Assert.Greater(tail.VisibleCount, 0);
            }
        }

        [Test]
        public void GatherApproachesFromAllFourQuadrantsWhileDispersalRemainsOutward()
        {
            using var fx = Make();
            using var cache = fx.CreateCache();
            var sidePose = new BloodFormation.Pose
            {
                sprite = sprite,
                position = new Vector3(1.6f, .75f, 0),
                rotation = Quaternion.identity,
                scale = Vector3.one,
                size = sprite.bounds.size,
                color = Color.white,
                renderMask = 1
            };
            var actor = new Vector3(0f, .75f, 0);
            var outline = BloodFormation.Outline.Measure(points);
            var center = sidePose.position + (Vector3)outline.Centre;

            static ParticleSystem.Particle[] ReadActiveDrops()
            {
                var systems = Resources.FindObjectsOfTypeAll<ParticleSystem>()
                    .Where(ps => ps && ps.gameObject.activeInHierarchy &&
                        (ps.name == "Outward wet drops" || ps.name == "Outward fine spray"))
                    .ToArray();
                var list = new System.Collections.Generic.List<ParticleSystem.Particle>();
                var buffer = new ParticleSystem.Particle[256];
                foreach (var ps in systems)
                {
                    int n = ps.GetParticles(buffer);
                    for (int i = 0; i < n; i++)
                        if (buffer[i].startColor.a > 5) list.Add(buffer[i]);
                }
                return list.ToArray();
            }

            using (var arrival = fx.Gather(sidePose, points, 7, 0, actor, profile, cache, outline, .52f))
            {
                arrival.Draw(sidePose, points, .05f, .02f);
                var active = ReadActiveDrops();
                Assert.Greater(active.Length, 40);
                int q1 = 0, q2 = 0, q3 = 0, q4 = 0;
                float minDx = float.PositiveInfinity, maxDx = float.NegativeInfinity;
                float minDy = float.PositiveInfinity, maxDy = float.NegativeInfinity;
                foreach (var p in active)
                {
                    float dx = p.position.x - center.x;
                    float dy = p.position.y - center.y;
                    if (dx > .12f && dy > .12f) q1++;
                    if (dx < -.12f && dy > .12f) q2++;
                    if (dx < -.12f && dy < -.12f) q3++;
                    if (dx > .12f && dy < -.12f) q4++;
                    minDx = Mathf.Min(minDx, dx);
                    maxDx = Mathf.Max(maxDx, dx);
                    minDy = Mathf.Min(minDy, dy);
                    maxDy = Mathf.Max(maxDy, dy);
                }
                Assert.GreaterOrEqual(q1, 5, "Top-front quadrant should carry incoming drops.");
                Assert.GreaterOrEqual(q2, 5, "Top-back quadrant should carry incoming drops.");
                Assert.GreaterOrEqual(q3, 5, "Bottom-back quadrant should carry incoming drops.");
                Assert.GreaterOrEqual(q4, 5, "Bottom-front quadrant should carry incoming drops.");
                Assert.Less(minDx, -.35f, "Drops must arrive from behind the hilt as well as ahead.");
                Assert.Greater(maxDx, .35f, "Drops must arrive from ahead of the weapon.");
                Assert.Greater(maxDy, .35f, "Drops must arrive from above the weapon.");
                Assert.Less(minDy, -.20f, "Drops must arrive from below the weapon.");
                Assert.Greater(minDy, -maxDy * 1.05f, "Bottom reach should stay softly bounded near ground level.");
            }

            using (var dispersal = fx.Disperse(sidePose, points, 11, 0, actor))
            {
                dispersal.Draw(.18f);
                var active = ReadActiveDrops();
                Assert.Greater(active.Length, 40);
                int outward = active.Count(p => p.position.x >= actor.x + .5f);
                Assert.AreEqual(active.Length, outward, "Dispersal must stay outward away from the actor.");
            }
        }

        [Test]
        public void AnimatedWeaponWithOverEightPosesRetainsCachedMeshesAcrossAttacks()
        {
            using var fx = Make();
            using var cache = fx.CreateCache();
            var sprites = new Sprite[12];
            var poses = new BloodFormation.Pose[sprites.Length];
            var sampleSets = new BodyVisualSample[sprites.Length][];
            try
            {
                for (int i = 0; i < sprites.Length; i++)
                {
                    sprites[i] = Sprite.Create(texture, new Rect(i % 10, (i / 10) * 4, 18, 12),
                        new Vector2(.3f, .6f), 16, 0, SpriteMeshType.FullRect);
                    poses[i] = new BloodFormation.Pose
                    {
                        sprite = sprites[i],
                        rotation = Quaternion.identity,
                        scale = Vector3.one,
                        size = sprites[i].bounds.size,
                        color = Color.white,
                        renderMask = 1
                    };
                    sampleSets[i] = BodyVisualSampler.ReadSprite(sprites[i]);
                }

                var outline = BloodFormation.Outline.Measure(sampleSets[0]);
                for (uint attack = 1; attack <= 3; attack++)
                {
                    using var arrival = fx.Gather(poses[0], sampleSets[0], attack, 0, Vector3.down, profile, cache, outline, .52f);
                    for (int i = 0; i < sprites.Length; i++)
                    {
                        float p = Mathf.Lerp(.25f, .55f, i / (float)(sprites.Length - 1));
                        arrival.Draw(poses[i], sampleSets[i], p, p * .52f);
                        Assert.Greater(arrival.SurfaceVisibleCells, 0);
                    }
                }
                Assert.AreEqual(sprites.Length, fx.CreatedMeshes,
                    "LRU surface cache must retain >8 animated weapon poses without rebuilding meshes across attacks.");
            }
            finally
            {
                foreach (var s in sprites)
                    if (s) Object.DestroyImmediate(s);
            }
        }

        [Test]
        public void RefinedScatterMergesFineDropsAndDisablesEmptyRenderers()
        {
            using var fx = Make();
            using var dispersal = fx.Disperse(pose, points, 31, 0, Vector3.down);
            dispersal.Draw(.18f);
            Assert.Greater(dispersal.VisibleCount, 0);

            var activeSystems = Resources.FindObjectsOfTypeAll<ParticleSystem>()
                .Where(ps => ps && ps.gameObject.activeInHierarchy &&
                    (ps.name == "Outward wet drops" || ps.name == "Outward fine spray" || ps.name == "Short detached blood tails"))
                .ToArray();
            var beads = activeSystems.Single(ps => ps.name == "Outward wet drops");
            var spray = activeSystems.Single(ps => ps.name == "Outward fine spray");
            var strands = activeSystems.Single(ps => ps.name == "Short detached blood tails");

            Assert.IsTrue(beads.GetComponent<ParticleSystemRenderer>().enabled);
            Assert.IsFalse(spray.GetComponent<ParticleSystemRenderer>().enabled,
                "Refined scatter must merge fine spray into the primary drop renderer.");
            Assert.Zero(spray.particleCount);
            Assert.Greater(beads.particleCount, 80,
                "Merged drop renderer should contain both heavy and fine live particles.");

            dispersal.Draw(dispersal.Duration + .05f);
            Assert.Zero(dispersal.VisibleCount);
            Assert.IsFalse(beads.GetComponent<ParticleSystemRenderer>().enabled);
            Assert.IsFalse(spray.GetComponent<ParticleSystemRenderer>().enabled);
            Assert.IsFalse(strands.GetComponent<ParticleSystemRenderer>().enabled);
            Assert.IsTrue(beads.gameObject.activeInHierarchy && spray.gameObject.activeInHierarchy && strands.gameObject.activeInHierarchy);
        }

        [UnityTest]
        public IEnumerator ReadableRgba32SubRectAsyncSamplingMatchesSync()
        {
            var asyncTask = BodyVisualSampler.ReadSpriteAsync(sprite);
            for (int i = 0; i < 300 && !asyncTask.IsCompleted; i++) yield return null;
            Assert.IsTrue(asyncTask.IsCompleted);
            AssertCoverage(points, asyncTask.GetAwaiter().GetResult());
        }

    }
}
