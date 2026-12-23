using System;
using System.Threading;

namespace ZeroEngine.Combat.Core
{
    public enum CombatSpaceMode : byte
    {
        Planar2D = 0,
        Spatial3D = 1
    }

    public enum CombatArmorLevel : byte
    {
        None = 0,
        Tier1 = 1,
        Tier2 = 2,
        Tier3 = 3,
        Unstoppable = 4
    }

    /// <summary>
    /// Wire-friendly and Unity-serializable actor identity value (plain fields for lossless Unity/binary round-trip).
    /// </summary>
    [Serializable]
    public struct CombatActorId : IEquatable<CombatActorId>
    {
        public static readonly CombatActorId None = new(0ul);

        public ulong Value;
        public bool IsValid => Value != 0ul;

        public CombatActorId(ulong value)
        {
            Value = value;
        }

        public bool Equals(CombatActorId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is CombatActorId other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString();
        public static bool operator ==(CombatActorId left, CombatActorId right) => left.Value == right.Value;
        public static bool operator !=(CombatActorId left, CombatActorId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Wire-friendly and Unity-serializable combat feedback identity allocated exclusively by
    /// <see cref="CombatFeedbackIdGenerator"/> so pulse identities remain strictly unique and positive.
    /// </summary>
    [Serializable]
    public struct CombatFeedbackId : IEquatable<CombatFeedbackId>
    {
        public long AttackId;
        public long PulseId;
        public bool IsContinuous;
        public long ContactSequence;

        public bool IsValid => AttackId > 0 && PulseId > 0;

        public CombatFeedbackId(long attackId, long pulseId, bool isContinuous = false, long contactSequence = 0)
        {
            AttackId = attackId;
            PulseId = pulseId;
            IsContinuous = isContinuous;
            ContactSequence = contactSequence;
        }

        public bool Equals(CombatFeedbackId other) =>
            AttackId == other.AttackId &&
            PulseId == other.PulseId &&
            IsContinuous == other.IsContinuous &&
            ContactSequence == other.ContactSequence;

        public override bool Equals(object obj) => obj is CombatFeedbackId other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = AttackId.GetHashCode();
                hash = (hash * 397) ^ PulseId.GetHashCode();
                hash = (hash * 397) ^ IsContinuous.GetHashCode();
                hash = (hash * 397) ^ ContactSequence.GetHashCode();
                return hash;
            }
        }

        public static bool operator ==(CombatFeedbackId left, CombatFeedbackId right) => left.Equals(right);
        public static bool operator !=(CombatFeedbackId left, CombatFeedbackId right) => !left.Equals(right);
    }

    /// <summary>
    /// Instance-owned deterministic generator for <see cref="CombatFeedbackId"/> values
    /// (wraps positive IDs safely at <see cref="long.MaxValue"/>).
    /// Inject a single shared instance per combat world for strictly sequential deterministic IDs;
    /// standalone kernels that omit an explicit generator allocate non-overlapping 2^20-wide blocks
    /// via <see cref="AllocateUniqueBlockSeed"/> so collisions are mathematically impossible.
    /// </summary>
    public sealed class CombatFeedbackIdGenerator
    {
        private sealed class BlockSequence
        {
            private long nextBlock;

            public long Allocate()
            {
                while (true)
                {
                    long current = Volatile.Read(ref nextBlock);
                    // Wrap cleanly within 42-bit positive block space [1, 2^42 - 1].
                    long next = current >= 0x3FFFFFFFFFFL || current < 0L ? 1L : current + 1L;
                    if (Interlocked.CompareExchange(ref nextBlock, next, current) == current)
                        return next << 20;
                }
            }
        }

        private const long BlockSpan = 1L << 20;
        private static readonly BlockSequence StandaloneBlocks = new();

        private long nextAttackId;
        private long nextPulseId;
        private long attackBlockLimit;
        private long pulseBlockLimit;
        private bool autoRefillBlocks;

        public CombatFeedbackId CreateAttack(bool isContinuous = false) =>
            new(NextAttackId(), NextPulseId(), isContinuous, 0);

        public CombatFeedbackId NextPulse(CombatFeedbackId current, long contactSequence = 0)
        {
            if (current.AttackId <= 0)
                return CreateAttack(current.IsContinuous);

            long nextPulse = NextPulseId();
            if (nextPulse == current.PulseId)
                nextPulse = NextPulseId();
            return new CombatFeedbackId(current.AttackId, nextPulse, current.IsContinuous, contactSequence);
        }

        public void Reset(long attackSeed = 0, long pulseSeed = 0)
        {
            autoRefillBlocks = false;
            attackBlockLimit = 0L;
            pulseBlockLimit = 0L;
            long safeAttack = attackSeed < 0 ? 0 : attackSeed;
            long safePulse = pulseSeed < 0 ? 0 : pulseSeed;
            Interlocked.Exchange(ref nextAttackId, safeAttack);
            Interlocked.Exchange(ref nextPulseId, safePulse);
        }

        /// <summary>
        /// Resets this generator to a fresh process-unique 2^20-wide block and automatically allocates
        /// a new disjoint block if the counter ever reaches the block ceiling (preventing cross-block overflow).
        /// </summary>
        public void ResetToUniqueBlock()
        {
            long attackBlock = StandaloneBlocks.Allocate();
            long pulseBlock = StandaloneBlocks.Allocate();
            autoRefillBlocks = true;
            Interlocked.Exchange(ref attackBlockLimit, attackBlock + BlockSpan - 1L);
            Interlocked.Exchange(ref pulseBlockLimit, pulseBlock + BlockSpan - 1L);
            Interlocked.Exchange(ref nextAttackId, attackBlock);
            Interlocked.Exchange(ref nextPulseId, pulseBlock);
        }

        /// <summary>
        /// Allocates a strictly unique 2^20-wide positive ID block seed for standalone domains.
        /// </summary>
        public static long AllocateUniqueBlockSeed() => StandaloneBlocks.Allocate();

        private long NextAttackId() =>
            autoRefillBlocks
                ? NextBlockBounded(ref nextAttackId, ref attackBlockLimit)
                : NextPositive(ref nextAttackId);

        private long NextPulseId() =>
            autoRefillBlocks
                ? NextBlockBounded(ref nextPulseId, ref pulseBlockLimit)
                : NextPositive(ref nextPulseId);

        private static long NextBlockBounded(ref long counter, ref long limit)
        {
            while (true)
            {
                long current = Volatile.Read(ref counter);
                long currentLimit = Volatile.Read(ref limit);
                if (current >= currentLimit)
                {
                    long freshBase = StandaloneBlocks.Allocate();
                    long freshLimit = freshBase + BlockSpan - 1L;
                    if (Interlocked.CompareExchange(ref limit, freshLimit, currentLimit) == currentLimit)
                    {
                        Interlocked.Exchange(ref counter, freshBase);
                    }
                    continue;
                }
                long next = current + 1L;
                if (Interlocked.CompareExchange(ref counter, next, current) == current)
                    return next;
            }
        }

        /// <summary>
        /// Ensures subsequent IDs generated by this instance will never collide with an externally supplied
        /// <paramref name="externalId"/> (e.g. a feedback ID originating from another generator or network peer).
        /// </summary>
        public void AdvancePast(CombatFeedbackId externalId)
        {
            if (externalId.AttackId > 0)
                RaiseAtLeast(ref nextAttackId, externalId.AttackId);
            if (externalId.PulseId > 0)
                RaiseAtLeast(ref nextPulseId, externalId.PulseId);
        }

        private static void RaiseAtLeast(ref long counter, long minimum)
        {
            while (true)
            {
                long current = Volatile.Read(ref counter);
                if (current >= minimum) return;
                if (Interlocked.CompareExchange(ref counter, minimum, current) == current)
                    return;
            }
        }

        private static long NextPositive(ref long counter)
        {
            while (true)
            {
                long current = Volatile.Read(ref counter);
                long next = current >= long.MaxValue || current < 0 ? 1L : current + 1L;
                if (Interlocked.CompareExchange(ref counter, next, current) == current)
                    return next;
            }
        }
    }

    [Serializable]
    public struct CombatVector3 : IEquatable<CombatVector3>
    {
        public static readonly CombatVector3 Zero = new(0f, 0f, 0f);
        public static readonly CombatVector3 Right = new(1f, 0f, 0f);
        public static readonly CombatVector3 Up = new(0f, 1f, 0f);
        public static readonly CombatVector3 Forward = new(0f, 0f, 1f);

        public float X;
        public float Y;
        public float Z;

        public CombatVector3(float x, float y, float z = 0f)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public bool IsFinite => IsFiniteScalar(X) && IsFiniteScalar(Y) && IsFiniteScalar(Z);
        public float SqrMagnitude => X * X + Y * Y + Z * Z;
        public float Magnitude => (float)Math.Sqrt(SqrMagnitude);

        public CombatVector3 Normalized
        {
            get
            {
                float mag = Magnitude;
                return mag > 1e-6f ? new CombatVector3(X / mag, Y / mag, Z / mag) : Zero;
            }
        }

        public CombatVector3 ProjectPlanar2D() => new(X, Y, 0f);
        public CombatVector3 ProjectHorizontal(CombatSpaceMode mode) =>
            mode == CombatSpaceMode.Planar2D ? new CombatVector3(X, 0f, 0f) : new CombatVector3(X, 0f, Z);

        public static float Dot(CombatVector3 a, CombatVector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static CombatVector3 Cross(CombatVector3 a, CombatVector3 b) => new(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);

        public static float Distance(CombatVector3 a, CombatVector3 b) => (a - b).Magnitude;

        public static CombatVector3 LerpUnclamped(CombatVector3 a, CombatVector3 b, float t) =>
            new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        public static CombatVector3 Lerp(CombatVector3 a, CombatVector3 b, float t)
        {
            if (t < 0f) t = 0f;
            else if (t > 1f) t = 1f;
            return new CombatVector3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        }

        public static bool IsFiniteScalar(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public static bool IsFiniteScalar(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        public static CombatVector3 operator +(CombatVector3 a, CombatVector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static CombatVector3 operator -(CombatVector3 a, CombatVector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static CombatVector3 operator -(CombatVector3 a) => new(-a.X, -a.Y, -a.Z);
        public static CombatVector3 operator *(CombatVector3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
        public static CombatVector3 operator *(float s, CombatVector3 a) => new(a.X * s, a.Y * s, a.Z * s);

        public bool Equals(CombatVector3 other) =>
            X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

        public override bool Equals(object obj) => obj is CombatVector3 other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X.GetHashCode();
                hash = (hash * 397) ^ Y.GetHashCode();
                hash = (hash * 397) ^ Z.GetHashCode();
                return hash;
            }
        }

        public override string ToString() => $"({X:F3}, {Y:F3}, {Z:F3})";
        public static bool operator ==(CombatVector3 left, CombatVector3 right) => left.Equals(right);
        public static bool operator !=(CombatVector3 left, CombatVector3 right) => !left.Equals(right);
    }

    [Serializable]
    public struct CombatQuaternion : IEquatable<CombatQuaternion>
    {
        public static readonly CombatQuaternion Identity = new(0f, 0f, 0f, 1f);

        public float X;
        public float Y;
        public float Z;
        public float W;

        public CombatQuaternion(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public bool IsFinite =>
            CombatVector3.IsFiniteScalar(X) &&
            CombatVector3.IsFiniteScalar(Y) &&
            CombatVector3.IsFiniteScalar(Z) &&
            CombatVector3.IsFiniteScalar(W);

        public float SqrMagnitude => X * X + Y * Y + Z * Z + W * W;

        public bool IsUnitLength(float tolerance = 0.01f) =>
            IsFinite && Math.Abs(SqrMagnitude - 1f) <= tolerance;

        /// <summary>
        /// True when this quaternion is unit-length and represents a pure planar Z-axis rotation (XY plane).
        /// </summary>
        public bool IsPlanarZRotation(float tolerance = 0.01f) =>
            IsUnitLength(tolerance) && Math.Abs(X) <= tolerance && Math.Abs(Y) <= tolerance;

        public CombatQuaternion Normalized
        {
            get
            {
                float mag = (float)Math.Sqrt(SqrMagnitude);
                return mag > 1e-6f ? new CombatQuaternion(X / mag, Y / mag, Z / mag, W / mag) : Identity;
            }
        }

        public static CombatQuaternion FromEulerZ(float degrees)
        {
            if (!CombatVector3.IsFiniteScalar(degrees)) return Identity;
            double halfRad = degrees * (Math.PI / 360d);
            return new CombatQuaternion(0f, 0f, (float)Math.Sin(halfRad), (float)Math.Cos(halfRad));
        }

        public static CombatQuaternion FromAngleAxis(float degrees, CombatVector3 axis)
        {
            if (!CombatVector3.IsFiniteScalar(degrees) || !axis.IsFinite) return Identity;
            var n = axis.Normalized;
            if (n.SqrMagnitude <= 1e-8f) return Identity;
            double halfRad = degrees * (Math.PI / 360d);
            float s = (float)Math.Sin(halfRad);
            return new CombatQuaternion(n.X * s, n.Y * s, n.Z * s, (float)Math.Cos(halfRad));
        }

        public CombatVector3 Rotate(CombatVector3 v)
        {
            CombatQuaternion q = Normalized;
            var u = new CombatVector3(q.X, q.Y, q.Z);
            var t = 2f * CombatVector3.Cross(u, v);
            return v + (q.W * t) + CombatVector3.Cross(u, t);
        }

        public static CombatQuaternion Multiply(CombatQuaternion a, CombatQuaternion b) => new(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

        public static CombatQuaternion Slerp(CombatQuaternion a, CombatQuaternion b, float t)
        {
            if (t <= 0f) return a.Normalized;
            if (t >= 1f) return b.Normalized;
            a = a.Normalized;
            b = b.Normalized;
            float dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
            if (dot < 0f)
            {
                dot = -dot;
                b = new CombatQuaternion(-b.X, -b.Y, -b.Z, -b.W);
            }
            if (dot > 0.9995f)
            {
                return new CombatQuaternion(
                    a.X + (b.X - a.X) * t,
                    a.Y + (b.Y - a.Y) * t,
                    a.Z + (b.Z - a.Z) * t,
                    a.W + (b.W - a.W) * t).Normalized;
            }
            double theta0 = Math.Acos(Math.Min(1d, Math.Max(-1d, dot)));
            double theta = theta0 * t;
            double sinTheta = Math.Sin(theta);
            double sinTheta0 = Math.Sin(theta0);
            float s0 = (float)(Math.Cos(theta) - dot * sinTheta / sinTheta0);
            float s1 = (float)(sinTheta / sinTheta0);
            return new CombatQuaternion(
                a.X * s0 + b.X * s1,
                a.Y * s0 + b.Y * s1,
                a.Z * s0 + b.Z * s1,
                a.W * s0 + b.W * s1).Normalized;
        }

        public bool Equals(CombatQuaternion other) =>
            X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W);

        public override bool Equals(object obj) => obj is CombatQuaternion other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X.GetHashCode();
                hash = (hash * 397) ^ Y.GetHashCode();
                hash = (hash * 397) ^ Z.GetHashCode();
                hash = (hash * 397) ^ W.GetHashCode();
                return hash;
            }
        }

        public static bool operator ==(CombatQuaternion left, CombatQuaternion right) => left.Equals(right);
        public static bool operator !=(CombatQuaternion left, CombatQuaternion right) => !left.Equals(right);
    }
}
