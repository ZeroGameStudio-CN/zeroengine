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
        private const int MaxBufferSize = BeamClipping.MaxBufferSize;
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
            var buf = scratchBuffer;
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

            var start = origin.ToPlanarCombatVector3();
            var axis = dir.ToPlanarCombatVector3();
            if (!clipToSurface || surfaceLayerMask == 0)
                return BeamClipping.Unclipped(start, axis, fullLen, radiateFromCenter);

            if (scratchBuffer == null || scratchBuffer.Length < 8)
                scratchBuffer = new RaycastHit2D[16];
            var filter = new ContactFilter2D { useLayerMask = true, layerMask = surfaceLayerMask, useTriggers = false };
            bool inside = IsOriginInsideSurface2D(origin, filter, surfaceFilter, out bool truncated);
            var result = BeamClipping.Clip(new SurfaceRay(filter, surfaceFilter), ref scratchBuffer, start, axis, fullLen,
                radiateFromCenter, inside, inside, truncated);
            result.EndHitNormal.Z = 0f; // Planar snapshots always use positive zero, even for the opposite normal.
            return result;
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

        // A filter can query another beam. Check out the buffer for the entire
        // callback window and drop collider references before returning it.
        [ThreadStatic] private static Collider2D[] originScratch;

        private static bool IsOriginInsideSurface2D(Vector2 origin, ContactFilter2D filter,
            Func<Collider2D, bool> surfaceFilter, out bool truncated)
        {
            var probe = originScratch ?? new Collider2D[16];
            originScratch = null;
            int count = 0;
            try
            {
                count = UnityEngine.Physics2D.OverlapPoint(origin, filter, probe);
                while (count >= probe.Length && probe.Length < MaxBufferSize)
                {
                    probe = new Collider2D[Math.Min(MaxBufferSize, probe.Length * 2)];
                    count = UnityEngine.Physics2D.OverlapPoint(origin, filter, probe);
                }
                truncated = count >= probe.Length;
                for (int i = 0; i < count; i++)
                    if (probe[i] && (surfaceFilter == null || surfaceFilter(probe[i]))) return true;
                return false;
            }
            finally
            {
                if (count != 0) Array.Clear(probe, 0, count);
                originScratch = probe;
            }
        }

        private readonly struct SurfaceRay : IBeamRay<RaycastHit2D>
        {
            private readonly ContactFilter2D filter;
            private readonly Func<Collider2D, bool> accepts;

            public SurfaceRay(ContactFilter2D filter, Func<Collider2D, bool> accepts)
            {
                this.filter = filter;
                this.accepts = accepts;
            }

            public int Cast(CombatVector3 origin, CombatVector3 direction, float distance, RaycastHit2D[] buffer) =>
                UnityEngine.Physics2D.Raycast(origin.ToVector2(), direction.ToVector2(), filter, buffer, distance);

            public float Distance(CombatVector3 from, CombatVector3 to) =>
                Vector2.Distance(from.ToVector2(), to.ToVector2());

            public bool Read(RaycastHit2D hit, out BeamContact contact)
            {
                var col = hit.collider;
                contact = default;
                if (!col || (accepts != null && !accepts(col))) return false;
                contact.Point = hit.point.ToPlanarCombatVector3();
                contact.Normal = hit.normal.ToPlanarCombatVector3();
                contact.Distance = hit.distance;
                return true;
            }
        }
    }
}
