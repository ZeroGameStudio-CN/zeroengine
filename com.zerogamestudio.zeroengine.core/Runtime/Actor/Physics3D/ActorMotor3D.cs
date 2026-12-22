using UnityEngine;

namespace ZeroEngine.Actor.Physics3D
{
    public enum Motor3DBackend : byte
    {
        Auto = 0,
        Rigidbody = 1,
        CharacterController = 2
    }

    /// <summary>
    /// Generic Unity 3D actor motor supporting both <see cref="Rigidbody"/> and <see cref="CharacterController"/>
    /// backends on top of the pure C# <see cref="ActorMotionState"/> and <see cref="ActorVisualSmoother"/>.
    /// </summary>
    public class ActorMotor3D : MonoBehaviour, IActorMotor
    {
        [SerializeField] private Motor3DBackend backend = Motor3DBackend.Auto;
        [SerializeField] private Rigidbody rigidbody3D;
        [SerializeField] private CharacterController characterController;
        [SerializeField] private Transform visualRoot;
        [SerializeField] private float initialGravityScale = 1f;
        [SerializeField] private bool isStatic;
        [SerializeField] private float visualSmoothDecayRate = 18f;

        private readonly ActorMotionState motionState = new(PhysicsSpaceMode.Spatial3D);
        private readonly ActorVisualSmoother visualSmoother = new();
        private ActorVector3 ccBodyVelocity;
        private float localTimeScale = 1f;
        private bool ccGrounded;

        public ActorMotionState State => motionState;
        public ActorVisualSmoother VisualSmoother => visualSmoother;
        public Rigidbody Rigidbody3D => rigidbody3D;
        public CharacterController CharacterController => characterController;
        public PhysicsSpaceMode SpaceMode => PhysicsSpaceMode.Spatial3D;

        public bool UsesCharacterController =>
            backend == Motor3DBackend.CharacterController ||
            (backend == Motor3DBackend.Auto && characterController != null && rigidbody3D == null);

        public ActorVector3 Position
        {
            get
            {
                if (!UsesCharacterController && rigidbody3D)
                    return ToActorVector(rigidbody3D.position);
                return ToActorVector(transform.position);
            }
        }

        public ActorVector3 Velocity => motionState.CurrentVelocity;
        public ActorVector3 FacingForward => motionState.FacingForward;
        public float UnscaledGravityScale => motionState.GetUnscaledGravityScale(initialGravityScale);
        public float LocalTimeScale => localTimeScale;

        protected virtual void Awake() => BindComponents();

        public void BindComponents()
        {
            if (!rigidbody3D) rigidbody3D = GetComponent<Rigidbody>();
            if (!characterController) characterController = GetComponent<CharacterController>();
            motionState.InitializeGravity(initialGravityScale);
            visualSmoother.DecayRate = visualSmoothDecayRate;
            visualSmoother.Reset(Position);
            if (!UsesCharacterController && rigidbody3D)
                rigidbody3D.useGravity = false; // Gravity is scaled deterministically by localTimeScale^2 in StepPhysics.
        }

        public void SetPlatformVelocity(ActorVector3 velocity) =>
            motionState.SetPlatformVelocity(velocity, localTimeScale);

        public void ClearPlatformVelocity()
        {
            if (motionState.StripPlatformVelocity(ReadBodyVelocity(), localTimeScale, out var relative) && !isStatic)
                WriteBodyVelocity(relative);
        }

        /// <summary>
        /// Advances one fixed physics step for CharacterController (gravity + Move) or Rigidbody (scaled gravity).
        /// </summary>
        public void StepPhysics(float fixedDeltaTime)
        {
            if (isStatic || !float.IsFinite(fixedDeltaTime) || fixedDeltaTime <= 0f) return;
            if (motionState.IsActivitySuspendedAny || localTimeScale <= 0f) return;

            float scaledGravity = motionState.ComputeScaledGravity(initialGravityScale, localTimeScale);
            Vector3 gravityAccel = Physics.gravity * scaledGravity;

            if (UsesCharacterController && characterController && characterController.enabled)
            {
                var vel = motionState.CurrentVelocity;
                vel = new ActorVector3(
                    vel.X + gravityAccel.x * fixedDeltaTime,
                    vel.Y + gravityAccel.y * fixedDeltaTime,
                    vel.Z + gravityAccel.z * fixedDeltaTime);
                var appliedCarry = motionState.AppliedPlatformVelocity;
                motionState.ObserveBodyVelocity(vel + appliedCarry, localTimeScale, syncWorkspace: true);
                motionState.ShouldWriteBodyVelocity(vel + appliedCarry, localTimeScale, out var worldMove);
                ccBodyVelocity = worldMove;
                var flags = characterController.Move(new Vector3(worldMove.X, worldMove.Y, worldMove.Z) * fixedDeltaTime);
                ccGrounded = (flags & CollisionFlags.Below) != 0;
                if (ccGrounded && vel.Y < 0f)
                {
                    vel.Y = 0f;
                    var postCarry = motionState.AppliedPlatformVelocity;
                    ccBodyVelocity = vel + postCarry;
                    motionState.ObserveBodyVelocity(ccBodyVelocity, localTimeScale, syncWorkspace: true);
                }
                visualSmoother.CommitPhysicsStep(ToActorVector(transform.position));
            }
            else if (rigidbody3D && !rigidbody3D.isKinematic)
            {
                rigidbody3D.linearVelocity += gravityAccel * fixedDeltaTime;
                var observed = ToActorVector(rigidbody3D.linearVelocity);
                motionState.ObserveBodyVelocity(observed, localTimeScale, syncWorkspace: true);
                if (motionState.ShouldWriteBodyVelocity(observed, localTimeScale, out var corrected))
                    WriteBodyVelocity(corrected);
                visualSmoother.CommitPhysicsStep(ToActorVector(rigidbody3D.position));
            }
        }

        public void SetVelocity(ActorVector3 velocity)
        {
            if (isStatic) return;
            var scaled = motionState.WriteVelocity(velocity, localTimeScale, respectOverride: true);
            WriteBodyVelocity(scaled);
        }

        public void SetHorizontalVelocity(ActorVector3 horizontalVelocity)
        {
            if (isStatic) return;
            SyncObservedVelocityFromBody();
            var scaled = motionState.WriteHorizontalVelocity(horizontalVelocity, localTimeScale, respectOverride: true);
            WriteBodyVelocity(scaled);
        }

        public void ApplyImpulse(ActorVector3 impulse)
        {
            if (isStatic) return;
            SyncObservedVelocityFromBody();
            var scaled = motionState.ApplyImpulse(impulse, localTimeScale);
            WriteBodyVelocity(scaled);
        }

        public void SetFacingForward(ActorVector3 forward) => motionState.SetFacingForward(forward);

        public bool TryAcquireVelocityOverride(object owner, ActorVector3 velocity, bool horizontalOnly)
        {
            if (isStatic) return false;
            SyncObservedVelocityFromBody();
            bool ok = horizontalOnly
                ? motionState.TrySetHorizontalVelocityOverride(owner, velocity, localTimeScale, out var scaled)
                : motionState.TrySetVelocityOverride(owner, velocity, localTimeScale, out scaled);
            if (ok) WriteBodyVelocity(scaled);
            return ok;
        }

        public void ReleaseVelocityOverride(object owner, bool stop = false)
        {
            SyncObservedVelocityFromBody();
            if (motionState.ClearVelocityOverride(owner, stop, localTimeScale, out var scaled) ||
                motionState.ClearHorizontalVelocityOverride(owner, stop, localTimeScale, out scaled))
            {
                if (stop && !isStatic) WriteBodyVelocity(scaled);
            }
        }

        public bool TryAcquireGravityLock(object owner, float gravityScale) =>
            !isStatic && motionState.SetOwnedGravityScale(owner, gravityScale, isStatic, out _, localTimeScale);

        public void ReleaseGravityLock(object owner)
        {
            if (!isStatic)
                motionState.RestoreOwnedGravityScale(owner, initialGravityScale, isStatic, out _, localTimeScale);
        }

        public void SetLocalTimeScale(float scale)
        {
            localTimeScale = float.IsFinite(scale) && scale > 0f ? scale : 0f;
            var bodyVel = ReadBodyVelocity();
            bool hasBody = UsesCharacterController ? characterController != null : rigidbody3D != null;
            if (motionState.HandleTimeScaleChanged(localTimeScale, bodyVel, initialGravityScale, isStatic, hasBody,
                    out var updatedVel, out _))
            {
                WriteBodyVelocity(updatedVel);
            }
        }

        public bool TrySuspendActivity(object owner)
        {
            bool dynamicSim = UsesCharacterController
                ? characterController != null && characterController.enabled
                : rigidbody3D != null && !rigidbody3D.isKinematic;
            float angularSpeed = !UsesCharacterController && rigidbody3D ? rigidbody3D.angularVelocity.magnitude : 0f;
            if (!motionState.TrySuspendActivity(owner, ReadBodyVelocity(), angularSpeed, localTimeScale, isStatic, dynamicSim))
                return false;
            WriteBodyVelocity(ActorVector3.Zero);
            if (!UsesCharacterController && rigidbody3D) rigidbody3D.Sleep();
            return true;
        }

        public void ResumeActivity(object owner)
        {
            if (!motionState.ResumeActivity(owner, ReadBodyVelocity(), 0f, localTimeScale, out var restoredVel, out _))
                return;
            if (!isStatic)
            {
                WriteBodyVelocity(restoredVel);
                if (!UsesCharacterController && rigidbody3D) rigidbody3D.WakeUp();
            }
        }

        public ActorMotionSnapshot CaptureMotionSnapshot(uint tick, uint epoch) =>
            motionState.CaptureSnapshot(tick, epoch, Position, ccGrounded, isStatic, initialGravityScale, localTimeScale);

        public void ApplyMotionSnapshot(in ActorMotionSnapshot snapshot, in ActorReconcilePolicy policy)
        {
            if (!snapshot.IsValid) return;
            var oldPos = Position;
            localTimeScale = snapshot.LocalTimeScale;
            ccGrounded = snapshot.IsGrounded;
            motionState.ApplySnapshot(in snapshot, out var scaledVel, out _);

            Vector3 targetPos = new(snapshot.Position.X, snapshot.Position.Y, snapshot.Position.Z);
            if (UsesCharacterController && characterController)
            {
                bool wasEnabled = characterController.enabled;
                characterController.enabled = false;
                transform.position = targetPos;
                characterController.enabled = wasEnabled;
                if (!isStatic) ccBodyVelocity = scaledVel;
            }
            else if (rigidbody3D)
            {
                rigidbody3D.position = targetPos;
                if (!isStatic && !rigidbody3D.isKinematic)
                    rigidbody3D.linearVelocity = new Vector3(scaledVel.X, scaledVel.Y, scaledVel.Z);
            }
            else
            {
                transform.position = targetPos;
            }

            visualSmoother.ApplyCorrection(oldPos, snapshot.Position, in policy);
        }

        public void ApplyVisualSmoothing(float interpolationAlpha, float renderDeltaTime)
        {
            if (!visualRoot) return;
            var smoothed = visualSmoother.SampleVisualPosition(interpolationAlpha, renderDeltaTime);
            visualRoot.position = new Vector3(smoothed.X, smoothed.Y, smoothed.Z);
        }

        private void SyncObservedVelocityFromBody()
        {
            if (!UsesCharacterController && rigidbody3D && !rigidbody3D.isKinematic)
                motionState.ObserveBodyVelocity(ToActorVector(rigidbody3D.linearVelocity), localTimeScale, syncWorkspace: false);
        }

        private ActorVector3 ReadBodyVelocity() =>
            !UsesCharacterController && rigidbody3D && !rigidbody3D.isKinematic
                ? ToActorVector(rigidbody3D.linearVelocity)
                : ccBodyVelocity;

        private void WriteBodyVelocity(ActorVector3 scaled)
        {
            if (!UsesCharacterController && rigidbody3D && !rigidbody3D.isKinematic)
                rigidbody3D.linearVelocity = new Vector3(scaled.X, scaled.Y, scaled.Z);
            else if (UsesCharacterController)
                ccBodyVelocity = scaled;
        }

        private static ActorVector3 ToActorVector(Vector3 v) => new(v.x, v.y, v.z);
    }
}
