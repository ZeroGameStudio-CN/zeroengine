using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Physics3D
{
    public struct ProjectileColliderInfo3D
    {
        public bool IsValid;
        public bool IsTerrain;
        public bool IsParryWindow;
        public CombatActorLifetime Target;
        public CombatActorLifetime TargetOwner;
        public int TargetTeamId;
        public CombatParryKind DefenderParryKind;
    }

    /// <summary>
    /// 3D Physics adapter for <see cref="IProjectileQuery"/> using deterministic swept SphereCast/BoxCast queries
    /// with automatic buffer growth on saturation.
    /// </summary>
    public sealed class ProjectileDriver3D : IProjectileQuery, IQueryTruncationStatus
    {
        private const int MaxBufferSize = 256;
        private const int MaxSubdivideDepth = 3;
        private RaycastHit[] castBuffer;

        public LayerMask QueryLayerMask { get; set; }
        public Func<Collider, ProjectileColliderInfo3D> ColliderResolver { get; set; }
        public bool LastSweepTruncated { get; private set; }
        bool IQueryTruncationStatus.LastQueryTruncated => LastSweepTruncated;

        public ProjectileDriver3D(
            LayerMask queryLayerMask,
            Func<Collider, ProjectileColliderInfo3D> colliderResolver,
            int bufferSize = 32)
        {
            QueryLayerMask = queryLayerMask;
            ColliderResolver = colliderResolver;
            castBuffer = new RaycastHit[Mathf.Clamp(bufferSize, 8, MaxBufferSize)];
        }

        public void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results)
        {
            LastSweepTruncated = false;
            if (results == null || ColliderResolver == null || QueryLayerMask.value == 0)
                return;

            Vector3 start = request.Start.ToVector3();
            Vector3 dir = request.Direction.ToVector3();
            if (dir.sqrMagnitude <= 1e-6f) dir = Vector3.right;
            else dir.Normalize();

            float distance = Mathf.Max(0f, request.Distance);
            SweepSegment(request, start, dir, distance, 0f, 1f, 0, results);
        }

        private void SweepSegment(
            in ProjectileSweepRequest request,
            Vector3 segStart,
            Vector3 dir,
            float segDistance,
            float fracStart,
            float fracEnd,
            int depth,
            List<ProjectileSweepHit> results)
        {
            int count = PerformSweep(request, segStart, dir, segDistance);
            while (count >= castBuffer.Length && castBuffer.Length < MaxBufferSize)
            {
                castBuffer = new RaycastHit[Mathf.Min(MaxBufferSize, castBuffer.Length * 2)];
                count = PerformSweep(request, segStart, dir, segDistance);
            }

            if (count >= castBuffer.Length && castBuffer.Length >= MaxBufferSize)
            {
                if (depth < MaxSubdivideDepth && segDistance > 0.05f)
                {
                    float halfDist = segDistance * 0.5f;
                    float midFrac = (fracStart + fracEnd) * 0.5f;
                    SweepSegment(request, segStart, dir, halfDist, fracStart, midFrac, depth + 1, results);
                    SweepSegment(request, segStart + dir * halfDist, dir, segDistance - halfDist, midFrac, fracEnd, depth + 1, results);
                    return;
                }
                LastSweepTruncated = true;
            }

            float fracSpan = fracEnd - fracStart;
            for (int i = 0; i < count; i++)
            {
                var hit = castBuffer[i];
                if (!hit.collider) continue;
                ProjectileColliderInfo3D info = ColliderResolver(hit.collider);
                if (!info.IsValid) continue;

                float localFrac = segDistance > 1e-6f ? Mathf.Clamp01(hit.distance / segDistance) : 0f;
                results.Add(new ProjectileSweepHit
                {
                    IsTerrain = info.IsTerrain,
                    IsParryWindow = info.IsParryWindow,
                    Target = info.Target,
                    TargetOwner = info.TargetOwner,
                    TargetTeamId = info.TargetTeamId,
                    DefenderParryKind = info.DefenderParryKind,
                    Point = hit.point.ToSpatialCombatVector3(),
                    Normal = hit.normal.ToSpatialCombatVector3(),
                    Fraction = Mathf.Clamp01(fracStart + localFrac * fracSpan)
                });
            }
        }

        private int PerformSweep(in ProjectileSweepRequest request, Vector3 start, Vector3 dir, float distance)
        {
            if (request.HalfExtents.X > 1e-4f && request.HalfExtents.Y > 1e-4f && request.HalfExtents.Z > 1e-4f)
            {
                return UnityEngine.Physics.BoxCastNonAlloc(
                    start,
                    request.HalfExtents.ToVector3(),
                    dir,
                    castBuffer,
                    request.Rotation.ToUnityQuaternion3D(),
                    distance,
                    QueryLayerMask,
                    QueryTriggerInteraction.Collide);
            }
            if (request.Radius > 1e-4f)
            {
                return UnityEngine.Physics.SphereCastNonAlloc(
                    start,
                    request.Radius,
                    dir,
                    castBuffer,
                    distance,
                    QueryLayerMask,
                    QueryTriggerInteraction.Collide);
            }

            return UnityEngine.Physics.RaycastNonAlloc(
                start,
                dir,
                castBuffer,
                distance,
                QueryLayerMask,
                QueryTriggerInteraction.Collide);
        }
    }
}
