using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.MultiPart
{
    public enum PartRole
    {
        Core = 0,
        Destructible = 1,
        Weapon = 2,
        Auxiliary = 3
    }

    /// <summary>
    /// Controls which logical actor owns attack stats, buffs, and thorns/reflect damage
    /// when a multi-part slot delivers melee or beam/projectile attacks.
    /// </summary>
    public enum PartAttackSourcePolicy : byte
    {
        /// <summary>Inherit role default (Weapon/Core/Auxiliary -> Owner; Destructible -> host fallback).</summary>
        Unspecified = 0,
        /// <summary>Logical owner (Boss/Root entity) owns stats and receives reflect/kill attribution.</summary>
        Owner = 1,
        /// <summary>The part itself owns independent combat stats and receives reflect attribution (e.g. autonomous turret).</summary>
        Part = 2
    }

    public enum PartSelectionMode
    {
        AliveRandom = 0,
        FirstAlive = 1,
        ExplicitSlot = 2
    }

    public enum PartComparisonOp
    {
        LessOrEqual = 0,
        LessThan = 1,
        GreaterOrEqual = 2,
        GreaterThan = 3,
        Equal = 4
    }

    public enum PartConditionKind
    {
        OwnerHealthRatio = 0,
        OwnerHealthValue = 1,
        GroupAliveCount = 2,
        GroupBrokenCount = 3,
        SlotAlive = 4,
        SlotBroken = 5,
        HasUnconsumedBreakInGroup = 6,
        HasSelectedPart = 7
    }

    public enum CombatCuePhase
    {
        Anticipate = 0,
        Lock = 1,
        Active = 2,
        End = 3,
        Impact = 4,
        Pulse = 5
    }

    public interface IMultiPartRandom
    {
        int NextInt(int minInclusive, int maxExclusive);
        float NextFloat(float minInclusive, float maxInclusive);
    }

    public sealed class SystemMultiPartRandom : IMultiPartRandom
    {
        private readonly Random random;

        public SystemMultiPartRandom()
        {
            random = new Random();
        }

        public SystemMultiPartRandom(int seed)
        {
            random = new Random(seed);
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            return random.Next(minInclusive, maxExclusive);
        }

        public float NextFloat(float minInclusive, float maxInclusive)
        {
            if (maxInclusive <= minInclusive) return minInclusive;
            return minInclusive + (float)(random.NextDouble() * (maxInclusive - minInclusive));
        }
    }

    public readonly struct PartAnchorBinding
    {
        public string RoleKey { get; }
        public string AnchorId { get; }

        public PartAnchorBinding(string roleKey, string anchorId)
        {
            RoleKey = roleKey ?? string.Empty;
            AnchorId = anchorId ?? string.Empty;
        }
    }

    public sealed class PartSlotSpec
    {
        public string SlotId { get; }
        public string GroupId { get; }
        public PartRole Role { get; }
        public string InitialAnchorId { get; }
        public string HomeAnchorId { get; }
        public int DirectionSign { get; }
        public IReadOnlyList<PartAnchorBinding> RoleAnchors { get; }
        public PartAttackSourcePolicy AttackSourcePolicy { get; }

        public PartSlotSpec(
            string slotId,
            string groupId = "",
            PartRole role = PartRole.Auxiliary,
            string initialAnchorId = "",
            string homeAnchorId = "",
            int directionSign = 1,
            IReadOnlyList<PartAnchorBinding> roleAnchors = null)
            : this(slotId, groupId, role, initialAnchorId, homeAnchorId, directionSign, roleAnchors, PartAttackSourcePolicy.Unspecified)
        {
        }

        public PartSlotSpec(
            string slotId,
            string groupId,
            PartRole role,
            string initialAnchorId,
            string homeAnchorId,
            int directionSign,
            IReadOnlyList<PartAnchorBinding> roleAnchors,
            PartAttackSourcePolicy attackSourcePolicy)
        {
            SlotId = slotId ?? string.Empty;
            GroupId = groupId ?? string.Empty;
            Role = role;
            InitialAnchorId = initialAnchorId ?? string.Empty;
            HomeAnchorId = homeAnchorId ?? string.Empty;
            DirectionSign = directionSign == 0 ? 1 : (directionSign > 0 ? 1 : -1);
            RoleAnchors = roleAnchors ?? Array.Empty<PartAnchorBinding>();
            AttackSourcePolicy = attackSourcePolicy;
        }

        /// <summary>
        /// Resolves the effective attack source policy for this slot.
        /// Weapon/Core/Auxiliary default to <see cref="PartAttackSourcePolicy.Owner"/>;
        /// Destructible parts with <see cref="PartAttackSourcePolicy.Unspecified"/> use <paramref name="destructibleUnspecifiedFallback"/>.
        /// </summary>
        public PartAttackSourcePolicy ResolveEffectiveAttackSourcePolicy(
            PartAttackSourcePolicy destructibleUnspecifiedFallback = PartAttackSourcePolicy.Owner)
        {
            if (AttackSourcePolicy != PartAttackSourcePolicy.Unspecified)
                return AttackSourcePolicy;

            if (Role == PartRole.Destructible)
                return destructibleUnspecifiedFallback == PartAttackSourcePolicy.Unspecified
                    ? PartAttackSourcePolicy.Owner
                    : destructibleUnspecifiedFallback;

            return PartAttackSourcePolicy.Owner;
        }

        public string ResolveRoleAnchor(string roleKey)
        {
            if (string.IsNullOrEmpty(roleKey)) return string.Empty;
            if (string.Equals(roleKey, "home", StringComparison.OrdinalIgnoreCase))
                return HomeAnchorId;
            if (string.Equals(roleKey, "initial", StringComparison.OrdinalIgnoreCase))
                return InitialAnchorId;

            for (int i = 0; i < RoleAnchors.Count; i++)
            {
                if (string.Equals(RoleAnchors[i].RoleKey, roleKey, StringComparison.Ordinal))
                    return RoleAnchors[i].AnchorId;
            }
            return string.Empty;
        }
    }

    public readonly struct PartConditionClause
    {
        public PartConditionKind Kind { get; }
        public string TargetKey { get; }
        public PartComparisonOp Comparison { get; }
        public float Value { get; }

        public PartConditionClause(
            PartConditionKind kind,
            string targetKey = "",
            PartComparisonOp comparison = PartComparisonOp.GreaterOrEqual,
            float value = 0f)
        {
            Kind = kind;
            TargetKey = targetKey ?? string.Empty;
            Comparison = comparison;
            Value = value;
        }
    }

    public sealed class PartConditionGroup
    {
        public IReadOnlyList<PartConditionClause> AllClauses { get; }

        public PartConditionGroup(params PartConditionClause[] clauses)
        {
            AllClauses = clauses ?? Array.Empty<PartConditionClause>();
        }

        public PartConditionGroup(IReadOnlyList<PartConditionClause> clauses)
        {
            AllClauses = clauses ?? Array.Empty<PartConditionClause>();
        }
    }

    /// <summary>
    /// Two-level disjunctive normal form (OR of AND-groups). Empty groups evaluate to false unless EmptyIsTrue is set.
    /// </summary>
    public sealed class PartConditionSpec
    {
        public static readonly PartConditionSpec AlwaysFalse = new(Array.Empty<PartConditionGroup>(), emptyIsTrue: false);
        public static readonly PartConditionSpec AlwaysTrue = new(Array.Empty<PartConditionGroup>(), emptyIsTrue: true);

        public IReadOnlyList<PartConditionGroup> AnyOfGroups { get; }
        public bool EmptyIsTrue { get; }

        public PartConditionSpec(IReadOnlyList<PartConditionGroup> anyOfGroups, bool emptyIsTrue = false)
        {
            AnyOfGroups = anyOfGroups ?? Array.Empty<PartConditionGroup>();
            EmptyIsTrue = emptyIsTrue;
        }

        public static PartConditionSpec AllOf(params PartConditionClause[] clauses)
        {
            if (clauses == null || clauses.Length == 0) return AlwaysTrue;
            return new PartConditionSpec(new[] { new PartConditionGroup(clauses) }, emptyIsTrue: false);
        }

        public static PartConditionSpec AnyOf(params PartConditionGroup[] groups)
        {
            if (groups == null || groups.Length == 0) return AlwaysFalse;
            return new PartConditionSpec(groups, emptyIsTrue: false);
        }
    }

    public sealed class PartInterruptRule
    {
        public string RuleId { get; }
        public string TargetStateKey { get; }
        public int Priority { get; }
        public IReadOnlyList<int> ActivePhases { get; }
        public PartConditionSpec Condition { get; }
        public string ConsumeBreakGroupId { get; }
        public bool TriggerOncePerEncounter { get; }
        public bool IsDeathRule { get; }

        public PartInterruptRule(
            string ruleId,
            string targetStateKey,
            int priority,
            IReadOnlyList<int> activePhases,
            PartConditionSpec condition,
            string consumeBreakGroupId = "",
            bool triggerOncePerEncounter = false,
            bool isDeathRule = false)
        {
            RuleId = ruleId ?? string.Empty;
            TargetStateKey = targetStateKey ?? string.Empty;
            Priority = priority;
            ActivePhases = activePhases ?? Array.Empty<int>();
            Condition = condition ?? PartConditionSpec.AlwaysFalse;
            ConsumeBreakGroupId = consumeBreakGroupId ?? string.Empty;
            TriggerOncePerEncounter = triggerOncePerEncounter;
            IsDeathRule = isDeathRule;
        }

        public bool AppliesToPhase(int phase)
        {
            if (ActivePhases == null || ActivePhases.Count == 0) return true;
            for (int i = 0; i < ActivePhases.Count; i++)
            {
                if (ActivePhases[i] == phase) return true;
            }
            return false;
        }
    }

    public sealed class PartRosterDefinition
    {
        public string RosterId { get; }
        public float DefaultMoveDuration { get; }
        public float DefaultThrustDuration { get; }
        public IReadOnlyList<PartSlotSpec> Parts { get; }
        public IReadOnlyList<PartInterruptRule> InterruptRules { get; }

        public PartRosterDefinition(
            string rosterId,
            IReadOnlyList<PartSlotSpec> parts,
            IReadOnlyList<PartInterruptRule> interruptRules = null,
            float defaultMoveDuration = 0.5f,
            float defaultThrustDuration = 0.7f)
        {
            RosterId = rosterId ?? string.Empty;
            Parts = parts ?? Array.Empty<PartSlotSpec>();
            InterruptRules = interruptRules ?? Array.Empty<PartInterruptRule>();
            DefaultMoveDuration = defaultMoveDuration > 0f ? defaultMoveDuration : 0.5f;
            DefaultThrustDuration = defaultThrustDuration > 0f ? defaultThrustDuration : 0.7f;
        }
    }

    public readonly struct CombatCue
    {
        public long InstanceId { get; }
        public int Generation { get; }
        public string CueId { get; }
        public string PartSlotId { get; }
        public CombatCuePhase Phase { get; }
        public double StartTime { get; }
        public float Duration { get; }
        public string PresentationKey { get; }
        public bool FollowPart { get; }
        public float FloatParam { get; }

        public CombatCue(
            long instanceId,
            int generation,
            string cueId,
            string partSlotId,
            CombatCuePhase phase,
            double startTime,
            float duration,
            string presentationKey = "",
            bool followPart = false,
            float floatParam = 0f)
        {
            InstanceId = instanceId;
            Generation = generation;
            CueId = cueId ?? string.Empty;
            PartSlotId = partSlotId ?? string.Empty;
            Phase = phase;
            StartTime = startTime;
            Duration = duration < 0f ? 0f : duration;
            PresentationKey = presentationKey ?? string.Empty;
            FollowPart = followPart;
            FloatParam = floatParam;
        }
    }
}
