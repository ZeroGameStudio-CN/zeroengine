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
        }
#endif

        private T Track<T>(T obj) where T : Object
        {
            owned.Add(obj);
            return obj;
        }
    }
}
