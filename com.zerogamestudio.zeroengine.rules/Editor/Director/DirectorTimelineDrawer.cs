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

        public static void DrawProtectionWindowSummary(
            ProtectionWindowSummary summary,
            IReadOnlyList<ProtectionWindowRecord> records = null,
            int maxVisible = 15)
        {
            if (summary == null)
            {
                EditorGUILayout.HelpBox("No post-upgrade protection-window observations recorded yet.", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"Protection Window ({(string.IsNullOrEmpty(summary.TagFilter) ? "All" : summary.TagFilter)})  |  " +
                    $"Action: {summary.RecommendedAction}  |  Windows: {summary.TotalWindows}",
                    EditorStyles.boldLabel);
                EditorGUILayout.LabelField(
                    $"Opportunity {summary.OpportunityRate:P1} (ImmediateBoss {summary.ImmediateBossRate:P1}, WaitRooms {summary.AvgNonBattleRoomsWaited:F2})  ·  " +
                    $"Trigger {summary.TriggerRateGivenOpportunity:P1} (R1 {summary.AvgTriggersRoom1:F2} / R2 {summary.AvgTriggersRoom2:F2})  ·  " +
                    $"ClearΔ {summary.MedianClearTimeReductionPct:+0.0;-0.0;0.0}%",
                    EditorStyles.miniLabel);
                EditorGUILayout.LabelField(summary.DiagnosisSummary, EditorStyles.wordWrappedMiniLabel);
            }

            if (records == null || records.Count == 0)
                return;

            int start = records.Count > maxVisible ? records.Count - maxVisible : 0;
            for (int i = records.Count - 1; i >= start; i--)
            {
                var r = records[i];
                if (r == null || r.PrimaryMilestone == null) continue;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    string r1 = r.Room1 != null ? $"R1({r.Room1.RoomId}, trig={r.Room1.TriggerCount})" : "R1(-)";
                    string r2 = r.Room2 != null ? $"R2({r.Room2.RoomId}, trig={r.Room2.TriggerCount})" : "R2(-)";
                    EditorGUILayout.LabelField(
                        $"{r.WindowId} [{r.EndReason}]  {r.PrimaryMilestone.Label}  ({r1} · {r2})",
                        EditorStyles.miniLabel);
                }
            }
        }

        public static void DrawBuildAdvicePreview(IReadOnlyList<BuildOfferAdviceReport> reports, int maxVisible = 12)
        {
            if (reports == null || reports.Count == 0)
            {
                EditorGUILayout.HelpBox("No read-only build advice reports to preview.", MessageType.Info);
                return;
            }

            int count = reports.Count < maxVisible ? reports.Count : maxVisible;
            for (int i = 0; i < count; i++)
            {
                var rep = reports[i];
                if (rep == null) continue;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    string headline = rep.PrimaryEntry != null && !string.IsNullOrEmpty(rep.PrimaryEntry.Headline)
                        ? rep.PrimaryEntry.Headline
                        : "(original copy retained)";
                    EditorGUILayout.LabelField($"{rep.DisplayName} [{rep.CandidateId}]  —  {headline}", EditorStyles.boldLabel);
                    if (rep.PrimaryEntry != null && !string.IsNullOrEmpty(rep.PrimaryEntry.Detail))
                        EditorGUILayout.LabelField($"  [{rep.PrimaryEntry.EvidenceLevel}] {rep.PrimaryEntry.Detail}", EditorStyles.wordWrappedMiniLabel);
                }
            }
        }
    }
}
