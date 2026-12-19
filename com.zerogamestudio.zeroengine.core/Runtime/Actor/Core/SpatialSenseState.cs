using System;
using System.Collections.Generic;

namespace ZeroEngine.Actor
{
    /// <summary>
    /// Dimension-agnostic spatial sensor readout populated by 2D or 3D drivers.
    /// </summary>
    [Serializable]
    public struct SpatialSenseState
    {
        public PhysicsSpaceMode SpaceMode;
        public ActorVector3 Origin;
        public bool IsGrounded;
        public bool IsOneWayGround;
        public ActorVector3 GroundNormal;
        public float GroundSlopeDegrees;
        public bool IsTouchingCeiling;
        public bool IsTouchingFrontWall;
        public bool IsTouchingBackWall;
        public bool HasLedgeAhead;
        public bool CanGrabLedge;
        public ActorVector3 LedgeCorner;
        public ActorVector3 BoundsCenter;
        public ActorVector3 BoundsExtents;
    }

    /// <summary>
    /// Dimension-agnostic body + hurtbox collider configuration used by phase presets and nested state overrides.
    /// For 2D colliders, Z components remain 0.
    /// </summary>
    [Serializable]
    public struct ColliderProfile : IEquatable<ColliderProfile>
    {
        public ActorVector3 BodySize;
        public ActorVector3 BodyOffset;
        public ActorVector3 HurtboxSize;
        public ActorVector3 HurtboxOffset;

        public bool HasBody => BodySize.SqrMagnitude > 0f;
        public bool HasHurtbox => HurtboxSize.SqrMagnitude > 0f;
        public bool IsValid => HasBody || HasHurtbox;

        public static ColliderProfile From2D(
            float bodyWidth, float bodyHeight, float bodyOffsetX, float bodyOffsetY,
            float hurtWidth, float hurtHeight, float hurtOffsetX, float hurtOffsetY) => new()
        {
            BodySize = new ActorVector3(bodyWidth, bodyHeight, 0f),
            BodyOffset = new ActorVector3(bodyOffsetX, bodyOffsetY, 0f),
            HurtboxSize = new ActorVector3(hurtWidth, hurtHeight, 0f),
            HurtboxOffset = new ActorVector3(hurtOffsetX, hurtOffsetY, 0f)
        };

        public static ColliderProfile Lerp(in ColliderProfile from, in ColliderProfile to, float t) => new()
        {
            BodySize = ActorVector3.Lerp(from.BodySize, to.BodySize, t),
            BodyOffset = ActorVector3.Lerp(from.BodyOffset, to.BodyOffset, t),
            HurtboxSize = ActorVector3.Lerp(from.HurtboxSize, to.HurtboxSize, t),
            HurtboxOffset = ActorVector3.Lerp(from.HurtboxOffset, to.HurtboxOffset, t)
        };

        public bool Equals(ColliderProfile other) =>
            BodySize == other.BodySize &&
            BodyOffset == other.BodyOffset &&
            HurtboxSize == other.HurtboxSize &&
            HurtboxOffset == other.HurtboxOffset;

        public override bool Equals(object obj) => obj is ColliderProfile other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(BodySize, BodyOffset, HurtboxSize, HurtboxOffset);
    }

    /// <summary>
    /// Pure C# phase preset & nested state-override stack for body/hurtbox colliders (2D & 3D).
    /// </summary>
    public sealed class ColliderProfileStack
    {
        private ColliderProfile[] phaseProfiles = Array.Empty<ColliderProfile>();
        private readonly Stack<ColliderProfile> savedOverrides = new(4);

        public int SavedCount => savedOverrides.Count;
        public bool HasSavedOverride => savedOverrides.Count > 0;
        public int PhaseCount => phaseProfiles.Length;

        public void SetPhaseProfiles(ColliderProfile[] profiles)
        {
            phaseProfiles = profiles ?? Array.Empty<ColliderProfile>();
        }

        /// <summary>Checks whether a 1-based phase preset exists and is valid.</summary>
        public bool HasPhase(int phase)
        {
            int index = phase - 1;
            return index >= 0 && index < phaseProfiles.Length && phaseProfiles[index].IsValid;
        }

        /// <summary>Retrieves a 1-based phase preset when valid.</summary>
        public bool TryGetPhase(int phase, out ColliderProfile profile)
        {
            int index = phase - 1;
            if (index >= 0 && index < phaseProfiles.Length && phaseProfiles[index].IsValid)
            {
                profile = phaseProfiles[index];
                return true;
            }
            profile = default;
            return false;
        }

        public void PushOverride(in ColliderProfile currentSnapshot) => savedOverrides.Push(currentSnapshot);

        public bool TryPopOverride(out ColliderProfile restored)
        {
            if (savedOverrides.Count == 0)
            {
                restored = default;
                return false;
            }
            restored = savedOverrides.Pop();
            return true;
        }

        public void ClearOverrides() => savedOverrides.Clear();
    }

    /// <summary>
    /// Bit-exact IEEE-754 invalidation cache for sensing bounds so hot-path AI queries avoid recomputation
    /// when origin and ray endpoints have identical float bit patterns.
    /// </summary>
    public struct SensingBoundsCache
    {
        private bool hasValue;
        private ActorVector3 origin;
        private ActorVector3 p0, p1, p2, p3;
        private ActorVector3 cachedCenter;
        private ActorVector3 cachedSize;

        public void Invalidate() => hasValue = false;

        public void ReadOrCompute(
            ActorVector3 currentOrigin,
            ActorVector3 a,
            ActorVector3 b,
            ActorVector3 c,
            ActorVector3 d,
            bool reuse,
            out ActorVector3 center,
            out ActorVector3 size,
            out bool reused)
        {
            reused = reuse && hasValue &&
                SameVecBits(currentOrigin, origin) &&
                SameVecBits(a, p0) && SameVecBits(b, p1) &&
                SameVecBits(c, p2) && SameVecBits(d, p3);

            if (reused)
            {
                center = cachedCenter;
                size = cachedSize;
                return;
            }

            float minX = currentOrigin.X, maxX = currentOrigin.X;
            float minY = currentOrigin.Y, maxY = currentOrigin.Y;
            float minZ = currentOrigin.Z, maxZ = currentOrigin.Z;
            Encapsulate(a, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);
            Encapsulate(b, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);
            Encapsulate(c, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);
            Encapsulate(d, ref minX, ref maxX, ref minY, ref maxY, ref minZ, ref maxZ);

            center = new ActorVector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f);
            size = new ActorVector3(maxX - minX, maxY - minY, maxZ - minZ);

            if (reuse)
            {
                hasValue = true;
                origin = currentOrigin;
                p0 = a; p1 = b; p2 = c; p3 = d;
                cachedCenter = center;
                cachedSize = size;
            }
        }

        private static void Encapsulate(
            ActorVector3 p,
            ref float minX, ref float maxX,
            ref float minY, ref float maxY,
            ref float minZ, ref float maxZ)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.Z > maxZ) maxZ = p.Z;
        }

        private static bool SameVecBits(ActorVector3 l, ActorVector3 r) =>
            BitConverter.SingleToInt32Bits(l.X) == BitConverter.SingleToInt32Bits(r.X) &&
            BitConverter.SingleToInt32Bits(l.Y) == BitConverter.SingleToInt32Bits(r.Y) &&
            BitConverter.SingleToInt32Bits(l.Z) == BitConverter.SingleToInt32Bits(r.Z);
    }
}
