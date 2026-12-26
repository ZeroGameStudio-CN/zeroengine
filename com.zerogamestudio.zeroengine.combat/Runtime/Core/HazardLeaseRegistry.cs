using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.Core
{
    public struct HazardLeaseRequest
    {
        public ulong GroupId;
        public CombatActorLifetime Owner, Target;
        public long CastId, EffectInstanceId;
        public string HazardTag;
        public CombatRoleCategory Role;
        public int PressureUnits;
        public double ActiveStartAt, ActiveEndAt;
        public CombatVector3 Position;
        public float Radius;
        public bool SkipDangerOverlap;
    }

    public readonly struct HazardLeaseSnapshot
    {
        public long LeaseId { get; }
        public ulong GroupId { get; }
        public CombatActorLifetime Owner { get; }
        public CombatActorLifetime Target { get; }
        public long CastId { get; }
        public long EffectInstanceId { get; }
        public string HazardTag { get; }
        public CombatRoleCategory Role { get; }
        public int PressureUnits { get; }
        public double ActiveStartAt { get; }
        public double ActiveEndAt { get; }
        public CombatVector3 Position { get; }
        public float Radius { get; }
        public bool SkipDangerOverlap { get; }

        public HazardLeaseSnapshot(long leaseId, ulong groupId, CombatActorLifetime owner, CombatActorLifetime target,
            long castId, long effectInstanceId, string hazardTag, CombatRoleCategory role, int pressureUnits,
            double activeStartAt, double activeEndAt, CombatVector3 position, float radius, bool skipDangerOverlap = false)
        {
            LeaseId = leaseId; GroupId = groupId; Owner = owner; Target = target; CastId = castId;
            EffectInstanceId = effectInstanceId; HazardTag = hazardTag ?? string.Empty; Role = role;
            PressureUnits = pressureUnits; ActiveStartAt = activeStartAt; ActiveEndAt = activeEndAt;
            Position = position; Radius = radius; SkipDangerOverlap = skipDangerOverlap;
        }
    }

    /// <summary>Tracks detached combat hazards across caster state exits for room pressure and danger separation.</summary>
    public sealed class HazardLeaseRegistry
    {
        private readonly Dictionary<long, HazardLeaseSnapshot> active = new();
        private readonly Dictionary<(CombatActorLifetime Owner, long CastId, long EffectId), long> dedupIndex = new();
        private readonly List<long> scratchIds = new();
        private long nextLeaseId;

        public int TotalActiveCount => active.Count;

        public long Register(in HazardLeaseRequest r, double now)
        {
            if (r.GroupId == 0 || !r.Owner.IsValid || !double.IsFinite(now) || !double.IsFinite(r.ActiveStartAt) ||
                !double.IsFinite(r.ActiveEndAt) || r.ActiveEndAt <= r.ActiveStartAt || r.ActiveEndAt <= now)
                return 0L;

            bool hasDedup = r.CastId > 0 && r.EffectInstanceId > 0;
            var key = (r.Owner, r.CastId, r.EffectInstanceId);
            long id = hasDedup && dedupIndex.TryGetValue(key, out long prev) && active.ContainsKey(prev) ? prev : checked(++nextLeaseId);
            active[id] = new HazardLeaseSnapshot(id, r.GroupId, r.Owner, r.Target, r.CastId, r.EffectInstanceId,
                r.HazardTag, r.Role, Math.Max(1, r.PressureUnits), r.ActiveStartAt, r.ActiveEndAt,
                r.Position, float.IsFinite(r.Radius) && r.Radius > 0f ? r.Radius : 0f, r.SkipDangerOverlap);
            if (hasDedup) dedupIndex[key] = id;
            return id;
        }

        public bool Release(long leaseId)
        {
            if (leaseId <= 0 || !active.Remove(leaseId, out var l)) return false;
            RemoveDedup(l);
            return true;
        }

        public int ReleaseByEffect(CombatActorLifetime owner, long castId, long effectInstanceId) =>
            !owner.IsValid || castId <= 0 ? 0
            : RemoveWhere((owner, castId, effectInstanceId), static (l, s) => l.Owner.Matches(s.owner) && l.CastId == s.castId && (s.effectInstanceId <= 0 || l.EffectInstanceId == s.effectInstanceId));

        public int ReleaseByOwner(CombatActorLifetime owner) => !owner.IsValid ? 0 : RemoveWhere(owner, static (l, o) => l.Owner.Matches(o));
        public int PruneExpired(double now) => !double.IsFinite(now) ? 0 : RemoveWhere(now, static (l, t) => l.ActiveEndAt <= t);

        public int GetActiveCount(ulong groupId)
        {
            int count = 0;
            foreach (var l in active.Values) if (l.GroupId == groupId) count++;
            return count;
        }

        public (int GroupPressure, int TargetPressure, int AreaHazardCount, bool HasDangerOverlap) EvaluatePressure(
            ulong groupId, CombatActorLifetime target, double now, double candidateActiveStart, double candidateActiveEnd, double minOverlapGap)
        {
            int gP = 0, tP = 0, area = 0;
            bool overlap = false;
            double gap = double.IsFinite(minOverlapGap) && minOverlapGap > 0.0 ? minOverlapGap : 0.0;

            foreach (var l in active.Values)
            {
                if (l.GroupId != groupId || l.ActiveEndAt <= now) continue;
                gP += l.PressureUnits;
                if (l.Target.IsValid && target.IsValid && !l.Target.Matches(target)) continue;
                tP += l.PressureUnits;
                if (l.Role == CombatRoleCategory.AreaHazard) area++;
                if (!l.SkipDangerOverlap && candidateActiveEnd > candidateActiveStart &&
                    candidateActiveStart < l.ActiveEndAt + gap && l.ActiveStartAt < candidateActiveEnd + gap)
                    overlap = true;
            }
            return (gP, tP, area, overlap);
        }

        public void CopyActiveLeases(List<HazardLeaseSnapshot> destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            foreach (var l in active.Values) destination.Add(l);
        }

        public void Reset() { active.Clear(); dedupIndex.Clear(); scratchIds.Clear(); }

        private int RemoveWhere<TState>(TState state, Func<HazardLeaseSnapshot, TState, bool> match)
        {
            if (active.Count == 0) return 0;
            scratchIds.Clear();
            foreach (var p in active) if (match(p.Value, state)) scratchIds.Add(p.Key);
            int removed = 0;
            for (int i = 0; i < scratchIds.Count; i++)
                if (active.Remove(scratchIds[i], out var l)) { RemoveDedup(l); removed++; }
            scratchIds.Clear();
            return removed;
        }

        private void RemoveDedup(in HazardLeaseSnapshot l)
        {
            if (l.CastId > 0 && l.EffectInstanceId > 0 &&
                dedupIndex.TryGetValue((l.Owner, l.CastId, l.EffectInstanceId), out long mapped) && mapped == l.LeaseId)
                dedupIndex.Remove((l.Owner, l.CastId, l.EffectInstanceId));
        }
    }
}
