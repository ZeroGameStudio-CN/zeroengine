using System;
using System.Collections.Generic;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Projectiles
{
    public enum ProjectileMotionKind : byte
    {
        Linear = 0,
        Accelerated = 1,
        Gravity = 2,
        Parabola = 3,
        Homing = 4,
        FollowAnchor = 5,
        Custom = 6
    }

    public enum ProjectileParryBehavior : byte
    {
        Destroy = 0,
        Reflect = 1,
        Survive = 2,
        Unparryable = 3
    }

    public enum ProjectileTerminalReason : byte
    {
        None = 0,
        LifetimeExpired = 1,
        HitTargetLimit = 2,
        HitTerrain = 3,
        ParriedDestroyed = 4,
        Cancelled = 5
    }

    /// <summary>
    /// Engine-neutral 2D/3D projectile kinematic state evaluated deterministically per fixed step.
    /// </summary>
    [Serializable]
    public struct ProjectileMotionState
    {
        public CombatSpaceMode SpaceMode;
        public ProjectileMotionKind Kind;
        public CombatVector3 Position;
        public CombatVector3 Velocity;
        public CombatVector3 Acceleration;
        public CombatQuaternion Rotation;
        public float Speed;
        public float MaxSpeed;
        public float LinearDamping;
        public float TurnRateDegreesPerSecond;
        public CombatVector3 Gravity;
        public float GravityDelaySeconds;
        public float ElapsedSeconds;
        public CombatVector3 ParabolaStart;
        public CombatVector3 ParabolaEnd;
        public float ParabolaDuration;
        public float ParabolaHeight;
        public CombatVector3 AnchorLocalOffset;
        public bool MirrorAnchorWithFacing;
        public int AnchorFacing;
        public bool HasTarget;
        public CombatVector3 TargetPosition;

        public static ProjectileMotionState CreateLinear(
            CombatSpaceMode spaceMode,
            in CombatVector3 position,
            in CombatVector3 velocity) => new()
        {
            SpaceMode = spaceMode,
            Kind = ProjectileMotionKind.Linear,
            Position = spaceMode == CombatSpaceMode.Planar2D ? position.ProjectPlanar2D() : position,
            Velocity = spaceMode == CombatSpaceMode.Planar2D ? velocity.ProjectPlanar2D() : velocity,
            Rotation = ComputeFacingRotation(spaceMode, velocity),
            Speed = velocity.Magnitude
        };

        public static CombatQuaternion ComputeFacingRotation(CombatSpaceMode mode, in CombatVector3 velocity)
        {
            if (!velocity.IsFinite || velocity.SqrMagnitude <= 1e-8f)
                return CombatQuaternion.Identity;
            if (mode == CombatSpaceMode.Planar2D)
            {
                float angle = (float)(Math.Atan2(velocity.Y, velocity.X) * (180d / Math.PI));
                return CombatQuaternion.FromEulerZ(angle);
            }

            // 3D: rotate +X forward basis toward velocity direction
            CombatVector3 dir = velocity.Normalized;
            CombatVector3 right = CombatVector3.Right;
            float dot = CombatVector3.Dot(right, dir);
            if (dot > 0.9999f) return CombatQuaternion.Identity;
            if (dot < -0.9999f) return CombatQuaternion.FromAngleAxis(180f, CombatVector3.Up);
            CombatVector3 axis = CombatVector3.Cross(right, dir).Normalized;
            float deg = (float)(Math.Acos(Math.Max(-1d, Math.Min(1d, dot))) * (180d / Math.PI));
            return CombatQuaternion.FromAngleAxis(deg, axis);
        }
    }

    public readonly struct ProjectileMotionStepResult
    {
        public readonly CombatVector3 NextPosition;
        public readonly CombatVector3 NextVelocity;
        public readonly CombatQuaternion NextRotation;
        public readonly bool ReachedEndpoint;

        public ProjectileMotionStepResult(
            CombatVector3 nextPosition,
            CombatVector3 nextVelocity,
            CombatQuaternion nextRotation,
            bool reachedEndpoint = false)
        {
            NextPosition = nextPosition;
            NextVelocity = nextVelocity;
            NextRotation = nextRotation;
            ReachedEndpoint = reachedEndpoint;
        }
    }

    /// <summary>
    /// Pluggable pure C# motion strategy for custom trajectories.
    /// </summary>
    public interface IProjectileMotion
    {
        ProjectileMotionStepResult Evaluate(
            in ProjectileMotionState state,
            float dt,
            bool hasLiveAnchor,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot);
    }

    public struct ProjectileSweepRequest
    {
        public CombatSpaceMode SpaceMode;
        public CombatVector3 Start;
        public CombatVector3 End;
        public CombatVector3 Direction;
        public float Distance;
        public float Radius;
        public CombatVector3 HalfExtents;
        public CombatQuaternion Rotation;
        public CombatActorLifetime OwnerLifetime;
    }

    public struct ProjectileSweepHit
    {
        public bool IsTerrain;
        public bool IsParryWindow;
        public CombatActorLifetime Target;
        public CombatActorLifetime TargetOwner;
        public int TargetTeamId;
        public CombatParryKind DefenderParryKind;
        public CombatVector3 Point;
        public CombatVector3 Normal;
        public float Fraction;
    }

    /// <summary>
    /// Physics-engine-neutral swept collision query port implemented by <c>ProjectileDriver2D</c>, <c>ProjectileDriver3D</c>, or test doubles.
    /// </summary>
    public interface IProjectileQuery
    {
        void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results);
    }

    public struct ProjectileSpec
    {
        public uint ProjectileId;
        public uint Generation;
        public CombatSpaceMode SpaceMode;
        public AttackAttribution Attribution;
        public ProjectileParryBehavior ParryBehavior;
        public float MaxLifetimeSeconds;
        public int MaxPierceCount;
        public int MaxBounceCount;
        public float BounceRestitution;
        public float ReflectedSpeedMultiplier;
        public bool IsContinuous;
        public float ContinuousInterval;
        public float Radius;
        public CombatVector3 HalfExtents;
        public ProjectileMotionState InitialMotion;
        public ulong EmitterId;
        public string VisualRecipe;

        public static ProjectileSpec CreateStandard(
            uint projectileId,
            CombatSpaceMode spaceMode,
            AttackAttribution attribution,
            in CombatVector3 origin,
            in CombatVector3 velocity,
            float maxLifetimeSeconds = 5f,
            float radius = 0.25f,
            ProjectileParryBehavior parryBehavior = ProjectileParryBehavior.Reflect) => new()
        {
            ProjectileId = projectileId,
            Generation = 1u,
            SpaceMode = spaceMode,
            Attribution = attribution,
            ParryBehavior = parryBehavior,
            MaxLifetimeSeconds = maxLifetimeSeconds,
            MaxPierceCount = 0,
            MaxBounceCount = 0,
            BounceRestitution = 1f,
            ReflectedSpeedMultiplier = 1f,
            IsContinuous = false,
            ContinuousInterval = 0.2f,
            Radius = radius,
            InitialMotion = ProjectileMotionState.CreateLinear(spaceMode, origin, velocity)
        };
    }

    public readonly struct ProjectileHitEvent
    {
        public readonly uint ProjectileId;
        public readonly uint Generation;
        public readonly AttackAttribution Attribution;
        public readonly AttackGeometry Geometry;
        public readonly AttackIdentity Identity;
        public readonly CombatActorLifetime Target;
        public readonly CombatFeedbackId FeedbackId;

        public ProjectileHitEvent(
            uint projectileId,
            uint generation,
            AttackAttribution attribution,
            AttackGeometry geometry,
            AttackIdentity identity,
            CombatActorLifetime target,
            CombatFeedbackId feedbackId)
        {
            ProjectileId = projectileId;
            Generation = generation;
            Attribution = attribution;
            Geometry = geometry;
            Identity = identity;
            Target = target;
            FeedbackId = feedbackId;
        }
    }

    public readonly struct ProjectileParryEvent
    {
        public readonly uint ProjectileId;
        public readonly uint Generation;
        public readonly CombatActorLifetime Defender;
        public readonly CombatActorLifetime PreviousAttacker;
        public readonly CombatParryKind DefenderParryKind;
        public readonly ProjectileParryBehavior BehaviorApplied;
        public readonly CombatVector3 ContactPoint;
        public readonly CombatVector3 ReflectedVelocity;

        public ProjectileParryEvent(
            uint projectileId,
            uint generation,
            CombatActorLifetime defender,
            CombatActorLifetime previousAttacker,
            CombatParryKind defenderParryKind,
            ProjectileParryBehavior behaviorApplied,
            CombatVector3 contactPoint,
            CombatVector3 reflectedVelocity)
        {
            ProjectileId = projectileId;
            Generation = generation;
            Defender = defender;
            PreviousAttacker = previousAttacker;
            DefenderParryKind = defenderParryKind;
            BehaviorApplied = behaviorApplied;
            ContactPoint = contactPoint;
            ReflectedVelocity = reflectedVelocity;
        }
    }

    public readonly struct ProjectileBounceEvent
    {
        public readonly uint ProjectileId;
        public readonly uint Generation;
        public readonly CombatVector3 Point;
        public readonly CombatVector3 Normal;
        public readonly CombatVector3 NewVelocity;
        public readonly int RemainingBounces;

        public ProjectileBounceEvent(
            uint projectileId,
            uint generation,
            CombatVector3 point,
            CombatVector3 normal,
            CombatVector3 newVelocity,
            int remainingBounces)
        {
            ProjectileId = projectileId;
            Generation = generation;
            Point = point;
            Normal = normal;
            NewVelocity = newVelocity;
            RemainingBounces = remainingBounces;
        }
    }

    [Serializable]
    public struct ProjectileStateSnapshot
    {
        public uint Epoch;
        public uint Revision;
        public uint ProjectileId;
        public uint Generation;
        public uint SampleTick;
        public CombatSpaceMode SpaceMode;
        public AttackAttribution Attribution;
        public ProjectileMotionState Motion;
        public bool IsAlive;
        public ProjectileTerminalReason TerminalReason;
        public int PiercesRemaining;
        public int BouncesRemaining;
        public string VisualRecipe;
    }
}
