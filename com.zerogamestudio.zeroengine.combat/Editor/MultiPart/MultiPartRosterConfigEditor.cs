using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Editor
{
    /// <summary>
    /// Zero-Odin custom inspector for <see cref="MultiPartRosterConfig"/>.
    /// Displays live inline validation diagnostics, effective AttackSourcePolicy per slot,
    /// and anchor/slot summary helpers.
    /// </summary>
    [CustomEditor(typeof(MultiPartRosterConfig))]
    public sealed class MultiPartRosterConfigEditor : UnityEditor.Editor
    {
        private bool showSlotSummary = true;

        public override void OnInspectorGUI()
        {
            var roster = (MultiPartRosterConfig)target;
            DrawValidationBanner(roster);
            DrawSlotSummary(roster);
            EditorGUILayout.Space(4f);
            DrawDefaultInspector();
        }

        private void DrawValidationBanner(MultiPartRosterConfig roster)
        {
            var issues = MultiPartConfigValidator.ValidateRoster(roster);
            if (issues.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    $"MultiPart Roster '{roster.RosterId}' valid ({roster.Parts.Count} slots, {roster.InterruptRules.Count} interrupt rules).",
                    MessageType.Info);
                return;
            }

            int errors = 0;
            int warnings = 0;
            for (int i = 0; i < issues.Count; i++)
            {
                if (issues[i].Severity == MultiPartValidationSeverity.Error) errors++;
                else warnings++;
            }

            var messageType = errors > 0 ? MessageType.Error : MessageType.Warning;
            var lines = new List<string>(Math.Min(issues.Count + 1, 7))
            {
                $"Validation: {errors} error(s), {warnings} warning(s)."
            };
            int shown = Math.Min(issues.Count, 5);
            for (int i = 0; i < shown; i++)
                lines.Add($"[{issues[i].Code}] {issues[i].Message}");
            if (issues.Count > shown)
                lines.Add($"... (+{issues.Count - shown} more)");

            EditorGUILayout.HelpBox(string.Join("\n", lines), messageType);
        }

        private void DrawSlotSummary(MultiPartRosterConfig roster)
        {
            if (roster.Parts == null || roster.Parts.Count == 0) return;
            showSlotSummary = EditorGUILayout.Foldout(showSlotSummary, $"Slot Attribution & Anchor Overview ({roster.Parts.Count})", true);
            if (!showSlotSummary) return;

            using (new EditorGUI.IndentLevelScope())
            {
                for (int i = 0; i < roster.Parts.Count; i++)
                {
                    var part = roster.Parts[i];
                    if (part == null) continue;
                    var spec = part.ToSpec();
                    var effectivePolicy = spec.ResolveEffectiveAttackSourcePolicy();
                    string policyLabel = part.AttackSourcePolicy == PartAttackSourcePolicy.Unspecified
                        ? $"Auto -> {effectivePolicy}"
                        : effectivePolicy.ToString();
                    string home = string.IsNullOrEmpty(part.HomeAnchorId) ? "-" : part.HomeAnchorId;
                    string group = string.IsNullOrEmpty(part.GroupId) ? "-" : part.GroupId;
                    EditorGUILayout.LabelField(
                        $"{(string.IsNullOrEmpty(part.SlotId) ? $"<slot {i}>" : part.SlotId)}",
                        $"Role={part.Role} | Group={group} | Source={policyLabel} | Home={home}",
                        EditorStyles.miniLabel);
                }
            }
        }

        /// <summary>
        /// Collects deduplicated SlotIds, GroupIds, and AnchorIds authored in <paramref name="roster"/>
        /// for dropdown authoring pickers in choreography editors and validation tools.
        /// </summary>
        public static void CollectCatalog(
            MultiPartRosterConfig roster,
            List<string> slotIds,
            List<string> groupIds,
            List<string> anchorIds)
        {
            slotIds?.Clear();
            groupIds?.Clear();
            anchorIds?.Clear();
            if (!roster || roster.Parts == null) return;

            var seenSlots = new HashSet<string>(StringComparer.Ordinal);
            var seenGroups = new HashSet<string>(StringComparer.Ordinal);
            var seenAnchors = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < roster.Parts.Count; i++)
            {
                var part = roster.Parts[i];
                if (part == null) continue;

                if (slotIds != null && !string.IsNullOrWhiteSpace(part.SlotId) && seenSlots.Add(part.SlotId))
                    slotIds.Add(part.SlotId);
                if (groupIds != null && !string.IsNullOrWhiteSpace(part.GroupId) && seenGroups.Add(part.GroupId))
                    groupIds.Add(part.GroupId);
                if (anchorIds != null && !string.IsNullOrWhiteSpace(part.InitialAnchorId) && seenAnchors.Add(part.InitialAnchorId))
                    anchorIds.Add(part.InitialAnchorId);
                if (anchorIds != null && !string.IsNullOrWhiteSpace(part.HomeAnchorId) && seenAnchors.Add(part.HomeAnchorId))
                    anchorIds.Add(part.HomeAnchorId);

                if (anchorIds != null && part.RoleAnchors != null)
                {
                    for (int r = 0; r < part.RoleAnchors.Count; r++)
                    {
                        string aid = part.RoleAnchors[r].AnchorId;
                        if (!string.IsNullOrWhiteSpace(aid) && seenAnchors.Add(aid))
                            anchorIds.Add(aid);
                    }
                }
            }

            slotIds?.Sort(StringComparer.Ordinal);
            groupIds?.Sort(StringComparer.Ordinal);
            anchorIds?.Sort(StringComparer.Ordinal);
        }
    }
}
