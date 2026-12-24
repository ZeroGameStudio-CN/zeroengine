using System;
using System.Collections.Generic;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Editor
{
    public enum MultiPartValidationSeverity
    {
        Warning = 0,
        Error = 1
    }

    public readonly struct MultiPartValidationIssue
    {
        public MultiPartValidationSeverity Severity { get; }
        public string Code { get; }
        public string Message { get; }

        public MultiPartValidationIssue(MultiPartValidationSeverity severity, string code, string message)
        {
            Severity = severity;
            Code = code ?? string.Empty;
            Message = message ?? string.Empty;
        }
    }

    /// <summary>
    /// Static authoring validator for ZE MultiPartRosterConfig and PartChoreographyAsset.
    /// Catches duplicate slots, missing slot/group references, negative durations, and invalid barrage intervals.
    /// </summary>
    public static class MultiPartConfigValidator
    {
        public static List<MultiPartValidationIssue> ValidateRoster(MultiPartRosterConfig roster)
        {
            var issues = new List<MultiPartValidationIssue>();
            if (!roster)
            {
                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "ROSTER_NULL", "MultiPartRosterConfig is null."));
                return issues;
            }

            var seenSlots = new HashSet<string>(StringComparer.Ordinal);
            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            var seenRules = new HashSet<string>(StringComparer.Ordinal);

            if (roster.Parts == null || roster.Parts.Count == 0)
            {
                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "ROSTER_EMPTY", $"Roster '{roster.RosterId}' has no part slots."));
            }
            else
            {
                for (int i = 0; i < roster.Parts.Count; i++)
                {
                    var part = roster.Parts[i];
                    if (part == null || string.IsNullOrWhiteSpace(part.SlotId))
                    {
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "PART_EMPTY_ID", $"Roster '{roster.RosterId}' part[{i}] has an empty SlotId."));
                        continue;
                    }

                    if (!seenSlots.Add(part.SlotId))
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "PART_DUPLICATE_ID", $"Roster '{roster.RosterId}' has duplicate SlotId '{part.SlotId}'."));

                    if (!string.IsNullOrWhiteSpace(part.GroupId))
                        seenGroups.Add(part.GroupId);

                    if (part.Role == PartRole.Weapon && part.AttackSourcePolicy == PartAttackSourcePolicy.Part)
                    {
                        issues.Add(new MultiPartValidationIssue(
                            MultiPartValidationSeverity.Warning,
                            "WEAPON_EXPLICIT_PART_SOURCE",
                            $"Part '{part.SlotId}' has Role=Weapon with AttackSourcePolicy=Part; weapon parts usually inherit Owner stats/reflect unless acting as an autonomous turret."));
                    }

                    if (part.RoleAnchors != null)
                    {
                        var seenRoles = new HashSet<string>(StringComparer.Ordinal);
                        for (int r = 0; r < part.RoleAnchors.Count; r++)
                        {
                            var binding = part.RoleAnchors[r];
                            if (string.IsNullOrWhiteSpace(binding.RoleKey) || string.IsNullOrWhiteSpace(binding.AnchorId))
                            {
                                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "ROLE_ANCHOR_EMPTY", $"Part '{part.SlotId}' roleAnchors[{r}] has empty RoleKey or AnchorId."));
                            }
                            else if (!seenRoles.Add(binding.RoleKey))
                            {
                                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Warning, "ROLE_ANCHOR_DUPLICATE", $"Part '{part.SlotId}' has duplicate RoleKey '{binding.RoleKey}'."));
                            }
                        }
                    }
                }
            }

            if (roster.InterruptRules != null)
            {
                for (int i = 0; i < roster.InterruptRules.Count; i++)
                {
                    var rule = roster.InterruptRules[i];
                    if (rule == null) continue;
                    if (string.IsNullOrWhiteSpace(rule.RuleId))
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "RULE_EMPTY_ID", $"Roster '{roster.RosterId}' interruptRules[{i}] has empty RuleId."));
                    else if (!seenRules.Add(rule.RuleId))
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "RULE_DUPLICATE_ID", $"Roster '{roster.RosterId}' has duplicate RuleId '{rule.RuleId}'."));

                    if (string.IsNullOrWhiteSpace(rule.TargetStateKey))
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "RULE_EMPTY_TARGET", $"Interrupt rule '{rule.RuleId}' has empty TargetStateKey."));

                    ValidateCondition(rule.Condition, $"Rule '{rule.RuleId}'", seenSlots, seenGroups, issues);
                }
            }

            return issues;
        }

        public static List<MultiPartValidationIssue> ValidateChoreography(PartChoreographyAsset asset, MultiPartRosterConfig roster = null)
        {
            var issues = new List<MultiPartValidationIssue>();
            if (!asset)
            {
                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "CHOREO_NULL", "PartChoreographyAsset is null."));
                return issues;
            }

            HashSet<string> knownSlots = null;
            HashSet<string> knownGroups = null;
            if (roster && roster.Parts != null)
            {
                knownSlots = new HashSet<string>(StringComparer.Ordinal);
                knownGroups = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < roster.Parts.Count; i++)
                {
                    var part = roster.Parts[i];
                    if (part == null) continue;
                    if (!string.IsNullOrWhiteSpace(part.SlotId)) knownSlots.Add(part.SlotId);
                    if (!string.IsNullOrWhiteSpace(part.GroupId)) knownGroups.Add(part.GroupId);
                }
            }

            if (asset.Variants == null || asset.Variants.Count == 0)
            {
                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "CHOREO_NO_VARIANTS", $"Choreography '{asset.DefinitionId}' has no variants."));
                return issues;
            }

            for (int v = 0; v < asset.Variants.Count; v++)
            {
                var variant = asset.Variants[v];
                if (variant == null) continue;
                if (variant.Weight <= 0f)
                    issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "VARIANT_NONPOSITIVE_WEIGHT", $"Choreography '{asset.DefinitionId}' variant '{variant.VariantId}' has non-positive weight {variant.Weight}."));

                if (variant.Steps == null || variant.Steps.Count == 0)
                {
                    issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Warning, "VARIANT_EMPTY", $"Choreography '{asset.DefinitionId}' variant '{variant.VariantId}' has no steps."));
                    continue;
                }

                for (int s = 0; s < variant.Steps.Count; s++)
                {
                    var step = variant.Steps[s];
                    if (step == null) continue;
                    string label = $"{asset.DefinitionId}/{variant.VariantId}[{s}]({step.StepKind})";

                    if (step.Duration < 0f || step.DurationMax < 0f || step.AnticipationDuration < 0f || step.BeamDuration < 0f)
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "STEP_NEGATIVE_DURATION", $"{label} contains negative duration."));

                    if (step.DurationMax > 0f && step.DurationMax < step.Duration)
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "STEP_INVALID_RANGE", $"{label} DurationMax ({step.DurationMax}) < Duration ({step.Duration})."));

                    if (knownSlots != null && step.TargetMode == PartTargetMode.ExplicitSlots && step.TargetSlots != null)
                    {
                        for (int t = 0; t < step.TargetSlots.Count; t++)
                        {
                            string slot = step.TargetSlots[t];
                            if (!string.IsNullOrWhiteSpace(slot) && !knownSlots.Contains(slot))
                                issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "STEP_UNKNOWN_SLOT", $"{label} references unknown SlotId '{slot}'."));
                        }
                    }

                    if (knownGroups != null && (step.TargetMode == PartTargetMode.Group || step.StepKind == ChoreographyStepKind.SelectPart))
                    {
                        if (!string.IsNullOrWhiteSpace(step.TargetGroupId) && !knownGroups.Contains(step.TargetGroupId))
                            issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "STEP_UNKNOWN_GROUP", $"{label} references unknown GroupId '{step.TargetGroupId}'."));
                    }

                    if (step.StepKind == ChoreographyStepKind.StaggeredBeamBarrage)
                    {
                        if (step.BarrageShotCount <= 0)
                            issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "BARRAGE_INVALID_SHOTS", $"{label} BarrageShotCount must be > 0."));
                        if (step.BarrageShotInterval <= 0f)
                            issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "BARRAGE_INVALID_INTERVAL", $"{label} BarrageShotInterval must be > 0."));
                        if (step.BarrageTotalDuration <= 0f)
                            issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "BARRAGE_INVALID_DURATION", $"{label} BarrageTotalDuration must be > 0."));
                    }

                    if (step.StepKind == ChoreographyStepKind.EmitAction && string.IsNullOrWhiteSpace(step.ActionKey))
                        issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "ACTION_EMPTY_KEY", $"{label} EmitAction has empty ActionKey."));

                    if (step.StepKind == ChoreographyStepKind.BranchCompleteIf)
                        ValidateCondition(step.GuardCondition, label, knownSlots, knownGroups, issues);
                }
            }

            return issues;
        }

        private static void ValidateCondition(
            PartConditionConfig condition,
            string context,
            HashSet<string> knownSlots,
            HashSet<string> knownGroups,
            List<MultiPartValidationIssue> issues)
        {
            if (condition == null || condition.AnyOfGroups == null) return;
            for (int g = 0; g < condition.AnyOfGroups.Count; g++)
            {
                var group = condition.AnyOfGroups[g];
                if (group?.AllClauses == null) continue;
                for (int c = 0; c < group.AllClauses.Count; c++)
                {
                    var clause = group.AllClauses[c];
                    if (knownSlots != null && (clause.Kind == PartConditionKind.SlotAlive || clause.Kind == PartConditionKind.SlotBroken))
                    {
                        if (!knownSlots.Contains(clause.TargetKey))
                            issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "COND_UNKNOWN_SLOT", $"{context} condition references unknown SlotId '{clause.TargetKey}'."));
                    }
                    if (knownGroups != null && (clause.Kind == PartConditionKind.GroupAliveCount || clause.Kind == PartConditionKind.GroupBrokenCount || clause.Kind == PartConditionKind.HasUnconsumedBreakInGroup))
                    {
                        if (!knownGroups.Contains(clause.TargetKey))
                            issues.Add(new MultiPartValidationIssue(MultiPartValidationSeverity.Error, "COND_UNKNOWN_GROUP", $"{context} condition references unknown GroupId '{clause.TargetKey}'."));
                    }
                }
            }
        }
    }
}
