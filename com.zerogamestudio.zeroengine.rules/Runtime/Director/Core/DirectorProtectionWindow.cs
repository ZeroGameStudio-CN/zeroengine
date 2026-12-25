using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Director
{
    public enum UpgradeMilestoneKind
    {
        SynergyThresholdCross = 0,
        ForgeCombo = 1,
        RelicMilestone = 2,
        StatBreakthrough = 3,
        Other = 4
    }

    public enum ProtectionWindowRoomKind
    {
        NormalBattle = 0,
        Boss = 1,
        Shop = 2,
        CutsceneOrEvent = 3,
        Other = 4
    }

    public enum ProtectionWindowEndReason
    {
        Active = 0,
        CompletedTwoNormalRooms = 1,
        EndedByBoss = 2,
        EndedByStageEnd = 3,
        EndedByDeath = 4,
        EndedByAbortOrReload = 5,
        SupersededByNewRun = 6
    }

    public enum ProtectionWindowDiagnosticAction
    {
        InsufficientSamples = 0,
        KeepAsIs = 1,
        InspectOpportunityOrRoomOrder = 2,
        InspectTriggerOrInputHints = 3,
        ImproveFeedbackOnly = 4
    }

    /// <summary>
    /// Committed player growth milestone that opens a read-only 2-normal-room observation window.
    /// Never modifies enemy stats, waves, or RNG.
    /// </summary>
    public sealed class UpgradeMilestone
    {
        public string MilestoneId { get; set; } = string.Empty;
        public string RunId { get; set; } = string.Empty;
        public string RoomId { get; set; } = string.Empty;
        public int CommittedCombatRoomIndex { get; set; }
        public UpgradeMilestoneKind Kind { get; set; } = UpgradeMilestoneKind.Other;
        public string Label { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public bool IsCommittedRuntimeTransaction { get; set; } = true;
        public bool IsRestoreOrMirror { get; set; }
        public bool WasInActiveCombat { get; set; }
        public bool IsDefensiveUpgrade { get; set; }
    }

    /// <summary>Read-only combat/flow telemetry observed in a room following an upgrade milestone.</summary>
    public sealed class ProtectionRoomObservation
    {
        public string RoomId { get; set; } = string.Empty;
        public int CommittedCombatRoomIndex { get; set; }
        public ProtectionWindowRoomKind RoomKind { get; set; } = ProtectionWindowRoomKind.NormalBattle;
        public bool IsRemainderOfUpgradeRoom { get; set; }
        public double TimeToFirstTargetSeconds { get; set; }
        public double RoomDurationSeconds { get; set; }
        public int QualifiedAttempts { get; set; }
        public int TriggerCount { get; set; }
        public int ConditionMetNotTriggeredCount { get; set; }
        public double EffectiveDamage { get; set; }
        public double BaselineEffectiveDamage { get; set; }
        public double HitsToKill { get; set; }
        public double BaselineHitsToKill { get; set; }
        public double DamageTaken { get; set; }
        public double BaselineDamageTaken { get; set; }
        public double ClearTimeSeconds { get; set; }
        public double BaselineClearTimeSeconds { get; set; }
        public bool PlayerDied { get; set; }
        public bool HadMixedUpgradesInRoom { get; set; }
        public bool? FeedbackPerceivedByBlindCheck { get; set; }
    }

    /// <summary>Tracked observation lifecycle for a single (or coalesced pre-combat) upgrade milestone.</summary>
    public sealed class ProtectionWindowRecord
    {
        public string WindowId { get; set; } = string.Empty;
        public string RunId { get; set; } = string.Empty;
        public UpgradeMilestone PrimaryMilestone { get; set; }
        public List<string> CoalescedLabels { get; } = new();
        public ProtectionRoomObservation RemainderObservation { get; internal set; }
        public ProtectionRoomObservation Room1 { get; internal set; }
        public ProtectionRoomObservation Room2 { get; internal set; }
        public int NonBattleRoomsWaited { get; internal set; }
        public double NonBattleWaitSeconds { get; internal set; }
        public bool HitBossBeforeFirstNormalRoom { get; internal set; }
        public bool HasConfoundedUpgrades { get; internal set; }
        public ProtectionWindowEndReason EndReason { get; internal set; } = ProtectionWindowEndReason.Active;

        public bool IsActive => EndReason == ProtectionWindowEndReason.Active;
        public int NormalRoomsObserved => (Room1 != null ? 1 : 0) + (Room2 != null ? 1 : 0);
        public int CoalescedCount => CoalescedLabels.Count;

        public bool HasRoom1Opportunity => Room1 != null && Room1.QualifiedAttempts > 0;
        public bool DidRoom1Trigger => Room1 != null && Room1.TriggerCount > 0;
    }

    /// <summary>
    /// Four-step diagnostic rollup for post-upgrade experience ("opportunity -> trigger -> gain -> perception").
    /// Pure read-only diagnostics; never drives dynamic enemy HP scaling.
    /// </summary>
    public sealed class ProtectionWindowSummary
    {
        public string TagFilter { get; set; } = string.Empty;
        public int TotalWindows { get; set; }
        public int Room1ObservedCount { get; set; }
        public int Room2ObservedCount { get; set; }
        public int ConfoundedCount { get; set; }
        public double OpportunityRate { get; set; }
        public double ImmediateBossRate { get; set; }
        public double AvgNonBattleRoomsWaited { get; set; }
        public double AvgTimeToFirstTargetSeconds { get; set; }
        public double TriggerRateGivenOpportunity { get; set; }
        public double ConditionMetMissRate { get; set; }
        public double AvgTriggersRoom1 { get; set; }
        public double AvgTriggersRoom2 { get; set; }
        public double MedianClearTimeReductionPct { get; set; }
        public double MedianHitsReduction { get; set; }
        public double MedianDamageTakenReduction { get; set; }
        public double DeathRate { get; set; }
        public int BlindPerceptionSamples { get; set; }
        public double PerceivedFeedbackRate { get; set; }
        public ProtectionWindowDiagnosticAction RecommendedAction { get; set; }
        public string DiagnosisSummary { get; set; } = string.Empty;
    }

    /// <summary>
    /// Tracks post-upgrade protection windows across up to 2 subsequent eligible normal battle rooms.
    /// Filters out restore/mirror/uncommitted events, coalesces pre-combat upgrade bursts, separates
    /// upgrade-room remainder from Room 1/Room 2, and leaves shop/cutscene transitions outside battle quota.
    /// </summary>
    public sealed class ProtectionWindowTracker
    {
        private readonly List<ProtectionWindowRecord> _active = new();
        private readonly List<ProtectionWindowRecord> _completed = new();
        private int _nextSequence = 1;

        public int MaxNormalRoomsPerWindow { get; }
        public IReadOnlyList<ProtectionWindowRecord> ActiveWindows => _active;
        public IReadOnlyList<ProtectionWindowRecord> CompletedWindows => _completed;

        public ProtectionWindowTracker(int maxNormalRoomsPerWindow = 2)
        {
            MaxNormalRoomsPerWindow = Math.Max(1, maxNormalRoomsPerWindow);
        }

        public ProtectionWindowRecord RecordUpgradeMilestone(UpgradeMilestone milestone)
        {
            if (milestone == null)
                return null;
            if (!milestone.IsCommittedRuntimeTransaction || milestone.IsRestoreOrMirror)
                return null;

            // If an active window is already observing a room and a new upgrade happens mid-room,
            // mark existing active windows as confounded (without discarding them).
            if (milestone.WasInActiveCombat)
            {
                for (int i = 0; i < _active.Count; i++)
                {
                    if (_active[i].NormalRoomsObserved > 0 || _active[i].RemainderObservation != null)
                        _active[i].HasConfoundedUpgrades = true;
                }
            }

            // Coalesce consecutive pre-combat upgrades in the same room/run before entering Room 1.
            if (!milestone.WasInActiveCombat)
            {
                for (int i = _active.Count - 1; i >= 0; i--)
                {
                    var existing = _active[i];
                    if (existing.NormalRoomsObserved == 0
                        && existing.RemainderObservation == null
                        && string.Equals(existing.RunId, milestone.RunId, StringComparison.Ordinal)
                        && string.Equals(existing.PrimaryMilestone.RoomId, milestone.RoomId, StringComparison.Ordinal)
                        && existing.PrimaryMilestone.CommittedCombatRoomIndex == milestone.CommittedCombatRoomIndex)
                    {
                        existing.CoalescedLabels.Add(string.IsNullOrWhiteSpace(milestone.Label) ? milestone.MilestoneId : milestone.Label);
                        return existing;
                    }
                }
            }

            var rec = new ProtectionWindowRecord
            {
                WindowId = string.IsNullOrWhiteSpace(milestone.MilestoneId)
                    ? $"pw:{_nextSequence++}"
                    : $"{milestone.MilestoneId}#{_nextSequence++}",
                RunId = milestone.RunId ?? string.Empty,
                PrimaryMilestone = milestone
            };
            rec.CoalescedLabels.Add(string.IsNullOrWhiteSpace(milestone.Label) ? rec.WindowId : milestone.Label);
            _active.Add(rec);
            return rec;
        }

        public void ObserveRoom(ProtectionRoomObservation observation)
        {
            if (observation == null || _active.Count == 0)
                return;

            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var window = _active[i];
                if (observation.HadMixedUpgradesInRoom)
                    window.HasConfoundedUpgrades = true;

                if (observation.IsRemainderOfUpgradeRoom)
                {
                    if (window.NormalRoomsObserved == 0 && window.RemainderObservation == null)
                        window.RemainderObservation = observation;
                    if (observation.PlayerDied)
                        CloseAtIndex(i, ProtectionWindowEndReason.EndedByDeath);
                    continue;
                }

                switch (observation.RoomKind)
                {
                    case ProtectionWindowRoomKind.Shop:
                    case ProtectionWindowRoomKind.CutsceneOrEvent:
                    case ProtectionWindowRoomKind.Other:
                        // Non-battle rooms never consume battle-room quota; only record wait distance.
                        window.NonBattleRoomsWaited++;
                        window.NonBattleWaitSeconds += Math.Max(0d, observation.RoomDurationSeconds);
                        if (observation.PlayerDied)
                            CloseAtIndex(i, ProtectionWindowEndReason.EndedByDeath);
                        break;

                    case ProtectionWindowRoomKind.Boss:
                        if (window.Room1 == null)
                            window.HitBossBeforeFirstNormalRoom = true;
                        CloseAtIndex(i, observation.PlayerDied
                            ? ProtectionWindowEndReason.EndedByDeath
                            : ProtectionWindowEndReason.EndedByBoss);
                        break;

                    case ProtectionWindowRoomKind.NormalBattle:
                        if (window.Room1 == null)
                            window.Room1 = observation;
                        else if (window.Room2 == null && MaxNormalRoomsPerWindow >= 2)
                            window.Room2 = observation;

                        if (observation.PlayerDied)
                            CloseAtIndex(i, ProtectionWindowEndReason.EndedByDeath);
                        else if (window.NormalRoomsObserved >= MaxNormalRoomsPerWindow)
                            CloseAtIndex(i, ProtectionWindowEndReason.CompletedTwoNormalRooms);
                        break;
                }
            }
        }

        public void CloseAllActive(ProtectionWindowEndReason reason)
        {
            if (reason == ProtectionWindowEndReason.Active)
                reason = ProtectionWindowEndReason.EndedByAbortOrReload;

            for (int i = _active.Count - 1; i >= 0; i--)
                CloseAtIndex(i, reason);
        }

        public IReadOnlyList<ProtectionWindowRecord> GetAllRecords()
        {
            var all = new List<ProtectionWindowRecord>(_completed.Count + _active.Count);
            all.AddRange(_completed);
            all.AddRange(_active);
            return all;
        }

        public ProtectionWindowSummary Summarize(
            string tagFilter = null,
            int minSampleCount = 5,
            double targetClearTimeReductionPct = 15.0)
        {
            var all = GetAllRecords();
            var filtered = new List<ProtectionWindowRecord>();
            for (int i = 0; i < all.Count; i++)
            {
                var r = all[i];
                if (!string.IsNullOrWhiteSpace(tagFilter)
                    && !string.Equals(r.PrimaryMilestone?.Tag, tagFilter, StringComparison.Ordinal))
                    continue;
                filtered.Add(r);
            }

            var summary = new ProtectionWindowSummary
            {
                TagFilter = tagFilter ?? string.Empty,
                TotalWindows = filtered.Count
            };

            if (filtered.Count == 0)
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InsufficientSamples;
                summary.DiagnosisSummary = "No protection-window samples recorded.";
                return summary;
            }

            int room1Count = 0;
            int room2Count = 0;
            int oppCount = 0;
            int immediateBossCount = 0;
            int triggerGivenOpp = 0;
            int totalConditionMetOpportunities = 0;
            int totalConditionMetMisses = 0;
            int deaths = 0;
            int blindTotal = 0;
            int blindPerceived = 0;
            int confounded = 0;
            double waitRoomsSum = 0d;
            double firstTargetSum = 0d;
            double room1TriggersSum = 0d;
            double room2TriggersSum = 0d;
            var clearReductionsPct = new List<double>();
            var hitsReductions = new List<double>();
            var dmgTakenReductions = new List<double>();
            int defensiveCount = 0;

            for (int i = 0; i < filtered.Count; i++)
            {
                var w = filtered[i];
                if (w.HasConfoundedUpgrades) confounded++;
                if (w.HitBossBeforeFirstNormalRoom) immediateBossCount++;
                waitRoomsSum += w.NonBattleRoomsWaited;
                if (w.PrimaryMilestone != null && w.PrimaryMilestone.IsDefensiveUpgrade) defensiveCount++;

                if (w.Room1 != null)
                {
                    room1Count++;
                    firstTargetSum += Math.Max(0d, w.Room1.TimeToFirstTargetSeconds);
                    room1TriggersSum += w.Room1.TriggerCount;
                    if (w.Room1.PlayerDied) deaths++;

                    if (w.Room1.QualifiedAttempts > 0)
                    {
                        oppCount++;
                        if (w.Room1.TriggerCount > 0)
                            triggerGivenOpp++;
                    }

                    int condTotal = w.Room1.TriggerCount + w.Room1.ConditionMetNotTriggeredCount;
                    totalConditionMetOpportunities += condTotal;
                    totalConditionMetMisses += w.Room1.ConditionMetNotTriggeredCount;

                    if (w.Room1.BaselineClearTimeSeconds > 1e-6 && w.Room1.ClearTimeSeconds >= 0d)
                    {
                        clearReductionsPct.Add((w.Room1.BaselineClearTimeSeconds - w.Room1.ClearTimeSeconds)
                                               / w.Room1.BaselineClearTimeSeconds * 100.0);
                    }
                    if (w.Room1.BaselineHitsToKill > 0d && w.Room1.HitsToKill >= 0d)
                        hitsReductions.Add(w.Room1.BaselineHitsToKill - w.Room1.HitsToKill);
                    if (w.Room1.BaselineDamageTaken > 0d || w.Room1.DamageTaken > 0d)
                        dmgTakenReductions.Add(w.Room1.BaselineDamageTaken - w.Room1.DamageTaken);

                    if (w.Room1.FeedbackPerceivedByBlindCheck.HasValue)
                    {
                        blindTotal++;
                        if (w.Room1.FeedbackPerceivedByBlindCheck.Value)
                            blindPerceived++;
                    }
                }

                if (w.Room2 != null)
                {
                    room2Count++;
                    room2TriggersSum += w.Room2.TriggerCount;
                }
            }

            summary.Room1ObservedCount = room1Count;
            summary.Room2ObservedCount = room2Count;
            summary.ConfoundedCount = confounded;
            summary.OpportunityRate = (double)oppCount / filtered.Count;
            summary.ImmediateBossRate = (double)immediateBossCount / filtered.Count;
            summary.AvgNonBattleRoomsWaited = waitRoomsSum / filtered.Count;
            summary.AvgTimeToFirstTargetSeconds = room1Count > 0 ? firstTargetSum / room1Count : 0d;
            summary.TriggerRateGivenOpportunity = oppCount > 0 ? (double)triggerGivenOpp / oppCount : 0d;
            summary.ConditionMetMissRate = totalConditionMetOpportunities > 0
                ? (double)totalConditionMetMisses / totalConditionMetOpportunities
                : 0d;
            summary.AvgTriggersRoom1 = room1Count > 0 ? room1TriggersSum / room1Count : 0d;
            summary.AvgTriggersRoom2 = room2Count > 0 ? room2TriggersSum / room2Count : 0d;
            summary.MedianClearTimeReductionPct = ComputeMedian(clearReductionsPct);
            summary.MedianHitsReduction = ComputeMedian(hitsReductions);
            summary.MedianDamageTakenReduction = ComputeMedian(dmgTakenReductions);
            summary.DeathRate = room1Count > 0 ? (double)deaths / room1Count : 0d;
            summary.BlindPerceptionSamples = blindTotal;
            summary.PerceivedFeedbackRate = blindTotal > 0 ? (double)blindPerceived / blindTotal : 0d;

            // 4-step diagnostic decision tree (never mutates enemy HP/waves).
            if (filtered.Count < Math.Max(1, minSampleCount))
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InsufficientSamples;
                summary.DiagnosisSummary = $"Only {filtered.Count}/{minSampleCount} windows collected; gather more matched samples before intervening.";
            }
            else if (summary.OpportunityRate < 0.70 || summary.ImmediateBossRate > 0.30)
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InspectOpportunityOrRoomOrder;
                summary.DiagnosisSummary = $"Step 1 (Opportunity): {summary.OpportunityRate:P1} normal-room opportunity, {summary.ImmediateBossRate:P1} hit Boss immediately. Review fixed reward placement / room order offline.";
            }
            else if (summary.TriggerRateGivenOpportunity < 0.75 || summary.ConditionMetMissRate > 0.25)
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InspectTriggerOrInputHints;
                summary.DiagnosisSummary = $"Step 2 (Trigger): trigger rate {summary.TriggerRateGivenOpportunity:P1}, condition-met miss {summary.ConditionMetMissRate:P1}. Check preconditions, cooldowns, or add an input hint.";
            }
            else
            {
                bool isMostlyDefensive = defensiveCount * 2 >= filtered.Count;
                bool hasMeasurableGain = isMostlyDefensive
                    ? summary.MedianDamageTakenReduction > 0d
                    : (summary.MedianClearTimeReductionPct >= targetClearTimeReductionPct || summary.MedianHitsReduction >= 1.0);

                if (hasMeasurableGain && blindTotal > 0 && summary.PerceivedFeedbackRate < 0.65)
                {
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.ImproveFeedbackOnly;
                    summary.DiagnosisSummary = $"Step 3-4 (Perception): real combat gain confirmed ({summary.MedianClearTimeReductionPct:F1}% clear-time drop) but player perception is only {summary.PerceivedFeedbackRate:P1}. Add a brief trigger icon/cue without changing difficulty.";
                }
                else if (hasMeasurableGain)
                {
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.KeepAsIs;
                    summary.DiagnosisSummary = $"All 4 checks healthy: {summary.OpportunityRate:P1} opportunity, {summary.TriggerRateGivenOpportunity:P1} trigger, {summary.MedianClearTimeReductionPct:F1}% clear-time improvement. No director intervention needed.";
                }
                else
                {
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.InspectTriggerOrInputHints;
                    summary.DiagnosisSummary = $"Step 3 (Gain): triggered ({summary.TriggerRateGivenOpportunity:P1}) but Room 1 gain is modest ({summary.MedianClearTimeReductionPct:F1}% clear-time, {summary.MedianHitsReduction:F2} hits). Review overkill, enemy resistance, or build pairing.";
                }
            }

            return summary;
        }

        private void CloseAtIndex(int activeIndex, ProtectionWindowEndReason reason)
        {
            var window = _active[activeIndex];
            window.EndReason = reason;
            _active.RemoveAt(activeIndex);
            _completed.Add(window);
        }

        private static double ComputeMedian(List<double> values)
        {
            if (values == null || values.Count == 0)
                return 0d;
            values.Sort();
            int mid = values.Count / 2;
            return (values.Count & 1) == 1
                ? values[mid]
                : (values[mid - 1] + values[mid]) * 0.5;
        }
    }
}
