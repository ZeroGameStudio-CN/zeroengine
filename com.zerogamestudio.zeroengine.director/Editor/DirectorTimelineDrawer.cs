using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Director.Editor
{
    /// <summary>Reusable IMGUI inspector helpers for rendering Director traces and A/B replay comparisons.</summary>
    public static class DirectorTimelineDrawer
    {
        public static void DrawStateSummary(DirectorProfile profile, DirectorState state)
        {
            if (profile == null || state == null)
            {
                EditorGUILayout.HelpBox("No active director session.", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"Profile: {profile.ProfileId}  |  Mode: {profile.Mode}  |  RuleDigest: {profile.ComputeRuleDigest()}",
                    EditorStyles.boldLabel);
                EditorGUILayout.LabelField(
                    $"Run: {(string.IsNullOrEmpty(state.RunId) ? "<unassigned>" : state.RunId)}  ·  Rev {state.StateRevision}  ·  " +
                    $"CombatRooms {state.LastCommittedCombatRoom}  ·  Window {profile.RollingWindowCombatRooms} / Max {profile.MaxGlobalOptionalUsesPerWindow}  ·  " +
                    $"Spends {state.TotalGlobalSpends}  ·  ActiveRes {state.ActiveReservationCount}",
                    EditorStyles.miniLabel);
            }
        }

        public static void DrawTraceTimeline(IReadOnlyList<DirectorTraceRecord> records, int maxVisible = 30)
        {
            if (records == null || records.Count == 0)
            {
                EditorGUILayout.HelpBox("No recorded director opportunities yet.", MessageType.Info);
                return;
            }

            int start = records.Count > maxVisible ? records.Count - maxVisible : 0;
            for (int i = records.Count - 1; i >= start; i--)
            {
                var rec = records[i];
                if (rec == null || rec.Plan == null) continue;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    string badge = rec.Plan.DecisionKind == DirectorDecisionKind.ApprovedAction
                        ? (rec.Plan.IsShadowOnly ? "[SHADOW APPROVE]" : "[APPROVED]")
                        : $"[{rec.Plan.DecisionKind}: {rec.Plan.ReasonCode}]";
                    EditorGUILayout.LabelField(
                        $"#{rec.LogicalSequence}  Room {rec.CommittedCombatRoom} ({rec.RoomId})  {badge}  {rec.OpportunityKey}",
                        EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(rec.Plan.Explanation, EditorStyles.wordWrappedMiniLabel);

                    if (rec.Plan.Evaluations != null && rec.Plan.Evaluations.Count > 0)
                    {
                        for (int e = 0; e < rec.Plan.Evaluations.Count; e++)
                        {
                            var ev = rec.Plan.Evaluations[e];
                            string pId = ev.Proposal != null ? ev.Proposal.ProposalId : "<null>";
                            string status = ev.Accepted ? "ACCEPT" : $"REJECT({ev.RejectionCode})";
                            EditorGUILayout.LabelField(
                                $"  • {status}  u={ev.UtilityScore}  {pId}  — {ev.Detail}",
                                EditorStyles.miniLabel);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(rec.ObservedOutcomeSummary))
                        EditorGUILayout.LabelField($"  Outcome: {rec.ObservedOutcomeSummary}", EditorStyles.miniLabel);
                }
            }
        }

        public static void DrawReplayComparison(DirectorReplayComparison comparison)
        {
            if (comparison == null)
            {
                EditorGUILayout.HelpBox("Run a replay comparison to inspect A/B divergence.", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"Replay Steps: {comparison.TotalSteps}  |  Diverged: {comparison.DivergedCount}",
                    EditorStyles.boldLabel);
                if (comparison.FirstDifference == null)
                {
                    EditorGUILayout.LabelField("Exact match across all replayed opportunities (zero divergence).", EditorStyles.miniLabel);
                }
                else
                {
                    EditorGUILayout.LabelField("First Divergence: " + comparison.FirstDifference.Summary, EditorStyles.wordWrappedMiniLabel);
                    int shown = comparison.AllDifferences.Count < 10 ? comparison.AllDifferences.Count : 10;
                    for (int i = 0; i < shown; i++)
                        EditorGUILayout.LabelField("  • " + comparison.AllDifferences[i].Summary, EditorStyles.wordWrappedMiniLabel);
                }
            }
        }
    }
}
