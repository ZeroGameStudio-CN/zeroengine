using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Projectiles;

namespace ZeroEngine.Combat.Physics2D
{
    public struct ProjectileColliderInfo2D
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
    /// 2D Physics adapter for <see cref="IProjectileQuery"/> using deterministic swept CircleCast/BoxCast queries
    /// with automatic buffer growth on saturation.
    /// </summary>
    public sealed class ProjectileDriver2D : IProjectileQuery, IQueryTruncationStatus
    {
        private const int MaxBufferSize = 256;
        private const int MaxSubdivideDepth = 3;
        private RaycastHit2D[] castBuffer;

        public LayerMask QueryLayerMask { get; set; }
        public Func<Collider2D, ProjectileColliderInfo2D> ColliderResolver { get; set; }
        public bool LastSweepTruncated { get; private set; }
        bool IQueryTruncationStatus.LastQueryTruncated => LastSweepTruncated;

        public ProjectileDriver2D(
            LayerMask queryLayerMask,
            Func<Collider2D, ProjectileColliderInfo2D> colliderResolver,
            int bufferSize = 32)
        {
            QueryLayerMask = queryLayerMask;
            ColliderResolver = colliderResolver;
            castBuffer = new RaycastHit2D[Mathf.Clamp(bufferSize, 8, MaxBufferSize)];
        }

        public void Sweep(in ProjectileSweepRequest request, List<ProjectileSweepHit> results)
        {
            LastSweepTruncated = false;
            if (results == null || ColliderResolver == null || QueryLayerMask.value == 0)
                return;

            Vector2 start = new(request.Start.X, request.Start.Y);
            Vector2 dir = new(request.Direction.X, request.Direction.Y);
            if (dir.sqrMagnitude <= 1e-6f) dir = Vector2.right;
            else dir.Normalize();

            float distance = Mathf.Max(0f, request.Distance);
            var filter = new ContactFilter2D
            {
                useLayerMask = true,
                layerMask = QueryLayerMask,
                useTriggers = true
            };

            SweepSegment(request, start, dir, distance, 0f, 1f, filter, 0, results);
        }

        private void SweepSegment(
            in ProjectileSweepRequest request,
            Vector2 segStart,
            Vector2 dir,
            float segDistance,
            float fracStart,
            float fracEnd,
            ContactFilter2D filter,
            int depth,
            List<ProjectileSweepHit> results)
        {
            int count = PerformSweep(request, segStart, dir, segDistance, filter);
            while (count >= castBuffer.Length && castBuffer.Length < MaxBufferSize)
            {
                castBuffer = new RaycastHit2D[Mathf.Min(MaxBufferSize, castBuffer.Length * 2)];
                count = PerformSweep(request, segStart, dir, segDistance, filter);
            }

            if (count >= castBuffer.Length && castBuffer.Length >= MaxBufferSize)
            {
                if (depth < MaxSubdivideDepth && segDistance > 0.05f)
                {
                    float halfDist = segDistance * 0.5f;
                    float midFrac = (fracStart + fracEnd) * 0.5f;
                    SweepSegment(request, segStart, dir, halfDist, fracStart, midFrac, filter, depth + 1, results);
                    SweepSegment(request, segStart + dir * halfDist, dir, segDistance - halfDist, midFrac, fracEnd, filter, depth + 1, results);
                    return;
                }
                LastSweepTruncated = true;
            }

            float fracSpan = fracEnd - fracStart;
            for (int i = 0; i < count; i++)
            {
                var hit = castBuffer[i];
                if (!hit.collider) continue;
                ProjectileColliderInfo2D info = ColliderResolver(hit.collider);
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
                    Point = new CombatVector3(hit.point.x, hit.point.y, 0f),
                    Normal = new CombatVector3(hit.normal.x, hit.normal.y, 0f),
                    Fraction = Mathf.Clamp01(fracStart + localFrac * fracSpan)
                });
            }
        }

        private int PerformSweep(
            in ProjectileSweepRequest request,
            Vector2 start,
            Vector2 dir,
            float distance,
            ContactFilter2D filter)
        {
            if (request.HalfExtents.X > 1e-4f && request.HalfExtents.Y > 1e-4f)
            {
                Vector2 size = new(request.HalfExtents.X * 2f, request.HalfExtents.Y * 2f);
                float angle = request.Rotation.ToUnityQuaternion2D().eulerAngles.z;
                return UnityEngine.Physics2D.BoxCast(start, size, angle, dir, filter, castBuffer, distance);
            }
            if (request.Radius > 1e-4f)
                return UnityEngine.Physics2D.CircleCast(start, request.Radius, dir, filter, castBuffer, distance);

            return UnityEngine.Physics2D.Raycast(start, dir, filter, castBuffer, distance);
        }
    }
}
