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
        SupersededByNewRun = 6,
        CompletedOneNormalRoom = 7
    }

    public enum ProtectionWindowDiagnosticAction
    {
        InsufficientSamples = 0,
        KeepAsIs = 1,
        InspectOpportunityOrRoomOrder = 2,
        InspectTriggerOrInputHints = 3,
        ImproveFeedbackOnly = 4,
        InspectSurvivalOrDifficulty = 5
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
        public long RoomEpoch { get; set; }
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
        public string RunId { get; set; } = string.Empty;
        public long RoomEpoch { get; set; }
        public string ObservationId { get; set; } = string.Empty;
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
        public List<string> CoalescedMilestoneIds { get; } = new();
        public List<string> CoalescedTags { get; } = new();
        public List<UpgradeMilestoneKind> CoalescedKinds { get; } = new();
        internal HashSet<string> ObservedRoomKeys { get; } = new(StringComparer.Ordinal);
        public ProtectionRoomObservation RemainderObservation { get; internal set; }
        public ProtectionRoomObservation Room1 { get; internal set; }
        public ProtectionRoomObservation Room2 { get; internal set; }
        public int NonBattleRoomsWaited { get; internal set; }
        public double NonBattleWaitSeconds { get; internal set; }
        public bool HitBossBeforeFirstNormalRoom { get; internal set; }
        public bool HitBossDirectlyNextRoom { get; internal set; }
        public bool HasConfoundedUpgrades { get; internal set; }
        public ProtectionWindowEndReason EndReason { get; internal set; } = ProtectionWindowEndReason.Active;

        public bool IsActive => EndReason == ProtectionWindowEndReason.Active;
        public int NormalRoomsObserved => (Room1 != null ? 1 : 0) + (Room2 != null ? 1 : 0);
        public int CoalescedCount => CoalescedLabels.Count;

        public bool MatchesTag(string tagFilter)
        {
            if (string.IsNullOrWhiteSpace(tagFilter)) return true;
            if (string.Equals(PrimaryMilestone?.Tag, tagFilter, StringComparison.Ordinal)) return true;
            for (int i = 0; i < CoalescedTags.Count; i++)
                if (string.Equals(CoalescedTags[i], tagFilter, StringComparison.Ordinal)) return true;
            return false;
        }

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
        public int EvaluatedWindowCount { get; set; }
        public int ActiveUnobservedCount { get; set; }
        public int AbortedUnobservedCount { get; set; }
        public int Room1ObservedCount { get; set; }
        public int Room2ObservedCount { get; set; }
        public int ValidClearTimeSampleCount { get; set; }
        public int ConfoundedCount { get; set; }
        public double OpportunityRate { get; set; }
        public double ImmediateBossRate { get; set; }
        public double BossBeforeFirstNormalRoomRate { get; set; }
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
        private readonly int _maxCompletedHistory;
        private int _nextSequence = 1;

        public int MaxNormalRoomsPerWindow { get; }
        public int Revision { get; private set; }
        public IReadOnlyList<ProtectionWindowRecord> ActiveWindows => _active;
        public IReadOnlyList<ProtectionWindowRecord> CompletedWindows => _completed;

        public ProtectionWindowTracker(int maxNormalRoomsPerWindow = 2)
            : this(maxNormalRoomsPerWindow, 512)
        {
        }

        public ProtectionWindowTracker(int maxNormalRoomsPerWindow, int maxCompletedHistory)
        {
            if (maxNormalRoomsPerWindow < 1 || maxNormalRoomsPerWindow > 2)
                throw new ArgumentOutOfRangeException(nameof(maxNormalRoomsPerWindow), "Protection window supports 1 or 2 normal battle rooms.");
            MaxNormalRoomsPerWindow = maxNormalRoomsPerWindow;
            _maxCompletedHistory = Math.Max(16, maxCompletedHistory);
        }

        public void ClearAll()
        {
            _active.Clear();
            _completed.Clear();
            _nextSequence = 1;
            Revision++;
        }

        public ProtectionWindowRecord RecordUpgradeMilestone(UpgradeMilestone milestone)
        {
            if (milestone == null)
                return null;
            if (!milestone.IsCommittedRuntimeTransaction || milestone.IsRestoreOrMirror)
                return null;

            // Mark any existing active window in the same run that already left its own upgrade room
            // (or is mid-combat) as confounded when a new upgrade lands inside its observation window.
            for (int i = 0; i < _active.Count; i++)
            {
                var w = _active[i];
                if (!string.IsNullOrEmpty(w.RunId) && !string.IsNullOrEmpty(milestone.RunId)
                    && !string.Equals(w.RunId, milestone.RunId, StringComparison.Ordinal))
                    continue;

                bool sameUpgradeRoom = string.Equals(w.PrimaryMilestone?.RoomId, milestone.RoomId, StringComparison.Ordinal)
                    && (w.PrimaryMilestone?.CommittedCombatRoomIndex ?? -1) == milestone.CommittedCombatRoomIndex;
                if (milestone.WasInActiveCombat || !sameUpgradeRoom || w.NormalRoomsObserved > 0 || w.RemainderObservation != null)
                    w.HasConfoundedUpgrades = true;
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
                        if (!string.IsNullOrWhiteSpace(milestone.MilestoneId))
                            existing.CoalescedMilestoneIds.Add(milestone.MilestoneId);
                        if (!string.IsNullOrWhiteSpace(milestone.Tag) && !existing.CoalescedTags.Contains(milestone.Tag, StringComparer.Ordinal))
                            existing.CoalescedTags.Add(milestone.Tag);
                        existing.CoalescedKinds.Add(milestone.Kind);
                        Revision++;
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
            if (!string.IsNullOrWhiteSpace(milestone.MilestoneId))
                rec.CoalescedMilestoneIds.Add(milestone.MilestoneId);
            if (!string.IsNullOrWhiteSpace(milestone.Tag))
                rec.CoalescedTags.Add(milestone.Tag);
            rec.CoalescedKinds.Add(milestone.Kind);
            _active.Add(rec);
            Revision++;
            return rec;
        }

        public void ObserveRoom(ProtectionRoomObservation observation)
        {
            if (observation == null || _active.Count == 0)
                return;

            bool changed = false;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                var window = _active[i];
                // Reject cross-run observations when both sides declare a RunId.
                if (!string.IsNullOrEmpty(observation.RunId) && !string.IsNullOrEmpty(window.RunId)
                    && !string.Equals(observation.RunId, window.RunId, StringComparison.Ordinal))
                    continue;

                // Evaluate remainder per-window: match RoomEpoch when both declare it (handles in-battle
                // upgrades whose CommittedCombatRoomIndex increments on clear — F11), else match RoomId+index.
                bool isSameUpgradeRoom = window.PrimaryMilestone != null
                    && string.Equals(window.PrimaryMilestone.RoomId, observation.RoomId, StringComparison.Ordinal)
                    && ((window.PrimaryMilestone.RoomEpoch > 0 && observation.RoomEpoch > 0)
                        ? window.PrimaryMilestone.RoomEpoch == observation.RoomEpoch
                        : window.PrimaryMilestone.CommittedCombatRoomIndex == observation.CommittedCombatRoomIndex);
                bool treatAsRemainder = observation.IsRemainderOfUpgradeRoom && isSameUpgradeRoom;

                string dedupeKey = !string.IsNullOrWhiteSpace(observation.ObservationId)
                    ? $"id:{observation.ObservationId}"
                    : $"ep:{observation.RoomEpoch}|idx:{observation.CommittedCombatRoomIndex}|kind:{(int)observation.RoomKind}|rm:{observation.RoomId}|rem:{(treatAsRemainder ? 1 : 0)}";
                if (!window.ObservedRoomKeys.Add(dedupeKey))
                    continue;

                changed = true;
                if (observation.HadMixedUpgradesInRoom)
                    window.HasConfoundedUpgrades = true;

                if (treatAsRemainder)
                {
                    if (window.NormalRoomsObserved == 0 && window.RemainderObservation == null)
                        window.RemainderObservation = observation;
                    if (observation.PlayerDied)
                        CloseAtIndex(i, ProtectionWindowEndReason.EndedByDeath);
                    continue;
                }

                // If another newer upgrade happened in this room while this older window was observing it, mark confounded.
                if (observation.IsRemainderOfUpgradeRoom && !isSameUpgradeRoom)
                    window.HasConfoundedUpgrades = true;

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
                        {
                            window.HitBossBeforeFirstNormalRoom = true;
                            if (window.NonBattleRoomsWaited == 0)
                                window.HitBossDirectlyNextRoom = true;
                        }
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
                            CloseAtIndex(i, MaxNormalRoomsPerWindow == 1
                                ? ProtectionWindowEndReason.CompletedOneNormalRoom
                                : ProtectionWindowEndReason.CompletedTwoNormalRooms);
                        break;
                }
            }

            if (changed) Revision++;
        }

        public void CloseAllActive(ProtectionWindowEndReason reason)
        {
            if (reason == ProtectionWindowEndReason.Active)
                reason = ProtectionWindowEndReason.EndedByAbortOrReload;

            if (_active.Count == 0) return;
            for (int i = _active.Count - 1; i >= 0; i--)
                CloseAtIndex(i, reason);
            Revision++;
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
                if (!r.MatchesTag(tagFilter))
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

            int evaluatedCount = 0;
            int activeUnobserved = 0;
            int abortedUnobserved = 0;
            int room1Count = 0;
            int room2Count = 0;
            int oppCount = 0;
            int immediateBossCount = 0;
            int bossBeforeNormalCount = 0;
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
                bool hasObservedOutcome = w.Room1 != null || w.HitBossBeforeFirstNormalRoom;
                if (!hasObservedOutcome)
                {
                    if (w.IsActive)
                    {
                        activeUnobserved++;
                        continue;
                    }
                    // Windows aborted/reloaded/superseded before observing any opportunity room are censored,
                    // not missed opportunities (F18).
                    if (w.EndReason == ProtectionWindowEndReason.EndedByAbortOrReload
                        || w.EndReason == ProtectionWindowEndReason.SupersededByNewRun)
                    {
                        abortedUnobserved++;
                        continue;
                    }
                }

                evaluatedCount++;
                if (w.HasConfoundedUpgrades) confounded++;
                if (w.HitBossBeforeFirstNormalRoom) bossBeforeNormalCount++;
                if (w.HitBossDirectlyNextRoom) immediateBossCount++;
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

                    // Dead or incomplete (ClearTimeSeconds <= 0) rooms MUST NOT contribute to clear-time speedup.
                    if (!w.Room1.PlayerDied && w.Room1.BaselineClearTimeSeconds > 1e-6 && w.Room1.ClearTimeSeconds > 1e-6
                        && IsFinite(w.Room1.BaselineClearTimeSeconds) && IsFinite(w.Room1.ClearTimeSeconds))
                    {
                        clearReductionsPct.Add((w.Room1.BaselineClearTimeSeconds - w.Room1.ClearTimeSeconds)
                                               / w.Room1.BaselineClearTimeSeconds * 100.0);
                    }
                    if (!w.Room1.PlayerDied && w.Room1.BaselineHitsToKill > 0d && w.Room1.HitsToKill > 0d
                        && IsFinite(w.Room1.BaselineHitsToKill) && IsFinite(w.Room1.HitsToKill))
                        hitsReductions.Add(w.Room1.BaselineHitsToKill - w.Room1.HitsToKill);
                    if (!w.Room1.PlayerDied && (w.Room1.BaselineDamageTaken > 0d || w.Room1.DamageTaken > 0d)
                        && IsFinite(w.Room1.BaselineDamageTaken) && IsFinite(w.Room1.DamageTaken))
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

            summary.EvaluatedWindowCount = evaluatedCount;
            summary.ActiveUnobservedCount = activeUnobserved;
            summary.AbortedUnobservedCount = abortedUnobserved;
            summary.Room1ObservedCount = room1Count;
            summary.Room2ObservedCount = room2Count;
            summary.ValidClearTimeSampleCount = clearReductionsPct.Count;
            summary.ConfoundedCount = confounded;
            summary.OpportunityRate = evaluatedCount > 0 ? (double)oppCount / evaluatedCount : 0d;
            summary.ImmediateBossRate = evaluatedCount > 0 ? (double)immediateBossCount / evaluatedCount : 0d;
            summary.BossBeforeFirstNormalRoomRate = evaluatedCount > 0 ? (double)bossBeforeNormalCount / evaluatedCount : 0d;
            summary.AvgNonBattleRoomsWaited = evaluatedCount > 0 ? waitRoomsSum / evaluatedCount : 0d;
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
            if (evaluatedCount < Math.Max(1, minSampleCount))
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InsufficientSamples;
                summary.DiagnosisSummary = $"Only {evaluatedCount}/{minSampleCount} evaluated windows collected ({activeUnobserved} still active/unobserved); gather more matched samples before intervening.";
            }
            else if (summary.OpportunityRate < 0.70 || summary.BossBeforeFirstNormalRoomRate > 0.30)
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InspectOpportunityOrRoomOrder;
                summary.DiagnosisSummary = $"Step 1 (Opportunity): {summary.OpportunityRate:P1} normal-room opportunity, {summary.ImmediateBossRate:P1} immediate Boss ({summary.BossBeforeFirstNormalRoomRate:P1} Boss before first normal room). Review fixed reward placement / room order offline.";
            }
            else if (summary.DeathRate > 0.25)
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InspectSurvivalOrDifficulty;
                summary.DiagnosisSummary = $"Survival alert: Room 1 death rate is {summary.DeathRate:P1} ({deaths}/{room1Count}); inspect post-upgrade room difficulty or survivability before evaluating speedup.";
            }
            else if (summary.TriggerRateGivenOpportunity < 0.75 || summary.ConditionMetMissRate > 0.25)
            {
                summary.RecommendedAction = ProtectionWindowDiagnosticAction.InspectTriggerOrInputHints;
                summary.DiagnosisSummary = $"Step 2 (Trigger): trigger rate {summary.TriggerRateGivenOpportunity:P1}, condition-met miss {summary.ConditionMetMissRate:P1}. Check preconditions, cooldowns, or add an input hint.";
            }
            else
            {
                bool isMostlyDefensive = defensiveCount * 2 >= evaluatedCount;
                bool hasGainData = isMostlyDefensive
                    ? dmgTakenReductions.Count > 0
                    : (clearReductionsPct.Count > 0 || hitsReductions.Count > 0);
                bool hasMeasurableGain = isMostlyDefensive
                    ? (dmgTakenReductions.Count > 0 && summary.MedianDamageTakenReduction > 0d)
                    : ((clearReductionsPct.Count > 0 && summary.MedianClearTimeReductionPct >= targetClearTimeReductionPct)
                        || (hitsReductions.Count > 0 && summary.MedianHitsReduction >= 1.0));

                if (!hasGainData)
                {
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.InsufficientSamples;
                    summary.DiagnosisSummary = $"Step 3 (Gain): triggered ({summary.TriggerRateGivenOpportunity:P1}) but no valid non-death baseline clear/damage pairs were recorded; collect matched baseline samples.";
                }
                else if (hasMeasurableGain && blindTotal > 0 && summary.PerceivedFeedbackRate < 0.65)
                {
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.ImproveFeedbackOnly;
                    summary.DiagnosisSummary = $"Step 3-4 (Perception): real combat gain confirmed ({summary.MedianClearTimeReductionPct:F1}% clear-time drop) but player perception is only {summary.PerceivedFeedbackRate:P1}. Add a brief trigger icon/cue without changing difficulty.";
                }
                else if (hasMeasurableGain && blindTotal == 0)
                {
                    // F18: Never return KeepAsIs without blind perception evidence; report InsufficientSamples
                    // so dashboards reading only RecommendedAction cannot mistake unmeasured perception for healthy.
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.InsufficientSamples;
                    summary.DiagnosisSummary = $"Combat checks healthy ({summary.OpportunityRate:P1} opportunity, {summary.TriggerRateGivenOpportunity:P1} trigger, {summary.MedianClearTimeReductionPct:F1}% clear-time drop, death {summary.DeathRate:P1}), but blind perception is unmeasured (0 samples). Collect blind checks before concluding KeepAsIs.";
                }
                else if (hasMeasurableGain)
                {
                    summary.RecommendedAction = ProtectionWindowDiagnosticAction.KeepAsIs;
                    summary.DiagnosisSummary = $"Combat checks healthy: {summary.OpportunityRate:P1} opportunity, {summary.TriggerRateGivenOpportunity:P1} trigger, {summary.MedianClearTimeReductionPct:F1}% clear-time improvement, death {summary.DeathRate:P1}, perception {summary.PerceivedFeedbackRate:P1} ({blindTotal} blind checks). No director intervention needed.";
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
            if (_completed.Count > _maxCompletedHistory)
                _completed.RemoveAt(0);
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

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
