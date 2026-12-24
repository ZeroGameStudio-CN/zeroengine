using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Editor
{
    /// <summary>
    /// Zero-Odin custom inspector for <see cref="PartChoreographyAsset"/>.
    /// Supports linking a <see cref="MultiPartRosterConfig"/> preview context (via EditorPrefs, never dirtying the asset),
    /// live inline validation diagnostics, SlotId/GroupId/AnchorId dropdown pickers, and a compact step timeline overview.
    /// </summary>
    [CustomEditor(typeof(PartChoreographyAsset))]
    public sealed class PartChoreographyAssetEditor : UnityEditor.Editor
    {
        private const string RosterPrefPrefix = "ZE.Combat.MultiPart.ChoreoPreviewRoster.";

        private MultiPartRosterConfig linkedRoster;
        private readonly List<string> cachedSlots = new();
        private readonly List<string> cachedGroups = new();
        private readonly List<string> cachedAnchors = new();
        private bool showTimeline = true;
        private bool showQuickBinders = true;

        private void OnEnable()
        {
            string key = GetRosterPrefKey();
            if (!string.IsNullOrEmpty(key))
            {
                string guid = EditorPrefs.GetString(key, string.Empty);
                if (!string.IsNullOrEmpty(guid))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(path))
                        linkedRoster = AssetDatabase.LoadAssetAtPath<MultiPartRosterConfig>(path);
                }
            }
        }

        public override void OnInspectorGUI()
        {
            var asset = (PartChoreographyAsset)target;

            using (var check = new EditorGUI.ChangeCheckScope())
            {
                linkedRoster = (MultiPartRosterConfig)EditorGUILayout.ObjectField(
                    new GUIContent("Validation / Picker Roster", "Optional roster used for live SlotId/AnchorId validation and dropdown pickers (stored in EditorPrefs only)."),
                    linkedRoster,
                    typeof(MultiPartRosterConfig),
                    false);
                if (check.changed)
                    SaveLinkedRosterPref(linkedRoster);
            }

            MultiPartRosterConfigEditor.CollectCatalog(linkedRoster, cachedSlots, cachedGroups, cachedAnchors);

            DrawValidationBanner(asset, linkedRoster);
            DrawTimelineSummary(asset);

            if (linkedRoster && (cachedSlots.Count > 0 || cachedAnchors.Count > 0))
                DrawQuickDropdownBinders(asset);

            EditorGUILayout.Space(4f);
            DrawDefaultInspector();
        }

        private void DrawValidationBanner(PartChoreographyAsset asset, MultiPartRosterConfig roster)
        {
            var issues = MultiPartConfigValidator.ValidateChoreography(asset, roster);
            if (issues.Count == 0)
            {
                string rosterSuffix = roster ? $" against roster '{roster.RosterId}'" : " (link a Roster above to validate SlotIds/GroupIds)";
                EditorGUILayout.HelpBox($"Choreography '{asset.DefinitionId}' valid{rosterSuffix}.", MessageType.Info);
                return;
            }

            int errors = 0;
            int warnings = 0;
            for (int i = 0; i < issues.Count; i++)
            {
                if (issues[i].Severity == MultiPartValidationSeverity.Error) errors++;
                else warnings++;
            }

            var lines = new List<string>(Math.Min(issues.Count + 1, 7))
            {
                $"Validation: {errors} error(s), {warnings} warning(s)."
            };
            int shown = Math.Min(issues.Count, 5);
            for (int i = 0; i < shown; i++)
                lines.Add($"[{issues[i].Code}] {issues[i].Message}");
            if (issues.Count > shown)
                lines.Add($"... (+{issues.Count - shown} more)");

            EditorGUILayout.HelpBox(string.Join("\n", lines), errors > 0 ? MessageType.Error : MessageType.Warning);
        }

        private void DrawTimelineSummary(PartChoreographyAsset asset)
        {
            if (asset.Variants == null || asset.Variants.Count == 0) return;
            showTimeline = EditorGUILayout.Foldout(showTimeline, $"Timeline Overview ({asset.Variants.Count} variant(s))", true);
            if (!showTimeline) return;

            using (new EditorGUI.IndentLevelScope())
            {
                for (int v = 0; v < asset.Variants.Count; v++)
                {
                    var variant = asset.Variants[v];
                    if (variant == null) continue;
                    int stepCount = variant.Steps?.Count ?? 0;
                    EditorGUILayout.LabelField($"Variant '{variant.VariantId}' (weight={variant.Weight:0.##}, {stepCount} step(s))", EditorStyles.boldLabel);
                    if (variant.Steps == null) continue;

                    for (int s = 0; s < variant.Steps.Count; s++)
                    {
                        var step = variant.Steps[s];
                        if (step == null) continue;
                        EditorGUILayout.LabelField($"  {s:00}", FormatStepSummary(step), EditorStyles.miniLabel);
                    }
                }
            }
        }

        private void DrawQuickDropdownBinders(PartChoreographyAsset asset)
        {
            var variantsProp = serializedObject.FindProperty("variants");
            if (variantsProp == null || variantsProp.arraySize == 0) return;

            showQuickBinders = EditorGUILayout.Foldout(showQuickBinders, "Quick SlotId / GroupId / AnchorId Pickers", true);
            if (!showQuickBinders) return;

            serializedObject.Update();
            using (new EditorGUI.IndentLevelScope())
            {
                for (int v = 0; v < variantsProp.arraySize; v++)
                {
                    var variantProp = variantsProp.GetArrayElementAtIndex(v);
                    var stepsProp = variantProp.FindPropertyRelative("Steps");
                    if (stepsProp == null) continue;

                    string varId = variantProp.FindPropertyRelative("VariantId")?.stringValue ?? $"v{v}";
                    EditorGUILayout.LabelField($"Variant: {varId}", EditorStyles.miniBoldLabel);

                    for (int s = 0; s < stepsProp.arraySize; s++)
                    {
                        var stepProp = stepsProp.GetArrayElementAtIndex(s);
                        var kindProp = stepProp.FindPropertyRelative("StepKind");
                        var groupProp = stepProp.FindPropertyRelative("TargetGroupId");
                        var anchorProp = stepProp.FindPropertyRelative("AnchorId");
                        var targetSlotsProp = stepProp.FindPropertyRelative("TargetSlots");

                        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                        EditorGUILayout.LabelField($"Step {s:00}: {(ChoreographyStepKind)kindProp.enumValueIndex}", EditorStyles.miniBoldLabel);

                        if (cachedGroups.Count > 0 && groupProp != null)
                            DrawStringPopupField("TargetGroupId", groupProp, cachedGroups);

                        if (cachedAnchors.Count > 0 && anchorProp != null)
                            DrawStringPopupField("AnchorId", anchorProp, cachedAnchors);

                        if (cachedSlots.Count > 0 && targetSlotsProp != null && targetSlotsProp.arraySize > 0)
                        {
                            for (int k = 0; k < targetSlotsProp.arraySize; k++)
                                DrawStringPopupField($"TargetSlots[{k}]", targetSlotsProp.GetArrayElementAtIndex(k), cachedSlots);
                        }

                        EditorGUILayout.EndVertical();
                    }
                }
            }
            serializedObject.ApplyModifiedProperties();
        }

        private static void DrawStringPopupField(string label, SerializedProperty prop, List<string> choices)
        {
            string current = prop.stringValue ?? string.Empty;
            var options = new string[choices.Count + 2];
            options[0] = "<None>";
            int currentIdx = string.IsNullOrEmpty(current) ? 0 : choices.Count + 1;
            for (int i = 0; i < choices.Count; i++)
            {
                options[i + 1] = choices[i];
                if (string.Equals(choices[i], current, StringComparison.Ordinal))
                    currentIdx = i + 1;
            }
            options[choices.Count + 1] = currentIdx == choices.Count + 1 ? $"Custom ({current})" : "Custom...";

            int nextIdx = EditorGUILayout.Popup(label, currentIdx, options);
            if (nextIdx == 0)
                prop.stringValue = string.Empty;
            else if (nextIdx > 0 && nextIdx <= choices.Count)
                prop.stringValue = choices[nextIdx - 1];
        }

        public static string FormatStepSummary(ChoreographyStepConfig step)
        {
            if (step == null) return "<null>";
            string flow = step.ParallelWithPrevious ? "[||]" : "[->]";
            string wait = step.WaitForCompletion ? "wait" : "fire";
            string target = step.TargetMode == PartTargetMode.ExplicitSlots && step.TargetSlots is { Count: > 0 }
                ? string.Join(",", step.TargetSlots)
                : (!string.IsNullOrEmpty(step.TargetGroupId) ? $"group:{step.TargetGroupId}" : step.TargetMode.ToString());
            string detail = step.StepKind switch
            {
                ChoreographyStepKind.FireBeams => $"profile={step.BeamProfileKey} ant={step.AnticipationDuration:0.##}s dur={step.BeamDuration:0.##}s",
                ChoreographyStepKind.StaggeredBeamBarrage => $"profile={step.BeamProfileKey} shots={step.BarrageShotCount} int={step.BarrageShotInterval:0.##}s",
                ChoreographyStepKind.MoveParts => $"anchor={step.AnchorId}/{step.AnchorRoleKey} dur={step.Duration:0.##}s",
                ChoreographyStepKind.ThrustParts => $"anchor={step.AnchorId} dur={step.Duration:0.##}s",
                ChoreographyStepKind.Wait => $"{step.Duration:0.##}s",
                ChoreographyStepKind.EmitAction => $"action={step.ActionKey}",
                _ => $"dur={step.Duration:0.##}s"
            };
            return $"{flow} {step.StepKind} ({wait}) | target={target} | {detail}";
        }

        private string GetRosterPrefKey()
        {
            if (!target) return string.Empty;
            string path = AssetDatabase.GetAssetPath(target);
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string guid = AssetDatabase.AssetPathToGUID(path);
            return string.IsNullOrEmpty(guid) ? string.Empty : RosterPrefPrefix + guid;
        }

        private void SaveLinkedRosterPref(MultiPartRosterConfig roster)
        {
            string key = GetRosterPrefKey();
            if (string.IsNullOrEmpty(key)) return;
            if (!roster)
            {
                EditorPrefs.DeleteKey(key);
                return;
            }
            string path = AssetDatabase.GetAssetPath(roster);
            string guid = string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
            if (!string.IsNullOrEmpty(guid))
                EditorPrefs.SetString(key, guid);
        }
    }
}
