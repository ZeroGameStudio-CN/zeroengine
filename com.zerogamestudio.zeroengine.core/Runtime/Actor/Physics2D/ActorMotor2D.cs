using UnityEngine;

namespace ZeroEngine.Actor.Physics2D
{
    /// <summary>
    /// Generic Unity 2D actor motor backed by <see cref="ActorMotionState"/> and <see cref="Rigidbody2D"/>,
    /// with optional physics/visual decoupling via <see cref="ActorVisualSmoother"/>.
    /// </summary>
    public class ActorMotor2D : MonoBehaviour, IActorMotor
    {
        [SerializeField] private Rigidbody2D body;
        [SerializeField] private Transform visualRoot;
        [SerializeField] private float initialGravityScale = 1f;
        [SerializeField] private bool isStatic;
        [SerializeField] private float visualSmoothDecayRate = 18f;

        private readonly ActorMotionState motionState = new(PhysicsSpaceMode.Planar2D);
        private readonly ActorVisualSmoother visualSmoother = new();
        private readonly ActorPlatformCarryTracker2D platformCarryTracker = new();
        private float localTimeScale = 1f;

        public ActorMotionState State => motionState;
        public ActorVisualSmoother VisualSmoother => visualSmoother;
        public ActorPlatformCarryTracker2D PlatformCarryTracker => platformCarryTracker;
        public Rigidbody2D Body => body;
        public bool HasPlatformCarry => platformCarryTracker.HasLiveCarry(motionState);
        public bool HasPlatformCarryForCurrentStep =>
            !isStatic && platformCarryTracker.HasCarryForCurrentStep(motionState, body, localTimeScale);
        public PhysicsSpaceMode SpaceMode => PhysicsSpaceMode.Planar2D;
        public ActorVector3 Position => ToActorVector(body ? (Vector3)body.position : transform.position);
        public ActorVector3 Velocity => motionState.CurrentVelocity;
        public ActorVector3 FacingForward => motionState.FacingForward;
        public int FacingDirection => motionState.FacingDirection;
        public float UnscaledGravityScale => motionState.GetUnscaledGravityScale(body ? body.gravityScale : initialGravityScale);
        public float LocalTimeScale => localTimeScale;

        protected virtual void Awake() => BindComponents();

        public void BindComponents()
        {
            if (!body) body = GetComponent<Rigidbody2D>();
            motionState.InitializeGravity(initialGravityScale);
            visualSmoother.DecayRate = visualSmoothDecayRate;
            visualSmoother.Reset(Position);
            if (!isStatic && body)
                body.gravityScale = motionState.ComputeScaledGravity(initialGravityScale, localTimeScale);
        }

        public void SetPlatformVelocity(ActorVector3 velocity) =>
            motionState.SetPlatformVelocity(velocity, localTimeScale);

        public void ClearPlatformVelocity()
        {
            platformCarryTracker.Reset();
            motionState.ClearPlatformVelocity();
        }

        /// <summary>
        /// Clears active carry or current-step carry grace only when owned by <paramref name="platformCollider"/>.
        /// </summary>
        public bool ClearPlatformCarryForCollider(
            Collider2D platformCollider,
            bool enablePlatformCarry = true,
            bool stripBodyVelocity = true)
        {
            if (isStatic) return false;
            return platformCarryTracker.ClearCarryForCollider(
                platformCollider, motionState, body, localTimeScale, enablePlatformCarry, stripBodyVelocity);
        }

        public void SyncFromBody()
        {
            if (isStatic || !body) return;
            Vector2 observed = body.linearVelocity;
            ActorVector3 observedVec = ToActorVector(observed);
            motionState.ObserveBodyVelocity(observedVec, localTimeScale, syncWorkspace: true);
            if (motionState.ShouldWriteBodyVelocity(observedVec, localTimeScale, out var corrected))
                body.linearVelocity = new Vector2(corrected.X, corrected.Y);
            visualSmoother.CommitPhysicsStep(ToActorVector(body.position));
        }

        public void SyncFromBody(Collider2D supportCollider, Vector2 supportWorldPoint)
        {
            if (isStatic || !body) return;
            Vector2 observed = body.linearVelocity;
            ActorVector3 observedVec = ToActorVector(observed);
            motionState.ObserveBodyVelocity(observedVec, localTimeScale, syncWorkspace: true);
            SyncPlatformCarry(supportCollider, supportWorldPoint);
            visualSmoother.CommitPhysicsStep(ToActorVector(body.position));
        }

        /// <summary>
        /// Zero-glue actor physics-step synchronization using <see cref="ActorPlatformCarryTracker2D"/>
        /// for load-bearing Box2D contact selection, fast-descent follow grace, and reverse-order step grace.
        /// </summary>
        public void SyncFromBody(Collider2D bodyCollider, LayerMask supportMask, bool enablePlatformCarry = true)
        {
            if (isStatic || !body) return;
            platformCarryTracker.BeginPhysicsStep(motionState, body, localTimeScale, enablePlatformCarry);
            Vector2 observed = body.linearVelocity;
            ActorVector3 observedVec = ToActorVector(observed);
            motionState.ObserveBodyVelocity(observedVec, localTimeScale, syncWorkspace: true);
            platformCarryTracker.SyncCarry(motionState, body, bodyCollider, supportMask, localTimeScale, enablePlatformCarry);
            if (motionState.ShouldWriteBodyVelocity(observedVec, localTimeScale, out var corrected))
                body.linearVelocity = new Vector2(corrected.X, corrected.Y);
            visualSmoother.CommitPhysicsStep(ToActorVector(body.position));
        }

        /// <summary>
        /// Samples and applies the supporting platform velocity for the upcoming physics step without
        /// re-observing actor-relative velocity. Safe to invoke from <see cref="IActorPlatformCarryRider2D"/>.
        /// </summary>
        public void SyncPlatformCarry(Collider2D supportCollider, Vector2 supportWorldPoint)
        {
            if (isStatic || !body) return;
            Vector2 observed = body.linearVelocity;
            ActorVector3 observedVec = ToActorVector(observed);
            ActorVector3 carry = localTimeScale > 0f && !motionState.IsPlatformCarryDetached
                ? ActorPlatformUtility2D.SamplePointVelocity(supportCollider, supportWorldPoint, ignoreBody: body)
                : ActorVector3.Zero;
            motionState.SetPlatformVelocity(carry, localTimeScale);
            if (motionState.ShouldWriteBodyVelocity(observedVec, localTimeScale, out var corrected))
                body.linearVelocity = new Vector2(corrected.X, corrected.Y);
        }

        /// <summary>
        /// Zero-glue late-FixedUpdate platform carry synchronization for <see cref="IActorPlatformCarryRider2D"/>.
        /// </summary>
        public void SyncPlatformCarry(Collider2D bodyCollider, LayerMask supportMask, bool enablePlatformCarry = true)
        {
            if (isStatic || !body) return;
            platformCarryTracker.SyncAndApplyCarry(motionState, body, bodyCollider, supportMask, localTimeScale,
                enablePlatformCarry, clearStepStartGrace: true);
        }

        public void SetVelocity(ActorVector3 velocity)
        {
            if (isStatic || !body) return;
            var scaled = motionState.WriteVelocity(velocity, localTimeScale, respectOverride: true);
            body.linearVelocity = new Vector2(scaled.X, scaled.Y);
        }

        public void SetHorizontalVelocity(ActorVector3 horizontalVelocity)
        {
            if (isStatic || !body) return;
            motionState.ObserveBodyVelocity(ToActorVector(body.linearVelocity), localTimeScale, syncWorkspace: false);
            var scaled = motionState.WriteHorizontalVelocity(horizontalVelocity, localTimeScale, respectOverride: true);
            body.linearVelocity = new Vector2(scaled.X, scaled.Y);
        }

        public void ApplyImpulse(ActorVector3 impulse)
        {
            if (isStatic || !body) return;
            motionState.ObserveBodyVelocity(ToActorVector(body.linearVelocity), localTimeScale, syncWorkspace: false);
            var scaled = motionState.ApplyImpulse(impulse, localTimeScale);
            body.linearVelocity = new Vector2(scaled.X, scaled.Y);
        }

        public void SetFacingDirection(int direction) => motionState.SetFacingDirection(direction);

        public bool TryAcquireVelocityOverride(object owner, ActorVector3 velocity, bool horizontalOnly)
        {
            if (isStatic || !body) return false;
            motionState.ObserveBodyVelocity(ToActorVector(body.linearVelocity), localTimeScale, syncWorkspace: false);
            bool ok = horizontalOnly
                ? motionState.TrySetHorizontalVelocityOverride(owner, velocity, localTimeScale, out var scaled)
                : motionState.TrySetVelocityOverride(owner, velocity, localTimeScale, out scaled);
            if (ok) body.linearVelocity = new Vector2(scaled.X, scaled.Y);
            return ok;
        }

        public void ReleaseVelocityOverride(object owner, bool stop = false)
        {
            if (!body) return;
            motionState.ObserveBodyVelocity(ToActorVector(body.linearVelocity), localTimeScale, syncWorkspace: false);
            if (motionState.ClearVelocityOverride(owner, stop, localTimeScale, out var scaled) ||
                motionState.ClearHorizontalVelocityOverride(owner, stop, localTimeScale, out scaled))
            {
                if (stop && !isStatic) body.linearVelocity = new Vector2(scaled.X, scaled.Y);
            }
        }

        public bool TryAcquireGravityLock(object owner, float gravityScale)
        {
            if (isStatic || !body) return false;
            if (!motionState.SetOwnedGravityScale(owner, gravityScale, isStatic, out float scaled, localTimeScale))
                return false;
            body.gravityScale = scaled;
            return true;
        }

        public void ReleaseGravityLock(object owner)
        {
            if (isStatic || !body) return;
            if (motionState.RestoreOwnedGravityScale(owner, initialGravityScale, isStatic, out float scaled, localTimeScale))
                body.gravityScale = scaled;
        }

        public void SetLocalTimeScale(float scale)
        {
            localTimeScale = float.IsFinite(scale) && scale > 0f ? scale : 0f;
            if (localTimeScale <= 0f) platformCarryTracker.Reset();
            var bodyVel = body ? ToActorVector(body.linearVelocity) : ActorVector3.Zero;
            float fallbackGravity = body ? body.gravityScale : initialGravityScale;
            if (motionState.HandleTimeScaleChanged(localTimeScale, bodyVel, fallbackGravity, isStatic, body != null,
                    out var updatedVel, out float updatedGravity))
            {
                body.linearVelocity = new Vector2(updatedVel.X, updatedVel.Y);
            }
            if (!isStatic && body) body.gravityScale = updatedGravity;
        }

        public bool TrySuspendActivity(object owner)
        {
            if (!body) return false;
            bool dynamicSim = body.simulated && body.bodyType == RigidbodyType2D.Dynamic;
            if (!motionState.TrySuspendActivity(owner, ToActorVector(body.linearVelocity), body.angularVelocity,
                    localTimeScale, isStatic, dynamicSim))
                return false;
            platformCarryTracker.Reset();
            body.linearVelocity = Vector2.zero;
            body.gravityScale = 0f;
            body.Sleep();
            return true;
        }

        public void ResumeActivity(object owner)
        {
            if (!body) return;
            if (!motionState.ResumeActivity(owner, ToActorVector(body.linearVelocity), body.gravityScale,
                    localTimeScale, out var restoredVel, out float restoredGravity))
                return;
            if (!isStatic)
            {
                body.linearVelocity = new Vector2(restoredVel.X, restoredVel.Y);
                body.gravityScale = restoredGravity;
                body.WakeUp();
            }
        }

        public ActorMotionSnapshot CaptureMotionSnapshot(uint tick, uint epoch) =>
            motionState.CaptureSnapshot(tick, epoch, Position, isGrounded: false, isStatic,
                body ? body.gravityScale : initialGravityScale, localTimeScale);

        public void ApplyMotionSnapshot(in ActorMotionSnapshot snapshot, in ActorReconcilePolicy policy)
        {
            if (!snapshot.IsValid) return;
            var oldPos = Position;
            localTimeScale = snapshot.LocalTimeScale;
            platformCarryTracker.Reset();
            motionState.ApplySnapshot(in snapshot, out var scaledVel, out float scaledGravity);

            if (body)
            {
                body.position = new Vector2(snapshot.Position.X, snapshot.Position.Y);
                if (!isStatic)
                {
                    body.linearVelocity = new Vector2(scaledVel.X, scaledVel.Y);
                    body.gravityScale = scaledGravity;
                }
            }
            else
            {
                transform.position = new Vector3(snapshot.Position.X, snapshot.Position.Y, transform.position.z);
            }

            visualSmoother.ApplyCorrection(oldPos, snapshot.Position, in policy);
        }

        public void ApplyVisualSmoothing(float interpolationAlpha, float renderDeltaTime)
        {
            if (!visualRoot) return;
            var smoothed = visualSmoother.SampleVisualPosition(interpolationAlpha, renderDeltaTime);
            visualRoot.position = new Vector3(smoothed.X, smoothed.Y, visualRoot.position.z);
        }

        private static ActorVector3 ToActorVector(Vector2 v) => new(v.x, v.y, 0f);
        private static ActorVector3 ToActorVector(Vector3 v) => new(v.x, v.y, 0f);
    }
}
