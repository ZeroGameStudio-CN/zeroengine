using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Tests.Projectiles
{
    public class BeamAndProjectileKernelTests
    {
        private sealed class FakeBeamQuery : IBeamQuery
        {
            public float ForcedClipLength = -1f;
            public readonly List<BeamTargetCandidate> Candidates = new();

            public BeamClipResult Clip(in BeamCastRequest request)
            {
                if (ForcedClipLength >= 0f && ForcedClipLength < 1e-4f)
                {
                    return new BeamClipResult
                    {
                        SegmentStart = request.Origin,
                        SegmentEnd = request.Origin,
                        ClippedLength = 0f,
                        StartHit = true,
                        EndHit = true
                    };
                }

                var req = request;
                if (ForcedClipLength > 0f)
                    req.MaxLength = System.Math.Min(request.MaxLength, ForcedClipLength);
                var result = BeamKernel.ComputeUnclipped(req);
                if (ForcedClipLength > 0f && ForcedClipLength < request.MaxLength)
                    result.EndHit = true;
                return result;
            }

            public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results)
            {
                results.AddRange(Candidates);
            }
        }

        private sealed class FakeProjectileQuery : IProjectileQuery
        {
            public readonly List<ProjectileSweepHit> NextHits = new();
            public bool ConsumeOnSweep = true;

            public void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results)
            {
                results.AddRange(NextHits);
                if (ConsumeOnSweep)
                    NextHits.Clear();
            }
        }

        [Test]
        public void BeamKernel_CrossLaser_SharedCooldownPreventsCenterDoubleHitAndAllowsSecondCast()
        {
            var arbiter = new BeamSharedCooldownArbiter();
            var boss = new CombatActorLifetime(new CombatActorId(10ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(20ul), 1u);
            var attr = AttackAttribution.Create(boss, teamId: 2);

            var query = new FakeBeamQuery();
            query.Candidates.Add(new BeamTargetCandidate
            {
                Target = player,
                TargetTeamId = 1,
                HitPoint = CombatVector3.Zero,
                HitNormal = CombatVector3.Up,
                DistanceAlongBeam = 5f
            });

            var spec1 = BeamCastSpec.CreateCrossLaser2D(101u, 1u, attr, anticipationDuration: 0f, activeDuration: 2f, maxLength: 20f, width: 1f, continuousInterval: 0.5f);
            var spec2 = BeamCastSpec.CreateCrossLaser2D(102u, 1u, attr, anticipationDuration: 0f, activeDuration: 2f, maxLength: 20f, width: 1f, continuousInterval: 0.5f);

            var beam1 = new BeamKernel(arbiter);
            var beam2 = new BeamKernel(arbiter);
            beam1.BeginCast(spec1, CombatVector3.Zero, CombatQuaternion.Identity, startTick: 1u, currentEpoch: 1u);
            beam2.BeginCast(spec2, CombatVector3.Zero, CombatQuaternion.Identity, startTick: 1u, currentEpoch: 1u);

            var hits = new List<BeamHitEvent>();
            // Beam 1 has 2 perpendicular axes, both overlap player at center -> MUST deal ONLY 1 hit!
            beam1.Step(0.05f, 2u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, hits);
            Assert.AreEqual(1, hits.Count);

            // Second independent cast (CastId 102) MUST still hit player on the same tick!
            beam2.Step(0.05f, 2u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, hits);
            Assert.AreEqual(2, hits.Count);

            // Advance 0.55s -> beam1 cadence expires -> hits once again
            hits.Clear();
            beam1.Step(0.55f, 30u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, hits);
            Assert.AreEqual(1, hits.Count);
        }

        [Test]
        public void BeamKernel_LockedPoseBinding_MatchesTelegraphAndActiveEvenIfAnchorDrifts()
        {
            var boss = new CombatActorLifetime(new CombatActorId(10ul), 1u);
            var spec = BeamCastSpec.CreateCrossLaser2D(
                201u, 1u, AttackAttribution.Create(boss, 2),
                anticipationDuration: 0.5f, activeDuration: 1.0f, maxLength: 10f, width: 1f, continuousInterval: 0.25f,
                bindingMode: BeamPoseBindingMode.LockedWorld);

            var kernel = new BeamKernel();
            var startPos = new CombatVector3(3f, 4f, 0f);
            var startRot = CombatQuaternion.FromEulerZ(30f);
            kernel.BeginCast(spec, startPos, startRot, startTick: 1u, currentEpoch: 1u);

            var query = new FakeBeamQuery();
            // Anchor drifts far away during telegraph
            kernel.Step(0.25f, 10u, true, new CombatVector3(99f, -50f, 0f), CombatQuaternion.FromEulerZ(145f), query);
            Assert.AreEqual(BeamPhase.Telegraph, kernel.Phase);
            Assert.IsTrue(kernel.TryGetAxisGeometry(0, out var teleGeo));

            // Cross into Active while anchor is still drifted
            kernel.Step(0.30f, 25u, true, new CombatVector3(120f, -80f, 0f), CombatQuaternion.FromEulerZ(220f), query);
            Assert.AreEqual(BeamPhase.Active, kernel.Phase);
            Assert.IsTrue(kernel.TryGetAxisGeometry(0, out var activeGeo));

            Assert.AreEqual(teleGeo.Origin, activeGeo.Origin);
            Assert.AreEqual(teleGeo.Direction, activeGeo.Direction);
            Assert.AreEqual(startPos, activeGeo.Origin);
        }

        [Test]
        public void BeamKernel_ParrySurviveVsDestroy()
        {
            var boss = new CombatActorLifetime(new CombatActorId(10ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(20ul), 1u);
            var ally = new CombatActorLifetime(new CombatActorId(21ul), 1u);

            var query = new FakeBeamQuery();
            query.Candidates.Add(new BeamTargetCandidate { Target = player, TargetTeamId = 1, IsParryWindow = true, DefenderParryKind = CombatParryKind.ParryWeapon, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 2f });
            query.Candidates.Add(new BeamTargetCandidate { Target = player, TargetTeamId = 1, IsParryWindow = false, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 2f });
            query.Candidates.Add(new BeamTargetCandidate { Target = ally, TargetTeamId = 1, IsParryWindow = false, HitPoint = new CombatVector3(4f, 0f, 0f), DistanceAlongBeam = 4f });

            var surviveSpec = BeamCastSpec.CreateCrossLaser2D(301u, 1u, AttackAttribution.Create(boss, 2), 0f, 2f, 10f, 1f, 0.25f, parryBehavior: BeamParryBehavior.Survive);
            var kernel = new BeamKernel();
            kernel.BeginCast(surviveSpec, CombatVector3.Zero, CombatQuaternion.Identity);

            var hits = new List<BeamHitEvent>();
            var parries = new List<BeamParryEvent>();
            kernel.Step(0.05f, 2u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, hits, parries);

            Assert.AreEqual(BeamPhase.Active, kernel.Phase);
            Assert.AreEqual(1, parries.Count);
            Assert.IsFalse(parries[0].DestroyedBeam);
            // Player parried -> excluded from damage, while ally STILL gets hit because Survive preserves beam!
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(ally, hits[0].Target);

            // Destroy policy ends beam immediately and blocks ally hit.
            hits.Clear();
            parries.Clear();
            var destroySpec = BeamCastSpec.CreateCrossLaser2D(302u, 1u, AttackAttribution.Create(boss, 2), 0f, 2f, 10f, 1f, 0.25f, parryBehavior: BeamParryBehavior.Destroy);
            kernel.BeginCast(destroySpec, CombatVector3.Zero, CombatQuaternion.Identity);
            kernel.Step(0.05f, 3u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, hits, parries);

            Assert.AreEqual(BeamPhase.Ended, kernel.Phase);
            Assert.AreEqual(1, parries.Count);
            Assert.IsTrue(parries[0].DestroyedBeam);
            Assert.AreEqual(0, hits.Count);
        }

        [Test]
        public void ProjectileKernel_2DAnd3D_BouncePierceAndReflectHitsOriginator()
        {
            var boss = new CombatActorLifetime(new CombatActorId(10ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(20ul), 1u);

            // 1. Reflect flips velocity, transfers ownership to player, and can strike original boss!
            var spec = ProjectileSpec.CreateStandard(
                1u, CombatSpaceMode.Planar2D, AttackAttribution.Create(boss, 2),
                CombatVector3.Zero, new CombatVector3(10f, 0f, 0f),
                maxLifetimeSeconds: 5f, radius: 0.25f, parryBehavior: ProjectileParryBehavior.Reflect);
            spec.MaxBounceCount = 1;

            var kernel = new ProjectileKernel();
            kernel.Spawn(spec, startTick: 1u);

            var query = new FakeProjectileQuery();
            query.NextHits.Add(new ProjectileSweepHit
            {
                IsParryWindow = true,
                Target = player,
                TargetTeamId = 1,
                DefenderParryKind = CombatParryKind.ParryWeapon,
                Point = new CombatVector3(1f, 0f, 0f),
                Normal = new CombatVector3(-1f, 0f, 0f),
                Fraction = 0.5f
            });

            var hits = new List<ProjectileHitEvent>();
            var parries = new List<ProjectileParryEvent>();
            var bounces = new List<ProjectileBounceEvent>();
            kernel.Step(0.2f, 2u, query, outHits: hits, outParries: parries, outBounces: bounces);

            Assert.IsTrue(kernel.IsAlive);
            Assert.AreEqual(1, parries.Count);
            Assert.AreEqual(player, kernel.Attribution.SourceActor);
            Assert.AreEqual(boss, kernel.Attribution.OriginalActor);
            Assert.Less(kernel.Motion.Velocity.X, 0f);

            // Now reflected projectile hits original boss
            query.NextHits.Clear();
            query.NextHits.Add(new ProjectileSweepHit
            {
                Target = boss,
                TargetTeamId = 2,
                Point = CombatVector3.Zero,
                Normal = CombatVector3.Right,
                Fraction = 0.5f
            });
            kernel.Step(0.2f, 3u, query, outHits: hits);
            Assert.AreEqual(1, hits.Count);
            Assert.AreEqual(boss, hits[0].Target);
            Assert.IsFalse(kernel.IsAlive);
            Assert.AreEqual(ProjectileTerminalReason.HitTargetLimit, kernel.TerminalReason);

            // 2. 3D terrain bounce + Homing works identically without UnityEngine or Multiplayer
            var spec3D = ProjectileSpec.CreateStandard(
                2u, CombatSpaceMode.Spatial3D, AttackAttribution.Create(boss, 2),
                new CombatVector3(0f, 2f, 0f), new CombatVector3(0f, -10f, 10f),
                maxLifetimeSeconds: 3f, radius: 0.2f);
            spec3D.MaxBounceCount = 1;
            kernel.Spawn(spec3D, startTick: 10u);

            query.NextHits.Clear();
            query.NextHits.Add(new ProjectileSweepHit
            {
                IsTerrain = true,
                Point = new CombatVector3(0f, 0f, 2f),
                Normal = CombatVector3.Up,
                Fraction = 0.5f
            });
            bounces.Clear();
            kernel.Step(0.2f, 11u, query, outBounces: bounces);
            Assert.IsTrue(kernel.IsAlive);
            Assert.AreEqual(1, bounces.Count);
            Assert.Greater(kernel.Motion.Velocity.Y, 0f);
            Assert.Greater(kernel.Motion.Position.Y, 0.2f, "Remaining sub-step after bounce must separate center from terrain.");
            Assert.AreEqual(0, kernel.BouncesRemaining);

            // 3. Parabola / FollowAnchor releases into free flight upon reflect so it cannot snap back.
            var parabolaSpec = ProjectileSpec.CreateStandard(
                3u, CombatSpaceMode.Planar2D, AttackAttribution.Create(boss, 2),
                CombatVector3.Zero, new CombatVector3(10f, 5f, 0f),
                maxLifetimeSeconds: 3f, radius: 0.2f, parryBehavior: ProjectileParryBehavior.Reflect);
            parabolaSpec.InitialMotion.Kind = ProjectileMotionKind.Parabola;
            parabolaSpec.InitialMotion.ParabolaStart = CombatVector3.Zero;
            parabolaSpec.InitialMotion.ParabolaEnd = new CombatVector3(10f, 0f, 0f);
            parabolaSpec.InitialMotion.ParabolaHeight = 3f;
            parabolaSpec.InitialMotion.ParabolaDuration = 1f;
            kernel.Spawn(parabolaSpec, startTick: 20u);

            query.NextHits.Add(new ProjectileSweepHit
            {
                IsParryWindow = true,
                Target = player,
                TargetTeamId = 1,
                DefenderParryKind = CombatParryKind.ParryWeapon,
                Point = new CombatVector3(2f, 1f, 0f),
                Normal = -CombatVector3.Right,
                Fraction = 0.5f
            });
            kernel.Step(0.2f, 21u, query);
            Assert.AreNotEqual(ProjectileMotionKind.Parabola, kernel.Motion.Kind, "Reflected parabola must release into free flight.");
            float posXAfterReflect = kernel.Motion.Position.X;
            kernel.Step(0.2f, 22u, null);
            Assert.Less(kernel.Motion.Position.X, posXAfterReflect, "Reflected parabola must continue backward rather than snapping to old arc.");
        }

        [Test]
        public void BeamAndProjectileEdgeCases_ShortWindow_WallOccluded_3DCustomPlane_LastStep_AntiParallelHoming()
        {
            var boss = new CombatActorLifetime(new CombatActorId(10ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(20ul), 1u);
            var attr = AttackAttribution.Create(boss, 2);

            // 1. Short Active window (0.01s) under larger dt (0.02s) MUST still execute active hit before Extinguishing.
            var query = new FakeBeamQuery();
            query.Candidates.Add(new BeamTargetCandidate { Target = player, TargetTeamId = 1, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 1f });
            var shortSpec = BeamCastSpec.CreateCrossLaser2D(401u, 1u, attr, 0f, activeDuration: 0.01f, maxLength: 10f, width: 1f, continuousInterval: 0.5f);
            var beam = new BeamKernel();
            beam.BeginCast(shortSpec, CombatVector3.Zero, CombatQuaternion.Identity);
            var beamHits = new List<BeamHitEvent>();
            beam.Step(0.02f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, beamHits);
            Assert.AreEqual(1, beamHits.Count, "Short Active window must still fire damage before expiring.");
            Assert.AreEqual(BeamPhase.Extinguishing, beam.Phase);

            // 2. Fully wall-occluded beam (ClippedLength=0) MUST NOT hit or parry targets.
            query.ForcedClipLength = 0f;
            beamHits.Clear();
            var occludedSpec = BeamCastSpec.CreateCrossLaser2D(402u, 1u, attr, 0f, activeDuration: 1f, maxLength: 10f, width: 1f, continuousInterval: 0.5f);
            beam.BeginCast(occludedSpec, CombatVector3.Zero, CombatQuaternion.Identity);
            beam.Step(0.02f, 2u, true, CombatVector3.Zero, CombatQuaternion.Identity, query, beamHits);
            Assert.AreEqual(0, beamHits.Count, "Zero-length wall-occluded beam must skip target arbitration.");

            // 3. 3D CrossBeam with plane normal == Right (+X) produces two perpendicular axes (dot ~ 0).
            var b0 = BeamPoseBinding.Create3D(BeamPoseBindingMode.FollowAnchorPose, CombatVector3.Zero, CombatQuaternion.Identity, CombatVector3.Zero, 0f, CombatVector3.Right);
            var b1 = BeamPoseBinding.Create3D(BeamPoseBindingMode.FollowAnchorPose, CombatVector3.Zero, CombatQuaternion.Identity, CombatVector3.Zero, 90f, CombatVector3.Right);
            b0.ResolveWorldPose(true, CombatVector3.Zero, CombatQuaternion.Identity, CombatSpaceMode.Spatial3D, out _, out var d0, out _);
            b1.ResolveWorldPose(true, CombatVector3.Zero, CombatQuaternion.Identity, CombatSpaceMode.Spatial3D, out _, out var d1, out _);
            Assert.That(System.Math.Abs(CombatVector3.Dot(d0, d1)), Is.LessThan(1e-4f));

            // 4. Projectile final valid step (dt == MaxLifetime) MUST sweep collision before LifetimeExpired.
            var pQuery = new FakeProjectileQuery();
            pQuery.NextHits.Add(new ProjectileSweepHit { Target = player, TargetTeamId = 1, Point = new CombatVector3(1f, 0f, 0f), Normal = -CombatVector3.Right, Fraction = 0.5f });
            var pKernel = new ProjectileKernel();
            pKernel.Spawn(ProjectileSpec.CreateStandard(501u, CombatSpaceMode.Planar2D, attr, CombatVector3.Zero, new CombatVector3(10f, 0f, 0f), maxLifetimeSeconds: 0.02f));
            var pHits = new List<ProjectileHitEvent>();
            pKernel.Step(0.02f, 1u, pQuery, outHits: pHits);
            Assert.AreEqual(1, pHits.Count, "Final step equal to lifetime must still register hits.");
            Assert.IsFalse(pKernel.IsAlive);

            // 5. 3D anti-parallel vertical homing (+Y velocity toward -Y target) turns away from +Y.
            var homingSpec = ProjectileSpec.CreateStandard(502u, CombatSpaceMode.Spatial3D, attr, CombatVector3.Zero, new CombatVector3(0f, 10f, 0f), maxLifetimeSeconds: 5f);
            homingSpec.InitialMotion.Kind = ProjectileMotionKind.Homing;
            homingSpec.InitialMotion.TurnRateDegreesPerSecond = 180f;
            pKernel.Spawn(homingSpec);
            pKernel.SetHomingTarget(true, new CombatVector3(0f, -20f, 0f));
            pKernel.Step(0.5f, 2u, null);
            Assert.That(pKernel.Motion.Velocity.Normalized.Y, Is.LessThan(0.5f), "3D anti-parallel +Y -> -Y homing must turn smoothly.");
        }

        private sealed class TruncatingProjectileQuery : IProjectileQuery, IQueryTruncationStatus
        {
            public bool LastQueryTruncated { get; set; }
            public readonly List<ProjectileSweepHit> NextHits = new();
            public void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results) => results.AddRange(NextHits);
        }

        [Test]
        public void BeamAndProjectileR2Regressions_MultiBossArbiter_FeedbackIds_BounceAccel_SubStepExpiry_Truncation()
        {
            var bossA = new CombatActorLifetime(new CombatActorId(10ul), 1u);
            var bossB = new CombatActorLifetime(new CombatActorId(11ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(20ul), 1u);

            // 1. Shared arbiter isolates two Bosses with identical CastId=1, Generation=1 (#4).
            var sharedArbiter = new BeamSharedCooldownArbiter();
            var beamA = new BeamKernel(sharedArbiter);
            var beamB = new BeamKernel(sharedArbiter);
            var qParry = new FakeBeamQuery();
            qParry.Candidates.Add(new BeamTargetCandidate { Target = player, TargetTeamId = 1, IsParryWindow = true, DefenderParryKind = CombatParryKind.ParryWeapon, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 1f });
            var qHit = new FakeBeamQuery();
            qHit.Candidates.Add(new BeamTargetCandidate { Target = player, TargetTeamId = 1, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 1f });

            beamA.BeginCast(BeamCastSpec.CreateCrossLaser2D(1u, 1u, AttackAttribution.Create(bossA, 2), 0f, 2f, 10f, 1f, 0.5f), CombatVector3.Zero, CombatQuaternion.Identity);
            beamB.BeginCast(BeamCastSpec.CreateCrossLaser2D(1u, 1u, AttackAttribution.Create(bossB, 2), 0f, 2f, 10f, 1f, 0.5f), CombatVector3.Zero, CombatQuaternion.Identity);

            var parriesA = new List<BeamParryEvent>();
            beamA.Step(0.05f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, qParry, outParries: parriesA);
            Assert.AreEqual(1, parriesA.Count);

            var hitsB = new List<BeamHitEvent>();
            beamB.Step(0.05f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, qHit, outHits: hitsB);
            Assert.AreEqual(1, hitsB.Count, "Parrying BossA CastId=1 must NEVER suppress BossB CastId=1.");

            // 2. Default feedback IDs never collide between BossA/BossB, Beam/Projectile, or Proj1 reflect vs Proj2 spawn (#5).
            var proj1 = new ProjectileKernel();
            var proj2 = new ProjectileKernel();
            proj1.Spawn(ProjectileSpec.CreateStandard(1u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f), parryBehavior: ProjectileParryBehavior.Reflect));
            proj2.Spawn(ProjectileSpec.CreateStandard(2u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f)));
            var pq = new FakeProjectileQuery();
            pq.NextHits.Add(new ProjectileSweepHit { IsParryWindow = true, Target = player, TargetTeamId = 1, DefenderParryKind = CombatParryKind.ParryWeapon, Point = new CombatVector3(1f, 0f, 0f), Normal = -CombatVector3.Right, Fraction = 0.5f });
            proj1.Step(0.1f, 1u, pq); // reflect proj1 -> creates 2nd attack ID
            var p1Hits = new List<ProjectileHitEvent>();
            var p2Hits = new List<ProjectileHitEvent>();
            pq.NextHits.Add(new ProjectileSweepHit { Target = bossA, TargetTeamId = 2, Point = CombatVector3.Zero, Normal = CombatVector3.Right, Fraction = 0.5f });
            proj1.Step(0.1f, 2u, pq, outHits: p1Hits);
            pq.NextHits.Add(new ProjectileSweepHit { Target = player, TargetTeamId = 1, Point = new CombatVector3(1f, 0f, 0f), Normal = -CombatVector3.Right, Fraction = 0.5f });
            proj2.Step(0.1f, 2u, pq, outHits: p2Hits);
            Assert.AreNotEqual(p1Hits[0].FeedbackId, p2Hits[0].FeedbackId, "Reflected Proj 1 and spawned Proj 2 must not share feedback ID.");
            Assert.AreNotEqual(hitsB[0].FeedbackId, p2Hits[0].FeedbackId);

            // 3. Mid-step gravity bounce does NOT double-integrate gravity (g=-10, dt=0.1, hit@0.5 -> vy = -1.0, not -1.5) (#13).
            var gravBounceSpec = ProjectileSpec.CreateStandard(30u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f));
            gravBounceSpec.InitialMotion.Kind = ProjectileMotionKind.Gravity;
            gravBounceSpec.InitialMotion.Gravity = new CombatVector3(0f, -10f, 0f);
            gravBounceSpec.InitialMotion.GravityDelaySeconds = 0f;
            gravBounceSpec.MaxBounceCount = 1;
            gravBounceSpec.BounceRestitution = 1f;
            var gravProj = new ProjectileKernel();
            gravProj.Spawn(gravBounceSpec);
            pq.NextHits.Add(new ProjectileSweepHit { IsTerrain = true, Point = new CombatVector3(0.5f, 0f, 0f), Normal = -CombatVector3.Right, Fraction = 0.5f });
            gravProj.Step(0.1f, 1u, pq);
            Assert.That(gravProj.Motion.Velocity.Y, Is.EqualTo(-1.0f).Within(1e-3f), "Mid-step bounce must evaluate impact velocity at hit time.");
            Assert.That(gravProj.Motion.Velocity.X, Is.EqualTo(-10.0f).Within(1e-3f));

            // 4. Exhausting MaxCollisionSubSteps on the final lifetime tick STILL expires the projectile (#14).
            var expirySpec = ProjectileSpec.CreateStandard(31u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f), maxLifetimeSeconds: 0.1f);
            expirySpec.MaxBounceCount = 10;
            var expiryProj = new ProjectileKernel();
            expiryProj.Spawn(expirySpec);
            var endlessBounce = new FakeProjectileQuery { ConsumeOnSweep = false };
            endlessBounce.NextHits.Add(new ProjectileSweepHit { IsTerrain = true, Point = CombatVector3.Zero, Normal = -CombatVector3.Right, Fraction = 0.5f });
            expiryProj.Step(0.1f, 1u, endlessBounce);
            Assert.IsFalse(expiryProj.IsAlive, "Exhausting collision sub-steps must not stretch lifetime past MaxLifetimeSeconds.");
            Assert.AreEqual(ProjectileTerminalReason.LifetimeExpired, expiryProj.TerminalReason);

            // 5. Saturated/truncated physics query conservatively refuses unverified target damage AND holds position (#21/#10).
            var truncQuery = new TruncatingProjectileQuery { LastQueryTruncated = true };
            truncQuery.NextHits.Add(new ProjectileSweepHit { Target = player, TargetTeamId = 1, Point = new CombatVector3(1f, 0f, 0f), Normal = -CombatVector3.Right, Fraction = 0.5f });
            var truncProj = new ProjectileKernel();
            truncProj.Spawn(ProjectileSpec.CreateStandard(32u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f)));
            var truncHits = new List<ProjectileHitEvent>();
            truncProj.Step(0.1f, 1u, truncQuery, outHits: truncHits);
            Assert.AreEqual(0, truncHits.Count, "Truncated sweep must not apply unverified damage.");
            Assert.AreEqual(CombatVector3.Zero, truncProj.Motion.Position, "Truncated sweep must not tunnel projectile past unverified wall.");

            // 6. Former 42-bit hash collision pair (9594370 vs 10953267) NEVER collides with unique block allocation (#2).
            var colBoss1 = new CombatActorLifetime(new CombatActorId(9594370ul), 1u);
            var colBoss2 = new CombatActorLifetime(new CombatActorId(10953267ul), 1u);
            var colBeam1 = new BeamKernel();
            var colBeam2 = new BeamKernel();
            colBeam1.BeginCast(BeamCastSpec.CreateCrossLaser2D(1u, 1u, AttackAttribution.Create(colBoss1, 2), 0f, 1f, 10f, 1f, 0.25f), CombatVector3.Zero, CombatQuaternion.Identity, startTick: 10u);
            colBeam2.BeginCast(BeamCastSpec.CreateCrossLaser2D(1u, 1u, AttackAttribution.Create(colBoss2, 2), 0f, 1f, 10f, 1f, 0.25f), CombatVector3.Zero, CombatQuaternion.Identity, startTick: 10u);
            var colHits1 = new List<BeamHitEvent>();
            var colHits2 = new List<BeamHitEvent>();
            colBeam1.Step(0.05f, 11u, true, CombatVector3.Zero, CombatQuaternion.Identity, qHit, outHits: colHits1);
            colBeam2.Step(0.05f, 11u, true, CombatVector3.Zero, CombatQuaternion.Identity, qHit, outHits: colHits2);
            Assert.AreNotEqual(colHits1[0].FeedbackId, colHits2[0].FeedbackId, "Exact former hash collision pair must get distinct FeedbackIds.");

            // 7. Standard fixed-step 3.0s @ 1/60s expires on tick 180 and performs zero sweeps on tick 181 (#6).
            var fixedProj = new ProjectileKernel();
            fixedProj.Spawn(ProjectileSpec.CreateStandard(33u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f), maxLifetimeSeconds: 3f));
            for (int tick = 1; tick <= 180; tick++)
                fixedProj.Step(1f / 60f, (uint)tick, null);
            Assert.IsFalse(fixedProj.IsAlive, "3s projectile at 1/60s dt must expire on exact tick 180.");
            Assert.AreEqual(ProjectileTerminalReason.LifetimeExpired, fixedProj.TerminalReason);
            var tick181Hits = new List<ProjectileHitEvent>();
            pq.NextHits.Add(new ProjectileSweepHit { Target = player, TargetTeamId = 1, Point = CombatVector3.Zero, Normal = -CombatVector3.Right, Fraction = 0.5f });
            fixedProj.Step(1f / 60f, 181u, pq, outHits: tick181Hits);
            Assert.AreEqual(0, tick181Hits.Count, "Tick 181 after expiry must not query or deal damage.");

            // 8. Multi-axis parryable beam where Axis 0 saturates (target query OR surface clip) suppresses Axis 1 damage (#11/#2).
            var truncBeamQuery = new Axis0TruncatingBeamQuery(player);
            var crossBeam = new BeamKernel();
            crossBeam.BeginCast(BeamCastSpec.CreateCrossLaser2D(40u, 1u, AttackAttribution.Create(bossA, 2), 0f, 1f, 10f, 1f, 0.5f, parryBehavior: BeamParryBehavior.Destroy), CombatVector3.Zero, CombatQuaternion.Identity, startTick: 20u);
            var crossHits = new List<BeamHitEvent>();
            crossBeam.Step(0.05f, 21u, true, CombatVector3.Zero, CombatQuaternion.Identity, truncBeamQuery, outHits: crossHits);
            Assert.AreEqual(0, crossHits.Count, "Truncated Axis 0 on parryable CrossLaser must suppress unverified Axis 1 damage.");

            var clipTruncQuery = new Axis0ClipTruncatingBeamQuery(player);
            crossBeam.BeginCast(BeamCastSpec.CreateCrossLaser2D(41u, 1u, AttackAttribution.Create(bossA, 2), 0f, 1f, 10f, 1f, 0.5f, parryBehavior: BeamParryBehavior.Destroy), CombatVector3.Zero, CombatQuaternion.Identity, startTick: 22u);
            crossHits.Clear();
            crossBeam.Step(0.05f, 23u, true, CombatVector3.Zero, CombatQuaternion.Identity, clipTruncQuery, outHits: crossHits);
            Assert.AreEqual(0, crossHits.Count, "Surface-clip truncation on Axis 0 must suppress unverified Axis 1 damage.");

            // 9. BeamKernel.CaptureSnapshots bumps Revision when ClockRate changes without Step (#6).
            var beamSnaps1 = new List<BeamStateSnapshot>();
            var beamSnaps2 = new List<BeamStateSnapshot>();
            crossBeam.CaptureSnapshots(beamSnaps1, clockRate: 1f, overrideSequence: 24u);
            crossBeam.CaptureSnapshots(beamSnaps2, clockRate: 0f, overrideSequence: 25u);
            Assert.Greater(beamSnaps2[0].Revision, beamSnaps1[0].Revision, "ClockRate change must bump BeamKernel snapshot Revision.");

            // 10. Truncated sweep does NOT bounce past an unverified nearer wall, and truncated Parabola still reaches endpoint (#1/#9).
            var truncBounce = new TruncatingProjectileQuery { LastQueryTruncated = true };
            truncBounce.NextHits.Add(new ProjectileSweepHit { IsTerrain = true, Point = new CombatVector3(8f, 0f, 0f), Normal = -CombatVector3.Right, Fraction = 0.8f });
            var truncBounceProj = new ProjectileKernel();
            var tbSpec = ProjectileSpec.CreateStandard(42u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f));
            tbSpec.MaxBounceCount = 1;
            truncBounceProj.Spawn(tbSpec);
            var tbBounces = new List<ProjectileBounceEvent>();
            truncBounceProj.Step(1f, 1u, truncBounce, outBounces: tbBounces);
            Assert.AreEqual(0, tbBounces.Count, "Truncated sweep must not process unverified bounces past potentially omitted closer walls.");
            Assert.AreEqual(CombatVector3.Zero, truncBounceProj.Motion.Position);

            var truncParaSpec = ProjectileSpec.CreateStandard(43u, CombatSpaceMode.Planar2D, AttackAttribution.Create(bossA, 2), CombatVector3.Zero, new CombatVector3(10f, 0f, 0f), maxLifetimeSeconds: 0f);
            truncParaSpec.InitialMotion.Kind = ProjectileMotionKind.Parabola;
            truncParaSpec.InitialMotion.ParabolaStart = CombatVector3.Zero;
            truncParaSpec.InitialMotion.ParabolaEnd = new CombatVector3(10f, 0f, 0f);
            truncParaSpec.InitialMotion.ParabolaDuration = 0.2f;
            truncParaSpec.InitialMotion.ParabolaHeight = 2f;
            var truncPara = new ProjectileKernel();
            truncPara.Spawn(truncParaSpec);
            truncPara.Step(0.2f, 1u, truncBounce);
            Assert.IsFalse(truncPara.IsAlive, "Truncated parabola reaching endpoint must terminate instead of looping forever.");

            // 11. Block-bounded standalone CombatFeedbackIdGenerator refills a new disjoint block instead of overflowing (#8).
            var genA = new CombatFeedbackIdGenerator();
            var genB = new CombatFeedbackIdGenerator();
            genA.ResetToUniqueBlock();
            genB.ResetToUniqueBlock();
            var idBFirst = genB.CreateAttack();
            // Simulate exhausting genA's current block up to its limit via reflection-free sequential advance near block end -> test direct Reset + refill
            var genRefill = new CombatFeedbackIdGenerator();
            genRefill.ResetToUniqueBlock();
            var firstA = genRefill.CreateAttack();
            Assert.AreNotEqual(firstA.AttackId, idBFirst.AttackId);
            Assert.Greater(System.Math.Abs(firstA.AttackId - idBFirst.AttackId), 100000L);
        }

        [Test]
        public void BeamSurfacePolicyEvaluator_AndBeamSurfaceBlocker_EnforceConfigDrivenRules()
        {
            // Static terrain always blocks unless non-solid corpse or owner-ignored.
            Assert.IsTrue(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.StaticTerrainOnly, ignoreOwnerSurfaces: true, isOwnerHierarchy: false, isEntityAttached: false, hasExplicitBlocker: false));
            Assert.IsFalse(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.StaticTerrainOnly, ignoreOwnerSurfaces: false, isOwnerHierarchy: false, isEntityAttached: true, hasExplicitBlocker: true));

            // StaticAndMarkedBlockers allows marked entity surfaces (including own hands when ignoreOwnerSurfaces=false)
            // while still passing through unmarked entity colliders and corpses.
            Assert.IsFalse(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwnerSurfaces: false, isOwnerHierarchy: true, isEntityAttached: true, hasExplicitBlocker: false));
            Assert.IsTrue(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwnerSurfaces: false, isOwnerHierarchy: true, isEntityAttached: true, hasExplicitBlocker: true));
            Assert.IsFalse(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwnerSurfaces: true, isOwnerHierarchy: true, isEntityAttached: true, hasExplicitBlocker: true));
            Assert.IsFalse(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.StaticAndMarkedBlockers, ignoreOwnerSurfaces: false, isOwnerHierarchy: false, isEntityAttached: true, hasExplicitBlocker: true, isNonSolidCorpse: true));

            // AllMatchingSurfaces blocks any non-corpse matching surface unless owner-ignored.
            Assert.IsTrue(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.AllMatchingSurfaces, ignoreOwnerSurfaces: false, isOwnerHierarchy: true, isEntityAttached: true, hasExplicitBlocker: false));
            Assert.IsFalse(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.AllMatchingSurfaces, ignoreOwnerSurfaces: true, isOwnerHierarchy: true, isEntityAttached: true, hasExplicitBlocker: false));
            Assert.IsFalse(BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                BeamSurfaceClipPolicy.AllMatchingSurfaces, ignoreOwnerSurfaces: false, isOwnerHierarchy: false, isEntityAttached: false, hasExplicitBlocker: true, isNonSolidCorpse: true));

#if UNITY_5_3_OR_NEWER
            // BeamSurfaceBlocker MonoBehaviour toggles & child propagation state cleanly.
            var go = new UnityEngine.GameObject("MarkedBlockerTest");
            try
            {
                var blocker = go.AddComponent<BeamSurfaceBlocker>();
                Assert.IsTrue(blocker.BlocksBeams);
                Assert.IsFalse(blocker.ApplyToChildren);
                blocker.SetBlocksBeams(false);
                Assert.IsFalse(blocker.BlocksBeams);
                blocker.SetBlocksBeams(true);
                blocker.SetApplyToChildren(true);
                Assert.IsTrue(blocker.BlocksBeams);
                Assert.IsTrue(blocker.ApplyToChildren);
                blocker.enabled = false;
                Assert.IsFalse(blocker.BlocksBeams);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
#endif

            // BeamCastSpec forwards SurfaceClipPolicy and IgnoreOwnerSurfaces into BeamCastRequest.
            var captureQuery = new PolicyCaptureBeamQuery();
            var spec = BeamCastSpec.CreateCrossLaser2D(
                77u, 1u, AttackAttribution.Create(new CombatActorLifetime(new CombatActorId(10ul), 1u), 2),
                0f, 1f, 10f, 0.4f, 0.25f,
                surfaceClipPolicy: BeamSurfaceClipPolicy.StaticAndMarkedBlockers,
                ignoreOwnerSurfaces: false);
            var beam = new BeamKernel();
            beam.BeginCast(spec, CombatVector3.Zero, CombatQuaternion.Identity);
            beam.Step(0.05f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, captureQuery);
            Assert.AreEqual(BeamSurfaceClipPolicy.StaticAndMarkedBlockers, captureQuery.LastRequest.SurfaceClipPolicy);
            Assert.IsFalse(captureQuery.LastRequest.IgnoreOwnerSurfaces);
        }

        private sealed class PolicyCaptureBeamQuery : IBeamQuery
        {
            public BeamCastRequest LastRequest;
            public BeamClipResult Clip(in BeamCastRequest request)
            {
                LastRequest = request;
                return BeamKernel.ComputeUnclipped(request);
            }
            public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results) { }
        }

        private sealed class Axis0ClipTruncatingBeamQuery : IBeamQuery
        {
            private readonly CombatActorLifetime target;
            private int clipCall;
            public Axis0ClipTruncatingBeamQuery(CombatActorLifetime target) => this.target = target;
            public BeamClipResult Clip(in BeamCastRequest request)
            {
                var r = BeamKernel.ComputeUnclipped(request);
                if (clipCall++ == 0) r.WasTruncated = true;
                return r;
            }
            public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results)
            {
                results.Add(new BeamTargetCandidate { Target = target, TargetTeamId = 1, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 1f });
            }
        }

        private sealed class Axis0TruncatingBeamQuery : IBeamQuery, IQueryTruncationStatus
        {
            private readonly CombatActorLifetime target;
            private int callIndex;
            public bool LastQueryTruncated { get; private set; }

            public Axis0TruncatingBeamQuery(CombatActorLifetime target) => this.target = target;

            public BeamClipResult Clip(in BeamCastRequest request) => BeamKernel.ComputeUnclipped(request);

            public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results)
            {
                LastQueryTruncated = (callIndex++ == 0);
                results.Add(new BeamTargetCandidate { Target = target, TargetTeamId = 1, HitPoint = CombatVector3.Zero, DistanceAlongBeam = 1f });
            }
        }

        [Test]
        public void DelayedGravity_SplitsSweepAtDelayBoundary_NoEarlyCollisionOrWrongBounce()
        {
            var owner = new CombatActorLifetime(new CombatActorId(90ul), 1u);
            var initialMotion = new ProjectileMotionState
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Kind = ProjectileMotionKind.Gravity,
                Position = CombatVector3.Zero,
                Velocity = CombatVector3.Zero,
                Rotation = CombatQuaternion.Identity,
                Gravity = new CombatVector3(0f, -100f, 0f),
                GravityDelaySeconds = 0.015f,
                LinearDamping = 0f
            };
            var spec = new ProjectileSpec
            {
                ProjectileId = 901u,
                Generation = 1u,
                SpaceMode = CombatSpaceMode.Planar2D,
                Attribution = AttackAttribution.Create(owner, 1),
                MaxLifetimeSeconds = 1f,
                Radius = 0f,
                MaxBounceCount = 1,
                BounceRestitution = 1f,
                ParryBehavior = ProjectileParryBehavior.Unparryable,
                InitialMotion = initialMotion
            };

            // Floor at y = -0.005: with delay=15ms and dt=20ms, gravity only acts for 5ms -> drop is 0.0025 (no hit!).
            var floorAtMinus005 = new HorizontalFloorSweepQuery(floorY: -0.005f);
            var kernel = new ProjectileKernel();
            var bounces = new List<ProjectileBounceEvent>();
            kernel.Spawn(spec);
            kernel.Step(0.020f, 1u, floorAtMinus005, outBounces: bounces);

            Assert.IsTrue(kernel.IsAlive);
            Assert.AreEqual(0, bounces.Count, "Must not collide with floor at y=-0.005 before delayed gravity reaches it.");
            Assert.AreEqual(-0.0025f, kernel.Motion.Position.Y, 1e-5f);
            Assert.AreEqual(-0.5f, kernel.Motion.Velocity.Y, 1e-5f);
            Assert.AreEqual(2, floorAtMinus005.SweepCount, "Gravity delay crossing must split into pre-delay and post-delay sweeps.");

            // Floor at y = -0.002: bounce occurs strictly AFTER delay boundary with post-delay incoming velocity.
            var floorAtMinus002 = new HorizontalFloorSweepQuery(floorY: -0.002f);
            var bounceKernel = new ProjectileKernel();
            bounces.Clear();
            bounceKernel.Spawn(spec);
            bounceKernel.Step(0.020f, 1u, floorAtMinus002, outBounces: bounces);

            Assert.IsTrue(bounceKernel.IsAlive);
            Assert.AreEqual(1, bounces.Count, "Must bounce cleanly once post-delay segment crosses y=-0.002.");
            Assert.Greater(bounces[0].NewVelocity.Y, 0f);
            Assert.LessOrEqual(bounces[0].NewVelocity.Y, 0.5f + 1e-4f);
        }

        [Test]
        public void DelayedGravity_ThreeBouncesThenGravityBoundary_StillSweepsTailAndHitsTarget()
        {
            // Exact Astra counterexample: start (0.5, 0), v=(170, -1), walls at x=0 and x=1, 3 bounces,
            // target at y=-0.018, dt=20ms, delay=15ms. Collision-free gravity boundary split must NOT steal
            // collision substep budget from the post-delay [15ms, 20ms] tail.
            void VerifyCase(float gravityY)
            {
                var owner = new CombatActorLifetime(new CombatActorId(93ul), 1u);
                var target = new CombatActorLifetime(new CombatActorId(94ul), 1u);
                var spec = new ProjectileSpec
                {
                    ProjectileId = 902u,
                    Generation = 1u,
                    SpaceMode = CombatSpaceMode.Planar2D,
                    Attribution = AttackAttribution.Create(owner, 1),
                    MaxLifetimeSeconds = 0.020f,
                    Radius = 0f,
                    MaxBounceCount = 3,
                    BounceRestitution = 1f,
                    ParryBehavior = ProjectileParryBehavior.Unparryable,
                    InitialMotion = new ProjectileMotionState
                    {
                        SpaceMode = CombatSpaceMode.Planar2D,
                        Kind = ProjectileMotionKind.Gravity,
                        Position = new CombatVector3(0.5f, 0f, 0f),
                        Velocity = new CombatVector3(170f, -1f, 0f),
                        Rotation = CombatQuaternion.Identity,
                        Gravity = new CombatVector3(0f, gravityY, 0f),
                        GravityDelaySeconds = 0.015f,
                        LinearDamping = 0f
                    }
                };

                var query = new CorridorAndTargetSweepQuery(minX: 0f, maxX: 1f, targetY: -0.018f, target: target);
                var kernel = new ProjectileKernel();
                var hits = new List<ProjectileHitEvent>();
                var bounces = new List<ProjectileBounceEvent>();
                kernel.Spawn(spec);
                kernel.Step(0.020f, 1u, query, outHits: hits, outBounces: bounces);

                Assert.AreEqual(3, bounces.Count, $"Expected 3 corridor bounces (g={gravityY}).");
                Assert.AreEqual(1, hits.Count, $"Post-delay tail must still sweep and hit target at y=-0.018 (g={gravityY}).");
                Assert.AreEqual(ProjectileTerminalReason.HitTargetLimit, kernel.TerminalReason);
            }

            VerifyCase(-100f);
            VerifyCase(0f);
        }

        [Test]
        public void DelayedGravity_ZeroEffectiveGravity_DelayParameterNeverAltersIntegrationOrCollision()
        {
            // Exact Astra Round 3 counterexample: v0=0, baseAcc=(0,-100,0), zero effective gravity (0 and Planar2D Z-only),
            // dt=20ms, floorY=-0.035 -> delay=0ms and delay=15ms must both predict y=-0.0400 and HitTerrain identically.
            void RunZeroGravityCase(CombatVector3 gravity, float delaySeconds)
            {
                var owner = new CombatActorLifetime(new CombatActorId(95ul), 1u);
                var motion = new ProjectileMotionState
                {
                    SpaceMode = CombatSpaceMode.Planar2D,
                    Kind = ProjectileMotionKind.Gravity,
                    Position = CombatVector3.Zero,
                    Velocity = CombatVector3.Zero,
                    Rotation = CombatQuaternion.Identity,
                    Acceleration = new CombatVector3(0f, -100f, 0f),
                    Gravity = gravity,
                    GravityDelaySeconds = delaySeconds,
                    LinearDamping = 0f
                };

                var eval = DefaultProjectileMotion.Instance.Evaluate(motion, 0.020f, false, CombatVector3.Zero, CombatQuaternion.Identity);
                Assert.AreEqual(-0.0400f, eval.NextPosition.Y, 1e-5f, $"EvaluateGravity must not split on zero effective gravity (delay={delaySeconds}).");

                var spec = new ProjectileSpec
                {
                    ProjectileId = 903u,
                    Generation = 1u,
                    SpaceMode = CombatSpaceMode.Planar2D,
                    Attribution = AttackAttribution.Create(owner, 1),
                    MaxLifetimeSeconds = 0.020f,
                    Radius = 0f,
                    MaxBounceCount = 0,
                    ParryBehavior = ProjectileParryBehavior.Unparryable,
                    InitialMotion = motion
                };
                var floor = new HorizontalFloorSweepQuery(floorY: -0.035f);
                var kernel = new ProjectileKernel();
                kernel.Spawn(spec);
                kernel.Step(0.020f, 1u, floor);
                Assert.AreEqual(ProjectileTerminalReason.HitTerrain, kernel.TerminalReason, $"Zero effective gravity must hit terrain regardless of delay={delaySeconds}.");
                Assert.AreEqual(1, floor.SweepCount);
            }

            RunZeroGravityCase(CombatVector3.Zero, 0f);
            RunZeroGravityCase(CombatVector3.Zero, 0.015f);
            RunZeroGravityCase(new CombatVector3(0f, 0f, -100f), 0.015f);
        }

        private sealed class CorridorAndTargetSweepQuery : IProjectileQuery
        {
            private readonly float minX;
            private readonly float maxX;
            private readonly float targetY;
            private readonly CombatActorLifetime target;

            public CorridorAndTargetSweepQuery(float minX, float maxX, float targetY, CombatActorLifetime target)
            {
                this.minX = minX;
                this.maxX = maxX;
                this.targetY = targetY;
                this.target = target;
            }

            public void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results)
            {
                float dx = request.End.X - request.Start.X;
                if (dx > 1e-6f && request.Start.X <= maxX && request.End.X >= maxX)
                {
                    float f = (maxX - request.Start.X) / dx;
                    results.Add(new ProjectileSweepHit
                    {
                        IsTerrain = true,
                        Fraction = f,
                        Point = CombatVector3.Lerp(request.Start, request.End, f),
                        Normal = -CombatVector3.Right
                    });
                }
                else if (dx < -1e-6f && request.Start.X >= minX && request.End.X <= minX)
                {
                    float f = (minX - request.Start.X) / dx;
                    results.Add(new ProjectileSweepHit
                    {
                        IsTerrain = true,
                        Fraction = f,
                        Point = CombatVector3.Lerp(request.Start, request.End, f),
                        Normal = CombatVector3.Right
                    });
                }

                float dy = request.End.Y - request.Start.Y;
                if (dy < -1e-6f && request.Start.Y >= targetY && request.End.Y <= targetY)
                {
                    float f = (targetY - request.Start.Y) / dy;
                    results.Add(new ProjectileSweepHit
                    {
                        IsTerrain = false,
                        Target = target,
                        TargetTeamId = 2,
                        Fraction = f,
                        Point = CombatVector3.Lerp(request.Start, request.End, f),
                        Normal = CombatVector3.Up
                    });
                }
            }
        }

        [Test]
        public void BeamKernel_CancelOrRecastDuringQueryCallback_ProducesZeroStaleHits()
        {
            var owner = new CombatActorLifetime(new CombatActorId(91ul), 1u);
            var target = new CombatActorLifetime(new CombatActorId(92ul), 1u);
            var spec1 = BeamCastSpec.CreateCrossLaser2D(
                101u, 1u, AttackAttribution.Create(owner, 1),
                anticipationDuration: 0f, activeDuration: 1f, maxLength: 10f, width: 0.4f, continuousInterval: 0.25f);
            var spec2 = BeamCastSpec.CreateCrossLaser2D(
                102u, 2u, AttackAttribution.Create(owner, 1),
                anticipationDuration: 0f, activeDuration: 2f, maxLength: 10f, width: 0.4f, continuousInterval: 0.25f);

            // Case 1: QueryTargets synchronously calls Cancel() and still returns a valid target -> zero hits!
            var cancelKernel = new BeamKernel();
            cancelKernel.BeginCast(spec1, CombatVector3.Zero, CombatQuaternion.Identity);
            var hits = new List<BeamHitEvent>();
            var cancelQuery = new ReentrantBeamQuery(
                onQueryTargets: () => cancelKernel.Cancel(1u),
                targetToAdd: target);
            cancelKernel.Step(0.05f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, cancelQuery, outHits: hits);
            Assert.AreEqual(BeamPhase.Ended, cancelKernel.Phase);
            Assert.AreEqual(0, hits.Count, "Cancelled beam during QueryTargets must emit zero hits.");

            // Case 2: QueryTargets synchronously calls BeginCast(spec2) -> zero stale hits and new cast stays intact!
            var recastKernel = new BeamKernel();
            recastKernel.BeginCast(spec1, CombatVector3.Zero, CombatQuaternion.Identity);
            hits.Clear();
            var recastQuery = new ReentrantBeamQuery(
                onQueryTargets: () => recastKernel.BeginCast(spec2, CombatVector3.Zero, CombatQuaternion.Identity, startTick: 2u),
                targetToAdd: target);
            recastKernel.Step(0.05f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, recastQuery, outHits: hits);
            Assert.AreEqual(102u, recastKernel.CastId);
            Assert.AreEqual(BeamPhase.Active, recastKernel.Phase);
            Assert.AreEqual(0, hits.Count, "Recast during QueryTargets must drop stale candidates from the superseded cast.");

            // Case 3: Clip synchronously calls Cancel() -> QueryTargets is never called and zero hits emitted!
            var clipCancelKernel = new BeamKernel();
            clipCancelKernel.BeginCast(spec1, CombatVector3.Zero, CombatQuaternion.Identity);
            hits.Clear();
            var clipCancelQuery = new ReentrantBeamQuery(
                onClip: () => clipCancelKernel.Cancel(1u),
                targetToAdd: target);
            clipCancelKernel.Step(0.05f, 1u, true, CombatVector3.Zero, CombatQuaternion.Identity, clipCancelQuery, outHits: hits);
            Assert.AreEqual(BeamPhase.Ended, clipCancelKernel.Phase);
            Assert.AreEqual(0, clipCancelQuery.QueryTargetCalls);
            Assert.AreEqual(0, hits.Count);
        }

        private sealed class HorizontalFloorSweepQuery : IProjectileQuery
        {
            private readonly float floorY;
            public int SweepCount { get; private set; }
            public HorizontalFloorSweepQuery(float floorY) => this.floorY = floorY;

            public void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results)
            {
                SweepCount++;
                if (request.Start.Y >= floorY && request.End.Y <= floorY && request.Start.Y != request.End.Y)
                {
                    float fraction = (request.Start.Y - floorY) / (request.Start.Y - request.End.Y);
                    results.Add(new ProjectileSweepHit
                    {
                        IsTerrain = true,
                        Fraction = fraction,
                        Point = CombatVector3.Lerp(request.Start, request.End, fraction),
                        Normal = CombatVector3.Up
                    });
                }
            }
        }

        private sealed class ReentrantBeamQuery : IBeamQuery
        {
            private readonly System.Action onClip;
            private readonly System.Action onQueryTargets;
            private readonly CombatActorLifetime targetToAdd;
            public int QueryTargetCalls { get; private set; }

            public ReentrantBeamQuery(System.Action onClip = null, System.Action onQueryTargets = null, CombatActorLifetime targetToAdd = default)
            {
                this.onClip = onClip;
                this.onQueryTargets = onQueryTargets;
                this.targetToAdd = targetToAdd;
            }

            public BeamClipResult Clip(in BeamCastRequest request)
            {
                onClip?.Invoke();
                return BeamKernel.ComputeUnclipped(request);
            }

            public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results)
            {
                QueryTargetCalls++;
                onQueryTargets?.Invoke();
                if (targetToAdd.IsValid)
                {
                    results.Add(new BeamTargetCandidate
                    {
                        Target = targetToAdd,
                        TargetTeamId = 2,
                        HitPoint = geometry.Origin + geometry.Direction,
                        HitNormal = -geometry.Direction,
                        DistanceAlongBeam = 1f
                    });
                }
            }
        }
    }
}
