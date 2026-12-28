using System;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Projectiles
{
    // Only the native overlap and ray APIs depend on the physics dimension. A struct
    // adapter keeps casts unboxed, including when a saturated buffer is bisected.
    internal interface IBeamRay<THit>
    {
        int Cast(CombatVector3 origin, CombatVector3 direction, float distance, THit[] buffer);
        bool Read(THit hit, out BeamContact contact);
        // Keep the adapter's distance operation: its float rounding affects serialized lengths.
        float Distance(CombatVector3 from, CombatVector3 to);
    }

    internal struct BeamContact
    {
        internal CombatVector3 Point, Normal;
        internal float Distance;
    }

    internal static class BeamClipping
    {
        internal const int MaxBufferSize = 256;
        private const int MaxBisectDepth = 4;

        internal static BeamClipResult Unclipped(CombatVector3 origin, CombatVector3 dir, float length, bool centered)
        {
            float reach = centered ? length * .5f : length;
            return new BeamClipResult
            {
                SegmentStart = centered ? origin - dir * reach : origin,
                SegmentEnd = origin + dir * reach,
                OriginRatio = centered ? .5f : 0f,
                ClippedLength = length
            };
        }

        internal static BeamClipResult Clip<TRay, THit>(TRay ray, ref THit[] buffer, CombatVector3 origin,
            CombatVector3 direction, float length, bool centered, bool negativeBlocked, bool positiveBlocked,
            bool truncated) where TRay : struct, IBeamRay<THit>
        {
            float reach = centered ? length * .5f : length;
            BeamContact start = default;
            bool hitStart = centered && Endpoint(ray, ref buffer, origin, -direction, reach, negativeBlocked,
                ref truncated, out start);
            bool hitEnd = Endpoint(ray, ref buffer, origin, direction, reach, positiveBlocked, ref truncated, out var end);
            float span = start.Distance + end.Distance;
            return new BeamClipResult
            {
                SegmentStart = centered ? start.Point : origin,
                SegmentEnd = end.Point,
                StartHit = hitStart,
                StartHitNormal = start.Normal,
                EndHit = hitEnd,
                EndHitNormal = end.Normal,
                OriginRatio = !centered ? 0f : span > 1e-5f ? Math.Clamp(start.Distance / span, 0f, 1f) : .5f,
                ClippedLength = ray.Distance(centered ? start.Point : origin, end.Point),
                WasTruncated = truncated
            };
        }

        private static bool Endpoint<TRay, THit>(TRay ray, ref THit[] buffer, CombatVector3 origin,
            CombatVector3 direction, float length, bool blocked, ref bool truncated, out BeamContact contact)
            where TRay : struct, IBeamRay<THit>
        {
            if (!blocked && Nearest(ray, ref buffer, origin, direction, length, 0, ref truncated, out contact))
            {
                if (!(contact.Normal.SqrMagnitude > 1e-6f)) contact.Normal = -direction;
                return true;
            }
            contact = new BeamContact
            {
                Point = blocked ? origin : origin + direction * length,
                Normal = -direction,
                Distance = blocked ? 0f : length
            };
            return blocked;
        }

        private static bool Nearest<TRay, THit>(TRay ray, ref THit[] buffer, CombatVector3 origin,
            CombatVector3 direction, float length, int depth, ref bool truncated, out BeamContact nearest)
            where TRay : struct, IBeamRay<THit>
        {
            nearest = default;
            if (length <= 1e-5f) return false;
            int count = ray.Cast(origin, direction, length, buffer);
            while (count >= buffer.Length && buffer.Length < MaxBufferSize)
            {
                buffer = new THit[Math.Min(MaxBufferSize, buffer.Length * 2)];
                count = ray.Cast(origin, direction, length, buffer);
            }
            if (count >= buffer.Length)
            {
                if (depth < MaxBisectDepth && length > .05f)
                {
                    float half = length * .5f;
                    if (Nearest(ray, ref buffer, origin, direction, half, depth + 1, ref truncated, out nearest))
                        return true;
                    if (!Nearest(ray, ref buffer, origin + direction * half, direction, length - half,
                            depth + 1, ref truncated, out nearest)) return false;
                    nearest.Distance += half;
                    return true;
                }
                truncated = true;
            }

            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                if (!ray.Read(buffer[i], out var candidate) || !(candidate.Distance < best)) continue;
                nearest = candidate;
                best = candidate.Distance;
            }
            return best < float.PositiveInfinity;
        }
    }
}
