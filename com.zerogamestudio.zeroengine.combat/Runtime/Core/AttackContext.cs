using System;

namespace ZeroEngine.Combat.Core
{
    /// <summary>
    /// Lifecycle-qualified actor reference combining a stable actor ID with a monotonic spawn/pool generation.
    /// Prevents pooled or respawned entities from receiving stale damage, reflect, or kill credit.
    /// </summary>
    [Serializable]
    public struct CombatActorLifetime : IEquatable<CombatActorLifetime>
    {
        public static readonly CombatActorLifetime None = default;

        public CombatActorId ActorId;
        public uint Generation;

        public bool IsValid => ActorId.IsValid;

        public CombatActorLifetime(CombatActorId actorId, uint generation = 1u)
        {
            ActorId = actorId;
            Generation = actorId.IsValid ? (generation == 0u ? 1u : generation) : 0u;
        }

        /// <summary>
        /// Creates a legacy actor reference whose spawn/pool generation is unknown (<see cref="Generation"/> = 0).
        /// Matches any generation of the same <see cref="ActorId"/> without forging Generation 1.
        /// </summary>
        public static CombatActorLifetime FromLegacyUnknownGeneration(CombatActorId actorId) => new()
        {
            ActorId = actorId,
            Generation = 0u
        };

        public bool Matches(CombatActorId actorId, uint currentGeneration)
        {
            if (!IsValid || ActorId != actorId) return false;
            return Generation == 0u || currentGeneration == 0u || Generation == currentGeneration;
        }

        public bool Matches(in CombatActorLifetime current)
        {
            if (!IsValid || !current.IsValid || ActorId != current.ActorId) return false;
            return Generation == 0u || current.Generation == 0u || Generation == current.Generation;
        }

        public bool Equals(CombatActorLifetime other) =>
            ActorId == other.ActorId && Generation == other.Generation;

        public override bool Equals(object obj) => obj is CombatActorLifetime other && Equals(other);

        public override int GetHashCode() => unchecked((ActorId.GetHashCode() * 397) ^ (int)Generation);

        public static bool operator ==(CombatActorLifetime left, CombatActorLifetime right) => left.Equals(right);
        public static bool operator !=(CombatActorLifetime left, CombatActorLifetime right) => !left.Equals(right);
    }

    /// <summary>
    /// Logical ownership and combat attribution for an attack, separating effective damage/reflect source
    /// from kill credit, original emitter (across projectile reflection), and team filtering.
    /// </summary>
    [Serializable]
    public struct AttackAttribution : IEquatable<AttackAttribution>
    {
        /// <summary>Currently effective attacker (owns stats, buffs, and receives reflect/thorns).</summary>
        public CombatActorLifetime SourceActor;

        /// <summary>Actor receiving kill/assist/analytics credit (e.g. Boss owning a destructible turret).</summary>
        public CombatActorLifetime CreditActor;

        /// <summary>Initial emitter before any projectile reflection; preserved across reflects.</summary>
        public CombatActorLifetime OriginalActor;

        /// <summary>Host-defined faction/team integer (0 = neutral/unspecified).</summary>
        public int TeamId;

        /// <summary>True when friendly-fire / neutral damage-all is enabled.</summary>
        public bool AllowFriendlyFire;

        /// <summary>True when this damage is itself a reflect/thorns effect and must never recursively trigger reflect.</summary>
        public bool NoReflect;

        /// <summary>True when the attack has been reflected and may now strike its original emitter.</summary>
        public bool IsReflected;

        public CombatActorLifetime EffectiveCreditActor => CreditActor.IsValid ? CreditActor : SourceActor;
        public CombatActorLifetime EffectiveOriginalActor => OriginalActor.IsValid ? OriginalActor : SourceActor;

        public static AttackAttribution Create(
            CombatActorLifetime sourceActor,
            int teamId = 0,
            bool allowFriendlyFire = false,
            bool noReflect = false) => new()
        {
            SourceActor = sourceActor,
            CreditActor = sourceActor,
            OriginalActor = sourceActor,
            TeamId = teamId,
            AllowFriendlyFire = allowFriendlyFire,
            NoReflect = noReflect,
            IsReflected = false
        };

        public static AttackAttribution CreateForPart(
            CombatActorLifetime effectiveSource,
            CombatActorLifetime ownerCredit,
            int teamId = 0,
            bool allowFriendlyFire = false) => new()
        {
            SourceActor = effectiveSource,
            CreditActor = ownerCredit.IsValid ? ownerCredit : effectiveSource,
            OriginalActor = effectiveSource,
            TeamId = teamId,
            AllowFriendlyFire = allowFriendlyFire,
            NoReflect = false,
            IsReflected = false
        };

        /// <summary>
        /// Produces a reflected attribution where the parrying defender becomes the new effective source
        /// and team while preserving <see cref="OriginalActor"/> so the reflected shot may strike its originator.
        /// </summary>
        public AttackAttribution CreateReflected(CombatActorLifetime newSource, int newTeamId) => new()
        {
            SourceActor = newSource,
            CreditActor = newSource,
            OriginalActor = EffectiveOriginalActor,
            TeamId = newTeamId,
            AllowFriendlyFire = AllowFriendlyFire,
            NoReflect = false,
            IsReflected = true
        };

        /// <summary>
        /// Produces a thorns/block-reflect attribution from <paramref name="defender"/> back to the attacker,
        /// explicitly tagged <see cref="NoReflect"/> to prevent recursive reflect loops.
        /// </summary>
        public static AttackAttribution CreateReflectDamage(CombatActorLifetime defender, int defenderTeamId = 0) => new()
        {
            SourceActor = defender,
            CreditActor = defender,
            OriginalActor = defender,
            TeamId = defenderTeamId,
            AllowFriendlyFire = false,
            NoReflect = true,
            IsReflected = false
        };

        /// <summary>
        /// Determines whether an attack with this attribution may legally strike <paramref name="target"/>
        /// belonging to <paramref name="targetTeamId"/> (and optionally <paramref name="targetOwner"/> for multi-part hierarchies).
        /// </summary>
        public bool CanHit(
            in CombatActorLifetime target,
            int targetTeamId,
            CombatActorLifetime targetOwner = default)
        {
            if (!target.IsValid) return false;

            // Never self-hit the current effective attacker (lifecycle-qualified; falls back to ActorId only if generation unknown).
            if (SourceActor.Matches(target))
                return false;

            // Do not hit sibling parts belonging to the current effective source/owner unless reflected away from them.
            if (targetOwner.IsValid && SourceActor.Matches(targetOwner))
                return false;
            if (!IsReflected && CreditActor.IsValid)
            {
                if (CreditActor.Matches(target))
                    return false;
                if (targetOwner.IsValid && CreditActor.Matches(targetOwner))
                    return false;
            }

            if (AllowFriendlyFire)
                return true;

            if (TeamId != 0 && targetTeamId != 0 && TeamId == targetTeamId)
                return false;

            return true;
        }

        public bool Equals(AttackAttribution other) =>
            SourceActor == other.SourceActor &&
            CreditActor == other.CreditActor &&
            OriginalActor == other.OriginalActor &&
            TeamId == other.TeamId &&
            AllowFriendlyFire == other.AllowFriendlyFire &&
            NoReflect == other.NoReflect &&
            IsReflected == other.IsReflected;

        public override bool Equals(object obj) => obj is AttackAttribution other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = SourceActor.GetHashCode();
                hash = (hash * 397) ^ CreditActor.GetHashCode();
                hash = (hash * 397) ^ OriginalActor.GetHashCode();
                hash = (hash * 397) ^ TeamId;
                hash = (hash * 397) ^ (AllowFriendlyFire ? 1 : 0);
                hash = (hash * 397) ^ (NoReflect ? 2 : 0);
                hash = (hash * 397) ^ (IsReflected ? 4 : 0);
                return hash;
            }
        }
    }

    /// <summary>
    /// Spatial attack geometry decoupled from logical <see cref="AttackAttribution"/>.
    /// Convention: <see cref="ApproachDirection"/> is normalized and points TOWARD the defender.
    /// Explicit presence flags ensure world origin (0, 0, 0) is always treated as a legal position.
    /// </summary>
    [Serializable]
    public struct AttackGeometry : IEquatable<AttackGeometry>
    {
        public CombatSpaceMode SpaceMode;
        public bool HasAttackOrigin;
        public CombatVector3 AttackOrigin;
        public bool HasApproachDirection;
        public CombatVector3 ApproachDirection;
        public bool HasHitPoint;
        public CombatVector3 HitPoint;
        public bool HasHitNormal;
        public CombatVector3 HitNormal;

        public static AttackGeometry Create(
            CombatSpaceMode spaceMode,
            CombatVector3? attackOrigin = null,
            CombatVector3? approachDirection = null,
            CombatVector3? hitPoint = null,
            CombatVector3? hitNormal = null)
        {
            var g = new AttackGeometry { SpaceMode = spaceMode };
            if (attackOrigin.HasValue && attackOrigin.Value.IsFinite)
            {
                g.HasAttackOrigin = true;
                g.AttackOrigin = spaceMode == CombatSpaceMode.Planar2D
                    ? attackOrigin.Value.ProjectPlanar2D()
                    : attackOrigin.Value;
            }

            if (approachDirection.HasValue && approachDirection.Value.IsFinite)
            {
                var dir = spaceMode == CombatSpaceMode.Planar2D
                    ? approachDirection.Value.ProjectPlanar2D()
                    : approachDirection.Value;
                if (dir.SqrMagnitude > 1e-8f)
                {
                    g.HasApproachDirection = true;
                    g.ApproachDirection = dir.Normalized;
                }
            }

            if (hitPoint.HasValue && hitPoint.Value.IsFinite)
            {
                g.HasHitPoint = true;
                g.HitPoint = spaceMode == CombatSpaceMode.Planar2D
                    ? hitPoint.Value.ProjectPlanar2D()
                    : hitPoint.Value;
            }

            if (hitNormal.HasValue && hitNormal.Value.IsFinite)
            {
                var n = spaceMode == CombatSpaceMode.Planar2D
                    ? hitNormal.Value.ProjectPlanar2D()
                    : hitNormal.Value;
                if (n.SqrMagnitude > 1e-8f)
                {
                    g.HasHitNormal = true;
                    g.HitNormal = n.Normalized;
                }
            }

            return g;
        }

        /// <summary>
        /// Resolves a normalized approach vector pointing TOWARD the defender.
        /// Priority: explicit ApproachDirection -> (defender - AttackOrigin) -> (defender - fallbackOrigin).
        /// </summary>
        public CombatVector3 ResolveApproachDirection(
            in CombatVector3 defenderPosition,
            in CombatVector3 fallbackOrigin,
            bool hasFallbackOrigin = true)
        {
            if (HasApproachDirection && ApproachDirection.IsFinite && ApproachDirection.SqrMagnitude > 1e-8f)
                return ApproachDirection.Normalized;

            if (HasAttackOrigin && AttackOrigin.IsFinite && defenderPosition.IsFinite)
            {
                var delta = Subtract(defenderPosition, AttackOrigin);
                if (SpaceMode == CombatSpaceMode.Planar2D) delta = delta.ProjectPlanar2D();
                if (delta.SqrMagnitude > 1e-8f)
                    return delta.Normalized;
            }

            if (hasFallbackOrigin && fallbackOrigin.IsFinite && defenderPosition.IsFinite)
            {
                var delta = Subtract(defenderPosition, fallbackOrigin);
                if (SpaceMode == CombatSpaceMode.Planar2D) delta = delta.ProjectPlanar2D();
                if (delta.SqrMagnitude > 1e-8f)
                    return delta.Normalized;
            }

            return CombatVector3.Zero;
        }

        /// <summary>
        /// Computes the signed 2D block angle in degrees between defender's horizontal facing
        /// (<paramref name="facingDirection"/> = +1 right or -1 left) and the incoming direction toward the threat
        /// (<c>-ApproachDirection</c>, or <c>AttackOrigin - defenderPosition</c>).
        /// 0 degrees = threat is directly in front of the defender; +/-180 degrees = directly behind.
        /// </summary>
        public float ResolveBlockAngleDegrees2D(
            in CombatVector3 defenderPosition,
            int facingDirection,
            in CombatVector3 fallbackOrigin,
            bool hasFallbackOrigin = true)
        {
            int dirSign = facingDirection < 0 ? -1 : 1;
            CombatVector3 approach = ResolveApproachDirection(defenderPosition, fallbackOrigin, hasFallbackOrigin);
            if (approach.SqrMagnitude <= 1e-8f)
                return 0f;

            // Incoming vector points FROM defender TOWARD the attack source (-approach).
            float inX = -approach.X;
            float inY = -approach.Y;
            float faceX = dirSign;
            // SignedAngle(Vector2.right * dirSign, incoming) * dirSign
            // Cross(face, in) = faceX * inY - 0 = dirSign * inY
            // Dot(face, in)   = faceX * inX = dirSign * inX
            double signedRad = Math.Atan2(faceX * inY, faceX * inX);
            return (float)(signedRad * (180d / Math.PI) * dirSign);
        }

        /// <summary>
        /// Resolves horizontal knockback sign (+1 or -1) for 2D planar combat.
        /// Priority: explicit override -> ApproachDirection.X -> (defender.X - AttackOrigin.X) -> (defender.X - fallbackOrigin.X).
        /// </summary>
        public int ResolveHorizontalKnockbackSign(
            in CombatVector3 defenderPosition,
            in CombatVector3 fallbackOrigin,
            int? explicitDirectionOverride = null,
            bool hasFallbackOrigin = true)
        {
            if (explicitDirectionOverride.HasValue && explicitDirectionOverride.Value != 0)
                return explicitDirectionOverride.Value > 0 ? 1 : -1;

            if (HasApproachDirection && CombatVector3.IsFiniteScalar(ApproachDirection.X) && Math.Abs(ApproachDirection.X) > 1e-4f)
                return ApproachDirection.X > 0f ? 1 : -1;

            if (HasAttackOrigin && AttackOrigin.IsFinite && defenderPosition.IsFinite)
                return AttackOrigin.X > defenderPosition.X ? -1 : 1;

            if (hasFallbackOrigin && fallbackOrigin.IsFinite && defenderPosition.IsFinite)
                return fallbackOrigin.X > defenderPosition.X ? -1 : 1;

            return 1;
        }

        private static CombatVector3 Subtract(in CombatVector3 a, in CombatVector3 b) =>
            new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public bool Equals(AttackGeometry other) =>
            SpaceMode == other.SpaceMode &&
            HasAttackOrigin == other.HasAttackOrigin &&
            AttackOrigin == other.AttackOrigin &&
            HasApproachDirection == other.HasApproachDirection &&
            ApproachDirection == other.ApproachDirection &&
            HasHitPoint == other.HasHitPoint &&
            HitPoint == other.HitPoint &&
            HasHitNormal == other.HasHitNormal &&
            HitNormal == other.HitNormal;

        public override bool Equals(object obj) => obj is AttackGeometry other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)SpaceMode;
                hash = (hash * 397) ^ AttackOrigin.GetHashCode();
                hash = (hash * 397) ^ ApproachDirection.GetHashCode();
                hash = (hash * 397) ^ HitPoint.GetHashCode();
                hash = (hash * 397) ^ HitNormal.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Identity tuple distinguishing concurrent attack windows, multi-part emitters, and multi-axis beam casts.
    /// </summary>
    [Serializable]
    public struct AttackIdentity : IEquatable<AttackIdentity>
    {
        public long AttackId;
        public int WindowVersion;
        public ulong EmitterId;
        public uint CastId;
        public byte AxisId;
        public uint Generation;

        public bool IsValid => AttackId > 0L || CastId != 0u || EmitterId != 0ul;

        public AttackIdentity(
            long attackId,
            int windowVersion = 0,
            ulong emitterId = 0ul,
            uint castId = 0u,
            byte axisId = 0,
            uint generation = 0u)
        {
            AttackId = attackId;
            WindowVersion = windowVersion;
            EmitterId = emitterId;
            CastId = castId;
            AxisId = axisId;
            Generation = generation;
        }

        public bool Equals(AttackIdentity other) =>
            AttackId == other.AttackId &&
            WindowVersion == other.WindowVersion &&
            EmitterId == other.EmitterId &&
            CastId == other.CastId &&
            AxisId == other.AxisId &&
            Generation == other.Generation;

        public override bool Equals(object obj) => obj is AttackIdentity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = AttackId.GetHashCode();
                hash = (hash * 397) ^ WindowVersion;
                hash = (hash * 397) ^ EmitterId.GetHashCode();
                hash = (hash * 397) ^ (int)CastId;
                hash = (hash * 397) ^ AxisId;
                hash = (hash * 397) ^ (int)Generation;
                return hash;
            }
        }

        public static bool operator ==(AttackIdentity left, AttackIdentity right) => left.Equals(right);
        public static bool operator !=(AttackIdentity left, AttackIdentity right) => !left.Equals(right);
    }
}
