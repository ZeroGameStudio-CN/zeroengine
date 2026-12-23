using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Physics3D;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Tests.Physics3D
{
    public class BeamAndProjectileDriver3DTests
    {
        private readonly List<GameObject> spawned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < spawned.Count; i++)
                if (spawned[i]) Object.DestroyImmediate(spawned[i]);
            spawned.Clear();
        }

        private GameObject CreateBox3D(string name, Vector3 pos, Vector3 size, int layer, bool isTrigger)
        {
            var go = new GameObject(name);
            go.layer = layer;
            go.transform.position = pos;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = isTrigger;
            spawned.Add(go);
            return go;
        }

        [Test]
        public void BeamSolver3D_ClipsTerrainOnly_AndQueriesOrientedTargetBox()
        {
            const int terrainLayer = 30;
            const int targetLayer = 29;
            CreateBox3D("Wall3D", new Vector3(6f, 0f, 0f), new Vector3(1f, 6f, 6f), terrainLayer, isTrigger: false);
            var target = CreateBox3D("Target3D", new Vector3(3f, 0f, 0f), new Vector3(1f, 2f, 2f), targetLayer, isTrigger: true);
            Physics.SyncTransforms();

            var targetLifetime = new CombatActorLifetime(new CombatActorId(700ul), 1u);
            var solver = new BeamSolver3D(
                surfaceLayerMask: 1 << terrainLayer,
                targetLayerMask: 1 << targetLayer,
                targetResolver: col => col.gameObject == target
                    ? new BeamColliderInfo3D { IsValid = true, Target = targetLifetime, TargetTeamId = 1 }
                    : default);

            var req = new BeamCastRequest
            {
                SpaceMode = CombatSpaceMode.Spatial3D,
                Origin = CombatVector3.Zero,
                Direction = CombatVector3.Right,
                Up = CombatVector3.Up,
                MaxLength = 20f,
                Width = 1f,
                RadiateFromCenter = false,
                ClipToSurface = true
            };

            var clip = solver.Clip(req);
            Assert.IsTrue(clip.EndHit);
            Assert.That(clip.ClippedLength, Is.EqualTo(5.5f).Within(0.05f));

            var geo = new BeamGeometry
            {
                Origin = req.Origin,
                Direction = req.Direction,
                Up = req.Up,
                SegmentStart = clip.SegmentStart,
                SegmentEnd = clip.SegmentEnd,
                MaxLength = req.MaxLength,
                ClippedLength = clip.ClippedLength,
                Width = req.Width
            };
            var results = new List<BeamTargetCandidate>();
            solver.QueryTargets(geo, CombatSpaceMode.Spatial3D, results);
            Assert.AreEqual(1, results.Count);
            Assert.AreEqual(targetLifetime, results[0].Target);

            // Origin 0.004 units OUTSIDE wall face (x=5.5) pointing OUTWARD (-X) must NOT be zeroed out (#20).
            req.Origin = new CombatVector3(5.496f, 0f, 0f);
            req.Direction = -CombatVector3.Right;
            var nearOutwardClip = solver.Clip(req);
            Assert.IsFalse(nearOutwardClip.EndHit);
            Assert.That(nearOutwardClip.ClippedLength, Is.EqualTo(20f).Within(0.05f));

            // Origin strictly INSIDE wall (x=6.0) clamps cleanly to length 0 (#20).
            req.Origin = new CombatVector3(6f, 0f, 0f);
            req.Direction = CombatVector3.Right;
            var insideClip = solver.Clip(req);
            Assert.IsTrue(insideClip.EndHit);
            Assert.AreEqual(0f, insideClip.ClippedLength, 1e-4f);

            // Bidirectional center-radiating beam buried 0.0005 inside wall face (x=5.5005) occludes BOTH ends (#9).
            var radReq = req;
            radReq.RadiateFromCenter = true;
            radReq.Origin = new CombatVector3(5.5005f, 0f, 0f);
            radReq.Direction = -CombatVector3.Right;
            var buriedRadClip = solver.Clip(radReq);
            Assert.IsTrue(buriedRadClip.StartHit && buriedRadClip.EndHit);
            Assert.AreEqual(0f, buriedRadClip.ClippedLength, 1e-4f, "Center-radiating beam 0.0005 inside wall must clamp to 0 without leaking.");

            // Exact outer boundary (x=5.5) with shallow outward grazing direction (normal component 0.01) shoots outward (#4).
            var grazingReq = req;
            grazingReq.RadiateFromCenter = false;
            grazingReq.Origin = new CombatVector3(5.5f, 0f, 0f);
            grazingReq.Direction = new CombatVector3(-0.01f, 0.99995f, 0f).Normalized;
            var grazingClip = solver.Clip(grazingReq);
            Assert.IsFalse(grazingClip.EndHit, "Shallow outward grazing beam on wall boundary must not be occluded.");
            Assert.That(grazingClip.ClippedLength, Is.EqualTo(20f).Within(0.05f));
        }

        [Test]
        public void ProjectileDriver3D_SweptSphereDetects3DTarget()
        {
            const int targetLayer = 29;
            var target = CreateBox3D("Target3D", new Vector3(0f, 0f, 4f), new Vector3(2f, 2f, 1f), targetLayer, isTrigger: true);
            Physics.SyncTransforms();

            var targetLifetime = new CombatActorLifetime(new CombatActorId(701ul), 1u);
            var driver = new ProjectileDriver3D(
                1 << targetLayer,
                col => col.gameObject == target
                    ? new ProjectileColliderInfo3D { IsValid = true, Target = targetLifetime, TargetTeamId = 1 }
                    : default);

            var boss = new CombatActorLifetime(new CombatActorId(100ul), 1u);
            var kernel = new ProjectileKernel();
            kernel.Spawn(ProjectileSpec.CreateStandard(
                11u, CombatSpaceMode.Spatial3D, AttackAttribution.Create(boss, 2),
                CombatVector3.Zero, new CombatVector3(0f, 0f, 25f), radius: 0.25f));

            var hits = new List<ProjectileHitEvent>();
            kernel.Step(0.25f, 1u, driver, outHits: hits);
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(targetLifetime, hits[0].Target);
            Assert.IsFalse(kernel.IsAlive);
        }

        private sealed class TestBlockerMarker3D : MonoBehaviour, IBeamSurfaceBlocker
        {
            public bool BlocksBeams { get; set; } = true;
            public bool ApplyToChildren { get; set; }
        }

        [Test]
        public void BeamKernel_WithBeamSolver3D_EnforcesRuleBPolicyAcrossRaycastOriginAndDefaults()
        {
            const int platformLayer = 30;
            const int targetLayer = 29;
            var boss = new CombatActorLifetime(new CombatActorId(3001ul), 1u);
            var otherMob = new CombatActorLifetime(new CombatActorId(3002ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(4001ul), 1u);

            var corpse = CreateBox3D("Corpse3D", new Vector3(2f, 0f, 0f), new Vector3(1f, 4f, 4f), platformLayer, isTrigger: false);
            var unmarked = CreateBox3D("Unmarked3D", new Vector3(4f, 0f, 0f), new Vector3(1f, 4f, 4f), platformLayer, isTrigger: false);
            var ownerHand = CreateBox3D("OwnerHand3D", new Vector3(6f, 0f, 0f), new Vector3(1f, 4f, 4f), platformLayer, isTrigger: false);
            var ownerHandBlocker = ownerHand.AddComponent<TestBlockerMarker3D>();
            var otherShield = CreateBox3D("OtherShield3D", new Vector3(8f, 0f, 0f), new Vector3(1f, 4f, 4f), platformLayer, isTrigger: false);
            var otherShieldBlocker = otherShield.AddComponent<TestBlockerMarker3D>();
            var rightWall = CreateBox3D("RightWall3D", new Vector3(10f, 0f, 0f), new Vector3(1f, 4f, 4f), platformLayer, isTrigger: false);
            var leftWall = CreateBox3D("LeftWall3D", new Vector3(-10f, 0f, 0f), new Vector3(1f, 4f, 4f), platformLayer, isTrigger: false);
            var playerBox = CreateBox3D("PlayerBehindHand3D", new Vector3(7f, 0f, 0f), new Vector3(0.8f, 2f, 2f), targetLayer, isTrigger: true);
            Physics.SyncTransforms();

            var solver = new BeamSolver3D(
                surfaceLayerMask: 1 << platformLayer,
                targetLayerMask: 1 << targetLayer,
                targetResolver: col => col.gameObject == playerBox
                    ? new BeamColliderInfo3D { IsValid = true, Target = player, TargetTeamId = 1 }
                    : default,
                surfaceMetadataResolver: col =>
                {
                    if (col.gameObject == corpse)
                        return new BeamSurfaceColliderInfo { IsEntityAttached = true, OwnerLifetime = otherMob, IsNonSolidCorpse = true };
                    if (col.gameObject == unmarked)
                        return new BeamSurfaceColliderInfo { IsEntityAttached = true, OwnerLifetime = otherMob };
                    if (col.gameObject == ownerHand)
                        return new BeamSurfaceColliderInfo { IsEntityAttached = true, OwnerLifetime = boss };
                    if (col.gameObject == otherShield)
                        return new BeamSurfaceColliderInfo { IsEntityAttached = true, OwnerLifetime = otherMob };
                    return default;
                });

            BeamGeometry StepSingleAxis3D(BeamSurfaceClipPolicy policy, bool ignoreOwner, CombatVector3 origin, bool radiate, List<BeamHitEvent> hits = null)
            {
                var kernel = new BeamKernel();
                var spec = new BeamCastSpec
                {
                    CastId = 800u,
                    Generation = 1u,
                    SpaceMode = CombatSpaceMode.Spatial3D,
                    Attribution = AttackAttribution.Create(boss, teamId: 2),
                    ParryBehavior = BeamParryBehavior.Survive,
                    BindingMode = BeamPoseBindingMode.FollowAnchorPose,
                    AnticipationDuration = 0f,
                    ActiveDuration = 1f,
                    ExtinguishDuration = 0.1f,
                    MaxLength = 30f,
                    Width = 1f,
                    RadiateFromCenter = radiate,
                    ClipToSurface = true,
                    SurfaceClipPolicy = policy,
                    IgnoreOwnerSurfaces = ignoreOwner,
                    ContinuousInterval = 0.2f,
                    AxisCount = 1,
                    AxisStepDegrees = 90f,
                    LocalPlaneNormal = CombatVector3.Up
                };
                kernel.BeginCast(spec, origin, CombatQuaternion.Identity);
                kernel.Step(0.05f, 1u, true, origin, CombatQuaternion.Identity, solver, outHits: hits);
                Assert.IsTrue(kernel.TryGetAxisGeometry(0, out var geo));
                return geo;
            }

            // 1. StaticAndMarkedBlockers + IgnoreOwnerSurfaces=false -> clips at ownerHand (5.5), shelters player at x=7.
            var shelteredHits = new List<BeamHitEvent>();
            var markedGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, CombatVector3.Zero, radiate: true, shelteredHits);
            Assert.IsTrue(markedGeo.StartHit && markedGeo.EndHit);
            Assert.That(markedGeo.SegmentStart.X, Is.EqualTo(-9.5f).Within(0.05f));
            Assert.That(markedGeo.SegmentEnd.X, Is.EqualTo(5.5f).Within(0.05f));
            Assert.AreEqual(0, shelteredHits.Count);

            // 2. Origin buried inside active marked hand -> clamped to 0.
            var insideMarkedGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, new CombatVector3(6f, 0f, 0f), radiate: true);
            Assert.AreEqual(0f, insideMarkedGeo.ClippedLength, 1e-4f);

            // 3. Toggling ownerHand blocker OFF -> passes hand, hits player, clips at otherShield (7.5), and origin inside is unblocked.
            ownerHandBlocker.BlocksBeams = false;
            var exposedHits = new List<BeamHitEvent>();
            var toggledGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, CombatVector3.Zero, radiate: true, exposedHits);
            Assert.That(toggledGeo.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));
            Assert.AreEqual(1, exposedHits.Count);
            var insideDisabledGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, new CombatVector3(6f, 0f, 0f), radiate: true);
            Assert.Greater(insideDisabledGeo.ClippedLength, 1f);

            // 4. IgnoreOwnerSurfaces=true -> skips re-enabled ownerHand, clips at otherShield (7.5).
            ownerHandBlocker.BlocksBeams = true;
            var ignoreOwnerGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: true, CombatVector3.Zero, radiate: false);
            Assert.That(ignoreOwnerGeo.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));

            // 5. StaticTerrainOnly -> skips all entity colliders, clips at rightWall (9.5).
            var staticGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticTerrainOnly, ignoreOwner: false, CombatVector3.Zero, radiate: false);
            Assert.That(staticGeo.SegmentEnd.X, Is.EqualTo(9.5f).Within(0.05f));

            // 6. AllMatchingSurfaces -> skips corpse, clips at unmarked (3.5).
            var allGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.AllMatchingSurfaces, ignoreOwner: false, CombatVector3.Zero, radiate: false);
            Assert.That(allGeo.SegmentEnd.X, Is.EqualTo(3.5f).Within(0.05f));

            // 7. Custom SurfaceFilter composes cleanly.
            solver.SurfaceFilter = col => col.gameObject != ownerHand;
            var filteredGeo = StepSingleAxis3D(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, CombatVector3.Zero, radiate: false);
            Assert.That(filteredGeo.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));
            solver.SurfaceFilter = null;

            // 8. Default solver (SurfaceMetadataResolver == null) still skips unmarked TargetResolver entities & disabled BeamSurfaceBlocker.
            var defaultSolver = new BeamSolver3D(
                surfaceLayerMask: 1 << platformLayer,
                targetLayerMask: 1 << targetLayer,
                targetResolver: col => col.gameObject == unmarked || col.gameObject == corpse
                    ? new BeamColliderInfo3D { IsValid = true, Target = otherMob, TargetTeamId = 2 }
                    : default);
            ownerHandBlocker.BlocksBeams = false;
            otherShieldBlocker.BlocksBeams = true;
            var defaultReq = new BeamCastRequest
            {
                SpaceMode = CombatSpaceMode.Spatial3D,
                Origin = CombatVector3.Zero,
                Direction = CombatVector3.Right,
                Up = CombatVector3.Up,
                MaxLength = 20f,
                Width = 1f,
                RadiateFromCenter = false,
                ClipToSurface = true,
                SurfaceClipPolicy = BeamSurfaceClipPolicy.StaticAndMarkedBlockers,
                IgnoreOwnerSurfaces = false,
                OwnerLifetime = boss
            };
            var defaultClip = defaultSolver.Clip(defaultReq);
            Assert.That(defaultClip.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));

            Assert.IsNotNull(rightWall);
            Assert.IsNotNull(leftWall);
        }
    }
}
