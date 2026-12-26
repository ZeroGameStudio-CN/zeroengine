using System;

namespace ZeroEngine.Combat.Core
{
    public enum EncounterRolloutMode : byte { Off = 0, Shadow = 1, Enforced = 2 }
    public enum CombatRoleCategory : byte { Melee = 0, Ranged = 1, Control = 2, AreaHazard = 3, Support = 4, Boss = 5 }
    public enum AttackIntentKind : byte { Ordinary = 0, TacticalReaction = 1, CooperationSession = 2 }
    public enum WaitDirectiveKind : byte { None = 0, HoldPosition = 1, FlankLeft = 2, FlankRight = 3, MaintainRange = 4, CircleSpacing = 5, BackOffBreathing = 6 }

    public enum EncounterDenyReason : byte
    {
        None = 0, InvalidRequest = 1, ActorBusy = 2, GroupBudgetFull = 3, TargetBudgetFull = 4,
        RoleCapFull = 5, DangerWindowOverlap = 6, BreathingWindowActive = 7,
        HighCostBudgetReservoir = 8, HazardPressureCap = 9, OutscoredInBatch = 10, ShadowModeObserved = 11
    }

    /// <summary>Four-stage attack timing window: windup, active danger, recovery, and cooldown.</summary>
    [Serializable]
    public struct AttackWindowSpec : IEquatable<AttackWindowSpec>
    {
        public double WindupSeconds, ActiveDangerSeconds, RecoverySeconds, CooldownSeconds;

        public AttackWindowSpec(double windupSeconds, double activeDangerSeconds, double recoverySeconds, double cooldownSeconds = 0.0)
        {
            WindupSeconds = NonNeg(windupSeconds); ActiveDangerSeconds = NonNeg(activeDangerSeconds);
            RecoverySeconds = NonNeg(recoverySeconds); CooldownSeconds = NonNeg(cooldownSeconds);
        }

        public static AttackWindowSpec Default => new(0.35, 0.25, 0.40, 0.20);
        public double ActiveStartOffset => NonNeg(WindupSeconds);
        public double ActiveEndOffset => ActiveStartOffset + NonNeg(ActiveDangerSeconds);
        public double ExecutionDuration => ActiveEndOffset + NonNeg(RecoverySeconds);
        public double TotalDuration => ExecutionDuration + NonNeg(CooldownSeconds);
        public bool IsValid => FiniteNonNeg(WindupSeconds) && FiniteNonNeg(ActiveDangerSeconds) && FiniteNonNeg(RecoverySeconds) && FiniteNonNeg(CooldownSeconds);

        public bool Equals(AttackWindowSpec o) =>
            WindupSeconds.Equals(o.WindupSeconds) && ActiveDangerSeconds.Equals(o.ActiveDangerSeconds) &&
            RecoverySeconds.Equals(o.RecoverySeconds) && CooldownSeconds.Equals(o.CooldownSeconds);
        public override bool Equals(object obj) => obj is AttackWindowSpec o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(WindupSeconds, ActiveDangerSeconds, RecoverySeconds, CooldownSeconds);
        private static double NonNeg(double v) => double.IsFinite(v) && v > 0.0 ? v : 0.0;
        private static bool FiniteNonNeg(double v) => double.IsFinite(v) && v >= 0.0;
    }

    /// <summary>Tuning policy for one room-level encounter scheduler group.</summary>
    [Serializable]
    public struct EncounterSchedulerPolicy
    {
        public int MaxGroupBudget, MaxTargetBudget, MaxMeleePerTarget, MaxRangedPerTarget, MaxControlPerTarget, MaxAreaHazardPerTarget;
        public double MinDangerOverlapGapSeconds, BreathingWindowSeconds, BurstWindowSeconds;
        public int BurstPressureThreshold, HighCostThreshold;
        public float WaitCompensationPerSecond, RoleDeficitWeight, PositionFitWeight, ConsecutiveAttackPenalty, TargetPressurePenalty;
        public double StarvationTimeoutSeconds, HighCostReserveMaxWaitSeconds, WaitDirectiveHysteresisSeconds;
        public bool AllowOverlapWithRecovery;
        public float PreferredFlankSpacing, PreferredRangedSpacing;

        public static EncounterSchedulerPolicy CreateDefault(int maxGroupBudget = 2, int maxTargetBudget = 1) => new()
        {
            MaxGroupBudget = Math.Max(1, maxGroupBudget), MaxTargetBudget = Math.Max(1, maxTargetBudget),
            MaxMeleePerTarget = Math.Max(1, maxTargetBudget), MaxRangedPerTarget = Math.Max(2, maxGroupBudget),
            MaxControlPerTarget = 1, MaxAreaHazardPerTarget = 2,
            MinDangerOverlapGapSeconds = 0.30, BreathingWindowSeconds = 0.45, BurstPressureThreshold = 2, BurstWindowSeconds = 3.0,
            WaitCompensationPerSecond = 2.5f, RoleDeficitWeight = 3.0f, PositionFitWeight = 2.0f,
            ConsecutiveAttackPenalty = 4.5f, TargetPressurePenalty = 3.0f,
            StarvationTimeoutSeconds = 4.5, HighCostThreshold = 2, HighCostReserveMaxWaitSeconds = 2.0,
            AllowOverlapWithRecovery = true, PreferredFlankSpacing = 3.2f, PreferredRangedSpacing = 6.5f, WaitDirectiveHysteresisSeconds = 0.65
        };

        public int GetRoleCap(CombatRoleCategory role) => role switch
        {
            CombatRoleCategory.Melee => Math.Max(1, MaxMeleePerTarget),
            CombatRoleCategory.Ranged => Math.Max(1, MaxRangedPerTarget),
            CombatRoleCategory.Control => Math.Max(1, MaxControlPerTarget),
            CombatRoleCategory.AreaHazard => Math.Max(1, MaxAreaHazardPerTarget),
            _ => Math.Max(1, MaxGroupBudget)
        };
    }

    public struct AttackIntent
    {
        public ulong GroupId;
        public CombatActorLifetime Actor, PrimaryTarget, AlternateTarget;
        public bool TargetLockedByTaunt, UseAnticipatedWindow;
        public string IntentKey;
        public AttackIntentKind Kind;
        public CombatRoleCategory Role;
        public int BudgetCost;
        public float TacticalPriority, PositionFitScore;
        public CombatVector3 ActorPosition, TargetPosition, AlternateTargetPosition;
        public AttackWindowSpec Window;
        public long LinkedSignalId, ReplacingGrantId;
    }

    public readonly struct AttackGrant
    {
        public long GrantId { get; }
        public ulong GroupId { get; }
        public CombatActorLifetime Actor { get; }
        public CombatActorLifetime AssignedTarget { get; }
        public string IntentKey { get; }
        public AttackIntentKind Kind { get; }
        public CombatRoleCategory Role { get; }
        public int BudgetCost { get; }
        public double IssuedAt { get; }
        public double ActiveStartAt { get; }
        public double ActiveEndAt { get; }
        public double ExpiresAt { get; }
        public long LinkedSignalId { get; }
        public float Score { get; }
        public bool StarvationBoostApplied { get; }
        public bool IsShadowOnly { get; }

        public AttackGrant(long grantId, ulong groupId, CombatActorLifetime actor, CombatActorLifetime assignedTarget,
            string intentKey, AttackIntentKind kind, CombatRoleCategory role, int budgetCost, double issuedAt,
            double activeStartAt, double activeEndAt, double expiresAt, long linkedSignalId, float score,
            bool starvationBoostApplied, bool isShadowOnly)
        {
            GrantId = grantId; GroupId = groupId; Actor = actor; AssignedTarget = assignedTarget;
            IntentKey = intentKey ?? string.Empty; Kind = kind; Role = role; BudgetCost = budgetCost;
            IssuedAt = issuedAt; ActiveStartAt = activeStartAt; ActiveEndAt = activeEndAt; ExpiresAt = expiresAt;
            LinkedSignalId = linkedSignalId; Score = score; StarvationBoostApplied = starvationBoostApplied; IsShadowOnly = isShadowOnly;
        }
    }

    public readonly struct WaitDirective
    {
        public CombatActorLifetime Actor { get; }
        public CombatActorLifetime Target { get; }
        public WaitDirectiveKind Kind { get; }
        public float DesiredOffsetX { get; }
        public float DesiredDistance { get; }
        public double SuggestedHoldSeconds { get; }
        public EncounterDenyReason Reason { get; }

        public WaitDirective(CombatActorLifetime actor, CombatActorLifetime target, WaitDirectiveKind kind,
            float desiredOffsetX, float desiredDistance, double suggestedHoldSeconds, EncounterDenyReason reason)
        {
            Actor = actor; Target = target; Kind = kind; DesiredOffsetX = desiredOffsetX;
            DesiredDistance = desiredDistance; SuggestedHoldSeconds = suggestedHoldSeconds; Reason = reason;
        }
    }

    public readonly struct EncounterDecisionTraceEntry
    {
        public long BatchTick { get; }
        public double Time { get; }
        public ulong GroupId { get; }
        public CombatActorLifetime Actor { get; }
        public CombatActorLifetime Target { get; }
        public string IntentKey { get; }
        public AttackIntentKind Kind { get; }
        public bool Granted { get; }
        public bool ShadowOnly { get; }
        public float Score { get; }
        public EncounterDenyReason DenyReason { get; }
        public WaitDirectiveKind WaitKind { get; }
        public long GrantId { get; }

        public EncounterDecisionTraceEntry(long batchTick, double time, ulong groupId, CombatActorLifetime actor,
            CombatActorLifetime target, string intentKey, AttackIntentKind kind, bool granted, bool shadowOnly,
            float score, EncounterDenyReason denyReason, WaitDirectiveKind waitKind, long grantId)
        {
            BatchTick = batchTick; Time = time; GroupId = groupId; Actor = actor; Target = target;
            IntentKey = intentKey ?? string.Empty; Kind = kind; Granted = granted; ShadowOnly = shadowOnly;
            Score = score; DenyReason = denyReason; WaitKind = waitKind; GrantId = grantId;
        }
    }
}
