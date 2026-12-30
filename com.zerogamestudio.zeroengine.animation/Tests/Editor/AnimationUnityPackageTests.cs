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
            public int LoadCount { get; private set; }
            public int ReleaseCount { get; private set; }
            private Action<Texture2D> _pending;
            public object LoadAsync(string key, Action<Texture2D> onCompleted) { LoadCount++; _pending = onCompleted; return new object(); }
            public void Complete(Texture2D tex) { var cb = _pending; _pending = null; cb?.Invoke(tex); }
            public void Release(object handle) { if (handle != null) ReleaseCount++; }
        }

        [Test]
        public void AtlasResidencyService_RefCountsAndDiscardsStaleCompletions()
        {
            var loader = new FakeAtlasLoader();
            using var svc = new AtlasResidencyService(loader);
            var tex = new Texture2D(4, 4) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var a = svc.Acquire("hero.atlas");
                var b = svc.Acquire("hero.atlas");
                Assert.That(loader.LoadCount, Is.EqualTo(1));
                loader.Complete(tex);
                Assert.That(a.IsReady, Is.True);
                Assert.That(b.Texture, Is.SameAs(tex));
                a.Dispose(); b.Dispose();
                Assert.That(svc.ActiveEntryCount, Is.EqualTo(0));
                Assert.That(loader.ReleaseCount, Is.EqualTo(1));
            }
            finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        [Test]
        public void PixelPlayer_BakedBlob_PixelJuice_AndPaperDollLayerSync()
        {
            const string json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.hero.v2"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 8, ""columns"": 4, ""rows"": 2 },
  ""clips"": [
    {
      ""clipId"": ""idle"", ""directionMode"": ""Four"",
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 1, ""row"": 0, ""durationMs"": 200 } ] },
        { ""direction"": ""West"",  ""mirrorX"": true,  ""frames"": [ { ""col"": 2, ""row"": 1, ""durationMs"": 200 } ] }
      ]
    }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob blob, out string err), Is.True, err);
            var tex = new Texture2D(256, 128) { hideFlags = HideFlags.HideAndDontSave };
            var asset = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.InitializeImportedData(blob, new[] { tex }, Array.Empty<AnimLibraryAsset.SecondaryTextureBinding>());

            var root = new GameObject("ZeHeroV2") { hideFlags = HideFlags.HideAndDontSave };
            var capeGo = new GameObject("ZeCapeLayer") { hideFlags = HideFlags.HideAndDontSave };
            capeGo.transform.SetParent(root.transform);
            try
            {
                var player = root.AddComponent<PixelAnimationPlayerBehaviour>();
                player.AutoAdvanceInUpdate = false;
                player.SetLibraryAsset(asset);
                player.SetDirection(AnimDirection8.West);
                player.SetBaseClip(AnimKnownIds.ClipIdle);
                player.PaletteRow = 0.25f;
                player.TriggerSquashStretch(1.25f, 0.8f, 0.2f);
                player.TriggerShake(3f, 0.2f);
                player.TriggerFlash(0.1f);
                player.Advance(0.05d);

                Assert.That(player.TryGetPixelFramePose(out PixelFramePose pose), Is.True);
                Assert.That(pose.FlipX, Is.True);
                Assert.That(pose.Juice.ScaleMultiplier.x, Is.GreaterThan(1.01f));
                Assert.That(pose.Juice.FlashAmount, Is.GreaterThan(0.1f));
                Assert.That(pose.Juice.PaletteRow, Is.EqualTo(0.25f).Within(1e-5f));

                var doll = capeGo.AddComponent<PixelPaperDollLayer>();
                doll.Configure(player, asset, sortingOrderOffset: 2);
                Assert.That(doll.TryGetPixelFramePose(out PixelFramePose capePose), Is.True);
                Assert.That(capePose.FlipX, Is.EqualTo(pose.FlipX));
                Assert.That(capePose.SortingOrder, Is.EqualTo(pose.SortingOrder + 2));
                Assert.That(capePose.Juice.ScaleMultiplier, Is.EqualTo(pose.Juice.ScaleMultiplier));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(asset);
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void CrowdGpuAnimBatcher_SupportsGpuFrameLutAndZeroGcHotPath()
        {
            Assert.That(CrowdGpuAnimBatcher.InstanceStrideBytes, Is.EqualTo(64));
            const string json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.crowd.lut"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 48, ""footRow"": 0, ""columns"": 4, ""rows"": 2 },
  ""clips"": [ { ""clipId"": ""walk"", ""loopMode"": ""Loop"", ""directionMode"": ""Single"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 120 }, { ""col"": 1, ""row"": 0, ""durationMs"": 120 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob blob, out _), Is.True);
            using var batcher = new CrowdGpuAnimBatcher(64);
            batcher.BindGpuFrameLut(blob);
            Assert.That(batcher.HasGpuFrameLut, Is.True);

            batcher.BeginFrame();
            batcher.AddGpuLutInstance(Vector3.zero, 1.5f, 0.67f, 0, 0.1f, 4, 2, false, 0f, Color.white);
            Assert.That(() =>
            {
                batcher.BeginFrame();
                for (int i = 0; i < 32; i++)
                    batcher.AddGpuLutInstance(Vector3.zero, 1.5f, 0.67f, 0, i * 0.05f, 4, 2, false, 0f, Color.white, 1f, 0.5f);
            }, Is.Not.AllocatingGCMemory());
            Assert.That(batcher.Count, Is.EqualTo(32));
        }

        [Test]
        public void AsepriteAutoSync_UpdatesDurationsWhilePreservingMarkers()
        {
            const string json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.ase.sync"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""isOffensive"": true, ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.1, ""frameIndex"": 1 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""frameIndex"": 0, ""col"": 0, ""row"": 0, ""durationMs"": 100 }, { ""frameIndex"": 1, ""col"": 1, ""row"": 0, ""durationMs"": 100 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob blob, out _), Is.True);
            var summary = new AsepriteGeometrySummary(64, 32, 2, 32, 32, new[] { 80, 140 });
            Assert.That(AnimLibAsepriteAutoSync.ApplyGeometryDurations(blob, in summary), Is.True);
            Assert.That(blob.Frames[0].DurationMs, Is.EqualTo(80));
            Assert.That(blob.Frames[1].DurationMs, Is.EqualTo(140));
            Assert.That(blob.Tracks[0].TotalDurationMs, Is.EqualTo(220));
            Assert.That(blob.ClipHasMarker(0, AnimKnownIds.MarkerContact), Is.True);
        }

        [Test]
        public void AnimLibAuditUtility_RunsCleanly()
        {
            AnimLibAuditReport report = AnimLibAuditUtility.RunAudit(strictProductionGate: true);
            Assert.That(report, Is.Not.Null);
            Assert.That(report.InvalidCount, Is.EqualTo(0));
        }
    }
}
