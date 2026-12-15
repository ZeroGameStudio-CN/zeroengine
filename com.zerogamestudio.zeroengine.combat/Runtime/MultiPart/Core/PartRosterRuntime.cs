using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.MultiPart
{
    /// <summary>
    /// Pure C# runtime tracking multi-part slot health, destructible break events,
    /// generation-guarded event consumption, interrupt rule evaluation, and deterministic anchor shuffling.
    /// </summary>
    public sealed class PartRosterRuntime
    {
        private sealed class PartState
        {
            public PartSlotSpec Spec;
            public bool IsAlive = true;
            public bool IsActive = true;
            public float CurrentHealth = 1f;
            public float MaxHealth = 1f;
            public bool HasEverBeenAlive;
            public bool UnconsumedBreak;
        }

        private readonly PartRosterDefinition definition;
        private readonly Dictionary<string, PartState> partsById = new(StringComparer.Ordinal);
        private readonly List<PartState> orderedParts = new();
        private readonly List<PartInterruptRule> sortedRules = new();
        private readonly HashSet<string> consumedEncounterRules = new(StringComparer.Ordinal);
        private readonly List<string> scratchSlots = new(8);
        private readonly List<string> scratchAnchors = new(8);

        public PartRosterDefinition Definition => definition;
        public int EncounterGeneration { get; private set; }

        public PartRosterRuntime(PartRosterDefinition definition)
        {
            this.definition = definition ?? throw new ArgumentNullException(nameof(definition));

            for (int i = 0; i < definition.Parts.Count; i++)
            {
                var spec = definition.Parts[i];
                if (spec == null || string.IsNullOrEmpty(spec.SlotId)) continue;
                if (partsById.ContainsKey(spec.SlotId)) continue;

                var state = new PartState
                {
                    Spec = spec,
                    IsAlive = true,
                    IsActive = true,
                    CurrentHealth = 1f,
                    MaxHealth = 1f,
                    HasEverBeenAlive = true,
                    UnconsumedBreak = false
                };
                partsById.Add(spec.SlotId, state);
                orderedParts.Add(state);
            }

            for (int i = 0; i < definition.InterruptRules.Count; i++)
            {
                var rule = definition.InterruptRules[i];
                if (rule != null) sortedRules.Add(rule);
            }

            // Stable priority ordering: lower Priority value wins first.
            sortedRules.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        }

        public void BeginEncounter(int generation)
        {
            EncounterGeneration = generation;
            consumedEncounterRules.Clear();
            for (int i = 0; i < orderedParts.Count; i++)
            {
                var state = orderedParts[i];
                state.IsAlive = true;
                state.IsActive = true;
                state.CurrentHealth = state.MaxHealth > 0f ? state.MaxHealth : 1f;
                state.HasEverBeenAlive = true;
                state.UnconsumedBreak = false;
            }
        }

        public bool TryGetSpec(string slotId, out PartSlotSpec spec)
        {
            if (!string.IsNullOrEmpty(slotId) && partsById.TryGetValue(slotId, out var state))
            {
                spec = state.Spec;
                return true;
            }
            spec = null;
            return false;
        }

        public void ReportPartHealth(string slotId, float currentHealth, float maxHealth, bool activeInScene = true)
        {
            if (string.IsNullOrEmpty(slotId) || !partsById.TryGetValue(slotId, out var state)) return;

            bool wasAlive = state.IsAlive;
            state.IsActive = activeInScene;
            state.MaxHealth = maxHealth > 0f ? maxHealth : state.MaxHealth;
            state.CurrentHealth = activeInScene ? Math.Max(0f, currentHealth) : 0f;
            state.IsAlive = activeInScene && state.CurrentHealth > 0f;

            if (state.IsAlive)
            {
                state.HasEverBeenAlive = true;
            }
            else if (wasAlive && state.HasEverBeenAlive)
            {
                state.UnconsumedBreak = true;
            }
        }

        public bool IsPartAlive(string slotId)
        {
            return !string.IsNullOrEmpty(slotId) && partsById.TryGetValue(slotId, out var state) && state.IsAlive;
        }

        public float GetPartHealth(string slotId)
        {
            return !string.IsNullOrEmpty(slotId) && partsById.TryGetValue(slotId, out var state)
                ? state.CurrentHealth
                : 0f;
        }

        public int GetPartDirectionSign(string slotId)
        {
            return !string.IsNullOrEmpty(slotId) && partsById.TryGetValue(slotId, out var state)
                ? state.Spec.DirectionSign
                : 1;
        }

        public string ResolveRoleAnchor(string slotId, string roleKey)
        {
            if (string.IsNullOrEmpty(slotId) || !partsById.TryGetValue(slotId, out var state))
                return string.Empty;
            return state.Spec.ResolveRoleAnchor(roleKey);
        }

        public int GetGroupAliveCount(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return 0;
            int count = 0;
            for (int i = 0; i < orderedParts.Count; i++)
            {
                var state = orderedParts[i];
                if (string.Equals(state.Spec.GroupId, groupId, StringComparison.Ordinal) && state.IsAlive)
                    count++;
            }
            return count;
        }

        public int GetGroupBrokenCount(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return 0;
            int count = 0;
            for (int i = 0; i < orderedParts.Count; i++)
            {
                var state = orderedParts[i];
                if (string.Equals(state.Spec.GroupId, groupId, StringComparison.Ordinal) && !state.IsAlive)
                    count++;
            }
            return count;
        }

        public bool HasUnconsumedBreakInGroup(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return false;
            for (int i = 0; i < orderedParts.Count; i++)
            {
                var state = orderedParts[i];
                if (string.Equals(state.Spec.GroupId, groupId, StringComparison.Ordinal) && state.UnconsumedBreak)
                    return true;
            }
            return false;
        }

        public void ConsumeBreaksInGroup(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return;
            for (int i = 0; i < orderedParts.Count; i++)
            {
                var state = orderedParts[i];
                if (string.Equals(state.Spec.GroupId, groupId, StringComparison.Ordinal))
                    state.UnconsumedBreak = false;
            }
        }

        public void GetAllSlots(List<string> output)
        {
            if (output == null) return;
            output.Clear();
            for (int i = 0; i < orderedParts.Count; i++)
                output.Add(orderedParts[i].Spec.SlotId);
        }

        public void GetGroupSlots(string groupId, List<string> output, bool aliveOnly = false)
        {
            if (output == null) return;
            output.Clear();
            if (string.IsNullOrEmpty(groupId)) return;
            for (int i = 0; i < orderedParts.Count; i++)
            {
                var state = orderedParts[i];
                if (!string.Equals(state.Spec.GroupId, groupId, StringComparison.Ordinal)) continue;
                if (aliveOnly && !state.IsAlive) continue;
                output.Add(state.Spec.SlotId);
            }
        }

        public bool TrySelectPart(string groupId, PartSelectionMode mode, string explicitSlotId, IMultiPartRandom rng, out string selectedSlotId)
        {
            selectedSlotId = string.Empty;
            if (mode == PartSelectionMode.ExplicitSlot)
            {
                if (!string.IsNullOrEmpty(explicitSlotId) && partsById.ContainsKey(explicitSlotId))
                {
                    selectedSlotId = explicitSlotId;
                    return true;
                }
                return false;
            }

            scratchSlots.Clear();
            GetGroupSlots(groupId, scratchSlots, aliveOnly: true);
            if (scratchSlots.Count == 0) return false;

            if (mode == PartSelectionMode.FirstAlive || scratchSlots.Count == 1 || rng == null)
            {
                selectedSlotId = scratchSlots[0];
                return true;
            }

            int index = rng.NextInt(0, scratchSlots.Count);
            selectedSlotId = scratchSlots[index];
            return true;
        }

        public void AssignShuffledAnchors(
            IReadOnlyList<string> partSlots,
            IReadOnlyList<string> anchorIds,
            IMultiPartRandom rng,
            List<(string PartSlotId, string AnchorId)> output)
        {
            if (output == null) return;
            output.Clear();
            if (partSlots == null || anchorIds == null || partSlots.Count == 0 || anchorIds.Count == 0) return;

            scratchAnchors.Clear();
            for (int i = 0; i < anchorIds.Count; i++)
            {
                if (!string.IsNullOrEmpty(anchorIds[i]))
                    scratchAnchors.Add(anchorIds[i]);
            }

            for (int i = 0; i < partSlots.Count && scratchAnchors.Count > 0; i++)
            {
                string partSlot = partSlots[i];
                if (string.IsNullOrEmpty(partSlot)) continue;
                int index = rng != null ? rng.NextInt(0, scratchAnchors.Count) : 0;
                string anchor = scratchAnchors[index];
                scratchAnchors.RemoveAt(index);
                output.Add((partSlot, anchor));
            }
        }

        public bool EvaluateCondition(
            PartConditionSpec condition,
            float ownerHealth,
            float ownerMaxHealth,
            string selectedSlotId = "")
        {
            if (condition == null) return false;
            if (condition.AnyOfGroups.Count == 0) return condition.EmptyIsTrue;

            float ratio = ownerMaxHealth > 0f ? ownerHealth / ownerMaxHealth : 0f;
            for (int g = 0; g < condition.AnyOfGroups.Count; g++)
            {
                var group = condition.AnyOfGroups[g];
                if (group == null || group.AllClauses.Count == 0) continue;

                bool allMatched = true;
                for (int c = 0; c < group.AllClauses.Count; c++)
                {
                    if (!EvaluateClause(group.AllClauses[c], ownerHealth, ratio, selectedSlotId))
                    {
                        allMatched = false;
                        break;
                    }
                }

                if (allMatched) return true;
            }

            return false;
        }

        public bool TryEvaluateDeathInterrupt(float ownerHealth, float ownerMaxHealth, out PartInterruptRule matchedRule)
        {
            for (int i = 0; i < sortedRules.Count; i++)
            {
                var rule = sortedRules[i];
                if (!rule.IsDeathRule) continue;
                if (rule.TriggerOncePerEncounter && consumedEncounterRules.Contains(rule.RuleId)) continue;
                if (EvaluateCondition(rule.Condition, ownerHealth, ownerMaxHealth))
                {
                    matchedRule = rule;
                    return true;
                }
            }
            matchedRule = null;
            return false;
        }

        public bool TryEvaluateInterrupts(
            int currentPhase,
            float ownerHealth,
            float ownerMaxHealth,
            bool includePhaseRules,
            out PartInterruptRule matchedRule)
        {
            for (int i = 0; i < sortedRules.Count; i++)
            {
                var rule = sortedRules[i];
                if (!includePhaseRules && !rule.IsDeathRule) continue;
                if (!rule.AppliesToPhase(currentPhase)) continue;
                if (rule.TriggerOncePerEncounter && consumedEncounterRules.Contains(rule.RuleId)) continue;
                if (EvaluateCondition(rule.Condition, ownerHealth, ownerMaxHealth))
                {
                    matchedRule = rule;
                    return true;
                }
            }

            matchedRule = null;
            return false;
        }

        /// <summary>
        /// Must be called only after the host FSM confirms entry into the rule's target state.
        /// </summary>
        public void CommitInterruptEntered(string ruleId)
        {
            if (string.IsNullOrEmpty(ruleId)) return;
            for (int i = 0; i < sortedRules.Count; i++)
            {
                var rule = sortedRules[i];
                if (!string.Equals(rule.RuleId, ruleId, StringComparison.Ordinal)) continue;
                if (rule.TriggerOncePerEncounter)
                    consumedEncounterRules.Add(rule.RuleId);
                if (!string.IsNullOrEmpty(rule.ConsumeBreakGroupId))
                    ConsumeBreaksInGroup(rule.ConsumeBreakGroupId);
                return;
            }
        }

        private bool EvaluateClause(PartConditionClause clause, float ownerHealth, float ownerHealthRatio, string selectedSlotId)
        {
            switch (clause.Kind)
            {
                case PartConditionKind.OwnerHealthRatio:
                    return Compare(ownerHealthRatio, clause.Comparison, clause.Value);
                case PartConditionKind.OwnerHealthValue:
                    return Compare(ownerHealth, clause.Comparison, clause.Value);
                case PartConditionKind.GroupAliveCount:
                    return Compare(GetGroupAliveCount(clause.TargetKey), clause.Comparison, clause.Value);
                case PartConditionKind.GroupBrokenCount:
                    return Compare(GetGroupBrokenCount(clause.TargetKey), clause.Comparison, clause.Value);
                case PartConditionKind.SlotAlive:
                    return IsPartAlive(clause.TargetKey) == (clause.Value >= 0.5f);
                case PartConditionKind.SlotBroken:
                    return (!IsPartAlive(clause.TargetKey)) == (clause.Value >= 0.5f);
                case PartConditionKind.HasUnconsumedBreakInGroup:
                    return HasUnconsumedBreakInGroup(clause.TargetKey) == (clause.Value >= 0.5f);
                case PartConditionKind.HasSelectedPart:
                    return (!string.IsNullOrEmpty(selectedSlotId)) == (clause.Value >= 0.5f);
                default:
                    return false;
            }
        }

        private static bool Compare(float actual, PartComparisonOp op, float expected)
        {
            const float Epsilon = 0.0001f;
            return op switch
            {
                PartComparisonOp.LessOrEqual => actual <= expected + Epsilon,
                PartComparisonOp.LessThan => actual < expected - Epsilon,
                PartComparisonOp.GreaterOrEqual => actual >= expected - Epsilon,
                PartComparisonOp.GreaterThan => actual > expected + Epsilon,
                PartComparisonOp.Equal => Math.Abs(actual - expected) <= Epsilon,
                _ => false
            };
        }
    }
}
