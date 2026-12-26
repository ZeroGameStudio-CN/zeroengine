using NUnit.Framework;
using UnityEngine;
using UnityEngine.Tilemaps;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BloodFluidTracksTests
    {
        private static Material MakeOpaqueMat()
            => new(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));

        [Test]
        public void FluidProfiles_OilIsImmuneToInkBlack_WhileBloodRemaps()
        {
            Color bloodPig = BloodFluidProfile.Blood.ResolveShaderPigment();
            Color oilPig = BloodFluidProfile.Oil.ResolveShaderPigment();
            Assert.That(BloodFluidProfile.Blood.RespectsInkPalette, Is.True);
            Assert.That(bloodPig.a, Is.GreaterThan(0.5f));
            Assert.That(BloodFluidProfile.Oil.RespectsInkPalette, Is.False);
            Assert.That(oilPig.a, Is.LessThan(0.5f));
            Assert.That(BloodFluidProfile.Oil.AllowLensOverlay, Is.False);
            Assert.That(oilPig.r, Is.GreaterThan(0.8f));
            Assert.That(oilPig.g, Is.InRange(0.35f, 0.70f));

            Color inkColor = new(0.05f, 0.08f, 0.16f, 1f);
            Color remappedBlood = BloodFluidProfile.Blood.ResolveStainColor(_ => inkColor);
            Color remappedOil = BloodFluidProfile.Oil.ResolveStainColor(_ => inkColor);
            Assert.That(remappedBlood, Is.EqualTo(inkColor));
            Assert.That(remappedOil, Is.EqualTo(BloodFluidProfile.Oil.StainColor));
        }

        [Test]
        public void GeometryProbe_RejectsThinAndNarrow3DDecks_WithoutFallingBackTo2D()
        {
            var room = new GameObject("ZE_DeckProbeRoom");
            var floor2D = new GameObject("Floor2D");
            floor2D.transform.SetParent(room.transform, false);
            floor2D.transform.position = new Vector3(0f, -0.5f, 0f);
            floor2D.AddComponent<BoxCollider2D>().size = new Vector2(20f, 1f);
            Physics2D.SyncTransforms();

            var probe = new BloodGeometryProbe();
            try
            {
                // Pure 2D room -> No3DGeometry (allowed to use verified 2D strip).
                Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, ~0, 0, null, out _, out _),
                    Is.EqualTo(BloodDeckProbeOutcome.No3DGeometry));

                // Add razor-thin 1U (0.0625m) 3D slab (no 3D collider) -> RejectedBy3DBounds, NEVER No3DGeometry!
                var razor = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(razor.GetComponent<Collider>());
                razor.transform.SetParent(room.transform, false);
                razor.transform.position = new Vector3(0f, -0.05f, 0f);
                razor.transform.localScale = new Vector3(4f, 0.1f, PixelBloodInk.Unit);
                razor.GetComponent<MeshRenderer>().sharedMaterial = MakeOpaqueMat();
                probe.Invalidate();
                Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, ~0, 0, null, out _, out _),
                    Is.EqualTo(BloodDeckProbeOutcome.RejectedBy3DBounds));

                // Replace with 3m deep walkable deck -> Supported3D with exact 2U safety margin on both ends.
                razor.transform.localScale = new Vector3(4f, 0.1f, 3.0f);
                probe.Invalidate();
                Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, ~0, 0, null, out float minZ, out float maxZ),
                    Is.EqualTo(BloodDeckProbeOutcome.Supported3D));
                Assert.That(minZ, Is.EqualTo(-1.5f + BloodGeometryProbe.SafetyMargin).Within(0.01f));
                Assert.That(maxZ, Is.EqualTo(1.5f - BloodGeometryProbe.SafetyMargin).Within(0.01f));
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void GeometryProbe_WallValidation_RejectsRotatedColliderless_AcceptsSlanted3DCollider_AndInvalidatesDisabledWall()
        {
            // Pure rule checks: 0.8 deg yaw on wide 12m cube fails full-span <=1U error check; 0 deg passes.
            Quaternion yaw08 = Quaternion.Euler(0f, 0.8f, 0f);
            Assert.That(BloodGeometryProbe.IsAxisAlignedVerticalBox(yaw08 * Vector3.right, yaw08 * Vector3.up, yaw08 * Vector3.forward, new Vector3(12f, 4f, 0.3f)), Is.False);
            Assert.That(BloodGeometryProbe.IsAxisAlignedVerticalBox(Vector3.right, Vector3.up, Vector3.forward, new Vector3(12f, 4f, 0.3f)), Is.True);
            Assert.That(BloodGeometryProbe.QualifiesAsColliderlessPlanarWall("RubblePile", "", "Cube", 1, new Vector3(4f, 4f, 0.3f), Vector3.right, Vector3.up, Vector3.forward), Is.False);
            Assert.That(BloodGeometryProbe.QualifiesAsColliderlessPlanarWall("BrickWall", "", "Cube", 1, new Vector3(4f, 4f, 0.3f), Vector3.right, Vector3.up, Vector3.forward), Is.True);

            var room = new GameObject("ZE_WallProbeRoom");
            var mat = MakeOpaqueMat();
            try
            {
                // 1) Collider-less vertical wall -> hits when enabled, misses immediately when disabled (IsSurfaceLive).
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.name = "BrickWall";
                Object.DestroyImmediate(wall.GetComponent<Collider>());
                wall.transform.SetParent(room.transform, false);
                wall.transform.position = new Vector3(0f, 1.5f, 3.0f);
                wall.transform.localScale = new Vector3(6f, 4f, 0.3f);
                wall.GetComponent<MeshRenderer>().sharedMaterial = mat;

                var probe = new BloodGeometryProbe();
                Assert.That(probe.TryProbeBackdropPoint(room.transform, new Vector3(0f, 1.5f, 0f), 10f, 0, null, out float hz, out _, out _, out _), Is.True);
                Assert.That(hz, Is.EqualTo(2.85f).Within(0.02f));

                wall.SetActive(false);
                Assert.That(probe.TryProbeBackdropPoint(room.transform, new Vector3(0f, 1.5f, 0f), 10f, 0, null, out _, out _, out _, out _, refreshCache: false), Is.False);

                // 2) 30-degree slanted wall WITH 3D collider -> accepted via Physics.Raycast with exact normal & rotation.
                var slanted = GameObject.CreatePrimitive(PrimitiveType.Cube);
                slanted.name = "SlantedStoneWall";
                slanted.transform.SetParent(room.transform, false);
                slanted.transform.position = new Vector3(0f, 1.5f, 3.0f);
                slanted.transform.rotation = Quaternion.Euler(0f, 30f, 0f);
                slanted.transform.localScale = new Vector3(6f, 4f, 0.3f);
                slanted.GetComponent<MeshRenderer>().sharedMaterial = mat;
                Physics.SyncTransforms();

                Assert.That(probe.TryProbeBackdropPoint(room.transform, new Vector3(0f, 1.5f, 0f), 10f, 0, null, out _, out var sn, out var srot, out _), Is.True);
                Assert.That(Quaternion.Angle(srot, Quaternion.identity), Is.GreaterThan(20f));
                Assert.That(sn.z, Is.LessThan(-0.7f));
            }
            finally
            {
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void FluidTracks_MultiFluidIsolation_BloodAndOilCoexist_OilTracksAmberFootprints_AndSurvivesInkBlack()
        {
            var room = new GameObject("ZE_MultiFluidRoom");
            var mat = MakeOpaqueMat();
            var floor2D = new GameObject("Floor2D");
            floor2D.transform.SetParent(room.transform, false);
            floor2D.transform.position = new Vector3(0f, -0.5f, 0f);
            floor2D.AddComponent<BoxCollider2D>().size = new Vector2(30f, 1f);

            var deck3D = GameObject.CreatePrimitive(PrimitiveType.Cube);
            deck3D.name = "WalkDeck3D";
            deck3D.transform.SetParent(room.transform, false);
            deck3D.transform.position = new Vector3(0f, -0.05f, 0f);
            deck3D.transform.localScale = new Vector3(30f, 0.1f, 4.0f);
            deck3D.GetComponent<MeshRenderer>().sharedMaterial = mat;

            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "BackBrickWall";
            wall.transform.SetParent(room.transform, false);
            wall.transform.position = new Vector3(0f, 2f, 3.5f);
            wall.transform.localScale = new Vector3(24f, 6f, 0.3f);
            wall.GetComponent<MeshRenderer>().sharedMaterial = mat;
            Physics.SyncTransforms();
            Physics2D.SyncTransforms();

            float simNow = 10f;
            using var ctx = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
                GameplayNow = () => simNow,
            };
            try
            {
                ctx.SetArtDirection(BloodArtDirection.KatanaCrisp);
                var tracks = ctx.GetOrCreateFluidTracks(room.transform);
                Assert.That(tracks, Is.Not.Null);

                // Emit Blood death on the left and Robot Oil death on the right simultaneously!
                tracks.EmitSpray(new Vector3(-3f, 1f, 0f), Vector2.right, isDeath: true, intensity: 1f, BloodFluidProfile.Blood, room.transform);
                tracks.EmitSpray(new Vector3(4f, 1f, 0f), Vector2.right, isDeath: true, intensity: 1f, BloodFluidProfile.Oil, room.transform);

                Assert.That(tracks.DeathWalls, Is.EqualTo(2));
                Assert.That(tracks.FloorReceivers, Is.EqualTo(2));
                Assert.That(tracks.Contacts.ActiveFloorPatches, Is.EqualTo(2));

                // Advance past flight arrival so floor patches become wet and airborne drops clear cleanly.
                simNow += 0.8f;
                tracks.Advance(0.05f, 0.8f);
                tracks.Contacts.Refresh(simNow);

                // Verify stepping onto the Oil floor patch charges the sole with Oil (NOT Blood!).
                bool oilTouched = tracks.Contacts.Touching(new Vector3(5.0f, 0f, 0f), Vector2.up, simNow, out var touchedFluid);
                Assert.That(oilTouched, Is.True, "Arrived Oil floor patch must register wet contact.");
                Assert.That(touchedFluid.Id, Is.EqualTo(BloodFluidProfile.Oil.Id));

                // Charge sole via Oil wet zone and walk 5 steps -> exactly 4 Oil footprints, 5th step dry!
                tracks.Contacts.AddZone(new Vector3(10f, 0f, 0f), 0.6f, 5f, simNow, BloodFluidProfile.Oil);
                tracks.StepActor(new Vector2(10f, 0f), true, Vector2.up, new Vector2(10f, 0f), 0f, 0f, 1f, false, simNow, room.transform); // prime
                tracks.StepActor(new Vector2(10.05f, 0f), true, Vector2.up, new Vector2(10.05f, 0f), 0f, 3f, 1f, true, simNow, room.transform);
                tracks.StepActor(new Vector2(10.85f, 0f), true, Vector2.up, new Vector2(10.85f, 0f), 0f, 3f, 1f, true, simNow, room.transform);
                // Force an Oil sole refill, then walk 5 dry steps well inside the [-15, +15] deck (-13 -> -7).
                tracks.Sole = default;
                tracks.ChargeSole(4, BloodFluidProfile.Oil);
                Assert.That(tracks.ActiveSoleFluid.Id, Is.EqualTo(BloodFluidProfile.Oil.Id));
                tracks.StepActor(new Vector2(-13f, 0f), true, Vector2.up, new Vector2(-13f, 0f), 0f, 4f, 1f, false, simNow, room.transform); // prime
                for (int s = 1; s <= 5; s++)
                {
                    float x = -13f + s * 1.2f;
                    tracks.StepActor(new Vector2(x, 0f), true, Vector2.up, new Vector2(x, 0f), 0f, 4f, 1f, true, simNow, room.transform);
                }
                Assert.That(tracks.Prints, Is.EqualTo(4), "Exactly 4 footprints per wet charge.");
                Assert.That(tracks.Remaining, Is.Zero);

                // Toggle InkBlack palette -> zero-dt sync updates WallDepthParams.z while Oil print keeps Pigment.a == 0!
                tracks.Advance(0.05f, 0.05f);
                ctx.UseInkPalette = true;
                var props = new MaterialPropertyBlock();
                int oilPrintsChecked = 0;
                foreach (var mr in room.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (mr.name != "Footprint" || !mr.enabled) continue;
                    mr.GetPropertyBlock(props);
                    Assert.That(props.GetVector("_WallDepthParams").z, Is.GreaterThan(0.5f), "Zero-dt palette sync must update active prints.");
                    Assert.That(props.GetVector("_PigmentColor").w, Is.LessThan(0.5f), "Oil footprints must stay immune to InkBlack (pigment.a == 0).");
                    oilPrintsChecked++;
                }
                Assert.That(oilPrintsChecked, Is.EqualTo(4));

                // Expire after 3.5s lifeDt cleanly.
                tracks.Advance(0.05f, 3.6f);
                Assert.That(tracks.VisiblePrints, Is.Zero, "Footprints must expire after 3.5s lifeDt.");
            }
            finally
            {
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void FootstepAudioTracker_EnforcesLandDominance_Cooldowns_StickyCap_AndWaterJumpExclusions()
        {
            var audio = new BloodFootstepAudioTracker();

            Assert.That(audio.TryEvaluate(1, 1, 1.0f, BloodFootstepKind.Jump, false, true, 4, out _, out var r1), Is.False);
            Assert.That(r1, Is.EqualTo("jump_excluded"));

            Assert.That(audio.TryEvaluate(1, 1, 1.0f, BloodFootstepKind.Walk, true, true, 4, out _, out var r2), Is.False);
            Assert.That(r2, Is.EqualTo("water_terrain"));

            // Landing in wet blood suppresses dry audio and blocks trailing walk for 110ms.
            Assert.That(audio.TryEvaluate(1, 1, 2.0f, BloodFootstepKind.Land, false, true, 4, out var landCue, out _), Is.True);
            Assert.That(landCue.SuppressDryTerrainAudio, Is.True);
            Assert.That(landCue.IsWetBlood, Is.True);

            Assert.That(audio.TryEvaluate(1, 1, 2.05f, BloodFootstepKind.Walk, false, true, 4, out var blockedCue, out var r3), Is.False);
            Assert.That(r3, Is.EqualTo("land_priority_window"));
            Assert.That(blockedCue.SuppressDryTerrainAudio, Is.True);

            // Exactly 3 decaying sticky dry steps, 4th dry step stays clean.
            float t = 2.30f;
            float prevVol = 1f;
            for (int i = 1; i <= 3; i++)
            {
                Assert.That(audio.TryEvaluate(1, 1, t, BloodFootstepKind.Walk, false, false, 4, out var sc, out _), Is.True);
                Assert.That(sc.StickyStepIndex, Is.EqualTo(i));
                Assert.That(sc.Volume, Is.LessThan(prevVol));
                prevVol = sc.Volume;
                t += 0.25f;
            }
            Assert.That(audio.TryEvaluate(1, 1, t, BloodFootstepKind.Walk, false, false, 1, out _, out var r4), Is.False);
            Assert.That(r4, Is.EqualTo("dry_clean"));
        }

        [Test]
        public void NarrowLedgeFootprintFitting_StepsDown24To16To8_AndRejectsSub10U()
        {
            Assert.That(BloodFluidTracks.TryFitSoleOnDeck(Vector3.zero, true, -1.0f, 1.0f, out _, out var s24), Is.True);
            Assert.That(s24.y, Is.EqualTo(24f * PixelBloodInk.Unit).Within(0.001f));

            Assert.That(BloodFluidTracks.TryFitSoleOnDeck(Vector3.zero, true, -0.60f, 0.60f, out _, out var s16), Is.True);
            Assert.That(s16.y, Is.EqualTo(16f * PixelBloodInk.Unit).Within(0.001f));

            Assert.That(BloodFluidTracks.TryFitSoleOnDeck(Vector3.zero, true, -0.35f, 0.35f, out _, out var s8), Is.True);
            Assert.That(s8.y, Is.EqualTo(8f * PixelBloodInk.Unit).Within(0.001f));

            Assert.That(BloodFluidTracks.TryFitSoleOnDeck(Vector3.zero, true, -0.25f, 0.25f, out _, out _), Is.False);
        }

        [Test]
        public void OwnedFloorPatches_RevokeImmediatelyOnSlotRecycleAndClearRoom()
        {
            var room = new GameObject("ZE_PatchLifecycleRoom");
            float simNow = 1f;
            using var ctx = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                GameplayNow = () => simNow,
            };
            try
            {
                var tracks = ctx.GetOrCreateFluidTracks(room.transform);
                bool Span(float x, float fy, float rz, out float mn, out float mx) { mn = -2f; mx = 2f; return true; }
                // Emit 7 deaths across 6 death slots -> slot 0 recycles and revokes old patch!
                for (int i = 0; i < 7; i++)
                {
                    tracks.EmitSprayWithProbes(new Vector3(i * 15f, 1f, 0f), Vector2.right, (uint)(100 + i),
                        true, 0f, true, 1f, BloodFluidProfile.Blood, simNow, null, Span);
                }
                simNow += 1.0f;
                tracks.Contacts.Refresh(simNow);
                Assert.That(tracks.Contacts.ActiveFloorPatches, Is.LessThanOrEqualTo(BloodFluidTracks.DeathSlotCount));
                Assert.That(tracks.Contacts.Touching(new Vector3(0.5f, 0f, 0f), Vector2.up, simNow, out _), Is.False,
                    "Recycled death slot 0 must have revoked its old floor wet patch at x=0.");

                tracks.ClearRoom();
                tracks.Audio.Reset(bumpRoomGeneration: true);
                tracks.RebaseOnRoomEntry(0);
                Assert.That(tracks.Contacts.ActiveFloorPatches, Is.Zero);
                Assert.That(tracks.Remaining, Is.Zero);
                Assert.That(tracks.Audio.StickyBudget, Is.Zero);

                // Suppressing legacy death floor puddles avoids double-layering underneath BloodFloorImpacts.
                ctx.SetArtDirection(BloodArtDirection.KatanaCrisp);
                ctx.DeathFloorPuddleEnabled = false;
                ctx.OnDeathBurst(new Vector3(0f, 1f, 0f), Vector2.right, Vector2.one * PixelBloodInk.Unit, 77u);
                Assert.That(ctx.ActiveFloorPuddles, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(room);
            }
        }
    }
}
