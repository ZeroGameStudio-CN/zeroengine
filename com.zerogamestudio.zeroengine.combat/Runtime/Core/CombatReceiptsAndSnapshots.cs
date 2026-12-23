using System;

namespace ZeroEngine.Combat.Core
{
    [Flags]
    public enum CombatDamageFlags : ushort
    {
        None = 0,
        Critical = 1 << 0,
        Blocked = 1 << 1,
        Immune = 1 << 2,
        Heal = 1 << 3,
        ShieldBroken = 1 << 4,
        PoiseBroken = 1 << 5,
        Lethal = 1 << 6,
        Destructible = 1 << 7,
        WeaponHit = 1 << 8,
        BypassShield = 1 << 9,
        Reflect = 1 << 10,
        NoReflect = 1 << 11
    }

    public enum CombatParryKind : byte
    {
        None = 0,
        ParryWeapon = 1,
        MeleeAttack = 2,
        SuperArmorAttack = 3,
        Projectile = 4
    }

    /// <summary>
    /// Monotonic receipt sequence generator supporting snapshot/restore for prediction rollback and
    /// explicit wraparound detection. Pair with <see cref="CombatOrdering.IsNewerReceipt"/> for
    /// wrap-safe cross-epoch ordering comparisons.
    /// </summary>
    public sealed class CombatReceiptSequenceGenerator
    {
        private uint nextSequence;

        public uint Current => nextSequence;

        public uint Next() => Next(out _);

        public uint Next(out bool wrapped)
        {
            uint previous = nextSequence;
            uint value = unchecked(++nextSequence);
            if (value == 0u)
            {
                value = ++nextSequence;
                wrapped = true;
                return value;
            }

            wrapped = previous == uint.MaxValue;
            return value;
        }

        public uint CaptureState() => nextSequence;
        public void RestoreState(uint state) => nextSequence = state;
        public void Reset(uint seed = 0u) => nextSequence = seed;
    }

    /// <summary>
    /// Wrap-safe cross-epoch ordering helpers for authoritative combat receipts and actor snapshots.
    /// Compares epochs before sequence/revision using signed wrap-around arithmetic (handles uint.MaxValue -> 1
    /// wraparound for both epochs and sequences/revisions, while rejecting stale epochs even when lastSeq == 0).
    /// </summary>
    public static class CombatOrdering
    {
        public static bool IsNewerEpoch(uint incomingEpoch, uint lastEpoch)
        {
            if (incomingEpoch == 0u) return false;
            if (lastEpoch == 0u) return true;
            return unchecked((int)(incomingEpoch - lastEpoch)) > 0;
        }

        public static bool IsNewerReceipt(uint incomingEpoch, uint incomingSeq, uint lastEpoch, uint lastSeq)
        {
            if (incomingEpoch == 0u || incomingSeq == 0u) return false;
            if (lastEpoch == 0u) return true;
            if (incomingEpoch != lastEpoch)
                return unchecked((int)(incomingEpoch - lastEpoch)) > 0;
            if (lastSeq == 0u) return true;
            return unchecked((int)(incomingSeq - lastSeq)) > 0;
        }

        public static bool IsNewerSnapshot(uint incomingEpoch, uint incomingRevision, uint lastEpoch, uint lastRevision)
        {
            if (incomingEpoch == 0u) return false;
            if (lastEpoch == 0u) return true;
            if (incomingEpoch != lastEpoch)
                return unchecked((int)(incomingEpoch - lastEpoch)) > 0;
            return unchecked((int)(incomingRevision - lastRevision)) > 0;
        }
    }

    /// <summary>
    /// Authoritative damage/heal settlement receipt. Stores exact pre-quantized direct health/shield deltas
    /// alongside before/after snapshots so large vital pools (e.g. > 2^24 HP) never lose small AppliedDamage precision.
    /// Uses plain public fields so both Unity serialization (JsonUtility/Inspector) and custom binary codecs round-trip losslessly.
    /// </summary>
    [Serializable]
    public struct CombatHitReceipt : IEquatable<CombatHitReceipt>
    {
        public uint ReceiptSequence;
        public uint Epoch;
        public CombatActorId SourceActor;
        public CombatActorId TargetActor;
        public float RequestedDamage;
        public float FinalDamage;
        public float HealthBefore;
        public float HealthAfter;
        public float ShieldBefore;
        public float ShieldAfter;
        public float DirectHealthDelta;
        public float DirectShieldDelta;
        public bool HasExactDeltas;
        public CombatDamageFlags Flags;
        public CombatVector3 HitPoint;
        public CombatVector3 HitNormal;
        public CombatFeedbackId FeedbackId;
        public AttackAttribution Attribution;
        public AttackGeometry Geometry;
        public AttackIdentity Identity;

        /// <summary>
        /// Legacy 3.0-compatible constructor preserved for binary compatibility with precompiled assemblies.
        /// </summary>
        public CombatHitReceipt(
            uint receiptSequence,
            uint epoch,
            CombatActorId sourceActor,
            CombatActorId targetActor,
            float requestedDamage,
            float finalDamage,
            float healthBefore,
            float healthAfter,
            float shieldBefore,
            float shieldAfter,
            CombatDamageFlags flags,
            CombatVector3 hitPoint,
            CombatVector3 hitNormal,
            CombatFeedbackId feedbackId,
            float? exactDirectHealthDelta = null,
            float? exactDirectShieldDelta = null)
            : this(
                receiptSequence,
                epoch,
                sourceActor,
                targetActor,
                requestedDamage,
                finalDamage,
                healthBefore,
                healthAfter,
                shieldBefore,
                shieldAfter,
                flags,
                hitPoint,
                hitNormal,
                feedbackId,
                exactDirectHealthDelta,
                exactDirectShieldDelta,
                default,
                default,
                default)
        {
        }

        public CombatHitReceipt(
            uint receiptSequence,
            uint epoch,
            CombatActorId sourceActor,
            CombatActorId targetActor,
            float requestedDamage,
            float finalDamage,
            float healthBefore,
            float healthAfter,
            float shieldBefore,
            float shieldAfter,
            CombatDamageFlags flags,
            CombatVector3 hitPoint,
            CombatVector3 hitNormal,
            CombatFeedbackId feedbackId,
            float? exactDirectHealthDelta,
            float? exactDirectShieldDelta,
            AttackAttribution attribution,
            AttackGeometry geometry,
            AttackIdentity identity)
        {
            ReceiptSequence = receiptSequence;
            Epoch = epoch;
            SourceActor = sourceActor;
            TargetActor = targetActor;
            RequestedDamage = requestedDamage;
            FinalDamage = finalDamage;
            HealthBefore = healthBefore;
            HealthAfter = healthAfter;
            ShieldBefore = shieldBefore;
            ShieldAfter = shieldAfter;
            HasExactDeltas = exactDirectHealthDelta.HasValue || exactDirectShieldDelta.HasValue;
            DirectHealthDelta = exactDirectHealthDelta ?? (healthAfter - healthBefore);
            DirectShieldDelta = exactDirectShieldDelta ?? (shieldAfter - shieldBefore);
            Flags = flags;
            HitPoint = hitPoint;
            HitNormal = hitNormal;
            FeedbackId = feedbackId;
            Attribution = attribution;
            Geometry = geometry;
            Identity = identity;
        }

        public bool IsValid => ReceiptSequence != 0u;
        public float HealthDelta => HasExactDeltas ? DirectHealthDelta : (HealthAfter - HealthBefore);
        public float ShieldDelta => HasExactDeltas ? DirectShieldDelta : (ShieldAfter - ShieldBefore);

        public float AppliedDamage
        {
            get
            {
                if ((Flags & CombatDamageFlags.Heal) != 0) return 0f;
                float total = HasExactDeltas
                    ? (-DirectHealthDelta) + (-DirectShieldDelta)
                    : (HealthBefore - HealthAfter) + (ShieldBefore - ShieldAfter);
                return total > 0f ? total : 0f;
            }
        }

        public float AppliedHeal
        {
            get
            {
                if ((Flags & CombatDamageFlags.Heal) == 0) return 0f;
                float delta = HasExactDeltas ? DirectHealthDelta : (HealthAfter - HealthBefore);
                return delta > 0f ? delta : 0f;
            }
        }

        public bool Equals(CombatHitReceipt other) =>
            ReceiptSequence == other.ReceiptSequence &&
            Epoch == other.Epoch &&
            SourceActor == other.SourceActor &&
            TargetActor == other.TargetActor &&
            RequestedDamage.Equals(other.RequestedDamage) &&
            FinalDamage.Equals(other.FinalDamage) &&
            HealthBefore.Equals(other.HealthBefore) &&
            HealthAfter.Equals(other.HealthAfter) &&
            ShieldBefore.Equals(other.ShieldBefore) &&
            ShieldAfter.Equals(other.ShieldAfter) &&
            DirectHealthDelta.Equals(other.DirectHealthDelta) &&
            DirectShieldDelta.Equals(other.DirectShieldDelta) &&
            HasExactDeltas == other.HasExactDeltas &&
            Flags == other.Flags &&
            HitPoint == other.HitPoint &&
            HitNormal == other.HitNormal &&
            FeedbackId == other.FeedbackId &&
            Attribution.Equals(other.Attribution) &&
            Geometry.Equals(other.Geometry) &&
            Identity.Equals(other.Identity);

        public override bool Equals(object obj) => obj is CombatHitReceipt other && Equals(other);
        public override int GetHashCode() => (int)ReceiptSequence ^ (int)(Epoch * 397u);
    }

    [Serializable]
    public struct CombatKnockBackReceipt : IEquatable<CombatKnockBackReceipt>
    {
        public uint ReceiptSequence;
        public uint Epoch;
        public CombatActorId SourceActor;
        public CombatActorId TargetActor;
        public CombatVector3 TargetVelocity;
        public float Duration;
        public float AerialGravityScale;
        public bool IsAerial;
        public bool IsBlocked;
        public CombatFeedbackId FeedbackId;

        public CombatKnockBackReceipt(
            uint receiptSequence,
            uint epoch,
            CombatActorId sourceActor,
            CombatActorId targetActor,
            CombatVector3 targetVelocity,
            float duration,
            float aerialGravityScale,
            bool isAerial,
            bool isBlocked,
            CombatFeedbackId feedbackId)
        {
            ReceiptSequence = receiptSequence;
            Epoch = epoch;
            SourceActor = sourceActor;
            TargetActor = targetActor;
            TargetVelocity = targetVelocity;
            Duration = duration;
            AerialGravityScale = aerialGravityScale;
            IsAerial = isAerial;
            IsBlocked = isBlocked;
            FeedbackId = feedbackId;
        }

        public bool IsValid => ReceiptSequence != 0u;

        public bool Equals(CombatKnockBackReceipt other) =>
            ReceiptSequence == other.ReceiptSequence &&
            Epoch == other.Epoch &&
            SourceActor == other.SourceActor &&
            TargetActor == other.TargetActor &&
            TargetVelocity == other.TargetVelocity &&
            Duration.Equals(other.Duration) &&
            AerialGravityScale.Equals(other.AerialGravityScale) &&
            IsAerial == other.IsAerial &&
            IsBlocked == other.IsBlocked &&
            FeedbackId == other.FeedbackId;

        public override bool Equals(object obj) => obj is CombatKnockBackReceipt other && Equals(other);
        public override int GetHashCode() => (int)ReceiptSequence ^ (int)(Epoch * 397u);
    }

    [Serializable]
    public struct CombatPoiseReceipt : IEquatable<CombatPoiseReceipt>
    {
        public uint ReceiptSequence;
        public uint Epoch;
        public CombatActorId SourceActor;
        public CombatActorId TargetActor;
        public float PoiseDamage;
        public float PoiseBefore;
        public float PoiseAfter;
        public bool IsBrokenAfter;

        public CombatPoiseReceipt(
            uint receiptSequence,
            uint epoch,
            CombatActorId sourceActor,
            CombatActorId targetActor,
            float poiseDamage,
            float poiseBefore,
            float poiseAfter,
            bool isBrokenAfter)
        {
            ReceiptSequence = receiptSequence;
            Epoch = epoch;
            SourceActor = sourceActor;
            TargetActor = targetActor;
            PoiseDamage = poiseDamage;
            PoiseBefore = poiseBefore;
            PoiseAfter = poiseAfter;
            IsBrokenAfter = isBrokenAfter;
        }

        public bool IsValid => ReceiptSequence != 0u;

        public bool Equals(CombatPoiseReceipt other) =>
            ReceiptSequence == other.ReceiptSequence &&
            Epoch == other.Epoch &&
            SourceActor == other.SourceActor &&
            TargetActor == other.TargetActor &&
            PoiseDamage.Equals(other.PoiseDamage) &&
            PoiseBefore.Equals(other.PoiseBefore) &&
            PoiseAfter.Equals(other.PoiseAfter) &&
            IsBrokenAfter == other.IsBrokenAfter;

        public override bool Equals(object obj) => obj is CombatPoiseReceipt other && Equals(other);
        public override int GetHashCode() => (int)ReceiptSequence ^ (int)(Epoch * 397u);
    }

    [Serializable]
    public struct CombatParryReceipt : IEquatable<CombatParryReceipt>
    {
        public uint ReceiptSequence;
        public uint Epoch;
        public CombatActorId DefenderActor;
        public CombatActorId AttackerActor;
        public CombatParryKind DefenderKind;
        public CombatParryKind AttackerKind;
        public int WindowVersion;
        public CombatVector3 ContactPoint;

        public CombatParryReceipt(
            uint receiptSequence,
            uint epoch,
            CombatActorId defenderActor,
            CombatActorId attackerActor,
            CombatParryKind defenderKind,
            CombatParryKind attackerKind,
            int windowVersion,
            CombatVector3 contactPoint)
        {
            ReceiptSequence = receiptSequence;
            Epoch = epoch;
            DefenderActor = defenderActor;
            AttackerActor = attackerActor;
            DefenderKind = defenderKind;
            AttackerKind = attackerKind;
            WindowVersion = windowVersion;
            ContactPoint = contactPoint;
        }

        public bool IsValid => ReceiptSequence != 0u;

        public bool Equals(CombatParryReceipt other) =>
            ReceiptSequence == other.ReceiptSequence &&
            Epoch == other.Epoch &&
            DefenderActor == other.DefenderActor &&
            AttackerActor == other.AttackerActor &&
            DefenderKind == other.DefenderKind &&
            AttackerKind == other.AttackerKind &&
            WindowVersion == other.WindowVersion &&
            ContactPoint == other.ContactPoint;

        public override bool Equals(object obj) => obj is CombatParryReceipt other && Equals(other);
        public override int GetHashCode() => (int)ReceiptSequence ^ (int)(Epoch * 397u);
    }

    /// <summary>
    /// Wire-friendly and Unity-serializable authoritative combat state snapshot for multiplayer
    /// replication and deterministic prediction reconciliation (including full knockback decay/air-stall/receipt state).
    /// </summary>
    [Serializable]
    public struct CombatActorSnapshot
    {
        public uint Tick;
        public uint Epoch;
        public uint AuthorityRevision;
        public CombatActorId ActorId;
        public float Health;
        public float MaxHealth;
        public float Shield;
        public float MaxShield;
        public float Poise;
        public float MaxPoise;
        public byte SuperArmorLevel;
        public bool IsDodging;
        public bool IsImmune;
        public bool HasVisibleImmunity;
        public bool IsPoiseBroken;
        public bool IsDead;
        public bool IsKnockedBack;
        public float KnockBackRemainingSeconds;
        public float KnockBackStartTime;
        public bool KnockBackOwnsGravity;
        public float KnockBackContinuousDecay;
        public int KnockBackAirProtectCounter;
        public float KnockBackAirborneStallTime;
        public uint KnockBackReceiptSequenceState;
        public CombatKnockBackReceipt LastKnockBackReceipt;
        public uint InvulnerableUntilTick;
    }
}
