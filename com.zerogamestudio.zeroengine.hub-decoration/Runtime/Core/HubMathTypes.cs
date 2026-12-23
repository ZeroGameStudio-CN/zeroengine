using System;

namespace ZeroEngine.HubDecoration
{
    /// <summary>
    /// Engine-independent 3D vector value used across Core placement, bounds, and sync snapshots.
    /// </summary>
    public readonly struct HubVec3 : IEquatable<HubVec3>
    {
        public static readonly HubVec3 Zero = new HubVec3(0f, 0f, 0f);
        public static readonly HubVec3 One = new HubVec3(1f, 1f, 1f);

        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        public HubVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public bool IsFinite => IsFiniteFloat(X) && IsFiniteFloat(Y) && IsFiniteFloat(Z);
        public float SqrMagnitude => X * X + Y * Y + Z * Z;
        public float Magnitude => (float)Math.Sqrt(SqrMagnitude);

        public static HubVec3 operator +(HubVec3 a, HubVec3 b) => new HubVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static HubVec3 operator -(HubVec3 a, HubVec3 b) => new HubVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static HubVec3 operator *(HubVec3 a, float s) => new HubVec3(a.X * s, a.Y * s, a.Z * s);
        public static HubVec3 operator *(float s, HubVec3 a) => new HubVec3(a.X * s, a.Y * s, a.Z * s);

        public static float Dot(HubVec3 a, HubVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static HubVec3 Min(HubVec3 a, HubVec3 b) =>
            new HubVec3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));

        public static HubVec3 Max(HubVec3 a, HubVec3 b) =>
            new HubVec3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

        public static HubVec3 Clamp(HubVec3 value, HubVec3 min, HubVec3 max) =>
            new HubVec3(
                ClampFloat(value.X, min.X, max.X),
                ClampFloat(value.Y, min.Y, max.Y),
                ClampFloat(value.Z, min.Z, max.Z));

        public bool ApproxEquals(HubVec3 other, float epsilon = 0.0005f) =>
            Math.Abs(X - other.X) <= epsilon &&
            Math.Abs(Y - other.Y) <= epsilon &&
            Math.Abs(Z - other.Z) <= epsilon;

        public bool Equals(HubVec3 other) =>
            X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

        public override bool Equals(object obj) => obj is HubVec3 other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = X.GetHashCode();
                h = (h * 397) ^ Y.GetHashCode();
                h = (h * 397) ^ Z.GetHashCode();
                return h;
            }
        }

        public static bool operator ==(HubVec3 a, HubVec3 b) => a.Equals(b);
        public static bool operator !=(HubVec3 a, HubVec3 b) => !a.Equals(b);

        public override string ToString() => $"({X:F3}, {Y:F3}, {Z:F3})";

        internal static bool IsFiniteFloat(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        internal static float ClampFloat(float v, float min, float max) =>
            v < min ? min : (v > max ? max : v);
    }

    /// <summary>
    /// Engine-independent local transform pose (position, Euler degrees, scale, horizontal flip).
    /// </summary>
    public readonly struct HubLocalPose : IEquatable<HubLocalPose>
    {
        public static readonly HubLocalPose Identity = new HubLocalPose(HubVec3.Zero, HubVec3.Zero, HubVec3.One, false);

        public HubVec3 Position { get; }
        public HubVec3 EulerAngles { get; }
        public HubVec3 Scale { get; }
        public bool FlipX { get; }

        public HubLocalPose(HubVec3 position, HubVec3 eulerAngles, HubVec3 scale, bool flipX = false)
        {
            Position = position;
            EulerAngles = eulerAngles;
            // Preserve non-finite components (NaN/Infinity) so IsFinite never masks corrupt inputs as Vector3.one.
            Scale = !scale.IsFinite ? scale : (scale.SqrMagnitude > 1e-8f ? scale : HubVec3.One);
            FlipX = flipX;
        }

        public HubLocalPose(HubVec3 position, bool flipX = false)
            : this(position, HubVec3.Zero, HubVec3.One, flipX)
        {
        }

        public bool IsFinite => Position.IsFinite && EulerAngles.IsFinite && Scale.IsFinite;

        public HubLocalPose WithPosition(HubVec3 pos) => new HubLocalPose(pos, EulerAngles, Scale, FlipX);
        public HubLocalPose WithEulerAngles(HubVec3 euler) => new HubLocalPose(Position, euler, Scale, FlipX);
        public HubLocalPose WithScale(HubVec3 scale) => new HubLocalPose(Position, EulerAngles, scale, FlipX);
        public HubLocalPose WithFlipX(bool flipX) => new HubLocalPose(Position, EulerAngles, Scale, flipX);

        public bool ApproxEquals(HubLocalPose other, float epsilon = 0.0005f) =>
            FlipX == other.FlipX &&
            Position.ApproxEquals(other.Position, epsilon) &&
            EulerAngles.ApproxEquals(other.EulerAngles, epsilon) &&
            Scale.ApproxEquals(other.Scale, epsilon);

        public bool Equals(HubLocalPose other) =>
            FlipX == other.FlipX &&
            Position.Equals(other.Position) &&
            EulerAngles.Equals(other.EulerAngles) &&
            Scale.Equals(other.Scale);

        public override bool Equals(object obj) => obj is HubLocalPose other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Position.GetHashCode();
                h = (h * 397) ^ EulerAngles.GetHashCode();
                h = (h * 397) ^ Scale.GetHashCode();
                h = (h * 397) ^ (FlipX ? 1 : 0);
                return h;
            }
        }

        public static bool operator ==(HubLocalPose a, HubLocalPose b) => a.Equals(b);
        public static bool operator !=(HubLocalPose a, HubLocalPose b) => !a.Equals(b);
    }

    /// <summary>
    /// Engine-independent axis-aligned bounding box in room-local space.
    /// </summary>
    public readonly struct HubBounds3 : IEquatable<HubBounds3>
    {
        public HubVec3 Min { get; }
        public HubVec3 Max { get; }

        public HubBounds3(HubVec3 min, HubVec3 max)
        {
            Min = HubVec3.Min(min, max);
            Max = HubVec3.Max(min, max);
        }

        public HubVec3 Size => Max - Min;
        public HubVec3 Center => (Min + Max) * 0.5f;
        public bool IsFinite => Min.IsFinite && Max.IsFinite;

        public static HubBounds3 FromCenterAndSize(HubVec3 center, HubVec3 size)
        {
            var half = new HubVec3(Math.Abs(size.X) * 0.5f, Math.Abs(size.Y) * 0.5f, Math.Abs(size.Z) * 0.5f);
            return new HubBounds3(center - half, center + half);
        }

        public HubBounds3 Expanded(float margin)
        {
            float m = Math.Max(0f, margin);
            var delta = new HubVec3(m, m, m);
            return new HubBounds3(Min - delta, Max + delta);
        }

        public bool ContainsPoint(HubVec3 p, float epsilon = 0.001f) =>
            p.X >= Min.X - epsilon && p.X <= Max.X + epsilon &&
            p.Y >= Min.Y - epsilon && p.Y <= Max.Y + epsilon &&
            p.Z >= Min.Z - epsilon && p.Z <= Max.Z + epsilon;

        public bool ContainsBox(HubBounds3 inner, float epsilon = 0.001f) =>
            inner.Min.X >= Min.X - epsilon && inner.Max.X <= Max.X + epsilon &&
            inner.Min.Y >= Min.Y - epsilon && inner.Max.Y <= Max.Y + epsilon &&
            inner.Min.Z >= Min.Z - epsilon && inner.Max.Z <= Max.Z + epsilon;

        public bool Intersects(HubBounds3 other, float epsilon = 0.0005f) =>
            Min.X < other.Max.X - epsilon && Max.X > other.Min.X + epsilon &&
            Min.Y < other.Max.Y - epsilon && Max.Y > other.Min.Y + epsilon &&
            Min.Z < other.Max.Z - epsilon && Max.Z > other.Min.Z + epsilon;

        /// <summary>
        /// Computes a conservative axis-aligned footprint box for a decoration placed at <paramref name="pose"/>.
        /// Uses exact Unity Z-X-Y 3D rotation matrix <c>h' = abs(R) * (abs(scale) ⊙ h)</c> around the bottom-center
        /// pivot so FloorXZ, WallXY, WallZY, and Volume3D rotations are all geometrically exact.
        /// </summary>
        public static HubBounds3 ComputeFootprint(HubLocalPose pose, HubVec3 baseFootprintSize, float clearanceMargin = 0f) =>
            ComputeFootprint(pose, baseFootprintSize, HubZoneOrientation.FloorXZ, clearanceMargin);

        public static HubBounds3 ComputeFootprint(
            HubLocalPose pose,
            HubVec3 baseFootprintSize,
            HubZoneOrientation orientation,
            float clearanceMargin = 0f)
        {
            float hx = Math.Max(0.005f, Math.Abs(baseFootprintSize.X * pose.Scale.X) * 0.5f);
            float hy = Math.Max(0.005f, Math.Abs(baseFootprintSize.Y * pose.Scale.Y) * 0.5f);
            float hz = Math.Max(0.005f, Math.Abs(baseFootprintSize.Z * pose.Scale.Z) * 0.5f);

            const double degToRad = Math.PI / 180.0;
            double rx = pose.EulerAngles.X * degToRad;
            double ry = pose.EulerAngles.Y * degToRad;
            double rz = pose.EulerAngles.Z * degToRad;

            float cx = (float)Math.Cos(rx), sx = (float)Math.Sin(rx);
            float cy = (float)Math.Cos(ry), sy = (float)Math.Sin(ry);
            float cz = (float)Math.Cos(rz), sz = (float)Math.Sin(rz);

            // Unity Quaternion.Euler(x, y, z) applies R = Ry * Rx * Rz.
            float r00 = cy * cz + sy * sx * sz;
            float r01 = -cy * sz + sy * sx * cz;
            float r02 = sy * cx;

            float r10 = cx * sz;
            float r11 = cx * cz;
            float r12 = -sx;

            float r20 = -sy * cz + cy * sx * sz;
            float r21 = sy * sz + cy * sx * cz;
            float r22 = cy * cx;

            // Transform bottom-center pivot's local center (0, hy, 0) by R.
            float centerX = pose.Position.X + r01 * hy;
            float centerY = pose.Position.Y + r11 * hy;
            float centerZ = pose.Position.Z + r21 * hy;

            // Rotated AABB half-extents: h' = abs(R) * h.
            float extX = Math.Abs(r00) * hx + Math.Abs(r01) * hy + Math.Abs(r02) * hz;
            float extY = Math.Abs(r10) * hx + Math.Abs(r11) * hy + Math.Abs(r12) * hz;
            float extZ = Math.Abs(r20) * hx + Math.Abs(r21) * hy + Math.Abs(r22) * hz;

            // Apply clearance only along the active placement plane axes (do not bloat wall thickness).
            float pad = Math.Max(0f, clearanceMargin);
            switch (orientation)
            {
                case HubZoneOrientation.FloorXZ:
                    extX += pad;
                    extZ += pad;
                    break;
                case HubZoneOrientation.WallXY:
                    extX += pad;
                    extY += pad;
                    break;
                case HubZoneOrientation.WallZY:
                    extZ += pad;
                    extY += pad;
                    break;
                case HubZoneOrientation.Volume3D:
                default:
                    extX += pad;
                    extY += pad;
                    extZ += pad;
                    break;
            }

            var min = new HubVec3(centerX - extX, centerY - extY, centerZ - extZ);
            var max = new HubVec3(centerX + extX, centerY + extY, centerZ + extZ);
            return new HubBounds3(min, max);
        }

        public bool Equals(HubBounds3 other) => Min.Equals(other.Min) && Max.Equals(other.Max);
        public override bool Equals(object obj) => obj is HubBounds3 other && Equals(other);
        public override int GetHashCode() => unchecked((Min.GetHashCode() * 397) ^ Max.GetHashCode());
        public static bool operator ==(HubBounds3 a, HubBounds3 b) => a.Equals(b);
        public static bool operator !=(HubBounds3 a, HubBounds3 b) => !a.Equals(b);
    }

    internal static class HubHashUtility
    {
        public const ulong FnvOffsetBasis = 14695981039346656037UL;
        public const ulong FnvPrime = 1099511628211UL;

        public static ulong CombineByte(ulong hash, byte value) => unchecked((hash ^ value) * FnvPrime);

        public static ulong CombineInt32(ulong hash, int value)
        {
            hash = CombineByte(hash, (byte)(value & 0xFF));
            hash = CombineByte(hash, (byte)((value >> 8) & 0xFF));
            hash = CombineByte(hash, (byte)((value >> 16) & 0xFF));
            return CombineByte(hash, (byte)((value >> 24) & 0xFF));
        }

        public static ulong CombineUInt32(ulong hash, uint value) => CombineInt32(hash, unchecked((int)value));

        public static ulong CombineFloat(ulong hash, float value)
        {
            // Canonicalize -0f -> +0f and quantize to 1e-4 to keep hash deterministic across platforms.
            int quantized = (int)Math.Round((Math.Abs(value) < 0.00005f ? 0f : value) * 10000f);
            return CombineInt32(hash, quantized);
        }

        public static ulong CombineString(ulong hash, string value)
        {
            if (string.IsNullOrEmpty(value))
                return CombineInt32(hash, 0);

            hash = CombineInt32(hash, value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                hash = CombineByte(hash, (byte)(ch & 0xFF));
                hash = CombineByte(hash, (byte)((ch >> 8) & 0xFF));
            }
            return hash;
        }

        public static ulong CombinePose(ulong hash, HubLocalPose pose)
        {
            hash = CombineFloat(hash, pose.Position.X);
            hash = CombineFloat(hash, pose.Position.Y);
            hash = CombineFloat(hash, pose.Position.Z);
            hash = CombineFloat(hash, pose.EulerAngles.X);
            hash = CombineFloat(hash, pose.EulerAngles.Y);
            hash = CombineFloat(hash, pose.EulerAngles.Z);
            hash = CombineFloat(hash, pose.Scale.X);
            hash = CombineFloat(hash, pose.Scale.Y);
            hash = CombineFloat(hash, pose.Scale.Z);
            return CombineByte(hash, pose.FlipX ? (byte)1 : (byte)0);
        }
    }
}
