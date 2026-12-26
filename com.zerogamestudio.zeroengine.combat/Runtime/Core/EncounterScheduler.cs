using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.Core
{
    /// <summary>
    /// Host-authoritative deterministic room encounter scheduler unifying ordinary attacks,
    /// tactical reactions, Tier B synchronized cooperation sessions, and detached hazard leases.
    /// </summary>
    public sealed class EncounterScheduler
    {
        private sealed class ActorLedger
        {
            public CombatActorLifetime Actor;
            public ulong GroupId, StableOrder;
            public CombatRoleCategory DefaultRole;
            public double WaitSince, LastGrantTime, LastWaitKindChangedAt;
            public int ConsecutiveGrants, TotalGrants;
            public WaitDirectiveKind LastWaitKind;
        }

        private sealed class AnticipatedWindow
        {
            public long Id, SignalId;
            public ulong GroupId;
            public CombatActorLifetime Publisher, Target;
            public int ReservedUnits;
            public double ExpiresAt;
            public bool Consumed;
        }

        private sealed class TargetBurst
        {
            public readonly List<double> RecentGrants = new(8);
            public double LastDangerEndAt, BreathingUntil;
        }

        private struct ScoredIntent
        {
            public int OriginalIndex;
            public AttackIntent Intent;
            public CombatActorLifetime ChosenTarget;
            public CombatVector3 ChosenTargetPos;
            public float Score;
            public bool StarvationBoost;
            public ulong StableOrder;
            public double WaitDuration;
        }

        private const float StarvationScoreBonus = 1000f;
        private readonly Dictionary<ulong, EncounterSchedulerPolicy> policies = new();
        private readonly Dictionary<ulong, EncounterRolloutMode> groupRolloutModes = new();
        private readonly Dictionary<CombatActorId, ActorLedger> actors = new();
        private readonly Dictionary<long, AttackGrant> activeGrants = new();
        private readonly Dictionary<long, AnticipatedWindow> anticipatedWindows = new();
        private readonly Dictionary<CombatActorId, TargetBurst> targetBursts = new();
        private readonly Dictionary<ulong, Dictionary<CombatRoleCategory, int>> recentRoleCounts = new();
        private readonly List<EncounterDecisionTraceEntry> trace = new();
        private readonly List<ScoredIntent> scoredScratch = new(16);
        private readonly List<long> pruneScratch = new(16);
        private readonly Dictionary<CombatActorId, (int Left, int Right)> flankCounts = new();
        private readonly AttackIntent[] singleIntentScratch = new AttackIntent[1];
        private readonly List<AttackGrant> singleGrantScratch = new(1);
        private readonly List<WaitDirective> singleWaitScratch = new(1);
        private readonly int maxTraceEntries;
        private ulong nextStableOrder;
        private long nextGrantId, nextWindowId, batchTick;

        public EncounterScheduler(EncounterRolloutMode rolloutMode = EncounterRolloutMode.Enforced,
            HazardLeaseRegistry hazardLeases = null, int maxTraceEntries = 256)
        {
            RolloutMode = rolloutMode;
            HazardLeases = hazardLeases ?? new HazardLeaseRegistry();
            this.maxTraceEntries = Math.Max(0, maxTraceEntries);
        }

        public EncounterRolloutMode RolloutMode { get; set; }
        public HazardLeaseRegistry HazardLeases { get; }
        public long CurrentBatchTick => batchTick;
        public int ActiveGrantCount => activeGrants.Count;
        public int RegisteredActorCount => actors.Count;
        public IReadOnlyList<EncounterDecisionTraceEntry> Trace => trace;

        public void ConfigureGroup(ulong groupId, in EncounterSchedulerPolicy policy)
        {
            if (groupId == 0) throw new ArgumentOutOfRangeException(nameof(groupId));
            policies[groupId] = policy;
        }

        public void ConfigureGroup(ulong groupId, in EncounterSchedulerPolicy policy, EncounterRolloutMode rolloutMode)
        {
            ConfigureGroup(groupId, in policy);
            groupRolloutModes[groupId] = rolloutMode;
        }

        public EncounterSchedulerPolicy GetGroupPolicy(ulong groupId) =>
            policies.TryGetValue(groupId, out var p) ? p : EncounterSchedulerPolicy.CreateDefault();

        public EncounterRolloutMode GetGroupRolloutMode(ulong groupId) =>
            groupRolloutModes.TryGetValue(groupId, out var m) ? m : RolloutMode;

        public void RegisterActor(ulong groupId, CombatActorLifetime actor, CombatRoleCategory defaultRole, double now)
        {
            if (groupId == 0 || !actor.IsValid || !double.IsFinite(now)) return;
            if (actors.TryGetValue(actor.ActorId, out var e))
            {
                if (e.Actor.Generation != actor.Generation)
                {
                    ReleaseGrantsForActor(e.Actor);
                    e.ConsecutiveGrants = e.TotalGrants = 0;
                    e.LastGrantTime = e.LastWaitKindChangedAt = double.NegativeInfinity;
                    e.LastWaitKind = WaitDirectiveKind.None;
                    e.StableOrder = checked(++nextStableOrder);
                }
                e.Actor = actor; e.GroupId = groupId; e.DefaultRole = defaultRole; e.WaitSince = now;
                return;
            }
            actors.Add(actor.ActorId, new ActorLedger
            {
                Actor = actor, GroupId = groupId, DefaultRole = defaultRole, StableOrder = checked(++nextStableOrder),
                WaitSince = now, LastGrantTime = double.NegativeInfinity, LastWaitKindChangedAt = double.NegativeInfinity
            });
        }

        public void UnregisterActor(CombatActorLifetime actor)
        {
            if (!actor.IsValid) return;
            if (actors.TryGetValue(actor.ActorId, out var e) && e.Actor.Matches(actor)) actors.Remove(actor.ActorId);
            ReleaseGrantsForActor(actor);
            CancelAnticipatedWindowsByPublisher(actor);
        }

        public long OpenAnticipatedWindow(ulong groupId, long signalId, CombatActorLifetime publisher,
            CombatActorLifetime target, int reservedUnits, double now, double durationSeconds)
        {
            if (groupId == 0 || signalId <= 0 || !publisher.IsValid || reservedUnits <= 0 ||
                !double.IsFinite(now) || !double.IsFinite(durationSeconds) || durationSeconds <= 0.0) return 0L;
            PruneExpired(now);
            var policy = GetGroupPolicy(groupId);
            var (gUsed, tUsed) = ComputeUsage(groupId, target, now, 0L);
            if (reservedUnits > policy.MaxGroupBudget - gUsed || (target.IsValid && reservedUnits > policy.MaxTargetBudget - tUsed)) return 0L;

            long id = checked(++nextWindowId);
            anticipatedWindows.Add(id, new AnticipatedWindow
            { Id = id, GroupId = groupId, SignalId = signalId, Publisher = publisher, Target = target, ReservedUnits = reservedUnits, ExpiresAt = now + durationSeconds });
            return id;
        }

        public bool CancelAnticipatedWindow(long windowId) => windowId > 0 && anticipatedWindows.Remove(windowId);
        public int CancelAnticipatedWindowsByPublisher(CombatActorLifetime publisher) => !publisher.IsValid ? 0 : RemoveMatching(anticipatedWindows, publisher, static (w, p) => w.Publisher.Matches(p));
        public bool ReleaseGrant(long grantId) => grantId > 0 && activeGrants.Remove(grantId);
        public int ReleaseGrantsForActor(CombatActorLifetime actor) => !actor.IsValid ? 0 : RemoveMatching(activeGrants, actor, static (g, a) => g.Actor.Matches(a));
        public bool HasActiveGrant(CombatActorLifetime actor) => HasActiveGrantExcluding(actor, 0L);

        public bool CompleteGrant(long grantId, double now)
        {
            if (grantId <= 0 || !activeGrants.Remove(grantId, out var g)) return false;
            if (double.IsFinite(now) && actors.TryGetValue(g.Actor.ActorId, out var l) && l.Actor.Matches(g.Actor)) l.WaitSince = now;
            return true;
        }

        public bool TryReserveCooperationSession(ulong groupId, CombatActorLifetime leader, CombatActorLifetime target,
            int budgetCost, in AttackWindowSpec window, double now, out AttackGrant grant, out EncounterDenyReason denyReason)
        {
            grant = default; denyReason = EncounterDenyReason.InvalidRequest;
            if (groupId == 0 || !leader.IsValid || !target.IsValid || budgetCost <= 0 || !double.IsFinite(now)) return false;
            PruneExpired(now);
            var mode = GetGroupRolloutMode(groupId);
            if (mode == EncounterRolloutMode.Off) { denyReason = EncounterDenyReason.None; return true; }

            EnsureActorLedger(groupId, leader, CombatRoleCategory.Boss, now);
            var policy = GetGroupPolicy(groupId);
            if (HasActiveGrantExcluding(leader, 0L)) { denyReason = EncounterDenyReason.ActorBusy; return false; }

            var (gUsed, tUsed) = ComputeUsage(groupId, target, now, 0L);
            if (budgetCost > policy.MaxGroupBudget - gUsed) { denyReason = EncounterDenyReason.GroupBudgetFull; return false; }
            if (budgetCost > policy.MaxTargetBudget - tUsed) { denyReason = EncounterDenyReason.TargetBudgetFull; return false; }

            grant = IssueGrant(groupId, leader, target, "coop-session", AttackIntentKind.CooperationSession,
                CombatRoleCategory.Boss, budgetCost, now, window, 0L, 0f, false, mode == EncounterRolloutMode.Shadow, in policy);
            denyReason = EncounterDenyReason.None;
            return true;
        }

        public int PruneExpired(double now) => !double.IsFinite(now) ? 0
            : HazardLeases.PruneExpired(now)
              + RemoveMatching(activeGrants, now, static (g, t) => g.ExpiresAt <= t)
              + RemoveMatching(anticipatedWindows, now, static (w, t) => w.Consumed || w.ExpiresAt <= t);

        public void EvaluateBatch(double now, ReadOnlySpan<AttackIntent> intents, List<AttackGrant> outGrants, List<WaitDirective> outWaitDirectives)
        {
            if (outGrants == null) throw new ArgumentNullException(nameof(outGrants));
            if (outWaitDirectives == null) throw new ArgumentNullException(nameof(outWaitDirectives));
            if (!double.IsFinite(now)) throw new ArgumentOutOfRangeException(nameof(now));

            batchTick = checked(batchTick + 1);
            PruneExpired(now);
            flankCounts.Clear();
            if (intents.IsEmpty) return;

            scoredScratch.Clear();
            for (int i = 0; i < intents.Length; i++)
            {
                var intent = intents[i];
                if (intent.GroupId != 0 && GetGroupRolloutMode(intent.GroupId) == EncounterRolloutMode.Off) continue;
                if (intent.GroupId == 0 || !intent.Actor.IsValid || !intent.PrimaryTarget.IsValid || intent.BudgetCost <= 0 || !intent.Window.IsValid)
                { RecordTrace(now, intent.GroupId, intent.Actor, intent.PrimaryTarget, intent.IntentKey, intent.Kind, false, false, 0f, EncounterDenyReason.InvalidRequest, WaitDirectiveKind.None, 0L); continue; }

                var ledger = EnsureActorLedger(intent.GroupId, intent.Actor, intent.Role, now);
                var policy = GetGroupPolicy(intent.GroupId);
                var (target, targetPos, pressure) = SelectTarget(in intent, now);
                double waitDur = Math.Max(0.0, now - ledger.WaitSince);
                bool starved = waitDur >= policy.StarvationTimeoutSeconds;
                float posFit = float.IsFinite(intent.PositionFitScore) ? Math.Clamp(intent.PositionFitScore, 0f, 1f) : 0f;
                float score = intent.TacticalPriority + (float)waitDur * policy.WaitCompensationPerSecond
                    + ComputeRoleDeficit(intent.GroupId, intent.Role) * policy.RoleDeficitWeight + posFit * policy.PositionFitWeight
                    - ledger.ConsecutiveGrants * policy.ConsecutiveAttackPenalty - pressure * policy.TargetPressurePenalty
                    + (starved ? StarvationScoreBonus : 0f);
                scoredScratch.Add(new ScoredIntent { OriginalIndex = i, Intent = intent, ChosenTarget = target, ChosenTargetPos = targetPos, Score = score, StarvationBoost = starved, StableOrder = ledger.StableOrder, WaitDuration = waitDur });
            }

            scoredScratch.Sort(CompareScoredIntents);
            for (int i = 0; i < scoredScratch.Count; i++)
            {
                var item = scoredScratch[i];
                var intent = item.Intent;
                bool isShadow = GetGroupRolloutMode(intent.GroupId) == EncounterRolloutMode.Shadow;
                var policy = GetGroupPolicy(intent.GroupId);
                var deny = EvaluateAdmission(in item, i, in policy, now, out long matchedWinId);

                if (deny is EncounterDenyReason.TargetBudgetFull or EncounterDenyReason.RoleCapFull or EncounterDenyReason.BreathingWindowActive
                    or EncounterDenyReason.DangerWindowOverlap or EncounterDenyReason.HazardPressureCap &&
                    !intent.TargetLockedByTaunt && intent.AlternateTarget.IsValid && !intent.AlternateTarget.Matches(intent.PrimaryTarget))
                {
                    var alt = item;
                    bool wasPrimary = item.ChosenTarget.Matches(intent.PrimaryTarget);
                    alt.ChosenTarget = wasPrimary ? intent.AlternateTarget : intent.PrimaryTarget;
                    alt.ChosenTargetPos = wasPrimary ? intent.AlternateTargetPosition : intent.TargetPosition;
                    if (EvaluateAdmission(in alt, i, in policy, now, out long altWinId) == EncounterDenyReason.None)
                    { item = alt; deny = EncounterDenyReason.None; matchedWinId = altWinId; }
                }

                if (deny == EncounterDenyReason.None)
                {
                    if (matchedWinId > 0 && anticipatedWindows.TryGetValue(matchedWinId, out var win)) win.Consumed = true;
                    if (!isShadow && intent.ReplacingGrantId > 0L && activeGrants.TryGetValue(intent.ReplacingGrantId, out var prev) && prev.Actor.Matches(intent.Actor))
                        activeGrants.Remove(intent.ReplacingGrantId);
                    var grant = IssueGrant(intent.GroupId, intent.Actor, item.ChosenTarget, intent.IntentKey, intent.Kind,
                        intent.Role, intent.BudgetCost, now, intent.Window, intent.LinkedSignalId, item.Score, item.StarvationBoost, isShadow, in policy);
                    outGrants.Add(grant);
                    RecordTrace(now, intent.GroupId, intent.Actor, item.ChosenTarget, intent.IntentKey, intent.Kind, true, isShadow, item.Score, EncounterDenyReason.None, WaitDirectiveKind.None, grant.GrantId);
                }
                else
                {
                    var wait = BuildWaitDirective(in item, in policy, now, deny);
                    outWaitDirectives.Add(wait);
                    RecordTrace(now, intent.GroupId, intent.Actor, item.ChosenTarget, intent.IntentKey, intent.Kind, false, isShadow, item.Score, deny, wait.Kind, 0L);
                }
            }
        }

        public bool TryEvaluateSingle(double now, in AttackIntent intent, out AttackGrant grant, out WaitDirective waitDirective)
        {
            grant = default; waitDirective = default;
            var mode = intent.GroupId != 0 ? GetGroupRolloutMode(intent.GroupId) : RolloutMode;
            if (mode == EncounterRolloutMode.Off) return true;
            singleIntentScratch[0] = intent; singleGrantScratch.Clear(); singleWaitScratch.Clear();
            EvaluateBatch(now, singleIntentScratch, singleGrantScratch, singleWaitScratch);
            if (singleGrantScratch.Count > 0) { grant = singleGrantScratch[0]; return true; }
            if (singleWaitScratch.Count > 0) waitDirective = singleWaitScratch[0];
            return mode == EncounterRolloutMode.Shadow;
        }

        public (int GroupUsed, int TargetUsed) GetCurrentUsage(ulong groupId, CombatActorLifetime target, double now) { PruneExpired(now); return ComputeUsage(groupId, target, now, 0L); }

        public void Reset()
        {
            actors.Clear(); activeGrants.Clear(); anticipatedWindows.Clear(); targetBursts.Clear();
            recentRoleCounts.Clear(); trace.Clear(); scoredScratch.Clear(); pruneScratch.Clear();
            flankCounts.Clear(); HazardLeases.Reset(); batchTick = 0;
        }

        private EncounterDenyReason EvaluateAdmission(in ScoredIntent item, int idx, in EncounterSchedulerPolicy policy, double now, out long matchedWinId)
        {
            matchedWinId = 0L;
            var intent = item.Intent;
            long replaceId = intent.ReplacingGrantId > 0L && activeGrants.TryGetValue(intent.ReplacingGrantId, out var rg) && rg.Actor.Matches(intent.Actor) ? intent.ReplacingGrantId : 0L;
            if (HasActiveGrantExcluding(intent.Actor, replaceId)) return EncounterDenyReason.ActorBusy;

            long excludeSigId = 0L;
            if (intent.Kind == AttackIntentKind.TacticalReaction && intent.UseAnticipatedWindow && intent.LinkedSignalId > 0)
                foreach (var w in anticipatedWindows.Values)
                    if (w.GroupId == intent.GroupId && w.SignalId == intent.LinkedSignalId && !w.Consumed && w.ExpiresAt > now &&
                        w.ReservedUnits >= intent.BudgetCost && (!w.Target.IsValid || !item.ChosenTarget.IsValid || w.Target.Matches(item.ChosenTarget)))
                    { matchedWinId = w.Id; excludeSigId = intent.LinkedSignalId; break; }

            double candStart = now + intent.Window.ActiveStartOffset, candEnd = now + intent.Window.ActiveEndOffset;
            var hazard = HazardLeases.EvaluatePressure(intent.GroupId, item.ChosenTarget, now, candStart, candEnd, policy.MinDangerOverlapGapSeconds);
            var (gUsed, tUsed) = ComputeUsage(intent.GroupId, item.ChosenTarget, now, excludeSigId, replaceId, hazard.GroupPressure, hazard.TargetPressure);
            if (intent.BudgetCost > policy.MaxGroupBudget - gUsed) return EncounterDenyReason.GroupBudgetFull;
            if (intent.BudgetCost > policy.MaxTargetBudget - tUsed) return EncounterDenyReason.TargetBudgetFull;

            int roleUsed = intent.Role == CombatRoleCategory.AreaHazard ? hazard.AreaHazardCount : 0;
            foreach (var g in activeGrants.Values)
                if (g.GrantId != replaceId && g.GroupId == intent.GroupId && !g.IsShadowOnly && g.Role == intent.Role && g.AssignedTarget.Matches(item.ChosenTarget)) roleUsed++;
            if (roleUsed >= policy.GetRoleCap(intent.Role))
                return intent.Role == CombatRoleCategory.AreaHazard ? EncounterDenyReason.HazardPressureCap : EncounterDenyReason.RoleCapFull;

            if (targetBursts.TryGetValue(item.ChosenTarget.ActorId, out var burst) && now < burst.BreathingUntil && candStart < burst.BreathingUntil)
                return EncounterDenyReason.BreathingWindowActive;

            if (hazard.HasDangerOverlap || HasActiveDangerOverlap(intent.GroupId, item.ChosenTarget, candStart, candEnd, in policy, replaceId))
                return EncounterDenyReason.DangerWindowOverlap;

            if (intent.BudgetCost < policy.HighCostThreshold && policy.HighCostThreshold > 1)
                for (int j = idx + 1; j < scoredScratch.Count; j++)
                {
                    var w = scoredScratch[j];
                    if (w.Intent.GroupId == intent.GroupId && w.Intent.BudgetCost >= policy.HighCostThreshold &&
                        w.WaitDuration >= policy.HighCostReserveMaxWaitSeconds && w.Intent.BudgetCost <= policy.MaxGroupBudget &&
                        policy.MaxGroupBudget - (gUsed + intent.BudgetCost) < w.Intent.BudgetCost)
                        return EncounterDenyReason.HighCostBudgetReservoir;
                }
            return EncounterDenyReason.None;
        }

        private bool HasActiveGrantExcluding(CombatActorLifetime actor, long excludeGrantId)
        {
            if (!actor.IsValid) return false;
            foreach (var g in activeGrants.Values) if (g.GrantId != excludeGrantId && g.Actor.Matches(actor)) return true;
            return false;
        }

        private bool HasActiveDangerOverlap(ulong groupId, CombatActorLifetime target, double candStart, double candEnd, in EncounterSchedulerPolicy policy, long excludeGrantId)
        {
            if (candEnd <= candStart) return false;
            double gap = Math.Max(0.0, policy.MinDangerOverlapGapSeconds);
            foreach (var g in activeGrants.Values)
                if (g.GrantId != excludeGrantId && g.GroupId == groupId && g.AssignedTarget.Matches(target) &&
                    (!policy.AllowOverlapWithRecovery ? candStart < g.ExpiresAt + gap : g.ActiveEndAt > g.ActiveStartAt && candStart < g.ActiveEndAt + gap && g.ActiveStartAt < candEnd + gap))
                    return true;
            return false;
        }

        private (CombatActorLifetime Target, CombatVector3 Pos, int Pressure) SelectTarget(in AttackIntent intent, double now)
        {
            int pP = ComputeUsage(intent.GroupId, intent.PrimaryTarget, now, 0L, intent.ReplacingGrantId).TargetUsed;
            if (intent.TargetLockedByTaunt || !intent.AlternateTarget.IsValid || intent.AlternateTarget.Matches(intent.PrimaryTarget))
                return (intent.PrimaryTarget, intent.TargetPosition, pP);
            int aP = ComputeUsage(intent.GroupId, intent.AlternateTarget, now, 0L, intent.ReplacingGrantId).TargetUsed;
            return aP < pP ? (intent.AlternateTarget, intent.AlternateTargetPosition, aP) : (intent.PrimaryTarget, intent.TargetPosition, pP);
        }

        private (int GroupUsed, int TargetUsed) ComputeUsage(ulong groupId, CombatActorLifetime target, double now, long excludeSigId, long excludeGrantId = 0L)
        {
            var hz = HazardLeases.EvaluatePressure(groupId, target, now, 0.0, 0.0, 0.0);
            return ComputeUsage(groupId, target, now, excludeSigId, excludeGrantId, hz.GroupPressure, hz.TargetPressure);
        }

        private (int GroupUsed, int TargetUsed) ComputeUsage(ulong groupId, CombatActorLifetime target, double now, long excludeSigId, long excludeGrantId, int hzGroup, int hzTarget)
        {
            int gUsed = hzGroup, tUsed = hzTarget;
            foreach (var g in activeGrants.Values)
            {
                if (g.GrantId == excludeGrantId || g.GroupId != groupId || g.IsShadowOnly) continue;
                gUsed += g.BudgetCost;
                if (target.IsValid && g.AssignedTarget.Matches(target)) tUsed += g.BudgetCost;
            }
            foreach (var w in anticipatedWindows.Values)
            {
                if (w.GroupId != groupId || w.Consumed || w.ExpiresAt <= now || (excludeSigId > 0 && w.SignalId == excludeSigId)) continue;
                gUsed += w.ReservedUnits;
                if (target.IsValid && (!w.Target.IsValid || w.Target.Matches(target))) tUsed += w.ReservedUnits;
            }
            return (gUsed, tUsed);
        }

        private AttackGrant IssueGrant(ulong groupId, CombatActorLifetime actor, CombatActorLifetime target, string key,
            AttackIntentKind kind, CombatRoleCategory role, int cost, double now, in AttackWindowSpec win, long sigId,
            float score, bool starved, bool isShadow, in EncounterSchedulerPolicy policy)
        {
            double activeStart = now + win.ActiveStartOffset, activeEnd = now + win.ActiveEndOffset, expiresAt = now + Math.Max(0.05, win.ExecutionDuration);
            var grant = new AttackGrant(checked(++nextGrantId), groupId, actor, target, key, kind, role, cost, now, activeStart, activeEnd, expiresAt, sigId, score, starved, isShadow);
            if (!isShadow)
            {
                activeGrants.Add(grant.GrantId, grant);
                foreach (var peer in actors.Values)
                {
                    if (peer.GroupId != groupId) continue;
                    if (peer.Actor.Matches(actor)) { peer.LastGrantTime = now; peer.WaitSince = expiresAt; peer.ConsecutiveGrants++; peer.TotalGrants++; peer.LastWaitKind = WaitDirectiveKind.None; }
                    else peer.ConsecutiveGrants = 0;
                }
                if (!recentRoleCounts.TryGetValue(groupId, out var counts)) recentRoleCounts[groupId] = counts = new();
                counts[role] = counts.TryGetValue(role, out int c) ? c + 1 : 1;
                RecordTargetBurst(target, now, activeEnd, in policy);
            }
            return grant;
        }

        private float ComputeRoleDeficit(ulong groupId, CombatRoleCategory role)
        {
            if (!recentRoleCounts.TryGetValue(groupId, out var counts) || counts.Count == 0) return 0f;
            int total = 0;
            foreach (var v in counts.Values) total += v;
            if (total <= 0) return 0f;
            counts.TryGetValue(role, out int roleTotal);
            float avg = (float)total / counts.Count;
            return Math.Max(0f, (avg - roleTotal) / Math.Max(1f, avg));
        }

        private void RecordTargetBurst(CombatActorLifetime target, double now, double activeEnd, in EncounterSchedulerPolicy policy)
        {
            if (!target.IsValid) return;
            if (!targetBursts.TryGetValue(target.ActorId, out var b)) targetBursts[target.ActorId] = b = new();
            double cutoff = now - Math.Max(0.1, policy.BurstWindowSeconds);
            for (int i = b.RecentGrants.Count - 1; i >= 0; i--) if (b.RecentGrants[i] < cutoff) b.RecentGrants.RemoveAt(i);
            b.RecentGrants.Add(now);
            if (activeEnd > b.LastDangerEndAt) b.LastDangerEndAt = activeEnd;
            if (policy.BurstPressureThreshold > 0 && policy.BreathingWindowSeconds > 0.0 && b.RecentGrants.Count >= policy.BurstPressureThreshold)
            { b.BreathingUntil = Math.Max(b.BreathingUntil, Math.Max(now, b.LastDangerEndAt) + policy.BreathingWindowSeconds); b.RecentGrants.Clear(); }
        }

        private WaitDirective BuildWaitDirective(in ScoredIntent item, in EncounterSchedulerPolicy policy, double now, EncounterDenyReason deny)
        {
            var intent = item.Intent;
            var ledger = EnsureActorLedger(intent.GroupId, intent.Actor, intent.Role, now);
            float dx = intent.ActorPosition.X - item.ChosenTargetPos.X;
            float spacing = intent.Role is CombatRoleCategory.Ranged or CombatRoleCategory.Support ? policy.PreferredRangedSpacing : policy.PreferredFlankSpacing;
            double hold = Math.Max(0.25, policy.WaitDirectiveHysteresisSeconds);
            WaitDirectiveKind kind;
            float offsetX;

            if (deny == EncounterDenyReason.BreathingWindowActive)
            {
                kind = WaitDirectiveKind.BackOffBreathing;
                offsetX = (dx >= 0f ? 1f : -1f) * (spacing + 1.2f);
                if (targetBursts.TryGetValue(item.ChosenTarget.ActorId, out var b)) hold = Math.Max(0.20, b.BreathingUntil - now);
            }
            else if (intent.Role is CombatRoleCategory.Ranged or CombatRoleCategory.Support)
            { kind = WaitDirectiveKind.MaintainRange; offsetX = (dx >= 0f ? 1f : -1f) * spacing; }
            else
            {
                flankCounts.TryGetValue(item.ChosenTarget.ActorId, out var s);
                bool keep = (ledger.LastWaitKind is WaitDirectiveKind.FlankLeft or WaitDirectiveKind.FlankRight) && now - ledger.LastWaitKindChangedAt < policy.WaitDirectiveHysteresisSeconds;
                kind = keep ? ledger.LastWaitKind : (s.Left < s.Right || (s.Left == s.Right && dx < 0f) ? WaitDirectiveKind.FlankLeft : WaitDirectiveKind.FlankRight);
                flankCounts[item.ChosenTarget.ActorId] = kind == WaitDirectiveKind.FlankLeft ? (s.Left + 1, s.Right) : (s.Left, s.Right + 1);
                offsetX = kind == WaitDirectiveKind.FlankLeft ? -spacing : spacing;
            }

            if (ledger.LastWaitKind != kind) { ledger.LastWaitKind = kind; ledger.LastWaitKindChangedAt = now; }
            return new WaitDirective(intent.Actor, item.ChosenTarget, kind, offsetX, Math.Abs(offsetX), hold, deny);
        }

        private ActorLedger EnsureActorLedger(ulong groupId, CombatActorLifetime actor, CombatRoleCategory role, double now)
        {
            if (actors.TryGetValue(actor.ActorId, out var e) && e.Actor.Matches(actor)) { e.GroupId = groupId; return e; }
            RegisterActor(groupId, actor, role, now);
            return actors[actor.ActorId];
        }

        private int RemoveMatching<TVal, TState>(Dictionary<long, TVal> dict, TState state, Func<TVal, TState, bool> match)
        {
            if (dict.Count == 0) return 0;
            pruneScratch.Clear();
            foreach (var p in dict) if (match(p.Value, state)) pruneScratch.Add(p.Key);
            int removed = 0;
            for (int i = 0; i < pruneScratch.Count; i++) if (dict.Remove(pruneScratch[i])) removed++;
            pruneScratch.Clear();
            return removed;
        }

        private void RecordTrace(double now, ulong groupId, CombatActorLifetime actor, CombatActorLifetime target,
            string key, AttackIntentKind kind, bool granted, bool shadowOnly, float score, EncounterDenyReason deny, WaitDirectiveKind wait, long grantId)
        {
            if (maxTraceEntries <= 0) return;
            if (trace.Count >= maxTraceEntries) trace.RemoveAt(0);
            trace.Add(new EncounterDecisionTraceEntry(batchTick, now, groupId, actor, target, key, kind, granted, shadowOnly, score, deny, wait, grantId));
        }

        private static int CompareScoredIntents(ScoredIntent a, ScoredIntent b)
        {
            int c = b.Score.CompareTo(a.Score);
            return c != 0 ? c : (c = b.WaitDuration.CompareTo(a.WaitDuration)) != 0 ? c : (c = a.StableOrder.CompareTo(b.StableOrder)) != 0 ? c : a.OriginalIndex.CompareTo(b.OriginalIndex);
        }
    }
}
