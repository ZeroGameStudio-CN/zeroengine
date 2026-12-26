using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.Core
{
    public enum TacticalTargetKind : byte { None = 0, EnemyTarget = 1, AllyTarget = 2, Self = 3, GroundPosition = 4, OwnedEffect = 5, RevivalCandidate = 6 }
    public enum TacticalSignalState : byte { Published = 0, Matched = 1, Claimed = 2, Committed = 3, Expired = 4, Cancelled = 5 }
    public enum TacticalPublishResult : byte { Published = 0, InvalidRequest = 1, DuplicateCastSignal = 2, HopLimitExceeded = 3 }

    [Serializable]
    public struct TacticalTargetPayload : IEquatable<TacticalTargetPayload>
    {
        public TacticalTargetKind Kind;
        public CombatActorLifetime Actor;
        public CombatVector3 Position;
        public long CastId, EffectInstanceId;

        public static TacticalTargetPayload ForEnemy(CombatActorLifetime enemy, CombatVector3 pos = default) => new() { Kind = TacticalTargetKind.EnemyTarget, Actor = enemy, Position = pos };
        public static TacticalTargetPayload ForAlly(CombatActorLifetime ally, CombatVector3 pos = default) => new() { Kind = TacticalTargetKind.AllyTarget, Actor = ally, Position = pos };
        public static TacticalTargetPayload ForSelf(CombatActorLifetime self, CombatVector3 pos = default) => new() { Kind = TacticalTargetKind.Self, Actor = self, Position = pos };
        public static TacticalTargetPayload ForGround(CombatVector3 pos) => new() { Kind = TacticalTargetKind.GroundPosition, Position = pos };
        public static TacticalTargetPayload ForOwnedEffect(CombatActorLifetime owner, long castId, long effectId, CombatVector3 pos = default) =>
            new() { Kind = TacticalTargetKind.OwnedEffect, Actor = owner, CastId = castId, EffectInstanceId = effectId, Position = pos };
        public static TacticalTargetPayload ForRevival(CombatActorLifetime ally, CombatVector3 pos = default) => new() { Kind = TacticalTargetKind.RevivalCandidate, Actor = ally, Position = pos };

        public bool Equals(TacticalTargetPayload o) => Kind == o.Kind && Actor == o.Actor && Position == o.Position && CastId == o.CastId && EffectInstanceId == o.EffectInstanceId;
        public override bool Equals(object obj) => obj is TacticalTargetPayload o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Kind, Actor, Position, CastId, EffectInstanceId);
    }

    public struct TacticalSignalRequest
    {
        public ulong GroupId;
        public string SignalKey;
        public CombatActorLifetime Publisher;
        public long CastId;
        public TacticalTargetPayload Target;
        public double TtlSeconds, AnticipatedWindowSeconds;
        public int MaxClaims, HopDepth, MaxHopDepth, AnticipatedBudgetUnits;
        public float Priority;
    }

    public readonly struct TacticalSignalSnapshot
    {
        public long SignalId { get; }
        public ulong GroupId { get; }
        public string SignalKey { get; }
        public CombatActorLifetime Publisher { get; }
        public long CastId { get; }
        public TacticalTargetPayload Target { get; }
        public double PublishedAt { get; }
        public double ExpiresAt { get; }
        public TacticalSignalState State { get; }
        public int HopDepth { get; }
        public int MaxHopDepth { get; }
        public int MaxClaims { get; }
        public int ClaimedCount { get; }
        public int CommittedCount { get; }
        public float Priority { get; }
        public long AnticipatedWindowId { get; }
        public bool HasRemainingClaims => ClaimedCount + CommittedCount < MaxClaims;

        public TacticalSignalSnapshot(long signalId, ulong groupId, string signalKey, CombatActorLifetime publisher, long castId,
            TacticalTargetPayload target, double publishedAt, double expiresAt, TacticalSignalState state, int hopDepth,
            int maxHopDepth, int maxClaims, int claimedCount, int committedCount, float priority, long anticipatedWindowId)
        {
            SignalId = signalId; GroupId = groupId; SignalKey = signalKey ?? string.Empty; Publisher = publisher; CastId = castId;
            Target = target; PublishedAt = publishedAt; ExpiresAt = expiresAt; State = state; HopDepth = hopDepth;
            MaxHopDepth = maxHopDepth; MaxClaims = maxClaims; ClaimedCount = claimedCount; CommittedCount = committedCount;
            Priority = priority; AnticipatedWindowId = anticipatedWindowId;
        }
    }

    /// <summary>Room-level tactical channel for decoupled Tier A multi-boss cooperation without pre-freezing partners.</summary>
    public sealed class TacticalChannel
    {
        private sealed class Record
        {
            public long Id, CastId, WindowId;
            public ulong GroupId;
            public string Key;
            public CombatActorLifetime Publisher;
            public TacticalTargetPayload Target;
            public double PublishedAt, ExpiresAt;
            public TacticalSignalState State;
            public int HopDepth, MaxHopDepth, MaxClaims;
            public float Priority;
            public readonly List<CombatActorLifetime> Claimers = new(2), Committers = new(2);
            public TacticalSignalSnapshot Snap() => new(Id, GroupId, Key, Publisher, CastId, Target, PublishedAt, ExpiresAt,
                State, HopDepth, MaxHopDepth, MaxClaims, Claimers.Count, Committers.Count, Priority, WindowId);
        }

        private const int MaxCastDedupEntries = 2048;
        private static readonly IComparer<TacticalSignalSnapshot> SignalComparer = Comparer<TacticalSignalSnapshot>.Create((a, b) =>
        {
            int c = b.Priority.CompareTo(a.Priority);
            return c != 0 ? c : (c = a.PublishedAt.CompareTo(b.PublishedAt)) != 0 ? c : a.SignalId.CompareTo(b.SignalId);
        });

        private readonly Dictionary<long, Record> signals = new();
        private readonly HashSet<(CombatActorLifetime Publisher, long CastId, string Key)> castDedup = new();
        private readonly Queue<(CombatActorLifetime Publisher, long CastId, string Key)> castDedupOrder = new();
        private readonly List<long> scratchIds = new();
        private long nextSignalId;

        public int ActiveSignalCount => signals.Count;

        public TacticalPublishResult Publish(in TacticalSignalRequest req, double now, out long signalId, EncounterScheduler scheduler = null)
        {
            signalId = 0L;
            if (req.GroupId == 0 || string.IsNullOrWhiteSpace(req.SignalKey) || !req.Publisher.IsValid ||
                !double.IsFinite(now) || !double.IsFinite(req.TtlSeconds) || req.TtlSeconds <= 0.0 || req.HopDepth < 0)
                return TacticalPublishResult.InvalidRequest;

            PruneExpired(now, scheduler);
            int maxHop = req.MaxHopDepth <= 0 ? 1 : req.MaxHopDepth;
            if (req.HopDepth > maxHop) return TacticalPublishResult.HopLimitExceeded;

            string key = req.SignalKey.Trim();
            if (req.CastId > 0)
            {
                var dk = (req.Publisher, req.CastId, key);
                if (!castDedup.Add(dk)) return TacticalPublishResult.DuplicateCastSignal;
                castDedupOrder.Enqueue(dk);
                while (castDedupOrder.Count > MaxCastDedupEntries) castDedup.Remove(castDedupOrder.Dequeue());
            }

            long id = checked(++nextSignalId), winId = 0L;
            if (scheduler != null && req.AnticipatedBudgetUnits > 0 && req.AnticipatedWindowSeconds > 0.0)
                winId = scheduler.OpenAnticipatedWindow(req.GroupId, id, req.Publisher,
                    req.Target.Kind == TacticalTargetKind.EnemyTarget ? req.Target.Actor : CombatActorLifetime.None,
                    req.AnticipatedBudgetUnits, now, Math.Min(req.TtlSeconds, req.AnticipatedWindowSeconds));

            signals.Add(id, new Record
            {
                Id = id, GroupId = req.GroupId, Key = key, Publisher = req.Publisher, CastId = req.CastId, Target = req.Target,
                PublishedAt = now, ExpiresAt = now + req.TtlSeconds, State = TacticalSignalState.Published, HopDepth = req.HopDepth,
                MaxHopDepth = maxHop, MaxClaims = Math.Max(1, req.MaxClaims), Priority = float.IsFinite(req.Priority) ? req.Priority : 0f, WindowId = winId
            });
            signalId = id;
            return TacticalPublishResult.Published;
        }

        public int QueryMatching(ulong groupId, CombatActorLifetime listener, string signalKey, double now,
            List<TacticalSignalSnapshot> results, bool allowSelf = false, EncounterScheduler scheduler = null)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            if (groupId == 0 || !listener.IsValid || !double.IsFinite(now)) return 0;

            PruneExpired(now, scheduler);
            int startIdx = results.Count, added = 0;
            bool matchAny = string.IsNullOrWhiteSpace(signalKey);
            foreach (var r in signals.Values)
            {
                if (r.GroupId != groupId || (!matchAny && !string.Equals(r.Key, signalKey, StringComparison.Ordinal)) || !IsClaimableBy(r, listener, allowSelf)) continue;
                if (r.State == TacticalSignalState.Published) r.State = TacticalSignalState.Matched;
                results.Add(r.Snap());
                added++;
            }
            if (added > 1) results.Sort(startIdx, added, SignalComparer);
            return added;
        }

        public bool TryGetSignal(long signalId, double now, out TacticalSignalSnapshot snapshot, EncounterScheduler scheduler = null)
        {
            snapshot = default;
            if (signalId <= 0 || !double.IsFinite(now) || !signals.TryGetValue(signalId, out var r)) return false;
            if (r.ExpiresAt <= now) { Expire(r, scheduler); signals.Remove(signalId); return false; }
            snapshot = r.Snap();
            return true;
        }

        public bool TryClaim(long signalId, CombatActorLifetime claimer, double now, out TacticalSignalSnapshot snapshot,
            bool allowSelf = false, EncounterScheduler scheduler = null)
        {
            snapshot = default;
            if (signalId <= 0 || !claimer.IsValid || !double.IsFinite(now)) return false;
            PruneExpired(now, scheduler);
            if (!signals.TryGetValue(signalId, out var r) || !IsClaimableBy(r, claimer, allowSelf)) return false;
            r.Claimers.Add(claimer);
            r.State = TacticalSignalState.Claimed;
            snapshot = r.Snap();
            return true;
        }

        public bool ReleaseClaim(long signalId, CombatActorLifetime claimer, double now, EncounterScheduler scheduler = null)
        {
            if (signalId <= 0 || !claimer.IsValid || !double.IsFinite(now) || !signals.TryGetValue(signalId, out var r) || !RemoveActor(r.Claimers, claimer)) return false;
            if (r.ExpiresAt <= now) { Expire(r, scheduler); signals.Remove(signalId); return true; }
            r.State = r.Committers.Count >= r.MaxClaims ? TacticalSignalState.Committed : r.Claimers.Count > 0 ? TacticalSignalState.Claimed : TacticalSignalState.Published;
            return true;
        }

        public int ReleaseClaimsForActor(CombatActorLifetime claimer, double now, EncounterScheduler scheduler = null) =>
            !claimer.IsValid || !double.IsFinite(now) ? 0
            : ForEachMatching(claimer, static (r, c) => ContainsActor(r.Claimers, c), (this, claimer, now, scheduler), static (id, s) => s.Item1.ReleaseClaim(id, s.claimer, s.now, s.scheduler));

        public bool TryCommit(long signalId, CombatActorLifetime claimer, double now, EncounterScheduler scheduler = null)
        {
            if (signalId <= 0 || !claimer.IsValid || !double.IsFinite(now) || !signals.TryGetValue(signalId, out var r)) return false;
            if (r.ExpiresAt <= now) { Expire(r, scheduler); signals.Remove(signalId); return false; }
            if (r.State is TacticalSignalState.Expired or TacticalSignalState.Cancelled || !RemoveActor(r.Claimers, claimer)) return false;
            r.Committers.Add(claimer);
            if (r.Committers.Count >= r.MaxClaims) { r.State = TacticalSignalState.Committed; CancelWindow(r, scheduler); }
            return true;
        }

        public bool CancelSignal(long signalId, EncounterScheduler scheduler = null)
        {
            if (signalId <= 0 || !signals.Remove(signalId, out var r)) return false;
            r.State = TacticalSignalState.Cancelled;
            CancelWindow(r, scheduler);
            return true;
        }

        public bool CancelIfUnconsumed(long signalId, EncounterScheduler scheduler = null) =>
            signalId > 0 && signals.TryGetValue(signalId, out var r) && r.Claimers.Count == 0 && r.Committers.Count == 0 && CancelSignal(signalId, scheduler);

        public int CancelByPublisher(CombatActorLifetime publisher, long castId = 0L, EncounterScheduler scheduler = null) =>
            !publisher.IsValid ? 0
            : ForEachMatching((publisher, castId), static (r, s) => r.Publisher.Matches(s.publisher) && (s.castId <= 0 || r.CastId == s.castId), (this, scheduler), static (id, s) => s.Item1.CancelSignal(id, s.scheduler));

        public int PruneExpired(double now, EncounterScheduler scheduler = null) =>
            !double.IsFinite(now) ? 0
            : ForEachMatching(now, static (r, t) => r.ExpiresAt <= t, (this, scheduler), static (id, s) => { if (!s.Item1.signals.Remove(id, out var r)) return false; Expire(r, s.scheduler); return true; });

        public void CopyActiveSignals(List<TacticalSignalSnapshot> destination, double now, EncounterScheduler scheduler = null)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            PruneExpired(now, scheduler);
            foreach (var r in signals.Values) destination.Add(r.Snap());
        }

        public void Reset(EncounterScheduler scheduler = null)
        {
            if (scheduler != null) foreach (var r in signals.Values) CancelWindow(r, scheduler);
            signals.Clear(); castDedup.Clear(); castDedupOrder.Clear(); scratchIds.Clear();
        }

        private int ForEachMatching<TMState, TAState>(TMState mState, Func<Record, TMState, bool> match, TAState aState, Func<long, TAState, bool> action)
        {
            if (signals.Count == 0) return 0;
            scratchIds.Clear();
            foreach (var p in signals) if (match(p.Value, mState)) scratchIds.Add(p.Key);
            int count = 0;
            for (int i = 0; i < scratchIds.Count; i++) if (action(scratchIds[i], aState)) count++;
            scratchIds.Clear();
            return count;
        }

        private static bool IsClaimableBy(Record r, CombatActorLifetime actor, bool allowSelf) =>
            r.State is not (TacticalSignalState.Expired or TacticalSignalState.Cancelled or TacticalSignalState.Committed) &&
            (allowSelf || !r.Publisher.Matches(actor)) && r.Claimers.Count + r.Committers.Count < r.MaxClaims &&
            !ContainsActor(r.Claimers, actor) && !ContainsActor(r.Committers, actor);

        private static void Expire(Record r, EncounterScheduler scheduler) { r.State = TacticalSignalState.Expired; r.Claimers.Clear(); CancelWindow(r, scheduler); }
        private static void CancelWindow(Record r, EncounterScheduler scheduler) { if (scheduler != null && r.WindowId > 0) scheduler.CancelAnticipatedWindow(r.WindowId); }
        private static bool ContainsActor(List<CombatActorLifetime> list, CombatActorLifetime a) { for (int i = 0; i < list.Count; i++) if (list[i].Matches(a)) return true; return false; }
        private static bool RemoveActor(List<CombatActorLifetime> list, CombatActorLifetime a) { for (int i = 0; i < list.Count; i++) if (list[i].Matches(a)) { list.RemoveAt(i); return true; } return false; }
    }
}
