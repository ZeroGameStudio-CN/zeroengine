using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.MultiPart;
using ZeroEngine.Combat.Projectiles;
using ZeroEngine.Multiplayer.Combat;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Combat.Tests
{
    public class CombatBridgeTests
    {
        [Test]
        public void ProjectileMotionBridge_RoundTrips2DLinearAndActiveGravity_RejectsLossyAnd3D()
        {
            var linear2D = ProjectileMotionState.CreateLinear(
                CombatSpaceMode.Planar2D,
                new CombatVector3(2f, 3f, 0f),
                new CombatVector3(12f, 0f, 0f));

            Assert.IsTrue(CombatProjectileMotionBridge.TryToMotionSnapshot(linear2D, 1.0d, 0.02f, out var snap));
            Assert.IsTrue(snap.IsValid);
            Assert.AreEqual(MotionKind.Flight, snap.Kind);

            Assert.IsTrue(CombatProjectileMotionBridge.TryFromMotionSnapshot(snap, out var back));
            Assert.AreEqual(ProjectileMotionKind.Linear, back.Kind);
            Assert.AreEqual(12f, back.Velocity.X, 1e-4f);

            // Already-active gravity MUST NOT restart its delay after round-trip.
            var activeGrav = new ProjectileMotionState
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Kind = ProjectileMotionKind.Gravity,
                Position = new CombatVector3(1f, 5f, 0f),
                Velocity = new CombatVector3(5f, 0f, 0f),
                Gravity = new CombatVector3(0f, -9.8f, 0f),
                GravityDelaySeconds = 0.5f,
                ElapsedSeconds = 1.2f
            };
            Assert.IsTrue(CombatProjectileMotionBridge.TryToMotionSnapshot(activeGrav, 1.2d, 0.02f, out var gravSnap));
            Assert.IsTrue(gravSnap.GravityActive);
            Assert.AreEqual(0f, gravSnap.GravityDelay, 1e-5f);
            Assert.IsTrue(CombatProjectileMotionBridge.TryFromMotionSnapshot(gravSnap, out var gravBack));
            Assert.AreEqual(0f, gravBack.GravityDelaySeconds, 1e-5f);

            // Lossy combination (ANY non-zero base acceleration including 0.0009 BEFORE delayed gravity) is rejected (#7).
            var lossyGrav = activeGrav;
            lossyGrav.ElapsedSeconds = 0.1f;
            lossyGrav.Acceleration = new CombatVector3(0.0009f, 0f, 0f);
            Assert.IsFalse(CombatProjectileMotionBridge.TryToMotionSnapshot(lossyGrav, 0.1d, 0.02f, out _));

            // Parabola with default duration=0 maps to 1f (matching kernel); negative arc height is rejected (#8).
            var paraDefault = new ProjectileMotionState
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Kind = ProjectileMotionKind.Parabola,
                ParabolaStart = CombatVector3.Zero,
                ParabolaEnd = new CombatVector3(10f, 0f, 0f),
                ParabolaDuration = 0f,
                ParabolaHeight = 2f
            };
            Assert.IsTrue(CombatProjectileMotionBridge.TryToMotionSnapshot(paraDefault, 0d, 0.02f, out var paraSnap));
            Assert.AreEqual(1f, paraSnap.ParabolaDuration, 1e-5f);
            var paraNeg = paraDefault;
            paraNeg.ParabolaHeight = -1f;
            Assert.IsFalse(CombatProjectileMotionBridge.TryToMotionSnapshot(paraNeg, 0d, 0.02f, out _));

            // Reverse bridge preserves tiny non-zero acceleration (0.0005, 0) as Accelerated and rejects sub-1e-4 parabola duration (#7/#8).
            var tinyAccelSnap = snap;
            tinyAccelSnap.Acceleration = new MotionVector2(0.0005f, 0f);
            Assert.IsTrue(CombatProjectileMotionBridge.TryFromMotionSnapshot(tinyAccelSnap, out var tinyAccelBack));
            Assert.AreEqual(ProjectileMotionKind.Accelerated, tinyAccelBack.Kind);
            var tinyParaSnap = paraSnap;
            tinyParaSnap.ParabolaDuration = 0.00005f;
            Assert.IsFalse(CombatProjectileMotionBridge.TryFromMotionSnapshot(tinyParaSnap, out _));

            // MaxSpeed clamp cannot be carried by MotionSnapshot -> rejected cleanly (#16).
            var cappedAccel = linear2D;
            cappedAccel.Kind = ProjectileMotionKind.Accelerated;
            cappedAccel.Acceleration = new CombatVector3(5f, 0f, 0f);
            cappedAccel.MaxSpeed = 15f;
            Assert.IsFalse(CombatProjectileMotionBridge.TryToMotionSnapshot(cappedAccel, 1.0d, 0.02f, out _));

            // TurnTowardPoint | Gravity cannot be represented losslessly -> rejected cleanly (#16).
            var comboSnap = snap;
            comboSnap.Features = FlightFeatures.DriveVelocity | FlightFeatures.TurnTowardPoint | FlightFeatures.Gravity;
            Assert.IsFalse(CombatProjectileMotionBridge.TryFromMotionSnapshot(comboSnap, out _));

            // Double SampleTime precision preserved at large epoch timestamps (#17).
            const double tA = 1700000000.00d;
            const double tB = 1700000000.02d;
            Assert.IsTrue(CombatProjectileMotionBridge.TryToMotionSnapshot(linear2D, tA, 0.02f, out var snapA));
            Assert.IsTrue(CombatProjectileMotionBridge.TryToMotionSnapshot(linear2D, tB, 0.02f, out var snapB));
            Assert.AreEqual(tA, snapA.SampleTime, 1e-9d);
            Assert.AreEqual(tB, snapB.SampleTime, 1e-9d);
            Assert.AreNotEqual(snapA.SampleTime, snapB.SampleTime);

            // Gravity delay round-trip at 0.32 / 0.34 / dt=0.02 matches exact continuous gravity integration (#15).
            var delayOrig = new ProjectileMotionState
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Kind = ProjectileMotionKind.Gravity,
                Position = CombatVector3.Zero,
                Velocity = new CombatVector3(5f, 0f, 0f),
                Gravity = new CombatVector3(0f, -10f, 0f),
                GravityDelaySeconds = 0.34f,
                ElapsedSeconds = 0.32f
            };
            Assert.IsTrue(CombatProjectileMotionBridge.TryToMotionSnapshot(delayOrig, 0.32d, 0.02f, out var delaySnap));
            Assert.IsTrue(CombatProjectileMotionBridge.TryFromMotionSnapshot(delaySnap, out var delayRoundTrip));
            var stepOrig = DefaultProjectileMotion.Instance.Evaluate(delayOrig, 0.02f, false, default, default);
            var stepRt = DefaultProjectileMotion.Instance.Evaluate(delayRoundTrip, 0.02f, false, default, default);
            Assert.AreEqual(stepOrig.NextVelocity.Y, stepRt.NextVelocity.Y, 1e-4f);

            // 3D motion rejected cleanly.
            var linear3D = ProjectileMotionState.CreateLinear(
                CombatSpaceMode.Spatial3D,
                new CombatVector3(1f, 2f, 3f),
                new CombatVector3(0f, 0f, 10f));
            Assert.IsFalse(CombatProjectileMotionBridge.TryToMotionSnapshot(linear3D, 1.0d, 0.02f, out _));
        }

        [Test]
        public void ReplicatedBeamMirror_MultiBossIsolation_StaleEndRejection_AndOwnerGenerationFencing()
        {
            var mirror = new ReplicatedBeamMirror();
            var bossA = new CombatActorLifetime(new CombatActorId(55ul), 1u);
            var bossB = new CombatActorLifetime(new CombatActorId(56ul), 1u);

            var snapA = new BeamStateSnapshot
            {
                Epoch = 1u,
                Revision = 2u,
                CastId = 1u,
                AxisId = 0,
                Generation = 1u,
                OwnerLifetime = bossA,
                Origin = CombatVector3.Zero,
                Direction = CombatVector3.Right,
                Phase = BeamPhase.Active,
                MaxLength = 20f,
                ClippedLength = 8f,
                Width = 1f,
                ClockRate = 1f
            };
            var snapB = snapA;
            snapB.OwnerLifetime = bossB;

            // 1. Two concurrent Bosses with identical per-rig CastId=1, Axis=0, Gen=1 MUST NOT collide!
            var changes = new List<ReplicatedBeamReconcileEntry>();
            mirror.ApplyBaseline(1u, baselineSequence: 1u, new[] { snapA, snapB }, changes);
            Assert.AreEqual(2, mirror.ActiveCount);
            Assert.AreEqual(ReplicatedBeamApplyKind.LateJoinRestored, changes[0].Kind);

            // 2. Out-of-order stale End (rev=1 < active rev=2) MUST NOT kill active beamA!
            var keyA = new ReplicatedBeamKey(bossA, 1u, 0, 1u);
            Assert.IsFalse(mirror.ApplyEnd(1u, keyA, revision: 1u));
            Assert.AreEqual(2, mirror.ActiveCount);

            // 3. Newer End kills ONLY bossA's beam; bossB's identical CastId=1 stays alive!
            Assert.IsTrue(mirror.ApplyEnd(1u, keyA, revision: 3u));
            Assert.AreEqual(1, mirror.ActiveCount);

            // Delayed stale snapshot (rev=3 <= End rev=3) is rejected, while strictly newer rev=4 (out-of-order End(v3) before Active(v4)) wins symmetrically (#2).
            var staleA = snapA;
            staleA.Revision = 3u;
            staleA.AuthoritativeSequence = 2u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Ignored, mirror.ApplySnapshot(staleA));

            var outOfOrderNewerA = snapA;
            outOfOrderNewerA.Revision = 4u;
            outOfOrderNewerA.AuthoritativeSequence = 3u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Spawned, mirror.ApplySnapshot(outOfOrderNewerA));
            Assert.IsTrue(mirror.ApplyEnd(1u, keyA, revision: 5u));
            Assert.AreEqual(1, mirror.ActiveCount);

            // 3b. Sequenced baseline does NOT prune a newer cast (AuthoritativeSequence=12, Revision=1) when baseline is seq=10,
            //     AND blocks late stale delta (seq=9) from resurrecting a beam pruned by baseline seq=10 (#1).
            var newCastAfterBaseline = snapB;
            newCastAfterBaseline.CastId = 99u;
            newCastAfterBaseline.Revision = 1u;
            newCastAfterBaseline.AuthoritativeSequence = 12u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Spawned, mirror.ApplySnapshot(newCastAfterBaseline));
            mirror.ApplyBaseline(1u, baselineSequence: 10u, System.Array.Empty<BeamStateSnapshot>(), changes);
            Assert.AreEqual(1, mirror.ActiveCount, "Post-baseline cast (seq=12, rev=1) must survive baseline seq=10.");

            var latePrunedB = snapB;
            latePrunedB.Revision = 99u;
            latePrunedB.AuthoritativeSequence = 9u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Ignored, mirror.ApplySnapshot(latePrunedB), "Late delta <= baselineSequence must not resurrect pruned beam.");

            // Unsequenced (AuthoritativeSequence=0) delta MUST NOT bypass sequenced baseline (#1).
            var unseqDelta = snapB;
            unseqDelta.CastId = 100u;
            unseqDelta.Revision = 5u;
            unseqDelta.AuthoritativeSequence = 0u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Ignored, mirror.ApplySnapshot(unseqDelta), "AuthoritativeSequence=0 must not bypass sequenced baseline.");

            // 4. Owner generation termination prevents stale death from killing recycled Gen 2,
            //    and prevents stale Gen 1 snapshots from resurrecting after death.
            var bossBGen2 = new CombatActorLifetime(new CombatActorId(56ul), 2u);
            var snapBGen2 = snapB;
            snapBGen2.OwnerLifetime = bossBGen2;
            snapBGen2.AuthoritativeSequence = 15u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Spawned, mirror.ApplySnapshot(snapBGen2));
            Assert.AreEqual(2, mirror.ActiveCount);

            Assert.AreEqual(1, mirror.RemoveBeamsForOwner(bossB, epoch: 1u));
            Assert.AreEqual(1, mirror.ActiveCount, "Gen 1 death must NOT remove recycled Gen 2 beam.");
            snapB.AuthoritativeSequence = 16u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Ignored, mirror.ApplySnapshot(snapB), "Stale Gen 1 beam cannot resurrect after Gen 1 died.");

            // 5. ClearAtSequence preserves/advances baseline watermark so delayed unreliable baselines/snapshots
            //    older than the reliable clear RPC can NEVER resurrect permanent ghost beams.
            var clearMirror = new ReplicatedBeamMirror();
            var beam100 = snapA;
            beam100.AuthoritativeSequence = 100u;
            beam100.Revision = 10u;
            clearMirror.ApplyBaseline(1u, baselineSequence: 100u, new[] { beam100 }, changes);
            Assert.AreEqual(1, clearMirror.ActiveCount);

            // Reliable clear at sequence 102 clears active beams and advances watermark to 102.
            clearMirror.ClearAtSequence(1u, clearSequence: 102u, changes);
            Assert.AreEqual(0, clearMirror.ActiveCount);

            // Delayed unreliable baseline (seq=100) and snapshot (seq=101) MUST be ignored.
            clearMirror.ApplyBaseline(1u, baselineSequence: 100u, new[] { beam100 }, changes);
            Assert.AreEqual(0, clearMirror.ActiveCount);
            var delayedSnap = beam100;
            delayedSnap.AuthoritativeSequence = 101u;
            delayedSnap.Revision = 11u;
            Assert.AreEqual(ReplicatedBeamApplyKind.Ignored, clearMirror.ApplySnapshot(delayedSnap));
            Assert.AreEqual(0, clearMirror.ActiveCount);

            // Strictly newer cast at seq=103 still succeeds cleanly.
            var nextBeam = beam100;
            nextBeam.CastId = 2u;
            nextBeam.AuthoritativeSequence = 103u;
            nextBeam.Revision = 1u;
            clearMirror.ApplyBaseline(1u, baselineSequence: 103u, new[] { nextBeam }, changes);
            Assert.AreEqual(1, clearMirror.ActiveCount);
        }

        [Test]
        public void ReplicatedMultiPartRigMirror_RetainsTombstoneAfterRemoval_AllowsNewerGeneration()
        {
            var mirror = new ReplicatedMultiPartRigMirror();
            var ownerGen1 = new CombatActorLifetime(new CombatActorId(88ul), 1u);

            var snap1 = new MultiPartRigSnapshot
            {
                Epoch = 1u,
                Revision = 1u,
                OwnerLifetime = ownerGen1,
                EncounterGeneration = 1u,
                SampleTick = 10u,
                Parts = new[] { new MultiPartSlotSnapshot { SlotId = "sword_0", Active = true, Alive = true } }
            };

            Assert.IsTrue(mirror.ApplySnapshot(snap1));
            Assert.IsTrue(mirror.HasAuthoritativeProjection(ownerGen1.ActorId));

            // Remove rig -> tombstone prevents stale packets for Gen 1 / Encounter 1 from resurrecting it!
            Assert.IsTrue(mirror.RemoveRig(ownerGen1, epoch: 1u, encounterGeneration: 1u));
            Assert.IsFalse(mirror.HasAuthoritativeProjection(ownerGen1.ActorId));

            var staleResurrect = snap1;
            staleResurrect.Revision = 99u;
            Assert.IsFalse(mirror.ApplySnapshot(staleResurrect), "Removed rig must not be resurrected by stale encounter packet.");

            // Strictly newer encounter generation rebinds cleanly, and older encounter removal cannot touch it (#3).
            var snapEncounter2 = snap1;
            snapEncounter2.EncounterGeneration = 2u;
            snapEncounter2.Revision = 1u;
            Assert.IsTrue(mirror.ApplySnapshot(snapEncounter2));
            Assert.IsFalse(mirror.RemoveRig(ownerGen1, epoch: 1u, encounterGeneration: 1u));
            Assert.IsTrue(mirror.HasAuthoritativeProjection(ownerGen1.ActorId));

            // Explicit TerminateOwner terminates entire OwnerLifetime across all encounters while allowing Gen 2.
            Assert.IsTrue(mirror.TerminateOwner(ownerGen1, epoch: 1u));
            Assert.IsFalse(mirror.HasAuthoritativeProjection(ownerGen1.ActorId));
            var snapEncounter3SameGen = snap1;
            snapEncounter3SameGen.EncounterGeneration = 3u;
            Assert.IsFalse(mirror.ApplySnapshot(snapEncounter3SameGen));
            var snapGen2 = snap1;
            snapGen2.OwnerLifetime = new CombatActorLifetime(ownerGen1.ActorId, 2u);
            snapGen2.EncounterGeneration = 1u;
            Assert.IsTrue(mirror.ApplySnapshot(snapGen2));
        }

        [Test]
        public void HurtboxHistory2D_SupportsBoundedRewindMeleeRaySweptProjectileAndMultiPartImmunity()
        {
            var history = new HurtboxHistoryBuffer2D(samplesPerTrack: 16);
            history.BeginEpoch(1u);

            for (uint tick = 100u; tick <= 110u; tick++)
            {
                float x = tick - 100u;
                Assert.That(history.Record(new HurtboxSample2D(
                    epoch: 1u,
                    entityId: 42ul,
                    spawnGeneration: 1u,
                    partId: 0,
                    authorityTick: tick,
                    shape: HurtboxShapeKind.Aabb,
                    centerX: x,
                    centerY: 0f,
                    halfWidth: 0.5f,
                    halfHeight: 1.0f,
                    radius: 0f,
                    damageMask: 0x01u,
                    enabled: true,
                    isInvulnerable: false,
                    isDodging: tick == 106u)), Is.True);
            }

            var hits = new List<HurtboxHitResult2D>();
            int count = history.QueryAabbAtTick(
                currentAuthorityTick: 110u,
                requestedTick: 105d,
                maxRewindTicks: 7.5d,
                centerX: 5.0f,
                centerY: 0f,
                halfWidth: 0.6f,
                halfHeight: 0.6f,
                damageMask: 0x01u,
                excludeEntityId: 1ul,
                hits);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(hits[0].EntityId, Is.EqualTo(42ul));

            // Requesting rewind beyond 150ms (tick 100, x=0) gets clamped to tick 102.5 (x=2.5) => miss at x=0.
            count = history.QueryAabbAtTick(110u, 100d, 7.5d, 0f, 0f, 0.5f, 0.5f, 0x01u, 1ul, hits);
            Assert.That(count, Is.EqualTo(0));

            // Dodging at tick 106 prevents hit.
            count = history.QueryAabbAtTick(110u, 106d, 7.5d, 6.0f, 0f, 0.5f, 0.5f, 0x01u, 1ul, hits);
            Assert.That(count, Is.EqualTo(0));

            // Hitscan ray at tick 108 (target at x=8).
            Assert.That(history.TryQueryRayAtTick(110u, 108d, 7.5d, 2f, 0f, 1f, 0f, 10f, 0x01u, 1ul, out HurtboxHitResult2D rayHit), Is.True);
            Assert.That(rayHit.HitX, Is.EqualTo(7.5f).Within(0.01f));

            // Time-aligned swept projectile flying from x=8.5 to x=11.5 across ticks 109..110 hits target moving x=9..10.
            Assert.That(history.TryQuerySweptSegmentAlongTime(
                currentAuthorityTick: 110u,
                startTick: 109d,
                endTick: 110d,
                maxRewindTicks: 7.5d,
                startX: 8.5f,
                startY: 0f,
                endX: 11.5f,
                endY: 0f,
                projectileRadius: 0.2f,
                damageMask: 0x01u,
                excludeEntityId: 1ul,
                out HurtboxHitResult2D sweptHit), Is.True);
            Assert.That(sweptHit.EntityId, Is.EqualTo(42ul));
            Assert.That(sweptHit.SampledTick, Is.GreaterThanOrEqualTo(109d));
        }

        [Test]
        public void DuelMatchRuleset_EnforcesBO3_ReconnectPreservesDamagedHealth_DoubleKo_AndMutualRematch()
        {
            SessionTimingProfile timing = SessionTimingProfile.Create50HzAction();
            var duel = new DuelMatchRuleset(timing, DuelMatchFormat.BestOf3, maxHealth: 100, roundDurationSeconds: 60.0, interRoundDelaySeconds: 2.0);

            Assert.That(duel.TryStartMatch(100u), Is.True);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Countdown));

            duel.Tick(249u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Countdown));
            duel.Tick(250u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Active));

            duel.SetSeatHealth(1, 17);
            var snap = new DuelSeatReconnectSnapshot(duel.MatchEpoch, duel.RoundEpoch, 17f, 0f, 50f, false, 3.5f, 0.5f, 4, 2);
            Assert.That(duel.TryHandleDisconnect(1, 300u, snap), Is.True);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.ReconnectGrace));
            Assert.That(duel.TryGetReconnectSnapshot(1, out DuelSeatReconnectSnapshot restored), Is.True);
            Assert.That(restored.CurrentHealth, Is.EqualTo(17f));

            Assert.That(duel.TryCompleteReconnect(1, 400u), Is.True);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Countdown));
            Assert.That(duel.GetHealth(1), Is.EqualTo(17));

            duel.Tick(550u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Active));

            duel.SetSeatHealth(1, 0);
            duel.Tick(560u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.RoundEnded));
            Assert.That(duel.Seat0Wins, Is.EqualTo(1));
            Assert.That(duel.Seat1Wins, Is.EqualTo(0));

            Assert.That(duel.TryBeginNextRound(660u), Is.True);
            duel.Tick(810u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Active));
            duel.SetSeatHealth(0, 0);
            duel.SetSeatHealth(1, 0);
            duel.Tick(820u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.RoundEnded));
            Assert.That(duel.LastOutcomeReason, Is.EqualTo(DuelRoundOutcomeReason.DoubleKnockout));
            Assert.That(duel.Seat0Wins, Is.EqualTo(1));

            Assert.That(duel.TryBeginNextRound(920u), Is.True);
            duel.Tick(1070u);
            duel.SetSeatHealth(1, 0);
            duel.Tick(1080u);
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.MatchEnded));
            Assert.That(duel.MatchWinner, Is.EqualTo(0));

            uint oldMatchEpoch = duel.MatchEpoch;
            Assert.That(duel.TrySetRematchVote(0, oldMatchEpoch, true), Is.True);
            Assert.That(duel.TryCommitMutualRematch(1100u), Is.False);
            Assert.That(duel.TrySetRematchVote(1, oldMatchEpoch, true), Is.True);
            Assert.That(duel.TryCommitMutualRematch(1100u), Is.True);
            Assert.That(duel.MatchEpoch, Is.EqualTo(oldMatchEpoch + 1u));
            Assert.That(duel.Seat0Wins, Is.EqualTo(0));
            Assert.That(duel.Phase, Is.EqualTo(DuelMatchPhase.Countdown));
        }
    }
}
