using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat
{
    [Serializable]
    public struct PartAnchorBindingConfig
    {
        public string RoleKey;
        public string AnchorId;
    }

    [Serializable]
    public sealed class PartSlotConfig
    {
        public string SlotId;
        public string GroupId;
        public PartRole Role = PartRole.Auxiliary;
        public string InitialAnchorId;
        public string HomeAnchorId;
        public int DirectionSign = 1;
        public PartAttackSourcePolicy AttackSourcePolicy = PartAttackSourcePolicy.Unspecified;
        public List<PartAnchorBindingConfig> RoleAnchors = new();

        public PartSlotSpec ToSpec()
        {
            var bindings = RoleAnchors != null && RoleAnchors.Count > 0
                ? new PartAnchorBinding[RoleAnchors.Count]
                : Array.Empty<PartAnchorBinding>();
            for (int i = 0; i < bindings.Length; i++)
                bindings[i] = new PartAnchorBinding(RoleAnchors[i].RoleKey, RoleAnchors[i].AnchorId);

            return new PartSlotSpec(
                SlotId,
                GroupId,
                Role,
                InitialAnchorId,
                HomeAnchorId,
                DirectionSign,
                bindings,
                AttackSourcePolicy);
        }
    }

    [Serializable]
    public struct PartConditionClauseConfig
    {
        public PartConditionKind Kind;
        public string TargetKey;
        public PartComparisonOp Comparison;
        public float Value;

        public PartConditionClause ToClause() => new(Kind, TargetKey, Comparison, Value);
    }

    [Serializable]
    public sealed class PartConditionGroupConfig
    {
        public List<PartConditionClauseConfig> AllClauses = new();

        public PartConditionGroup ToGroup()
        {
            if (AllClauses == null || AllClauses.Count == 0)
                return new PartConditionGroup(Array.Empty<PartConditionClause>());
            var clauses = new PartConditionClause[AllClauses.Count];
            for (int i = 0; i < AllClauses.Count; i++)
                clauses[i] = AllClauses[i].ToClause();
            return new PartConditionGroup(clauses);
        }
    }

    [Serializable]
    public sealed class PartConditionConfig
    {
        public bool EmptyIsTrue;
        public List<PartConditionGroupConfig> AnyOfGroups = new();

        public PartConditionSpec ToSpec()
        {
            if (AnyOfGroups == null || AnyOfGroups.Count == 0)
                return EmptyIsTrue ? PartConditionSpec.AlwaysTrue : PartConditionSpec.AlwaysFalse;

            var groups = new PartConditionGroup[AnyOfGroups.Count];
            for (int i = 0; i < AnyOfGroups.Count; i++)
                groups[i] = AnyOfGroups[i]?.ToGroup() ?? new PartConditionGroup(Array.Empty<PartConditionClause>());
            return new PartConditionSpec(groups, EmptyIsTrue);
        }
    }

    [Serializable]
    public sealed class PartInterruptRuleConfig
    {
        public string RuleId;
        public string TargetStateKey;
        public int Priority;
        public List<int> ActivePhases = new();
        public PartConditionConfig Condition = new();
        public string ConsumeBreakGroupId;
        public bool TriggerOncePerEncounter;
        public bool IsDeathRule;

        public PartInterruptRule ToRule()
        {
            int[] phases = ActivePhases != null && ActivePhases.Count > 0
                ? ActivePhases.ToArray()
                : Array.Empty<int>();
            return new PartInterruptRule(
                RuleId,
                TargetStateKey,
                Priority,
                phases,
                Condition?.ToSpec() ?? PartConditionSpec.AlwaysFalse,
                ConsumeBreakGroupId,
                TriggerOncePerEncounter,
                IsDeathRule);
        }
    }

    /// <summary>
    /// Unity-native ScriptableObject authoring asset defining a multi-part entity's slots,
    /// semantic anchors, default timings, and phase/part-break interrupt rules.
    /// Zero dependency on Odin, DOTween, or consumer game projects.
    /// </summary>
    [CreateAssetMenu(menuName = "ZeroEngine/Combat/MultiPart/Roster Config", fileName = "MultiPartRosterConfig")]
    public sealed class MultiPartRosterConfig : ScriptableObject
    {
        [SerializeField] private string rosterId;
        [SerializeField] private float defaultMoveDuration = 0.5f;
        [SerializeField] private float defaultThrustDuration = 0.7f;
        [SerializeField] private List<PartSlotConfig> parts = new();
        [SerializeField] private List<PartInterruptRuleConfig> interruptRules = new();

        public string RosterId => string.IsNullOrEmpty(rosterId) ? name : rosterId;
        public float DefaultMoveDuration => defaultMoveDuration > 0f ? defaultMoveDuration : 0.5f;
        public float DefaultThrustDuration => defaultThrustDuration > 0f ? defaultThrustDuration : 0.7f;
        public IReadOnlyList<PartSlotConfig> Parts => parts;
        public IReadOnlyList<PartInterruptRuleConfig> InterruptRules => interruptRules;

        public PartRosterDefinition BuildDefinition()
        {
            var slotSpecs = new PartSlotSpec[parts != null ? parts.Count : 0];
            for (int i = 0; i < slotSpecs.Length; i++)
                slotSpecs[i] = parts[i]?.ToSpec() ?? new PartSlotSpec(string.Empty);

            var ruleSpecs = new PartInterruptRule[interruptRules != null ? interruptRules.Count : 0];
            for (int i = 0; i < ruleSpecs.Length; i++)
                ruleSpecs[i] = interruptRules[i]?.ToRule() ?? new PartInterruptRule(string.Empty, string.Empty, 0, Array.Empty<int>(), PartConditionSpec.AlwaysFalse);

            return new PartRosterDefinition(
                RosterId,
                slotSpecs,
                ruleSpecs,
                DefaultMoveDuration,
                DefaultThrustDuration);
        }

        public void Configure(
            string id,
            float moveDuration,
            float thrustDuration,
            IEnumerable<PartSlotConfig> slotConfigs,
            IEnumerable<PartInterruptRuleConfig> ruleConfigs)
        {
            rosterId = id ?? string.Empty;
            defaultMoveDuration = moveDuration > 0f ? moveDuration : 0.5f;
            defaultThrustDuration = thrustDuration > 0f ? thrustDuration : 0.7f;
            parts = slotConfigs != null ? new List<PartSlotConfig>(slotConfigs) : new List<PartSlotConfig>();
            interruptRules = ruleConfigs != null ? new List<PartInterruptRuleConfig>(ruleConfigs) : new List<PartInterruptRuleConfig>();
        }
    }
}
