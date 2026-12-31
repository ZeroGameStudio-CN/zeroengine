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
        public void AsepriteAutoSync_MatchesByCell_IsolatesExtraAtlas_AndRecomputesMarkers()
        {
            const string json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.ase.sync"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 2 },
  ""additionalAtlases"": [ { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 } ],
  ""clips"": [
    { ""clipId"": ""idle"", ""loopMode"": ""Loop"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""frameIndex"": 0, ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] },
    { ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""isOffensive"": true, ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.1, ""frameIndex"": 1 } ], ""windows"": [ { ""windowId"": ""window.cancel"", ""startSeconds"": 0.1, ""endSeconds"": 0.2 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""frameIndex"": 0, ""col"": 0, ""row"": 1, ""durationMs"": 100 }, { ""frameIndex"": 1, ""col"": 1, ""row"": 1, ""durationMs"": 100 } ] } ] },
    { ""clipId"": ""skill.a"", ""loopMode"": ""Once"", ""tracks"": [ { ""direction"": ""South"", ""atlasIndex"": 1, ""frames"": [ { ""frameIndex"": 0, ""col"": 0, ""row"": 0, ""durationMs"": 250 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob blob, out _), Is.True);
            var rects = new[]
            {
                new AsepriteFrameRect(0, 0, 32, 32, 180),
                new AsepriteFrameRect(0, 32, 32, 32, 60),
                new AsepriteFrameRect(32, 32, 32, 32, 80)
            };
            var summary = new AsepriteGeometrySummary(64, 64, 3, 32, 32, new[] { 180, 60, 80 }, rects);
            Assert.That(AnimLibAsepriteAutoSync.ApplyGeometryDurations(blob, in summary), Is.True);
            Assert.That(blob.Frames[0].DurationMs, Is.EqualTo(180)); // idle (0,0)
            Assert.That(blob.Frames[1].DurationMs, Is.EqualTo(60));  // attack (0,1)
            Assert.That(blob.Frames[2].DurationMs, Is.EqualTo(80));  // attack (1,1)
            Assert.That(blob.Frames[3].DurationMs, Is.EqualTo(250)); // skill.a on Atlas 1 untouched!
            Assert.That(blob.Markers[0].TimeSeconds, Is.EqualTo(0.06d).Within(1e-4d)); // recomputed!
            Assert.That(blob.Windows[0].EndSeconds, Is.EqualTo(0.14d).Within(1e-4d));  // clamped!
            Assert.That(AnimLibraryValidator.Validate(blob).IsValid, Is.True);
        }

        [Test]
        public void StandalonePixelSpriteQuadRenderer_AndMultiAtlasSecondaryIsolation_AndResidencyRetry()
        {
            const string json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.v21.multi"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""additionalAtlases"": [ { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 0, ""columns"": 2, ""rows"": 1 } ],
  ""clips"": [
    { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""atlasIndex"": 0, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] },
    { ""clipId"": ""attack.basic"", ""tracks"": [ { ""direction"": ""South"", ""atlasIndex"": 1, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob blob, out _), Is.True);
            var tex0 = new Texture2D(128, 64) { hideFlags = HideFlags.HideAndDontSave };
            var tex1 = new Texture2D(128, 64) { hideFlags = HideFlags.HideAndDontSave };
            var norm0 = new Texture2D(128, 64) { hideFlags = HideFlags.HideAndDontSave };
            var norm1 = new Texture2D(128, 64) { hideFlags = HideFlags.HideAndDontSave };
            var asset = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.InitializeImportedData(blob, new[] { tex0, tex1 }, new[]
            {
                new AnimLibraryAsset.SecondaryTextureBinding(AnimSecondaryMapKind.Normal, norm0, "", 0),
                new AnimLibraryAsset.SecondaryTextureBinding(AnimSecondaryMapKind.Normal, norm1, "", 1)
            });

            var go = new GameObject("StandaloneHero") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var player = go.AddComponent<PixelAnimationPlayerBehaviour>();
                player.AutoAdvanceInUpdate = false;
                player.SetLibraryAsset(asset);
                player.SetBaseClip(AnimKnownIds.ClipIdle);
                Assert.That(player.TryGetPixelFramePose(out PixelFramePose p0), Is.True);
                Assert.That(p0.NormalTexture, Is.SameAs(norm0));

                player.PlayAction(AnimKnownIds.ClipBasicAttack, 10);
                Assert.That(player.TryGetPixelFramePose(out PixelFramePose p1), Is.True);
                Assert.That(p1.DiffuseTexture, Is.SameAs(tex1));
                Assert.That(p1.NormalTexture, Is.SameAs(norm1)); // C5 fixed: Atlas 1 uses norm1, NOT norm0!

                var quad = go.AddComponent<PixelSpriteQuadRenderer>();
                quad.SetPoseSource(player);
                Assert.That(quad.SyncVisual(), Is.True);

                // Residency failed load eviction & retry
                var loader = new FakeAtlasLoader();
                using var svc = new AtlasResidencyService(loader);
                var lFail = svc.Acquire("missing.key");
                loader.Complete(null);
                Assert.That(lFail.HasFailed, Is.True);
                Assert.That(svc.ActiveEntryCount, Is.EqualTo(0));
                var lRetry = svc.Acquire("missing.key");
                loader.Complete(tex0);
                Assert.That(lRetry.IsReady, Is.True);
                Assert.That(loader.LoadCount, Is.EqualTo(2));
                lFail.Dispose(); lRetry.Dispose();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(asset);
                UnityEngine.Object.DestroyImmediate(norm1);
                UnityEngine.Object.DestroyImmediate(norm0);
                UnityEngine.Object.DestroyImmediate(tex1);
                UnityEngine.Object.DestroyImmediate(tex0);
            }
        }

        [Test]
        public void AnimLibAuditUtility_RunsCleanly()
        {
            AnimLibAuditReport report = AnimLibAuditUtility.RunAudit(strictProductionGate: true);
            Assert.That(report, Is.Not.Null);
            Assert.That(report.InvalidCount, Is.EqualTo(0));
        }

        [Test]
        public void DualReviewR1UnityRegressions_DistanceHitstop_ReentrantResetEnded_GpuLutReject_AndQuadFootPivot()
        {
            // I06: Single-arg AdvanceDistance(meters) must NEVER permanently freeze on hitstop marker or explicit TriggerHitstop
            const string hitstopJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.r1.hitstop"",
  ""atlas"": { ""pixelsPerUnit"": 64, ""canvasWidth"": 192, ""canvasHeight"": 192, ""footRow"": 48, ""columns"": 2, ""rows"": 1 },
  ""clips"": [
    { ""clipId"": ""walk"", ""loopMode"": ""Loop"", ""metersPerCycle"": 1.0,
      ""markers"": [ { ""markerId"": ""hitstop"", ""timeSeconds"": 0.1, ""frameIndex"": 0, ""payload"": ""0.06"" } ],
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 }, { ""col"": 1, ""row"": 0, ""durationMs"": 500 } ] } ] },
    { ""clipId"": ""atk"", ""loopMode"": ""Once"",
      ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.1, ""frameIndex"": 0 } ],
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(hitstopJson, out AnimLibraryBlob hsBlob, out string err), Is.True, err);
            var tex = new Texture2D(384, 192) { hideFlags = HideFlags.HideAndDontSave };
            var asset = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.InitializeImportedData(hsBlob, new[] { tex }, Array.Empty<AnimLibraryAsset.SecondaryTextureBinding>());
            var go = new GameObject("DualReviewUnityFixture") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var player = go.AddComponent<PixelAnimationPlayerBehaviour>();
                player.AutoAdvanceInUpdate = false;
                player.SetLibraryAsset(asset);
                player.SetBaseClip(AnimKnownIds.ClipWalk);
                player.AdvanceDistance(0.12d);
                Assert.That(player.IsHitstopActive, Is.False); // time-less AdvanceDistance must not trap auto-hitstop
                player.TriggerHitstop(0.06f);
                for (int i = 0; i < 20; i++) player.AdvanceDistance(0.02d);
                Assert.That(player.IsHitstopActive, Is.False);
                Assert.That(player.CurrentSample.ClipTimeSeconds, Is.GreaterThan(0.20d));

                // I10: Re-entrant ResetForPool inside final-frame marker must NOT drop ActionEnded
                int markers = 0, ended = 0;
                player.MarkerTriggered += _ => { markers++; player.ResetForPool(); };
                player.ActionEnded += (_, _) => ended++;
                player.PlayAction(AnimStableId.From("atk"), 10);
                player.Advance(0.125d);
                Assert.That(markers, Is.EqualTo(1));
                Assert.That(ended, Is.EqualTo(1));

                // M02: PixelSpriteQuadRenderer must honor authored FootRow pivot (FootRow=48, H=192, PPU=64 -> localPosition.y = -0.75)
                player.SetLibraryAsset(asset);
                player.SetBaseClip(AnimKnownIds.ClipWalk);
                var quad = go.AddComponent<PixelSpriteQuadRenderer>();
                quad.SetPoseSource(player);
                go.transform.localPosition = Vector3.zero;
                Assert.That(quad.SyncVisual(), Is.True);
                Assert.That(go.transform.localPosition.y, Is.EqualTo(-0.75f).Within(1e-4f));
                quad.SetPoseSource(null);
                player.SetLibraryAsset(null);
                Assert.That(quad.SyncVisual(), Is.False);
                Assert.That(go.transform.localPosition.y, Is.EqualTo(0f).Within(1e-4f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(asset);
                UnityEngine.Object.DestroyImmediate(tex);
            }

            // I14: CrowdGpuAnimBatcher must fail closed on custom-rect or >256-frame libraries
            const string customRectJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""ze.r1.customrect"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100, ""rect"": { ""x"": 16, ""y"": 0, ""w"": 16, ""h"": 16 } } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(customRectJson, out AnimLibraryBlob crBlob, out _), Is.True);
            using var batcher = new CrowdGpuAnimBatcher(16);
            Assert.That(batcher.TryBindGpuFrameLut(crBlob, out string failReason), Is.False);
            Assert.That(batcher.HasGpuFrameLut, Is.False);
            Assert.That(failReason, Is.Not.Empty);

            // Astra-R2-I8: legacy void BindGpuFrameLut + AddGpuLutInstance + Submit(useGpuFrameLut:true) must fail closed (0 submitted)
            batcher.BindGpuFrameLut(crBlob);
            batcher.BeginFrame();
            batcher.AddGpuLutInstance(Vector3.zero, 2f, 1f, 0, 0.02f, 2, 1, false, 0f, Color.white);
            var dummyMat = new Material(Shader.Find("Hidden/InternalErrorShader") ?? Shader.Find("Sprites/Default"));
            try
            {
                batcher.Submit(dummyMat, new Bounds(Vector3.zero, Vector3.one * 10f), useGpuFrameLut: true);
                Assert.That(batcher.LastSubmittedCount, Is.EqualTo(0));
            }
            finally { UnityEngine.Object.DestroyImmediate(dummyMat); }

            // Astra-R2-I7: double re-entrant SetLibraryAsset(B) inside Marker -> SetLibraryAsset(C) inside ActionEnded keeps Asset & Core atomic (C)
            var assetA = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            var assetB = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            var assetC = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            var go2 = new GameObject("Ze222DoubleSwap") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Assert.That(AnimLibraryJsonCodec.TryParse(hitstopJson.Replace("ze.r1.hitstop", "ze.r1.asset.c"), out AnimLibraryBlob cBlob, out _), Is.True);
                assetA.InitializeImportedData(hsBlob, null, null);
                assetB.InitializeImportedData(crBlob, null, null);
                assetC.InitializeImportedData(cBlob, null, null);
                var p2 = go2.AddComponent<PixelAnimationPlayerBehaviour>();
                p2.AutoAdvanceInUpdate = false;
                p2.SetLibraryAsset(assetA);
                int endedCount2 = 0;
                p2.MarkerTriggered += _ => p2.SetLibraryAsset(assetB, resetState: true);
                p2.ActionEnded += (_, _) => { endedCount2++; p2.SetLibraryAsset(assetC, resetState: false); };
                p2.PlayAction(AnimStableId.From("atk"), 10);
                p2.Advance(0.125d);
                Assert.That(endedCount2, Is.EqualTo(1));
                Assert.That(p2.LibraryAsset, Is.SameAs(assetC));
                Assert.That(p2.ActiveLibrary, Is.SameAs(assetC.GetCompiled()));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go2);
                UnityEngine.Object.DestroyImmediate(assetC);
                UnityEngine.Object.DestroyImmediate(assetB);
                UnityEngine.Object.DestroyImmediate(assetA);
            }

            // M01 / Neon-I3: Unity Mono zero-GC SetDirection (same & changing directions) + RestoreSnapshot check
            var dirPlayer = new LayeredAnimPlayer(hsBlob);
            dirPlayer.SetBaseClip(AnimKnownIds.ClipWalk);
            dirPlayer.SetDirection(AnimDirection8.South);
            var snap = dirPlayer.CaptureSnapshot();
            Assert.That(() => new object(), UnityEngine.TestTools.Constraints.Is.AllocatingGCMemory());
            Assert.That(() =>
            {
                for (int i = 0; i < 64; i++)
                {
                    dirPlayer.SetDirection(AnimDirection8.South);
                    dirPlayer.SetDirection(AnimDirection8.East);
                    dirPlayer.RestoreSnapshot(in snap);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
