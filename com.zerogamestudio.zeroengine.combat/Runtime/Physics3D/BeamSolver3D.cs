using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Physics3D
{
    public struct BeamColliderInfo3D
    {
        public bool IsValid;
        public bool IsParryWindow;
        public CombatActorLifetime Target;
        public CombatActorLifetime TargetOwner;
        public int TargetTeamId;
        public CombatParryKind DefenderParryKind;
    }

    /// <summary>
    /// 3D Physics adapter for <see cref="IBeamQuery"/>: performs static-surface 3D raycast clipping
    /// (with start-inside-surface clamping and dynamic buffer growth) and oriented 3D box target queries.
    /// </summary>
    public sealed class BeamSolver3D : IBeamQuery, IQueryTruncationStatus
    {
        private const int MaxBufferSize = 256;
        private const int MaxSurfaceBisectDepth = 4;
        private const float MinEffectiveLength = 1e-4f;

        private RaycastHit[] rayBuffer;
        private Collider[] overlapBuffer;
        private BeamCastRequest activeClipRequest;

        public LayerMask SurfaceLayerMask { get; set; }
        public LayerMask TargetLayerMask { get; set; }
        public Func<Collider, bool> SurfaceFilter { get; set; }
        public Func<Collider, BeamSurfaceColliderInfo> SurfaceMetadataResolver { get; set; }
        public Func<Collider, BeamColliderInfo3D> TargetResolver { get; set; }
        public bool LastQueryTruncated { get; private set; }
        public bool LastClipTruncated { get; private set; }

        public BeamSolver3D(
            LayerMask surfaceLayerMask,
            LayerMask targetLayerMask,
            Func<Collider, bool> surfaceFilter = null,
            Func<Collider, BeamColliderInfo3D> targetResolver = null,
            int bufferSize = 32,
            Func<Collider, BeamSurfaceColliderInfo> surfaceMetadataResolver = null)
        {
            SurfaceLayerMask = surfaceLayerMask;
            TargetLayerMask = targetLayerMask;
            SurfaceFilter = surfaceFilter;
            SurfaceMetadataResolver = surfaceMetadataResolver;
            TargetResolver = targetResolver;
            int cap = Mathf.Clamp(bufferSize, 8, MaxBufferSize);
            rayBuffer = new RaycastHit[cap];
            overlapBuffer = new Collider[cap];
        }

        public static bool TryResolveExplicitSurfaceBlocker(Collider col, out bool blocksBeams)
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

        public static bool HasExplicitSurfaceBlocker(Collider col)
            => TryResolveExplicitSurfaceBlocker(col, out bool blocksBeams) && blocksBeams;

        private bool ShouldBlockSurfaceForActiveRequest(Collider col)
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
                BeamColliderInfo3D targetInfo = TargetResolver != null ? TargetResolver(col) : default;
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

        public BeamClipResult Clip(in BeamCastRequest request)
        {
            LastClipTruncated = false;
            Vector3 origin = request.Origin.ToVector3();
            Vector3 dir = request.Direction.ToVector3();
            if (dir.sqrMagnitude <= 1e-6f) dir = Vector3.right;
            else dir.Normalize();

            float fullLen = Mathf.Max(0.01f, request.MaxLength);
            if (!request.ClipToSurface || SurfaceLayerMask.value == 0)
                return BeamKernel.ComputeUnclipped(request);

            activeClipRequest = request;
            try
            {
                return ClipInternal(request, origin, dir, fullLen);
            }
            finally
            {
                activeClipRequest = default;
            }
        }

        private BeamClipResult ClipInternal(in BeamCastRequest request, Vector3 origin, Vector3 dir, float fullLen)
        {

            if (request.RadiateFromCenter)
            {
                float half = fullLen * 0.5f;
                InspectOriginOcclusion3D(origin, dir, out bool negOccluded, out bool posOccluded, out bool insideTruncated);
                if (negOccluded && posOccluded)
                {
                    LastClipTruncated = insideTruncated;
                    return new BeamClipResult
                    {
                        SegmentStart = origin.ToSpatialCombatVector3(),
                        SegmentEnd = origin.ToSpatialCombatVector3(),
                        OriginRatio = 0.5f,
                        ClippedLength = 0f,
                        StartHit = true,
                        StartHitNormal = dir.ToSpatialCombatVector3(),
                        EndHit = true,
                        EndHitNormal = (-dir).ToSpatialCombatVector3(),
                        WasTruncated = insideTruncated
                    };
                }

                Vector3 negEnd = negOccluded ? origin : origin - dir * half;
                Vector3 posEnd = posOccluded ? origin : origin + dir * half;
                bool startHit = negOccluded;
                bool endHit = posOccluded;
                Vector3 startNormal = dir;
                Vector3 endNormal = -dir;
                float negDist = negOccluded ? 0f : half;
                float posDist = posOccluded ? 0f : half;
                bool negTruncated = false;
                bool posTruncated = false;

                if (!negOccluded && TryFindNearestSurfaceHit(origin, -dir, half, 0, out var negHit, out negTruncated))
                {
                    negEnd = negHit.point;
                    startHit = true;
                    startNormal = negHit.normal.sqrMagnitude > 1e-6f ? negHit.normal : dir;
                    negDist = negHit.distance;
                }

                if (!posOccluded && TryFindNearestSurfaceHit(origin, dir, half, 0, out var posHit, out posTruncated))
                {
                    posEnd = posHit.point;
                    endHit = true;
                    endNormal = posHit.normal.sqrMagnitude > 1e-6f ? posHit.normal : -dir;
                    posDist = posHit.distance;
                }

                float total = negDist + posDist;
                float originRatio = total > 1e-5f ? Mathf.Clamp01(negDist / total) : 0.5f;
                bool truncated = insideTruncated || negTruncated || posTruncated;
                LastClipTruncated = truncated;
                return new BeamClipResult
                {
                    SegmentStart = negEnd.ToSpatialCombatVector3(),
                    SegmentEnd = posEnd.ToSpatialCombatVector3(),
                    OriginRatio = originRatio,
                    ClippedLength = Vector3.Distance(negEnd, posEnd),
                    StartHit = startHit,
                    StartHitNormal = startNormal.ToSpatialCombatVector3(),
                    EndHit = endHit,
                    EndHitNormal = endNormal.ToSpatialCombatVector3(),
                    WasTruncated = truncated
                };
            }

            InspectOriginOcclusion3D(origin, dir, out _, out bool uniPosOccluded, out bool uniInsideTruncated);
            if (uniPosOccluded)
            {
                LastClipTruncated = uniInsideTruncated;
                return new BeamClipResult
                {
                    SegmentStart = origin.ToSpatialCombatVector3(),
                    SegmentEnd = origin.ToSpatialCombatVector3(),
                    OriginRatio = 0f,
                    ClippedLength = 0f,
                    StartHit = false,
                    EndHit = true,
                    EndHitNormal = (-dir).ToSpatialCombatVector3(),
                    WasTruncated = uniInsideTruncated
                };
            }

            Vector3 end = origin + dir * fullLen;
            bool hitAny = false;
            Vector3 hitNormal = -dir;
            if (TryFindNearestSurfaceHit(origin, dir, fullLen, 0, out var hit, out bool uniTruncated))
            {
                end = hit.point;
                hitAny = true;
                hitNormal = hit.normal.sqrMagnitude > 1e-6f ? hit.normal : -dir;
            }

            bool finalTruncated = uniInsideTruncated || uniTruncated;
            LastClipTruncated = finalTruncated;
            return new BeamClipResult
            {
                SegmentStart = origin.ToSpatialCombatVector3(),
                SegmentEnd = end.ToSpatialCombatVector3(),
                OriginRatio = 0f,
                ClippedLength = Vector3.Distance(origin, end),
                StartHit = false,
                EndHit = hitAny,
                EndHitNormal = hitNormal.ToSpatialCombatVector3(),
                WasTruncated = finalTruncated
            };
        }

        public void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results)
        {
            LastQueryTruncated = false;
            if (results == null || TargetResolver == null || TargetLayerMask.value == 0)
                return;

            if (geometry.ClippedLength <= MinEffectiveLength)
                return;

            Vector3 center = geometry.Center.ToVector3();
            Vector3 dir = geometry.Direction.ToVector3();
            if (dir.sqrMagnitude <= 1e-6f) dir = Vector3.right;
            else dir.Normalize();

            Vector3 up = geometry.Up.ToVector3();
            if (up.sqrMagnitude <= 1e-6f || Mathf.Abs(Vector3.Dot(dir, up.normalized)) > 0.99f)
                up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) < 0.99f ? Vector3.up : Vector3.forward;

            Quaternion orientation = Quaternion.LookRotation(dir, up);
            float halfLen = geometry.ClippedLength * 0.5f;
            float halfWidth = Mathf.Max(0.02f, geometry.Width) * 0.5f;
            Vector3 halfExtents = new(halfWidth, halfWidth, halfLen);

            int count = UnityEngine.Physics.OverlapBoxNonAlloc(
                center, halfExtents, overlapBuffer, orientation, TargetLayerMask, QueryTriggerInteraction.Collide);
            while (count >= overlapBuffer.Length && overlapBuffer.Length < MaxBufferSize)
            {
                overlapBuffer = new Collider[Mathf.Min(MaxBufferSize, overlapBuffer.Length * 2)];
                count = UnityEngine.Physics.OverlapBoxNonAlloc(
                    center, halfExtents, overlapBuffer, orientation, TargetLayerMask, QueryTriggerInteraction.Collide);
            }
            LastQueryTruncated = count >= overlapBuffer.Length && overlapBuffer.Length >= MaxBufferSize;

            Vector3 segStart = geometry.SegmentStart.ToVector3();
            for (int i = 0; i < count; i++)
            {
                Collider col = overlapBuffer[i];
                if (!col) continue;
                BeamColliderInfo3D info = TargetResolver(col);
                if (!info.IsValid || !info.Target.IsValid) continue;

                Vector3 closest = col.ClosestPoint(center);
                float distAlong = Mathf.Max(0f, Vector3.Dot(closest - segStart, dir));
                Vector3 normal = (center - closest).sqrMagnitude > 1e-6f ? (center - closest).normalized : -dir;

                results.Add(new BeamTargetCandidate
                {
                    Target = info.Target,
                    TargetOwner = info.TargetOwner,
                    TargetTeamId = info.TargetTeamId,
                    HitPoint = closest.ToSpatialCombatVector3(),
                    HitNormal = normal.ToSpatialCombatVector3(),
                    DistanceAlongBeam = distAlong,
                    IsParryWindow = info.IsParryWindow,
                    DefenderParryKind = info.DefenderParryKind
                });
            }
        }

        /// <summary>
        /// Distinguishes strict collider interior (both -dir and +dir occluded, even 0.0005 inside a face)
        /// from exact boundary contact (occluding only the inward-pointing direction) and exterior points
        /// (0.004 outside a wall -> neither direction occluded).
        /// </summary>
        private void InspectOriginOcclusion3D(
            Vector3 origin,
            Vector3 direction,
            out bool negOccluded,
            out bool posOccluded,
            out bool truncated)
        {
            negOccluded = false;
            posOccluded = false;

            int count = UnityEngine.Physics.OverlapSphereNonAlloc(
                origin, 0.005f, overlapBuffer, SurfaceLayerMask, QueryTriggerInteraction.Ignore);
            while (count >= overlapBuffer.Length && overlapBuffer.Length < MaxBufferSize)
            {
                overlapBuffer = new Collider[Mathf.Min(MaxBufferSize, overlapBuffer.Length * 2)];
                count = UnityEngine.Physics.OverlapSphereNonAlloc(
                    origin, 0.005f, overlapBuffer, SurfaceLayerMask, QueryTriggerInteraction.Ignore);
            }
            truncated = count >= overlapBuffer.Length && overlapBuffer.Length >= MaxBufferSize;

            for (int i = 0; i < count; i++)
            {
                var col = overlapBuffer[i];
                if (!col) continue;
                if (!ShouldBlockSurfaceForActiveRequest(col)) continue;

                InspectColliderOcclusion3D(col, origin, direction, out bool colNeg, out bool colPos);
                negOccluded |= colNeg;
                posOccluded |= colPos;
                if (negOccluded && posOccluded)
                    return;
            }
        }

        private static void InspectColliderOcclusion3D(
            Collider col,
            Vector3 origin,
            Vector3 direction,
            out bool negOccluded,
            out bool posOccluded)
        {
            negOccluded = false;
            posOccluded = false;

            bool supportsClosestPoint = col is BoxCollider || col is SphereCollider || col is CapsuleCollider
                || (col is MeshCollider mc && mc.convex);
            if (supportsClosestPoint)
            {
                if (!IsPointOnOrInsideConvex3D(col, origin))
                    return;

                // Strictly interior check using 6 micro-axis probes (1e-4 << 0.0005):
                // a point buried inside a wall by even 0.0005 occludes BOTH directions cleanly.
                const float interiorEps = 1e-4f;
                Vector3[] axisDirs =
                {
                    Vector3.right, -Vector3.right,
                    Vector3.up, -Vector3.up,
                    Vector3.forward, -Vector3.forward
                };

                Vector3 exteriorDirection = Vector3.zero;
                bool foundExterior = false;
                for (int a = 0; a < axisDirs.Length; a++)
                {
                    if (!IsPointOnOrInsideConvex3D(col, origin + axisDirs[a] * interiorEps))
                    {
                        exteriorDirection += axisDirs[a];
                        foundExterior = true;
                    }
                }

                if (!foundExterior)
                {
                    negOccluded = true;
                    posOccluded = true;
                    return;
                }

                // Exact outer surface boundary: reconstruct true outward supporting-hyperplane normal from an exterior point
                // so shallow grazing angles (e.g. normal component 0.01) classify outward vs inward accurately for any 3D rotation.
                Vector3 extProbeDir = exteriorDirection.sqrMagnitude > 1e-6f ? exteriorDirection.normalized : Vector3.up;
                Vector3 extPoint = origin + extProbeDir * 0.01f;
                Vector3 closestOnSurface = col.ClosestPoint(extPoint);
                Vector3 outwardNormal = extPoint - closestOnSurface;
                if (outwardNormal.sqrMagnitude > 1e-10f)
                {
                    outwardNormal.Normalize();
                    posOccluded = ClassifyBoundaryDirection3D(col, origin, direction, outwardNormal);
                    negOccluded = ClassifyBoundaryDirection3D(col, origin, -direction, outwardNormal);
                    return;
                }

                const float fallbackEps = 0.005f;
                posOccluded = IsPointOnOrInsideConvex3D(col, origin + direction * fallbackEps);
                negOccluded = IsPointOnOrInsideConvex3D(col, origin - direction * fallbackEps);
                return;
            }

            if (!col.bounds.Contains(origin))
                return;
            posOccluded = col.Raycast(new Ray(origin - direction * 0.001f, direction), out var hitPos, 0.0015f)
                && hitPos.distance <= 0.0012f;
            negOccluded = col.Raycast(new Ray(origin + direction * 0.001f, -direction), out var hitNeg, 0.0015f)
                && hitNeg.distance <= 0.0012f;
        }

        private static bool ClassifyBoundaryDirection3D(Collider col, Vector3 origin, Vector3 rayDir, Vector3 outwardNormal)
        {
            float dotOut = Vector3.Dot(rayDir, outwardNormal);
            if (dotOut > 1e-5f) return false;
            if (dotOut < -1e-5f) return true;
            return IsPointOnOrInsideConvex3D(col, origin + rayDir * 0.005f);
        }

        private static bool IsPointOnOrInsideConvex3D(Collider col, Vector3 point) =>
            (col.ClosestPoint(point) - point).sqrMagnitude <= 1e-10f;

        private bool TryFindNearestSurfaceHit(
            Vector3 origin,
            Vector3 dir,
            float maxDistance,
            int depth,
            out RaycastHit nearest,
            out bool truncated)
        {
            nearest = default;
            truncated = false;
            if (maxDistance <= 1e-5f) return false;

            int count = UnityEngine.Physics.RaycastNonAlloc(
                origin, dir, rayBuffer, maxDistance, SurfaceLayerMask, QueryTriggerInteraction.Ignore);
            while (count >= rayBuffer.Length && rayBuffer.Length < MaxBufferSize)
            {
                rayBuffer = new RaycastHit[Mathf.Min(MaxBufferSize, rayBuffer.Length * 2)];
                count = UnityEngine.Physics.RaycastNonAlloc(
                    origin, dir, rayBuffer, maxDistance, SurfaceLayerMask, QueryTriggerInteraction.Ignore);
            }

            if (count >= rayBuffer.Length && rayBuffer.Length >= MaxBufferSize)
            {
                if (depth < MaxSurfaceBisectDepth && maxDistance > 0.05f)
                {
                    float mid = maxDistance * 0.5f;
                    if (TryFindNearestSurfaceHit(origin, dir, mid, depth + 1, out nearest, out bool firstTrunc))
                    {
                        truncated = firstTrunc;
                        return true;
                    }
                    bool foundSecond = TryFindNearestSurfaceHit(origin + dir * mid, dir, maxDistance - mid, depth + 1, out var secondHit, out bool secondTrunc);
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
                var hit = rayBuffer[i];
                if (!hit.collider) continue;
                if (!ShouldBlockSurfaceForActiveRequest(hit.collider)) continue;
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
