using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Physics2D;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Tests.Physics2D
{
    public class BeamAndProjectileDriver2DTests
    {
        private readonly List<GameObject> spawned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < spawned.Count; i++)
                if (spawned[i]) Object.DestroyImmediate(spawned[i]);
            spawned.Clear();
        }

        private GameObject CreateBox2D(string name, Vector2 pos, Vector2 size, int layer, bool isTrigger)
        {
            var go = new GameObject(name);
            go.layer = layer;
            go.transform.position = pos;
            var box = go.AddComponent<BoxCollider2D>();
            box.size = size;
            box.isTrigger = isTrigger;
            spawned.Add(go);
            return go;
        }

        [Test]
        public void CenteredBeam_UsesBothEndpointsAfterASaturatedFirstPass()
        {
            const int layer = 29;
            CreateBox2D("Near left", new Vector2(-3, 7), Vector2.one, layer, false);
            for (int i = 0; i < 10; i++)
                CreateBox2D("Right", new Vector2(8 + i, 7), Vector2.one, layer, false);
            UnityEngine.Physics2D.SyncTransforms();
            var buffer = new RaycastHit2D[8];
            var result = BeamSolver2D.ComputeClippedSegment2D(new Vector2(0, 7), Vector2.right, 50,
                true, true, 1 << layer, null, ref buffer);
            Assert.That(buffer.Length, Is.GreaterThan(8));
            Assert.IsTrue(result.StartHit && result.EndHit && !result.WasTruncated);
            Assert.That(result.OriginRatio, Is.EqualTo(.25f).Within(.0001f));
            Assert.That(result.ClippedLength, Is.EqualTo(10f).Within(.0001f));

            // Oblique rays can differ by one ULP if the squared distance is rounded before sqrt.
            var oblique = BeamSolver2D.ComputeClippedSegment2D(new Vector2(-2.40389156f, 7),
                new Vector2(1, .0162161663f), 50, true, true, 1 << layer, null, ref buffer);
            Assert.AreEqual(Vector2.Distance(oblique.SegmentStart.ToVector2(), oblique.SegmentEnd.ToVector2()),
                oblique.ClippedLength);
        }

        [Test]
        public void BeamSolver2D_ClipsTerrainOnly_PenetratesEnemies_AndClampsInsideWall()
        {
            const int terrainLayer = 30;
            const int enemyLayer = 29;
            var wall = CreateBox2D("Wall2D", new Vector2(5f, 0f), new Vector2(1f, 6f), terrainLayer, isTrigger: false);
            var enemy = CreateBox2D("Enemy2D", new Vector2(2.5f, 0f), new Vector2(1f, 1f), enemyLayer, isTrigger: true);
            UnityEngine.Physics2D.SyncTransforms();

            var enemyLifetime = new CombatActorLifetime(new CombatActorId(500ul), 1u);
            var solver = new BeamSolver2D(
                surfaceLayerMask: 1 << terrainLayer,
                targetLayerMask: 1 << enemyLayer,
                targetResolver: col => col.gameObject == enemy
                    ? new BeamColliderInfo2D { IsValid = true, Target = enemyLifetime, TargetTeamId = 1 }
                    : default);

            // Unidirectional beam from (0,0) right -> clips at wall face x = 4.5, passes through enemy at x = 2.5
            var req = new BeamCastRequest
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Origin = CombatVector3.Zero,
                Direction = CombatVector3.Right,
                MaxLength = 20f,
                Width = 1f,
                RadiateFromCenter = false,
                ClipToSurface = true
            };

            var clip = solver.Clip(req);
            Assert.IsTrue(clip.EndHit);
            Assert.That(clip.ClippedLength, Is.EqualTo(4.5f).Within(0.05f));

            var geo = new BeamGeometry
            {
                Origin = req.Origin,
                Direction = req.Direction,
                SegmentStart = clip.SegmentStart,
                SegmentEnd = clip.SegmentEnd,
                MaxLength = req.MaxLength,
                ClippedLength = clip.ClippedLength,
                Width = req.Width
            };
            var targets = new List<BeamTargetCandidate>();
            solver.QueryTargets(geo, CombatSpaceMode.Planar2D, targets);
            Assert.AreEqual(1, targets.Count);
            Assert.AreEqual(enemyLifetime, targets[0].Target);

            // Beam starting INSIDE wall clamps cleanly to length 0 AND produces zero kernel hits even if enemy overlaps origin
            var enemyAtWall = CreateBox2D("EnemyInWall2D", new Vector2(5f, 0f), new Vector2(1f, 1f), enemyLayer, isTrigger: true);
            UnityEngine.Physics2D.SyncTransforms();

            req.Origin = new CombatVector3(5f, 0f, 0f);
            var insideClip = solver.Clip(req);
            Assert.IsTrue(insideClip.EndHit);
            Assert.AreEqual(0f, insideClip.ClippedLength, 1e-4f);

            var kernel = new BeamKernel();
            var spec = BeamCastSpec.CreateCrossLaser2D(
                901u, 1u, AttackAttribution.Create(new CombatActorLifetime(new CombatActorId(10ul), 1u), 2),
                anticipationDuration: 0f, activeDuration: 1f, maxLength: 20f, width: 1f, continuousInterval: 0.25f);
            kernel.BeginCast(spec, new CombatVector3(5f, 0f, 0f), CombatQuaternion.Identity);
            var kernelHits = new List<BeamHitEvent>();
            kernel.Step(0.05f, 1u, true, new CombatVector3(5f, 0f, 0f), CombatQuaternion.Identity, solver, kernelHits);
            Assert.AreEqual(0, kernelHits.Count, "BeamSolver2D inside-wall zero-length beam must emit zero kernel hits.");

            Assert.IsNotNull(wall);
            Assert.IsNotNull(enemyAtWall);
        }

        [Test]
        public void ProjectileDriver2D_SweptHitDetectsTargetAndTerrain()
        {
            const int targetLayer = 29;
            var target = CreateBox2D("Target2D", new Vector2(3f, 0f), new Vector2(1f, 2f), targetLayer, isTrigger: true);
            UnityEngine.Physics2D.SyncTransforms();

            var targetLifetime = new CombatActorLifetime(new CombatActorId(600ul), 1u);
            var driver = new ProjectileDriver2D(
                1 << targetLayer,
                col => col.gameObject == target
                    ? new ProjectileColliderInfo2D { IsValid = true, Target = targetLifetime, TargetTeamId = 1 }
                    : default);

            var boss = new CombatActorLifetime(new CombatActorId(100ul), 1u);
            var kernel = new ProjectileKernel();
            kernel.Spawn(ProjectileSpec.CreateStandard(
                10u, CombatSpaceMode.Planar2D, AttackAttribution.Create(boss, 2),
                CombatVector3.Zero, new CombatVector3(20f, 0f, 0f), radius: 0.25f));

            var hits = new List<ProjectileHitEvent>();
            kernel.Step(0.25f, 1u, driver, outHits: hits);
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(targetLifetime, hits[0].Target);
            Assert.IsFalse(kernel.IsAlive);
        }

        private sealed class TestBlockerMarker : MonoBehaviour, IBeamSurfaceBlocker
        {
            public bool BlocksBeams { get; set; } = true;
            public bool ApplyToChildren { get; set; }
        }

        [Test]
        public void ExplicitBlocker_SkipsNonInheritableParentsAndHonorsDirectOverrides()
        {
            var root = CreateBox2D("Outer", Vector2.zero, Vector2.one, 30, false);
            var parent = CreateBox2D("Inner", Vector2.zero, Vector2.one, 30, false);
            var child = CreateBox2D("Child", Vector2.zero, Vector2.one, 30, false);
            parent.transform.SetParent(root.transform);
            child.transform.SetParent(parent.transform);
            var outer = root.AddComponent<TestBlockerMarker>();
            outer.ApplyToChildren = true;
            parent.AddComponent<TestBlockerMarker>().BlocksBeams = false;
            var col = child.GetComponent<Collider2D>();
            Assert.IsTrue(BeamSolver2D.HasExplicitSurfaceBlocker(col));
            root.SetActive(false);
            Assert.IsTrue(BeamSolver2D.HasExplicitSurfaceBlocker(col));
            child.AddComponent<TestBlockerMarker>().BlocksBeams = false;
            Assert.IsTrue(BeamSolver2D.TryResolveExplicitSurfaceBlocker(col, out bool blocks));
            Assert.IsFalse(blocks);
        }

        [Test]
        public void BeamSolver2D_StaticAndMarkedBlockers_ClipsMarkedEntityPlatform_SkipsUnmarkedEntity()
        {
            const int platformLayer = 30;
            var unmarkedEntityPlat = CreateBox2D("UnmarkedEntityPlat", new Vector2(3f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var markedHandPlat = CreateBox2D("MarkedHandPlat", new Vector2(6f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            markedHandPlat.AddComponent<TestBlockerMarker>();
            var staticWall = CreateBox2D("StaticWall", new Vector2(10f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            UnityEngine.Physics2D.SyncTransforms();

            bool Filter(Collider2D col, BeamSurfaceClipPolicy policy, bool ignoreOwner)
            {
                bool isEntity = col.gameObject == unmarkedEntityPlat || col.gameObject == markedHandPlat;
                bool isOwner = col.gameObject == markedHandPlat;
                bool hasBlocker = BeamSolver2D.HasExplicitSurfaceBlocker(col);
                return BeamSurfacePolicyEvaluator.ShouldBlockSurface(policy, ignoreOwner, isOwner, isEntity, hasBlocker);
            }

            // StaticAndMarkedBlockers + IgnoreOwnerSurfaces=false -> passes unmarked (x=3), clips marked owner hand (face x=5.5).
            var markedClip = BeamSolver2D.ComputeClippedSegment2D(
                Vector2.zero, Vector2.right, 20f, radiateFromCenter: false, clipToSurface: true,
                surfaceLayerMask: 1 << platformLayer,
                surfaceFilter: col => Filter(col, BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false));
            Assert.IsTrue(markedClip.EndHit);
            Assert.That(markedClip.ClippedLength, Is.EqualTo(5.5f).Within(0.05f));

            // StaticTerrainOnly -> passes both entity platforms and clips at static wall (face x=9.5).
            var staticClip = BeamSolver2D.ComputeClippedSegment2D(
                Vector2.zero, Vector2.right, 20f, radiateFromCenter: false, clipToSurface: true,
                surfaceLayerMask: 1 << platformLayer,
                surfaceFilter: col => Filter(col, BeamSurfaceClipPolicy.StaticTerrainOnly, ignoreOwner: false));
            Assert.IsTrue(staticClip.EndHit);
            Assert.That(staticClip.ClippedLength, Is.EqualTo(9.5f).Within(0.05f));

            // StaticAndMarkedBlockers + IgnoreOwnerSurfaces=true -> skips owner's marked hand, clips at static wall (9.5).
            var ownerIgnoredClip = BeamSolver2D.ComputeClippedSegment2D(
                Vector2.zero, Vector2.right, 20f, radiateFromCenter: false, clipToSurface: true,
                surfaceLayerMask: 1 << platformLayer,
                surfaceFilter: col => Filter(col, BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: true));
            Assert.IsTrue(ownerIgnoredClip.EndHit);
            Assert.That(ownerIgnoredClip.ClippedLength, Is.EqualTo(9.5f).Within(0.05f));

            Assert.IsNotNull(staticWall);
        }

        [Test]
        public void BeamKernel_WithBeamSolver2D_EnforcesRuleBPolicyAcrossRaycastOriginAndDefaults()
        {
            const int platformLayer = 30;
            const int targetLayer = 29;
            var boss = new CombatActorLifetime(new CombatActorId(1001ul), 1u);
            var otherMob = new CombatActorLifetime(new CombatActorId(1002ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(2001ul), 1u);

            // Layout along +X from origin (0,0):
            // x=2: corpse (must never block), x=4: unmarked entity, x=6: owner marked hand,
            // x=8: other actor marked shield, x=10: static wall; plus mirror left wall at x=-10, player behind hand at x=7.
            var corpse = CreateBox2D("Corpse2D", new Vector2(2f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var unmarked = CreateBox2D("Unmarked2D", new Vector2(4f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var ownerHand = CreateBox2D("OwnerHand2D", new Vector2(6f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var ownerHandBlocker = ownerHand.AddComponent<TestBlockerMarker>();
            var otherShield = CreateBox2D("OtherShield2D", new Vector2(8f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var otherShieldBlocker = otherShield.AddComponent<TestBlockerMarker>();
            var rightWall = CreateBox2D("RightWall2D", new Vector2(10f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var leftWall = CreateBox2D("LeftWall2D", new Vector2(-10f, 0f), new Vector2(1f, 4f), platformLayer, isTrigger: false);
            var playerBox = CreateBox2D("PlayerBehindHand2D", new Vector2(7f, 0f), new Vector2(0.8f, 1.8f), targetLayer, isTrigger: true);
            UnityEngine.Physics2D.SyncTransforms();

            var solver = new BeamSolver2D(
                surfaceLayerMask: 1 << platformLayer,
                targetLayerMask: 1 << targetLayer,
                targetResolver: col => col.gameObject == playerBox
                    ? new BeamColliderInfo2D { IsValid = true, Target = player, TargetTeamId = 1 }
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

            BeamGeometry StepSingleAxis(BeamSurfaceClipPolicy policy, bool ignoreOwner, CombatVector3 origin, bool radiate, List<BeamHitEvent> hits = null)
            {
                var kernel = new BeamKernel();
                var spec = BeamCastSpec.CreateCrossLaser2D(
                    700u, 1u, AttackAttribution.Create(boss, teamId: 2),
                    anticipationDuration: 0f, activeDuration: 1f, maxLength: 30f, width: 1f, continuousInterval: 0.2f,
                    surfaceClipPolicy: policy, ignoreOwnerSurfaces: ignoreOwner);
                spec.AxisCount = 1;
                spec.RadiateFromCenter = radiate;
                kernel.BeginCast(spec, origin, CombatQuaternion.Identity);
                kernel.Step(0.05f, 1u, true, origin, CombatQuaternion.Identity, solver, outHits: hits);
                Assert.IsTrue(kernel.TryGetAxisGeometry(0, out var geo));
                return geo;
            }

            // 1. StaticAndMarkedBlockers + IgnoreOwnerSurfaces=false -> clips at ownerHand (face x=5.5), sheltering player at x=7.
            var shelteredHits = new List<BeamHitEvent>();
            var markedGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, CombatVector3.Zero, radiate: true, shelteredHits);
            Assert.IsTrue(markedGeo.StartHit && markedGeo.EndHit);
            Assert.That(markedGeo.SegmentStart.X, Is.EqualTo(-9.5f).Within(0.05f));
            Assert.That(markedGeo.SegmentEnd.X, Is.EqualTo(5.5f).Within(0.05f));
            Assert.AreEqual(0, shelteredHits.Count, "Player behind marked owner hand must be sheltered from damage.");

            // 2. Origin INSIDE active marked owner hand -> origin occlusion clamps length to 0!
            var insideMarkedGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, new CombatVector3(6f, 0f, 0f), radiate: true);
            Assert.AreEqual(0f, insideMarkedGeo.ClippedLength, 1e-4f);

            // 3. Disabling owner hand blocker -> beam passes ownerHand, hits player at x=7, clips at otherShield (face x=7.5).
            ownerHandBlocker.BlocksBeams = false;
            var exposedHits = new List<BeamHitEvent>();
            var toggledGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, CombatVector3.Zero, radiate: true, exposedHits);
            Assert.That(toggledGeo.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));
            Assert.AreEqual(1, exposedHits.Count, "Player must be hit once hand blocker is toggled off.");

            // Origin inside disabled hand is NO LONGER occluded!
            var insideDisabledGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, new CombatVector3(6f, 0f, 0f), radiate: true);
            Assert.Greater(insideDisabledGeo.ClippedLength, 1f);

            // 4. IgnoreOwnerSurfaces=true with ownerHand re-enabled -> skips ownerHand, clips at otherShield (7.5).
            ownerHandBlocker.BlocksBeams = true;
            var ignoreOwnerGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: true, CombatVector3.Zero, radiate: false);
            Assert.That(ignoreOwnerGeo.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));

            // 5. StaticTerrainOnly -> skips corpse, unmarked, ownerHand, otherShield; clips at static rightWall (9.5).
            var staticGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticTerrainOnly, ignoreOwner: false, CombatVector3.Zero, radiate: false);
            Assert.That(staticGeo.SegmentEnd.X, Is.EqualTo(9.5f).Within(0.05f));

            // 6. AllMatchingSurfaces -> still skips corpse (x=2), clips at unmarked entity (face x=3.5).
            var allGeo = StepSingleAxis(BeamSurfaceClipPolicy.AllMatchingSurfaces, ignoreOwner: false, CombatVector3.Zero, radiate: false);
            Assert.That(allGeo.SegmentEnd.X, Is.EqualTo(3.5f).Within(0.05f));

            // 7. Custom SurfaceFilter composes cleanly: excluding ownerHand skips it even when policy allows it.
            solver.SurfaceFilter = col => col.gameObject != ownerHand;
            var filteredGeo = StepSingleAxis(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwner: false, CombatVector3.Zero, radiate: false);
            Assert.That(filteredGeo.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f));
            solver.SurfaceFilter = null;

            // 8. Default solver (SurfaceMetadataResolver == null) still respects TargetResolver entity & disabled BeamSurfaceBlocker.
            var defaultSolver = new BeamSolver2D(
                surfaceLayerMask: 1 << platformLayer,
                targetLayerMask: 1 << targetLayer,
                targetResolver: col => col.gameObject == unmarked || col.gameObject == corpse
                    ? new BeamColliderInfo2D { IsValid = true, Target = otherMob, TargetTeamId = 2 }
                    : default);
            ownerHandBlocker.BlocksBeams = false;
            otherShieldBlocker.BlocksBeams = true;
            var defaultReq = new BeamCastRequest
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Origin = CombatVector3.Zero,
                Direction = CombatVector3.Right,
                MaxLength = 20f,
                Width = 1f,
                RadiateFromCenter = false,
                ClipToSurface = true,
                SurfaceClipPolicy = BeamSurfaceClipPolicy.StaticAndMarkedBlockers,
                IgnoreOwnerSurfaces = false,
                OwnerLifetime = boss
            };
            var defaultClip = defaultSolver.Clip(defaultReq);
            Assert.That(defaultClip.SegmentEnd.X, Is.EqualTo(7.5f).Within(0.05f),
                "Default solver without SurfaceMetadataResolver must still skip unmarked TargetResolver entities and disabled BeamSurfaceBlockers.");

            Assert.IsNotNull(rightWall);
            Assert.IsNotNull(leftWall);
        }
    }
}
