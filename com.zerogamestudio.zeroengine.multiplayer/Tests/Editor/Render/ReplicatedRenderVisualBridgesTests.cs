#if ZE_MULTIPLAYER_HAS_RENDER_VISUALS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.Render;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Tests.Render
{
    public sealed class ReplicatedRenderVisualBridgesTests
    {
        [Test]
        public void BloodStainDriver_ApplyStateFlushesUploadAndRendersWithExactTier()
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.That(shader, Is.Not.Null);
            var resources = new BloodVisualResources(shader, shader, null, shader, shader, shader);
            using var context = new BloodVisualContext(resources) { TerrainMask = 0 };
            context.SetArtDirection(BloodArtDirection.KatanaCrisp);

            var root = new GameObject("RemoteBloodProxy");
            var sr = root.AddComponent<SpriteRenderer>();
            var tex = new Texture2D(4, 4);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), Vector2.one * 0.5f);
            sr.sprite = sprite;

            using var driver = new ReplicatedBloodStainDriver(() => context);
            try
            {
                var state = ReplicatedBloodStainState.FromValues(42u, 1000u, 0.72f, 0.5f, 0, ReplicatedBloodStainState.RecipePlayer);
                driver.ApplyState(in state, currentClockMs: 1000u);
                Assert.That(driver.HasActiveStain, Is.True);
                Assert.That(driver.Tier, Is.EqualTo(3));

                driver.TickAndRender(0.016f, new Renderer[] { sr }, Vector3.zero, new Vector2(0.0625f, 0.0625f), allowWorldDrips: false);
                Assert.That(driver.HasActiveStain, Is.True);

                driver.ApplyState(ReplicatedBloodStainState.Cleared(2000u), currentClockMs: 2000u);
                Assert.That(driver.HasActiveStain, Is.False);
                Assert.That(driver.Tier, Is.EqualTo(0));
            }
            finally
            {
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void BloodWorldPlayer_PlaysBatchDeduplicatesAndReconcilesFloorResidueBaseline()
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.That(shader, Is.Not.Null);
            var resources = new BloodVisualResources(shader, shader, null, shader, shader, shader);
            using var context = new BloodVisualContext(resources) { TerrainMask = 0 };
            context.SetArtDirection(BloodArtDirection.KatanaCrisp);

            var player = new ReplicatedBloodWorldPlayer(() => context);
            Assert.That(ReplicatedBloodWorldCue.TryCreate(
                10u, 99u, ReplicatedBloodWorldCueKind.FloorPuddle, 1f, 0f, 0f, 0f, 1f, 0, 0.0625f, 0.0625f, 0, 100, out var cue), Is.True);

            int first = player.PlayBatch(1u, 1u, Vector3.zero, new[] { cue });
            int dup = player.PlayBatch(1u, 1u, Vector3.zero, new[] { cue });
            Assert.That(first, Is.EqualTo(1));
            Assert.That(dup, Is.EqualTo(0));

            Assert.That(ReplicatedBloodFloorResidueState.TryCreate(
                7u, 700u, 2f, 0f, 0f, 0f, 1f, 0, 1.2f, 1.1f, 0.0625f, 1f, 10f, 2.8f, out var residue), Is.True);

            int restored = player.ApplyFloorResidueBaseline(1u, 1u, Vector3.zero, new[] { residue });
            Assert.That(restored, Is.EqualTo(1));
            Assert.That(player.AppliedKeyedResidues, Is.EqualTo(1));
#if ZE_MULTIPLAYER_HAS_RENDER_FLOOR_RESIDUE
            Assert.That(context.ActiveKeyedFloorResidues, Is.EqualTo(1));
#endif

            // Empty baseline clears stale residues cleanly.
            player.ApplyFloorResidueBaseline(1u, 1u, Vector3.zero, new List<ReplicatedBloodFloorResidueState>());
            Assert.That(player.AppliedKeyedResidues, Is.EqualTo(0));
#if ZE_MULTIPLAYER_HAS_RENDER_FLOOR_RESIDUE
            Assert.That(context.ActiveKeyedFloorResidues, Is.EqualTo(0));
#endif
        }

        [Test]
        public void AfterImageDriver_CapturesAndFadesSimpleSpriteWithoutPoolLeaks()
        {
            var root = new GameObject("AfterImageActor");
            var sr = root.AddComponent<SpriteRenderer>();
            var tex = new Texture2D(4, 4);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 4, 4), Vector2.one * 0.5f);
            sr.sprite = sprite;

            using var driver = new ReplicatedAfterImageDriver(bodyCapacity: 4, weaponCapacity: 2, poolParent: root.transform);
            try
            {
                driver.TriggerCue(new ReplicatedAfterImageCue(0, ReplicatedAfterImageCue.SourceBody, 10), tickDurationSeconds: 0.02f);
                driver.Tick(0.05f, sr);
                Assert.That(driver.ActiveBodyCount, Is.EqualTo(1));

                driver.Clear();
                Assert.That(driver.ActiveBodyCount, Is.EqualTo(0));
                Assert.That(driver.IsWindowActive, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(root);
            }
        }
    }
}
#endif
