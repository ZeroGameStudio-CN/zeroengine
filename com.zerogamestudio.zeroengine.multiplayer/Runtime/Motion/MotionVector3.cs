using System;

namespace ZeroEngine.Multiplayer.Motion
{
    /// <summary>Transport-neutral 3D world-space vector. No engine or physics object is retained.</summary>
    public struct MotionVector3 : IEquatable<MotionVector3>
    {
        public float X, Y, Z;

        public MotionVector3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static MotionVector3 Zero => default;
        public static MotionVector3 Up => new(0f, 1f, 0f);
        public static MotionVector3 Forward => new(0f, 0f, 1f);

        public float LengthSquared => X * X + Y * Y + Z * Z;
        public float Length => (float)Math.Sqrt(LengthSquared);
        public bool IsFinite => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);

        public MotionVector3 Normalized
        {
            get
            {
                float len = Length;
                return len > 1e-6f ? new MotionVector3(X / len, Y / len, Z / len) : Zero;
            }
        }

        public static float Dot(MotionVector3 a, MotionVector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static MotionVector3 Lerp(MotionVector3 a, MotionVector3 b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return new MotionVector3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        }

        public static MotionVector3 operator +(MotionVector3 a, MotionVector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static MotionVector3 operator -(MotionVector3 a, MotionVector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static MotionVector3 operator *(MotionVector3 a, float b) => new(a.X * b, a.Y * b, a.Z * b);
        public static MotionVector3 operator /(MotionVector3 a, float b) => new(a.X / b, a.Y / b, a.Z / b);

        public bool Equals(MotionVector3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object obj) => obj is MotionVector3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public static bool operator ==(MotionVector3 left, MotionVector3 right) => left.Equals(right);
        public static bool operator !=(MotionVector3 left, MotionVector3 right) => !left.Equals(right);
    }
}
