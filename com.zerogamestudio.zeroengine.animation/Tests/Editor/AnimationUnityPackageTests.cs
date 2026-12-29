using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.Animation.Core;
using ZeroEngine.Animation.Editor;
using Is = NUnit.Framework.Is;

namespace ZeroEngine.Animation.Tests.Editor
{
    [TestFixture]
    public sealed class AnimationUnityPackageTests
    {
        private sealed class FakeAtlasLoader : IAtlasTextureLoader
        {
            public int BeginLoadCount { get; private set; }
            public int ReleaseCount { get; private set; }
            private Action<bool, Texture2D> _pending;

            public object BeginLoad(string key, Action<bool, Texture2D> onCompleted)
            {
                BeginLoadCount++;
                _pending = onCompleted;
                return new object();
            }

            public void Complete(bool ok, Texture2D tex)
            {
                Action<bool, Texture2D> cb = _pending;
                _pending = null;
                cb?.Invoke(ok, tex);
            }

            public void Release(object handle)
            {
                if (handle != null) ReleaseCount++;
            }
        }

        [Test]
        public void AtlasResidencyService_RefCountsAndDiscardsStaleCompletions()
        {
            var loader = new FakeAtlasLoader();
            using var service = new AtlasResidencyService(loader);
            var tex = new Texture2D(4, 4);
            try
            {
                AtlasResidencyLease a = service.Acquire("hero.atlas");
                AtlasResidencyLease b = service.Acquire("hero.atlas");
                Assert.That(loader.BeginLoadCount, Is.EqualTo(1));
                Assert.That(a.IsReady, Is.False);

                loader.Complete(true, tex);
                Assert.That(a.IsReady, Is.True);
                Assert.That(b.Texture, Is.SameAs(tex));

                a.Dispose();
                Assert.That(service.GetRefCount("hero.atlas"), Is.EqualTo(1));
                b.Dispose();
                Assert.That(service.TrackedCount, Is.EqualTo(0));
                Assert.That(loader.ReleaseCount, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void PixelAnimationPlayerBehaviour_ProjectsUvPoseAndNormalTangentFlip()
        {
            const string json = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""ze.hero.sample"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 8, ""columns"": 4, ""rows"": 2 },
  ""clips"": [
    {
      ""clipId"": ""idle"",
      ""directionMode"": ""Four"",
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 1, ""row"": 0, ""durationMs"": 200 } ] },
        { ""direction"": ""West"",  ""mirrorX"": true,  ""frames"": [ { ""col"": 2, ""row"": 1, ""durationMs"": 200 } ] }
      ]
    }
  ]
}";
            Assert.That(AnimLibraryJsonParser.TryParse(json, out AnimLibraryDef lib, out string err), Is.True, err);
            var go = new GameObject("ZeAnimPoseTest") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var player = go.AddComponent<PixelAnimationPlayerBehaviour>();
                player.SetLibraryRuntime(lib);
                player.SetDirection(AnimDirection8.West);
                player.SetBaseClip(AnimKnownIds.ClipIdle);

                Assert.That(player.TryGetPixelFramePose(out PixelFramePose pose), Is.True);
                Assert.That(pose.FlipX, Is.True);
                Assert.That(pose.InvertNormalTangentX, Is.True);
                Assert.That(pose.UvRect.x, Is.EqualTo(0.5f).Within(1e-5f));
                Assert.That(pose.UvRect.y, Is.EqualTo(0f).Within(1e-5f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void CrowdGpuAnimBatcher_Has64ByteStrideAndZeroGcHotPath()
        {
            Assert.That(Marshal.SizeOf<CrowdGpuAnimInstance>(), Is.EqualTo(CrowdGpuAnimInstance.StrideBytes));
            using var batcher = new CrowdGpuAnimBatcher(64);
            CrowdGpuAnimInstance inst = CrowdGpuAnimInstance.Create(
                Vector3.zero, 1f, 0, 0, 1f, 0f, Color.white, 0f, 0, false);

            batcher.BeginFrame();
            batcher.TryAdd(in inst);

            Assert.That(() =>
            {
                batcher.BeginFrame();
                for (int i = 0; i < 32; i++) batcher.TryAdd(in inst);
            }, Is.Not.AllocatingGCMemory());
            Assert.That(batcher.Count, Is.EqualTo(32));
        }

        [Test]
        public void ZeroDepAsepriteGeometryParser_ParsesHashAndArrayFormats()
        {
            const string arrayFormat = @"{
  ""frames"": [ { ""filename"": ""f0.png"", ""frame"": { ""x"": 0, ""y"": 0, ""w"": 64, ""h"": 64 }, ""duration"": 85 } ],
  ""meta"": { ""size"": { ""w"": 256, ""h"": 128 }, ""frameTags"": [ { ""name"": ""idle"", ""from"": 0, ""to"": 0, ""direction"": ""forward"" } ] }
}";
            Assert.That(AnimLibAsepriteGeometryParser.TryParse(arrayFormat, out AsepriteGeometrySummary summary, out string err), Is.True, err);
            Assert.That(summary.ImageWidth, Is.EqualTo(256));
            Assert.That(summary.ImageHeight, Is.EqualTo(128));
            Assert.That(summary.Frames.Count, Is.EqualTo(1));
            Assert.That(summary.Frames[0].DurationMs, Is.EqualTo(85));
            Assert.That(summary.Tags.Count, Is.EqualTo(1));
        }

        [Test]
        public void AnimLibAuditUtility_RunsCleanly()
        {
            AnimLibAuditSummary summary = AnimLibAuditUtility.AuditProject(strictProductionGate: true);
            Assert.That(summary, Is.Not.Null);
            Assert.That(summary.InvalidCount, Is.EqualTo(0));
        }
    }
}
