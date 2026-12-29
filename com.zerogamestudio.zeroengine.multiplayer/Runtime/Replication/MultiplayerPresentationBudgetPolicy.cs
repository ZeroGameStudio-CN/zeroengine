using System;

namespace ZeroEngine.Multiplayer.Replication
{
    public enum MultiplayerPresentationBudgetTier : byte
    {
        Standard = 0,
        Crowd = 1,
        LargeCrowd = 2
    }

    public enum MultiplayerPresentationCueImportance : byte
    {
        Cosmetic = 0,
        Secondary = 1,
        Gameplay = 2,
        Critical = 3
    }

    /// <summary>
    /// Immutable presentation/bandwidth budget computed from the active player count (1–8+).
    /// Keeps 1–4P rooms at full fidelity while protecting low-spec GPUs and network fanout in 5–8P rooms.
    /// </summary>
    public readonly struct MultiplayerPresentationBudgetSnapshot : IEquatable<MultiplayerPresentationBudgetSnapshot>
    {
        public MultiplayerPresentationBudgetTier Tier { get; }
        public int ActivePlayerCount { get; }
        public int MaxRemoteSecondaryCuesPerTick { get; }
        public int MaxBloodCuesPerBatch { get; }
        public float DamageNumberMergeWindowSeconds { get; }
        public float RemoteSecondaryKeepRate { get; }
        public float MaxCosmeticDistanceFromLocal { get; }

        public MultiplayerPresentationBudgetSnapshot(
            MultiplayerPresentationBudgetTier tier,
            int activePlayerCount,
            int maxRemoteSecondaryCuesPerTick,
            int maxBloodCuesPerBatch,
            float damageNumberMergeWindowSeconds,
            float remoteSecondaryKeepRate,
            float maxCosmeticDistanceFromLocal)
        {
            Tier = tier;
            ActivePlayerCount = activePlayerCount;
            MaxRemoteSecondaryCuesPerTick = maxRemoteSecondaryCuesPerTick;
            MaxBloodCuesPerBatch = maxBloodCuesPerBatch;
            DamageNumberMergeWindowSeconds = damageNumberMergeWindowSeconds;
            RemoteSecondaryKeepRate = remoteSecondaryKeepRate;
            MaxCosmeticDistanceFromLocal = maxCosmeticDistanceFromLocal;
        }

        public bool Equals(MultiplayerPresentationBudgetSnapshot other) =>
            Tier == other.Tier &&
            ActivePlayerCount == other.ActivePlayerCount &&
            MaxRemoteSecondaryCuesPerTick == other.MaxRemoteSecondaryCuesPerTick &&
            MaxBloodCuesPerBatch == other.MaxBloodCuesPerBatch &&
            DamageNumberMergeWindowSeconds.Equals(other.DamageNumberMergeWindowSeconds) &&
            RemoteSecondaryKeepRate.Equals(other.RemoteSecondaryKeepRate) &&
            MaxCosmeticDistanceFromLocal.Equals(other.MaxCosmeticDistanceFromLocal);

        public override bool Equals(object obj) => obj is MultiplayerPresentationBudgetSnapshot other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(
            Tier,
            ActivePlayerCount,
            MaxRemoteSecondaryCuesPerTick,
            MaxBloodCuesPerBatch,
            DamageNumberMergeWindowSeconds,
            RemoteSecondaryKeepRate,
            MaxCosmeticDistanceFromLocal);
    }

    /// <summary>
    /// Deterministic, zero-allocation presentation scaling policy for 1–8+ player sessions.
    /// Local player feedback and Gameplay/Critical cues (telegraphs, boss attacks, downed orbs, death bursts)
    /// are never suppressed regardless of player count.
    /// </summary>
    public static class MultiplayerPresentationBudgetPolicy
    {
        public static MultiplayerPresentationBudgetSnapshot Evaluate(int activePlayerCount)
        {
            int count = Math.Max(1, activePlayerCount);
            if (count <= 4)
            {
                return new MultiplayerPresentationBudgetSnapshot(
                    MultiplayerPresentationBudgetTier.Standard,
                    count,
                    maxRemoteSecondaryCuesPerTick: 24,
                    maxBloodCuesPerBatch: BloodWorldCueBudgeter.DefaultMaxCuesPerBatch,
                    damageNumberMergeWindowSeconds: 0.08f,
                    remoteSecondaryKeepRate: 1.0f,
                    maxCosmeticDistanceFromLocal: float.PositiveInfinity);
            }

            if (count <= 6)
            {
                return new MultiplayerPresentationBudgetSnapshot(
                    MultiplayerPresentationBudgetTier.Crowd,
                    count,
                    maxRemoteSecondaryCuesPerTick: 16,
                    maxBloodCuesPerBatch: 2,
                    damageNumberMergeWindowSeconds: 0.12f,
                    remoteSecondaryKeepRate: 0.65f,
                    maxCosmeticDistanceFromLocal: 28f);
            }

            return new MultiplayerPresentationBudgetSnapshot(
                MultiplayerPresentationBudgetTier.LargeCrowd,
                count,
                maxRemoteSecondaryCuesPerTick: 10,
                maxBloodCuesPerBatch: 1,
                damageNumberMergeWindowSeconds: 0.16f,
                remoteSecondaryKeepRate: 0.45f,
                maxCosmeticDistanceFromLocal: 20f);
        }

        public static bool ShouldEmitCue(
            in MultiplayerPresentationBudgetSnapshot budget,
            bool isLocalActor,
            MultiplayerPresentationCueImportance importance,
            float distanceFromLocal,
            uint deterministicHash,
            int remoteSecondaryEmittedThisTick)
        {
            if (isLocalActor || importance >= MultiplayerPresentationCueImportance.Gameplay)
                return true;

            if (remoteSecondaryEmittedThisTick >= budget.MaxRemoteSecondaryCuesPerTick)
                return false;

            if (importance == MultiplayerPresentationCueImportance.Cosmetic &&
                float.IsFinite(budget.MaxCosmeticDistanceFromLocal) &&
                float.IsFinite(distanceFromLocal) &&
                distanceFromLocal > budget.MaxCosmeticDistanceFromLocal)
            {
                return false;
            }

            if (budget.RemoteSecondaryKeepRate >= 0.999f)
                return true;

            uint threshold = (uint)Math.Clamp((int)Math.Round(budget.RemoteSecondaryKeepRate * 1000.0), 0, 1000);
            return (deterministicHash % 1000u) < threshold;
        }
    }
}
