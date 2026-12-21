using System;

namespace ZeroEngine.Actor
{
    /// <summary>
    /// Dimension-agnostic actor motor contract implemented by 2D and 3D drivers.
    /// </summary>
    public interface IActorMotor
    {
        PhysicsSpaceMode SpaceMode { get; }
        ActorVector3 Position { get; }
        ActorVector3 Velocity { get; }
        ActorVector3 FacingForward { get; }
        float UnscaledGravityScale { get; }

        void SetVelocity(ActorVector3 velocity);
        void SetHorizontalVelocity(ActorVector3 horizontalVelocity);
        void ApplyImpulse(ActorVector3 impulse);

        bool TryAcquireVelocityOverride(object owner, ActorVector3 velocity, bool horizontalOnly);
        void ReleaseVelocityOverride(object owner, bool stop = false);
        bool TryAcquireGravityLock(object owner, float gravityScale);
        void ReleaseGravityLock(object owner);

        void SetLocalTimeScale(float scale);
        bool TrySuspendActivity(object owner);
        void ResumeActivity(object owner);

        ActorMotionSnapshot CaptureMotionSnapshot(uint tick, uint epoch);
        void ApplyMotionSnapshot(in ActorMotionSnapshot snapshot, in ActorReconcilePolicy policy);
    }

    /// <summary>
    /// Pure C# actor motion kernel managing velocity workspaces, explicit velocity/gravity ownership leases,
    /// local time-scale physics scaling (velocity * scale, gravity * scale^2), activity sleep with external
    /// impulse preservation, and deterministic motion snapshots for both 2D and 3D drivers.
    /// </summary>
    public sealed class ActorMotionState
    {
        private const float SleepSpeedSqThreshold = 1e-6f;
        private const float SleepAngularThreshold = 1e-3f;
        private const float MinPositiveScale = 1e-6f;
        private const float DriveCorrectionEpsilon = 1e-4f;

        private readonly PhysicsSpaceMode spaceMode;
        private ActorVector3 workspaceVelocity;
        private ActorVector3 currentVelocity;
        private ActorVector3 facingForward;
        private int facingDirection = 1;

        private float lastTimeScale = 1f;
        private float lastPositiveTimeScale = 1f;
        private bool workspaceChangedWhileFrozen;

        private float gravityWorkspace = 1f;
        private bool hasGravityWorkspace;
        private bool isGravityLocked;
        private object gravityRestoreOwner;

        private object horizontalVelocityOverrideOwner;
        private ActorVector3 horizontalVelocityOverride;
        private object velocityOverrideOwner;
        private ActorVector3 velocityOverride;

        private object activityOwner;
        private ActorVector3 activityVelocity;

        public ActorMotionState(PhysicsSpaceMode spaceMode = PhysicsSpaceMode.Planar2D)
        {
            this.spaceMode = spaceMode;
            facingForward = spaceMode == PhysicsSpaceMode.Spatial3D ? ActorVector3.Forward : ActorVector3.Right;
        }

        public PhysicsSpaceMode SpaceMode => spaceMode;
        public ActorVector3 WorkspaceVelocity => workspaceVelocity;
        public ActorVector3 CurrentVelocity => currentVelocity;
        /// <summary>
        /// For motor-driven 2D actors, contacts can move the body and slow or stop its drive.
        /// Only motor commands (including explicit impulses) can add persistent horizontal speed.
        /// The caller must apply a corrected CurrentVelocity.X to the body before the next solve.
        /// </summary>
        public bool MotorDrivenX { get; set; }
        public int FacingDirection => facingDirection;
        public ActorVector3 FacingForward => facingForward;
        public float LastTimeScale => lastTimeScale;
        public float LastPositiveTimeScale => lastPositiveTimeScale;
        public bool HasGravityWorkspace => hasGravityWorkspace;
        public float GravityWorkspace => gravityWorkspace;
        public bool IsGravityLocked => isGravityLocked;
        public bool HasGravityOwner => gravityRestoreOwner != null;
        public bool HasVelocityOverride => velocityOverrideOwner != null;
        public bool HasHorizontalVelocityOverride => horizontalVelocityOverrideOwner != null;
        public bool IsActivitySuspendedAny => activityOwner != null;
        public object ActiveActivityOwner => activityOwner;

        public float GetUnscaledGravityScale(float fallbackBodyGravity) =>
            hasGravityWorkspace ? gravityWorkspace : fallbackBodyGravity;

        public void InitializeTimeScale(float timeScale)
        {
            float clamped = SanitizeScale(timeScale);
            lastTimeScale = clamped;
            if (clamped > 0f) lastPositiveTimeScale = clamped;
        }

        public void InitializeGravity(float initialGravityScale)
        {
            gravityWorkspace = ActorVector3.IsFiniteScalar(initialGravityScale) ? initialGravityScale : 1f;
            hasGravityWorkspace = true;
            gravityRestoreOwner = null;
        }

        public void SetFacingDirection(int direction)
        {
            if (direction == 0) return;
            facingDirection = direction > 0 ? 1 : -1;
            if (spaceMode == PhysicsSpaceMode.Planar2D)
                facingForward = new ActorVector3(facingDirection, 0f, 0f);
        }

        public void SetFacingForward(ActorVector3 forward)
        {
            if (!forward.IsFinite || forward.SqrMagnitude <= 1e-12f) return;
            if (spaceMode == PhysicsSpaceMode.Planar2D)
            {
                if (Math.Abs(forward.X) > 1e-6f)
                    SetFacingDirection(forward.X > 0f ? 1 : -1);
                return;
            }
            facingForward = forward.Normalized;
            if (Math.Abs(facingForward.X) > 1e-4f)
                facingDirection = facingForward.X > 0f ? 1 : -1;
        }

        public void ObserveBodyVelocity(ActorVector3 bodyVelocity, float timeScale, bool syncWorkspace)
        {
            if (!bodyVelocity.IsFinite) return;
            currentVelocity = SanitizeVector(bodyVelocity);
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                currentVelocity.X = LimitDrive(currentVelocity.X, workspaceVelocity.X * SanitizeScale(timeScale));
            if (syncWorkspace)
                SyncWorkspaceFromCurrentVelocity(timeScale);
        }

        /// <summary>
        /// True when a motor-driven 2D body's observed horizontal velocity exceeds the allowed drive
        /// beyond floating-point tolerance and should be written back before the next physics step.
        /// Works at zero time scale as well: ObserveBodyVelocity clamps CurrentVelocity.X to zero
        /// without altering WorkspaceVelocity so frozen bodies do not skate after being pushed.
        /// </summary>
        public bool ShouldWriteHorizontalVelocity(float observedX) =>
            MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D &&
            Math.Abs(currentVelocity.X - observedX) > DriveCorrectionEpsilon;

        // A blocking contact is allowed to consume all motion. Restoring the old drive
        // unconditionally would launch the actor again when a wall moves away.
        private static float LimitDrive(float observed, float drive) =>
            Math.Clamp(observed, Math.Min(0f, drive), Math.Max(0f, drive));

        public void SyncWorkspaceFromCurrentVelocity(float timeScale)
        {
            float scale = SanitizeScale(timeScale);
            if (scale <= 0f) return;
            workspaceVelocity = currentVelocity / scale;
            lastTimeScale = scale;
            lastPositiveTimeScale = scale;
        }

        public ActorVector3 GetAuthoredVelocity(float timeScale)
        {
            float scale = SanitizeScale(timeScale);
            return scale > 0f ? currentVelocity / scale : workspaceVelocity;
        }

        public ActorVector3 WriteVelocity(ActorVector3 desiredWorkspaceVelocity, float timeScale, bool respectOverride = true)
        {
            if (respectOverride && velocityOverrideOwner != null)
            {
                workspaceVelocity = velocityOverride;
            }
            else
            {
                workspaceVelocity = SanitizeVector(desiredWorkspaceVelocity);
                if (respectOverride && horizontalVelocityOverrideOwner != null)
                    ApplyHorizontalOverrideToWorkspace();
            }
            return CommitScaledVelocity(timeScale);
        }

        public ActorVector3 WriteHorizontalVelocity(ActorVector3 desiredHorizontal, float timeScale, bool respectOverride = true)
        {
            if (respectOverride && velocityOverrideOwner != null)
            {
                workspaceVelocity = velocityOverride;
                return CommitScaledVelocity(timeScale);
            }

            SyncWorkspaceFromCurrentVelocity(timeScale);
            ActorVector3 target = respectOverride && horizontalVelocityOverrideOwner != null
                ? horizontalVelocityOverride
                : SanitizeVector(desiredHorizontal);

            workspaceVelocity.X = target.X;
            if (spaceMode == PhysicsSpaceMode.Spatial3D)
                workspaceVelocity.Z = target.Z;

            return CommitScaledVelocity(timeScale);
        }

        public ActorVector3 WriteVerticalVelocity(float desiredY, float timeScale, bool respectOverride = true)
        {
            if (respectOverride && velocityOverrideOwner != null)
            {
                workspaceVelocity = velocityOverride;
                return CommitScaledVelocity(timeScale);
            }

            SyncWorkspaceFromCurrentVelocity(timeScale);
            workspaceVelocity.Y = ActorVector3.IsFiniteScalar(desiredY) ? desiredY : 0f;
            return CommitScaledVelocity(timeScale);
        }

        public ActorVector3 ApplyImpulse(ActorVector3 impulse, float timeScale)
        {
            if (velocityOverrideOwner != null)
            {
                workspaceVelocity = velocityOverride;
                return CommitScaledVelocity(timeScale);
            }

            SyncWorkspaceFromCurrentVelocity(timeScale);
            workspaceVelocity += SanitizeVector(impulse);
            if (horizontalVelocityOverrideOwner != null)
                ApplyHorizontalOverrideToWorkspace();
            return CommitScaledVelocity(timeScale);
        }

        public ActorVector3 CommitScaledVelocity(float timeScale)
        {
            float scale = SanitizeScale(timeScale);
            currentVelocity = workspaceVelocity * scale;
            lastTimeScale = scale;
            if (scale > 0f)
            {
                lastPositiveTimeScale = scale;
                workspaceChangedWhileFrozen = false;
            }
            else
            {
                workspaceChangedWhileFrozen = true;
            }
            return currentVelocity;
        }

        public bool TrySetVelocityOverride(object owner, ActorVector3 velocity, float timeScale, out ActorVector3 scaledVelocity)
        {
            scaledVelocity = currentVelocity;
            if (owner == null || horizontalVelocityOverrideOwner != null) return false;
            if (velocityOverrideOwner != null && !ReferenceEquals(velocityOverrideOwner, owner)) return false;

            velocityOverrideOwner = owner;
            velocityOverride = SanitizeVector(velocity);
            workspaceVelocity = velocityOverride;
            scaledVelocity = CommitScaledVelocity(timeScale);
            return true;
        }

        public bool TrySetHorizontalVelocityOverride(object owner, ActorVector3 horizontalVelocity, float timeScale, out ActorVector3 scaledVelocity)
        {
            scaledVelocity = currentVelocity;
            if (owner == null || velocityOverrideOwner != null) return false;
            if (horizontalVelocityOverrideOwner != null && !ReferenceEquals(horizontalVelocityOverrideOwner, owner)) return false;

            horizontalVelocityOverrideOwner = owner;
            horizontalVelocityOverride = SanitizeVector(horizontalVelocity);
            SyncWorkspaceFromCurrentVelocity(timeScale);
            ApplyHorizontalOverrideToWorkspace();
            scaledVelocity = CommitScaledVelocity(timeScale);
            return true;
        }

        public bool ClearVelocityOverride(object owner, bool stop, float timeScale, out ActorVector3 scaledVelocity)
        {
            scaledVelocity = currentVelocity;
            if (owner == null || !ReferenceEquals(velocityOverrideOwner, owner)) return false;

            velocityOverrideOwner = null;
            velocityOverride = ActorVector3.Zero;
            if (stop)
            {
                workspaceVelocity = ActorVector3.Zero;
                scaledVelocity = CommitScaledVelocity(timeScale);
            }
            return true;
        }

        public bool ClearHorizontalVelocityOverride(object owner, bool stop, float timeScale, out ActorVector3 scaledVelocity)
        {
            scaledVelocity = currentVelocity;
            if (owner == null || !ReferenceEquals(horizontalVelocityOverrideOwner, owner)) return false;

            if (stop)
            {
                SyncWorkspaceFromCurrentVelocity(timeScale);
                workspaceVelocity.X = 0f;
                if (spaceMode == PhysicsSpaceMode.Spatial3D)
                    workspaceVelocity.Z = 0f;
            }

            horizontalVelocityOverrideOwner = null;
            horizontalVelocityOverride = ActorVector3.Zero;

            if (stop)
                scaledVelocity = CommitScaledVelocity(timeScale);
            return true;
        }

        public void ClearAllVelocityOverrides()
        {
            velocityOverrideOwner = null;
            velocityOverride = ActorVector3.Zero;
            horizontalVelocityOverrideOwner = null;
            horizontalVelocityOverride = ActorVector3.Zero;
        }

        public bool SetGravityScale(float gravityScale, bool isStatic, out float scaledGravity, float timeScale)
        {
            scaledGravity = 0f;
            if (isStatic || isGravityLocked) return false;
            return WriteGravityWorkspace(gravityScale, null, timeScale, out scaledGravity);
        }

        public bool SetOwnedGravityScale(object owner, float gravityScale, bool isStatic, out float scaledGravity, float timeScale)
        {
            scaledGravity = 0f;
            if (owner == null || isStatic || isGravityLocked) return false;
            return WriteGravityWorkspace(gravityScale, owner, timeScale, out scaledGravity);
        }

        public bool IsGravityOwnedBy(object owner) => owner != null && ReferenceEquals(gravityRestoreOwner, owner);

        public bool RestoreOwnedGravityScale(object owner, float initialGravityScale, bool isStatic, out float scaledGravity, float timeScale)
        {
            scaledGravity = 0f;
            if (owner == null || !ReferenceEquals(gravityRestoreOwner, owner)) return false;
            gravityRestoreOwner = null;
            return SetGravityScale(initialGravityScale, isStatic, out scaledGravity, timeScale);
        }

        public bool LockGravity(float gravityScale, bool isStatic, out float scaledGravity, float timeScale)
        {
            isGravityLocked = true;
            scaledGravity = 0f;
            if (isStatic) return false;
            return WriteGravityWorkspace(gravityScale, null, timeScale, out scaledGravity);
        }

        public void UnlockGravity() => isGravityLocked = false;

        public float ComputeScaledGravity(float fallbackBodyGravity, float timeScale)
        {
            if (activityOwner != null) return 0f;
            if (!hasGravityWorkspace)
            {
                gravityWorkspace = ActorVector3.IsFiniteScalar(fallbackBodyGravity) ? fallbackBodyGravity : 1f;
                hasGravityWorkspace = true;
            }
            float scale = SanitizeScale(timeScale);
            return gravityWorkspace * scale * scale;
        }

        public bool HandleTimeScaleChanged(
            float newScale,
            ActorVector3 observedBodyVelocity,
            float fallbackBodyGravity,
            bool isStatic,
            bool hasBody,
            out ActorVector3 updatedVelocity,
            out float updatedGravity)
        {
            float speed = SanitizeScale(newScale);
            updatedVelocity = observedBodyVelocity;

            if (activityOwner != null)
            {
                lastTimeScale = speed;
                if (speed > 0f) lastPositiveTimeScale = speed;
                updatedGravity = 0f;
                return false;
            }

            if (isStatic || !hasBody)
            {
                lastTimeScale = speed;
                updatedGravity = 0f;
                return false;
            }

            bool velocityUpdated = false;
            if (speed > 0f)
            {
                ActorVector3 observed = SanitizeVector(observedBodyVelocity);
                if (lastTimeScale > 0f)
                {
                    if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                        observed.X = LimitDrive(observed.X, workspaceVelocity.X * lastTimeScale);
                    workspaceVelocity = observed / lastTimeScale;
                    updatedVelocity = workspaceVelocity * speed;
                }
                else
                {
                    ActorVector3 accumulated = workspaceChangedWhileFrozen
                        ? ActorVector3.Zero
                        : observed - workspaceVelocity * lastPositiveTimeScale;
                    updatedVelocity = workspaceVelocity * speed + accumulated;
                    if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D && !workspaceChangedWhileFrozen)
                    {
                        // The host restores the saved velocity in the pre-freeze time domain.
                        workspaceVelocity.X = LimitDrive(observed.X / lastPositiveTimeScale, workspaceVelocity.X);
                        updatedVelocity.X = workspaceVelocity.X * speed;
                    }
                }

                currentVelocity = updatedVelocity;
                lastPositiveTimeScale = speed;
                workspaceChangedWhileFrozen = false;
                velocityUpdated = true;
            }

            updatedGravity = ComputeScaledGravity(fallbackBodyGravity, speed);
            lastTimeScale = speed;
            return velocityUpdated;
        }

        public bool CanSuspendActivity(bool isStatic, bool isDynamicAndSimulated, float angularSpeed, float timeScale) =>
            !isStatic &&
            isDynamicAndSimulated &&
            !isGravityLocked &&
            gravityRestoreOwner == null &&
            velocityOverrideOwner == null &&
            horizontalVelocityOverrideOwner == null &&
            SanitizeScale(timeScale) > 0f &&
            Math.Abs(angularSpeed) < SleepAngularThreshold;

        public bool TrySuspendActivity(
            object owner,
            ActorVector3 observedBodyVelocity,
            float angularSpeed,
            float timeScale,
            bool isStatic,
            bool isDynamicAndSimulated)
        {
            if (owner == null || activityOwner != null) return false;
            if (!CanSuspendActivity(isStatic, isDynamicAndSimulated, angularSpeed, timeScale)) return false;
            if (!observedBodyVelocity.IsFinite) return false;

            float scale = SanitizeScale(timeScale);
            activityVelocity = SanitizeVector(observedBodyVelocity) / scale;
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                activityVelocity.X = LimitDrive(activityVelocity.X, workspaceVelocity.X);
            activityOwner = owner;
            currentVelocity = ActorVector3.Zero;
            return true;
        }

        public bool IsActivitySuspended(object owner, bool isDynamicAndSimulated, ActorVector3 observedVelocity, float angularSpeed, float observedGravity) =>
            owner != null &&
            ReferenceEquals(activityOwner, owner) &&
            isDynamicAndSimulated &&
            observedVelocity.SqrMagnitude < SleepSpeedSqThreshold &&
            Math.Abs(angularSpeed) < SleepAngularThreshold &&
            observedGravity == 0f;

        public bool CanRemainActivitySuspended(object owner, bool isStatic, bool isDynamicAndSimulated, ActorVector3 observedVelocity, float angularSpeed, float observedGravity, float timeScale) =>
            !isStatic &&
            !isGravityLocked &&
            gravityRestoreOwner == null &&
            velocityOverrideOwner == null &&
            horizontalVelocityOverrideOwner == null &&
            IsActivitySuspended(owner, isDynamicAndSimulated, observedVelocity, angularSpeed, observedGravity) &&
            SanitizeScale(timeScale) > 0f;

        public bool ResumeActivity(
            object owner,
            ActorVector3 observedBodyVelocity,
            float observedBodyGravityScale,
            float timeScale,
            out ActorVector3 restoredVelocity,
            out float restoredGravity)
        {
            restoredVelocity = currentVelocity;
            restoredGravity = 0f;
            if (owner == null || !ReferenceEquals(activityOwner, owner)) return false;

            activityOwner = null;
            float scale = SanitizeScale(timeScale);
            float divisor = scale > 0f ? scale : Math.Max(MinPositiveScale, lastPositiveTimeScale);
            ActorVector3 observed = SanitizeVector(observedBodyVelocity);

            // External physics impulses arriving while asleep supersede saved motion intent.
            workspaceVelocity = observed.SqrMagnitude >= SleepSpeedSqThreshold
                ? observed / divisor
                : activityVelocity;
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                workspaceVelocity.X = LimitDrive(workspaceVelocity.X, activityVelocity.X);
            activityVelocity = ActorVector3.Zero;

            if (ActorVector3.IsFiniteScalar(observedBodyGravityScale) && observedBodyGravityScale != 0f)
            {
                // External gravity write while asleep takes ownership cleanly.
                gravityWorkspace = observedBodyGravityScale / Math.Max(MinPositiveScale, divisor * divisor);
                gravityRestoreOwner = null;
                hasGravityWorkspace = true;
            }

            restoredVelocity = CommitScaledVelocity(scale);
            restoredGravity = ComputeScaledGravity(gravityWorkspace, scale);
            return true;
        }

        public void ConfigureAnchoredBody()
        {
            currentVelocity = ActorVector3.Zero;
            workspaceVelocity = ActorVector3.Zero;
            gravityWorkspace = 0f;
            hasGravityWorkspace = true;
            gravityRestoreOwner = null;
            ClearAllVelocityOverrides();
        }

        public ActorMotionSnapshot CaptureSnapshot(uint tick, uint epoch, ActorVector3 position, bool isGrounded, bool isStatic, float fallbackBodyGravity, float timeScale)
        {
            ActorMotionFlags flags = ActorMotionFlags.None;
            if (isGrounded) flags |= ActorMotionFlags.Grounded;
            if (gravityRestoreOwner != null) flags |= ActorMotionFlags.OwnsGravity;
            if (isGravityLocked) flags |= ActorMotionFlags.GravityLocked;
            if (activityOwner != null) flags |= ActorMotionFlags.ActivitySuspended;
            if (isStatic) flags |= ActorMotionFlags.StaticBody;
            if (velocityOverrideOwner != null) flags |= ActorMotionFlags.VelocityOverridden;
            if (horizontalVelocityOverrideOwner != null) flags |= ActorMotionFlags.HorizontalVelocityOverridden;

            return new ActorMotionSnapshot
            {
                Tick = tick,
                Epoch = epoch,
                SpaceMode = spaceMode,
                Position = SanitizeVector(position),
                Velocity = currentVelocity,
                FacingForward = facingForward,
                UnscaledGravityScale = GetUnscaledGravityScale(fallbackBodyGravity),
                LocalTimeScale = SanitizeScale(timeScale),
                Flags = flags
            };
        }

        public void ApplySnapshot(in ActorMotionSnapshot snapshot, out ActorVector3 scaledVelocity, out float scaledGravity)
        {
            float scale = SanitizeScale(snapshot.LocalTimeScale);
            lastTimeScale = scale;
            if (scale > 0f) lastPositiveTimeScale = scale;

            currentVelocity = SanitizeVector(snapshot.Velocity);
            workspaceVelocity = scale > 0f ? currentVelocity / scale : currentVelocity;
            workspaceChangedWhileFrozen = false;

            if (snapshot.FacingForward.SqrMagnitude > 1e-12f)
                SetFacingForward(snapshot.FacingForward);

            gravityWorkspace = ActorVector3.IsFiniteScalar(snapshot.UnscaledGravityScale)
                ? snapshot.UnscaledGravityScale
                : gravityWorkspace;
            hasGravityWorkspace = true;
            isGravityLocked = snapshot.IsGravityLocked;

            scaledVelocity = currentVelocity;
            scaledGravity = ComputeScaledGravity(gravityWorkspace, scale);
        }

        private bool WriteGravityWorkspace(float gravityScale, object owner, float timeScale, out float scaledGravity)
        {
            gravityRestoreOwner = owner;
            gravityWorkspace = ActorVector3.IsFiniteScalar(gravityScale) ? gravityScale : 0f;
            hasGravityWorkspace = true;
            scaledGravity = ComputeScaledGravity(gravityWorkspace, timeScale);
            return true;
        }

        private void ApplyHorizontalOverrideToWorkspace()
        {
            workspaceVelocity.X = horizontalVelocityOverride.X;
            if (spaceMode == PhysicsSpaceMode.Spatial3D)
                workspaceVelocity.Z = horizontalVelocityOverride.Z;
        }

        private ActorVector3 SanitizeVector(ActorVector3 v)
        {
            float x = ActorVector3.IsFiniteScalar(v.X) ? v.X : 0f;
            float y = ActorVector3.IsFiniteScalar(v.Y) ? v.Y : 0f;
            float z = spaceMode == PhysicsSpaceMode.Planar2D ? 0f : (ActorVector3.IsFiniteScalar(v.Z) ? v.Z : 0f);
            return new ActorVector3(x, y, z);
        }

        private static float SanitizeScale(float scale) =>
            ActorVector3.IsFiniteScalar(scale) && scale > 0f ? scale : 0f;
    }
}
