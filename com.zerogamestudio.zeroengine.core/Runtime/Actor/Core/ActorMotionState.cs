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
        private const float PlatformCarryVerticalTolerance = 0.05f;
        private const float PassiveRiseCarryFactor = 1.15f;
        private const float PassiveRiseCarryMaxExtraMargin = 0.20f;
        private const float PassiveRiseCarryRampSlope = 0.5f;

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

        private ActorVector3 platformVelocity;
        private ActorVector3 bodyAppliedPlatformVelocity;
        private bool platformCarryDetachedByVerticalMotion;
        private bool activitySuspendedCarryDetached;
        private float pendingStrippedCarryY;
        private float pendingStrippedBodyY;
        private float pendingStrippedPeakWorldY;
        private bool pendingStrippedRejectedThisStep;
        private int pendingStrippedObserveBudget;
        private float pendingUnreconciledPreScaleWorldY;
        private float pendingUnreconciledPreScaleFactor;
        private float pendingUnreconciledPostScaleBodyY;
        private int pendingUnreconciledObserveBudget;
        private bool platformVelocityUpdatedSinceObserve;

        public ActorMotionState(PhysicsSpaceMode spaceMode = PhysicsSpaceMode.Planar2D)
        {
            this.spaceMode = spaceMode;
            facingForward = spaceMode == PhysicsSpaceMode.Spatial3D ? ActorVector3.Forward : ActorVector3.Right;
        }

        public PhysicsSpaceMode SpaceMode => spaceMode;
        public ActorVector3 WorkspaceVelocity => workspaceVelocity;
        public ActorVector3 CurrentVelocity => currentVelocity;
        /// <summary>
        /// World-space carry velocity contributed by a supporting moving platform for the upcoming step.
        /// Kept decoupled from WorkspaceVelocity and CurrentVelocity (which stay actor-relative).
        /// </summary>
        public ActorVector3 PlatformVelocity => platformVelocity;
        /// <summary>
        /// Carry velocity currently baked into the rigidbody's world velocity. Used as the reference frame
        /// when interpreting observed rigidbody velocity and deciding when stale carry must be stripped.
        /// </summary>
        public ActorVector3 AppliedPlatformVelocity => bodyAppliedPlatformVelocity;
        /// <summary>
        /// True after an upward jump or impulse until vertical motion settles back to non-rising.
        /// Prevents low-timeScale late-step platform syncs from re-attaching carry on the launch step.
        /// </summary>
        public bool IsPlatformCarryDetached => platformCarryDetachedByVerticalMotion;
        /// <summary>
        /// Effective world-space body velocity (actor-relative CurrentVelocity plus active PlatformVelocity).
        /// </summary>
        public ActorVector3 WorldVelocity => currentVelocity + EffectivePlatformVelocity(lastTimeScale);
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

        public void SetPlatformVelocity(ActorVector3 velocity, float timeScale)
        {
            float scale = SanitizeScale(timeScale);
            ReconcilePlatformVelocity(velocity, scale, syncWorkspace: true);
            platformVelocityUpdatedSinceObserve = true;
        }

        private void ReconcilePlatformVelocity(ActorVector3 velocity, float scale, bool syncWorkspace)
        {
            if (scale <= 0f || activityOwner != null || velocityOverrideOwner != null ||
                platformCarryDetachedByVerticalMotion)
            {
                ClearPendingUnreconciledScaleUp();
                platformVelocity = ActorVector3.Zero;
                return;
            }

            ActorVector3 sanitized = SanitizeVector(velocity);
            float effectiveWorkspaceY = Math.Max(workspaceVelocity.Y, currentVelocity.Y / scale);
            float appliedUpwardY = Math.Max(0f, bodyAppliedPlatformVelocity.Y);
            float priorCarryY = appliedUpwardY + pendingStrippedCarryY;

            // Reverse-order first-contact passive push scaled up mid-step before late platform sync:
            // evaluate the pre-scale upward speed against this step's rising platform envelope so
            // passive pushes are separated consistently with normal order while real launches stay detached.
            if (pendingUnreconciledPreScaleFactor > 0f && sanitized.Y > 0f && priorCarryY <= 0f &&
                Math.Abs(currentVelocity.Y - pendingUnreconciledPostScaleBodyY) <= 1e-3f)
            {
                float preExtraMargin = Math.Min(PassiveRiseCarryMaxExtraMargin, sanitized.Y * PassiveRiseCarryRampSlope);
                float preMaxPassiveWorldY = sanitized.Y * PassiveRiseCarryFactor + PlatformCarryVerticalTolerance + preExtraMargin;
                float preScaleWorldY = pendingUnreconciledPreScaleWorldY;
                float scaleFactor = pendingUnreconciledPreScaleFactor;
                ClearPendingUnreconciledScaleUp();
                if (preScaleWorldY > preMaxPassiveWorldY)
                {
                    platformVelocity = ActorVector3.Zero;
                    return;
                }
                float residualAfterScaleY = Math.Max(0f, preScaleWorldY - sanitized.Y) * scaleFactor;
                currentVelocity.Y = residualAfterScaleY;
                if (syncWorkspace)
                    workspaceVelocity.Y = residualAfterScaleY / scale;
                platformVelocity = sanitized;
                return;
            }
            if (sanitized.Y > 0f)
                ClearPendingUnreconciledScaleUp();

            float liveWorldY = currentVelocity.Y + priorCarryY;
            float estimatedWorldY = Math.Max(liveWorldY, pendingStrippedPeakWorldY);

            if (effectiveWorkspaceY > PlatformCarryVerticalTolerance)
            {
                if (sanitized.Y <= 0f)
                {
                    platformVelocity = ActorVector3.Zero;
                    return;
                }

                // Compare estimated world upward speed against the peak of prior applied carry and new
                // platform carry so decelerating or rising-contact pushes stay attached while external
                // launches beyond the envelope detach without latching permanent active-jump state.
                float referenceCarryY = Math.Max(sanitized.Y, priorCarryY);
                float extraMargin = Math.Min(PassiveRiseCarryMaxExtraMargin, referenceCarryY * PassiveRiseCarryRampSlope);
                float maxPassiveWorldY = referenceCarryY * PassiveRiseCarryFactor + PlatformCarryVerticalTolerance + extraMargin;
                if (estimatedWorldY > maxPassiveWorldY)
                {
                    if (pendingStrippedCarryY > 0f)
                        pendingStrippedRejectedThisStep = true;
                    platformVelocity = ActorVector3.Zero;
                    return;
                }
            }

            // Re-baseline any leaked passive upward speed (including sub-tolerance pushes and standalone
            // SetPlatformVelocity -> SyncFromBody/StepPhysics/Commit/TimeScale/ApplyImpulse paths) so body
            // velocity writes never double-add platform upward velocity.
            if (sanitized.Y > 0f && currentVelocity.Y > 0f)
            {
                float residualUpwardY = Math.Max(0f, liveWorldY - sanitized.Y);
                if (residualUpwardY < currentVelocity.Y)
                {
                    currentVelocity.Y = residualUpwardY;
                    if (syncWorkspace)
                        workspaceVelocity.Y = residualUpwardY / scale;
                }
            }

            platformVelocity = sanitized;
        }

        private void ClearPendingStrippedCarry()
        {
            pendingStrippedCarryY = 0f;
            pendingStrippedBodyY = 0f;
            pendingStrippedPeakWorldY = 0f;
            pendingStrippedRejectedThisStep = false;
            pendingStrippedObserveBudget = 0;
        }

        private void ClearPendingUnreconciledScaleUp()
        {
            pendingUnreconciledPreScaleWorldY = 0f;
            pendingUnreconciledPreScaleFactor = 0f;
            pendingUnreconciledPostScaleBodyY = 0f;
            pendingUnreconciledObserveBudget = 0;
        }

        public void ClearPlatformVelocity()
        {
            platformVelocity = ActorVector3.Zero;
            platformVelocityUpdatedSinceObserve = true;
        }

        /// <summary>
        /// Strips any currently applied platform carry from <paramref name="observedBodyVelocity"/>,
        /// clears desired and applied carry state, and outputs pure actor-relative velocity.
        /// Use when teleporting off a moving platform or capturing pre-freeze velocity.
        /// </summary>
        public bool StripPlatformVelocity(ActorVector3 observedBodyVelocity, float timeScale, out ActorVector3 relativeVelocity)
        {
            float scale = SanitizeScale(timeScale);
            ActorVector3 observed = SanitizeVector(observedBodyVelocity);
            ActorVector3 prevApplied = bodyAppliedPlatformVelocity;
            ActorVector3 expectedSelf = workspaceVelocity * scale;
            ActorVector3 stripped = new(
                SubtractCarryAxis(observed.X, prevApplied.X, expectedSelf.X),
                SubtractCarryAxis(observed.Y, prevApplied.Y, expectedSelf.Y),
                spaceMode == PhysicsSpaceMode.Planar2D ? 0f : SubtractCarryAxis(observed.Z, prevApplied.Z, expectedSelf.Z));
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                stripped.X = LimitDrive(stripped.X, expectedSelf.X);
            currentVelocity = stripped;
            if (scale > 0f)
                SyncWorkspaceFromCurrentVelocity(scale);
            platformVelocity = ActorVector3.Zero;
            bodyAppliedPlatformVelocity = ActorVector3.Zero;
            platformCarryDetachedByVerticalMotion &=
                stripped.Y > DriveCorrectionEpsilon || workspaceVelocity.Y > DriveCorrectionEpsilon;
            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
            platformVelocityUpdatedSinceObserve = true;
            relativeVelocity = stripped;
            return prevApplied.SqrMagnitude > 0f &&
                   (Math.Abs(stripped.X - observed.X) > DriveCorrectionEpsilon ||
                    Math.Abs(stripped.Y - observed.Y) > DriveCorrectionEpsilon ||
                    (spaceMode == PhysicsSpaceMode.Spatial3D && Math.Abs(stripped.Z - observed.Z) > DriveCorrectionEpsilon));
        }

        public void ObserveBodyVelocity(ActorVector3 bodyVelocity, float timeScale, bool syncWorkspace)
        {
            if (!bodyVelocity.IsFinite) return;
            float scale = SanitizeScale(timeScale);
            ActorVector3 observed = SanitizeVector(bodyVelocity);
            ActorVector3 appliedCarry = bodyAppliedPlatformVelocity;
            ActorVector3 expectedSelf = workspaceVelocity * scale;
            currentVelocity = new ActorVector3(
                SubtractCarryAxis(observed.X, appliedCarry.X, expectedSelf.X),
                SubtractCarryAxis(observed.Y, appliedCarry.Y, expectedSelf.Y),
                spaceMode == PhysicsSpaceMode.Planar2D ? 0f : SubtractCarryAxis(observed.Z, appliedCarry.Z, expectedSelf.Z));
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                currentVelocity.X = LimitDrive(currentVelocity.X, expectedSelf.X);
            if (syncWorkspace)
                SyncWorkspaceFromCurrentVelocity(scale);
            if (pendingStrippedCarryY > 0f)
            {
                if (syncWorkspace) pendingStrippedObserveBudget--;
                if (pendingStrippedRejectedThisStep || pendingStrippedObserveBudget <= 0 ||
                    appliedCarry.Y > 0f || currentVelocity.Y <= DriveCorrectionEpsilon ||
                    Math.Abs(observed.Y - pendingStrippedBodyY) > 1e-3f)
                {
                    ClearPendingStrippedCarry();
                }
            }
            if (pendingUnreconciledPreScaleFactor > 0f)
            {
                if (syncWorkspace) pendingUnreconciledObserveBudget--;
                if (pendingUnreconciledObserveBudget <= 0 || appliedCarry.Y > 0f ||
                    currentVelocity.Y <= DriveCorrectionEpsilon ||
                    Math.Abs(observed.Y - pendingUnreconciledPostScaleBodyY) > 1e-3f)
                {
                    ClearPendingUnreconciledScaleUp();
                }
            }
            platformVelocityUpdatedSinceObserve = false;
            if (currentVelocity.Y <= DriveCorrectionEpsilon && workspaceVelocity.Y <= DriveCorrectionEpsilon)
                platformCarryDetachedByVerticalMotion = false;
        }

        /// <summary>
        /// True when a motor-driven 2D body's observed horizontal velocity exceeds the allowed drive
        /// beyond floating-point tolerance and should be written back before the next physics step.
        /// Works at zero time scale as well: ObserveBodyVelocity clamps CurrentVelocity.X to zero
        /// without altering WorkspaceVelocity so frozen bodies do not skate after being pushed.
        /// </summary>
        public bool ShouldWriteHorizontalVelocity(float observedX) =>
            MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D &&
            Math.Abs(currentVelocity.X + EffectivePlatformVelocity(lastTimeScale).X - observedX) > DriveCorrectionEpsilon;

        /// <summary>
        /// Evaluates whether the rigidbody velocity should be written back before the next physics step
        /// due to either MotorDrivenX horizontal clamping or active/changed PlatformVelocity carry.
        /// Unchanged stationary actors with zero carry return false (zero redundant body writes).
        /// </summary>
        public bool ShouldWriteBodyVelocity(ActorVector3 observedBodyVelocity, float timeScale, out ActorVector3 targetBodyVelocity)
        {
            ActorVector3 observed = SanitizeVector(observedBodyVelocity);
            float scale = SanitizeScale(timeScale);
            if (platformVelocity.SqrMagnitude > 0f && !platformVelocityUpdatedSinceObserve)
            {
                ReconcilePlatformVelocity(platformVelocity, scale, syncWorkspace: scale > 0f);
                platformVelocityUpdatedSinceObserve = true;
            }
            ActorVector3 carry = EffectivePlatformVelocity(scale);
            ActorVector3 prevApplied = bodyAppliedPlatformVelocity;
            targetBodyVelocity = observed;

            bool writeX = false;
            bool writeY = false;
            bool writeZ = false;

            if (carry.X != 0f || prevApplied.X != 0f || (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D))
            {
                float desiredX = currentVelocity.X + carry.X;
                if (Math.Abs(desiredX - observed.X) > DriveCorrectionEpsilon)
                {
                    targetBodyVelocity.X = desiredX;
                    writeX = true;
                }
            }

            if (carry.Y != 0f || prevApplied.Y != 0f)
            {
                float desiredY = currentVelocity.Y + carry.Y;
                if (Math.Abs(desiredY - observed.Y) > DriveCorrectionEpsilon)
                {
                    targetBodyVelocity.Y = desiredY;
                    writeY = true;
                }
            }

            if (spaceMode == PhysicsSpaceMode.Spatial3D && (carry.Z != 0f || prevApplied.Z != 0f))
            {
                float desiredZ = currentVelocity.Z + carry.Z;
                if (Math.Abs(desiredZ - observed.Z) > DriveCorrectionEpsilon)
                {
                    targetBodyVelocity.Z = desiredZ;
                    writeZ = true;
                }
            }

            UpdateAppliedPlatformCarry(carry, targetBodyVelocity.Y, currentVelocity.Y);
            return writeX || writeY || writeZ;
        }

        private void UpdateAppliedPlatformCarry(ActorVector3 nextCarry, float writtenBodyY, float preScaleSelfY)
        {
            float prevAppliedUpY = Math.Max(0f, bodyAppliedPlatformVelocity.Y);
            float nextAppliedUpY = Math.Max(0f, nextCarry.Y);
            if (prevAppliedUpY > nextAppliedUpY && currentVelocity.Y > DriveCorrectionEpsilon)
            {
                float deltaStripped = prevAppliedUpY - nextAppliedUpY;
                float observedPeakY = Math.Max(0f, preScaleSelfY) + prevAppliedUpY + pendingStrippedCarryY;
                pendingStrippedCarryY += deltaStripped;
                pendingStrippedBodyY = writtenBodyY;
                if (observedPeakY > pendingStrippedPeakWorldY)
                    pendingStrippedPeakWorldY = observedPeakY;
                pendingStrippedRejectedThisStep = false;
                pendingStrippedObserveBudget = 2;
            }
            else if (nextAppliedUpY > 0f || currentVelocity.Y <= DriveCorrectionEpsilon)
            {
                ClearPendingStrippedCarry();
            }
            else if (pendingStrippedCarryY > 0f)
            {
                pendingStrippedBodyY = writtenBodyY;
            }
            bodyAppliedPlatformVelocity = nextCarry;
        }

        // Subtract carry without creating phantom recoil when a wall blocks platform carry,
        // while still allowing real collisions to consume actor drive down to zero relative speed.
        private static float SubtractCarryAxis(float observed, float carry, float expectedSelf)
        {
            if (carry > 0f)
            {
                float raw = observed - carry;
                float floor = Math.Min(0f, Math.Min(expectedSelf, observed));
                return Math.Max(raw, floor);
            }
            if (carry < 0f)
            {
                float raw = observed - carry;
                float ceiling = Math.Max(0f, Math.Max(expectedSelf, observed));
                return Math.Min(raw, ceiling);
            }
            return observed;
        }

        private ActorVector3 EffectivePlatformVelocity(float timeScale)
        {
            if (activityOwner != null || velocityOverrideOwner != null || SanitizeScale(timeScale) <= 0f)
                return ActorVector3.Zero;
            if (horizontalVelocityOverrideOwner != null)
                return new ActorVector3(0f, platformVelocity.Y, 0f);
            return platformVelocity;
        }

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
                ClearPendingStrippedCarry();
                ClearPendingUnreconciledScaleUp();
                if (workspaceVelocity.Y > DriveCorrectionEpsilon)
                {
                    platformVelocity = ActorVector3.Zero;
                    platformCarryDetachedByVerticalMotion = true;
                }
                else
                {
                    platformCarryDetachedByVerticalMotion = false;
                }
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
            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
            if (workspaceVelocity.Y > DriveCorrectionEpsilon)
            {
                platformVelocity = ActorVector3.Zero;
                platformCarryDetachedByVerticalMotion = true;
            }
            else
            {
                platformCarryDetachedByVerticalMotion = false;
            }
            return CommitScaledVelocity(timeScale);
        }

        public ActorVector3 ApplyImpulse(ActorVector3 impulse, float timeScale)
        {
            if (velocityOverrideOwner != null)
            {
                workspaceVelocity = velocityOverride;
                return CommitScaledVelocity(timeScale);
            }

            float scale = SanitizeScale(timeScale);
            if (scale > 0f && platformVelocity.SqrMagnitude > 0f && !platformVelocityUpdatedSinceObserve)
            {
                ReconcilePlatformVelocity(platformVelocity, scale, syncWorkspace: true);
                platformVelocityUpdatedSinceObserve = true;
            }

            SyncWorkspaceFromCurrentVelocity(timeScale);
            ActorVector3 sanitized = SanitizeVector(impulse);
            if (Math.Abs(sanitized.Y) > DriveCorrectionEpsilon)
            {
                ClearPendingStrippedCarry();
                ClearPendingUnreconciledScaleUp();
            }
            if (sanitized.Y > DriveCorrectionEpsilon)
            {
                platformVelocity = ActorVector3.Zero;
                platformCarryDetachedByVerticalMotion = true;
            }
            workspaceVelocity += sanitized;
            if (workspaceVelocity.Y <= DriveCorrectionEpsilon)
                platformCarryDetachedByVerticalMotion = false;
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
                if (platformVelocity.SqrMagnitude > 0f && !platformVelocityUpdatedSinceObserve)
                {
                    ReconcilePlatformVelocity(platformVelocity, scale, syncWorkspace: true);
                    platformVelocityUpdatedSinceObserve = true;
                }
            }
            else
            {
                workspaceChangedWhileFrozen = true;
                platformVelocity = ActorVector3.Zero;
                bodyAppliedPlatformVelocity = ActorVector3.Zero;
                platformCarryDetachedByVerticalMotion &= workspaceVelocity.Y > DriveCorrectionEpsilon;
                ClearPendingStrippedCarry();
                ClearPendingUnreconciledScaleUp();
            }
            ActorVector3 activeCarry = EffectivePlatformVelocity(scale);
            ActorVector3 result = currentVelocity + activeCarry;
            UpdateAppliedPlatformCarry(activeCarry, result.Y, currentVelocity.Y);
            platformVelocityUpdatedSinceObserve = true;
            return result;
        }

        public bool TrySetVelocityOverride(object owner, ActorVector3 velocity, float timeScale, out ActorVector3 scaledVelocity)
        {
            scaledVelocity = currentVelocity;
            if (owner == null || horizontalVelocityOverrideOwner != null) return false;
            if (velocityOverrideOwner != null && !ReferenceEquals(velocityOverrideOwner, owner)) return false;

            velocityOverrideOwner = owner;
            velocityOverride = SanitizeVector(velocity);
            workspaceVelocity = velocityOverride;
            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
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
                    ActorVector3 prevAppliedCarry = bodyAppliedPlatformVelocity;
                    ActorVector3 expectedSelf = workspaceVelocity * lastTimeScale;
                    ActorVector3 observedSelf = new ActorVector3(
                        SubtractCarryAxis(observed.X, prevAppliedCarry.X, expectedSelf.X),
                        SubtractCarryAxis(observed.Y, prevAppliedCarry.Y, expectedSelf.Y),
                        spaceMode == PhysicsSpaceMode.Planar2D ? 0f : SubtractCarryAxis(observed.Z, prevAppliedCarry.Z, expectedSelf.Z));
                    if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                        observedSelf.X = LimitDrive(observedSelf.X, expectedSelf.X);
                    currentVelocity = observedSelf;
                    workspaceVelocity = observedSelf / lastTimeScale;
                    bool hadNoPlatformBeforeScale = prevAppliedCarry.SqrMagnitude <= 0f && platformVelocity.SqrMagnitude <= 0f;
                    if (platformVelocity.SqrMagnitude > 0f)
                        ReconcilePlatformVelocity(platformVelocity, lastTimeScale, syncWorkspace: true);
                    float preScaleSelfY = currentVelocity.Y;
                    currentVelocity = workspaceVelocity * speed;
                    ActorVector3 nextCarry = EffectivePlatformVelocity(speed);
                    updatedVelocity = currentVelocity + nextCarry;
                    UpdateAppliedPlatformCarry(nextCarry, updatedVelocity.Y, preScaleSelfY);
                    if (hadNoPlatformBeforeScale && speed > lastTimeScale && !platformCarryDetachedByVerticalMotion &&
                        nextCarry.SqrMagnitude <= 0f && pendingStrippedCarryY <= 0f &&
                        preScaleSelfY > PlatformCarryVerticalTolerance)
                    {
                        pendingUnreconciledPreScaleWorldY = preScaleSelfY;
                        pendingUnreconciledPreScaleFactor = speed / lastTimeScale;
                        pendingUnreconciledPostScaleBodyY = updatedVelocity.Y;
                        pendingUnreconciledObserveBudget = 2;
                    }
                    else
                    {
                        ClearPendingUnreconciledScaleUp();
                    }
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
                    currentVelocity = updatedVelocity;
                    bodyAppliedPlatformVelocity = ActorVector3.Zero;
                    platformCarryDetachedByVerticalMotion &=
                        workspaceVelocity.Y > DriveCorrectionEpsilon || currentVelocity.Y > DriveCorrectionEpsilon;
                    ClearPendingStrippedCarry();
                    ClearPendingUnreconciledScaleUp();
                }

                platformVelocityUpdatedSinceObserve = true;
                lastPositiveTimeScale = speed;
                workspaceChangedWhileFrozen = false;
                velocityUpdated = true;
            }
            else
            {
                ActorVector3 prevAppliedCarry = bodyAppliedPlatformVelocity;
                if (lastTimeScale > 0f && prevAppliedCarry.SqrMagnitude > 0f)
                {
                    ActorVector3 observed = SanitizeVector(observedBodyVelocity);
                    ActorVector3 expectedSelf = workspaceVelocity * lastTimeScale;
                    ActorVector3 observedSelf = new ActorVector3(
                        SubtractCarryAxis(observed.X, prevAppliedCarry.X, expectedSelf.X),
                        SubtractCarryAxis(observed.Y, prevAppliedCarry.Y, expectedSelf.Y),
                        spaceMode == PhysicsSpaceMode.Planar2D ? 0f : SubtractCarryAxis(observed.Z, prevAppliedCarry.Z, expectedSelf.Z));
                    if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                        observedSelf.X = LimitDrive(observedSelf.X, expectedSelf.X);
                    workspaceVelocity = observedSelf / lastTimeScale;
                    currentVelocity = observedSelf;
                    updatedVelocity = observedSelf;
                    velocityUpdated = true;
                }
                platformVelocity = ActorVector3.Zero;
                bodyAppliedPlatformVelocity = ActorVector3.Zero;
                platformCarryDetachedByVerticalMotion &= workspaceVelocity.Y > DriveCorrectionEpsilon;
                ClearPendingStrippedCarry();
                ClearPendingUnreconciledScaleUp();
                platformVelocityUpdatedSinceObserve = true;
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
            ActorVector3 prevCarry = bodyAppliedPlatformVelocity;
            ActorVector3 observed = SanitizeVector(observedBodyVelocity);
            ActorVector3 expectedSelf = workspaceVelocity * scale;
            ActorVector3 observedSelf = new ActorVector3(
                SubtractCarryAxis(observed.X, prevCarry.X, expectedSelf.X),
                SubtractCarryAxis(observed.Y, prevCarry.Y, expectedSelf.Y),
                spaceMode == PhysicsSpaceMode.Planar2D ? 0f : SubtractCarryAxis(observed.Z, prevCarry.Z, expectedSelf.Z));
            activityVelocity = observedSelf / scale;
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                activityVelocity.X = LimitDrive(activityVelocity.X, workspaceVelocity.X);
            activityOwner = owner;
            activitySuspendedCarryDetached = platformCarryDetachedByVerticalMotion;
            currentVelocity = ActorVector3.Zero;
            platformVelocity = ActorVector3.Zero;
            bodyAppliedPlatformVelocity = ActorVector3.Zero;
            platformCarryDetachedByVerticalMotion = false;
            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
            platformVelocityUpdatedSinceObserve = true;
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
            bool wokeByExternalImpulse = observed.SqrMagnitude >= SleepSpeedSqThreshold;
            workspaceVelocity = wokeByExternalImpulse
                ? observed / divisor
                : activityVelocity;
            if (MotorDrivenX && spaceMode == PhysicsSpaceMode.Planar2D)
                workspaceVelocity.X = LimitDrive(workspaceVelocity.X, activityVelocity.X);
            activityVelocity = ActorVector3.Zero;
            bool savedCarryDetached = activitySuspendedCarryDetached;
            activitySuspendedCarryDetached = false;

            if (ActorVector3.IsFiniteScalar(observedBodyGravityScale) && observedBodyGravityScale != 0f)
            {
                // External gravity write while asleep takes ownership cleanly.
                gravityWorkspace = observedBodyGravityScale / Math.Max(MinPositiveScale, divisor * divisor);
                gravityRestoreOwner = null;
                hasGravityWorkspace = true;
            }

            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
            restoredVelocity = CommitScaledVelocity(scale);
            platformCarryDetachedByVerticalMotion = !wokeByExternalImpulse && savedCarryDetached &&
                (workspaceVelocity.Y > DriveCorrectionEpsilon || currentVelocity.Y > DriveCorrectionEpsilon);
            restoredGravity = ComputeScaledGravity(gravityWorkspace, scale);
            return true;
        }

        public void ConfigureAnchoredBody()
        {
            currentVelocity = ActorVector3.Zero;
            workspaceVelocity = ActorVector3.Zero;
            platformVelocity = ActorVector3.Zero;
            bodyAppliedPlatformVelocity = ActorVector3.Zero;
            platformCarryDetachedByVerticalMotion = false;
            activitySuspendedCarryDetached = false;
            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
            platformVelocityUpdatedSinceObserve = true;
            gravityWorkspace = 0f;
            hasGravityWorkspace = true;
            gravityRestoreOwner = null;
            ClearAllVelocityOverrides();
        }

        public ActorMotionSnapshot CaptureSnapshot(uint tick, uint epoch, ActorVector3 position, bool isGrounded, bool isStatic, float fallbackBodyGravity, float timeScale)
        {
            float scale = SanitizeScale(timeScale);
            ActorMotionFlags flags = ActorMotionFlags.None;
            if (isGrounded) flags |= ActorMotionFlags.Grounded;
            if (gravityRestoreOwner != null) flags |= ActorMotionFlags.OwnsGravity;
            if (isGravityLocked) flags |= ActorMotionFlags.GravityLocked;
            if (activityOwner != null) flags |= ActorMotionFlags.ActivitySuspended;
            if (isStatic) flags |= ActorMotionFlags.StaticBody;
            if (velocityOverrideOwner != null) flags |= ActorMotionFlags.VelocityOverridden;
            if (horizontalVelocityOverrideOwner != null) flags |= ActorMotionFlags.HorizontalVelocityOverridden;
            if (platformCarryDetachedByVerticalMotion || (activityOwner != null && activitySuspendedCarryDetached))
                flags |= ActorMotionFlags.PlatformCarryDetached;

            return new ActorMotionSnapshot
            {
                Tick = tick,
                Epoch = epoch,
                SpaceMode = spaceMode,
                Position = SanitizeVector(position),
                Velocity = scale > 0f ? currentVelocity : workspaceVelocity,
                FacingForward = facingForward,
                UnscaledGravityScale = GetUnscaledGravityScale(fallbackBodyGravity),
                LocalTimeScale = scale,
                Flags = flags
            };
        }

        /// <summary>
        /// Restores actor-relative velocity and gravity from a snapshot and clears platform carry.
        /// Callers must re-sample supporting platform velocity (or allow the post-step scheduler to run)
        /// before the next physics solve if the restored position stands on a moving platform.
        /// </summary>
        public void ApplySnapshot(in ActorMotionSnapshot snapshot, out ActorVector3 scaledVelocity, out float scaledGravity)
        {
            float scale = SanitizeScale(snapshot.LocalTimeScale);
            lastTimeScale = scale;
            if (scale > 0f) lastPositiveTimeScale = scale;

            currentVelocity = SanitizeVector(snapshot.Velocity);
            workspaceVelocity = scale > 0f ? currentVelocity / scale : currentVelocity;
            platformVelocity = ActorVector3.Zero;
            bodyAppliedPlatformVelocity = ActorVector3.Zero;
            if (activityOwner != null)
            {
                platformCarryDetachedByVerticalMotion = false;
                activitySuspendedCarryDetached = snapshot.IsPlatformCarryDetached &&
                    activityVelocity.Y > DriveCorrectionEpsilon;
            }
            else
            {
                platformCarryDetachedByVerticalMotion = snapshot.IsPlatformCarryDetached &&
                    (workspaceVelocity.Y > DriveCorrectionEpsilon || currentVelocity.Y > DriveCorrectionEpsilon);
                activitySuspendedCarryDetached = false;
            }
            ClearPendingStrippedCarry();
            ClearPendingUnreconciledScaleUp();
            platformVelocityUpdatedSinceObserve = true;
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
