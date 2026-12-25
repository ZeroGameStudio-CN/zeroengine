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
        /// 判断多边形顶点是否为顺时针顺序
        /// 使用 Shoelace 公式计算有符号面积
        /// </summary>
        private bool IsClockwise(List<Vector2> points)
        {
            float sum = 0f;
            int count = points.Count;
            for (int i = 0; i < count; i++)
            {
                var p1 = points[i];
                var p2 = points[(i + 1) % count];
                sum += (p2.x - p1.x) * (p2.y + p1.y);
            }
            return sum > 0; // 正值 = 顺时针
        }

        /// <summary>
        /// 从多边形路径中找出顶部边缘
        /// 使用混合检测：优先射线检测，失败时使用法线方向判断
        /// </summary>
        private List<(float left, float right, float y)> FindTopEdges(List<Vector2> points)
        {
            var edges = new List<(float left, float right, float y)>();
            const float slopeThreshold = 0.5f; // 斜率阈值，放宽以支持斜坡
            const float mergeThreshold = 0.1f; // Y 坐标合并阈值
            const float standingHeight = 0.5f; // 降低检测高度，避免被墙壁阻挡
            const float rayLength = 1.0f;

            if (points.Count < 3) return edges;

            // 判断顶点顺序（用于法线方向计算）
            bool isClockwise = IsClockwise(points);
            int count = points.Count;

            for (int i = 0; i < count; i++)
            {
                var p1 = points[i];
                var p2 = points[(i + 1) % count];

                // 计算边的水平跨度和垂直跨度
                float dx = Mathf.Abs(p2.x - p1.x);
                float dy = Mathf.Abs(p2.y - p1.y);

                // 跳过垂直边或太短的边
                if (dx < 0.1f) continue;

                // 检查是否近似水平
                float slope = dy / dx;
                if (slope > slopeThreshold) continue;

                float midX = (p1.x + p2.x) / 2f;
                float midY = (p1.y + p2.y) / 2f;

                // 方法1: 射线检测（优先）
                Vector2 rayOrigin = new Vector2(midX, midY + standingHeight);
                RaycastHit2D hit = Physics2D.Raycast(rayOrigin, Vector2.down, rayLength, config.AllPlatformLayers);

                bool isTopEdge = hit.collider != null &&
                                 Mathf.Abs(hit.point.y - midY) < 0.3f &&
                                 (rayOrigin.y - hit.point.y) > standingHeight * 0.5f;

                // 方法2: 法线方向判断（备选，用于射线被遮挡的情况）
                if (!isTopEdge)
                {
                    Vector2 edgeDir = p2 - p1;
                    // 根据顶点顺序调整法线方向
                    Vector2 normal = isClockwise
                        ? new Vector2(-edgeDir.y, edgeDir.x).normalized  // 顺时针：左手法则
                        : new Vector2(edgeDir.y, -edgeDir.x).normalized; // 逆时针：右手法则

                    isTopEdge = normal.y > 0.7f;
                }

                if (isTopEdge)
                {
                    float edgeY = midY;
                    float left = Mathf.Min(p1.x, p2.x);
                    float right = Mathf.Max(p1.x, p2.x);
                    edges.Add((left, right, edgeY));
                }
            }

            // 合并相邻的边，并去除 Y 坐标过于接近的重复边
            var merged = MergeAdjacentEdges(edges, mergeThreshold);
            return DeduplicateCloseEdges(merged, 0.5f);
        }

        /// <summary>
        /// 去除 Y 坐标过于接近的重复边（保留较高的那条）
        /// </summary>
        private List<(float left, float right, float y)> DeduplicateCloseEdges(
            List<(float left, float right, float y)> edges, float yThreshold)
        {
            if (edges.Count <= 1) return edges;

            // 按 X 范围分组，检查是否有 Y 坐标过于接近的边
            var result = new List<(float left, float right, float y)>();
            var sorted = new List<(float left, float right, float y)>(edges);
            sorted.Sort((a, b) => a.left.CompareTo(b.left));

            foreach (var edge in sorted)
            {
                bool isDuplicate = false;
                for (int i = 0; i < result.Count; i++)
                {
                    var existing = result[i];
                    // 检查 X 范围是否重叠
                    bool xOverlap = edge.left < existing.right && edge.right > existing.left;
                    // 检查 Y 是否过于接近
                    bool yClose = Mathf.Abs(edge.y - existing.y) < yThreshold;

                    if (xOverlap && yClose)
                    {
                        // 保留 Y 较高的那条
                        if (edge.y > existing.y)
                        {
                            result[i] = edge;
                        }
                        isDuplicate = true;
                        break;
                    }
                }

                if (!isDuplicate)
                {
                    result.Add(edge);
                }
            }

            return result;
        }




        /// <summary>
        /// 合并相邻的顶部边缘
        /// </summary>
        private List<(float left, float right, float y)> MergeAdjacentEdges(
            List<(float left, float right, float y)> edges, float threshold)
        {
            if (edges.Count <= 1) return edges;

            // 按 Y 坐标和 X 坐标排序
            edges.Sort((a, b) =>
            {
                int yCompare = b.y.CompareTo(a.y); // Y 降序
                return yCompare != 0 ? yCompare : a.left.CompareTo(b.left);
            });

            var merged = new List<(float left, float right, float y)>();
            for (int start = 0; start < edges.Count;)
            {
                int end = start + 1;
                while (end < edges.Count && edges[start].y - edges[end].y < threshold) end++;
                // Composite vertices on one floor can differ by a few ULPs.
                // Exact-Y sorting alone does not order those intervals by X:
                // a later left interval could bridge a real gap, then deduplication
                // could discard both outer floor sections as one lower interval.
                var band = edges.GetRange(start, end - start);
                band.Sort((a, b) => a.left.CompareTo(b.left));
                var current = band[0];
                for (int i = 1; i < band.Count; i++)
                {
                    var next = band[i];
                    if (next.left <= current.right + threshold)
                    {
                        current = (current.left, Mathf.Max(current.right, next.right), (current.y + next.y) / 2f);
                    }
                    else
                    {
                        merged.Add(current);
                        current = next;
                    }
                }
                merged.Add(current);
                start = end;
            }

            return merged;
        }

        /// <summary>
        /// 为单条顶部边缘生成节点
        /// </summary>
        // surface-clipping：采样行走面前按上方是否被实心盖住裁成裸露子段，每段独立 surface+Left/RightEdge,
        // 避免在重叠实心台阶下生成"埋点"+穿实心体的 Walk link（修"图说可达但执行失败"缺口）。
        private const float SurfaceClipProbeHeight = 0.5f;
        private const float SurfaceClipMaxStep = 0.5f;
        private const float SurfaceClipMinStep = 0.05f;
        private const float SurfaceClipEpsilon = 0.001f;
        private readonly List<(float left, float right)> _surfaceClipSpansCache = new List<(float, float)>(8);
        private readonly List<(float left, float right, float y, int surfaceGroupId)> _generatedEdgeSpansCache
            = new List<(float, float, float, int)>(8);

        private int GenerateNodesForEdge(float left, float right, float y, Collider2D collider, bool isOneWay)
        {
            _generatedEdgeSpansCache.Clear();

            if (right < left)
            {
                float temp = left;
                left = right;
                right = temp;
            }

            Physics2D.SyncTransforms();
            CollectExposedSurfaceSpans(left, right, y, collider);

            int firstSurfaceGroupId = -1;
            foreach (var span in _surfaceClipSpansCache)
            {
                int surfaceGroupId = GenerateNodesForExposedSpan(span.left, span.right, y, collider, isOneWay);
                if (surfaceGroupId < 0)
                    continue;

                if (firstSurfaceGroupId < 0)
                    firstSurfaceGroupId = surfaceGroupId;

                _generatedEdgeSpansCache.Add((span.left, span.right, y, surfaceGroupId));
            }

            return firstSurfaceGroupId;
        }

        private void CollectExposedSurfaceSpans(float left, float right, float y, Collider2D collider)
        {
            _surfaceClipSpansCache.Clear();

            if (right - left <= SurfaceClipEpsilon)
                return;

            float scanStep = Mathf.Max(
                SurfaceClipMinStep,
                Mathf.Min(config.ActualNodeSpacing, SurfaceClipMaxStep));

            bool previousBuried = IsSurfaceBuriedAt(left, y, collider);
            float previousX = left;
            float exposedStart = previousBuried ? 0f : left;

            for (float x = left + scanStep; x < right; x += scanStep)
            {
                bool buried = IsSurfaceBuriedAt(x, y, collider);
                if (buried != previousBuried)
                {
                    float transitionX = FindSurfaceClipTransition(previousX, x, y, collider, previousBuried);
                    if (previousBuried)
                    {
                        exposedStart = transitionX;
                    }
                    else
                    {
                        AddExposedSurfaceSpan(exposedStart, transitionX);
                    }

                    previousBuried = buried;
                }

                previousX = x;
            }

            bool rightBuried = IsSurfaceBuriedAt(right, y, collider);
            if (rightBuried != previousBuried)
            {
                float transitionX = FindSurfaceClipTransition(previousX, right, y, collider, previousBuried);
                if (previousBuried)
                {
                    exposedStart = transitionX;
                }
                else
                {
                    AddExposedSurfaceSpan(exposedStart, transitionX);
                }

                previousBuried = rightBuried;
            }

            if (!previousBuried)
            {
                AddExposedSurfaceSpan(exposedStart, right);
            }
        }

        private float FindSurfaceClipTransition(
            float left,
            float right,
            float y,
            Collider2D collider,
            bool leftBuried)
        {
            for (int i = 0; i < 10; i++)
            {
                float mid = (left + right) * 0.5f;
                bool midBuried = IsSurfaceBuriedAt(mid, y, collider);
                if (midBuried == leftBuried)
                    left = mid;
                else
                    right = mid;
            }

            return (left + right) * 0.5f;
        }

        private bool IsSurfaceBuriedAt(float x, float y, Collider2D collider)
        {
            // Composite/Polygon colliders can contain both the lower floor and the step covering it.
            // The probe is above the sampled top edge, so a self hit here is still overhead solid.
            var cover = Physics2D.OverlapPoint(new Vector2(x, y + SurfaceClipProbeHeight), config.GroundLayer);
            return cover != null;
        }

        private void AddExposedSurfaceSpan(float left, float right)
        {
            if (right < left)
            {
                float temp = left;
                left = right;
                right = temp;
            }

            if (right - left <= SurfaceClipEpsilon)
                return;

            _surfaceClipSpansCache.Add((left, right));
        }

        private int GenerateNodesForExposedSpan(float left, float right, float y, Collider2D collider, bool isOneWay)
        {
            int surfaceGroupId = AllocateSurfaceGroupId();
            RegisterSurfaceSegment(surfaceGroupId, left, right, y, collider, isOneWay);

            // 缓存边缘数据，用于后续全局转换节点生成
            AddSurfaceEdgeCache(left, right, y, collider, isOneWay, surfaceGroupId);

            float width = right - left;
            float nodeSpacing = config.ActualNodeSpacing;

            // 平台太窄时仍保留左右边界锚点；如果角色刚好能站立，额外保留中心安全落点。
            if (width < config.MinPlatformWidth)
            {
                Vector3 leftPos = new Vector3(left, y, 0f);
                AddNode(PlatformNodeData.CreateEdge(nextNodeId++, leftPos, collider, true, isOneWay, surfaceGroupId));

                if (width > 0.05f)
                {
                    Vector3 rightPos = new Vector3(right, y, 0f);
                    AddNode(PlatformNodeData.CreateEdge(nextNodeId++, rightPos, collider, false, isOneWay, surfaceGroupId));
                }

                AddBodySafeLandingNodes(left, right, y, collider, isOneWay, surfaceGroupId);
                return surfaceGroupId;
            }

            // 生成左边缘节点
            Vector3 leftEdgePos = new Vector3(left + config.EdgeInset, y, 0f);
            AddNode(PlatformNodeData.CreateEdge(nextNodeId++, leftEdgePos, collider, true, isOneWay, surfaceGroupId));

            // 生成右边缘节点
            Vector3 rightEdgePos = new Vector3(right - config.EdgeInset, y, 0f);
            AddNode(PlatformNodeData.CreateEdge(nextNodeId++, rightEdgePos, collider, false, isOneWay, surfaceGroupId));

            AddPhysicalEdgeTransitionAnchors(left, right, y, collider, isOneWay, surfaceGroupId);

            // Jump landing uses the actor center, so preserve stable landing anchors independently
            // from traversal edges. This keeps edge/step/fall topology unchanged.
            AddBodySafeLandingNodes(left, right, y, collider, isOneWay, surfaceGroupId);

            // 生成中间表面节点
            float innerWidth = width - 2 * config.EdgeInset;
            int innerNodeCount = Mathf.FloorToInt(innerWidth / nodeSpacing);

            if (innerNodeCount > 0)
            {
                float actualSpacing = innerWidth / (innerNodeCount + 1);
                for (int i = 1; i <= innerNodeCount; i++)
                {
                    float x = left + config.EdgeInset + actualSpacing * i;
                    AddNode(PlatformNodeData.CreateSurface(
                        nextNodeId++,
                        new Vector3(x, y, 0f),
                        collider,
                        isOneWay,
                        surfaceGroupId));
                }
            }

            return surfaceGroupId;
        }

        private void AddBodySafeLandingNodes(
            float left,
            float right,
            float y,
            Collider2D collider,
            bool isOneWay,
            int surfaceGroupId)
        {
            float safeInset = Mathf.Max(0.05f, config.CharacterRadius + 0.05f);
            float leftSafeX = left + safeInset;
            float rightSafeX = right - safeInset;
            if (leftSafeX > rightSafeX + 0.001f)
                return;

            AddSurfaceNodeIfMissing(leftSafeX, y, collider, isOneWay, surfaceGroupId);
            if (rightSafeX - leftSafeX > 0.05f)
                AddSurfaceNodeIfMissing(rightSafeX, y, collider, isOneWay, surfaceGroupId);
        }

        private void AddSurfaceNodeIfMissing(
            float x,
            float y,
            Collider2D collider,
            bool isOneWay,
            int surfaceGroupId)
        {
            EnsureSurfaceNodeBucketIndex();

            Vector3 surfacePos = new Vector3(x, y, 0f);
            if (HasSurfaceNodeNearPosition(surfacePos, surfaceGroupId))
                return;

            AddNode(PlatformNodeData.CreateSurface(
                nextNodeId++,
                surfacePos,
                collider,
                isOneWay,
                surfaceGroupId));
        }

        private void AddPhysicalEdgeTransitionAnchors(
            float left,
            float right,
            float y,
            Collider2D collider,
            bool isOneWay,
            int surfaceGroupId)
        {
            if (config.EdgeInset <= 0.01f)
                return;

            Vector3 leftAnchor = new Vector3(left, y, 0f);
            if (!HasNodeNearPosition(
                    leftAnchor,
                    0.05f,
                    surfaceGroupId,
                    HeightTransitionLeftSide))
            {
                AddNode(PlatformNodeData.CreateEdge(
                    nextNodeId++,
                    leftAnchor,
                    collider,
                    true,
                    isOneWay,
                    surfaceGroupId,
                    isTransitionAnchor: true));
            }

            Vector3 rightAnchor = new Vector3(right, y, 0f);
            if (!HasNodeNearPosition(
                    rightAnchor,
                    0.05f,
                    surfaceGroupId,
                    HeightTransitionRightSide))
            {
                AddNode(PlatformNodeData.CreateEdge(
                    nextNodeId++,
                    rightAnchor,
                    collider,
                    false,
                    isOneWay,
                    surfaceGroupId,
                    isTransitionAnchor: true));
            }
        }

        private void EnsureSurfaceNodeBucketIndex()
        {
            if (surfaceNodeBucketsBuilt)
                return;

            _surfaceNodeBuckets.Clear();
            for (int i = 0; i < Nodes.Count; i++)
                AddSurfaceNodeToBucketIndex(Nodes[i]);

            surfaceNodeBucketsBuilt = true;
        }

        private void AddSurfaceNodeToBucketIndex(PlatformNodeData node)
        {
            var key = new SurfaceNodeBucketKey(
                node.SurfaceGroupId,
                GetSurfaceNodeBucket(node.Position.x),
                GetSurfaceNodeBucket(node.Position.y));
            if (!_surfaceNodeBuckets.TryGetValue(key, out List<Vector2> positions))
            {
                positions = new List<Vector2>();
                _surfaceNodeBuckets.Add(key, positions);
            }

            positions.Add(node.Position);
        }

        private static int GetSurfaceNodeBucket(float coordinate)
        {
            return Mathf.FloorToInt(coordinate / SurfaceNodeBucketSize);
        }

        private bool HasSurfaceNodeNearPosition(Vector3 position, int surfaceGroupId)
        {
            // A nearby edge or another actor's landing center can be outside this
            // actor's support margin. Only merge effectively identical safe centers.
            const float threshold = 0.001f;
            int minXBucket = GetSurfaceNodeBucket(position.x - threshold);
            int maxXBucket = GetSurfaceNodeBucket(position.x + threshold);
            int minYBucket = GetSurfaceNodeBucket(position.y - threshold);
            int maxYBucket = GetSurfaceNodeBucket(position.y + threshold);

            for (int xBucket = minXBucket; xBucket <= maxXBucket; xBucket++)
            {
                for (int yBucket = minYBucket; yBucket <= maxYBucket; yBucket++)
                {
                    var key = new SurfaceNodeBucketKey(surfaceGroupId, xBucket, yBucket);
                    if (!_surfaceNodeBuckets.TryGetValue(key, out List<Vector2> positions))
                        continue;

                    for (int i = 0; i < positions.Count; i++)
                    {
                        Vector2 existing = positions[i];
                        if (Mathf.Abs(existing.x - position.x) <= threshold &&
                            Mathf.Abs(existing.y - position.y) <= threshold)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 为简单碰撞体生成节点（使用 bounds）
        /// </summary>
        private void GenerateNodesForSimplePlatform(Collider2D collider, Bounds bounds, bool isOneWay)
        {
            float left = bounds.min.x;
            float right = bounds.max.x;
            float top = bounds.max.y;

            GenerateNodesForEdge(left, right, top, collider, isOneWay);
        }

        /// <summary>
        /// 添加节点
        /// </summary>
        private void AddNode(PlatformNodeData node)
        {
            NodeIdToIndex[node.NodeId] = Nodes.Count;
            Nodes.Add(node);

            if (surfaceNodeBucketsBuilt)
                AddSurfaceNodeToBucketIndex(node);

            if (heightTransitionNodeBucketsBuilt)
                AddHeightTransitionNodeToBucketIndex(node);

            if (surfaceSegmentsById.TryGetValue(node.SurfaceGroupId, out var segment))
            {
                segment.NodeIds.Add(node.NodeId);
                if (node.NodeType == PlatformNodeType.LeftEdge && segment.LeftNodeId < 0)
                    segment.LeftNodeId = node.NodeId;
                else if (node.NodeType == PlatformNodeType.RightEdge && segment.RightNodeId < 0)
                    segment.RightNodeId = node.NodeId;
            }
        }

        private int AllocateSurfaceGroupId()
        {
            return nextSurfaceGroupId++;
        }

        private void RegisterSurfaceSegment(
            int groupId,
            float left,
            float right,
            float y,
            Collider2D collider,
            bool isOneWay)
        {
            if (groupId < 0 || surfaceSegmentsById.ContainsKey(groupId))
                return;

            var segment = new PlatformSurfaceSegment
            {
                GroupId = groupId,
                Collider = collider,
                Left = Mathf.Min(left, right),
                Right = Mathf.Max(left, right),
                Y = y,
                IsOneWay = isOneWay
            };

            surfaceSegmentsById[groupId] = segment;
            SurfaceSegments.Add(segment);
            AttachExistingNodesToSegment(segment);
        }

        public bool TryGetSurfaceSegment(int surfaceGroupId, out PlatformSurfaceSegment segment)
        {
            return surfaceSegmentsById.TryGetValue(surfaceGroupId, out segment);
        }

        public bool TryFindSurfaceSegmentAt(Vector3 position, float verticalTolerance, out PlatformSurfaceSegment segment)
        {
            foreach (var candidate in SurfaceSegments)
            {
                bool xInside = position.x >= candidate.MinX && position.x <= candidate.MaxX;
                bool yClose = Mathf.Abs(position.y - candidate.Y) <= verticalTolerance;
                if (!xInside || !yClose)
                    continue;

                segment = candidate;
                return true;
            }

            segment = default;
            return false;
        }

        public string BuildSurfaceSegmentDebug()
        {
            if (SurfaceSegments == null || SurfaceSegments.Count == 0)
                return "none";

            var parts = new List<string>(SurfaceSegments.Count);
            foreach (var segment in SurfaceSegments)
            {
                parts.Add($"{segment.Id}:x=[{segment.MinX:F2},{segment.MaxX:F2}],y={segment.Y:F2},oneWay={segment.IsOneWay}");
            }

            return string.Join(" | ", parts);
        }

        private void AttachExistingNodesToSegment(PlatformSurfaceSegment segment)
        {
            foreach (var node in Nodes)
            {
                if (node.SurfaceGroupId != segment.GroupId || segment.NodeIds.Contains(node.NodeId))
                    continue;

                segment.NodeIds.Add(node.NodeId);
                if (node.NodeType == PlatformNodeType.LeftEdge && segment.LeftNodeId < 0)
                    segment.LeftNodeId = node.NodeId;
                else if (node.NodeType == PlatformNodeType.RightEdge && segment.RightNodeId < 0)
                    segment.RightNodeId = node.NodeId;
            }
        }

        private void AddSurfaceEdgeCache(
            float left,
            float right,
            float y,
            Collider2D collider,
            bool isOneWay,
            int surfaceGroupId)
        {
            if (surfaceGroupId < 0)
                return;

            RegisterSurfaceSegment(surfaceGroupId, left, right, y, collider, isOneWay);
            _allEdgesCache.Add((left, right, y, collider, isOneWay, surfaceGroupId));
        }
    }
}
