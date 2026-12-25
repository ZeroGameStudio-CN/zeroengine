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
        /// 生成同平台行走链接
        /// </summary>
        private void GenerateWalkLinks()
        {
            const float maxYDiff = 0.5f; // 同一行走平面的最大 Y 坐标差异
            const float maxXGap = 3f; // 相邻节点最大 X 间距（超过则不连接）

            // 按连续平台段分组节点。Composite/Tilemap 可能一个 Collider 包含多条平台段，
            // 所以不能再用 Collider + Y 作为同平台身份。
            var platformGroups = new Dictionary<int, List<int>>();

            for (int i = 0; i < Nodes.Count; i++)
            {
                var node = Nodes[i];
                if (node.PlatformCollider == null) continue;

                int groupId = node.SurfaceGroupId;
                if (groupId < 0)
                    groupId = -100000 - i;

                if (!platformGroups.ContainsKey(groupId))
                {
                    platformGroups[groupId] = new List<int>();
                }
                platformGroups[groupId].Add(i);
            }

            // 为每个平台层的节点生成行走链接
            foreach (var kvp in platformGroups)
            {
                var nodeIndices = kvp.Value;
                if (nodeIndices.Count < 2) continue;

                // 按 X 坐标排序
                nodeIndices.Sort((a, b) => Nodes[a].Position.x.CompareTo(Nodes[b].Position.x));

                // 相邻节点之间创建双向行走链接
                for (int i = 0; i < nodeIndices.Count - 1; i++)
                {
                    int fromIndex = nodeIndices[i];
                    int toIndex = nodeIndices[i + 1];

                    var fromNode = Nodes[fromIndex];
                    var toNode = Nodes[toIndex];

                    // 额外检查：X 间距不能太大，Y 差异不能太大
                    float xGap = Mathf.Abs(toNode.Position.x - fromNode.Position.x);
                    float yDiff = Mathf.Abs(toNode.Position.y - fromNode.Position.y);

                    if (xGap > maxXGap || yDiff > maxYDiff) continue;

                    float distance = Vector2.Distance(fromNode.Position, toNode.Position);

                    // 创建双向链接
                    Links.Add(PlatformLinkData.CreateWalk(fromNode.NodeId, toNode.NodeId, distance));
                    Links.Add(PlatformLinkData.CreateWalk(toNode.NodeId, fromNode.NodeId, distance));
                }
            }
        }

        /// <summary>
        /// 获取节点数据
        /// </summary>
        public PlatformNodeData? GetNode(int nodeId)
        {
            if (NodeIdToIndex.TryGetValue(nodeId, out int index))
            {
                return Nodes[index];
            }
            return null;
        }

        /// <summary>
        /// 查找指定平台上的最近节点（优先脚下平台）
        /// 解决召唤物在突出平台下方时错误选择头顶节点的问题
        /// </summary>
        /// <param name="position">查询位置</param>
        /// <param name="preferredPlatform">优先选择的平台（通常是脚下平台）</param>
        /// <param name="maxDistance">最大搜索距离</param>
        /// <returns>找到的节点，优先返回指定平台上的节点</returns>
        public PlatformNodeData? FindNearestNodeOnPlatform(Vector2 position, Collider2D preferredPlatform, float maxDistance)
        {
            // 1. 先找目标点所在的连续平台段。Composite/Tilemap 内可能有多个平台段，
            // 只按 Collider 找最近节点会把目标吸到同 Collider 的空平台上。
            if (preferredPlatform != null)
            {
                var groupNode = FindNearestNodeInSurfaceGroup(position, preferredPlatform, maxDistance);
                if (groupNode.HasValue)
                    return groupNode;
            }

            // 2. 回退到原逻辑：查找任意平台上的最近节点
            return FindNearestNode(position, maxDistance);
        }

        public int FindSurfaceGroupAt(Vector2 position, Collider2D preferredPlatform, float maxDistance)
        {
            var segment = FindSurfaceSegmentAt(position, preferredPlatform, maxDistance);
            return segment != null ? segment.GroupId : -1;
        }

        private PlatformNodeData? FindNearestNodeInSurfaceGroup(Vector2 position, Collider2D preferredPlatform, float maxDistance)
        {
            if (preferredPlatform == null)
                return null;

            var segment = FindSurfaceSegmentAt(position, preferredPlatform, maxDistance);
            if (segment == null)
                return null;

            PlatformNodeData? bestStandableOnGroup = null;
            float bestStandableDistance = maxDistance;
            PlatformNodeData? bestOnGroup = null;
            float bestNodeDistance = maxDistance;
            foreach (var node in Nodes)
            {
                if (node.SurfaceGroupId != segment.GroupId)
                    continue;

                float dist = Vector2.Distance(position, node.Position);
                if (dist < bestNodeDistance)
                {
                    bestNodeDistance = dist;
                    bestOnGroup = node;
                }

                if (!node.IsTransitionAnchor && dist < bestStandableDistance)
                {
                    bestStandableDistance = dist;
                    bestStandableOnGroup = node;
                }
            }

            return bestStandableOnGroup ?? bestOnGroup;
        }

        public PlatformSurfaceSegment FindSurfaceSegmentAt(Vector2 position, Collider2D preferredPlatform, float maxDistance)
        {
            PlatformSurfaceSegment bestContainingBelowSegment = null;
            float bestContainingBelowVertical = maxDistance;
            PlatformSurfaceSegment bestContainingSegment = null;
            float bestContainingVertical = maxDistance;
            const float surfaceAboveTolerance = 0.25f;

            foreach (var segment in SurfaceSegments)
            {
                if (segment.Collider != preferredPlatform)
                    continue;

                if (!segment.ContainsX(position.x, config.EdgeInset + 0.05f))
                    continue;

                float verticalDistance = Mathf.Abs(position.y - segment.Y);
                if (verticalDistance < bestContainingVertical)
                {
                    bestContainingVertical = verticalDistance;
                    bestContainingSegment = segment;
                }

                if (segment.Y <= position.y + surfaceAboveTolerance &&
                    verticalDistance < bestContainingBelowVertical)
                {
                    bestContainingBelowVertical = verticalDistance;
                    bestContainingBelowSegment = segment;
                }
            }

            if (bestContainingBelowSegment != null)
                return bestContainingBelowSegment;

            if (bestContainingSegment != null)
                return bestContainingSegment;

            PlatformSurfaceSegment bestBelowSegment = null;
            float bestBelowDistance = maxDistance;
            PlatformSurfaceSegment bestSegment = null;
            float bestDistance = maxDistance;
            foreach (var segment in SurfaceSegments)
            {
                if (segment.Collider != preferredPlatform)
                    continue;

                float distance = segment.DistanceTo(position);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestSegment = segment;
                }

                if (segment.Y <= position.y + surfaceAboveTolerance &&
                    distance < bestBelowDistance)
                {
                    bestBelowDistance = distance;
                    bestBelowSegment = segment;
                }
            }

            if (bestBelowSegment != null)
                return bestBelowSegment;

            return bestSegment;
        }

        /// <summary>
        /// 查找最近的节点（使用空间索引加速）
        /// </summary>
        public PlatformNodeData? FindNearestNode(Vector2 position, float maxDistance = float.MaxValue)
        {
            // 优先使用空间索引
            if (SpatialGrid != null)
            {
                return SpatialGrid.FindNearest(position, maxDistance);
            }

            // 回退到线性搜索
            PlatformNodeData? nearest = null;
            float nearestDist = maxDistance;

            foreach (var node in Nodes)
            {
                float dist = Vector2.Distance(position, node.Position);
                if (dist < nearestDist)
                {
                    nearestDist = dist;
                    nearest = node;
                }
            }

            return nearest;
        }

        /// <summary>
        /// 查找指定范围内的所有节点（使用空间索引加速）
        /// </summary>
        public List<PlatformNodeData> FindNodesInRange(Vector2 position, float range)
        {
            // 优先使用空间索引
            if (SpatialGrid != null)
            {
                _nodesInRangeCache.Clear();
                SpatialGrid.FindNodesInRange(position, range, _nodesInRangeCache);
                return new List<PlatformNodeData>(_nodesInRangeCache);
            }

            // 回退到线性搜索
            var result = new List<PlatformNodeData>();

            foreach (var node in Nodes)
            {
                if (Vector2.Distance(position, node.Position) <= range)
                {
                    result.Add(node);
                }
            }

            return result;
        }

        /// <summary>
        /// 查找指定范围内的所有节点（无 GC 分配版本）
        /// </summary>
        /// <param name="position">查询位置</param>
        /// <param name="range">范围半径</param>
        /// <param name="results">结果列表（调用者提供）</param>
        public void FindNodesInRangeNonAlloc(Vector2 position, float range, List<PlatformNodeData> results)
        {
            results.Clear();

            if (SpatialGrid != null)
            {
                SpatialGrid.FindNodesInRange(position, range, results);
            }
            else
            {
                foreach (var node in Nodes)
                {
                    if (Vector2.Distance(position, node.Position) <= range)
                    {
                        results.Add(node);
                    }
                }
            }
        }

        /// <summary>
        /// 获取节点的所有出边链接（使用邻接表优化，O(1) 查询）
        /// </summary>
        public List<PlatformLinkData> GetOutgoingLinks(int nodeId)
        {
            // 优先使用邻接表（O(1) 查询）
            if (AdjacencyList.TryGetValue(nodeId, out var links))
            {
                return links;
            }

            // 回退到线性搜索（兼容旧代码路径）
            var result = new List<PlatformLinkData>();
            foreach (var link in Links)
            {
                if (link.FromNodeId == nodeId)
                {
                    result.Add(link);
                }
            }
            return result;
        }

        /// <summary>
        /// 构建邻接表（在所有链接生成后调用）
        /// 将 O(n) 的链接查询优化为 O(1)
        /// </summary>
        public void BuildAdjacencyList()
        {
            AdjacencyList.Clear();

            // 预分配每个节点的链接列表
            foreach (var node in Nodes)
            {
                AdjacencyList[node.NodeId] = new List<PlatformLinkData>();
            }

            // 填充邻接表
            foreach (var link in Links)
            {
                if (AdjacencyList.TryGetValue(link.FromNodeId, out var list))
                {
                    list.Add(link);
                }
            }
        }

        /// <summary>
        /// 添加链接并更新邻接表
        /// </summary>
        public void AddLink(PlatformLinkData link)
        {
            Links.Add(link);

            // 如果邻接表已构建，同步更新
            if (AdjacencyList.Count > 0)
            {
                if (!AdjacencyList.TryGetValue(link.FromNodeId, out var list))
                {
                    list = new List<PlatformLinkData>();
                    AdjacencyList[link.FromNodeId] = list;
                }
                list.Add(link);
            }
        }

        /// <summary>
        /// 生成详细诊断报告
        /// </summary>
#if ODIN_INSPECTOR
        [Button("输出详细诊断报告", ButtonSizes.Medium), PropertyOrder(100)]
#endif
        public void GenerateDiagnosticReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("========== 平台图诊断报告 ==========");
            sb.AppendLine();

            // 1. 配置信息
            sb.AppendLine("[配置]");
            sb.AppendLine($"  扫描中心: {config.ScanCenter}");
            sb.AppendLine($"  扫描尺寸: {config.ScanSize}");
            sb.AppendLine($"  节点间距: {config.ActualNodeSpacing}");
            sb.AppendLine($"  GroundLayer: {config.GroundLayer.value} ({LayerMaskToNames(config.GroundLayer)})");
            sb.AppendLine($"  OneWayPlatformLayer: {config.OneWayPlatformLayer.value} ({LayerMaskToNames(config.OneWayPlatformLayer)})");
            sb.AppendLine($"  ObstacleLayer: {config.ObstacleLayer.value} ({LayerMaskToNames(config.ObstacleLayer)})");
            sb.AppendLine();

            // 2. 扫描到的碰撞体
            sb.AppendLine("[扫描到的平台碰撞体]");
            var colliders = ScanPlatformColliders();
            sb.AppendLine($"  共扫描到 {colliders.Count} 个碰撞体:");
            foreach (var col in colliders)
            {
                string colType = col.GetType().Name;
                string layer = LayerMask.LayerToName(col.gameObject.layer);
                var bounds = col.bounds;
                sb.AppendLine($"    - {col.gameObject.name} ({colType}) Layer={layer}");
                sb.AppendLine($"      Bounds: center={bounds.center}, size={bounds.size}");
                sb.AppendLine($"      Y范围: {bounds.min.y:F2} ~ {bounds.max.y:F2}");
            }
            sb.AppendLine();

            // 3. 节点统计
            sb.AppendLine("[节点统计]");
            sb.AppendLine($"  总节点数: {Nodes.Count}");

            // 按高度分组
            var nodesByHeight = new Dictionary<int, List<PlatformNodeData>>();
            foreach (var node in Nodes)
            {
                int y = Mathf.RoundToInt(node.Position.y);
                if (!nodesByHeight.ContainsKey(y))
                    nodesByHeight[y] = new List<PlatformNodeData>();
                nodesByHeight[y].Add(node);
            }

            var sortedHeights = new List<int>(nodesByHeight.Keys);
            sortedHeights.Sort();
            sb.AppendLine("  按高度分布:");
            foreach (var y in sortedHeights)
            {
                var nodesAtY = nodesByHeight[y];
                float minX = float.MaxValue, maxX = float.MinValue;
                foreach (var n in nodesAtY)
                {
                    if (n.Position.x < minX) minX = n.Position.x;
                    if (n.Position.x > maxX) maxX = n.Position.x;
                }
                sb.AppendLine($"    Y={y}: {nodesAtY.Count}个节点, X范围=[{minX:F1}, {maxX:F1}]");
            }
            sb.AppendLine();

            // 4. 链接统计
            sb.AppendLine("[链接统计]");
            int walkCount = 0, jumpCount = 0, fallCount = 0, dropCount = 0;
            foreach (var link in Links)
            {
                switch (link.LinkType)
                {
                    case PlatformLinkType.Walk: walkCount++; break;
                    case PlatformLinkType.Jump: jumpCount++; break;
                    case PlatformLinkType.Fall: fallCount++; break;
                    case PlatformLinkType.DropThrough: dropCount++; break;
                }
            }
            sb.AppendLine($"  Walk: {walkCount}, Jump: {jumpCount}, Fall: {fallCount}, DropThrough: {dropCount}");
            sb.AppendLine();

            // 5. 空间索引
            if (SpatialGrid != null)
            {
                sb.AppendLine("[空间索引]");
                sb.AppendLine($"  {SpatialGrid.GetDebugInfo()}");
            }

            sb.AppendLine("========== 报告结束 ==========");
            if (PathfindingLogSettings.EnableDetailedDiagnostics)
                Debug.Log(sb.ToString());
        }

        private string LayerMaskToNames(LayerMask mask)
        {
            var names = new List<string>();
            for (int i = 0; i < 32; i++)
            {
                if ((mask.value & (1 << i)) != 0)
                {
                    string name = LayerMask.LayerToName(i);
                    if (!string.IsNullOrEmpty(name))
                        names.Add(name);
                }
            }
            return names.Count > 0 ? string.Join(", ", names) : "无";
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            // 绘制扫描区域
            Gizmos.color = new Color(0f, 1f, 0f, 0.2f);
            Gizmos.DrawWireCube(config.ScanCenter, config.ScanSize);

            if (!IsGenerated) return;

            // 绘制节点
            foreach (var node in Nodes)
            {
                switch (node.NodeType)
                {
                    case PlatformNodeType.LeftEdge:
                    case PlatformNodeType.RightEdge:
                        Gizmos.color = Color.yellow;
                        break;
                    case PlatformNodeType.OneWay:
                        Gizmos.color = Color.cyan;
                        break;
                    default:
                        Gizmos.color = node.IsOneWay ? Color.cyan : Color.green;
                        break;
                }

                Gizmos.DrawSphere(node.Position, 0.2f);
            }

            // 绘制链接
            foreach (var link in Links)
            {
                var fromNode = GetNode(link.FromNodeId);
                var toNode = GetNode(link.ToNodeId);

                if (!fromNode.HasValue || !toNode.HasValue) continue;

                switch (link.LinkType)
                {
                    case PlatformLinkType.Walk:
                        Gizmos.color = Color.green;
                        break;
                    case PlatformLinkType.Jump:
                        Gizmos.color = Color.yellow;
                        break;
                    case PlatformLinkType.Fall:
                    case PlatformLinkType.DropThrough:
                        Gizmos.color = Color.blue;
                        break;
                }

                Gizmos.DrawLine(fromNode.Value.Position, toNode.Value.Position);
            }
        }
#endif
    }
}
