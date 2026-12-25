using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Tilemaps;
#if ODIN_INSPECTOR
using Sirenix.OdinInspector;
#endif

namespace ZeroEngine.Pathfinding2D
{
    public partial class PlatformGraphGenerator
    {
        /// <summary>
        /// 检测高度变化处并生成额外边缘节点
        /// 解决侧面墙壁突出平台无法生成 Jump 链接的问题
        ///
        /// 场景示意：
        ///     │       │
        ///     │  ┌────┤  ← 上层突出平台 (upper)
        ///     │  │    │
        ///     │──┘    │     ← 这里需要额外的边缘节点！
        ///     │       │
        /// ────┴───────┴────  ← 下层平台 (lower)
        ///
        /// 在下层平台的 upper.left 和 upper.right 位置生成额外边缘节点，
        /// 使得 JumpLinkCalculator 能在水平距离内找到跳跃目标。
        /// </summary>
        private void GenerateHeightTransitionNodes(
            List<(float left, float right, float y, int surfaceGroupId)> edges,
            Collider2D collider,
            bool isOneWay)
        {
            if (edges == null || edges.Count < 2)
                return;

            var sortedByY = new List<HeightTransitionEdge>(edges.Count);
            foreach (var edge in edges)
            {
                sortedByY.Add(new HeightTransitionEdge(
                    edge.left,
                    edge.right,
                    edge.y,
                    collider,
                    isOneWay,
                    edge.surfaceGroupId));
            }

            sortedByY.Sort((a, b) => a.Y.CompareTo(b.Y));
            GenerateDownwardHeightTransitionNodes(
                sortedByY,
                Mathf.Max(0.05f, config.EdgeInset * 0.5f),
                config.EdgeInset);
        }

        private void GenerateDownwardHeightTransitionNodes(
            List<HeightTransitionEdge> sortedByY,
            float ledgeExitOffset,
            float inset)
        {
            EnsureHeightTransitionNodeBucketIndex();

            var queryPoints = new List<float>(sortedByY.Count * 2);
            for (int i = 0; i < sortedByY.Count; i++)
            {
                HeightTransitionEdge upper = sortedByY[i];
                queryPoints.Add(upper.Left - ledgeExitOffset);
                queryPoints.Add(upper.Right + ledgeExitOffset);
            }

            var lowerIntervals = new HeightTransitionIntervalIndex(queryPoints);
            int nextLowerIndex = 0;
            for (int upperIndex = 0; upperIndex < sortedByY.Count; upperIndex++)
            {
                HeightTransitionEdge upper = sortedByY[upperIndex];
                while (nextLowerIndex < upperIndex &&
                       upper.Y - sortedByY[nextLowerIndex].Y >= HeightTransitionMinimumDifference)
                {
                    HeightTransitionEdge lower = sortedByY[nextLowerIndex];
                    lowerIntervals.AddInterval(
                        nextLowerIndex,
                        lower.Left + inset,
                        lower.Right - inset);
                    nextLowerIndex++;
                }

                AddDownwardHeightTransitionAnchors(
                    sortedByY,
                    lowerIntervals,
                    upper.Left - ledgeExitOffset,
                    isLeftEdge: true,
                    inset);
                AddDownwardHeightTransitionAnchors(
                    sortedByY,
                    lowerIntervals,
                    upper.Right + ledgeExitOffset,
                    isLeftEdge: false,
                    inset);
            }
        }

        private void AddDownwardHeightTransitionAnchors(
            List<HeightTransitionEdge> sortedByY,
            HeightTransitionIntervalIndex lowerIntervals,
            float landingX,
            bool isLeftEdge,
            float inset)
        {
            QueryHeightTransitionIntervals(lowerIntervals, landingX);
            for (int i = 0; i < _heightTransitionCandidatesCache.Count; i++)
            {
                HeightTransitionEdge lower = sortedByY[_heightTransitionCandidatesCache[i]];
                if (!IsInsideHeightTransitionInterior(landingX, lower, inset))
                    continue;

                AddHeightTransitionEdgeNode(lower, landingX, isLeftEdge);
            }
        }

        private void QueryHeightTransitionIntervals(
            HeightTransitionIntervalIndex index,
            float queryX)
        {
            _heightTransitionCandidatesCache.Clear();
            index.Query(queryX, _heightTransitionCandidatesCache);
            heightTransitionIntervalQueryCount++;
            heightTransitionCandidateChecks += _heightTransitionCandidatesCache.Count;
        }

        private static bool IsInsideHeightTransitionInterior(
            float x,
            HeightTransitionEdge edge,
            float inset)
        {
            return x > edge.Left + inset &&
                   x < edge.Right - inset;
        }

        private void AddHeightTransitionEdgeNode(
            HeightTransitionEdge edge,
            float x,
            bool isLeftEdge)
        {
            Vector3 position = new Vector3(x, edge.Y, 0f);
            if (HasEdgeNodeNearPosition(
                    position,
                    HeightTransitionNodeDedupTolerance,
                    edge.SurfaceGroupId,
                    isLeftEdge))
            {
                return;
            }

            AddNode(PlatformNodeData.CreateEdge(
                nextNodeId++,
                position,
                edge.Collider,
                isLeftEdge,
                edge.IsOneWay,
                edge.SurfaceGroupId,
                isTransitionAnchor: true));
        }

        private void EnsureHeightTransitionNodeBucketIndex()
        {
            if (heightTransitionNodeBucketsBuilt)
                return;

            _heightTransitionNodeBuckets.Clear();
            for (int i = 0; i < Nodes.Count; i++)
                AddHeightTransitionNodeToBucketIndex(Nodes[i]);

            heightTransitionNodeBucketsBuilt = true;
        }

        private void AddHeightTransitionNodeToBucketIndex(PlatformNodeData node)
        {
            int side = GetHeightTransitionNodeSide(node.NodeType);
            if (side < 0)
                return;

            var key = new HeightTransitionNodeBucketKey(
                node.SurfaceGroupId,
                side,
                GetHeightTransitionXBucket(node.Position.x));
            if (!_heightTransitionNodeBuckets.TryGetValue(key, out List<float> positions))
            {
                positions = new List<float>();
                _heightTransitionNodeBuckets.Add(key, positions);
            }

            positions.Add(node.Position.x);
        }

        private static int GetHeightTransitionNodeSide(PlatformNodeType nodeType)
        {
            switch (nodeType)
            {
                case PlatformNodeType.Surface:
                    return HeightTransitionSurfaceSide;
                case PlatformNodeType.LeftEdge:
                    return HeightTransitionLeftSide;
                case PlatformNodeType.RightEdge:
                    return HeightTransitionRightSide;
                default:
                    return -1;
            }
        }

        private static int GetHeightTransitionXBucket(float x)
        {
            return Mathf.FloorToInt(x / HeightTransitionNodeBucketSize);
        }

        private bool HasNodeNearPosition(
            Vector3 position,
            float threshold,
            int surfaceGroupId,
            int side)
        {
            EnsureHeightTransitionNodeBucketIndex();
            if (threshold < 0f)
                threshold = -threshold;

            float bucketSize = HeightTransitionNodeBucketSize;
            int minBucket = Mathf.FloorToInt((position.x - threshold) / bucketSize);
            int maxBucket = Mathf.FloorToInt((position.x + threshold) / bucketSize);
            for (int bucket = minBucket; bucket <= maxBucket; bucket++)
            {
                var key = new HeightTransitionNodeBucketKey(surfaceGroupId, side, bucket);
                if (!_heightTransitionNodeBuckets.TryGetValue(key, out List<float> positions))
                    continue;

                for (int i = 0; i < positions.Count; i++)
                {
                    if (Mathf.Abs(positions[i] - position.x) < threshold)
                        return true;
                }
            }

            return false;
        }

        private bool HasEdgeNodeNearPosition(
            Vector3 position,
            float threshold,
            int surfaceGroupId,
            bool isLeftEdge)
        {
            return HasNodeNearPosition(
                position,
                threshold,
                surfaceGroupId,
                isLeftEdge ? HeightTransitionLeftSide : HeightTransitionRightSide);
        }

        /// <summary>
        /// 全局高度转换节点生成（后处理）
        /// 检测跨 Collider 的高度交界，在下层平台生成额外边缘节点
        ///
        /// 与 GenerateHeightTransitionNodes 的区别：
        /// - GenerateHeightTransitionNodes: 只处理同一 Collider 同一路径内的边缘
        /// - GenerateGlobalHeightTransitionNodes: 处理所有边缘（跨 Collider）
        /// </summary>
        private void GenerateGlobalHeightTransitionNodes()
        {
            if (_allEdgesCache.Count < 2)
                return;

            var sortedByY = new List<HeightTransitionEdge>(_allEdgesCache.Count);
            for (int i = 0; i < _allEdgesCache.Count; i++)
            {
                var edge = _allEdgesCache[i];
                sortedByY.Add(new HeightTransitionEdge(
                    edge.left,
                    edge.right,
                    edge.y,
                    edge.collider,
                    edge.isOneWay,
                    edge.surfaceGroupId));
            }

            sortedByY.Sort((a, b) => a.Y.CompareTo(b.Y));
            float inset = config.EdgeInset;
            float ledgeExitOffset = Mathf.Max(0.05f, config.EdgeInset * 0.5f);

            // Both directions use the same Y sweep and X interval index. In
            // particular, no jump-height policy belongs in graph generation:
            // JumpLinkCalculator applies its own MaxJump/MaxFall limits later.
            GenerateDownwardHeightTransitionNodes(sortedByY, ledgeExitOffset, inset);
            GenerateUpwardHeightTransitionNodes(sortedByY, inset);
        }

        private void GenerateUpwardHeightTransitionNodes(
            List<HeightTransitionEdge> sortedByY,
            float inset)
        {
            EnsureHeightTransitionNodeBucketIndex();

            var queryPoints = new List<float>(sortedByY.Count * 2);
            for (int i = 0; i < sortedByY.Count; i++)
            {
                queryPoints.Add(sortedByY[i].Left);
                queryPoints.Add(sortedByY[i].Right);
            }

            var upperIntervals = new HeightTransitionIntervalIndex(queryPoints);
            int nextUpperIndex = sortedByY.Count - 1;
            float intervalExpansion = HeightTransitionSafeLandingContactTolerance +
                                       HeightTransitionIndexCoordinateEpsilon;

            for (int lowerIndex = sortedByY.Count - 1; lowerIndex >= 0; lowerIndex--)
            {
                HeightTransitionEdge lower = sortedByY[lowerIndex];
                while (nextUpperIndex > lowerIndex &&
                       sortedByY[nextUpperIndex].Y - lower.Y >= HeightTransitionMinimumDifference)
                {
                    HeightTransitionEdge upper = sortedByY[nextUpperIndex];
                    upperIntervals.AddInterval(
                        nextUpperIndex,
                        upper.Left - intervalExpansion,
                        upper.Right + intervalExpansion);
                    nextUpperIndex--;
                }

                AddUpwardHeightTransitionAnchors(
                    sortedByY,
                    upperIntervals,
                    lower.Left,
                    isLowerLeftEdge: true,
                    inset);
                AddUpwardHeightTransitionAnchors(
                    sortedByY,
                    upperIntervals,
                    lower.Right,
                    isLowerLeftEdge: false,
                    inset);
            }
        }

        private void AddUpwardHeightTransitionAnchors(
            List<HeightTransitionEdge> sortedByY,
            HeightTransitionIntervalIndex upperIntervals,
            float lowerEdgeX,
            bool isLowerLeftEdge,
            float inset)
        {
            QueryHeightTransitionIntervals(upperIntervals, lowerEdgeX);
            for (int i = 0; i < _heightTransitionCandidatesCache.Count; i++)
            {
                HeightTransitionEdge upper = sortedByY[_heightTransitionCandidatesCache[i]];

                if (IsInsideHeightTransitionInterior(lowerEdgeX, upper, inset))
                {
                    AddHeightTransitionEdgeNode(
                        upper,
                        lowerEdgeX,
                        isLowerLeftEdge);
                }

                // Keep the old small contact band used for safe step-up
                // surface anchors; the interval index is deliberately expanded
                // by that band before this exact predicate is applied.
                if (CanAddSafeStepUpLandingSurfaceAnchor(
                        lowerEdgeX,
                        isLowerLeftEdge,
                        upper))
                {
                    AddSafeStepUpLandingSurfaceAnchor(
                        lowerEdgeX,
                        isLowerLeftEdge,
                        upper);
                }
            }
        }

        private static bool CanAddSafeStepUpLandingSurfaceAnchor(
            float lowerEdgeX,
            bool isLowerLeftEdge,
            HeightTransitionEdge upper)
        {
            bool canLandFromLeftEdge = isLowerLeftEdge &&
                                      lowerEdgeX <= upper.Right + HeightTransitionSafeLandingContactTolerance &&
                                      lowerEdgeX > upper.Left + HeightTransitionSafeLandingContactTolerance;
            bool canLandFromRightEdge = !isLowerLeftEdge &&
                                       lowerEdgeX >= upper.Left - HeightTransitionSafeLandingContactTolerance &&
                                       lowerEdgeX < upper.Right - HeightTransitionSafeLandingContactTolerance;
            return canLandFromLeftEdge || canLandFromRightEdge;
        }

        private void AddSafeStepUpLandingSurfaceAnchor(
            float lowerEdgeX,
            bool isLowerLeftEdge,
            HeightTransitionEdge upper)
        {
            float safeInset = Mathf.Max(config.CharacterRadius, config.EdgeInset) + 0.15f;
            if (upper.Right - upper.Left <= safeInset * 2f)
                return;

            bool canLandFromLeftEdge = isLowerLeftEdge &&
                                      lowerEdgeX <= upper.Right + HeightTransitionSafeLandingContactTolerance &&
                                      lowerEdgeX > upper.Left + HeightTransitionSafeLandingContactTolerance;
            bool canLandFromRightEdge = !isLowerLeftEdge &&
                                       lowerEdgeX >= upper.Left - HeightTransitionSafeLandingContactTolerance &&
                                       lowerEdgeX < upper.Right - HeightTransitionSafeLandingContactTolerance;
            if (!canLandFromLeftEdge && !canLandFromRightEdge)
                return;

            float desiredX = isLowerLeftEdge
                ? lowerEdgeX - safeInset
                : lowerEdgeX + safeInset;
            float landingX = Mathf.Clamp(desiredX, upper.Left + safeInset, upper.Right - safeInset);
            Vector3 landingPos = new Vector3(landingX, upper.Y, 0f);

            if (HasNodeNearPosition(
                    landingPos,
                    0.1f,
                    upper.SurfaceGroupId,
                    HeightTransitionSurfaceSide))
                return;

            AddNode(PlatformNodeData.CreateSurface(
                nextNodeId++,
                landingPos,
                upper.Collider,
                upper.IsOneWay,
                upper.SurfaceGroupId));
        }
    }
}
