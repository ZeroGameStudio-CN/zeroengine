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

                // Art deck offset 15cm below 2D collider -> still recognized as Supported3D with full 3D depth.
                razor.transform.position = new Vector3(0f, -0.20f, 0f); // max.y = -0.15
                razor.transform.localScale = new Vector3(4f, 0.1f, 4.4f);
                probe.Invalidate();
                Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, ~0, 0, null, out float offMinZ, out float offMaxZ),
                    Is.EqualTo(BloodDeckProbeOutcome.Supported3D));
                Assert.That(offMaxZ - offMinZ, Is.GreaterThan(4.0f));

                // Walkable platform with baked low side guardrail (+0.95m above floorY) spanning refZ -> still Supported3D.
                razor.name = "SM_Bld_MetalWalkway_01";
                razor.transform.position = new Vector3(0f, 0.35f, 0f); // min.y = -0.25, max.y = +0.95
                razor.transform.localScale = new Vector3(4f, 1.2f, 4.6f);
                probe.Invalidate();
                Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, ~0, 0, null, out float railMinZ, out float railMaxZ),
                    Is.EqualTo(BloodDeckProbeOutcome.Supported3D));
                Assert.That(railMaxZ - railMinZ, Is.GreaterThan(4.2f));

                // BloodFloorImpacts paints rich Z span across the verified 4.6m 3D deck without overhanging bounds.
                var burst = new BloodDepthBurst();
                burst.Launch(new Vector3(0f, 1.0f, 0f), new Vector2(1f, 0.3f), 42u, 0f, true, railMinZ, railMaxZ);
                var floorImpacts = new BloodFloorImpacts();
                bool Span(float x, float fy, float rz, out float mn, out float mx)
                {
                    mn = railMinZ; mx = railMaxZ; return true;
                }
                floorImpacts.BuildSupportColumns(new Vector3(0.95f, 0f, 0f), 0f, 0f, Span);
                burst.ResolveFloorHits(p => floorImpacts.IsWorldPointSupported(new Vector3(0.95f, 0f, 0f), p.x, p.z));
                floorImpacts.Paint(burst, new Vector3(0.95f, 0f, 0f), isHit: false, floorY: 0f);
                Assert.That(floorImpacts.Impacts, Is.GreaterThanOrEqualTo(50));
                Assert.That(floorImpacts.PaintedMaxZ - floorImpacts.PaintedMinZ, Is.GreaterThan(3.0f));
                Assert.That(floorImpacts.PaintedMinZ, Is.GreaterThanOrEqualTo(railMinZ - 0.001f));
                Assert.That(floorImpacts.PaintedMaxZ, Is.LessThanOrEqualTo(railMaxZ + 0.001f));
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

        [Test]
        public void StaticBatchedRoom_RecoversSourceCubesForFloorWallAndLowerStepOcclusion()
        {
            var room = new GameObject("ZE_StaticBatchedRoom");
            var opaqueMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            try
            {
                // Simulate RoomStaticBatchBinding: one live Chunk_ mesh covering disabled source Cube renderers.
                var env = new GameObject("__CombinedStaticEnv"); env.transform.SetParent(room.transform, false);
                var chunk = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chunk.name = "Chunk_000_EnvOpt";
                chunk.transform.SetParent(env.transform, false);
                chunk.transform.position = new Vector3(0f, 0f, 0f);
                chunk.transform.localScale = new Vector3(24f, 16f, 24f);
                Object.DestroyImmediate(chunk.GetComponent<Collider>());
                chunk.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                GameObject MakeDisabledCube(string name, Vector3 pos, Vector3 scale)
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    go.name = name;
                    go.transform.SetParent(room.transform, false);
                    go.transform.position = pos;
                    go.transform.localScale = scale;
                    Object.DestroyImmediate(go.GetComponent<Collider>());
                    var mr = go.GetComponent<MeshRenderer>();
                    mr.sharedMaterial = opaqueMat;
                    mr.enabled = false;
                    return go;
                }

                // Upper walkway topY=3.0, Z=[-2.2, +2.2]; lower step topY=2.0, Z=[-8.0, +1.0] (overlaps under walkway); back wall frontZ=4.5.
                MakeDisabledCube("Cube (36)", new Vector3(0f, -1.0f, 0f), new Vector3(16f, 8f, 4.4f));
                MakeDisabledCube("Cube (67)", new Vector3(0f, -2.0f, -3.5f), new Vector3(12f, 8f, 9.0f));
                MakeDisabledCube("Cube (109)", new Vector3(0f, 4.0f, 7.5f), new Vector3(10f, 8f, 6.0f));

                var probe = new BloodGeometryProbe();
                var outcome = probe.ProbeFloorColumn(room.transform, 0f, 3.0f, 0f, 0, 0, null, out float mn, out float mx);
                Assert.That(outcome, Is.EqualTo(BloodDeckProbeOutcome.Supported3D));
                Assert.That(mx - mn, Is.GreaterThan(3.8f), "Disabled batched walkway Cube must yield full 3D Z span.");

                Assert.That(probe.TryProbeWallSurface(room.transform, new Vector3(0f, 4f, 0f), Vector2.right, 15f, true, 0, null,
                    out var wallPt, out _, out _, out _, refreshCache: false), Is.True);
                Assert.That(wallPt.z, Is.EqualTo(4.5f).Within(0.15f));

                Assert.That(probe.HasLowerStepsNear(room.transform, new Vector3(0f, 4f, 0f), 3.0f, 0, null, refreshCache: false), Is.True);
                Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, 2.0f, -5.0f, 0, null), Is.True,
                    "Exposed foreground part of lower step must accept splatter pixels.");
                Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, 2.0f, -1.0f, 0, null), Is.False,
                    "Buried part of lower step underneath upper walkway must be occluded.");
            }
            finally
            {
                Object.DestroyImmediate(room);
                Object.DestroyImmediate(opaqueMat);
            }
        }

        [Test]
        public void OilParticleHierarchy_MutesCollisionPuddleSubEmitter_KeepsBirthSubEmitter_AndRestoresOnClear()
        {
            var hostGo = new GameObject("OilHost");
            var birthChildGo = new GameObject("Cube");
            var puddleChildGo = new GameObject("Blood");
            birthChildGo.transform.SetParent(hostGo.transform, false);
            puddleChildGo.transform.SetParent(hostGo.transform, false);
            try
            {
                var hostPs = hostGo.AddComponent<ParticleSystem>();
                var birthPs = birthChildGo.AddComponent<ParticleSystem>();
                var puddlePs = puddleChildGo.AddComponent<ParticleSystem>();
                var col = hostPs.collision;
                col.enabled = true;
                col.type = ParticleSystemCollisionType.World;
                col.mode = ParticleSystemCollisionMode.Collision2D;

                var sub = hostPs.subEmitters;
                sub.enabled = true;
                sub.AddSubEmitter(birthPs, ParticleSystemSubEmitterType.Birth, ParticleSystemSubEmitterProperties.InheritNothing, 1f);
                sub.AddSubEmitter(puddlePs, ParticleSystemSubEmitterType.Death, ParticleSystemSubEmitterProperties.InheritNothing, 1f);

                var contacts = new BloodFluidContacts { Defer2DLanding = true };
                Assert.That(contacts.AddParticleHierarchy(hostGo, BloodFluidProfile.Oil), Is.True);
                Assert.That(contacts.MutedCollisionSubEmitters, Is.EqualTo(1));
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(0), Is.EqualTo(1f).Within(0.001f),
                    "Birth burst cube sub-emitter must stay active.");
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(1), Is.EqualTo(0f).Within(0.001f),
                    "2D-collision/death flat puddle sub-emitter must be muted when depth-projected tracks are active.");

                contacts.Clear();
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(1), Is.EqualTo(1f).Within(0.001f),
                    "Pooled sub-emitter probability must restore cleanly on Clear.");

                // Deactivating a pooled host restores probability immediately during RetireDeferred2DLandings without needing Clear().
                Assert.That(contacts.AddParticleHierarchy(hostGo, BloodFluidProfile.Oil), Is.True);
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(1), Is.EqualTo(0f).Within(0.001f));
                hostGo.SetActive(false);
                contacts.RetireDeferred2DLandings();
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(1), Is.EqualTo(1f).Within(0.001f),
                    "Inactive pooled stream must restore muted sub-emitter probability immediately.");
                Assert.That(contacts.TrackedMutedSubEmitters, Is.EqualTo(0));

                // Destroyed host must be purged from mutedSubs on Refresh() so long sessions never leak dead entries.
                hostGo.SetActive(true);
                Assert.That(contacts.AddParticleHierarchy(hostGo, BloodFluidProfile.Oil), Is.True);
                Assert.That(contacts.TrackedMutedSubEmitters, Is.EqualTo(1));
                Object.DestroyImmediate(hostGo);
                hostGo = null;
                contacts.Refresh(1f);
                Assert.That(contacts.TrackedMutedSubEmitters, Is.EqualTo(0),
                    "Destroyed ParticleSystem must not leak dead MutedSub entries.");
            }
            finally
            {
                if (hostGo) Object.DestroyImmediate(hostGo);
            }
        }

        [Test]
        public void ThinUpperCatwalk_OccludesLowerStepBeneathIt_WhileHighCeilingDoesNot()
        {
            var room = new GameObject("ZE_ThinCatwalkRoom");
            var opaqueMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            try
            {
                // Thin upper catwalk slab y=[2.8..3.0] with BoxCollider, 2.0m above lower step y=[0.8..1.0], plus ceiling y=[7.0..8.0].
                var catwalk = GameObject.CreatePrimitive(PrimitiveType.Cube);
                catwalk.name = "SM_Catwalk_Thin";
                catwalk.transform.SetParent(room.transform, false);
                catwalk.transform.position = new Vector3(0f, 2.9f, 0f);
                catwalk.transform.localScale = new Vector3(12f, 0.2f, 4.0f);
                catwalk.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                var lowerStep = GameObject.CreatePrimitive(PrimitiveType.Cube);
                lowerStep.name = "SM_LowerStep_01";
                lowerStep.transform.SetParent(room.transform, false);
                lowerStep.transform.position = new Vector3(0f, 0.9f, -3.5f);
                lowerStep.transform.localScale = new Vector3(10f, 0.2f, 8.0f);
                Object.DestroyImmediate(lowerStep.GetComponent<Collider>());
                lowerStep.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                var ceiling = GameObject.CreatePrimitive(PrimitiveType.Cube);
                ceiling.name = "SM_Ceiling_01";
                ceiling.transform.SetParent(room.transform, false);
                ceiling.transform.position = new Vector3(0f, 7.5f, -3.5f);
                ceiling.transform.localScale = new Vector3(14f, 1.0f, 12f);
                Object.DestroyImmediate(ceiling.GetComponent<Collider>());
                ceiling.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                Physics.SyncTransforms();
                var probe = new BloodGeometryProbe();
                probe.BindRoot(room.transform);
                Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, 1.0f, 0f, 0, null, upperFloorY: 3.0f), Is.False,
                    "Thin catwalk 2.0m above lower step must occlude the buried area beneath it.");
                Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, 1.0f, -5.0f, 0, null, upperFloorY: 3.0f), Is.True,
                    "High ceiling above upperFloorY must not occlude exposed foreground lower step.");
            }
            finally
            {
                Object.DestroyImmediate(room);
                Object.DestroyImmediate(opaqueMat);
            }
        }

        [Test]
        public void OversizedMergedChunkAndSideLowerPlatform_DoNotWidenWalkwayZOrTriggerLowerStepSpray()
        {
            var room = new GameObject("ZE_BridgeOversizedChunkRoom");
            var opaqueMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            try
            {
                // Real 4.8m-deep bridge slab at y=13.0, z=[-2.4..+2.4]
                var bridge = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bridge.name = "F1_0010-mesh_S09_X0_012";
                bridge.transform.SetParent(room.transform, false);
                bridge.transform.position = new Vector3(0f, 12.85f, 0f);
                bridge.transform.localScale = new Vector3(30f, 0.30f, 4.8f);
                Object.DestroyImmediate(bridge.GetComponent<Collider>());
                bridge.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                // Giant merged room chunk whose AABB top touches y=13.0 but spans 120m in Z -> must NOT widen walkway Z.
                var giantChunk = GameObject.CreatePrimitive(PrimitiveType.Cube);
                giantChunk.name = "F1_0010-mesh_S05_X0_006";
                giantChunk.transform.SetParent(room.transform, false);
                giantChunk.transform.position = new Vector3(0f, 8.0f, 20f);
                giantChunk.transform.localScale = new Vector3(120f, 10.0f, 120f);
                Object.DestroyImmediate(giantChunk.GetComponent<Collider>());
                giantChunk.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                // Lower one-way platform tucked under/behind bridge's front edge (b.min.z = -2.2 > upperMinZ - 0.25) -> NOT an exposed foreground step.
                var underPlat = GameObject.CreatePrimitive(PrimitiveType.Cube);
                underPlat.name = "Plane (3)";
                underPlat.transform.SetParent(room.transform, false);
                underPlat.transform.position = new Vector3(0f, 9.0f, -1.0f);
                underPlat.transform.localScale = new Vector3(8f, 0.2f, 2.4f);
                Object.DestroyImmediate(underPlat.GetComponent<Collider>());
                underPlat.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;

                var probe = new BloodGeometryProbe();
                Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 13.0f, 0f, 0, 0, null, out float mn, out float mx),
                    Is.EqualTo(BloodDeckProbeOutcome.Supported3D));
                Assert.That(mn, Is.GreaterThanOrEqualTo(-2.4f), "Oversized 120m chunk must not pull floor minZ off the bridge.");
                Assert.That(mx, Is.LessThanOrEqualTo(2.4f), "Oversized 120m chunk must not pull floor maxZ off the bridge.");

                Assert.That(probe.TryFindLowerStepFrontZ(room.transform, new Vector3(0f, 14.0f, 0f), Vector2.right, 13.0f, mn, 0, null, out _, refreshCache: false),
                    Is.False, "Platform not exposed in front of upper bridge edge must not trigger -8m lower-step spray.");

                // BloodDepthBurst foreground drops must stay tightly bounded to bridge minZ when no lower step exists.
                var burst = new BloodDepthBurst();
                burst.Launch(new Vector3(0f, 14.0f, 0f), Vector2.right, 99u, 13.0f, hasValidFloor: true, floorMinZ: mn, floorMaxZ: mx);
                float farthestFrontZ = 0f;
                for (int i = 0; i < burst.ActiveCount; i++)
                {
                    var d = burst.Drops[i];
                    Vector3 endPos = d.At(d.End);
                    if (endPos.z < farthestFrontZ) farthestFrontZ = endPos.z;
                }
                Assert.That(farthestFrontZ, Is.GreaterThanOrEqualTo(mn - 0.15f),
                    "Foreground airborne spray must not shoot far past bridge front edge into empty air.");
            }
            finally
            {
                Object.DestroyImmediate(room);
                Object.DestroyImmediate(opaqueMat);
            }
        }

        [Test]
        public void FloorSpread_WideZDistribution_StaysStrictlyWithinDeckBounds()
        {
            var burst = new BloodDepthBurst();
            const float deckMinZ = -2.2f, deckMaxZ = 1.9f;
            burst.Launch(new Vector3(0f, 1.0f, 0f), Vector2.right, 137u, 0f, hasValidFloor: true, floorMinZ: deckMinZ, floorMaxZ: deckMaxZ);
            var floor = new BloodFloorImpacts();
            var center = new Vector3(0.95f, 0f, 0f);
            bool Span(float x, float fy, float rz, out float mn, out float mx) { mn = deckMinZ; mx = deckMaxZ; return true; }
            floor.BuildSupportColumns(center, 0f, 0f, Span);
            burst.ResolveFloorHits(p => floor.IsWorldPointSupported(center, p.x, p.z));
            floor.Paint(burst, center, isHit: false, floorY: 0f);

            Assert.That(floor.Impacts, Is.GreaterThanOrEqualTo(60), "Wide-Z death spray must register rich floor impacts.");
            Assert.That(floor.PaintedMaxZ - floor.PaintedMinZ, Is.GreaterThan(3.0f), "Floor Z span must cover the verified deck depth.");
            Assert.That(floor.PaintedMinZ, Is.GreaterThanOrEqualTo(deckMinZ - 0.001f), "Must never overhang front deck bound.");
            Assert.That(floor.PaintedMaxZ, Is.LessThanOrEqualTo(deckMaxZ + 0.001f), "Must never overhang back deck bound.");
        }

        [Test]
        public void BloodFluidTracks_MutesOilDeathPuddleSubEmitters_WithoutRetiringHostParticles()
        {
            var room = new GameObject("ZE_OilMuteModeRoom");
            var hostGo = new GameObject("OilHostDefault");
            var birthGo = new GameObject("Cube");
            var deathGo = new GameObject("Blood");
            birthGo.transform.SetParent(hostGo.transform, false);
            deathGo.transform.SetParent(hostGo.transform, false);
            using var ctx = new BloodVisualContext(BloodVisualResourcesLoader.Load()) { ResidueParent = room.transform };
            try
            {
                var tracks = ctx.GetOrCreateFluidTracks(room.transform);
                Assert.That(tracks.Contacts.Mute2DPuddleSubEmitters, Is.True);
                Assert.That(tracks.Contacts.Defer2DLanding, Is.False);

                var hostPs = hostGo.AddComponent<ParticleSystem>();
                var birthPs = birthGo.AddComponent<ParticleSystem>();
                var deathPs = deathGo.AddComponent<ParticleSystem>();
                var col = hostPs.collision; col.enabled = true; col.type = ParticleSystemCollisionType.World; col.mode = ParticleSystemCollisionMode.Collision2D;
                var sub = hostPs.subEmitters; sub.enabled = true;
                sub.AddSubEmitter(birthPs, ParticleSystemSubEmitterType.Birth, ParticleSystemSubEmitterProperties.InheritNothing, 1f);
                sub.AddSubEmitter(deathPs, ParticleSystemSubEmitterType.Death, ParticleSystemSubEmitterProperties.InheritNothing, 1f);

                Assert.That(tracks.Contacts.AddParticleHierarchy(hostGo, BloodFluidProfile.Oil), Is.True);
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(0), Is.EqualTo(1f).Within(0.001f));
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(1), Is.EqualTo(0f).Within(0.001f));

                hostGo.SetActive(false);
                tracks.Advance(0.05f, 0.05f);
                Assert.That(hostPs.subEmitters.GetSubEmitterEmitProbability(1), Is.EqualTo(1f).Within(0.001f),
                    "Pooled Oil host must restore muted Death sub-emitter immediately upon deactivation.");
            }
            finally
            {
                Object.DestroyImmediate(hostGo);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void DebrisPhysicsAndResidueTtl_SettlesSmoothly_AndAutoDissolvesAfterHold()
        {
            var room = new GameObject("ZE_DebrisTtlRoom");
            var floor = new GameObject("Floor2D");
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.AddComponent<BoxCollider2D>().size = new Vector2(30f, 1f);
            Physics2D.SyncTransforms();

            var burstGo = new GameObject("BurstHost");
            burstGo.transform.position = new Vector3(0f, 1.2f, 0f);
            var view = burstGo.AddComponent<BloodBurstView>();
            using var ctx = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
                WorldEnabled = true,
                DebrisEnabled = true,
                RetainResidue = true,
                ResidueHoldSeconds = 2.0f,
            };
            try
            {
                view.Play(ctx, null, 73u, Vector2.one * PixelBloodInk.Unit, Vector2.right);
                for (int i = 0; i < 60 && view.RetainedDebris == 0; i++)
                    view.Advance(0.05f);

                Assert.That(view.LandedDebris, Is.GreaterThan(0), "Debris must land under weighty bounce physics.");
                Assert.That(view.RetainedDebris, Is.GreaterThan(0), "Settled debris must transfer to BloodResidueStore.");
                Assert.That(BloodResidueStore.RetainedCount(ctx), Is.EqualTo(view.RetainedDebris));

                var store = room.GetComponentInChildren<BloodResidueStore>(true);
                Assert.That(store, Is.Not.Null);
                // Advance past ResidueHoldSeconds (2.0s) -> transitions to retiring; advance past RetirementSeconds (1.6s) -> recycled cleanly.
                store.Advance(2.1f);
                Assert.That(BloodResidueStore.RetainedCount(ctx), Is.Zero);
                Assert.That(BloodResidueStore.RetiringCount(ctx), Is.GreaterThan(0));

                store.Advance(1.8f);
                Assert.That(BloodResidueStore.RetiringCount(ctx), Is.Zero);
                Assert.That(BloodResidueStore.RecycledCount(ctx), Is.EqualTo(view.RetainedDebris));
            }
            finally
            {
                Object.DestroyImmediate(burstGo);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void TightFitProjectionVolumes_ShrinkUnusedBoxBounds_AndPreserveOrganicScatterRandomness()
        {
            var burst = new BloodDepthBurst();
            burst.Launch(new Vector3(0f, 1.0f, 0f), Vector2.right, 317u, 0f, hasValidFloor: true, floorMinZ: -4.4f, floorMaxZ: 3.2f);
            burst.ResolveFloorHits(_ => true);
            int n = 0;
            double sumX = 0, sumZ = 0, sumXX = 0, sumZZ = 0, sumXZ = 0;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            for (int i = BloodDepthBurst.BaseDeathCount; i < burst.ActiveCount; i++)
            {
                var d = burst.Drops[i];
                if (d.Outcome != BloodDropOutcome.Floor) continue;
                var p = d.At(d.End);
                n++; sumX += p.x; sumZ += p.z; sumXX += p.x * p.x; sumZZ += p.z * p.z; sumXZ += p.x * p.z;
                if (p.z < minZ) minZ = p.z; if (p.z > maxZ) maxZ = p.z;
            }
            Assert.That(n, Is.GreaterThan(40));
            Assert.That(maxZ - minZ, Is.GreaterThan(3.5f), "Organic multi-lobe splatter must span wide Z organically.");
            double cov = sumXZ - sumX * sumZ / n;
            double varX = sumXX - sumX * sumX / n, varZ = sumZZ - sumZ * sumZ / n;
            double corr = System.Math.Abs(cov / System.Math.Sqrt(System.Math.Max(1e-6, varX * varZ)));
            Assert.That(corr, Is.LessThan(0.45), $"X/Z floor scatter must not collapse onto a diagonal line (|r|={corr:F3}).");

            var hitBurst = new BloodDepthBurst();
            hitBurst.LaunchHit(new Vector3(0f, 1.0f, 0f), Vector2.right, 99u, 0f, intensity: 0.5f, hasValidFloor: true, floorMinZ: -2.5f, floorMaxZ: 2.5f);
            hitBurst.ResolveFloorHits(_ => true);
            var root = new GameObject("ZE_TightVolRoot");
            using var ctx = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = root.transform,
                TerrainMask = ~0,
            };
            try
            {
                var tracks = ctx.GetOrCreateFluidTracks(root.transform);
                tracks.EmitSprayWithProbes(new Vector3(0f, 1.0f, 0f), Vector2.right, 99u, true, 0f, false, 0.5f, BloodFluidProfile.Blood, 0f,
                    null, (float wx, float fy, float rz, out float lo, out float hi) => { lo = -4f; hi = 4f; return true; }, null);
                var fr = root.GetComponentsInChildren<MeshRenderer>(true);
                MeshRenderer floorR = null;
                for (int i = 0; i < fr.Length; i++) if (fr[i].name == "Floor fluid impact" && fr[i].enabled) { floorR = fr[i]; break; }
                Assert.That(floorR, Is.Not.Null);
                float fullArea = (BloodFloorImpacts.Width * PixelBloodInk.Unit) * (BloodFloorImpacts.Depth * PixelBloodInk.Unit);
                float tightArea = floorR.transform.localScale.x * floorR.transform.localScale.z;
                Assert.That(tightArea, Is.LessThan(fullArea * 0.45f), $"Tight-fit hit volume must shrink wasted XZ overdraw area ({tightArea:F2} vs full {fullArea:F2}).");
                var uvRect = floorR.sharedMaterial.GetVector("_InkUvRect");
                Assert.That(uvRect.z, Is.GreaterThan(0.01f).And.LessThan(0.95f));
                Assert.That(uvRect.w, Is.GreaterThan(0.01f).And.LessThan(0.95f));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void GeometryProbe_QueryScope_MatchesUnscopedResults_HandlesNestingAndInvalidation()
        {
            var room = new GameObject("ZE_QueryScopeRoom");
            var opaqueMat = MakeOpaqueMat();
            try
            {
                GameObject MakeCube(string name, Vector3 pos, Vector3 scale)
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    go.name = name;
                    go.transform.SetParent(room.transform, false);
                    go.transform.position = pos;
                    go.transform.localScale = scale;
                    Object.DestroyImmediate(go.GetComponent<Collider>());
                    go.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;
                    return go;
                }

                MakeCube("WalkDeck_Upper", new Vector3(0f, -0.1f, 0f), new Vector3(16f, 0.2f, 4.4f));
                var step = MakeCube("Step_Lower_01", new Vector3(0f, -1.1f, -3.5f), new Vector3(12f, 0.2f, 6.0f));
                MakeCube("Prop_Excluded_Deco", new Vector3(1f, -1.1f, -4.0f), new Vector3(3f, 0.2f, 3.0f));
                MakeCube("BrickWall_Back", new Vector3(0f, 2.0f, 4.0f), new Vector3(14f, 5.0f, 0.3f));
                for (int i = 0; i < 90; i++)
                    MakeCube($"Tile_{i}", new Vector3(-20f + (i % 15) * 3f, -2.5f, -6f + (i / 15) * 2f), new Vector3(2.5f, 0.2f, 1.8f));

                var probe = new BloodGeometryProbe();
                probe.BindRoot(room.transform);
                Vector3 origin = new(0f, 1.0f, 0f);

                var colU = probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, 0, 0, null, out float mnU, out float mxU, refreshCache: false);
                bool topU = probe.TryResolveVisualFloorTopY(room.transform, 0f, 0f, 0f, 0, null, out float topYU, refreshCache: false);
                bool lowerU = probe.TryFindLowerStepFrontZ(room.transform, origin, Vector2.right, 0f, mnU, 0, null, out float lowZU, refreshCache: false);
                bool segU = probe.TryProbeLowerStepSurface(room.transform, new Vector3(0f, -0.5f, -5.0f), new Vector3(0f, -1.5f, -5.0f), 0f, 0, null, out var hitU, out float fracU);
                bool pxExposedU = probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -5.0f, 0, null, 0f);
                bool pxBuriedU = probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -1.0f, 0, null, 0f);
                bool floorPxU = probe.IsFloorPixelSupported(room.transform, 0f, 0f, 0f, 0f, 0, 0, null, refreshCache: false);
                bool wallU = probe.TryProbeWallSurface(room.transform, origin, Vector2.right, 10f, true, 0, null, out var wPtU, out var wNU, out _, out var wClipU, refreshCache: false);

                Assert.That(lowerU, Is.True);
                Assert.That(pxExposedU, Is.True);
                Assert.That(pxBuriedU, Is.False);
                Assert.That(wallU, Is.True);

                using (probe.BeginQueryScope(room.transform))
                {
                    using (probe.BeginQueryScope(room.transform))
                    {
                        Assert.That(probe.ProbeFloorColumn(room.transform, 0f, 0f, 0f, 0, 0, null, out float mnS, out float mxS, refreshCache: false), Is.EqualTo(colU));
                        Assert.That(mnS, Is.EqualTo(mnU));
                        Assert.That(mxS, Is.EqualTo(mxU));
                        Assert.That(probe.TryResolveVisualFloorTopY(room.transform, 0f, 0f, 0f, 0, null, out float topYS, refreshCache: false), Is.EqualTo(topU));
                        Assert.That(topYS, Is.EqualTo(topYU));
                        Assert.That(probe.TryFindLowerStepFrontZ(room.transform, origin, Vector2.right, 0f, mnS, 0, null, out float lowZS, refreshCache: false), Is.EqualTo(lowerU));
                        Assert.That(lowZS, Is.EqualTo(lowZU));
                        Assert.That(probe.TryProbeLowerStepSurface(room.transform, new Vector3(0f, -0.5f, -5.0f), new Vector3(0f, -1.5f, -5.0f), 0f, 0, null, out var hitS, out float fracS), Is.EqualTo(segU));
                        Assert.That(hitS, Is.EqualTo(hitU));
                        Assert.That(fracS, Is.EqualTo(fracU));
                        Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -5.0f, 0, null, 0f), Is.EqualTo(pxExposedU));
                        Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -1.0f, 0, null, 0f), Is.EqualTo(pxBuriedU));
                        Assert.That(probe.IsFloorPixelSupported(room.transform, 0f, 0f, 0f, 0f, 0, 0, null, refreshCache: false), Is.EqualTo(floorPxU));
                        Assert.That(probe.TryProbeWallSurface(room.transform, origin, Vector2.right, 10f, true, 0, null, out var wPtS, out var wNS, out _, out var wClipS, refreshCache: false), Is.EqualTo(wallU));
                        Assert.That(wPtS, Is.EqualTo(wPtU));
                        Assert.That(wNS, Is.EqualTo(wNU));
                        Assert.That(wClipS, Is.EqualTo(wClipU));
                    }

                    // Outer scope remains active after inner scope disposal; mid-scope BindRoot refreshes snapshot cleanly.
                    Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -5.0f, 0, null, 0f), Is.True);
                    step.SetActive(false);
                    probe.BindRoot(room.transform);
                    Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -5.0f, 0, null, 0f), Is.False);
                }

                // Re-scan with active geometry, then verify consecutive scopes observe live SetActive toggles without rebinding.
                step.SetActive(true);
                probe.BindRoot(room.transform);
                step.SetActive(false);
                using (probe.BeginQueryScope(room.transform))
                    Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -5.0f, 0, null, 0f), Is.False);

                step.SetActive(true);
                using (probe.BeginQueryScope(room.transform))
                    Assert.That(probe.IsLowerStepPixelSupported(room.transform, 0f, -1.0f, -5.0f, 0, null, 0f), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(opaqueMat);
                Object.DestroyImmediate(room);
            }
        }

        [Test]
        public void FloorImpacts_LazySupportColumnsAndQueryScope_MatchEagerUnscopedBitForBit()
        {
            var room = new GameObject("ZE_ParityRoom");
            var opaqueMat = MakeOpaqueMat();
            try
            {
                var floor2D = new GameObject("Floor2D");
                floor2D.transform.SetParent(room.transform, false);
                floor2D.transform.position = new Vector3(0f, -0.5f, 0f);
                floor2D.AddComponent<BoxCollider2D>().size = new Vector2(30f, 1f);

                GameObject MakeCube(string name, Vector3 pos, Vector3 scale)
                {
                    var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    go.name = name;
                    go.transform.SetParent(room.transform, false);
                    go.transform.position = pos;
                    go.transform.localScale = scale;
                    Object.DestroyImmediate(go.GetComponent<Collider>());
                    go.GetComponent<MeshRenderer>().sharedMaterial = opaqueMat;
                    return go;
                }

                MakeCube("WalkDeck_Main", new Vector3(0f, -0.1f, 0f), new Vector3(18f, 0.2f, 4.4f));
                MakeCube("LowerStep_Front", new Vector3(0f, -1.1f, -3.5f), new Vector3(14f, 0.2f, 6.0f));
                MakeCube("Prop_Box", new Vector3(2f, -1.1f, -4.0f), new Vector3(2f, 0.2f, 2f));
                for (int i = 0; i < 60; i++)
                    MakeCube($"Deco_{i}", new Vector3(-15f + (i % 12) * 2.5f, -2.6f, -5f + (i / 12) * 1.8f), new Vector3(2f, 0.2f, 1.5f));
                Physics2D.SyncTransforms();

                var probeRef = new BloodGeometryProbe();
                var probeOpt = new BloodGeometryProbe();
                probeRef.BindRoot(room.transform);
                probeOpt.BindRoot(room.transform);

                var refImpacts = new BloodFloorImpacts();
                var optImpacts = new BloodFloorImpacts();
                var seeds = new uint[] { 17u, 99u, 4051u };
                for (int s = 0; s < seeds.Length; s++)
                {
                    Vector3 origin = new((s - 1) * 1.5f, 1.0f, 0f);
                    Vector2 dir = s % 2 == 0 ? Vector2.right : Vector2.left;
                    float cx = PixelBloodInk.Snap(origin.x + (dir.x >= 0f ? 0.95f : -0.95f));
                    Vector3 center = new(cx, 0f, -1.0f);
                    Vector3 probeCenter = new(cx, 0f, 0f);

                    var burstRef = new BloodDepthBurst();
                    var burstOpt = new BloodDepthBurst();
                    burstRef.Launch(origin, dir, seeds[s], 0f, true, -6.2f, 2.0f);
                    burstOpt.Launch(origin, dir, seeds[s], 0f, true, -6.2f, 2.0f);

                    bool RefSpan(float x, float fy, float rz, out float mn, out float mx) =>
                        probeRef.TryProbeFloorSpanOrVerified2D(room.transform, x, fy, rz, ~0, 0, null, out mn, out mx, refreshCache: false);
                    bool RefUpper(float wx, float fy, float wz) =>
                        probeRef.IsFloorPixelSupported(room.transform, wx, fy, wz, 0f, ~0, 0, null, refreshCache: false);
                    bool RefLower(float wx, float sy, float wz) =>
                        probeRef.IsLowerStepPixelSupported(room.transform, wx, sy, wz, 0, null, 0f);

                    refImpacts.BuildSupportColumns(probeCenter, 0f, 0f, RefSpan);
                    burstRef.ResolveFloorHits(p => refImpacts.IsWorldPointSupported(probeCenter, p.x, p.z) && RefUpper(p.x, 0f, p.z));
                    refImpacts.PaintUnifiedVolume(burstRef, center, false, 0f, 0f, -2.0f, 2.55f, burstRef.FlightDuration, RefUpper, RefLower);

                    using (probeOpt.BeginQueryScope(room.transform))
                    {
                        bool OptSpan(float x, float fy, float rz, out float mn, out float mx) =>
                            probeOpt.TryProbeFloorSpanOrVerified2D(room.transform, x, fy, rz, ~0, 0, null, out mn, out mx, refreshCache: false);
                        bool OptUpper(float wx, float fy, float wz) =>
                            probeOpt.IsFloorPixelSupported(room.transform, wx, fy, wz, 0f, ~0, 0, null, refreshCache: false);
                        bool OptLower(float wx, float sy, float wz) =>
                            probeOpt.IsLowerStepPixelSupported(room.transform, wx, sy, wz, 0, null, 0f);

                        optImpacts.BeginLazySupportColumns(probeCenter, 0f, 0f, OptSpan);
                        burstOpt.ResolveFloorHits(p => optImpacts.IsWorldPointSupported(probeCenter, p.x, p.z) && OptUpper(p.x, 0f, p.z));
                        optImpacts.PaintUnifiedVolume(burstOpt, center, false, 0f, 0f, -2.0f, 2.55f, burstOpt.FlightDuration, OptUpper, OptLower);
                        optImpacts.ClearLazySupportProbe();
                    }

                    Assert.That(optImpacts.Impacts, Is.EqualTo(refImpacts.Impacts));
                    Assert.That(optImpacts.VisiblePixels, Is.EqualTo(refImpacts.VisiblePixels));
                    Assert.That(optImpacts.TrimmedPixels, Is.EqualTo(refImpacts.TrimmedPixels));
                    Assert.That(optImpacts.PaintedMinX, Is.EqualTo(refImpacts.PaintedMinX));
                    Assert.That(optImpacts.PaintedMaxX, Is.EqualTo(refImpacts.PaintedMaxX));
                    Assert.That(optImpacts.PaintedMinZ, Is.EqualTo(refImpacts.PaintedMinZ));
                    Assert.That(optImpacts.PaintedMaxZ, Is.EqualTo(refImpacts.PaintedMaxZ));
                    for (int i = 0; i < refImpacts.Cells.Length; i++)
                    {
                        if (!optImpacts.Cells[i].Equals(refImpacts.Cells[i]))
                            Assert.Fail($"Pixel mismatch at seed={seeds[s]} index={i}: opt={optImpacts.Cells[i]} ref={refImpacts.Cells[i]}");
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(opaqueMat);
                Object.DestroyImmediate(room);
            }
        }
    }
}
