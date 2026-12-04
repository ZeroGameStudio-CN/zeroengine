using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Pathfinding2D
{
    public partial class JumpLinkCalculator
    {
        /// <summary>
        /// 尝试创建下落链接
        /// </summary>
        private bool TryCreateFallLink(PlatformNodeData from, PlatformNodeData to, LayerMask obstacleLayer)
        {
            var result = JumpMovementHandler.CalculateFall(
                from.Position,
                to.Position,
                config.GravityScale,
                config.MaxAirHorizontalSpeed
            );

            if (!result.IsReachable) return false;

            // These acceptance paths are alternatives. Try the narrowly qualified edge fall
            // first, so an accepted fallback does not pay for a redundant trajectory sweep.
            if (!CanCreateEdgeFallLink(from, to) &&
                !JumpMovementHandler.ValidateTrajectory(
                    result.Trajectory,
                    obstacleLayer,
                    config.TrajectoryCheckRadius,
                    from.PlatformCollider,
                    to.PlatformCollider))
            {
                return false;
            }

            // 创建下落链接
            var link = PlatformLinkData.CreateFall(from.NodeId, to.NodeId, result.FlightTime);
            graphGenerator.Links.Add(link);
            return true;
        }

        private bool CanStartFallFromEdgeNode(PlatformNodeData node)
        {
            if (!node.IsTransitionAnchor)
                return true;

            if (graphGenerator == null ||
                node.SurfaceGroupId < 0 ||
                !graphGenerator.TryGetSurfaceSegment(node.SurfaceGroupId, out var segment))
            {
                return false;
            }

            float edgeTolerance = Mathf.Max(graphGenerator.Config.EdgeInset + 0.1f, 0.25f);
            return node.NodeType switch
            {
                PlatformNodeType.LeftEdge => Mathf.Abs(node.Position.x - segment.MinX) <= edgeTolerance,
                PlatformNodeType.RightEdge => Mathf.Abs(node.Position.x - segment.MaxX) <= edgeTolerance,
                _ => false
            };
        }

        private bool CanCreateEdgeFallLink(PlatformNodeData from, PlatformNodeData to)
        {
            if (graphGenerator == null ||
                from.PlatformCollider == null ||
                to.PlatformCollider == null ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                from.SurfaceGroupId == to.SurfaceGroupId)
            {
                return false;
            }

            if (to.Position.y >= from.Position.y - 0.5f)
                return false;

            if (!graphGenerator.TryGetSurfaceSegment(from.SurfaceGroupId, out var fromSegment) ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out var toSegment))
            {
                return false;
            }

            float edgeInset = Mathf.Max(0.05f, graphGenerator.Config.EdgeInset);
            float edgeTolerance = edgeInset + 0.1f;
            float exitOffset = Mathf.Max(0.05f, edgeInset * 0.5f);
            float landingTolerance = Mathf.Max(edgeInset + 0.05f, 0.25f);

            if (from.NodeType == PlatformNodeType.RightEdge)
            {
                if (Mathf.Abs(from.Position.x - fromSegment.MaxX) > edgeTolerance)
                    return false;

                float exitX = fromSegment.MaxX + exitOffset;
                return toSegment.ContainsX(exitX, landingTolerance) &&
                       to.Position.x >= from.Position.x - landingTolerance &&
                       IsFirstLandingBelowEdge(fromSegment, toSegment, exitX, landingTolerance) &&
                       HasOutwardFallClearance(fromSegment, from.Position.x, exitX, 1);
            }

            if (from.NodeType == PlatformNodeType.LeftEdge)
            {
                if (Mathf.Abs(from.Position.x - fromSegment.MinX) > edgeTolerance)
                    return false;

                float exitX = fromSegment.MinX - exitOffset;
                return toSegment.ContainsX(exitX, landingTolerance) &&
                       to.Position.x <= from.Position.x + landingTolerance &&
                       IsFirstLandingBelowEdge(fromSegment, toSegment, exitX, landingTolerance) &&
                       HasOutwardFallClearance(fromSegment, from.Position.x, exitX, -1);
            }

            return false;
        }

        private bool HasOutwardFallClearance(
            PlatformSurfaceSegment sourceSegment,
            float sourceX,
            float exitX,
            int direction)
        {
            if (graphGenerator == null || sourceSegment == null || direction == 0)
                return false;

            var graphConfig = graphGenerator.Config;
            float characterRadius = Mathf.Max(
                0.05f,
                Mathf.Max(graphConfig.CharacterRadius, config.TrajectoryCheckRadius));
            float characterHeight = Mathf.Max(graphConfig.CharacterHeight, characterRadius * 2f);
            float startX = direction > 0
                ? Mathf.Min(sourceX, sourceSegment.MaxX - 0.05f)
                : Mathf.Max(sourceX, sourceSegment.MinX + 0.05f);
            float endX = exitX + direction * (characterRadius * 2f + 0.05f);
            float distance = Mathf.Abs(endX - startX);
            if (distance <= Mathf.Epsilon)
                return true;

            LayerMask blockerMask = graphConfig.GroundLayer | graphConfig.ObstacleLayer;
            Vector2 castDirection = direction > 0 ? Vector2.right : Vector2.left;
            int sampleCount = Mathf.Max(3, Mathf.CeilToInt(characterHeight / Mathf.Max(0.25f, characterRadius)));
            for (int i = 0; i < sampleCount; i++)
            {
                float t = (i + 0.5f) / sampleCount;
                float sampleY = sourceSegment.Y + Mathf.Lerp(0.1f, characterHeight - 0.05f, t);
                if (Physics2D.Raycast(new Vector2(startX, sampleY), castDirection, distance, blockerMask))
                    return false;
            }

            return true;
        }

        // Upward mirror of CanCreateEdgeFallLink: allow a near-vertical "step-up" jump between two
        // vertically-adjacent platform edges (from at its segment edge, target the first surface directly
        // above the exit point, within the jump envelope) even when ValidateTrajectory rejects it because the
        // connecting step/wall lies in the arc. A player can jump up beside that wall onto the ledge.
        private bool CanCreateEdgeJumpLink(PlatformNodeData from, PlatformNodeData to)
        {
            if (graphGenerator == null ||
                from.PlatformCollider == null ||
                to.PlatformCollider == null ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                from.SurfaceGroupId == to.SurfaceGroupId)
            {
                return false;
            }

            float rise = to.Position.y - from.Position.y;
            if (rise <= 0.5f || rise > GetEffectiveMaxJumpHeight())
            {
                return false;
            }

            if (!graphGenerator.TryGetSurfaceSegment(from.SurfaceGroupId, out var fromSegment) ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out var toSegment))
            {
                return false;
            }

            float edgeInset = Mathf.Max(0.05f, graphGenerator.Config.EdgeInset);
            float edgeTolerance = edgeInset + 0.1f;
            float exitOffset = Mathf.Max(0.05f, edgeInset * 0.5f);
            float landingTolerance = Mathf.Max(edgeInset + 0.05f, 0.25f);

            if (from.NodeType == PlatformNodeType.RightEdge)
            {
                if (Mathf.Abs(from.Position.x - fromSegment.MaxX) > edgeTolerance)
                {
                    return false;
                }

                float exitX = fromSegment.MaxX + exitOffset;
                return toSegment.ContainsX(exitX, landingTolerance) &&
                       to.Position.x >= from.Position.x - landingTolerance &&
                       IsNearEdgeStepUpLanding(from, to, fromSegment) &&
                       HasSafeLandingCenter(to.Position.x, toSegment) &&
                       IsFirstSurfaceAboveEdge(fromSegment, toSegment, exitX, landingTolerance) &&
                       HasLandingHeadClearance(to.Position.x, toSegment);
            }

            if (from.NodeType == PlatformNodeType.LeftEdge)
            {
                if (Mathf.Abs(from.Position.x - fromSegment.MinX) > edgeTolerance)
                    return false;

                float exitX = fromSegment.MinX - exitOffset;
                return toSegment.ContainsX(exitX, landingTolerance) &&
                       to.Position.x <= from.Position.x + landingTolerance &&
                       IsNearEdgeStepUpLanding(from, to, fromSegment) &&
                       HasSafeLandingCenter(to.Position.x, toSegment) &&
                       IsFirstSurfaceAboveEdge(fromSegment, toSegment, exitX, landingTolerance) &&
                       HasLandingHeadClearance(to.Position.x, toSegment);
            }

            return false;
        }

        private bool IsEdgeStepUpCandidate(PlatformNodeData from, PlatformNodeData to)
        {
            if (graphGenerator == null ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                from.SurfaceGroupId == to.SurfaceGroupId)
            {
                return false;
            }

            if (from.NodeType != PlatformNodeType.LeftEdge &&
                from.NodeType != PlatformNodeType.RightEdge)
            {
                return false;
            }

            float rise = to.Position.y - from.Position.y;
            if (rise <= 0.5f || rise > GetEffectiveMaxJumpHeight())
                return false;

            if (!graphGenerator.TryGetSurfaceSegment(from.SurfaceGroupId, out var fromSegment) ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out var toSegment))
            {
                return false;
            }

            float edgeInset = Mathf.Max(0.05f, graphGenerator.Config.EdgeInset);
            float edgeTolerance = edgeInset + 0.1f;
            float exitOffset = Mathf.Max(0.05f, edgeInset * 0.5f);
            float landingTolerance = Mathf.Max(edgeInset + 0.05f, 0.25f);

            if (from.NodeType == PlatformNodeType.RightEdge)
            {
                if (Mathf.Abs(from.Position.x - fromSegment.MaxX) > edgeTolerance)
                    return false;

                float exitX = fromSegment.MaxX + exitOffset;
                return toSegment.ContainsX(exitX, landingTolerance) &&
                       IsFirstSurfaceAboveEdge(fromSegment, toSegment, exitX, landingTolerance);
            }

            if (Mathf.Abs(from.Position.x - fromSegment.MinX) > edgeTolerance)
                return false;

            float leftExitX = fromSegment.MinX - exitOffset;
            return toSegment.ContainsX(leftExitX, landingTolerance) &&
                   IsFirstSurfaceAboveEdge(fromSegment, toSegment, leftExitX, landingTolerance);
        }

        private bool CanConsiderEdgeStepUpSurfaceTarget(
            PlatformNodeData from,
            PlatformNodeData to,
            float verticalDist)
        {
            if (to.NodeType != PlatformNodeType.Surface || verticalDist <= 0.5f)
                return false;

            return IsApproachSideLanding(from, to) &&
                   CanCreateEdgeJumpLink(from, to);
        }

        private bool IsNearEdgeStepUpLanding(
            PlatformNodeData from,
            PlatformNodeData to,
            PlatformSurfaceSegment fromSegment)
        {
            if (to.NodeType != PlatformNodeType.Surface)
                return true;

            var graphConfig = graphGenerator.Config;
            float safeInset = Mathf.Max(
                Mathf.Max(Mathf.Max(graphConfig.CharacterRadius, graphConfig.EdgeInset), config.TrajectoryCheckRadius) + 0.15f,
                graphConfig.EdgeInset + 0.15f);
            float surfaceSlack = 0.15f;
            float firstInteriorNodeSlack = Mathf.Max(0f, graphConfig.ActualNodeSpacing);
            float maxSurfaceOffset = safeInset + firstInteriorNodeSlack + surfaceSlack;

            if (from.NodeType == PlatformNodeType.RightEdge)
                return to.Position.x <= fromSegment.MaxX + maxSurfaceOffset;

            if (from.NodeType == PlatformNodeType.LeftEdge)
                return to.Position.x >= fromSegment.MinX - maxSurfaceOffset;

            return false;
        }

        private bool HasSafeLandingCenter(float landingX, PlatformSurfaceSegment landingSegment)
        {
            if (graphGenerator == null || landingSegment == null)
                return false;

            float horizontalClearance = Mathf.Max(
                graphGenerator.Config.CharacterRadius,
                config.TrajectoryCheckRadius) + 0.05f;

            const float safeLandingTolerance = 0.001f;
            return landingX >= landingSegment.MinX + horizontalClearance - safeLandingTolerance &&
                   landingX <= landingSegment.MaxX - horizontalClearance + safeLandingTolerance;
        }

        private bool HasLandingHeadClearance(float landingX, PlatformSurfaceSegment landingSegment)
        {
            if (graphGenerator == null || landingSegment == null)
                return true;

            var graphConfig = graphGenerator.Config;
            float characterHeight = Mathf.Max(0.05f, graphConfig.CharacterHeight);
            float clearanceBottom = landingSegment.Y + 0.05f;
            float clearanceTop = clearanceBottom + characterHeight;
            float clearanceWidth = Mathf.Max(
                graphConfig.CharacterRadius * 2f,
                config.TrajectoryCheckRadius * 2f);
            Vector2 center = new Vector2(landingX, clearanceBottom + characterHeight * 0.5f);
            Vector2 size = new Vector2(clearanceWidth, characterHeight);

            landingClearanceOverlapResults.Clear();
            int blockerCount = Physics2D.OverlapBox(
                center,
                size,
                0f,
                landingClearanceContactFilter,
                landingClearanceOverlapResults);
            int resultCount = Mathf.Min(blockerCount, landingClearanceOverlapResults.Count);
            bool hasClearance = true;
            for (int i = 0; i < resultCount; i++)
            {
                var blocker = landingClearanceOverlapResults[i];
                if (blocker == null)
                    continue;

                if (blocker == landingSegment.Collider &&
                    !HasSameColliderSurfaceInsideClearance(blocker, landingSegment, landingX, clearanceBottom, clearanceTop))
                {
                    continue;
                }

                hasClearance = false;
                break;
            }

            landingClearanceOverlapResults.Clear();
            return hasClearance;
        }

        private bool HasSameColliderSurfaceInsideClearance(
            Collider2D collider,
            PlatformSurfaceSegment landingSegment,
            float landingX,
            float clearanceBottom,
            float clearanceTop)
        {
            if (!landingSegmentsByCollider.TryGetValue(
                    collider,
                    out List<PlatformSurfaceSegment> segments))
            {
                return false;
            }

            float xTolerance = Mathf.Max(0.05f, graphGenerator.Config.CharacterRadius);
            for (int i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                if (segment == null ||
                    segment == landingSegment ||
                    segment.Collider != collider ||
                    !segment.ContainsX(landingX, xTolerance))
                {
                    continue;
                }

                if (segment.Y > clearanceBottom && segment.Y <= clearanceTop)
                    return true;
            }

            return false;
        }

        // True when toSegment is the FIRST walkable surface directly above the exit point (no intermediate
        // platform between from and to at exitX) — so the step-up jump lands on `to`, not something between.
        private bool IsFirstSurfaceAboveEdge(
            PlatformSurfaceSegment fromSegment,
            PlatformSurfaceSegment toSegment,
            float exitX,
            float landingTolerance)
        {
            if (graphGenerator?.SurfaceSegments == null)
                return true;

            float verticalTolerance = Mathf.Max(0.05f, landingTolerance * 0.1f);
            foreach (var segment in graphGenerator.SurfaceSegments)
            {
                if (segment == null ||
                    segment.GroupId == fromSegment.GroupId ||
                    segment.GroupId == toSegment.GroupId ||
                    !segment.ContainsX(exitX, landingTolerance))
                {
                    continue;
                }

                bool aboveStart = segment.Y > fromSegment.Y + verticalTolerance;
                bool belowTarget = segment.Y < toSegment.Y - verticalTolerance;
                if (aboveStart && belowTarget)
                    return false;
            }

            return true;
        }

        private bool IsFirstLandingBelowEdge(
            PlatformSurfaceSegment fromSegment,
            PlatformSurfaceSegment toSegment,
            float exitX,
            float landingTolerance)
        {
            if (graphGenerator?.SurfaceSegments == null)
                return false;

            float verticalTolerance = Mathf.Max(0.05f, landingTolerance * 0.1f);
            foreach (var segment in graphGenerator.SurfaceSegments)
            {
                if (segment == null ||
                    segment.GroupId == fromSegment.GroupId ||
                    segment.GroupId == toSegment.GroupId ||
                    !segment.ContainsX(exitX, landingTolerance))
                {
                    continue;
                }

                bool belowStart = segment.Y < fromSegment.Y - verticalTolerance;
                bool aboveTarget = segment.Y > toSegment.Y + verticalTolerance;
                if (belowStart && aboveTarget)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// 创建穿透单向平台的下落链接
        /// </summary>
        private IEnumerator<object> CreateDropThroughLinks(PlatformNodeData fromNode, List<PlatformNodeData> allNodes,
            List<int> candidateIndices, LayerMask obstacleLayer, BuildCounters counters, System.Func<bool> shouldYield)
        {

            // 向下检测可以穿透到达的平台
            Vector2 startPos = fromNode.Position;

            foreach (int index in candidateIndices)
            {
                if (shouldYield != null && shouldYield()) yield return null;
                var toNode = allNodes[index];
                // 跳过同一连续平台段。
                float heightDiff = Mathf.Abs(toNode.Position.y - fromNode.Position.y);
                if (fromNode.SurfaceGroupId >= 0 &&
                    fromNode.SurfaceGroupId == toNode.SurfaceGroupId &&
                    heightDiff < 0.5f)
                {
                    continue;
                }

                // 目标必须在正下方附近
                float horizontalDist = Mathf.Abs(toNode.Position.x - startPos.x);
                float verticalDist = startPos.y - toNode.Position.y;

                if (horizontalDist > 1f) continue;
                if (verticalDist <= 0.5f || verticalDist > config.MaxFallHeight) continue;

                // 计算下落时间
                var result = JumpMovementHandler.CalculateFall(
                    startPos,
                    toNode.Position,
                    config.GravityScale,
                    config.MaxAirHorizontalSpeed);

                if (!result.IsReachable) continue;

                if (!JumpMovementHandler.ValidateTrajectory(
                        result.Trajectory,
                        obstacleLayer,
                        config.TrajectoryCheckRadius,
                        fromNode.PlatformCollider,
                        toNode.PlatformCollider))
                {
                    continue;
                }

                // 创建穿透下落链接
                var link = PlatformLinkData.CreateDropThrough(fromNode.NodeId, toNode.NodeId, result.FlightTime);
                graphGenerator.Links.Add(link);
                counters.Drop++;
            }
        }

        /// <summary>
        /// 清除所有跳跃链接（保留行走链接）
        /// </summary>
        public void ClearJumpLinks()
        {
            if (graphGenerator == null) return;

            graphGenerator.Links.RemoveAll(link =>
                link.LinkType == PlatformLinkType.Jump ||
                link.LinkType == PlatformLinkType.Fall ||
                link.LinkType == PlatformLinkType.DropThrough
            );
        }

        /// <summary>
        /// 重新生成跳跃链接
        /// </summary>
        public void RegenerateJumpLinks()
        {
            ClearJumpLinks();
            GenerateJumpLinks();
        }

        /// <summary>
        /// 验证物理配置是否与角色 Rigidbody2D 匹配
        /// </summary>
        /// <param name="characterRb">角色的 Rigidbody2D</param>
        /// <returns>是否匹配</returns>
        public bool ValidatePhysicsConfig(Rigidbody2D characterRb)
        {
            if (characterRb == null) return false;

            if (Mathf.Abs(characterRb.gravityScale - config.GravityScale) > 0.1f)
            {
                Debug.LogWarning($"[JumpLinkCalculator] GravityScale 不匹配! " +
                    $"配置: {config.GravityScale}, 实际: {characterRb.gravityScale}");
                return false;
            }
            return true;
        }

        /// <summary>
        /// 同步物理配置到角色 Rigidbody2D 的实际值
        /// </summary>
        /// <param name="characterRb">角色的 Rigidbody2D</param>
        public void SyncPhysicsConfig(Rigidbody2D characterRb)
        {
            if (characterRb == null) return;
            config.GravityScale = characterRb.gravityScale;
        }

#if UNITY_EDITOR
        [ContextMenu("生成跳跃链接")]
        private void EditorGenerateJumpLinks()
        {
            if (graphGenerator == null)
            {
                graphGenerator = GetComponent<PlatformGraphGenerator>();
            }

            if (graphGenerator != null && !graphGenerator.IsGenerated)
            {
                graphGenerator.GeneratePlatformGraph();
            }

            GenerateJumpLinks();
        }

        [ContextMenu("清除跳跃链接")]
        private void EditorClearJumpLinks()
        {
            ClearJumpLinks();
        }
#endif
    }
}
