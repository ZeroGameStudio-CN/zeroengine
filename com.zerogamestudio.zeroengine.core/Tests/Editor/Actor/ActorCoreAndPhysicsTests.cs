using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Actor;
#if ZEROENGINE_PHYSICS2D
using ZeroEngine.Actor.Physics2D;
#endif
#if ZEROENGINE_PHYSICS3D
using ZeroEngine.Actor.Physics3D;
#endif

namespace ZeroEngine.Tests.Actor
{
    [TestFixture]
    public sealed class ActorCoreAndPhysicsTests
    {
        private readonly List<Object> owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = owned.Count - 1; i >= 0; i--)
                if (owned[i]) Object.DestroyImmediate(owned[i]);
            owned.Clear();
        }

        [Test]
        public void LocalActorAuthority_IsAuthoritativeOwnerAndNotProxy()
        {
            IActorAuthority auth = LocalActorAuthority.Instance;
            Assert.That(auth.IsAuthoritative, Is.True);
            Assert.That(auth.IsOwner, Is.True);
            Assert.That(auth.IsProxy, Is.False);
            Assert.That(auth.NetworkActorId, Is.EqualTo(0UL));
        }

        [TestCase(0f, 21f, 0f)]
        [TestCase(5f, 21f, 5f)]
        [TestCase(-5f, -21f, -5f)]
        [TestCase(-5f, 21f, 0f)]
        [TestCase(5f, 2f, 2f)]
        [TestCase(-5f, 0f, 0f)]
        public void DrivenX_RetainsOnlyUnblockedDrive(float drive, float contact, float expected)
        {
            var state = new ActorMotionState { MotorDrivenX = true };
            state.WriteVelocity(new ActorVector3(drive, 1f), .5f);
            state.ObserveBodyVelocity(new ActorVector3(contact * .5f, -3f), .5f, true);
            Assert.That(state.WorkspaceVelocity, Is.EqualTo(new ActorVector3(expected, -6f)));
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(expected * .5f));
            state.ObserveBodyVelocity(state.CurrentVelocity, .5f, true);
            Assert.That(state.ApplyImpulse(new ActorVector3(-12f, 0f), .5f).X, Is.EqualTo((expected - 12f) * .5f));
        }

        [Test]
        public void DrivenX_SpeedChangesAndSleepCannotAdoptAnUnobservedPush()
        {
            var state = new ActorMotionState { MotorDrivenX = true };
            state.WriteVelocity(new ActorVector3(4f, 0f), 1f);
            var push = new ActorVector3(20f, 0f);
            state.HandleTimeScaleChanged(.5f, push, 5f, false, true, out var slow, out _);
            Assert.That(slow.X, Is.EqualTo(2f));
            state.HandleTimeScaleChanged(0f, push, 5f, false, true, out _, out _);
            state.HandleTimeScaleChanged(1f, push, 5f, false, true, out var thaw, out _);
            Assert.That(thaw.X, Is.EqualTo(4f));
            var token = new object();
            Assert.That(state.TrySuspendActivity(token, push, 0f, 1f, false, true), Is.True);
            Assert.That(state.ResumeActivity(token, push, 0f, 1f, out var woke, out _), Is.True);
            Assert.That(woke.X, Is.EqualTo(4f));
            state.HandleTimeScaleChanged(0f, woke, 5f, false, true, out _, out _);
            state.WriteVelocity(new ActorVector3(-8, 3), 0f);
            state.HandleTimeScaleChanged(1f, push, 5f, false, true, out var command, out _);
            Assert.That(command, Is.EqualTo(new ActorVector3(-8, 3)));
        }

        [Test]
        public void DrivenX_IsOptInAndDoesNotAffectSpatialBodies()
        {
            var velocity = new ActorVector3(22, -9);
            var raw = new ActorMotionState();
            var spatial = new ActorMotionState(PhysicsSpaceMode.Spatial3D) { MotorDrivenX = true };
            raw.ObserveBodyVelocity(velocity, 1f, true);
            spatial.ObserveBodyVelocity(velocity, 1f, true);
            Assert.That(raw.CurrentVelocity, Is.EqualTo(velocity));
            Assert.That(spatial.CurrentVelocity, Is.EqualTo(velocity));
            Assert.That(raw.ShouldWriteHorizontalVelocity(velocity.X), Is.False);
            Assert.That(spatial.ShouldWriteHorizontalVelocity(velocity.X), Is.False);
        }

        [Test]
        public void DrivenX_FrozenObservationClearsPushWithoutMutatingWorkspace()
        {
            var state = new ActorMotionState { MotorDrivenX = true };
            state.WriteVelocity(new ActorVector3(4f, -2f), 1f);
            state.HandleTimeScaleChanged(0f, new ActorVector3(4f, -2f), 5f, false, true, out _, out _);

            // External collider pushes the frozen body horizontally.
            state.ObserveBodyVelocity(new ActorVector3(25f, 0f), 0f, syncWorkspace: false);
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(0f));
            Assert.That(state.ShouldWriteHorizontalVelocity(25f), Is.True);
            Assert.That(state.ShouldWriteHorizontalVelocity(0f), Is.False);
            Assert.That(state.WorkspaceVelocity, Is.EqualTo(new ActorVector3(4f, -2f)));

            // Thawing restores the saved pre-freeze drive cleanly.
            state.HandleTimeScaleChanged(1f, new ActorVector3(4f, -2f), 5f, false, true, out var thawed, out _);
            Assert.That(thawed, Is.EqualTo(new ActorVector3(4f, -2f)));
        }

        [Test]
        public void DrivenX_WritebackToleranceSkipsSubEpsilonRoundingJitter()
        {
            var state = new ActorMotionState { MotorDrivenX = true };
            const float slowScale = 0.3f;
            state.WriteVelocity(new ActorVector3(5f, 0f), slowScale);
            float tinyExcess = state.CurrentVelocity.X + 5e-5f;
            state.ObserveBodyVelocity(new ActorVector3(tinyExcess, 0f), slowScale, syncWorkspace: true);
            Assert.That(state.ShouldWriteHorizontalVelocity(tinyExcess), Is.False);

            float realPush = state.CurrentVelocity.X + 0.05f;
            state.ObserveBodyVelocity(new ActorVector3(realPush, 0f), slowScale, syncWorkspace: true);
            Assert.That(state.ShouldWriteHorizontalVelocity(realPush), Is.True);
        }

        [Test]
        public void ActorMotionState_VelocityAndGravityLeasesEnforceExclusiveOwnership()
        {
            var state = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            var ownerA = new object();
            var ownerB = new object();

            Assert.That(state.TrySetVelocityOverride(ownerA, new ActorVector3(10f, 2f), 1f, out var v), Is.True);
            Assert.That(v.X, Is.EqualTo(10f));
            Assert.That(state.TrySetVelocityOverride(ownerB, new ActorVector3(5f, 0f), 1f, out _), Is.False);
            Assert.That(state.TrySetHorizontalVelocityOverride(ownerB, new ActorVector3(3f, 0f), 1f, out _), Is.False);

            // Writes while overridden are clamped to override value.
            var clamped = state.WriteVelocity(new ActorVector3(-99f, -99f), 1f, respectOverride: true);
            Assert.That(clamped, Is.EqualTo(new ActorVector3(10f, 2f)));

            Assert.That(state.ClearVelocityOverride(ownerB, stop: true, 1f, out _), Is.False);
            Assert.That(state.ClearVelocityOverride(ownerA, stop: true, 1f, out var stopped), Is.True);
            Assert.That(stopped, Is.EqualTo(ActorVector3.Zero));

            // Owned gravity lock and restore
            Assert.That(state.SetOwnedGravityScale(ownerA, 0.5f, false, out float gA, 1f), Is.True);
            Assert.That(gA, Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(state.IsGravityOwnedBy(ownerA), Is.True);
            Assert.That(state.RestoreOwnedGravityScale(ownerB, 5f, false, out _, 1f), Is.False);
            Assert.That(state.RestoreOwnedGravityScale(ownerA, 5f, false, out float gRestored, 1f), Is.True);
            Assert.That(gRestored, Is.EqualTo(5f).Within(0.0001f));
            Assert.That(state.IsGravityOwnedBy(ownerA), Is.False);
        }

        [Test]
        public void ActorMotionState_TimeScaleScalesGravitySquaredAndPreservesFreezeResumeDelta()
        {
            var state = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            state.InitializeGravity(4f);
            state.WriteVelocity(new ActorVector3(10f, 0f), 1f);

            // Half time scale: velocity = 5, gravity = 4 * 0.25 = 1
            bool velChanged = state.HandleTimeScaleChanged(0.5f, new ActorVector3(10f, 0f), 4f, false, true, out var vHalf, out float gHalf);
            Assert.That(velChanged, Is.True);
            Assert.That(vHalf.X, Is.EqualTo(5f).Within(0.001f));
            Assert.That(gHalf, Is.EqualTo(1f).Within(0.001f));

            // Freeze -> external physics impulse of +2 arrives -> unfreeze preserves impulse
            state.HandleTimeScaleChanged(0f, vHalf, 4f, false, true, out _, out float gZero);
            Assert.That(gZero, Is.EqualTo(0f));
            state.HandleTimeScaleChanged(1f, new ActorVector3(7f, 0f), 4f, false, true, out var vResumed, out float gFull);
            Assert.That(vResumed.X, Is.EqualTo(12f).Within(0.001f)); // 10*1 + (7 - 10*0.5)
            Assert.That(gFull, Is.EqualTo(4f).Within(0.001f));
        }

        [Test]
        public void ActorMotionState_ActivitySuspendPreservesVelocityAndRespectsExternalImpulse()
        {
            var state = new ActorMotionState(PhysicsSpaceMode.Spatial3D);
            state.InitializeGravity(2f);
            var token = new object();

            Assert.That(state.TrySuspendActivity(token, new ActorVector3(4f, 0f, 6f), 0f, 1f, false, true), Is.True);
            Assert.That(state.IsActivitySuspended(token, true, ActorVector3.Zero, 0f, 0f), Is.True);
            Assert.That(state.ResumeActivity(token, ActorVector3.Zero, 0f, 1f, out var restoredVel, out float restoredG), Is.True);
            Assert.That(restoredVel, Is.EqualTo(new ActorVector3(4f, 0f, 6f)));
            Assert.That(restoredG, Is.EqualTo(2f).Within(0.001f));

            // External impulse while asleep supersedes saved motion
            Assert.That(state.TrySuspendActivity(token, new ActorVector3(4f, 0f, 6f), 0f, 1f, false, true), Is.True);
            Assert.That(state.ResumeActivity(token, new ActorVector3(0f, 9f, 0f), 3f, 1f, out var impulseVel, out float extG), Is.True);
            Assert.That(impulseVel, Is.EqualTo(new ActorVector3(0f, 9f, 0f)));
            Assert.That(extG, Is.EqualTo(3f).Within(0.001f));
        }

        [Test]
        public void ActorVisualSmoother_AbsorbsSoftCorrectionAndHardSnapsLargeJump()
        {
            var smoother = new ActorVisualSmoother(decayRate: 10f);
            smoother.Reset(new ActorVector3(0f, 0f, 0f));
            smoother.CommitPhysicsStep(new ActorVector3(1f, 0f, 0f));

            // Mid-tick interpolation
            var mid = smoother.SampleVisualPosition(0.5f, 0f);
            Assert.That(mid.X, Is.EqualTo(0.5f).Within(0.001f));

            // Soft correction: physics shifts from 1.0 -> 1.4; visual stays continuous at ~1.0 then decays toward 1.4
            var policy = ActorReconcilePolicy.Default;
            var mode = smoother.ApplyCorrection(new ActorVector3(1f, 0f, 0f), new ActorVector3(1.4f, 0f, 0f), in policy);
            Assert.That(mode, Is.EqualTo(ActorReconcileMode.SoftSmooth));
            var rightAfter = smoother.SampleVisualPosition(1f, 0f);
            Assert.That(rightAfter.X, Is.EqualTo(1.0f).Within(0.001f));
            var afterDecay = smoother.SampleVisualPosition(1f, 0.2f);
            Assert.That(afterDecay.X, Is.GreaterThan(1.3f).And.LessThanOrEqualTo(1.4f));

            // Hard snap above threshold resets error to 0 immediately
            var snapMode = smoother.ApplyCorrection(new ActorVector3(1.4f, 0f, 0f), new ActorVector3(20f, 0f, 0f), in policy);
            Assert.That(snapMode, Is.EqualTo(ActorReconcileMode.HardSnap));
            Assert.That(smoother.VisualErrorOffset, Is.EqualTo(ActorVector3.Zero));
            Assert.That(smoother.SampleVisualPosition(1f, 0f).X, Is.EqualTo(20f).Within(0.001f));
        }

        [Test]
        public void ColliderProfileStack_AndSensingBoundsCache_WorkDeterministically()
        {
            var stack = new ColliderProfileStack();
            var phase1 = ColliderProfile.From2D(1f, 2f, 0f, 1f, 0.8f, 1.8f, 0f, 0.9f);
            var phase2 = ColliderProfile.From2D(2f, 3f, 0f, 1.5f, 1.6f, 2.6f, 0f, 1.3f);
            stack.SetPhaseProfiles(new[] { phase1, phase2 });

            Assert.That(stack.HasPhase(1), Is.True);
            Assert.That(stack.HasPhase(3), Is.False);
            Assert.That(stack.TryGetPhase(2, out var gotPhase2), Is.True);
            Assert.That(gotPhase2, Is.EqualTo(phase2));

            stack.PushOverride(phase1);
            stack.PushOverride(phase2);
            Assert.That(stack.SavedCount, Is.EqualTo(2));
            Assert.That(stack.TryPopOverride(out var pop1), Is.True);
            Assert.That(pop1, Is.EqualTo(phase2));
            Assert.That(stack.TryPopOverride(out var pop2), Is.True);
            Assert.That(pop2, Is.EqualTo(phase1));
            Assert.That(stack.HasSavedOverride, Is.False);

            SensingBoundsCache cache = default;
            var origin = new ActorVector3(1f, 2f, 0f);
            var a = new ActorVector3(0f, 1f, 0f);
            var b = new ActorVector3(2f, 3f, 0f);
            cache.ReadOrCompute(origin, a, b, a, b, reuse: true, out var c1, out var s1, out bool r1);
            cache.ReadOrCompute(origin, a, b, a, b, reuse: true, out var c2, out var s2, out bool r2);
            Assert.That(r1, Is.False);
            Assert.That(r2, Is.True);
            Assert.That(c2, Is.EqualTo(c1));
            Assert.That(s2, Is.EqualTo(s1));
        }

        [Test]
        public void PlatformCarry_DecouplesRelativeVelocityHandlesWallsJumpFreezeAndMotorDrivenX()
        {
            var state = new ActorMotionState(PhysicsSpaceMode.Planar2D);

            // 1. Standing idle on horizontally moving platform (+15)
            state.ObserveBodyVelocity(ActorVector3.Zero, 1f, syncWorkspace: true);
            state.SetPlatformVelocity(new ActorVector3(15f, 0f, 0f), 1f);
            Assert.That(state.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out var target), Is.True);
            Assert.That(target.X, Is.EqualTo(15f).Within(1e-4f));
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(0f).Within(1e-4f));

            // Steady carry skips redundant writes
            state.ObserveBodyVelocity(new ActorVector3(15f, 0f, 0f), 1f, syncWorkspace: true);
            state.SetPlatformVelocity(new ActorVector3(15f, 0f, 0f), 1f);
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(state.ShouldWriteBodyVelocity(new ActorVector3(15f, 0f, 0f), 1f, out _), Is.False);

            // 2. Walking with (+5 -> world +20) and against (-5 -> world +10) platform
            var walkRightWorld = state.WriteHorizontalVelocity(new ActorVector3(5f, 0f, 0f), 1f);
            Assert.That(walkRightWorld.X, Is.EqualTo(20f).Within(1e-4f));
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(5f).Within(1e-4f));
            state.ObserveBodyVelocity(new ActorVector3(20f, 0f, 0f), 1f, syncWorkspace: true);
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(5f).Within(1e-4f));

            var walkLeftWorld = state.WriteHorizontalVelocity(new ActorVector3(-5f, 0f, 0f), 1f);
            Assert.That(walkLeftWorld.X, Is.EqualTo(10f).Within(1e-4f));
            state.ObserveBodyVelocity(new ActorVector3(10f, 0f, 0f), 1f, syncWorkspace: true);
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(-5f).Within(1e-4f));

            // 3. Wall blocks idle carried actor (observed = 0) -> zero phantom recoil
            state.WriteHorizontalVelocity(ActorVector3.Zero, 1f);
            state.ObserveBodyVelocity(ActorVector3.Zero, 1f, syncWorkspace: true);
            Assert.That(state.CurrentVelocity.X, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(state.WorkspaceVelocity.X, Is.EqualTo(0f).Within(1e-4f));

            // 4. Platform stops -> body velocity returns to 0 with no slide
            state.ObserveBodyVelocity(new ActorVector3(15f, 0f, 0f), 1f, syncWorkspace: true);
            state.ClearPlatformVelocity();
            Assert.That(state.ShouldWriteBodyVelocity(new ActorVector3(15f, 0f, 0f), 1f, out var stopTarget), Is.True);
            Assert.That(stopTarget.X, Is.EqualTo(0f).Within(1e-4f));

            // 5. Descending platform (-8) carries downward without bounce; upward jump detaches cleanly
            state.ObserveBodyVelocity(ActorVector3.Zero, 1f, syncWorkspace: true);
            state.SetPlatformVelocity(new ActorVector3(10f, -8f, 0f), 1f);
            Assert.That(state.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out var downTarget), Is.True);
            Assert.That(downTarget.X, Is.EqualTo(10f).Within(1e-4f));
            Assert.That(downTarget.Y, Is.EqualTo(-8f).Within(1e-4f));

            var jumpWorld = state.WriteVerticalVelocity(18f, 1f);
            Assert.That(state.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(jumpWorld.X, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(jumpWorld.Y, Is.EqualTo(18f).Within(1e-4f));

            // 6. Velocity override ignores carry; slow-mo preserves relative speed; freeze clears carry
            state.ObserveBodyVelocity(ActorVector3.Zero, 1f, syncWorkspace: true);
            state.SetPlatformVelocity(new ActorVector3(12f, 0f, 0f), 1f);
            var dashOwner = new object();
            Assert.That(state.TrySetVelocityOverride(dashOwner, new ActorVector3(20f, 0f, 0f), 1f, out var dashWorld), Is.True);
            Assert.That(dashWorld.X, Is.EqualTo(20f).Within(1e-4f));
            state.ClearVelocityOverride(dashOwner, stop: true, 1f, out _);

            state.WriteHorizontalVelocity(new ActorVector3(4f, 0f, 0f), 1f);
            Assert.That(state.HandleTimeScaleChanged(0.5f, new ActorVector3(16f, 0f, 0f), 1f, false, true, out var slowWorld, out _), Is.True);
            Assert.That(state.WorkspaceVelocity.X, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(slowWorld.X, Is.EqualTo(14f).Within(1e-4f), "Slow-mo scales self speed (2) while keeping world platform carry (12).");

            state.HandleTimeScaleChanged(0f, ActorVector3.Zero, 1f, false, true, out _, out _);
            Assert.That(state.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));

            // 7. MotorDrivenX composes with platform carry: extra external push above carry is clamped without breaking carry
            var enemy = new ActorMotionState(PhysicsSpaceMode.Planar2D) { MotorDrivenX = true };
            enemy.SetPlatformVelocity(new ActorVector3(10f, 0f, 0f), 1f);
            Assert.That(enemy.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _), Is.True);
            enemy.ObserveBodyVelocity(new ActorVector3(25f, 0f, 0f), 1f, syncWorkspace: true);
            Assert.That(enemy.CurrentVelocity.X, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(enemy.ShouldWriteBodyVelocity(new ActorVector3(25f, 0f, 0f), 1f, out var clampedEnemyWorld), Is.True);
            Assert.That(clampedEnemyWorld.X, Is.EqualTo(10f).Within(1e-4f));

            // 8. Same-step carry update (0 -> +12 -> 0) and matched-velocity writeback (observed == +3 -> 0)
            var lateSync = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            lateSync.ObserveBodyVelocity(ActorVector3.Zero, 1f, syncWorkspace: true);
            lateSync.SetPlatformVelocity(new ActorVector3(0f, 12f, 0f), 1f);
            Assert.That(lateSync.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out var writtenCarry), Is.True);
            Assert.That(writtenCarry.Y, Is.EqualTo(12f).Within(1e-4f));
            lateSync.SetPlatformVelocity(ActorVector3.Zero, 1f);
            Assert.That(lateSync.ShouldWriteBodyVelocity(writtenCarry, 1f, out var restoredZero), Is.True);
            Assert.That(restoredZero.Y, Is.EqualTo(0f).Within(1e-4f));

            var matchedSync = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            matchedSync.SetPlatformVelocity(new ActorVector3(3f, 0f, 0f), 1f);
            Assert.That(matchedSync.ShouldWriteBodyVelocity(new ActorVector3(3f, 0f, 0f), 1f, out _), Is.False);
            matchedSync.ClearPlatformVelocity();
            Assert.That(matchedSync.ShouldWriteBodyVelocity(new ActorVector3(3f, 0f, 0f), 1f, out var clearedMatched), Is.True);
            Assert.That(clearedMatched.X, Is.EqualTo(0f).Within(1e-4f));

            // 9. Clearing/changing platform before ObserveBodyVelocity or slow-mo or sleep uses applied reference frame (no carry leak)
            var refState = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            refState.SetPlatformVelocity(new ActorVector3(4f, 0f, 0f), 1f);
            Assert.That(refState.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _), Is.True);
            refState.ClearPlatformVelocity();
            refState.ObserveBodyVelocity(new ActorVector3(4f, 0f, 0f), 1f, syncWorkspace: true);
            Assert.That(refState.CurrentVelocity.X, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(refState.ShouldWriteBodyVelocity(new ActorVector3(4f, 0f, 0f), 1f, out var zeroAfterClear), Is.True);
            Assert.That(zeroAfterClear.X, Is.EqualTo(0f).Within(1e-4f));

            refState.SetPlatformVelocity(new ActorVector3(4f, 0f, 0f), 1f);
            refState.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            refState.SetPlatformVelocity(new ActorVector3(1f, 0f, 0f), 1f);
            Assert.That(refState.HandleTimeScaleChanged(0.5f, new ActorVector3(4f, 0f, 0f), 1f, false, true, out var slowChanged, out _), Is.True);
            Assert.That(slowChanged.X, Is.EqualTo(1f).Within(1e-4f));

            // 10. Real collision consuming actor drive (+3 on +4 platform slowed to +4) yields 0 relative velocity (not +3)
            var collideState = new ActorMotionState(PhysicsSpaceMode.Planar2D) { MotorDrivenX = true };
            collideState.SetPlatformVelocity(new ActorVector3(4f, 0f, 0f), 1f);
            collideState.WriteHorizontalVelocity(new ActorVector3(3f, 0f, 0f), 1f);
            collideState.ObserveBodyVelocity(new ActorVector3(4f, 0f, 0f), 1f, syncWorkspace: true);
            Assert.That(collideState.CurrentVelocity.X, Is.EqualTo(0f).Within(1e-4f));

            // 11. Freeze (1 -> 0 -> 1) on descending platform (-3) strips carry on freeze and never doubles on thaw
            var freezeState = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            freezeState.SetPlatformVelocity(new ActorVector3(0f, -3f, 0f), 1f);
            freezeState.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            Assert.That(freezeState.HandleTimeScaleChanged(0f, new ActorVector3(0f, -3f, 0f), 1f, false, true, out var frozenVel, out _), Is.True);
            Assert.That(frozenVel.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(freezeState.HandleTimeScaleChanged(1f, frozenVel, 1f, false, true, out var thawedVel, out _), Is.True);
            Assert.That(thawedVel.Y, Is.EqualTo(0f).Within(1e-4f));
            freezeState.SetPlatformVelocity(new ActorVector3(0f, -3f, 0f), 1f);
            Assert.That(freezeState.ShouldWriteBodyVelocity(thawedVel, 1f, out var postThawCarry), Is.True);
            Assert.That(postThawCarry.Y, Is.EqualTo(-3f).Within(1e-4f));

            // 12. Low-timeScale jump (scale=0.01, vy=4 => scaled 0.04) stays detached from platform on same step
            var slowJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            slowJump.InitializeTimeScale(0.01f);
            slowJump.WriteVerticalVelocity(4f, 0.01f);
            Assert.That(slowJump.IsPlatformCarryDetached, Is.True);
            slowJump.SetPlatformVelocity(new ActorVector3(5f, -3f, 0f), 0.01f);
            Assert.That(slowJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
        }

        [Test]
        public void PlatformCarry_PassiveRisingPushRebaselinesWithoutDeathSpiralOrDoubleAdd_WhileLaunchesDetach()
        {
            // 1. First rising/rotating contact with appliedCarry = 0: passive Box2D push (+2.0) on (+5, +2.04)
            //    re-baselines relative Y to 0 and adopts full carry without doubling upward speed.
            var firstRise = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            firstRise.ObserveBodyVelocity(new ActorVector3(0f, 1.99f, 0f), 1f, syncWorkspace: true);
            Assert.That(firstRise.IsPlatformCarryDetached, Is.False);
            firstRise.SetPlatformVelocity(new ActorVector3(5f, 2.04f, 0f), 1f);
            Assert.That(firstRise.PlatformVelocity.X, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(firstRise.PlatformVelocity.Y, Is.EqualTo(2.04f).Within(1e-4f));
            Assert.That(firstRise.CurrentVelocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(firstRise.WorkspaceVelocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(firstRise.ShouldWriteBodyVelocity(new ActorVector3(0f, 1.99f, 0f), 1f, out var firstTarget), Is.True);
            Assert.That(firstTarget.X, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(firstTarget.Y, Is.EqualTo(2.04f).Within(1e-4f));

            // 2. Decelerating rising platform + small upward bump (+0.15) keeps carry locked (no death spiral)
            //    and stays idempotent across a same-step late-scheduler re-sync.
            var bumpRise = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            bumpRise.SetPlatformVelocity(new ActorVector3(4f, 9.40f, 0f), 1f);
            bumpRise.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            bumpRise.ObserveBodyVelocity(new ActorVector3(4f, 9.55f, 0f), 1f, syncWorkspace: true);
            bumpRise.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(bumpRise.PlatformVelocity.X, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(bumpRise.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));
            Assert.That(bumpRise.ShouldWriteBodyVelocity(new ActorVector3(4f, 9.55f, 0f), 1f, out var bumpTarget), Is.True);
            Assert.That(bumpTarget.X, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(bumpTarget.Y, Is.EqualTo(9.42f).Within(1e-4f));
            // Same-step second sync is idempotent and skips redundant write
            bumpRise.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(bumpRise.ShouldWriteBodyVelocity(bumpTarget, 1f, out _), Is.False);

            // 3. Slow-mo (scale=0.5) passive rising push compares in world space (worldY=6 vs carryY=6),
            //    not inflated workspaceY=12.
            var slowRise = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            slowRise.InitializeTimeScale(0.5f);
            slowRise.ObserveBodyVelocity(new ActorVector3(0f, 6f, 0f), 0.5f, syncWorkspace: true);
            Assert.That(slowRise.WorkspaceVelocity.Y, Is.EqualTo(12f).Within(1e-4f));
            slowRise.SetPlatformVelocity(new ActorVector3(3f, 6f, 0f), 0.5f);
            Assert.That(slowRise.PlatformVelocity, Is.EqualTo(new ActorVector3(3f, 6f, 0f)));
            Assert.That(slowRise.CurrentVelocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(slowRise.WorkspaceVelocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(slowRise.ShouldWriteBodyVelocity(new ActorVector3(0f, 6f, 0f), 0.5f, out var slowTarget), Is.True);
            Assert.That(slowTarget, Is.EqualTo(new ActorVector3(3f, 6f, 0f)));

            // 4. Reversal from descending (-8) to rising (+4): passive push (+4) attaches cleanly,
            //    while an external upward launch (+12) still detaches despite negative prior appliedCarry.
            var revPassive = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            revPassive.SetPlatformVelocity(new ActorVector3(0f, -8f, 0f), 1f);
            revPassive.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            revPassive.ObserveBodyVelocity(new ActorVector3(0f, 4f, 0f), 1f, syncWorkspace: true);
            revPassive.SetPlatformVelocity(new ActorVector3(2f, 4f, 0f), 1f);
            Assert.That(revPassive.PlatformVelocity, Is.EqualTo(new ActorVector3(2f, 4f, 0f)));
            Assert.That(revPassive.CurrentVelocity.Y, Is.EqualTo(0f).Within(1e-4f));

            var revLaunch = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            revLaunch.SetPlatformVelocity(new ActorVector3(0f, -8f, 0f), 1f);
            revLaunch.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            revLaunch.ObserveBodyVelocity(new ActorVector3(0f, 12f, 0f), 1f, syncWorkspace: true);
            revLaunch.SetPlatformVelocity(new ActorVector3(2f, 4f, 0f), 1f);
            Assert.That(revLaunch.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(revLaunch.CurrentVelocity.Y, Is.EqualTo(12f).Within(1e-4f));

            // 5. Explicit upward jump/impulse from rising platform ALWAYS stays detached even if jumpY < carryY.
            var activeJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            activeJump.SetPlatformVelocity(new ActorVector3(5f, 10f, 0f), 1f);
            activeJump.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            activeJump.WriteVerticalVelocity(2f, 1f);
            Assert.That(activeJump.IsPlatformCarryDetached, Is.True);
            activeJump.SetPlatformVelocity(new ActorVector3(5f, 10f, 0f), 1f);
            Assert.That(activeJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));

            // 6. Flat/descending platform (carry.Y <= 0) and micro-jitter carry.Y (1e-4) still reject upward velocity.
            var flatLaunch = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            flatLaunch.ObserveBodyVelocity(new ActorVector3(0f, 0.2f, 0f), 1f, syncWorkspace: true);
            flatLaunch.SetPlatformVelocity(new ActorVector3(5f, 0f, 0f), 1f);
            Assert.That(flatLaunch.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            flatLaunch.SetPlatformVelocity(new ActorVector3(5f, 1e-4f, 0f), 1f);
            Assert.That(flatLaunch.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));

            // 7. Same-step early+late sync with positive appliedCarry (+10) and external launch (worldY=18):
            //    both normal order (early carry=10 -> late carry=10) and reverse order (early carry=0 ->
            //    SetVelocityX + horizontal override + duplicate ObserveBodyVelocity -> late carry=10)
            //    must reject and keep self Y=+8 without late re-adsorption or latching permanent active-jump state.
            var launchNormal = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            launchNormal.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            launchNormal.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            launchNormal.ObserveBodyVelocity(new ActorVector3(0f, 18f, 0f), 1f, syncWorkspace: true);
            launchNormal.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(launchNormal.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(launchNormal.IsPlatformCarryDetached, Is.False);
            Assert.That(launchNormal.ShouldWriteBodyVelocity(new ActorVector3(0f, 18f, 0f), 1f, out var normalStripped), Is.True);
            Assert.That(normalStripped.Y, Is.EqualTo(8f).Within(1e-4f));
            launchNormal.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(launchNormal.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(launchNormal.CurrentVelocity.Y, Is.EqualTo(8f).Within(1e-4f));

            var launchReverse = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            launchReverse.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            launchReverse.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            launchReverse.ObserveBodyVelocity(new ActorVector3(0f, 18f, 0f), 1f, syncWorkspace: true);
            launchReverse.SetPlatformVelocity(ActorVector3.Zero, 1f);
            Assert.That(launchReverse.ShouldWriteBodyVelocity(new ActorVector3(0f, 18f, 0f), 1f, out var revStripped), Is.True);
            Assert.That(revStripped.Y, Is.EqualTo(8f).Within(1e-4f));
            // Mid-step horizontal write, horizontal override, and duplicate early observe must preserve stripped carry evidence
            var revWriteX = launchReverse.WriteHorizontalVelocity(new ActorVector3(5f, 0f, 0f), 1f);
            Assert.That(revWriteX.Y, Is.EqualTo(8f).Within(1e-4f));
            var hOverrideTok = new object();
            Assert.That(launchReverse.TrySetHorizontalVelocityOverride(hOverrideTok, new ActorVector3(3f, 0f, 0f), 1f, out var revOv), Is.True);
            Assert.That(revOv.Y, Is.EqualTo(8f).Within(1e-4f));
            launchReverse.ObserveBodyVelocity(revOv, 1f, syncWorkspace: true);
            launchReverse.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(launchReverse.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(launchReverse.CurrentVelocity.Y, Is.EqualTo(8f).Within(1e-4f));
            launchReverse.ClearHorizontalVelocityOverride(hOverrideTok, stop: false, 1f, out _);

            // Reverse order passive bump (+0.15 on +9.40 -> +9.27 or sharp decel -> +8.0) recovers cleanly at late sync
            foreach (float nextCarryY in new[] { 9.27f, 8.0f })
            {
                var revBump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
                revBump.SetPlatformVelocity(new ActorVector3(4f, 9.40f, 0f), 1f);
                revBump.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
                revBump.ObserveBodyVelocity(new ActorVector3(4f, 9.55f, 0f), 1f, syncWorkspace: true);
                revBump.SetPlatformVelocity(ActorVector3.Zero, 1f);
                revBump.ShouldWriteBodyVelocity(new ActorVector3(4f, 9.55f, 0f), 1f, out var revBumpStripped);
                revBump.SetPlatformVelocity(new ActorVector3(4f, nextCarryY, 0f), 1f);
                Assert.That(revBump.PlatformVelocity, Is.EqualTo(new ActorVector3(4f, nextCarryY, 0f)));
                Assert.That(revBump.IsPlatformCarryDetached, Is.False);
                Assert.That(revBump.ShouldWriteBodyVelocity(revBumpStripped, 1f, out var revBumpTarget), Is.True);
                Assert.That(revBumpTarget.X, Is.EqualTo(4f).Within(1e-4f));
                Assert.That(revBumpTarget.Y, Is.EqualTo(nextCarryY + 0.15f).Within(1e-4f));
            }

            // 8. Explicit jump detach survives snapshot, freeze/thaw, suspend/resume, and strip against Y=+10;
            //    meanwhile passive bump residual (0.15, detached=false) MUST NOT become detached across any of those 4 paths.
            var snapJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            snapJump.WriteVerticalVelocity(2f, 1f);
            var jumpSnap = snapJump.CaptureSnapshot(1u, 1u, ActorVector3.Zero, false, false, 1f, 1f);
            Assert.That(jumpSnap.IsPlatformCarryDetached, Is.True);
            snapJump.ApplySnapshot(in jumpSnap, out _, out _);
            Assert.That(snapJump.IsPlatformCarryDetached, Is.True);
            snapJump.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(snapJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(snapJump.CurrentVelocity.Y, Is.EqualTo(2f).Within(1e-4f));

            var freezeJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            freezeJump.WriteVerticalVelocity(2f, 1f);
            freezeJump.HandleTimeScaleChanged(0f, new ActorVector3(0f, 2f, 0f), 1f, false, true, out _, out _);
            freezeJump.HandleTimeScaleChanged(1f, new ActorVector3(0f, 2f, 0f), 1f, false, true, out _, out _);
            Assert.That(freezeJump.IsPlatformCarryDetached, Is.True);
            freezeJump.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(freezeJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(freezeJump.CurrentVelocity.Y, Is.EqualTo(2f).Within(1e-4f));

            var sleepJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            var sleepToken = new object();
            sleepJump.WriteVerticalVelocity(2f, 1f);
            Assert.That(sleepJump.TrySuspendActivity(sleepToken, new ActorVector3(0f, 2f, 0f), 0f, 1f, false, true), Is.True);
            Assert.That(sleepJump.ResumeActivity(sleepToken, ActorVector3.Zero, 0f, 1f, out _, out _), Is.True);
            Assert.That(sleepJump.IsPlatformCarryDetached, Is.True);
            sleepJump.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(sleepJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(sleepJump.CurrentVelocity.Y, Is.EqualTo(2f).Within(1e-4f));

            var stripJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            stripJump.WriteVerticalVelocity(2f, 1f);
            stripJump.StripPlatformVelocity(new ActorVector3(0f, 2f, 0f), 1f, out _);
            Assert.That(stripJump.IsPlatformCarryDetached, Is.True);
            stripJump.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(stripJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));

            // Passive bump residual (0.15) stays non-detached across snapshot, freeze/thaw, suspend/resume, and strip
            ActorMotionState MakePassiveResidualState()
            {
                var s = new ActorMotionState(PhysicsSpaceMode.Planar2D);
                s.SetPlatformVelocity(new ActorVector3(4f, 9.40f, 0f), 1f);
                s.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
                s.ObserveBodyVelocity(new ActorVector3(4f, 9.55f, 0f), 1f, syncWorkspace: true);
                s.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
                s.ShouldWriteBodyVelocity(new ActorVector3(4f, 9.55f, 0f), 1f, out _);
                return s;
            }

            var pSnap = MakePassiveResidualState();
            var passiveSnapshot = pSnap.CaptureSnapshot(2u, 1u, ActorVector3.Zero, true, false, 1f, 1f);
            Assert.That(passiveSnapshot.IsPlatformCarryDetached, Is.False);
            pSnap.ApplySnapshot(in passiveSnapshot, out _, out _);
            Assert.That(pSnap.IsPlatformCarryDetached, Is.False);
            pSnap.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(pSnap.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));

            var pFreeze = MakePassiveResidualState();
            pFreeze.HandleTimeScaleChanged(0f, new ActorVector3(4f, 9.42f, 0f), 1f, false, true, out var pFrozenVel, out _);
            pFreeze.HandleTimeScaleChanged(1f, pFrozenVel, 1f, false, true, out _, out _);
            Assert.That(pFreeze.IsPlatformCarryDetached, Is.False);
            pFreeze.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(pFreeze.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));

            var pSleep = MakePassiveResidualState();
            var pSleepTok = new object();
            Assert.That(pSleep.TrySuspendActivity(pSleepTok, new ActorVector3(4f, 9.42f, 0f), 0f, 1f, false, true), Is.True);
            Assert.That(pSleep.ResumeActivity(pSleepTok, ActorVector3.Zero, 0f, 1f, out _, out _), Is.True);
            Assert.That(pSleep.IsPlatformCarryDetached, Is.False);
            pSleep.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(pSleep.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));

            var pStrip = MakePassiveResidualState();
            pStrip.StripPlatformVelocity(new ActorVector3(4f, 9.42f, 0f), 1f, out _);
            Assert.That(pStrip.IsPlatformCarryDetached, Is.False);
            pStrip.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(pStrip.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));

            // 9. Sub-tolerance passive rising push (Y=0.04 on carry Y=0.04) re-baselines consistently at scale=1 and scale=0.5
            foreach (float scale in new[] { 1f, 0.5f })
            {
                var microRise = new ActorMotionState(PhysicsSpaceMode.Planar2D);
                microRise.InitializeTimeScale(scale);
                microRise.ObserveBodyVelocity(new ActorVector3(0f, 0.04f, 0f), scale, syncWorkspace: true);
                microRise.SetPlatformVelocity(new ActorVector3(0f, 0.04f, 0f), scale);
                Assert.That(microRise.CurrentVelocity.Y, Is.EqualTo(0f).Within(1e-4f), $"scale={scale} must re-baseline sub-0.05 push");
                Assert.That(microRise.ShouldWriteBodyVelocity(new ActorVector3(0f, 0.04f, 0f), scale, out var microOut), Is.False);
                Assert.That(microOut.Y, Is.EqualTo(0.04f).Within(1e-4f));
            }

            // 10. Standalone setter followed by timeScale increase (0.5 -> 1.0) before carry writeback
            //     must separate passive rising push BEFORE scaling self speed (outputs Y=8, never Y=16).
            var scaleUp = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            scaleUp.InitializeTimeScale(0.5f);
            scaleUp.ObserveBodyVelocity(new ActorVector3(0f, 8f, 0f), 0.5f, syncWorkspace: true);
            scaleUp.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f), 0.5f);
            Assert.That(scaleUp.HandleTimeScaleChanged(1f, new ActorVector3(0f, 8f, 0f), 1f, false, true, out var scaledUpVel, out _), Is.True);
            Assert.That(scaledUpVel.Y, Is.EqualTo(8f).Within(1e-4f), "Scaling 0.5->1.0 after standalone SetPlatformVelocity(8) must not double to 16.");
            Assert.That(scaleUp.PlatformVelocity.Y, Is.EqualTo(8f).Within(1e-4f));
            Assert.That(scaleUp.IsPlatformCarryDetached, Is.False);

            // 11. External launch stripped via CommitScaledVelocity (horizontal write) or HandleTimeScaleChanged
            //     must also preserve stripped carry evidence against a late same-step SetPlatformVelocity(10).
            var launchStripViaHoriz = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            launchStripViaHoriz.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            launchStripViaHoriz.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            launchStripViaHoriz.ObserveBodyVelocity(new ActorVector3(0f, 18f, 0f), 1f, syncWorkspace: true);
            var launchHorizOut = launchStripViaHoriz.WriteHorizontalVelocity(new ActorVector3(3f, 0f, 0f), 1f);
            Assert.That(launchHorizOut.Y, Is.EqualTo(8f).Within(1e-4f));
            Assert.That(launchStripViaHoriz.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            launchStripViaHoriz.ObserveBodyVelocity(launchHorizOut, 1f, syncWorkspace: true);
            launchStripViaHoriz.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(launchStripViaHoriz.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(launchStripViaHoriz.CurrentVelocity.Y, Is.EqualTo(8f).Within(1e-4f));

            var launchStripViaScale = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            launchStripViaScale.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            launchStripViaScale.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            Assert.That(launchStripViaScale.HandleTimeScaleChanged(0.5f, new ActorVector3(0f, 18f, 0f), 1f, false, true, out var launchScaleOut, out _), Is.True);
            Assert.That(launchScaleOut.Y, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(launchStripViaScale.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            launchStripViaScale.ObserveBodyVelocity(launchScaleOut, 0.5f, syncWorkspace: true);
            launchStripViaScale.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 0.5f);
            Assert.That(launchStripViaScale.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(launchStripViaScale.CurrentVelocity.Y, Is.EqualTo(4f).Within(1e-4f));

            // 12. Extreme slow-mo (0.2x on launch 18, and 0.5x on moderate launch 13) after launch strip
            //     must keep rejecting late carry because pre-scale peak world Y is preserved.
            foreach (var (obsY, newScale, expectedY) in new[] { (18f, 0.2f, 1.6f), (13f, 0.5f, 1.5f) })
            {
                var slowLaunch = new ActorMotionState(PhysicsSpaceMode.Planar2D);
                slowLaunch.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
                slowLaunch.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
                Assert.That(slowLaunch.HandleTimeScaleChanged(newScale, new ActorVector3(0f, obsY, 0f), 1f, false, true, out var scaledLaunchOut, out _), Is.True);
                Assert.That(scaledLaunchOut.Y, Is.EqualTo(expectedY).Within(1e-4f));
                slowLaunch.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), newScale);
                Assert.That(slowLaunch.PlatformVelocity, Is.EqualTo(ActorVector3.Zero), $"obsY={obsY}, scale={newScale} must stay detached.");
                Assert.That(slowLaunch.CurrentVelocity.Y, Is.EqualTo(expectedY).Within(1e-4f));
            }

            // 13. Zero-gravity post-launch recovery: after same-step late rejection (or 2 air steps in 0G),
            //     pending stripped carry clears so re-landing on a rising platform never locks out permanently.
            var zeroG = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            zeroG.SetPlatformVelocity(new ActorVector3(4f, 10f, 0f), 1f);
            zeroG.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            zeroG.ObserveBodyVelocity(new ActorVector3(4f, 20f, 0f), 1f, syncWorkspace: true);
            zeroG.SetPlatformVelocity(new ActorVector3(4f, 10f, 0f), 1f);
            Assert.That(zeroG.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            Assert.That(zeroG.ShouldWriteBodyVelocity(new ActorVector3(4f, 20f, 0f), 1f, out var zeroGStripped), Is.True);
            Assert.That(zeroGStripped.Y, Is.EqualTo(10f).Within(1e-4f));
            // Same-step late sync rejects once
            zeroG.SetPlatformVelocity(new ActorVector3(4f, 10f, 0f), 1f);
            Assert.That(zeroG.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));
            // Next step in zero gravity: body still moves at Y=10 -> ObserveBodyVelocity clears pending strip -> re-attaches cleanly
            zeroG.ObserveBodyVelocity(new ActorVector3(0f, 10f, 0f), 1f, syncWorkspace: true);
            zeroG.SetPlatformVelocity(new ActorVector3(4f, 10f, 0f), 1f);
            Assert.That(zeroG.PlatformVelocity.Y, Is.EqualTo(10f).Within(1e-4f), "Next step after late rejection must re-attach cleanly in zero gravity.");
            Assert.That(zeroG.CurrentVelocity.Y, Is.EqualTo(0f).Within(1e-4f));

            // Zero-gravity flight with NO late rejection also expires within 2 physics steps (never permanent lockout)
            var zeroGAir = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            zeroGAir.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            zeroGAir.ShouldWriteBodyVelocity(ActorVector3.Zero, 1f, out _);
            zeroGAir.ObserveBodyVelocity(new ActorVector3(0f, 20f, 0f), 1f, syncWorkspace: true);
            zeroGAir.SetPlatformVelocity(ActorVector3.Zero, 1f);
            zeroGAir.ShouldWriteBodyVelocity(new ActorVector3(0f, 20f, 0f), 1f, out _);
            zeroGAir.ObserveBodyVelocity(new ActorVector3(0f, 10f, 0f), 1f, syncWorkspace: true);
            zeroGAir.ObserveBodyVelocity(new ActorVector3(0f, 10f, 0f), 1f, syncWorkspace: true);
            zeroGAir.SetPlatformVelocity(new ActorVector3(0f, 10f, 0f), 1f);
            Assert.That(zeroGAir.PlatformVelocity.Y, Is.EqualTo(10f).Within(1e-4f), "Pending stripped carry must expire within bounded steps in zero gravity.");

            // 14. Reverse-order first-contact passive push (Y=8 at scale=0.5) scaled up (0.5->1.0) mid-step
            //     before late SetPlatformVelocity(8) separates cleanly (outputs Y=8), while real launch (Y=14) stays detached (Y=28).
            var revScaleUpPassive = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            revScaleUpPassive.InitializeTimeScale(0.5f);
            revScaleUpPassive.ObserveBodyVelocity(new ActorVector3(0f, 8f, 0f), 0.5f, syncWorkspace: true);
            revScaleUpPassive.SetPlatformVelocity(ActorVector3.Zero, 0.5f);
            Assert.That(revScaleUpPassive.HandleTimeScaleChanged(1f, new ActorVector3(0f, 8f, 0f), 1f, false, true, out var midScaleOut, out _), Is.True);
            Assert.That(midScaleOut.Y, Is.EqualTo(16f).Within(1e-4f));
            revScaleUpPassive.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f), 1f);
            Assert.That(revScaleUpPassive.PlatformVelocity.Y, Is.EqualTo(8f).Within(1e-4f), "Reverse-order passive push scaled 0.5->1.0 must re-attach at late sync.");
            Assert.That(revScaleUpPassive.CurrentVelocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(revScaleUpPassive.ShouldWriteBodyVelocity(midScaleOut, 1f, out var revScaleFinal), Is.True);
            Assert.That(revScaleFinal.Y, Is.EqualTo(8f).Within(1e-4f));

            var revScaleUpLaunch = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            revScaleUpLaunch.InitializeTimeScale(0.5f);
            revScaleUpLaunch.ObserveBodyVelocity(new ActorVector3(0f, 14f, 0f), 0.5f, syncWorkspace: true);
            revScaleUpLaunch.SetPlatformVelocity(ActorVector3.Zero, 0.5f);
            revScaleUpLaunch.HandleTimeScaleChanged(1f, new ActorVector3(0f, 14f, 0f), 1f, false, true, out var midLaunchOut, out _);
            revScaleUpLaunch.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f), 1f);
            Assert.That(revScaleUpLaunch.PlatformVelocity, Is.EqualTo(ActorVector3.Zero), "Real upward launch scaled 0.5->1.0 must stay detached.");
            Assert.That(revScaleUpLaunch.CurrentVelocity.Y, Is.EqualTo(28f).Within(1e-4f));

            // 15. Explicit jump survives Suspend -> Snapshot -> Resume AND Freeze -> ZeroObserve -> Snapshot -> Thaw;
            //     passive bump residual (0.15) stays non-detached across both chains.
            var susSnapJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            var susSnapTok = new object();
            susSnapJump.WriteVerticalVelocity(2f, 1f);
            Assert.That(susSnapJump.TrySuspendActivity(susSnapTok, new ActorVector3(0f, 2f, 0f), 0f, 1f, false, true), Is.True);
            var susJumpSnapshot = susSnapJump.CaptureSnapshot(3u, 1u, ActorVector3.Zero, false, false, 1f, 1f);
            Assert.That(susJumpSnapshot.IsPlatformCarryDetached, Is.True);
            susSnapJump.ApplySnapshot(in susJumpSnapshot, out _, out _);
            Assert.That(susSnapJump.ResumeActivity(susSnapTok, ActorVector3.Zero, 0f, 1f, out var susRestored, out _), Is.True);
            Assert.That(susRestored.Y, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(susSnapJump.IsPlatformCarryDetached, Is.True);
            susSnapJump.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f), 1f);
            Assert.That(susSnapJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));

            var freezeZeroSnapJump = new ActorMotionState(PhysicsSpaceMode.Planar2D);
            freezeZeroSnapJump.WriteVerticalVelocity(2f, 1f);
            freezeZeroSnapJump.HandleTimeScaleChanged(0f, new ActorVector3(0f, 2f, 0f), 1f, false, true, out _, out _);
            freezeZeroSnapJump.ObserveBodyVelocity(ActorVector3.Zero, 0f, syncWorkspace: false);
            var fzJumpSnap = freezeZeroSnapJump.CaptureSnapshot(4u, 1u, ActorVector3.Zero, false, false, 1f, 0f);
            Assert.That(fzJumpSnap.IsPlatformCarryDetached, Is.True);
            Assert.That(fzJumpSnap.Velocity.Y, Is.EqualTo(2f).Within(1e-4f));
            freezeZeroSnapJump.ApplySnapshot(in fzJumpSnap, out var fzAppliedVel, out _);
            Assert.That(freezeZeroSnapJump.HandleTimeScaleChanged(1f, fzAppliedVel, 1f, false, true, out var fzThawedVel, out _), Is.True);
            Assert.That(fzThawedVel.Y, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(freezeZeroSnapJump.IsPlatformCarryDetached, Is.True);
            freezeZeroSnapJump.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f), 1f);
            Assert.That(freezeZeroSnapJump.PlatformVelocity, Is.EqualTo(ActorVector3.Zero));

            var susSnapPassive = MakePassiveResidualState();
            var susPassiveTok = new object();
            Assert.That(susSnapPassive.TrySuspendActivity(susPassiveTok, new ActorVector3(4f, 9.42f, 0f), 0f, 1f, false, true), Is.True);
            var susPassiveSnapshot = susSnapPassive.CaptureSnapshot(5u, 1u, ActorVector3.Zero, true, false, 1f, 1f);
            Assert.That(susPassiveSnapshot.IsPlatformCarryDetached, Is.False);
            susSnapPassive.ApplySnapshot(in susPassiveSnapshot, out _, out _);
            Assert.That(susSnapPassive.ResumeActivity(susPassiveTok, ActorVector3.Zero, 0f, 1f, out _, out _), Is.True);
            Assert.That(susSnapPassive.IsPlatformCarryDetached, Is.False);
            susSnapPassive.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(susSnapPassive.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));

            var fzSnapPassive = MakePassiveResidualState();
            fzSnapPassive.HandleTimeScaleChanged(0f, new ActorVector3(4f, 9.42f, 0f), 1f, false, true, out _, out _);
            fzSnapPassive.ObserveBodyVelocity(ActorVector3.Zero, 0f, syncWorkspace: false);
            var fzPassSnap = fzSnapPassive.CaptureSnapshot(6u, 1u, ActorVector3.Zero, true, false, 1f, 0f);
            Assert.That(fzPassSnap.IsPlatformCarryDetached, Is.False);
            fzSnapPassive.ApplySnapshot(in fzPassSnap, out var fzPassApplied, out _);
            fzSnapPassive.HandleTimeScaleChanged(1f, fzPassApplied, 1f, false, true, out _, out _);
            Assert.That(fzSnapPassive.IsPlatformCarryDetached, Is.False);
            fzSnapPassive.SetPlatformVelocity(new ActorVector3(4f, 9.27f, 0f), 1f);
            Assert.That(fzSnapPassive.PlatformVelocity.Y, Is.EqualTo(9.27f).Within(1e-4f));
        }

#if ZEROENGINE_PHYSICS2D
        [Test]
        public void Physics2D_MotorSensorAndColliderDriver_IntegrateEndToEnd()
        {
            var go = Track(new GameObject("Motor2DTest"));
            var rb = go.AddComponent<Rigidbody2D>();
            var body = go.AddComponent<BoxCollider2D>();
            var hurt = new GameObject("Hurt").AddComponent<BoxCollider2D>();
            hurt.transform.SetParent(go.transform, false);
            var motor = go.AddComponent<ActorMotor2D>();
            motor.BindComponents();
            var sensor = go.AddComponent<SpatialSensor2D>();
            var driver = go.AddComponent<ColliderProfileDriver2D>();

            motor.SetVelocity(new ActorVector3(6f, 2f));
            Assert.That(rb.linearVelocity.x, Is.EqualTo(6f).Within(0.01f));
            motor.SetLocalTimeScale(0.5f);
            Assert.That(rb.linearVelocity.x, Is.EqualTo(3f).Within(0.01f));

            var snap = motor.CaptureMotionSnapshot(10u, 1u);
            Assert.That(snap.IsValid, Is.True);
            Assert.That(snap.SpaceMode, Is.EqualTo(PhysicsSpaceMode.Planar2D));

            var sense = sensor.Sample(1);
            Assert.That(sense.SpaceMode, Is.EqualTo(PhysicsSpaceMode.Planar2D));

            var p1 = ColliderProfile.From2D(1f, 2f, 0f, 1f, 0.8f, 1.6f, 0f, 0.8f);
            var pOverride = ColliderProfile.From2D(1f, 1f, 0f, 0.5f, 0.8f, 0.8f, 0f, 0.4f);
            driver.ConfigureTargets(body, hurt, new[] { p1 });
            Assert.That(driver.ApplyPhase(1), Is.True);
            Assert.That(body.size, Is.EqualTo(new Vector2(1f, 2f)));
            driver.PushStateOverride(in pOverride);
            Assert.That(body.size, Is.EqualTo(new Vector2(1f, 1f)));
            Assert.That(driver.PopStateOverride(), Is.True);
            Assert.That(body.size, Is.EqualTo(new Vector2(1f, 2f)));
        }

        [Test]
        public void Physics2D_ActorMotor2D_SyncPlatformCarry_RebaselinesPassiveRisingPush()
        {
            var platGo = Track(new GameObject("RisingPlatMotor2D"));
            var platRb = platGo.AddComponent<Rigidbody2D>();
            platRb.bodyType = RigidbodyType2D.Kinematic;
            var platCol = platGo.AddComponent<BoxCollider2D>();
            var provider = platGo.AddComponent<KinematicPlatformVelocity2D>();
            provider.SetDrivenVelocity(new Vector2(6f, 8f));

            var actorGo = Track(new GameObject("RisingRiderMotor2D"));
            var actorRb = actorGo.AddComponent<Rigidbody2D>();
            actorRb.bodyType = RigidbodyType2D.Dynamic;
            var motor = actorGo.AddComponent<ActorMotor2D>();
            motor.BindComponents();

            // Simulate passive rising push observed before carry was active
            actorRb.linearVelocity = new Vector2(0f, 8f);
            motor.SyncFromBody(platCol, Vector2.zero);

            Assert.That(motor.State.PlatformVelocity.X, Is.EqualTo(6f).Within(1e-4f));
            Assert.That(motor.State.PlatformVelocity.Y, Is.EqualTo(8f).Within(1e-4f));
            Assert.That(motor.Velocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(actorRb.linearVelocity.x, Is.EqualTo(6f).Within(1e-4f));
            Assert.That(actorRb.linearVelocity.y, Is.EqualTo(8f).Within(1e-4f));

            // Standalone SetPlatformVelocity -> 0-arg SyncFromBody and SetHorizontalVelocity must never double-add rising Y (8 -> 16)
            var sepGo = Track(new GameObject("RisingRiderMotor2D_SeparateSetter"));
            var sepRb = sepGo.AddComponent<Rigidbody2D>();
            sepRb.bodyType = RigidbodyType2D.Dynamic;
            sepRb.gravityScale = 0f;
            var sepMotor = sepGo.AddComponent<ActorMotor2D>();
            sepMotor.BindComponents();
            sepMotor.TryAcquireGravityLock(this, 0f);
            sepRb.linearVelocity = new Vector2(0f, 8f);
            sepMotor.SyncFromBody();
            sepMotor.SetPlatformVelocity(new ActorVector3(3f, 8f, 0f));
            sepMotor.SetHorizontalVelocity(new ActorVector3(2f, 0f, 0f));
            Assert.That(sepRb.linearVelocity.x, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(sepRb.linearVelocity.y, Is.EqualTo(8f).Within(1e-4f), "SetHorizontalVelocity after standalone SetPlatformVelocity must not double-add Y.");
            sepMotor.SyncFromBody();
            Assert.That(sepMotor.Velocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(sepRb.linearVelocity.y, Is.EqualTo(8f).Within(1e-4f), "Subsequent SyncFromBody must keep Y=8.");

            // Standalone SetPlatformVelocity(Y=8) followed immediately by ApplyImpulse(+2) / ApplyImpulse(-2)
            // must reconcile passive rise BEFORE applying impulse (outputs Y=2 and Y=6, never 10 or 14).
            var impUpGo = Track(new GameObject("RisingRiderMotor2D_ImpulseUp"));
            var impUpRb = impUpGo.AddComponent<Rigidbody2D>();
            impUpRb.bodyType = RigidbodyType2D.Dynamic;
            impUpRb.gravityScale = 0f;
            var impUpMotor = impUpGo.AddComponent<ActorMotor2D>();
            impUpMotor.BindComponents();
            impUpMotor.TryAcquireGravityLock(this, 0f);
            impUpRb.linearVelocity = new Vector2(0f, 8f);
            impUpMotor.SyncFromBody();
            impUpMotor.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f));
            impUpMotor.ApplyImpulse(new ActorVector3(0f, 2f, 0f));
            Assert.That(impUpRb.linearVelocity.y, Is.EqualTo(2f).Within(1e-4f), "ApplyImpulse(+2) after standalone rising carry must detach cleanly to Y=2.");
            Assert.That(impUpMotor.State.IsPlatformCarryDetached, Is.True);

            var impDownGo = Track(new GameObject("RisingRiderMotor2D_ImpulseDown"));
            var impDownRb = impDownGo.AddComponent<Rigidbody2D>();
            impDownRb.bodyType = RigidbodyType2D.Dynamic;
            impDownRb.gravityScale = 0f;
            var impDownMotor = impDownGo.AddComponent<ActorMotor2D>();
            impDownMotor.BindComponents();
            impDownMotor.TryAcquireGravityLock(this, 0f);
            impDownRb.linearVelocity = new Vector2(0f, 8f);
            impDownMotor.SyncFromBody();
            impDownMotor.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f));
            impDownMotor.ApplyImpulse(new ActorVector3(0f, -2f, 0f));
            Assert.That(impDownRb.linearVelocity.y, Is.EqualTo(6f).Within(1e-4f), "ApplyImpulse(-2) after standalone rising carry must yield self -2 + carry 8 = 6.");
        }

        private sealed class FakeCarryRider : IActorPlatformCarryRider2D
        {
            public int Calls;
            public bool UnregisterSelf;
            public IActorPlatformCarryRider2D UnregisterOther;
            public bool TriggerReentrantStep;
            public void SyncPlatformCarryBeforePhysics()
            {
                Calls++;
                if (TriggerReentrantStep) ActorPlatformCarryScheduler2D.StepAll();
                if (UnregisterOther != null) ActorPlatformCarryScheduler2D.Unregister(UnregisterOther);
                if (UnregisterSelf) ActorPlatformCarryScheduler2D.Unregister(this);
            }
        }

        [Test]
        public void Physics2D_KinematicPlatformVelocityAndSampler_ReportDrivenAndBodyVelocity()
        {
            var platGo = Track(new GameObject("MovingPlatform2D"));
            var platRb = platGo.AddComponent<Rigidbody2D>();
            platRb.bodyType = RigidbodyType2D.Kinematic;
            platRb.interpolation = RigidbodyInterpolation2D.None;
            var platCol = platGo.AddComponent<BoxCollider2D>();
            var provider = platGo.AddComponent<KinematicPlatformVelocity2D>();

            provider.SetDrivenVelocity(new Vector2(12f, -3f));
            Assert.That(platRb.interpolation, Is.EqualTo(RigidbodyInterpolation2D.Interpolate),
                "KinematicPlatformVelocity2D must align interpolation by default to match dynamic riders.");
            var sampledDriven = ActorPlatformUtility2D.SamplePointVelocity(platCol, Vector2.zero);
            Assert.That(sampledDriven.X, Is.EqualTo(12f).Within(1e-4f));
            Assert.That(sampledDriven.Y, Is.EqualTo(-3f).Within(1e-4f));

            // Driven angular velocity contributes tangent speed at offset point
            provider.SetDrivenAngularVelocity(90f);
            var tangent = ActorPlatformUtility2D.SamplePointVelocity(platCol, platRb.worldCenterOfMass + new Vector2(2f, 0f));
            Assert.That(tangent.Y, Is.EqualTo(-3f + (90f * Mathf.Deg2Rad * 2f)).Within(1e-3f));

            // Completing on the current fixed step preserves velocity for same-step late riders
            provider.ClearDrivenVelocityAfterCurrentStep();
            var sameStepSample = ActorPlatformUtility2D.SamplePointVelocity(platCol, Vector2.zero);
            Assert.That(sameStepSample.X, Is.EqualTo(12f).Within(1e-4f));

            // Child collider provider respects parent simulated/static state and clears on parent TeleportBodyImmediate
            var childGo = new GameObject("ChildPlatformCol");
            childGo.transform.SetParent(platGo.transform, false);
            var childCol = childGo.AddComponent<BoxCollider2D>();
            var childProv = childGo.AddComponent<KinematicPlatformVelocity2D>();
            childProv.SetDrivenVelocity(new Vector2(7f, 0f));
            Assert.That(ActorPlatformUtility2D.SamplePointVelocity(childCol, Vector2.zero).X, Is.EqualTo(7f).Within(1e-4f));
            platRb.simulated = false;
            Assert.That(ActorPlatformUtility2D.SamplePointVelocity(childCol, Vector2.zero), Is.EqualTo(ActorVector3.Zero));
            platRb.simulated = true;
            ActorPlatformUtility2D.TeleportBodyImmediate(platRb, new Vector2(5f, 7f), 0f);
            Assert.That(provider.HasDrivenVelocity, Is.False);
            Assert.That(childProv.HasDrivenVelocity, Is.False);
            Assert.That(platRb.interpolation, Is.EqualTo(RigidbodyInterpolation2D.Interpolate));
            Assert.That(platRb.position, Is.EqualTo(new Vector2(5f, 7f)));

            provider.ClearDrivenVelocity();
            platRb.linearVelocity = new Vector2(-6f, 2f);
            var sampledBody = ActorPlatformUtility2D.SamplePointVelocity(platCol, Vector2.zero);
            Assert.That(sampledBody.X, Is.EqualTo(-6f).Within(1e-4f));
            Assert.That(sampledBody.Y, Is.EqualTo(2f).Within(1e-4f));

            // Ignoring self body returns zero
            Assert.That(ActorPlatformUtility2D.SamplePointVelocity(platCol, Vector2.zero, ignoreBody: platRb), Is.EqualTo(ActorVector3.Zero));

            // Static platforms return zero
            platRb.bodyType = RigidbodyType2D.Static;
            Assert.That(ActorPlatformUtility2D.SamplePointVelocity(platCol, Vector2.zero), Is.EqualTo(ActorVector3.Zero));

            // Scheduler prevents reentrant StepAll recursion and skips riders unregistered mid-pass
            var riderB = new FakeCarryRider();
            var riderA = new FakeCarryRider { UnregisterSelf = true, UnregisterOther = riderB, TriggerReentrantStep = true };
            ActorPlatformCarryScheduler2D.Register(riderA);
            ActorPlatformCarryScheduler2D.Register(riderB);
            try
            {
                ActorPlatformCarryScheduler2D.StepAll();
                ActorPlatformCarryScheduler2D.StepAll();
                Assert.That(riderA.Calls, Is.EqualTo(1), "Reentrant StepAll must not recurse and self-unregister must take effect.");
                Assert.That(riderB.Calls, Is.EqualTo(0), "Rider unregistered by earlier rider in same pass must not be invoked.");
            }
            finally
            {
                ActorPlatformCarryScheduler2D.Unregister(riderA);
                ActorPlatformCarryScheduler2D.Unregister(riderB);
            }
        }

        [Test]
        public void Physics2D_ChildProviderReparentedToNewBody_RefreshesCachedRigidbody()
        {
            var bodyAGo = Track(new GameObject("PlatBodyA"));
            var bodyA = bodyAGo.AddComponent<Rigidbody2D>();
            bodyA.bodyType = RigidbodyType2D.Kinematic;

            var bodyBGo = Track(new GameObject("PlatBodyB"));
            var bodyB = bodyBGo.AddComponent<Rigidbody2D>();
            bodyB.bodyType = RigidbodyType2D.Kinematic;
            bodyB.simulated = true;

            var childGo = Track(new GameObject("ChildCollider"));
            childGo.transform.SetParent(bodyAGo.transform, false);
            var childCol = childGo.AddComponent<BoxCollider2D>();
            var provider = childGo.AddComponent<KinematicPlatformVelocity2D>();
            provider.SetDrivenVelocity(new Vector2(2f, 0f));
            Assert.That(ActorPlatformUtility2D.SamplePointVelocity(childCol, Vector2.zero).X, Is.EqualTo(2f).Within(1e-4f));

            // Disable child, disable simulation on old body A, reparent child to body B, re-enable and drive B.
            childGo.SetActive(false);
            bodyA.simulated = false;
            childGo.transform.SetParent(bodyBGo.transform, false);
            childGo.SetActive(true);
            provider.SetDrivenVelocity(new Vector2(3f, 0f));

            var sampled = ActorPlatformUtility2D.SamplePointVelocity(childCol, Vector2.zero);
            Assert.That(sampled.X, Is.EqualTo(3f).Within(1e-4f), "Reparented child provider must resolve new parent Rigidbody2D B.");
        }

        [Test]
        public void Physics2D_ActorPlatformSupport2D_SelectionAndKinematicDriversWorkEndToEnd()
        {
            // 1. TrySelectSupportingContact: asymmetric rotating impulse, equal flat midpoint, seam total sum, zero-impulse fallback
            var root = Track(new GameObject("SupportSelectRoot"));
            var colA = root.AddComponent<BoxCollider2D>();
            var childB = new GameObject("PlatB");
            childB.transform.SetParent(root.transform, false);
            var colB = childB.AddComponent<BoxCollider2D>();

            var asymmetric = new[]
            {
                new ActorSupportContactSample2D(colA, new Vector2(-0.5f, 0f), 0f),
                new ActorSupportContactSample2D(colA, new Vector2(0.5f, 0f), 5f)
            };
            Assert.That(ActorPlatformSupport2D.TrySelectSupportingContact(asymmetric, null, out var winner, out var point), Is.True);
            Assert.That(winner, Is.SameAs(colA));
            Assert.That(point.x, Is.EqualTo(0.5f).Within(1e-4f));

            var seam = new[]
            {
                new ActorSupportContactSample2D(colA, new Vector2(-0.4f, 0f), 1.0f),
                new ActorSupportContactSample2D(colB, new Vector2(0.2f, 0f), 0.6f),
                new ActorSupportContactSample2D(colB, new Vector2(0.6f, 0f), 0.6f)
            };
            Assert.That(ActorPlatformSupport2D.TrySelectSupportingContact(seam, null, out winner, out point), Is.True);
            Assert.That(winner, Is.SameAs(colB));
            Assert.That(point.x, Is.EqualTo(0.4f).Within(1e-4f));

            var tiltedZero = new[]
            {
                new ActorSupportContactSample2D(colA, new Vector2(-0.5f, 1.0f), 0f),
                new ActorSupportContactSample2D(colA, new Vector2(0.5f, 1.1f), 0f)
            };
            Assert.That(ActorPlatformSupport2D.TrySelectSupportingContact(tiltedZero, null, out winner, out point), Is.True);
            Assert.That(point.x, Is.EqualTo(0.5f).Within(1e-4f));

            var zeroTie = new[]
            {
                new ActorSupportContactSample2D(colA, new Vector2(-0.2f, 1.0f), 0f),
                new ActorSupportContactSample2D(colB, new Vector2(0.2f, 1.0f), 0f)
            };
            Assert.That(ActorPlatformSupport2D.TrySelectSupportingContact(zeroTie, colB, out winner, out _), Is.True);
            Assert.That(winner, Is.SameAs(colB));

            // 2. KinematicPlatformVelocity2D high-level Ensure / MovePosition / MoveRotation / Stop* + ActorPlatformUtility2D.StopKinematic*
            var kinGo = Track(new GameObject("KinematicDriver2D"));
            var kinRb = kinGo.AddComponent<Rigidbody2D>();
            kinRb.bodyType = RigidbodyType2D.Kinematic;
            kinRb.interpolation = RigidbodyInterpolation2D.None;
            kinRb.position = Vector2.zero;
            kinRb.rotation = 0f;
            var kinCol = kinGo.AddComponent<BoxCollider2D>();

            var driver = KinematicPlatformVelocity2D.Ensure(kinRb);
            Assert.That(driver, Is.Not.Null);
            Assert.That(kinRb.interpolation, Is.EqualTo(RigidbodyInterpolation2D.Interpolate));
            driver.MovePosition(new Vector2(2f, -1f), deltaTime: 0.2f);
            Assert.That(driver.DrivenLinearVelocity.x, Is.EqualTo(10f).Within(1e-3f));
            Assert.That(driver.DrivenLinearVelocity.y, Is.EqualTo(-5f).Within(1e-3f));
            driver.MoveRotation(18f, deltaTime: 0.2f);
            Assert.That(driver.DrivenAngularVelocityDegrees, Is.EqualTo(90f).Within(1e-2f));
            var sampledDrive = ActorPlatformUtility2D.SamplePointVelocity(kinCol, Vector2.zero);
            Assert.That(sampledDrive.X, Is.EqualTo(10f).Within(1e-3f));
            Assert.That(sampledDrive.Y, Is.EqualTo(-5f).Within(1e-3f));

            driver.StopLinear(preserveCurrentStepCarry: true);
            Assert.That(driver.DrivenLinearVelocity.x, Is.EqualTo(10f).Within(1e-3f), "preserveCurrentStepCarry keeps same-step velocity alive.");
            ActorPlatformUtility2D.StopKinematicBody(kinRb, preserveCurrentStepCarry: false);
            Assert.That(driver.HasDrivenVelocity, Is.False);
            Assert.That(kinRb.linearVelocity, Is.EqualTo(Vector2.zero));
            Assert.That(kinRb.angularVelocity, Is.EqualTo(0f));

            // 3. Real Box2D nearest-hit raycast on tilted platform, trigger exclusion, and ActorMotor2D zero-glue carry tracker
            var prevSimMode = UnityEngine.Physics2D.simulationMode;
            UnityEngine.Physics2D.simulationMode = SimulationMode2D.Script;
            try
            {
                const int platLayer = 8;
                LayerMask platMask = 1 << platLayer;

                var tiltGo = Track(new GameObject("TiltedSupportPlat") { layer = platLayer });
                tiltGo.transform.position = new Vector3(120f, 10f, 0f);
                tiltGo.transform.rotation = Quaternion.Euler(0f, 0f, 25f);
                var tiltRb = tiltGo.AddComponent<Rigidbody2D>();
                tiltRb.bodyType = RigidbodyType2D.Kinematic;
                var tiltCol = tiltGo.AddComponent<BoxCollider2D>();
                tiltCol.size = new Vector2(4f, 1f);

                var triggerGo = Track(new GameObject("TriggerOverlay") { layer = platLayer });
                triggerGo.transform.position = new Vector3(120f, 10.7f, 0f);
                var triggerCol = triggerGo.AddComponent<BoxCollider2D>();
                triggerCol.size = new Vector2(5f, 0.2f);
                triggerCol.isTrigger = true;

                var riderGo = Track(new GameObject("TrackerRider"));
                var riderRb = riderGo.AddComponent<Rigidbody2D>();
                riderRb.bodyType = RigidbodyType2D.Dynamic;
                riderRb.gravityScale = 1f;
                var riderCol = riderGo.AddComponent<BoxCollider2D>();
                riderCol.size = new Vector2(0.8f, 1.4f);
                var riderMotor = riderGo.AddComponent<ActorMotor2D>();
                riderMotor.BindComponents();
                var riderSensor = riderGo.AddComponent<SpatialSensor2D>();

                float rad = 25f * Mathf.Deg2Rad;
                float rightSurfaceY = 10f + 0.5f / Mathf.Cos(rad) + 0.4f * Mathf.Tan(rad);
                Vector2 tiltRiderPos = new(120f, rightSurfaceY + 0.05f + 0.7f);
                riderGo.transform.position = tiltRiderPos;
                riderRb.position = tiltRiderPos;
                UnityEngine.Physics2D.SyncTransforms();
                // Simulate RigidbodyInterpolation2D lag (+0.6m) without syncing Transform back into Box2D
                riderGo.transform.position = new Vector3(tiltRiderPos.x, tiltRiderPos.y + 0.6f, 0f);

                Assert.That(ActorPlatformSupport2D.TryRaycastSupportingCollider(
                    riderCol, tiltCol, 0.4f, platMask, out var tiltHit), Is.True,
                    "Physics-body-aligned raycast must hit tilted platform despite interpolated Transform lag and overlay trigger.");
                Assert.That(tiltHit.point.x, Is.GreaterThan(120f), "Nearest-hit must pick the closer elevated right corner.");
                Assert.That(tiltHit.distance, Is.LessThan(0.15f));

                // SpatialSensor2D skips self collider and overlay trigger to hit tilted solid surface
                riderGo.transform.position = tiltRiderPos;
                UnityEngine.Physics2D.SyncTransforms();
                var sense = riderSensor.Sample(1);
                Assert.That(sense.IsGrounded, Is.True);

                // Real Box2D contact seeding + reverse-order intra-step carry grace on ActorMotor2D
                var flatGo = Track(new GameObject("FlatMovingPlat") { layer = platLayer });
                flatGo.transform.position = new Vector3(160f, 10f, 0f);
                var flatRb = flatGo.AddComponent<Rigidbody2D>();
                flatRb.bodyType = RigidbodyType2D.Kinematic;
                var flatCol = flatGo.AddComponent<BoxCollider2D>();
                flatCol.size = new Vector2(6f, 1f);
                var flatDriver = KinematicPlatformVelocity2D.Ensure(flatRb);

                Vector2 onFlatPos = new(160f, 10.5f + 0.7f);
                riderGo.transform.position = onFlatPos;
                riderRb.position = onFlatPos;
                riderRb.linearVelocity = Vector2.zero;
                UnityEngine.Physics2D.SyncTransforms();
                for (int i = 0; i < 4; i++) UnityEngine.Physics2D.Simulate(0.02f);

                Assert.That(ActorPlatformSupport2D.HasSupportingGroundContact(riderCol, platMask, flatCol), Is.True,
                    "Resting dynamic rider must have an enabled Box2D supporting ground contact.");
                flatDriver.SetDrivenVelocity(new Vector2(6f, -4f));
                riderMotor.SyncFromBody(riderCol, platMask);
                Assert.That(riderMotor.HasPlatformCarry, Is.True);
                Assert.That(riderMotor.PlatformCarryTracker.CarriedCollider, Is.SameAs(flatCol));
                Assert.That(riderRb.linearVelocity.x, Is.EqualTo(6f).Within(1e-3f));

                // Clear driven velocity to mimic reverse-order early FixedUpdate before platform driver runs
                flatDriver.ClearDrivenVelocity();
                riderMotor.SyncFromBody(riderCol, platMask);
                Assert.That(riderMotor.HasPlatformCarry, Is.False);
                Assert.That(riderMotor.HasPlatformCarryForCurrentStep, Is.True, "Reverse-order intra-step grace must remain active.");
                riderMotor.SyncFromBody(riderCol, platMask);
                Assert.That(riderMotor.HasPlatformCarryForCurrentStep, Is.True, "Repeated early sync in same fixed step must preserve grace.");

                // Late scheduler sync restores live carry and writes velocity
                flatDriver.SetDrivenVelocity(new Vector2(6f, -4f));
                riderMotor.SyncPlatformCarry(riderCol, platMask);
                Assert.That(riderMotor.HasPlatformCarry, Is.True);
                Assert.That(riderRb.linearVelocity.x, Is.EqualTo(6f).Within(1e-3f));
                Assert.That(riderRb.linearVelocity.y, Is.EqualTo(-4f).Within(1e-3f));

                // Upward pass-through on PlatformEffector2D: disabled contact must block both contact & raycast fallback
                var oneWayGo = Track(new GameObject("OneWayEffectorPlat") { layer = platLayer });
                oneWayGo.transform.position = new Vector3(200f, 10f, 0f);
                var oneWayRb = oneWayGo.AddComponent<Rigidbody2D>();
                oneWayRb.bodyType = RigidbodyType2D.Kinematic;
                var oneWayCol = oneWayGo.AddComponent<BoxCollider2D>();
                oneWayCol.size = new Vector2(6f, 0.8f);
                oneWayCol.usedByEffector = true;
                var effector = oneWayGo.AddComponent<PlatformEffector2D>();
                effector.useOneWay = true;
                effector.surfaceArc = 160f;

                riderRb.gravityScale = 0f;
                Vector2 belowPos = new(200f, 10f - 0.4f - 0.7f - 0.25f);
                riderGo.transform.position = belowPos;
                riderRb.position = belowPos;
                riderRb.linearVelocity = Vector2.zero;
                UnityEngine.Physics2D.SyncTransforms();
                UnityEngine.Physics2D.Simulate(0.02f);

                bool blockedByDisabledContact = false;
                for (int step = 0; step < 20; step++)
                {
                    riderRb.linearVelocity = new Vector2(0f, 12f);
                    UnityEngine.Physics2D.Simulate(0.02f);
                    float feetY = riderCol.bounds.min.y;
                    if (feetY >= oneWayCol.bounds.min.y && feetY <= oneWayCol.bounds.max.y)
                    {
                        Assert.That(ActorPlatformSupport2D.HasDisabledContact(riderCol, oneWayCol, platMask), Is.True,
                            "Rising from below through PlatformEffector2D must report a disabled Box2D contact.");
                        Assert.That(ActorPlatformSupport2D.TryGetSupportingGroundContact(riderCol, platMask, out _, out _), Is.False);
                        Assert.That(ActorPlatformSupport2D.TryRaycastSupportingCollider(riderCol, oneWayCol, 0.5f, platMask, out _), Is.False);
                        blockedByDisabledContact = true;
                        break;
                    }
                }
                Assert.That(blockedByDisabledContact, Is.True, "Rider must pass through one-way band and verify disabled-contact guard.");
            }
            finally
            {
                UnityEngine.Physics2D.simulationMode = prevSimMode;
            }
        }

        [Test]
        public void ActorPlatformCarryScheduler2D_DuplicateOrReset_PreservesSharedSceneGameObject()
        {
            var reset = typeof(ActorPlatformCarryScheduler2D).GetMethod("ResetStatics", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var awake = typeof(ActorPlatformCarryScheduler2D).GetMethod("Awake", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var fixedUpdate = typeof(ActorPlatformCarryScheduler2D).GetMethod("FixedUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(reset, Is.Not.Null);
            Assert.That(awake, Is.Not.Null);
            Assert.That(fixedUpdate, Is.Not.Null);

            reset.Invoke(null, null);
            var sharedHostGo = Track(new GameObject("SharedSceneHost"));
            var siblingMarker = sharedHostGo.AddComponent<BoxCollider2D>();
            var first = sharedHostGo.AddComponent<ActorPlatformCarryScheduler2D>();
            awake.Invoke(first, null);

            var dupHostGo = Track(new GameObject("SharedSceneDuplicateHost"));
            var dupSibling = dupHostGo.AddComponent<BoxCollider2D>();
            var duplicate = dupHostGo.AddComponent<ActorPlatformCarryScheduler2D>();
            awake.Invoke(duplicate, null);

            // Duplicate component on a shared GameObject must destroy only the component, leaving the GO and sibling intact.
            Assert.That(duplicate == null, Is.True);
            Assert.That(dupHostGo != null, Is.True);
            Assert.That(dupSibling != null, Is.True);

            // ResetStatics on a non-owned scene scheduler destroys only the component, never sibling components.
            reset.Invoke(null, null);
            Assert.That(first == null, Is.True);
            Assert.That(sharedHostGo != null, Is.True);
            Assert.That(siblingMarker != null, Is.True);

            // Orphan FixedUpdate after reset destroys only an unowned component and preserves the shared GO.
            var orphanGo = Track(new GameObject("SharedSceneOrphanHost"));
            var orphanSibling = orphanGo.AddComponent<BoxCollider2D>();
            var orphan = orphanGo.AddComponent<ActorPlatformCarryScheduler2D>();
            fixedUpdate.Invoke(orphan, null);
            Assert.That(orphan == null, Is.True);
            Assert.That(orphanGo != null, Is.True);
            Assert.That(orphanSibling != null, Is.True);
        }
#endif

#if ZEROENGINE_PHYSICS3D
        [Test]
        public void Physics3D_RigidbodyAndCharacterControllerMotors_ShareSameKernel()
        {
            // 1) Rigidbody3D mode
            var rbGo = Track(new GameObject("Motor3DRB"));
            var rb = rbGo.AddComponent<Rigidbody>();
            rbGo.AddComponent<CapsuleCollider>();
            var rbMotor = rbGo.AddComponent<ActorMotor3D>();
            rbMotor.BindComponents();
            var sensor3D = rbGo.AddComponent<SpatialSensor3D>();
            var driver3D = rbGo.AddComponent<ColliderProfileDriver3D>();

            Assert.That(rbMotor.UsesCharacterController, Is.False);
            rbMotor.SetVelocity(new ActorVector3(3f, 0f, 4f));
            Assert.That(rb.linearVelocity, Is.EqualTo(new Vector3(3f, 0f, 4f)));
            rbMotor.SetHorizontalVelocity(new ActorVector3(1f, 99f, 2f));
            Assert.That(rb.linearVelocity.y, Is.EqualTo(0f).Within(0.001f));
            Assert.That(rb.linearVelocity.z, Is.EqualTo(2f).Within(0.001f));

            var sense3D = sensor3D.Sample(Vector3.forward);
            Assert.That(sense3D.SpaceMode, Is.EqualTo(PhysicsSpaceMode.Spatial3D));

            var cap = rbGo.GetComponent<CapsuleCollider>();
            driver3D.ConfigureTargets(cap, null, new[]
            {
                new ColliderProfile { BodySize = new ActorVector3(1f, 2.2f, 1f), BodyOffset = new ActorVector3(0f, 1.1f, 0f) }
            });
            Assert.That(driver3D.ApplyPhase(1), Is.True);
            Assert.That(cap.height, Is.EqualTo(2.2f).Within(0.001f));

            // 2) CharacterController mode
            var ccGo = Track(new GameObject("Motor3DCC"));
            var cc = ccGo.AddComponent<CharacterController>();
            var ccMotor = ccGo.AddComponent<ActorMotor3D>();
            ccMotor.BindComponents();
            Assert.That(ccMotor.UsesCharacterController, Is.True);

            ccMotor.SetVelocity(new ActorVector3(2f, 0f, 5f));
            var snap = ccMotor.CaptureMotionSnapshot(42u, 2u);
            Assert.That(snap.IsValid, Is.True);
            Assert.That(snap.SpaceMode, Is.EqualTo(PhysicsSpaceMode.Spatial3D));
            Assert.That(snap.Velocity.Z, Is.EqualTo(5f).Within(0.001f));

            var movedSnap = snap;
            movedSnap.Position = new ActorVector3(10f, 1f, 20f);
            ccMotor.ApplyMotionSnapshot(in movedSnap, ActorReconcilePolicy.Default);
            Assert.That(cc.transform.position, Is.EqualTo(new Vector3(10f, 1f, 20f)));

            // CharacterController horizontal velocity override must not accumulate platform velocity across steps
            ccMotor.TryAcquireGravityLock(this, 0f);
            var hOverrideOwner = new object();
            Assert.That(ccMotor.TryAcquireVelocityOverride(hOverrideOwner, ActorVector3.Zero, horizontalOnly: true), Is.True);
            ccMotor.SetPlatformVelocity(new ActorVector3(3f, 0f, 0f));
            ccMotor.StepPhysics(0.02f);
            ccMotor.StepPhysics(0.02f);
            ccMotor.StepPhysics(0.02f);
            Assert.That(ccMotor.Velocity.X, Is.EqualTo(0f).Within(1e-4f), "Horizontal override must suppress platform X without self-velocity runaway.");
        }

        [Test]
        public void Physics3D_CharacterController_TimeScaleFreezeThawAndSuspendPreserveSelfVelocityOnPlatform()
        {
            // I1a: TimeScale change must not double-subtract applied platform velocity on CC
            var ccGo = Track(new GameObject("Motor3DCC_TimeScale"));
            ccGo.AddComponent<CharacterController>();
            var motor = ccGo.AddComponent<ActorMotor3D>();
            motor.BindComponents();
            motor.SetPlatformVelocity(new ActorVector3(2f, 0f, 0f));
            motor.SetVelocity(new ActorVector3(5f, 0f, 0f));
            motor.SetLocalTimeScale(0.5f);
            Assert.That(motor.Velocity.X, Is.EqualTo(2.5f).Within(1e-4f), "CC timeScale 1->0.5 must preserve half of self velocity.");

            // I1b: Suspend + Resume on moving platform must restore exact self velocity
            var ccGo2 = Track(new GameObject("Motor3DCC_Suspend"));
            ccGo2.AddComponent<CharacterController>();
            var motor2 = ccGo2.AddComponent<ActorMotor3D>();
            motor2.BindComponents();
            motor2.SetPlatformVelocity(new ActorVector3(2f, 0f, 0f));
            motor2.SetVelocity(new ActorVector3(5f, 0f, 0f));
            var sleepOwner = new object();
            Assert.That(motor2.TrySuspendActivity(sleepOwner), Is.True);
            motor2.ResumeActivity(sleepOwner);
            Assert.That(motor2.Velocity.X, Is.EqualTo(5f).Within(1e-4f), "CC suspend/resume must restore full self velocity.");

            // I2: Freeze (1->0) then thaw (0->0.5) on moving platform must preserve +2 Z velocity
            var ccGo3 = Track(new GameObject("Motor3DCC_FreezeThaw"));
            ccGo3.AddComponent<CharacterController>();
            var motor3 = ccGo3.AddComponent<ActorMotor3D>();
            motor3.BindComponents();
            motor3.SetPlatformVelocity(new ActorVector3(2f, 0f, 0f));
            motor3.SetVelocity(new ActorVector3(0f, 0f, 4f));
            motor3.SetLocalTimeScale(0f);
            motor3.SetLocalTimeScale(0.5f);
            Assert.That(motor3.Velocity.Z, Is.EqualTo(2f).Within(1e-4f), "CC thaw 1->0->0.5 must preserve positive scaled self Z velocity.");

            // Round-3 I2: Snapshot capture + replay while frozen on moving platform must preserve self velocity on thaw
            var ccGo4 = Track(new GameObject("Motor3DCC_FrozenSnapshot"));
            ccGo4.AddComponent<CharacterController>();
            var motor4 = ccGo4.AddComponent<ActorMotor3D>();
            motor4.BindComponents();
            motor4.SetPlatformVelocity(new ActorVector3(3f, 0f, 0f));
            motor4.SetVelocity(new ActorVector3(4f, 0f, 0f));
            motor4.SetLocalTimeScale(0f);
            var frozenSnap = motor4.CaptureMotionSnapshot(10u, 1u);
            motor4.ApplyMotionSnapshot(in frozenSnap, ActorReconcilePolicy.Default);
            motor4.SetLocalTimeScale(0.5f);
            Assert.That(motor4.Velocity.X, Is.EqualTo(2f).Within(1e-4f), "Frozen snapshot capture/apply must preserve self velocity on thaw.");

            // Standalone SetPlatformVelocity(Y=8) + horizontal override + Rigidbody3D StepPhysics (NO manual rb reset)
            // must never double-add Y (8 -> 16) or falsely detach on the next step.
            var rbGo = Track(new GameObject("Motor3DRB_RisingStandaloneSetter"));
            var rb3 = rbGo.AddComponent<Rigidbody>();
            var rbMotor3 = rbGo.AddComponent<ActorMotor3D>();
            rbMotor3.BindComponents();
            rbMotor3.TryAcquireGravityLock(this, 0f);
            rb3.linearVelocity = new Vector3(0f, 8f, 0f);
            rbMotor3.StepPhysics(0.02f);
            rbMotor3.SetPlatformVelocity(new ActorVector3(4f, 8f, 0f));
            var hOwner = new object();
            Assert.That(rbMotor3.TryAcquireVelocityOverride(hOwner, ActorVector3.Zero, horizontalOnly: true), Is.True);
            Assert.That(rb3.linearVelocity.y, Is.EqualTo(8f).Within(1e-4f), "Horizontal override after standalone SetPlatformVelocity must not double-add Y.");
            rbMotor3.StepPhysics(0.02f);
            Assert.That(rbMotor3.Velocity.Y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(rb3.linearVelocity.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(rb3.linearVelocity.y, Is.EqualTo(8f).Within(1e-4f), "Rigidbody3D StepPhysics after horizontal override must keep Y=8 without detaching.");
            Assert.That(rbMotor3.State.IsPlatformCarryDetached, Is.False);

            // Standalone SetPlatformVelocity(Y=8) followed by ApplyImpulse(+2) / ApplyImpulse(-2) on Rigidbody3D
            var rbImpUpGo = Track(new GameObject("Motor3DRB_ImpulseUp"));
            var rbImpUp = rbImpUpGo.AddComponent<Rigidbody>();
            var motorImpUp = rbImpUpGo.AddComponent<ActorMotor3D>();
            motorImpUp.BindComponents();
            motorImpUp.TryAcquireGravityLock(this, 0f);
            rbImpUp.linearVelocity = new Vector3(0f, 8f, 0f);
            motorImpUp.StepPhysics(0.02f);
            motorImpUp.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f));
            motorImpUp.ApplyImpulse(new ActorVector3(0f, 2f, 0f));
            Assert.That(rbImpUp.linearVelocity.y, Is.EqualTo(2f).Within(1e-4f), "3D ApplyImpulse(+2) after standalone rising carry must detach cleanly to Y=2.");

            var rbImpDownGo = Track(new GameObject("Motor3DRB_ImpulseDown"));
            var rbImpDown = rbImpDownGo.AddComponent<Rigidbody>();
            var motorImpDown = rbImpDownGo.AddComponent<ActorMotor3D>();
            motorImpDown.BindComponents();
            motorImpDown.TryAcquireGravityLock(this, 0f);
            rbImpDown.linearVelocity = new Vector3(0f, 8f, 0f);
            motorImpDown.StepPhysics(0.02f);
            motorImpDown.SetPlatformVelocity(new ActorVector3(0f, 8f, 0f));
            motorImpDown.ApplyImpulse(new ActorVector3(0f, -2f, 0f));
            Assert.That(rbImpDown.linearVelocity.y, Is.EqualTo(6f).Within(1e-4f), "3D ApplyImpulse(-2) after standalone rising carry must yield Y=6.");
        }
#endif

        private T Track<T>(T obj) where T : Object
        {
            owned.Add(obj);
            return obj;
        }
    }
}
