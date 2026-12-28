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
        private const int MaxBufferSize = BeamClipping.MaxBufferSize;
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
            blocksBeams = false;
            // One native hierarchy lookup on unmarked terrain. An opt-out on an
            // ancestor does not mask an outer blocker that does apply to children.
            Component scope = col;
            while (scope && scope.GetComponentInParent<IBeamSurfaceBlocker>(true) is { } blocker)
            {
                var owner = (Component)blocker;
                if (owner.gameObject == col.gameObject || blocker.ApplyToChildren)
                {
                    blocksBeams = blocker.BlocksBeams;
                    return true;
                }
                scope = owner.transform.parent;
            }
            return false;
        }

        public static bool HasExplicitSurfaceBlocker(Collider col)
            => TryResolveExplicitSurfaceBlocker(col, out bool blocksBeams) && blocksBeams;

        private bool ShouldBlockSurfaceForActiveRequest(Collider col)
        {
            if (SurfaceFilter != null && !SurfaceFilter(col)) return false;
            bool? component = TryResolveExplicitSurfaceBlocker(col, out bool blocks) ? blocks : (bool?)null;
            if (!component.HasValue && SurfaceMetadataResolver == null && TargetResolver == null)
                return true; // Unmarked terrain blocks under every clipping policy.
            BeamSurfaceColliderInfo info = default;
            if (SurfaceMetadataResolver != null)
                info = SurfaceMetadataResolver(col);
            else if (TargetResolver != null)
            {
                var target = TargetResolver(col);
                if (target.IsValid)
                {
                    info.IsEntityAttached = true;
                    info.OwnerLifetime = target.Target == activeClipRequest.OwnerLifetime ? target.Target : target.TargetOwner;
                }
            }
            return BeamSurfacePolicyEvaluator.Blocks(activeClipRequest, info, component);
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
                InspectOriginOcclusion3D(origin, dir, out bool neg, out bool pos, out bool truncated);
                var result = BeamClipping.Clip(new SurfaceRay(this), ref rayBuffer, request.Origin,
                    dir.ToSpatialCombatVector3(), fullLen, request.RadiateFromCenter, neg, pos, truncated);
                LastClipTruncated = result.WasTruncated;
                return result;
            }
            finally
            {
                activeClipRequest = default;
            }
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

        private readonly struct SurfaceRay : IBeamRay<RaycastHit>
        {
            private readonly BeamSolver3D solver;
            public SurfaceRay(BeamSolver3D solver) => this.solver = solver;

            public int Cast(CombatVector3 origin, CombatVector3 direction, float distance, RaycastHit[] buffer) =>
                Physics.RaycastNonAlloc(origin.ToVector3(), direction.ToVector3(), buffer, distance,
                    solver.SurfaceLayerMask, QueryTriggerInteraction.Ignore);

            public float Distance(CombatVector3 from, CombatVector3 to) =>
                Vector3.Distance(from.ToVector3(), to.ToVector3());

            public bool Read(RaycastHit hit, out BeamContact contact)
            {
                var col = hit.collider;
                contact = default;
                if (!col || !solver.ShouldBlockSurfaceForActiveRequest(col)) return false;
                contact.Point = hit.point.ToSpatialCombatVector3();
                contact.Normal = hit.normal.ToSpatialCombatVector3();
                contact.Distance = hit.distance;
                return true;
            }
        }
    }
}
