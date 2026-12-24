using System;

namespace ZeroEngine.Actor
{
    public enum PhysicsSpaceMode : byte
    {
        Planar2D = 0,
        Spatial3D = 1
    }

    [Flags]
    public enum ActorMotionFlags : byte
    {
        None = 0,
        Grounded = 1 << 0,
        OwnsGravity = 1 << 1,
        GravityLocked = 1 << 2,
        ActivitySuspended = 1 << 3,
        StaticBody = 1 << 4,
        VelocityOverridden = 1 << 5,
        HorizontalVelocityOverridden = 1 << 6,
        PlatformCarryDetached = 1 << 7
    }

    /// <summary>
    /// Pure C# dimension-agnostic 3D vector shared across 2D/3D actor motors, sensors, and snapshots.
    /// </summary>
    [Serializable]
    public struct ActorVector3 : IEquatable<ActorVector3>
    {
        public float X;
        public float Y;
        public float Z;

        public ActorVector3(float x, float y, float z = 0f)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static ActorVector3 Zero => default;
        public static ActorVector3 Right => new(1f, 0f, 0f);
        public static ActorVector3 Up => new(0f, 1f, 0f);
        public static ActorVector3 Forward => new(0f, 0f, 1f);

        public float SqrMagnitude => X * X + Y * Y + Z * Z;
        public float Magnitude => (float)Math.Sqrt(SqrMagnitude);
        public bool IsFinite => IsFiniteScalar(X) && IsFiniteScalar(Y) && IsFiniteScalar(Z);

        public ActorVector3 Normalized
        {
            get
            {
                float mag = Magnitude;
                return mag > 1e-6f ? new ActorVector3(X / mag, Y / mag, Z / mag) : Zero;
            }
        }

        public static bool IsFiniteScalar(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        public static float Dot(ActorVector3 a, ActorVector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static ActorVector3 Cross(ActorVector3 a, ActorVector3 b) => new(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);

        public static ActorVector3 Lerp(ActorVector3 a, ActorVector3 b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return new ActorVector3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        }

        public static ActorVector3 operator +(ActorVector3 a, ActorVector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static ActorVector3 operator -(ActorVector3 a, ActorVector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static ActorVector3 operator -(ActorVector3 v) => new(-v.X, -v.Y, -v.Z);
        public static ActorVector3 operator *(ActorVector3 v, float s) => new(v.X * s, v.Y * s, v.Z * s);
        public static ActorVector3 operator *(float s, ActorVector3 v) => new(v.X * s, v.Y * s, v.Z * s);
        public static ActorVector3 operator /(ActorVector3 v, float s) => new(v.X / s, v.Y / s, v.Z / s);

        public bool Equals(ActorVector3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object obj) => obj is ActorVector3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public static bool operator ==(ActorVector3 left, ActorVector3 right) => left.Equals(right);
        public static bool operator !=(ActorVector3 left, ActorVector3 right) => !left.Equals(right);
        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
    }

    /// <summary>
    /// Authority view decoupled from any network SDK. Singleplayer uses <see cref="LocalActorAuthority.Instance"/>.
    /// </summary>
    public interface IActorAuthority
    {
        ulong NetworkActorId { get; }
        bool IsAuthoritative { get; }
        bool IsOwner { get; }
        bool IsProxy { get; }
    }

    /// <summary>
    /// Zero-allocation local singleplayer authority implementation.
    /// </summary>
    public sealed class LocalActorAuthority : IActorAuthority
    {
        public static LocalActorAuthority Instance { get; } = new();

        private LocalActorAuthority() { }

        public ulong NetworkActorId => 0UL;
        public bool IsAuthoritative => true;
        public bool IsOwner => true;
        public bool IsProxy => false;
    }

    /// <summary>
    /// Deterministic transport-neutral motion snapshot for both 2D and 3D actors.
    /// </summary>
    [Serializable]
    public struct ActorMotionSnapshot : IEquatable<ActorMotionSnapshot>
    {
        public uint Tick;
        public uint Epoch;
        public PhysicsSpaceMode SpaceMode;
        public ActorVector3 Position;
        public ActorVector3 Velocity;
        public ActorVector3 FacingForward;
        public float UnscaledGravityScale;
        public float LocalTimeScale;
        public ActorMotionFlags Flags;

        public bool IsGrounded => (Flags & ActorMotionFlags.Grounded) != 0;
        public bool OwnsGravity => (Flags & ActorMotionFlags.OwnsGravity) != 0;
        public bool IsGravityLocked => (Flags & ActorMotionFlags.GravityLocked) != 0;
        public bool IsActivitySuspended => (Flags & ActorMotionFlags.ActivitySuspended) != 0;
        public bool IsStaticBody => (Flags & ActorMotionFlags.StaticBody) != 0;
        public bool IsPlatformCarryDetached => (Flags & ActorMotionFlags.PlatformCarryDetached) != 0;

        public bool IsValid =>
            (SpaceMode == PhysicsSpaceMode.Planar2D || SpaceMode == PhysicsSpaceMode.Spatial3D) &&
            Position.IsFinite &&
            Velocity.IsFinite &&
            FacingForward.IsFinite &&
            ActorVector3.IsFiniteScalar(UnscaledGravityScale) &&
            ActorVector3.IsFiniteScalar(LocalTimeScale) &&
            LocalTimeScale >= 0f;

        public bool Equals(ActorMotionSnapshot other) =>
            Tick == other.Tick &&
            Epoch == other.Epoch &&
            SpaceMode == other.SpaceMode &&
            Position == other.Position &&
            Velocity == other.Velocity &&
            FacingForward == other.FacingForward &&
            UnscaledGravityScale.Equals(other.UnscaledGravityScale) &&
            LocalTimeScale.Equals(other.LocalTimeScale) &&
            Flags == other.Flags;

        public override bool Equals(object obj) => obj is ActorMotionSnapshot other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Tick, Epoch, SpaceMode, Position, Velocity, Flags);
    }

    public enum ActorReconcileMode : byte
    {
        None = 0,
        SoftSmooth = 1,
        HardSnap = 2
    }

    public readonly struct ActorReconcileDecision
    {
        public ActorReconcileDecision(ActorReconcileMode mode, float positionError, ActorVector3 positionDelta, float velocityError)
        {
            Mode = mode;
            PositionError = positionError;
            PositionDelta = positionDelta;
            VelocityError = velocityError;
        }

        public ActorReconcileMode Mode { get; }
        public float PositionError { get; }
        public ActorVector3 PositionDelta { get; }
        public float VelocityError { get; }
        public bool RequiresCorrection => Mode != ActorReconcileMode.None;
    }

    /// <summary>
    /// Policy governing when owner prediction ignores micro-jitter, smoothly absorbs error into visual offset,
    /// or hard-snaps on large divergence / teleports / epoch transitions.
    /// </summary>
    [Serializable]
    public struct ActorReconcilePolicy
    {
        public float IgnorePositionError;
        public float HardSnapPositionError;
        public float VelocityErrorThreshold;
        public float VisualSmoothDecayRate;

        public static ActorReconcilePolicy Default => new()
        {
            IgnorePositionError = 0.03f,
            HardSnapPositionError = 1.5f,
            VelocityErrorThreshold = 0.5f,
            VisualSmoothDecayRate = 18f
        };

        public ActorReconcileDecision Evaluate(
            ActorVector3 predictedPosition,
            ActorVector3 predictedVelocity,
            ActorVector3 authoritativePosition,
            ActorVector3 authoritativeVelocity,
            bool forceHardSnap = false)
        {
            if (!predictedPosition.IsFinite || !authoritativePosition.IsFinite)
                return new ActorReconcileDecision(ActorReconcileMode.HardSnap, float.PositiveInfinity, ActorVector3.Zero, 0f);

            ActorVector3 delta = authoritativePosition - predictedPosition;
            float posError = delta.Magnitude;
            float velError = predictedVelocity.IsFinite && authoritativeVelocity.IsFinite
                ? (authoritativeVelocity - predictedVelocity).Magnitude
                : 0f;

            if (forceHardSnap)
                return new ActorReconcileDecision(ActorReconcileMode.HardSnap, posError, delta, velError);

            float hardThreshold = ActorVector3.IsFiniteScalar(HardSnapPositionError) && HardSnapPositionError > 0f
                ? HardSnapPositionError
                : 1.5f;
            float ignoreThreshold = ActorVector3.IsFiniteScalar(IgnorePositionError) && IgnorePositionError >= 0f
                ? Math.Min(IgnorePositionError, hardThreshold)
                : 0.03f;
            float velThreshold = ActorVector3.IsFiniteScalar(VelocityErrorThreshold) && VelocityErrorThreshold >= 0f
                ? VelocityErrorThreshold
                : 0.5f;

            if (posError >= hardThreshold)
                return new ActorReconcileDecision(ActorReconcileMode.HardSnap, posError, delta, velError);

            if (posError <= ignoreThreshold && velError <= velThreshold)
                return new ActorReconcileDecision(ActorReconcileMode.None, posError, delta, velError);

            return new ActorReconcileDecision(ActorReconcileMode.SoftSmooth, posError, delta, velError);
        }
    }
}
