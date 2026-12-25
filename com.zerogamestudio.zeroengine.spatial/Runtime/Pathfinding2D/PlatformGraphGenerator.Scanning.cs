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
        private void GeneratePlatformGraphCore()
        {
            ClearGraph();
            _allEdgesCache.Clear();  // 清空边缘缓存

            // 扫描区域内的所有平台碰撞体
            var colliders = ScanPlatformColliders();

            // 为每个平台生成节点
            foreach (var collider in colliders)
            {
                GenerateNodesForPlatform(collider);
            }

            // 全局高度转换节点生成（跨 Collider）
            GenerateGlobalHeightTransitionNodes();

            // 生成同平台行走链接
            GenerateWalkLinks();

            // 构建空间索引
            SpatialGrid = new SpatialGrid2D(config.SpatialGridCellSize);
            SpatialGrid.Build(Nodes);

            IsGenerated = true;
            LastGenerateTime = Time.time;

            if (PathfindingLogSettings.EnableGenerationSummary)
                Debug.Log($"[PlatformGraphGenerator] 生成完成: {Nodes.Count} 节点, {Links.Count} 链接, 空间索引: {SpatialGrid.GetDebugInfo()}");
        }

        private void CopyBaseGraphCore(PlatformGraphGenerator source)
        {
            ClearGraph();
            _allEdgesCache.Clear();

            for (int i = 0; i < source.Nodes.Count; i++)
            {
                PlatformNodeData node = source.Nodes[i];
                Nodes.Add(node);
                NodeIdToIndex.Add(node.NodeId, i);
            }

            for (int i = 0; i < source.Links.Count; i++)
            {
                PlatformLinkData link = source.Links[i];
                if (link.LinkType == PlatformLinkType.Walk)
                    Links.Add(link);
            }

            for (int i = 0; i < source.SurfaceSegments.Count; i++)
            {
                PlatformSurfaceSegment original = source.SurfaceSegments[i];
                var clone = new PlatformSurfaceSegment
                {
                    GroupId = original.GroupId,
                    Collider = original.Collider,
                    Left = original.Left,
                    Right = original.Right,
                    Y = original.Y,
                    IsOneWay = original.IsOneWay,
                    LeftNodeId = original.LeftNodeId,
                    RightNodeId = original.RightNodeId
                };
                clone.NodeIds.AddRange(original.NodeIds);
                SurfaceSegments.Add(clone);
                surfaceSegmentsById.Add(clone.GroupId, clone);
            }

            nextNodeId = source.nextNodeId;
            nextSurfaceGroupId = source.nextSurfaceGroupId;
            // Surface geometry is shared, but landing centers depend on the actor's body.
            // Keep the source immutable and reconnect new safe centers through normal walk checks.
            if (!Mathf.Approximately(config.CharacterRadius, source.Config.CharacterRadius))
            {
                foreach (var segment in SurfaceSegments)
                    AddBodySafeLandingNodes(segment.MinX, segment.MaxX, segment.Y,
                        segment.Collider, segment.IsOneWay, segment.GroupId);
                Links.Clear();
                GenerateWalkLinks();
            }
            BuildAdjacencyList();
            SpatialGrid = new SpatialGrid2D(config.SpatialGridCellSize);
            SpatialGrid.Build(Nodes);
            IsGenerated = true;
            LastGenerateTime = Time.time;
        }

        /// <summary>
        /// 清除现有图数据
        /// </summary>
        public void ClearGraph()
        {
            if (!buildInProgress && committedSearchSnapshot != null)
            {
                graphRevision++;
                committedSearchSnapshot = null;
                committedLinkBindings = Array.Empty<PlatformLinkData>();
            }

            Nodes.Clear();
            NodeIdToIndex.Clear();
            Links.Clear();
            SurfaceSegments.Clear();
            surfaceSegmentsById.Clear();
            AdjacencyList.Clear();
            nextNodeId = 0;
            IsGenerated = false;
            SpatialGrid?.Clear();
            SpatialGrid = null;
            nextSurfaceGroupId = 0;
            heightTransitionCandidateChecks = 0;
            heightTransitionIntervalQueryCount = 0;
            _heightTransitionNodeBuckets.Clear();
            heightTransitionNodeBucketsBuilt = false;
            _surfaceNodeBuckets.Clear();
            surfaceNodeBucketsBuilt = false;
        }

        private void EnsureGraphIdentity()
        {
            if (graphIdentity != 0)
                return;

            graphIdentity = Interlocked.Increment(ref nextGraphIdentity);
        }

        /// <summary>
        /// 扫描区域内的平台碰撞体
        /// </summary>
        private List<Collider2D> ScanPlatformColliders()
        {
            var result = new List<Collider2D>();

            // 使用 OverlapBox 扫描
            var colliders = Physics2D.OverlapBoxAll(
                config.ScanCenter,
                config.ScanSize,
                0f,
                config.AllPlatformLayers
            );

            foreach (var col in colliders)
            {
                // 过滤无效碰撞体
                if (col == null || !col.enabled) continue;

                // 支持的碰撞体类型：
                // - CompositeCollider2D: Tilemap 使用 "Used by Composite" 时生成
                // - TilemapCollider2D: Tilemap 直接碰撞体
                // - BoxCollider2D, EdgeCollider2D, PolygonCollider2D: 普通平台
                if (col is CompositeCollider2D ||
                    col is UnityEngine.Tilemaps.TilemapCollider2D ||
                    col is BoxCollider2D || col is EdgeCollider2D || col is PolygonCollider2D)
                {
                    result.Add(col);
                }
            }

            return result;
        }

        /// <summary>
        /// 为单个平台生成节点
        /// </summary>
        private void GenerateNodesForPlatform(Collider2D collider)
        {
            // 判断是否是单向平台
            bool isOneWay = ((1 << collider.gameObject.layer) & config.OneWayPlatformLayer) != 0;

            // 根据碰撞体类型分别处理
            if (collider is CompositeCollider2D composite)
            {
                GenerateNodesForCompositeCollider(composite, isOneWay);
            }
            else if (collider is UnityEngine.Tilemaps.TilemapCollider2D tilemapCollider)
            {
                // TilemapCollider2D: 使用射线扫描方式生成节点
                GenerateNodesForTilemapCollider(tilemapCollider, isOneWay);
            }
            else if (collider is PolygonCollider2D polygon)
            {
                GenerateNodesForPolygonCollider(polygon, isOneWay);
            }
            else
            {
                // BoxCollider2D, EdgeCollider2D 等使用简单的 bounds 处理
                GenerateNodesForSimplePlatform(collider, collider.bounds, isOneWay);
            }
        }

        /// <summary>
        /// 为 TilemapCollider2D 生成节点（使用射线扫描）
        /// Tilemap 的形状复杂，使用从上向下的射线扫描来检测可站立表面
        /// </summary>
        private void GenerateNodesForTilemapCollider(UnityEngine.Tilemaps.TilemapCollider2D tilemapCollider, bool isOneWay)
        {
            // A spacing-sized sweep can visit the same X twice for a short
            // span (for example a single 1x1 tile). Use the tile columns as
            // continuous boundaries so those spans retain a real interior.
            if (TryGenerateNodesForTilemapCells(tilemapCollider, isOneWay))
                return;

            var bounds = tilemapCollider.bounds;
            float nodeSpacing = config.ActualNodeSpacing;

            // 从左到右扫描
            float startX = bounds.min.x + config.EdgeInset;
            float endX = bounds.max.x - config.EdgeInset;
            float scanY = bounds.max.y + 1f; // 从顶部上方开始向下扫描

            // 记录上一个检测到的表面 Y 坐标，用于检测边缘
            float? lastSurfaceY = null;
            float lastX = startX;
            float currentSegmentLeftX = startX;
            int currentSurfaceGroupId = -1;

            for (float x = startX; x <= endX; x += nodeSpacing)
            {
                // 从上向下发射射线检测表面
                Vector2 rayOrigin = new Vector2(x, scanY);
                RaycastHit2D hit = Physics2D.Raycast(rayOrigin, Vector2.down, bounds.size.y + 2f, config.AllPlatformLayers);

                if (hit.collider == tilemapCollider)
                {
                    float surfaceY = hit.point.y;

                    // 检测是否是新平台段的开始（左边缘）
                    if (!lastSurfaceY.HasValue || Mathf.Abs(surfaceY - lastSurfaceY.Value) > 0.5f)
                    {
                        // 如果之前有平台且现在高度变化大，说明上一段结束了（右边缘）
                        if (lastSurfaceY.HasValue && Mathf.Abs(surfaceY - lastSurfaceY.Value) > 0.5f)
                        {
                            Vector3 rightEdgePos = new Vector3(lastX, lastSurfaceY.Value, 0f);
                            AddNode(PlatformNodeData.CreateEdge(nextNodeId++, rightEdgePos, tilemapCollider, false, isOneWay, currentSurfaceGroupId));
                            AddSurfaceEdgeCache(currentSegmentLeftX, lastX, lastSurfaceY.Value, tilemapCollider, isOneWay, currentSurfaceGroupId);
                            AddBodySafeLandingNodes(currentSegmentLeftX, lastX, lastSurfaceY.Value, tilemapCollider, isOneWay, currentSurfaceGroupId);
                        }

                        // 新平台段的左边缘
                        currentSurfaceGroupId = AllocateSurfaceGroupId();
                        currentSegmentLeftX = x;
                        Vector3 leftEdgePos = new Vector3(x, surfaceY, 0f);
                        AddNode(PlatformNodeData.CreateEdge(nextNodeId++, leftEdgePos, tilemapCollider, true, isOneWay, currentSurfaceGroupId));
                    }
                    else
                    {
                        // 同一平台段的中间表面节点
                        Vector3 surfacePos = new Vector3(x, surfaceY, 0f);
                        AddNode(PlatformNodeData.CreateSurface(nextNodeId++, surfacePos, tilemapCollider, isOneWay, currentSurfaceGroupId));
                    }

                    lastSurfaceY = surfaceY;
                    lastX = x;
                }
                else
                {
                    // 没有检测到表面，如果之前有平台，这是右边缘
                    if (lastSurfaceY.HasValue)
                    {
                        Vector3 rightEdgePos = new Vector3(lastX, lastSurfaceY.Value, 0f);
                        AddNode(PlatformNodeData.CreateEdge(nextNodeId++, rightEdgePos, tilemapCollider, false, isOneWay, currentSurfaceGroupId));
                        AddSurfaceEdgeCache(currentSegmentLeftX, lastX, lastSurfaceY.Value, tilemapCollider, isOneWay, currentSurfaceGroupId);
                        AddBodySafeLandingNodes(currentSegmentLeftX, lastX, lastSurfaceY.Value, tilemapCollider, isOneWay, currentSurfaceGroupId);
                        lastSurfaceY = null;
                        currentSurfaceGroupId = -1;
                    }
                }
            }

            // 处理最后一个平台段的右边缘
            if (lastSurfaceY.HasValue)
            {
                Vector3 rightEdgePos = new Vector3(lastX, lastSurfaceY.Value, 0f);
                AddNode(PlatformNodeData.CreateEdge(nextNodeId++, rightEdgePos, tilemapCollider, false, isOneWay, currentSurfaceGroupId));
                AddSurfaceEdgeCache(currentSegmentLeftX, lastX, lastSurfaceY.Value, tilemapCollider, isOneWay, currentSurfaceGroupId);
                AddBodySafeLandingNodes(currentSegmentLeftX, lastX, lastSurfaceY.Value, tilemapCollider, isOneWay, currentSurfaceGroupId);
            }
        }

        private bool TryGenerateNodesForTilemapCells(
            TilemapCollider2D tilemapCollider,
            bool isOneWay)
        {
            Tilemap tilemap = tilemapCollider.GetComponent<Tilemap>();
            if (tilemap == null)
                return false;

            BoundsInt cellBounds = tilemap.cellBounds;
            if (cellBounds.size.x <= 0)
                return false;

            Bounds colliderBounds = tilemapCollider.bounds;
            if (colliderBounds.size.x <= SurfaceClipEpsilon)
                return false;

            Physics2D.SyncTransforms();
            float scanY = colliderBounds.max.y + 1f;
            float rayLength = Mathf.Max(2f, colliderBounds.size.y + 2f);
            bool hasSpan = false;
            bool generatedAnySpan = false;
            float spanLeft = 0f;
            float spanRight = 0f;
            float spanY = 0f;
            bool sawSurface = false;

            for (int cellX = cellBounds.xMin; cellX < cellBounds.xMax; cellX++)
            {
                Vector3 cellOrigin = tilemap.CellToWorld(
                    new Vector3Int(cellX, cellBounds.yMin, cellBounds.zMin));
                Vector3 nextCellOrigin = tilemap.CellToWorld(
                    new Vector3Int(cellX + 1, cellBounds.yMin, cellBounds.zMin));
                float cellLeft = Mathf.Min(cellOrigin.x, nextCellOrigin.x);
                float cellRight = Mathf.Max(cellOrigin.x, nextCellOrigin.x);
                if (cellRight - cellLeft <= SurfaceClipEpsilon ||
                    cellRight <= colliderBounds.min.x ||
                    cellLeft >= colliderBounds.max.x)
                {
                    continue;
                }

                float sampleX = (cellLeft + cellRight) * 0.5f;
                RaycastHit2D hit = Physics2D.Raycast(
                    new Vector2(sampleX, scanY),
                    Vector2.down,
                    rayLength,
                    config.AllPlatformLayers);
                if (hit.collider == tilemapCollider)
                {
                    sawSurface = true;
                    float surfaceY = hit.point.y;
                    bool continuesSpan = hasSpan &&
                                         Mathf.Abs(surfaceY - spanY) <= 0.5f &&
                                         Mathf.Abs(cellLeft - spanRight) <= 0.01f;
                    if (continuesSpan)
                    {
                        spanRight = cellRight;
                    }
                    else
                    {
                        if (hasSpan)
                        {
                            generatedAnySpan |= GenerateNodesForEdge(
                                spanLeft,
                                spanRight,
                                spanY,
                                tilemapCollider,
                                isOneWay) >= 0;
                        }

                        spanLeft = cellLeft;
                        spanRight = cellRight;
                        spanY = surfaceY;
                        hasSpan = true;
                    }
                }
                else if (hasSpan)
                {
                    generatedAnySpan |= GenerateNodesForEdge(
                        spanLeft,
                        spanRight,
                        spanY,
                        tilemapCollider,
                        isOneWay) >= 0;
                    hasSpan = false;
                }
            }

            if (hasSpan)
            {
                generatedAnySpan |= GenerateNodesForEdge(
                    spanLeft,
                    spanRight,
                    spanY,
                    tilemapCollider,
                    isOneWay) >= 0;
            }

            return sawSurface;
        }

        /// <summary>
        /// 为 CompositeCollider2D 生成节点（支持多路径）
        /// </summary>
        private void GenerateNodesForCompositeCollider(CompositeCollider2D composite, bool isOneWay)
        {
            int pathCount = composite.pathCount;

            for (int pathIndex = 0; pathIndex < pathCount; pathIndex++)
            {
                _pathPointsCache.Clear();
                int pointCount = composite.GetPath(pathIndex, _pathPointsCache);

                if (pointCount < 2) continue;

                // CompositeCollider2D.GetPath returns points in the collider's local space. The graph stores
                // world-space nodes and segments, so parent/room offsets must be applied just like they are for
                // PolygonCollider2D below. Without this, a nested Tilemap composite produces a graph displaced
                // from its physical collider.
                var transform = composite.transform;
                for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
                {
                    _pathPointsCache[pointIndex] =
                        transform.TransformPoint(_pathPointsCache[pointIndex]);
                }

                // 提取该路径的顶部边缘并生成节点
                GenerateNodesForPath(_pathPointsCache, composite, isOneWay);
            }
        }

        /// <summary>
        /// 为 PolygonCollider2D 生成节点（支持多路径）
        /// </summary>
        private void GenerateNodesForPolygonCollider(PolygonCollider2D polygon, bool isOneWay)
        {
            int pathCount = polygon.pathCount;

            for (int pathIndex = 0; pathIndex < pathCount; pathIndex++)
            {
                var points = polygon.GetPath(pathIndex);
                if (points.Length < 2) continue;

                // 转换为世界坐标
                _pathPointsCache.Clear();
                var transform = polygon.transform;
                foreach (var localPoint in points)
                {
                    _pathPointsCache.Add(transform.TransformPoint(localPoint));
                }

                GenerateNodesForPath(_pathPointsCache, polygon, isOneWay);
            }
        }

        /// <summary>
        /// 从路径点中提取顶部边缘并生成节点
        /// </summary>
        private void GenerateNodesForPath(List<Vector2> worldPoints, Collider2D collider, bool isOneWay)
        {
            if (worldPoints.Count < 2) return;

            // 找到顶部边缘：遍历所有边，找出近似水平且位于顶部的边
            var topEdges = FindTopEdges(worldPoints);
            var groupedTopEdges = new List<(float left, float right, float y, int surfaceGroupId)>(topEdges.Count);

            foreach (var edge in topEdges)
            {
                int surfaceGroupId = GenerateNodesForEdge(edge.left, edge.right, edge.y, collider, isOneWay);
                groupedTopEdges.Add((edge.left, edge.right, edge.y, surfaceGroupId));
            }

            // 检测高度变化处并生成额外边缘节点（用于侧面突出平台跳跃）
            GenerateHeightTransitionNodes(groupedTopEdges, collider, isOneWay);
        }
    }
}
