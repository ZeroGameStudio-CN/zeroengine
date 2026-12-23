using System;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Projectiles;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Combat
{
    /// <summary>
    /// Optional pure C# bridge mapping planar 2D <see cref="ProjectileMotionState"/> recipes onto
    /// <see cref="MotionSnapshot"/> for client flight continuation without introducing any Multiplayer
    /// dependency into <c>ZeroEngine.Combat</c>. Rejects lossy combinations (e.g. 3D, Custom, or simultaneous
    /// un-delayed base acceleration plus delayed gravity) cleanly instead of distorting trajectories.
    /// </summary>
    public static class CombatProjectileMotionBridge
    {
        public static bool TryToMotionSnapshot(
            in ProjectileMotionState state,
            double sampleTime,
            float stepSeconds,
            out MotionSnapshot snapshot,
            float physicsScale = 1f,
            float domainScale = 1f,
            float velocityScale = 1f,
            CombatVector3 anchorPosition = default,
            CombatVector3 anchorVelocity = default)
        {
            snapshot = default;
            if (state.SpaceMode != CombatSpaceMode.Planar2D || state.Kind == ProjectileMotionKind.Custom)
                return false;

            if (!CombatVector3.IsFiniteScalar(sampleTime) || sampleTime < 0d)
                return false;

            // MotionSnapshot cannot carry MaxSpeed clamps; reject lossy mappings when speed clamping is configured.
            if (state.MaxSpeed > 0f)
                return false;

            float safeStep = float.IsFinite(stepSeconds) && stepSeconds >= 0.001f && stepSeconds <= 1f ? stepSeconds : 0.02f;
            float angleDeg = state.Velocity.SqrMagnitude > 1e-6f
                ? (float)(Math.Atan2(state.Velocity.Y, state.Velocity.X) * (180d / Math.PI))
                : ExtractPlanarZDegrees(state.Rotation);

            var result = new MotionSnapshot
            {
                SampleTime = sampleTime,
                Position = new MotionVector2(state.Position.X, state.Position.Y),
                Velocity = new MotionVector2(state.Velocity.X, state.Velocity.Y),
                Rotation = angleDeg,
                StepSeconds = safeStep,
                PhaseSeconds = 0f,
                PhysicsScale = Math.Max(0f, physicsScale),
                DomainScale = Math.Max(0f, domainScale),
                VelocityScale = Math.Max(0f, velocityScale),
                BaseSpeed = state.Speed > 0f ? state.Speed : state.Velocity.Magnitude,
                LinearDamping = Math.Max(0f, state.LinearDamping),
                Acceleration = new MotionVector2(state.Acceleration.X, state.Acceleration.Y),
                GravityDelay = -1f,
                GravityDistance = -1f
            };

            switch (state.Kind)
            {
                case ProjectileMotionKind.Linear:
                    result.Kind = MotionKind.Flight;
                    result.Features = FlightFeatures.DriveVelocity;
                    result.Acceleration = default;
                    break;

                case ProjectileMotionKind.Accelerated:
                    result.Kind = MotionKind.Flight;
                    result.Features = FlightFeatures.DriveVelocity;
                    break;

                case ProjectileMotionKind.Gravity:
                    double remainingDelayDbl = Math.Max(0d, (double)state.GravityDelaySeconds - (double)state.ElapsedSeconds);
                    bool gravityActive = remainingDelayDbl <= 0d;
                    float remainingDelay = gravityActive ? 0f : (float)remainingDelayDbl;
                    // Reject subnormal positive delays that would collapse to 0f, and reject ANY non-zero base acceleration
                    // before delayed gravity engages (MotionSnapshot has only one Acceleration vector).
                    if (!gravityActive && (remainingDelay <= 0f || state.Acceleration.X != 0f || state.Acceleration.Y != 0f))
                        return false;

                    result.Kind = MotionKind.Flight;
                    result.Features = FlightFeatures.DriveVelocity | FlightFeatures.Gravity;
                    result.Acceleration = gravityActive
                        ? new MotionVector2(state.Acceleration.X + state.Gravity.X, state.Acceleration.Y + state.Gravity.Y)
                        : new MotionVector2(state.Gravity.X, state.Gravity.Y);
                    result.GravityOrigin = result.Position;
                    result.GravityActive = gravityActive;
                    result.GravityDelay = remainingDelay;
                    break;

                case ProjectileMotionKind.Homing:
                    // DefaultProjectileMotion.EvaluateHoming maintains constant speed without acceleration or damping.
                    result.Kind = MotionKind.Flight;
                    result.Features = FlightFeatures.DriveVelocity | (state.HasTarget ? FlightFeatures.TurnTowardPoint : FlightFeatures.None);
                    result.Acceleration = default;
                    result.LinearDamping = 0f;
                    result.Target = new MotionVector2(state.TargetPosition.X, state.TargetPosition.Y);
                    result.TurnRate = Math.Max(0f, state.TurnRateDegreesPerSecond);
                    result.TurnAge = Math.Max(0f, state.ElapsedSeconds);
                    break;

                case ProjectileMotionKind.Parabola:
                    // MotionSnapshot requires non-negative ParabolaHeight; reject negative arc heights instead of clamping to 0.
                    if (!CombatVector3.IsFiniteScalar(state.ParabolaHeight) || state.ParabolaHeight < 0f)
                        return false;
                    // Match DefaultProjectileMotion.EvaluateParabola duration fallback (> 1e-4f ? duration : 1f).
                    float resolvedParabolaDuration = state.ParabolaDuration > 1e-4f ? state.ParabolaDuration : 1f;
                    result.Kind = MotionKind.Parabola;
                    result.Features = FlightFeatures.None;
                    result.Acceleration = default;
                    result.LinearDamping = 0f;
                    result.ParabolaStart = new MotionVector2(state.ParabolaStart.X, state.ParabolaStart.Y);
                    result.ParabolaEnd = new MotionVector2(state.ParabolaEnd.X, state.ParabolaEnd.Y);
                    result.ParabolaAge = Math.Max(0f, state.ElapsedSeconds);
                    result.ParabolaDuration = resolvedParabolaDuration;
                    result.ParabolaHeight = state.ParabolaHeight;
                    break;

                case ProjectileMotionKind.FollowAnchor:
                    result.Kind = MotionKind.FollowAnchor;
                    result.Features = FlightFeatures.None;
                    result.Acceleration = default;
                    result.LinearDamping = 0f;
                    result.AnchorPosition = new MotionVector2(anchorPosition.X, anchorPosition.Y);
                    result.AnchorVelocity = new MotionVector2(anchorVelocity.X, anchorVelocity.Y);
                    result.FollowOffset = new MotionVector2(state.AnchorLocalOffset.X, state.AnchorLocalOffset.Y);
                    int facing = state.AnchorFacing < 0 ? -1 : 1;
                    result.AnchorFacing = facing;
                    result.InitialFacing = facing;
                    result.FollowAngle = angleDeg;
                    result.MirrorWithFacing = state.MirrorAnchorWithFacing;
                    break;

                default:
                    return false;
            }

            if (!result.IsValid)
                return false;

            snapshot = result;
            return true;
        }

        public static bool TryFromMotionSnapshot(in MotionSnapshot snapshot, out ProjectileMotionState state)
        {
            state = default;
            if (!snapshot.Active || !snapshot.IsValid)
                return false;

            var result = new ProjectileMotionState
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Position = new CombatVector3(snapshot.Position.X, snapshot.Position.Y, 0f),
                Velocity = new CombatVector3(snapshot.Velocity.X, snapshot.Velocity.Y, 0f),
                Acceleration = new CombatVector3(snapshot.Acceleration.X, snapshot.Acceleration.Y, 0f),
                Rotation = CombatQuaternion.FromEulerZ(snapshot.Rotation),
                Speed = snapshot.BaseSpeed,
                LinearDamping = snapshot.LinearDamping
            };

            switch (snapshot.Kind)
            {
                case MotionKind.Flight:
                    // Reject MotionSnapshot features/combinations that ProjectileMotionState cannot represent losslessly.
                    if ((snapshot.Features & FlightFeatures.SpeedCurve) != 0 || snapshot.TurnCurve.Active)
                        return false;
                    if (snapshot.TargetVelocity.X != 0f || snapshot.TargetVelocity.Y != 0f)
                        return false;

                    bool hasTurn = (snapshot.Features & FlightFeatures.TurnTowardPoint) != 0;
                    bool hasGravity = (snapshot.Features & FlightFeatures.Gravity) != 0;
                    if (hasTurn && hasGravity)
                        return false;

                    if (hasTurn)
                    {
                        if (snapshot.Acceleration.X != 0f || snapshot.Acceleration.Y != 0f || snapshot.LinearDamping > 0f)
                            return false;
                        result.Kind = ProjectileMotionKind.Homing;
                        result.HasTarget = true;
                        result.TargetPosition = new CombatVector3(snapshot.Target.X, snapshot.Target.Y, 0f);
                        result.TurnRateDegreesPerSecond = snapshot.TurnRate;
                        result.ElapsedSeconds = snapshot.TurnAge;
                    }
                    else if (hasGravity)
                    {
                        if (snapshot.GravityDistance >= 0f)
                            return false;
                        result.Kind = ProjectileMotionKind.Gravity;
                        result.Gravity = result.Acceleration;
                        result.Acceleration = CombatVector3.Zero;
                        // Preserve active gravity immediately instead of restarting an already-elapsed delay.
                        result.GravityDelaySeconds = snapshot.GravityActive ? 0f : Math.Max(0f, snapshot.GravityDelay);
                        result.ElapsedSeconds = 0f;
                    }
                    else if (result.Acceleration.X != 0f || result.Acceleration.Y != 0f)
                    {
                        result.Kind = ProjectileMotionKind.Accelerated;
                    }
                    else
                    {
                        result.Kind = ProjectileMotionKind.Linear;
                    }
                    break;

                case MotionKind.Parabola:
                    // DefaultProjectileMotion.EvaluateParabola falls back to 1s when ParabolaDuration <= 1e-4f;
                    // reject smaller positive durations instead of silently altering trajectory length.
                    if (snapshot.ParabolaDuration <= 1e-4f)
                        return false;
                    result.Kind = ProjectileMotionKind.Parabola;
                    result.ParabolaStart = new CombatVector3(snapshot.ParabolaStart.X, snapshot.ParabolaStart.Y, 0f);
                    result.ParabolaEnd = new CombatVector3(snapshot.ParabolaEnd.X, snapshot.ParabolaEnd.Y, 0f);
                    result.ParabolaDuration = snapshot.ParabolaDuration;
                    result.ParabolaHeight = snapshot.ParabolaHeight;
                    result.ElapsedSeconds = snapshot.ParabolaAge;
                    break;

                case MotionKind.FollowAnchor:
                    result.Kind = ProjectileMotionKind.FollowAnchor;
                    result.AnchorLocalOffset = new CombatVector3(snapshot.FollowOffset.X, snapshot.FollowOffset.Y, 0f);
                    result.AnchorFacing = snapshot.AnchorFacing < 0 ? -1 : 1;
                    result.MirrorAnchorWithFacing = snapshot.MirrorWithFacing;
                    break;

                default:
                    return false;
            }

            state = result;
            return true;
        }

        private static float ExtractPlanarZDegrees(in CombatQuaternion q)
        {
            if (!q.IsFinite) return 0f;
            CombatQuaternion n = q.Normalized;
            double siny = 2d * (n.W * n.Z + n.X * n.Y);
            double cosy = 1d - 2d * (n.Y * n.Y + n.Z * n.Z);
            return (float)(Math.Atan2(siny, cosy) * (180d / Math.PI));
        }
    }
}
