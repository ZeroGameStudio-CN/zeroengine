using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class BloodFloorResidueAndMultiSoleTests
    {
        [Test]
        public void FloorResidue_UpsertUpdateAndRemove_PreservesSingleKeyedSlot()
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.That(shader, Is.Not.Null);
            var resources = new BloodVisualResources(shader, shader, null, shader, shader, shader);
            using var context = new BloodVisualContext(resources)
            {
                TerrainMask = 0
            };
            context.SetArtDirection(BloodArtDirection.KatanaCrisp);

            var residue = new BloodFloorResidue(
                localId: 42u,
                position: new Vector3(1.5f, 0f, 0f),
                normal: Vector3.up,
                size: new Vector2(1.2f, 1.1f),
                pixelSize: new Vector2(0.0625f, 0.0625f),
                fluid: BloodFluidProfile.Blood,
                seed: 777u,
                age: 2f,
                holdSeconds: 10f,
                fadeSeconds: 2.8f);
            Assert.That(residue.IsValid, Is.True);

            Assert.That(context.UpsertFloorResidue(residue), Is.True);
            Assert.That(context.ActiveFloorPuddles, Is.EqualTo(1));
            Assert.That(context.ActiveKeyedFloorResidues, Is.EqualTo(1));

            // Updating the same LocalId must mutate in place rather than allocating a second slot.
            var updated = new BloodFloorResidue(
                localId: 42u,
                position: new Vector3(1.75f, 0f, 0f),
                normal: Vector3.up,
                size: new Vector2(1.4f, 1.3f),
                pixelSize: new Vector2(0.0625f, 0.0625f),
                fluid: BloodFluidProfile.Oil,
                seed: 777u,
                age: 3f,
                holdSeconds: 10f,
                fadeSeconds: 2.8f);
            Assert.That(context.UpsertFloorResidue(updated), Is.True);
            Assert.That(context.ActiveFloorPuddles, Is.EqualTo(1));
            Assert.That(context.ActiveKeyedFloorResidues, Is.EqualTo(1));

            // Expired residue upsert removes the keyed slot cleanly.
            var expired = new BloodFloorResidue(
                localId: 42u,
                position: new Vector3(1.75f, 0f, 0f),
                normal: Vector3.up,
                size: new Vector2(1.4f, 1.3f),
                pixelSize: new Vector2(0.0625f, 0.0625f),
                fluid: BloodFluidProfile.Oil,
                seed: 777u,
                age: 13f,
                holdSeconds: 10f,
                fadeSeconds: 2.8f);
            Assert.That(expired.IsValid, Is.False);
            Assert.That(context.UpsertFloorResidue(expired), Is.False);
            Assert.That(context.ActiveKeyedFloorResidues, Is.EqualTo(0));
            Assert.That(context.ActiveFloorPuddles, Is.EqualTo(0));
        }

        [Test]
        public void FluidTracks_MultiActorIndependentSoles_DoNotInterfere()
        {
            var shader = Shader.Find("Sprites/Default");
            Assert.That(shader, Is.Not.Null);
            var resources = new BloodVisualResources(shader, shader, null, shader, shader, shader);
            using var context = new BloodVisualContext(resources)
            {
                TerrainMask = 0
            };
            var tracks = context.GetOrCreateFluidTracks();
            Assert.That(tracks, Is.Not.Null);

            // Place a wet zone near x=0; actor A steps in it while actor B stays dry at x=10.
            tracks.Contacts.AddZone(Vector3.zero, 1.2f, 10f, 0f, BloodFluidProfile.Blood);

            BloodSole soleA = default;
            BloodSole soleB = default;
            var audioA = new BloodFootstepAudioTracker();
            var audioB = new BloodFootstepAudioTracker();

            // Prime both actors, then walk 0.85 units so each triggers a grounded Walk stride.
            tracks.StepActor(ref soleA, audioA, new Vector2(-0.6f, 0f), true, Vector2.up, new Vector2(-0.6f, 0f), 0f, 3f, 1f, false, 0.05f);
            tracks.StepActor(ref soleA, audioA, new Vector2(0.25f, 0f), true, Vector2.up, new Vector2(0.25f, 0f), 0f, 3f, 1f, true, 0.10f);

            tracks.StepActor(ref soleB, audioB, new Vector2(9.4f, 0f), true, Vector2.up, new Vector2(9.4f, 0f), 0f, 3f, 1f, false, 0.05f);
            tracks.StepActor(ref soleB, audioB, new Vector2(10.25f, 0f), true, Vector2.up, new Vector2(10.25f, 0f), 0f, 3f, 1f, true, 0.10f);

            Assert.That(soleA.Remaining, Is.GreaterThan(0), "Actor A stepped in the wet zone and should have wet soles.");
            Assert.That(soleB.Remaining, Is.EqualTo(0), "Actor B stayed on dry ground and must not inherit Actor A's wet soles.");
            Assert.That(tracks.Sole.Remaining, Is.EqualTo(0), "Default single-player Sole must remain untouched when stepping independent actor soles.");
        }

        [Test]
        public void GeometryProbe_LowerStepCache_FiltersExcludedNamesAndRespectsLiveDeactivation()
        {
            var root = new GameObject("ProbeCacheRoom");
            GameObject deckObj = null;
            GameObject wallNamedObj = null;
            try
            {
                deckObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                deckObj.name = "LowerSteelDeck";
                deckObj.transform.SetParent(root.transform, false);
                deckObj.transform.position = new Vector3(0f, -1.5f, -2.5f);
                deckObj.transform.localScale = new Vector3(4f, 0.5f, 3f);

                wallNamedObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wallNamedObj.name = "BackWallProp";
                wallNamedObj.transform.SetParent(root.transform, false);
                wallNamedObj.transform.position = new Vector3(0f, -1.5f, -2.5f);
                wallNamedObj.transform.localScale = new Vector3(4f, 0.5f, 3f);
                // Remove colliders so name-based lower-deck filtering is exercised.
                Object.DestroyImmediate(deckObj.GetComponent<Collider>());
                Object.DestroyImmediate(wallNamedObj.GetComponent<Collider>());

                var probe = new BloodGeometryProbe();
                probe.BindRoot(root.transform);

                // Valid lower deck supports its surface pixel; excluded wall-named mesh does not.
                Assert.That(probe.IsLowerStepPixelSupported(root.transform, 0f, -1.25f, -2.5f, 0, null, 0f), Is.True);
                Assert.That(probe.TryProbeLowerStepSurface(root.transform, new Vector3(0f, -0.5f, -2.5f), new Vector3(0f, -2.0f, -2.5f), 0f, 0, null, out var hit, out _), Is.True);
                Assert.That(hit.y, Is.EqualTo(-1.25f).Within(0.01f));

                // Deactivating the deck must immediately stop supporting hits even without re-scanning.
                deckObj.SetActive(false);
                Assert.That(probe.IsLowerStepPixelSupported(root.transform, 0f, -1.25f, -2.5f, 0, null, 0f), Is.False);
                Assert.That(probe.TryProbeLowerStepSurface(root.transform, new Vector3(0f, -0.5f, -2.5f), new Vector3(0f, -2.0f, -2.5f), 0f, 0, null, out _, out _), Is.False);

                // Re-activating restores detection cleanly.
                deckObj.SetActive(true);
                Assert.That(probe.IsLowerStepPixelSupported(root.transform, 0f, -1.25f, -2.5f, 0, null, 0f), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
