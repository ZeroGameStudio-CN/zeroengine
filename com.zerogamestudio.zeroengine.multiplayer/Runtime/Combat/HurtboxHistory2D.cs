using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Combat
{
    public enum HurtboxShapeKind : byte
    {
        Aabb = 0,
        Circle = 1
    }

    /// <summary>
    /// Immutable historical 2D hurtbox entry for read-only bounded server-side lag compensation.
    /// Carries entity lifetime generation and multi-part ID so dead/recycled entities and
    /// multi-part bosses never suffer false cross-generation or duplicate part hits.
    /// </summary>
    public readonly struct HurtboxSample2D
    {
        public readonly uint Epoch;
        public readonly ulong EntityId;
        public readonly uint SpawnGeneration;
        public readonly ushort PartId;
        public readonly uint AuthorityTick;
        public readonly HurtboxShapeKind Shape;
        public readonly float CenterX;
        public readonly float CenterY;
        public readonly float HalfWidth;
        public readonly float HalfHeight;
        public readonly float Radius;
        public readonly uint DamageMask;
        public readonly bool Enabled;
        public readonly bool IsInvulnerable;
        public readonly bool IsDodging;

        public HurtboxSample2D(
            uint epoch,
            ulong entityId,
            uint spawnGeneration,
            ushort partId,
            uint authorityTick,
            HurtboxShapeKind shape,
            float centerX,
            float centerY,
            float halfWidth,
            float halfHeight,
            float radius,
            uint damageMask,
            bool enabled = true,
            bool isInvulnerable = false,
            bool isDodging = false)
        {
            Epoch = epoch;
            EntityId = entityId;
            SpawnGeneration = spawnGeneration;
            PartId = partId;
            AuthorityTick = authorityTick;
            Shape = shape;
            CenterX = centerX;
            CenterY = centerY;
            HalfWidth = halfWidth;
            HalfHeight = halfHeight;
            Radius = radius;
            DamageMask = damageMask;
            Enabled = enabled;
            IsInvulnerable = isInvulnerable;
            IsDodging = isDodging;
        }

        public bool CanBeHitBy(uint requiredDamageMask) =>
            Enabled
            && !IsInvulnerable
            && !IsDodging
            && (requiredDamageMask == 0u || (DamageMask & requiredDamageMask) != 0u);
    }

    public readonly struct HurtboxHitResult2D
    {
        public readonly ulong EntityId;
        public readonly uint SpawnGeneration;
        public readonly ushort PartId;
        public readonly float HitX;
        public readonly float HitY;
        public readonly float Distance;
        public readonly double SampledTick;

        public HurtboxHitResult2D(
            ulong entityId,
            uint spawnGeneration,
            ushort partId,
            float hitX,
            float hitY,
            float distance,
            double sampledTick)
        {
            EntityId = entityId;
            SpawnGeneration = spawnGeneration;
            PartId = partId;
            HitX = hitX;
            HitY = hitY;
            Distance = distance;
            SampledTick = sampledTick;
        }
    }

    /// <summary>
    /// Lightweight read-only 2D hurtbox history table (ring buffer per entity/generation/part).
    /// Supports bounded rewind queries (&lt;= maxRewindTicks, e.g. 150ms) for instant melee boxes,
    /// hitscan rays, and time-aligned swept straight-line projectile segments without mutating
    /// Unity's live Physics2D world.
    /// </summary>
    public sealed class HurtboxHistoryBuffer2D
    {
        private readonly struct PartKey : IEquatable<PartKey>
        {
            public readonly ulong EntityId;
            public readonly uint SpawnGeneration;
            public readonly ushort PartId;

            public PartKey(ulong entityId, uint spawnGeneration, ushort partId)
            {
                EntityId = entityId;
                SpawnGeneration = spawnGeneration;
                PartId = partId;
            }

            public bool Equals(PartKey other) =>
                EntityId == other.EntityId && SpawnGeneration == other.SpawnGeneration && PartId == other.PartId;

            public override bool Equals(object obj) => obj is PartKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(EntityId, SpawnGeneration, PartId);
        }

        private sealed class PartTrack
        {
            public readonly HurtboxSample2D[] Ring;
            public int Head;
            public int Count;
            public uint LatestTick;

            public PartTrack(int capacity)
            {
                Ring = new HurtboxSample2D[capacity];
            }

            public void Push(in HurtboxSample2D sample)
            {
                if (Count > 0)
                {
                    int lastIdx = (Head + Count - 1) % Ring.Length;
                    if (Ring[lastIdx].AuthorityTick == sample.AuthorityTick)
                    {
                        Ring[lastIdx] = sample;
                        return;
                    }
                    if (unchecked((int)(sample.AuthorityTick - Ring[lastIdx].AuthorityTick)) < 0)
                        return;
                }

                if (Count == Ring.Length)
                {
                    Ring[Head] = sample;
                    Head = (Head + 1) % Ring.Length;
                }
                else
                {
                    int tail = (Head + Count) % Ring.Length;
                    Ring[tail] = sample;
                    Count++;
                }
                LatestTick = sample.AuthorityTick;
            }

            public bool TrySampleAt(double targetTick, out HurtboxSample2D sampled)
            {
                sampled = default;
                if (Count == 0 || !double.IsFinite(targetTick))
                    return false;

                HurtboxSample2D oldest = Ring[Head];
                if (Count == 1 || targetTick <= oldest.AuthorityTick)
                {
                    sampled = oldest;
                    return true;
                }

                int lastIdx = (Head + Count - 1) % Ring.Length;
                HurtboxSample2D newest = Ring[lastIdx];
                if (targetTick >= newest.AuthorityTick)
                {
                    sampled = newest;
                    return true;
                }

                for (int i = 0; i < Count - 1; i++)
                {
                    HurtboxSample2D a = Ring[(Head + i) % Ring.Length];
                    HurtboxSample2D b = Ring[(Head + i + 1) % Ring.Length];
                    if (targetTick >= a.AuthorityTick && targetTick <= b.AuthorityTick)
                    {
                        double span = b.AuthorityTick - a.AuthorityTick;
                        float t = span > 1e-6d ? (float)((targetTick - a.AuthorityTick) / span) : 1f;
                        // Conservative combat flags: if target was disabled/dodging/invulnerable at either
                        // endpoint of the tick interval, preserve the protective flag at the nearer endpoint.
                        bool enabled = t < 0.5f ? a.Enabled : b.Enabled;
                        bool invuln = a.IsInvulnerable || b.IsInvulnerable;
                        bool dodging = a.IsDodging || b.IsDodging;
                        sampled = new HurtboxSample2D(
                            b.Epoch,
                            b.EntityId,
                            b.SpawnGeneration,
                            b.PartId,
                            t < 0.5f ? a.AuthorityTick : b.AuthorityTick,
                            b.Shape,
                            a.CenterX + (b.CenterX - a.CenterX) * t,
                            a.CenterY + (b.CenterY - a.CenterY) * t,
                            a.HalfWidth + (b.HalfWidth - a.HalfWidth) * t,
                            a.HalfHeight + (b.HalfHeight - a.HalfHeight) * t,
                            a.Radius + (b.Radius - a.Radius) * t,
                            b.DamageMask,
                            enabled,
                            invuln,
                            dodging);
                        return true;
                    }
                }

                sampled = newest;
                return true;
            }
        }

        private readonly Dictionary<PartKey, PartTrack> _tracks = new();
        private readonly List<PartKey> _pruneList = new();
        private readonly int _samplesPerTrack;
        private readonly int _maxTracks;
        private uint _epoch;

        public HurtboxHistoryBuffer2D(int samplesPerTrack = 16, int maxTracks = 512)
        {
            if (samplesPerTrack < 2 || samplesPerTrack > 64)
                throw new ArgumentOutOfRangeException(nameof(samplesPerTrack));
            if (maxTracks < 8)
                throw new ArgumentOutOfRangeException(nameof(maxTracks));
            _samplesPerTrack = samplesPerTrack;
            _maxTracks = maxTracks;
        }

        public uint Epoch => _epoch;
        public int TrackCount => _tracks.Count;

        public void BeginEpoch(uint epoch)
        {
            _epoch = epoch;
            _tracks.Clear();
        }

        public void Clear()
        {
            _tracks.Clear();
            _epoch = 0u;
        }

        public bool Record(in HurtboxSample2D sample)
        {
            if (sample.EntityId == 0ul || sample.SpawnGeneration == 0u || sample.Epoch != _epoch)
                return false;
            if (!float.IsFinite(sample.CenterX) || !float.IsFinite(sample.CenterY))
                return false;

            var key = new PartKey(sample.EntityId, sample.SpawnGeneration, sample.PartId);
            if (!_tracks.TryGetValue(key, out PartTrack track))
            {
                if (_tracks.Count >= _maxTracks)
                    return false;
                track = new PartTrack(_samplesPerTrack);
                _tracks[key] = track;
            }

            track.Push(sample);
            return true;
        }

        public int RemoveEntity(ulong entityId, uint spawnGeneration)
        {
            _pruneList.Clear();
            foreach (PartKey key in _tracks.Keys)
            {
                if (key.EntityId == entityId && (spawnGeneration == 0u || key.SpawnGeneration == spawnGeneration))
                    _pruneList.Add(key);
            }
            for (int i = 0; i < _pruneList.Count; i++)
                _tracks.Remove(_pruneList[i]);
            return _pruneList.Count;
        }

        public int PruneStaleTracks(uint currentAuthorityTick, uint maxTrackIdleTicks)
        {
            if (maxTrackIdleTicks == 0u || _tracks.Count == 0)
                return 0;
            _pruneList.Clear();
            foreach (var pair in _tracks)
            {
                if (currentAuthorityTick > pair.Value.LatestTick
                    && unchecked(currentAuthorityTick - pair.Value.LatestTick) > maxTrackIdleTicks)
                {
                    _pruneList.Add(pair.Key);
                }
            }
            for (int i = 0; i < _pruneList.Count; i++)
                _tracks.Remove(_pruneList[i]);
            return _pruneList.Count;
        }

        public static double ClampQueryTick(double requestedTick, uint currentAuthorityTick, double maxRewindTicks)
        {
            double maxBack = Math.Max(0d, maxRewindTicks);
            double minAllowed = currentAuthorityTick - maxBack;
            if (requestedTick < minAllowed) return minAllowed;
            if (requestedTick > currentAuthorityTick) return currentAuthorityTick;
            return requestedTick;
        }

        /// <summary>
        /// Instant melee AABB overlap query at bounded rewound time.
        /// </summary>
        public int QueryAabbAtTick(
            uint currentAuthorityTick,
            double requestedTick,
            double maxRewindTicks,
            float centerX,
            float centerY,
            float halfWidth,
            float halfHeight,
            uint damageMask,
            ulong excludeEntityId,
            List<HurtboxHitResult2D> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            if (halfWidth < 0f || halfHeight < 0f) return 0;

            double queryTick = ClampQueryTick(requestedTick, currentAuthorityTick, maxRewindTicks);
            foreach (var pair in _tracks)
            {
                if (pair.Key.EntityId == excludeEntityId) continue;
                if (!pair.Value.TrySampleAt(queryTick, out HurtboxSample2D s)) continue;
                if (!s.CanBeHitBy(damageMask)) continue;

                if (OverlapsAabb(centerX, centerY, halfWidth, halfHeight, s))
                {
                    float dx = s.CenterX - centerX;
                    float dy = s.CenterY - centerY;
                    results.Add(new HurtboxHitResult2D(
                        s.EntityId,
                        s.SpawnGeneration,
                        s.PartId,
                        s.CenterX,
                        s.CenterY,
                        (float)Math.Sqrt(dx * dx + dy * dy),
                        queryTick));
                }
            }
            return results.Count;
        }

        /// <summary>
        /// Instant hitscan raycast query at bounded rewound time.
        /// </summary>
        public bool TryQueryRayAtTick(
            uint currentAuthorityTick,
            double requestedTick,
            double maxRewindTicks,
            float originX,
            float originY,
            float dirX,
            float dirY,
            float maxDistance,
            uint damageMask,
            ulong excludeEntityId,
            out HurtboxHitResult2D closestHit)
        {
            closestHit = default;
            float lenSq = dirX * dirX + dirY * dirY;
            if (lenSq <= 1e-8f || maxDistance <= 0f) return false;
            float invLen = 1f / (float)Math.Sqrt(lenSq);
            dirX *= invLen;
            dirY *= invLen;

            double queryTick = ClampQueryTick(requestedTick, currentAuthorityTick, maxRewindTicks);
            bool found = false;
            float bestDist = maxDistance;
            foreach (var pair in _tracks)
            {
                if (pair.Key.EntityId == excludeEntityId) continue;
                if (!pair.Value.TrySampleAt(queryTick, out HurtboxSample2D s)) continue;
                if (!s.CanBeHitBy(damageMask)) continue;

                if (TryIntersectRay(originX, originY, dirX, dirY, bestDist, s, out float dist))
                {
                    bestDist = dist;
                    closestHit = new HurtboxHitResult2D(
                        s.EntityId,
                        s.SpawnGeneration,
                        s.PartId,
                        originX + dirX * dist,
                        originY + dirY * dist,
                        dist,
                        queryTick);
                    found = true;
                }
            }
            return found;
        }

        /// <summary>
        /// Continuous time-aligned sweep for straight-line projectiles from <paramref name="startTick"/>
        /// to <paramref name="endTick"/>. Evaluates target hurtboxes at each matching sub-tick along the
        /// projectile's flight so already-flying projectiles never collide against stale launch-time positions.
        /// </summary>
        public bool TryQuerySweptSegmentAlongTime(
            uint currentAuthorityTick,
            double startTick,
            double endTick,
            double maxRewindTicks,
            float startX,
            float startY,
            float endX,
            float endY,
            float projectileRadius,
            uint damageMask,
            ulong excludeEntityId,
            out HurtboxHitResult2D firstHit,
            int subSteps = 4)
        {
            firstHit = default;
            double clampedStart = ClampQueryTick(startTick, currentAuthorityTick, maxRewindTicks);
            double clampedEnd = ClampQueryTick(endTick, currentAuthorityTick, maxRewindTicks);
            if (clampedEnd < clampedStart) clampedEnd = clampedStart;
            int steps = Math.Max(1, Math.Min(16, subSteps));
            float radius = Math.Max(0f, projectileRadius);

            for (int i = 0; i < steps; i++)
            {
                float t0 = (float)i / steps;
                float t1 = (float)(i + 1) / steps;
                float segStartX = startX + (endX - startX) * t0;
                float segStartY = startY + (endY - startY) * t0;
                float segEndX = startX + (endX - startX) * t1;
                float segEndY = startY + (endY - startY) * t1;
                double sampleTick = clampedStart + (clampedEnd - clampedStart) * ((t0 + t1) * 0.5f);

                float dx = segEndX - segStartX;
                float dy = segEndY - segStartY;
                float segLen = (float)Math.Sqrt(dx * dx + dy * dy);
                float minX = Math.Min(segStartX, segEndX) - radius;
                float maxX = Math.Max(segStartX, segEndX) + radius;
                float minY = Math.Min(segStartY, segEndY) - radius;
                float maxY = Math.Max(segStartY, segEndY) + radius;
                float boxCx = (minX + maxX) * 0.5f;
                float boxCy = (minY + maxY) * 0.5f;
                float boxHw = (maxX - minX) * 0.5f;
                float boxHh = (maxY - minY) * 0.5f;

                bool hitStep = false;
                float bestDist = float.PositiveInfinity;
                foreach (var pair in _tracks)
                {
                    if (pair.Key.EntityId == excludeEntityId) continue;
                    if (!pair.Value.TrySampleAt(sampleTick, out HurtboxSample2D s)) continue;
                    if (!s.CanBeHitBy(damageMask)) continue;

                    if (segLen <= 1e-5f)
                    {
                        if (!OverlapsAabb(boxCx, boxCy, boxHw, boxHh, s)) continue;
                        float d = (float)Math.Sqrt((s.CenterX - segStartX) * (s.CenterX - segStartX) + (s.CenterY - segStartY) * (s.CenterY - segStartY));
                        if (d < bestDist)
                        {
                            bestDist = d;
                            firstHit = new HurtboxHitResult2D(s.EntityId, s.SpawnGeneration, s.PartId, segStartX, segStartY, d, sampleTick);
                            hitStep = true;
                        }
                    }
                    else
                    {
                        // Expand hurtbox by projectileRadius for swept circle-vs-hurtbox intersection.
                        var expanded = new HurtboxSample2D(
                            s.Epoch, s.EntityId, s.SpawnGeneration, s.PartId, s.AuthorityTick,
                            s.Shape, s.CenterX, s.CenterY,
                            s.HalfWidth + radius, s.HalfHeight + radius, s.Radius + radius,
                            s.DamageMask, s.Enabled, s.IsInvulnerable, s.IsDodging);
                        if (TryIntersectRay(segStartX, segStartY, dx / segLen, dy / segLen, segLen, expanded, out float dist)
                            && dist < bestDist)
                        {
                            bestDist = dist;
                            firstHit = new HurtboxHitResult2D(
                                s.EntityId, s.SpawnGeneration, s.PartId,
                                segStartX + (dx / segLen) * dist,
                                segStartY + (dy / segLen) * dist,
                                dist,
                                sampleTick);
                            hitStep = true;
                        }
                    }
                }
                if (hitStep) return true;
            }
            return false;
        }

        private static bool OverlapsAabb(float cx, float cy, float hw, float hh, in HurtboxSample2D s)
        {
            if (s.Shape == HurtboxShapeKind.Circle)
            {
                float clampedX = Math.Max(cx - hw, Math.Min(s.CenterX, cx + hw));
                float clampedY = Math.Max(cy - hh, Math.Min(s.CenterY, cy + hh));
                float dx = s.CenterX - clampedX;
                float dy = s.CenterY - clampedY;
                return dx * dx + dy * dy <= s.Radius * s.Radius;
            }
            return Math.Abs(cx - s.CenterX) <= (hw + s.HalfWidth)
                && Math.Abs(cy - s.CenterY) <= (hh + s.HalfHeight);
        }

        private static bool TryIntersectRay(
            float ox, float oy, float dx, float dy, float maxDist, in HurtboxSample2D s, out float hitDist)
        {
            hitDist = 0f;
            if (s.Shape == HurtboxShapeKind.Circle)
            {
                float fx = ox - s.CenterX;
                float fy = oy - s.CenterY;
                float b = fx * dx + fy * dy;
                float c = fx * fx + fy * fy - s.Radius * s.Radius;
                if (c <= 0f) { hitDist = 0f; return true; }
                if (b > 0f) return false;
                float disc = b * b - c;
                if (disc < 0f) return false;
                float t = -b - (float)Math.Sqrt(disc);
                if (t < 0f || t > maxDist) return false;
                hitDist = t;
                return true;
            }

            float minX = s.CenterX - s.HalfWidth;
            float maxX = s.CenterX + s.HalfWidth;
            float minY = s.CenterY - s.HalfHeight;
            float maxY = s.CenterY + s.HalfHeight;
            float tmin = 0f;
            float tmax = maxDist;

            if (Math.Abs(dx) < 1e-7f)
            {
                if (ox < minX || ox > maxX) return false;
            }
            else
            {
                float inv = 1f / dx;
                float t1 = (minX - ox) * inv;
                float t2 = (maxX - ox) * inv;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                tmin = Math.Max(tmin, t1);
                tmax = Math.Min(tmax, t2);
                if (tmin > tmax) return false;
            }

            if (Math.Abs(dy) < 1e-7f)
            {
                if (oy < minY || oy > maxY) return false;
            }
            else
            {
                float inv = 1f / dy;
                float t1 = (minY - oy) * inv;
                float t2 = (maxY - oy) * inv;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                tmin = Math.Max(tmin, t1);
                tmax = Math.Min(tmax, t2);
                if (tmin > tmax) return false;
            }

            hitDist = tmin;
            return true;
        }
    }
}
