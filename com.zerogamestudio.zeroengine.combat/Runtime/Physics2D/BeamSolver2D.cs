using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Physics2D
{
    public struct BeamColliderInfo2D
    {
        public bool IsValid;
        public bool IsParryWindow;
        public CombatActorLifetime Target;
        public CombatActorLifetime TargetOwner;
        public int TargetTeamId;
        public CombatParryKind DefenderParryKind;
    }

    /// <summary>
    /// 2D Physics adapter for <see cref="IBeamQuery"/>: performs static-surface raycast clipping
    /// (supporting bidirectional center-radiating beams and unidirectional beams, preserving enemy/corpse pass-through,
    /// dynamically growing buffers when saturated) and synchronized oriented-box target/parry queries.
    /// </summary>
    public sealed class BeamSolver2D : IBeamQuery, IQueryTruncationStatus
    {
        private const int DefaultBufferSize = 32;
        private const int MaxBufferSize = 256;
        private const int MaxSurfaceBisectDepth = 4;
        private const float MinEffectiveLength = 1e-4f;

        private RaycastHit2D[] rayBuffer;
        private Collider2D[] overlapBuffer;
        private BeamCastRequest activeClipRequest;
        private readonly Func<Collider2D, bool> activeRequestSurfaceFilter;

        public LayerMask SurfaceLayerMask { get; set; }
        public LayerMask TargetLayerMask { get; set; }
        public Func<Collider2D, bool> SurfaceFilter { get; set; }
        public Func<Collider2D, BeamSurfaceColliderInfo> SurfaceMetadataResolver { get; set; }
        public Func<Collider2D, BeamColliderInfo2D> TargetResolver { get; set; }
        public bool LastQueryTruncated { get; private set; }
        public bool LastClipTruncated { get; private set; }

        public BeamSolver2D(
            LayerMask surfaceLayerMask,
            LayerMask targetLayerMask,
            Func<Collider2D, bool> surfaceFilter = null,
            Func<Collider2D, BeamColliderInfo2D> targetResolver = null,
            int bufferSize = DefaultBufferSize,
            Func<Collider2D, BeamSurfaceColliderInfo> surfaceMetadataResolver = null)
        {
            SurfaceLayerMask = surfaceLayerMask;
            TargetLayerMask = targetLayerMask;
            SurfaceFilter = surfaceFilter;
            SurfaceMetadataResolver = surfaceMetadataResolver;
            TargetResolver = targetResolver;
            int cap = Mathf.Clamp(bufferSize, 8, MaxBufferSize);
            rayBuffer = new RaycastHit2D[cap];
            overlapBuffer = new Collider2D[cap];
            activeRequestSurfaceFilter = EvaluateSurfaceForActiveRequest;
        }

        public BeamClipResult Clip(in BeamCastRequest request)
        {
            activeClipRequest = request;
            try
            {
                var result = ComputeClippedSegment2D(
                    new Vector2(request.Origin.X, request.Origin.Y),
                    new Vector2(request.Direction.X, request.Direction.Y),
                    request.MaxLength,
                    request.RadiateFromCenter,
                    request.ClipToSurface,
                    SurfaceLayerMask,
                    activeRequestSurfaceFilter,
                    ref rayBuffer);
                LastClipTruncated = result.WasTruncated;
                return result;
            }
            finally
            {
                activeClipRequest = default;
            }
        }

        private bool EvaluateSurfaceForActiveRequest(Collider2D col)
        {
            if (!col) return false;
            if (SurfaceFilter != null && !SurfaceFilter(col))
                return false;

            bool hasExplicitComponent = TryResolveExplicitSurfaceBlocker(col, out bool explicitBlocks);
            bool isOwner;
            bool isEntity;
            bool isCorpse;
            bool hasExplicitBlocker;

            if (SurfaceMetadataResolver != null)
            {
                BeamSurfaceColliderInfo info = SurfaceMetadataResolver(col);
                isOwner = activeClipRequest.OwnerLifetime.IsValid
                    && info.OwnerLifetime.IsValid
                    && info.OwnerLifetime == activeClipRequest.OwnerLifetime;
                isEntity = info.IsEntityAttached || isOwner || hasExplicitComponent || info.ExplicitBlockerOverride.HasValue;
                isCorpse = info.IsNonSolidCorpse;
                hasExplicitBlocker = info.ExplicitBlockerOverride ?? (hasExplicitComponent && explicitBlocks);
            }
            else
            {
                BeamColliderInfo2D targetInfo = TargetResolver != null ? TargetResolver(col) : default;
                isOwner = targetInfo.IsValid
                    && activeClipRequest.OwnerLifetime.IsValid
                    && (targetInfo.Target == activeClipRequest.OwnerLifetime
                        || targetInfo.TargetOwner == activeClipRequest.OwnerLifetime);
                isEntity = targetInfo.IsValid || hasExplicitComponent;
                isCorpse = false;
                hasExplicitBlocker = hasExplicitComponent && explicitBlocks;
            }

            return BeamSurfacePolicyEvaluator.ShouldBlockSurface(
                activeClipRequest.SurfaceClipPolicy,
                activeClipRequest.IgnoreOwnerSurfaces,
                isOwner,
                isEntity,
                hasExplicitBlocker,
                isCorpse);
        }

        public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results)
        {
            LastQueryTruncated = false;
            if (results == null || TargetResolver == null || TargetLayerMask.value == 0)
                return;

            // Fully wall-occluded beams (ClippedLength <= epsilon) never query or hit targets.
            if (geometry.ClippedLength <= MinEffectiveLength)
                return;

            float length = geometry.ClippedLength;
            float width = Mathf.Max(0.02f, geometry.Width);
            Vector2 center = new(geometry.Center.X, geometry.Center.Y);
            Vector2 dir = new(geometry.Direction.X, geometry.Direction.Y);
            if (dir.sqrMagnitude <= 1e-6f) dir = Vector2.right;
            else dir.Normalize();

            float angleDeg = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            var filter = new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = TargetLayerMask,
                useTriggers = true
            };

            int count = OverlapBoxGrowable(center, new Vector2(length, width), angleDeg, filter, ref overlapBuffer, out bool truncated);
            LastQueryTruncated = truncated;
            Vector2 segStart = new(geometry.SegmentStart.X, geometry.SegmentStart.Y);

            for (int i = 0; i < count; i++)
            {
                Collider2D col = overlapBuffer[i];
                if (!col) continue;
                BeamColliderInfo2D info = TargetResolver(col);
                if (!info.IsValid || !info.Target.IsValid) continue;

                Vector2 closest = col.ClosestPoint(center);
                float distAlong = Mathf.Max(0f, Vector2.Dot(closest - segStart, dir));
                Vector2 normal = (closest - center).sqrMagnitude > 1e-6f ? (center - closest).normalized : -dir;

                results.Add(new BeamTargetCandidate
                {
                    Target = info.Target,
                    TargetOwner = info.TargetOwner,
                    TargetTeamId = info.TargetTeamId,
                    HitPoint = new CombatVector3(closest.x, closest.y, 0f),
                    HitNormal = new CombatVector3(normal.x, normal.y, 0f),
                    DistanceAlongBeam = distAlong,
                    IsParryWindow = info.IsParryWindow,
                    DefenderParryKind = info.DefenderParryKind
                });
            }
        }

        public static bool TryResolveExplicitSurfaceBlocker(Collider2D col, out bool blocksBeams)
        {
            if (!col)
            {
                blocksBeams = false;
                return false;
            }
            if (col.TryGetComponent<IBeamSurfaceBlocker>(out var direct))
            {
                blocksBeams = direct.BlocksBeams;
                return true;
            }

            Transform parent = col.transform.parent;
            while (parent)
            {
                if (parent.TryGetComponent<IBeamSurfaceBlocker>(out var inherited) && inherited.ApplyToChildren)
                {
                    blocksBeams = inherited.BlocksBeams;
                    return true;
                }
                parent = parent.parent;
            }

            blocksBeams = false;
            return false;
        }

        public static bool HasExplicitSurfaceBlocker(Collider2D col)
            => TryResolveExplicitSurfaceBlocker(col, out bool blocksBeams) && blocksBeams;

        public static BeamClipResult ComputeClippedSegment2D(
            Vector2 origin,
            Vector2 direction,
            float maxLength,
            bool radiateFromCenter,
            bool clipToSurface,
            int surfaceLayerMask,
            Func<Collider2D, bool> surfaceFilter = null,
            RaycastHit2D[] scratchBuffer = null)
        {
            var buf = scratchBuffer ?? new RaycastHit2D[16];
            return ComputeClippedSegment2D(origin, direction, maxLength, radiateFromCenter, clipToSurface, surfaceLayerMask, surfaceFilter, ref buf);
        }

        public static BeamClipResult ComputeClippedSegment2D(
            Vector2 origin,
            Vector2 direction,
            float maxLength,
            bool radiateFromCenter,
            bool clipToSurface,
            int surfaceLayerMask,
            Func<Collider2D, bool> surfaceFilter,
            ref RaycastHit2D[] scratchBuffer)
        {
            Vector2 dir = direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector2.right;
            float fullLen = Mathf.Max(0.01f, maxLength);

            if (!clipToSurface || surfaceLayerMask == 0)
            {
                if (radiateFromCenter)
                {
                    float half = fullLen * 0.5f;
                    Vector2 s = origin - dir * half;
                    Vector2 e = origin + dir * half;
                    return new BeamClipResult
                    {
                        SegmentStart = new CombatVector3(s.x, s.y, 0f),
                        SegmentEnd = new CombatVector3(e.x, e.y, 0f),
                        OriginRatio = 0.5f,
                        ClippedLength = fullLen
                    };
                }

                Vector2 end = origin + dir * fullLen;
                return new BeamClipResult
                {
                    SegmentStart = new CombatVector3(origin.x, origin.y, 0f),
                    SegmentEnd = new CombatVector3(end.x, end.y, 0f),
                    OriginRatio = 0f,
                    ClippedLength = fullLen
                };
            }

            if (scratchBuffer == null || scratchBuffer.Length < 8)
                scratchBuffer = new RaycastHit2D[16];

            var filter = new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = surfaceLayerMask,
                useTriggers = false
            };

            if (radiateFromCenter)
            {
                float halfLen = fullLen * 0.5f;
                if (IsOriginInsideSurface2D(origin, filter, surfaceFilter, out bool insideTruncated))
                {
                    return new BeamClipResult
                    {
                        SegmentStart = new CombatVector3(origin.x, origin.y, 0f),
                        SegmentEnd = new CombatVector3(origin.x, origin.y, 0f),
                        OriginRatio = 0.5f,
                        ClippedLength = 0f,
                        StartHit = true,
                        StartHitNormal = new CombatVector3(dir.x, dir.y, 0f),
                        EndHit = true,
                        EndHitNormal = new CombatVector3(-dir.x, -dir.y, 0f),
                        WasTruncated = insideTruncated
                    };
                }

                Vector2 negEnd = origin - dir * halfLen;
                Vector2 posEnd = origin + dir * halfLen;
                bool startHit = false;
                bool endHit = false;
                Vector2 startNormal = dir;
                Vector2 endNormal = -dir;
                float negDist = halfLen;
                float posDist = halfLen;

                if (TryFindNearestSurfaceHit(origin, -dir, halfLen, filter, surfaceFilter, ref scratchBuffer, 0, out var negHit, out bool negTruncated))
                {
                    negEnd = negHit.point;
                    startHit = true;
                    startNormal = negHit.normal.sqrMagnitude > 1e-6f ? negHit.normal : dir;
                    negDist = negHit.distance;
                }

                if (TryFindNearestSurfaceHit(origin, dir, halfLen, filter, surfaceFilter, ref scratchBuffer, 0, out var posHit, out bool posTruncated))
                {
                    posEnd = posHit.point;
                    endHit = true;
                    endNormal = posHit.normal.sqrMagnitude > 1e-6f ? posHit.normal : -dir;
                    posDist = posHit.distance;
                }

                float total = negDist + posDist;
                float originRatio = total > 1e-5f ? Mathf.Clamp01(negDist / total) : 0.5f;

                return new BeamClipResult
                {
                    SegmentStart = new CombatVector3(negEnd.x, negEnd.y, 0f),
                    SegmentEnd = new CombatVector3(posEnd.x, posEnd.y, 0f),
                    OriginRatio = originRatio,
                    ClippedLength = Vector2.Distance(negEnd, posEnd),
                    StartHit = startHit,
                    StartHitNormal = new CombatVector3(startNormal.x, startNormal.y, 0f),
                    EndHit = endHit,
                    EndHitNormal = new CombatVector3(endNormal.x, endNormal.y, 0f),
                    WasTruncated = insideTruncated || negTruncated || posTruncated
                };
            }

            if (IsOriginInsideSurface2D(origin, filter, surfaceFilter, out bool uniInsideTruncated))
            {
                return new BeamClipResult
                {
                    SegmentStart = new CombatVector3(origin.x, origin.y, 0f),
                    SegmentEnd = new CombatVector3(origin.x, origin.y, 0f),
                    OriginRatio = 0f,
                    ClippedLength = 0f,
                    StartHit = false,
                    EndHit = true,
                    EndHitNormal = new CombatVector3(-dir.x, -dir.y, 0f),
                    WasTruncated = uniInsideTruncated
                };
            }

            Vector2 uniEnd = origin + dir * fullLen;
            bool uniHit = false;
            Vector2 uniNormal = -dir;
            if (TryFindNearestSurfaceHit(origin, dir, fullLen, filter, surfaceFilter, ref scratchBuffer, 0, out var hit, out bool uniTruncated))
            {
                uniEnd = hit.point;
                uniHit = true;
                uniNormal = hit.normal.sqrMagnitude > 1e-6f ? hit.normal : -dir;
            }

            return new BeamClipResult
            {
                SegmentStart = new CombatVector3(origin.x, origin.y, 0f),
                SegmentEnd = new CombatVector3(uniEnd.x, uniEnd.y, 0f),
                OriginRatio = 0f,
                ClippedLength = Vector2.Distance(origin, uniEnd),
                StartHit = false,
                EndHit = uniHit,
                EndHitNormal = new CombatVector3(uniNormal.x, uniNormal.y, 0f),
                WasTruncated = uniInsideTruncated || uniTruncated
            };
        }

        private static int OverlapBoxGrowable(
            Vector2 center,
            Vector2 size,
            float angleDeg,
            ContactFilter2D filter,
            ref Collider2D[] buffer,
            out bool truncated)
        {
            truncated = false;
            int count = UnityEngine.Physics2D.OverlapBox(center, size, angleDeg, filter, buffer);
            while (count >= buffer.Length && buffer.Length < MaxBufferSize)
            {
                buffer = new Collider2D[Mathf.Min(MaxBufferSize, buffer.Length * 2)];
                count = UnityEngine.Physics2D.OverlapBox(center, size, angleDeg, filter, buffer);
            }
            truncated = count >= buffer.Length && buffer.Length >= MaxBufferSize;
            return count;
        }

        private static bool IsOriginInsideSurface2D(
            Vector2 origin,
            ContactFilter2D filter,
            Func<Collider2D, bool> surfaceFilter,
            out bool truncated)
        {
            var probe = new Collider2D[16];
            int count = UnityEngine.Physics2D.OverlapPoint(origin, filter, probe);
            while (count >= probe.Length && probe.Length < MaxBufferSize)
            {
                probe = new Collider2D[Mathf.Min(MaxBufferSize, probe.Length * 2)];
                count = UnityEngine.Physics2D.OverlapPoint(origin, filter, probe);
            }
            truncated = count >= probe.Length && probe.Length >= MaxBufferSize;
            for (int i = 0; i < count; i++)
            {
                var col = probe[i];
                if (!col) continue;
                if (surfaceFilter != null && !surfaceFilter(col)) continue;
                return true;
            }
            return false;
        }

        private static bool TryFindNearestSurfaceHit(
            Vector2 origin,
            Vector2 direction,
            float maxDistance,
            ContactFilter2D filter,
            Func<Collider2D, bool> surfaceFilter,
            ref RaycastHit2D[] buffer,
            int depth,
            out RaycastHit2D nearest,
            out bool truncated)
        {
            nearest = default;
            truncated = false;
            if (maxDistance <= 1e-5f) return false;

            int count = UnityEngine.Physics2D.Raycast(origin, direction, filter, buffer, maxDistance);
            while (count >= buffer.Length && buffer.Length < MaxBufferSize)
            {
                buffer = new RaycastHit2D[Mathf.Min(MaxBufferSize, buffer.Length * 2)];
                count = UnityEngine.Physics2D.Raycast(origin, direction, filter, buffer, maxDistance);
            }

            if (count >= buffer.Length && buffer.Length >= MaxBufferSize)
            {
                if (depth < MaxSurfaceBisectDepth && maxDistance > 0.05f)
                {
                    float mid = maxDistance * 0.5f;
                    if (TryFindNearestSurfaceHit(origin, direction, mid, filter, surfaceFilter, ref buffer, depth + 1, out nearest, out bool firstTrunc))
                    {
                        truncated = firstTrunc;
                        return true;
                    }
                    bool foundSecond = TryFindNearestSurfaceHit(origin + direction * mid, direction, maxDistance - mid, filter, surfaceFilter, ref buffer, depth + 1, out var secondHit, out bool secondTrunc);
                    truncated = firstTrunc || secondTrunc;
                    if (foundSecond)
                    {
                        secondHit.distance += mid;
                        nearest = secondHit;
                        return true;
                    }
                    return false;
                }
                truncated = true;
            }

            float bestDist = float.PositiveInfinity;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var hit = buffer[i];
                if (!hit.collider) continue;
                if (surfaceFilter != null && !surfaceFilter(hit.collider)) continue;
                if (hit.distance < bestDist)
                {
                    bestDist = hit.distance;
                    nearest = hit;
                    found = true;
                }
            }

            return found;
        }
    }
}
