using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Pathfinding2D
{
    public partial class JumpLinkCalculator
    {
        /// <summary>
        /// 尝试创建跳跃链接
        /// </summary>
        private bool TryCreateJumpLink(PlatformNodeData from, PlatformNodeData to, LayerMask obstacleLayer, out string failReason,
            System.Func<Vector2[], bool> jumpTrajectoryFilter)
        {
            failReason = null;

            // 注意：不在链接生成阶段阻止跳跃链接
            // 即使起点头顶有突出平台遮挡，也应该生成链接
            // 让 A* 寻路系统自然选择"先走到边缘再跳跃"的路径
            // 运行时执行阶段由 SummonComponent.Movement.ShouldJump() 检测撞头

            var result = JumpMovementHandler.CalculateJump(
                from.Position,
                to.Position,
                GetEffectiveMaxJumpVelocity(),
                config.GravityScale,
                config.Overshoot,
                config.MaxAirHorizontalSpeed,
                config.MaxJumpFlightTime,
                config.UseSingleSmartJump
            );

            if (!result.IsReachable)
            {
                failReason = "unreachable";
                return false;
            }

            if (!config.SupportsMidairHorizontalSteering &&
                !CanClearTargetPlatformSide(result.Trajectory, from, to))
            {
                failReason = "trajectory";
                return false;
            }

            bool edgeStepUpCandidate = IsEdgeStepUpCandidate(from, to);
            bool canCreateEdgeJumpLink = edgeStepUpCandidate && CanCreateEdgeJumpLink(from, to);
            if (edgeStepUpCandidate && !canCreateEdgeJumpLink)
            {
                failReason = "unsafe-edge-step-up";
                return false;
            }

            // A pure, profile-specific clearance predicate can reject a trajectory
            // before the generic collision sweep. All built-in checks still apply.
            if (jumpTrajectoryFilter != null && !jumpTrajectoryFilter(result.Trajectory))
            {
                failReason = "trajectory";
                return false;
            }

            // 验证轨迹无障碍（排除起点和终点平台）
            if (!JumpMovementHandler.ValidateTrajectory(
                result.Trajectory,
                obstacleLayer,
                config.TrajectoryCheckRadius,
                from.PlatformCollider,
                to.PlatformCollider))
            {
                // 边对边"上台阶"兜底：两段平台在同一 X 边界垂直相邻（floor 右缘紧贴上方平台左缘）时，
                // 连接它们的台阶/墙面落在跳跃轨迹里，严格检测会误杀，但玩家完全可以贴着墙跳上这级台阶。
                // 镜像下落的 CanCreateEdgeFallLink：仅当几何是干净的相邻边上跳（起点在本段边缘、目标是
                // 出口正上方第一段平台、在跳跃高度内）才放行。修复 navtest 016：floor→出口平台 Δ7 的
                // 合法上跳被丢，而反向下落链接却存在。
                if (!config.SupportsMidairHorizontalSteering || !canCreateEdgeJumpLink)
                {
                    failReason = "trajectory";
                    return false;
                }
            }

            if (edgeStepUpCandidate &&
                !CanIgnoreLowStepUpBodyContact(from, to) &&
                HasSameColliderStructuralTrajectoryBlocker(result.Trajectory, from, to))
            {
                failReason = "trajectory";
                return false;
            }

            // 创建跳跃链接（包含预计算的轨迹点用于可视化）
            var link = PlatformLinkData.CreateJump(
                from.NodeId,
                to.NodeId,
                result.VelocityY,
                result.VelocityX,
                result.FlightTime,
                result.Trajectory
            );

            graphGenerator.Links.Add(link);
            return true;
        }

        private bool CanClearTargetPlatformSide(
            Vector2[] trajectory,
            PlatformNodeData from,
            PlatformNodeData to)
        {
            if (graphGenerator == null ||
                trajectory == null ||
                trajectory.Length < 2 ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out PlatformSurfaceSegment targetSegment) ||
                to.Position.y <= from.Position.y + 0.05f)
            {
                return true;
            }

            // One-way platforms do not block an upward jump through their side.
            // Keep this clearance check for solid targets, where a no-steering
            // actor can still collide with the platform side before its feet rise above it.
            if (targetSegment.IsOneWay)
                return true;

            float horizontalClearance = Mathf.Max(
                graphGenerator.Config.CharacterRadius,
                config.TrajectoryCheckRadius) + 0.05f;
            float requiredFootY = targetSegment.Y - 0.05f;

            if (from.Position.x < targetSegment.MinX)
            {
                float firstContactX = targetSegment.MinX - horizontalClearance;
                return TryGetTrajectoryYAtX(trajectory, firstContactX, out float footY) &&
                       footY >= requiredFootY;
            }

            if (from.Position.x > targetSegment.MaxX)
            {
                float firstContactX = targetSegment.MaxX + horizontalClearance;
                return TryGetTrajectoryYAtX(trajectory, firstContactX, out float footY) &&
                       footY >= requiredFootY;
            }

            return from.Position.y >= requiredFootY;
        }

        private static bool TryGetTrajectoryYAtX(Vector2[] trajectory, float x, out float y)
        {
            for (int i = 0; i < trajectory.Length - 1; i++)
            {
                Vector2 start = trajectory[i];
                Vector2 end = trajectory[i + 1];
                float minX = Mathf.Min(start.x, end.x) - 0.001f;
                float maxX = Mathf.Max(start.x, end.x) + 0.001f;
                if (x < minX || x > maxX)
                    continue;

                float deltaX = end.x - start.x;
                if (Mathf.Abs(deltaX) <= Mathf.Epsilon)
                {
                    y = Mathf.Max(start.y, end.y);
                    return true;
                }

                float t = Mathf.Clamp01((x - start.x) / deltaX);
                y = Mathf.Lerp(start.y, end.y, t);
                return true;
            }

            y = 0f;
            return false;
        }

        private bool CanIgnoreLowStepUpBodyContact(PlatformNodeData from, PlatformNodeData to)
        {
            if (graphGenerator == null ||
                to.NodeType != PlatformNodeType.Surface ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                from.SurfaceGroupId == to.SurfaceGroupId)
            {
                return false;
            }

            if (!graphGenerator.TryGetSurfaceSegment(from.SurfaceGroupId, out var fromSegment) ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out var toSegment))
            {
                return false;
            }

            float lowStepRise = Mathf.Max(
                graphGenerator.Config.CharacterHeight + graphGenerator.Config.CharacterRadius * 3f,
                graphGenerator.Config.CharacterHeight + config.TrajectoryCheckRadius * 3f);
            return toSegment.Y - fromSegment.Y <= lowStepRise + 0.1f;
        }

        private bool HasSameColliderStructuralTrajectoryBlocker(
            Vector2[] trajectory,
            PlatformNodeData from,
            PlatformNodeData to)
        {
            if (graphGenerator == null ||
                trajectory == null ||
                trajectory.Length < 2 ||
                from.PlatformCollider == null ||
                from.PlatformCollider != to.PlatformCollider ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                from.SurfaceGroupId == to.SurfaceGroupId)
            {
                return false;
            }

            var sharedCollider = from.PlatformCollider;
            if (!graphGenerator.TryGetSurfaceSegment(from.SurfaceGroupId, out var fromSegment) ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out var toSegment))
            {
                return false;
            }

            LayerMask blockerMask = graphGenerator.Config.GroundLayer | graphGenerator.Config.ObstacleLayer;
            float radius = Mathf.Max(0.01f, config.TrajectoryCheckRadius);
            float endpointIgnoreDistance = radius + 0.05f;
            Vector2 start = trajectory[0];
            Vector2 end = trajectory[trajectory.Length - 1];

            for (int i = 0; i < trajectory.Length - 1; i++)
            {
                Vector2 segmentStart = trajectory[i];
                Vector2 segmentEnd = trajectory[i + 1];
                float segmentDistance = Vector2.Distance(segmentStart, segmentEnd);
                if (segmentDistance <= Mathf.Epsilon)
                    continue;

                Vector2 direction = (segmentEnd - segmentStart).normalized;
                RaycastHit2D[] hits = Physics2D.CircleCastAll(
                    segmentStart,
                    radius,
                    direction,
                    segmentDistance,
                    blockerMask);

                for (int hitIndex = 0; hitIndex < hits.Length; hitIndex++)
                {
                    var hit = hits[hitIndex];
                    if (hit.collider != sharedCollider)
                        continue;

                    if (IsEndpointTrajectoryContact(hit.point, hit.centroid, start, end, endpointIgnoreDistance))
                        continue;

                    if (IsExpectedSurfaceContact(hit.point, hit.centroid, fromSegment, toSegment, radius))
                        continue;

                    return true;
                }

                int steps = Mathf.Max(1, Mathf.CeilToInt(segmentDistance / Mathf.Max(0.1f, radius)));
                for (int step = 0; step <= steps; step++)
                {
                    Vector2 sample = Vector2.Lerp(segmentStart, segmentEnd, (float)step / steps);
                    Collider2D[] overlaps = Physics2D.OverlapCircleAll(sample, radius, blockerMask);
                    for (int overlapIndex = 0; overlapIndex < overlaps.Length; overlapIndex++)
                    {
                        if (overlaps[overlapIndex] != sharedCollider)
                            continue;

                        Vector2 contactPoint = sharedCollider.ClosestPoint(sample);
                        if (IsEndpointTrajectoryContact(contactPoint, sample, start, end, endpointIgnoreDistance))
                            continue;

                        if (IsExpectedSurfaceContact(contactPoint, sample, fromSegment, toSegment, radius))
                            continue;

                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsEndpointTrajectoryContact(
            Vector2 hitPoint,
            Vector2 centroid,
            Vector2 start,
            Vector2 end,
            float endpointIgnoreDistance)
        {
            return Vector2.Distance(hitPoint, start) <= endpointIgnoreDistance ||
                   Vector2.Distance(hitPoint, end) <= endpointIgnoreDistance ||
                   Vector2.Distance(centroid, start) <= endpointIgnoreDistance ||
                   Vector2.Distance(centroid, end) <= endpointIgnoreDistance;
        }

        private static bool IsExpectedSurfaceContact(
            Vector2 hitPoint,
            Vector2 centroid,
            PlatformSurfaceSegment fromSegment,
            PlatformSurfaceSegment toSegment,
            float radius)
        {
            return IsNearSurfaceTop(hitPoint, fromSegment, radius) ||
                   IsNearSurfaceTop(centroid, fromSegment, radius) ||
                   IsNearSurfaceTop(hitPoint, toSegment, radius) ||
                   IsNearSurfaceTop(centroid, toSegment, radius);
        }

        private static bool IsNearSurfaceTop(
            Vector2 point,
            PlatformSurfaceSegment segment,
            float radius)
        {
            if (segment == null)
                return false;

            float tolerance = radius + 0.05f;
            return segment.ContainsX(point.x, tolerance) &&
                   point.y >= segment.Y - tolerance &&
                   point.y <= segment.Y + tolerance;
        }

        private float GetEffectiveMaxJumpHeight()
        {
            if (config.UseSingleSmartJump)
                return Mathf.Max(0f, config.MaxJumpHeight);

            int airJumpCount = Mathf.Max(0, config.AirJumpCount);
            if (airJumpCount == 0)
                return Mathf.Max(0f, config.MaxJumpHeight);

            float gravity = DefaultGravity * Mathf.Max(0.01f, config.GravityScale);
            float groundJumpHeight = config.MaxJumpVelocity * config.MaxJumpVelocity / (2f * gravity);
            float airJumpVelocity = config.AirJumpVelocity > 0f
                ? config.AirJumpVelocity
                : config.MaxJumpVelocity;
            float airJumpHeight = airJumpVelocity * airJumpVelocity / (2f * gravity);
            float profileJumpHeight = groundJumpHeight + airJumpCount * airJumpHeight;
            return Mathf.Max(config.MaxJumpHeight, profileJumpHeight);
        }

        private float GetEffectiveMaxJumpVelocity()
        {
            if (config.UseSingleSmartJump || config.AirJumpCount > 0)
            {
                float gravity = DefaultGravity * Mathf.Max(0.01f, config.GravityScale);
                return Mathf.Sqrt(2f * gravity * GetEffectiveMaxJumpHeight());
            }

            return config.MaxJumpVelocity;
        }

        /// <summary>
        /// 检测节点头顶是否有突出平台遮挡
        /// </summary>
        /// <param name="position">检测位置</param>
        /// <param name="platformLayers">平台层</param>
        /// <returns>遮挡的碰撞体，无遮挡返回 null</returns>
        private Collider2D DetectOverhangAbove(Vector2 position, LayerMask platformLayers)
        {
            RaycastHit2D hit = Physics2D.Raycast(
                position + Vector2.up * 0.5f,
                Vector2.up,
                config.OverhangDetectionHeight,
                platformLayers
            );
            return hit.collider;
        }

        /// <summary>
        /// 为被突出平台遮挡的节点查找可用的边缘跳跃点
        /// 返回该平台上最近的、头顶无遮挡的边缘节点
        /// </summary>
        private PlatformNodeData? FindClearEdgeNode(PlatformNodeData blockedNode, List<PlatformNodeData> allNodes, LayerMask platformLayers)
        {
            PlatformNodeData? bestEdge = null;
            float bestDist = float.MaxValue;

            foreach (var node in allNodes)
            {
                // 必须是同一平台的边缘节点
                if (node.PlatformCollider != blockedNode.PlatformCollider) continue;
                if (node.NodeType != PlatformNodeType.LeftEdge && node.NodeType != PlatformNodeType.RightEdge) continue;

                // 检查该边缘节点头顶是否无遮挡
                var overhang = DetectOverhangAbove(node.Position, platformLayers);
                if (overhang != null) continue;

                // 选择最近的边缘节点
                float dist = Vector2.Distance(blockedNode.Position, node.Position);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestEdge = node;
                }
            }

            return bestEdge;
        }
    }
}
