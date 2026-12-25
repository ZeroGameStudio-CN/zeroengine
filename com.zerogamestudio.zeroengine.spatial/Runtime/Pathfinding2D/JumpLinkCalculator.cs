// JumpLinkCalculator.cs
// 跳跃链接计算器
// 遍历平台边缘节点，计算可达的跳跃链接

using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>
    /// 跳跃链接生成配置
    /// </summary>
    [System.Serializable]
    public class JumpLinkConfig
    {
        [Header("跳跃能力")]
        [Tooltip("最大跳跃初速度 (Y)")]
        public float MaxJumpVelocity = 14f;

        [Tooltip("最大水平跳跃距离")]
        public float MaxHorizontalDistance = 6f;

        [Tooltip("最大空中水平速度，0 表示不限制")]
        public float MaxAirHorizontalSpeed = 0f;

        [Tooltip("最大跳跃高度")]
        public float MaxJumpHeight = 6f;

        [Tooltip("重力缩放 (Rigidbody2D.gravityScale)")]
        public float GravityScale = 3f;

        [Tooltip("空中额外跳跃次数，0 表示仅地面起跳")]
        public int AirJumpCount = 0;

        [Tooltip("空中额外跳跃的 Y 初速度，0 表示沿用最大跳跃初速度")]
        public float AirJumpVelocity = 0f;

        [Tooltip("使用按目标高度计算的一次智能跳跃，不继承玩家多段跳")]
        public bool UseSingleSmartJump = false;

        [Tooltip("Maximum jump flight time; 0 permits any finite duration. Existing profiles default to 2 seconds.")]
        public float MaxJumpFlightTime = 2f;

        [Tooltip("执行器能在起跳后持续修正水平速度；关闭时拒绝会先撞目标平台侧面的跳跃链接")]
        public bool SupportsMidairHorizontalSteering = true;

        [Tooltip("预留：是否允许墙面穿越建图。当前不参与链接生成。")]
        public bool EnableWallTraversal = false;

        [Header("下落配置")]
        [Tooltip("最大下落高度")]
        public float MaxFallHeight = 10f;

        [Tooltip("最大下落水平距离")]
        public float MaxFallHorizontalDistance = 4f;

        [Tooltip("兼容保留：旧版本用于表面节点垂直下落；当前 Fall 只从真实边缘生成。")]
        public float SurfaceNodeVerticalFallMaxHorizontal = 1.5f;

        [Header("验证参数")]
        [Tooltip("轨迹碰撞检测半径")]
        public float TrajectoryCheckRadius = 0.4f;

        [Tooltip("过冲系数 (1.0 = 刚好到达)")]
        public float Overshoot = 1.2f;

        [Tooltip("最小链接距离 (小于此距离不创建链接)")]
        public float MinLinkDistance = 0.5f;

        [Header("突出平台处理")]
        [Tooltip("启用突出平台绕道跳跃（从边缘节点绕开遮挡）")]
        public bool EnableOverhangBypass = true;

        [Tooltip("检测突出平台的向上射线距离")]
        public float OverhangDetectionHeight = 3f;
    }

    /// <summary>
    /// 跳跃链接计算器
    /// 分析平台图中的边缘节点，生成跳跃和下落链接
    /// </summary>
    public partial class JumpLinkCalculator : MonoBehaviour
    {
        private const float DefaultGravity = 9.81f;
        private const float HorizontalDistanceTolerance = 0.05f;

        [SerializeField]
        private JumpLinkConfig config = new JumpLinkConfig();

        [SerializeField]
        private PlatformGraphGenerator graphGenerator;

        // Reused for the per-build landing clearance query. The list overload avoids
        // allocating a Collider2D[] for every candidate landing node.
        private readonly List<Collider2D> landingClearanceOverlapResults = new List<Collider2D>();
        private readonly Dictionary<Collider2D, List<PlatformSurfaceSegment>> landingSegmentsByCollider =
            new Dictionary<Collider2D, List<PlatformSurfaceSegment>>();
        private ContactFilter2D landingClearanceContactFilter;
        private bool buildActive;

        private sealed class BuildCounters
        {
            public int Jump;
            public int Fall;
            public int Drop;
        }

        /// <summary>配置</summary>
        public JumpLinkConfig Config => config;

        /// <summary>Candidate Jump/Fall pairs examined by the last build, before exact trajectory checks.</summary>
        public long CandidatePairChecks { get; private set; }

        /// <summary>
        /// 生成所有跳跃链接
        /// </summary>
        public void GenerateJumpLinks() => GenerateJumpLinks(useSpatialCandidates: true);

        // The exhaustive path is an internal reference oracle for topology/order regressions.
        internal void GenerateJumpLinks(bool useSpatialCandidates)
        {
            using var measurement = PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.JumpLinkBuild);
            using var steps = GenerateJumpLinksSteps(useSpatialCandidates, 0d);
            while (steps.MoveNext()) { }
        }

        /// <summary>
        /// Main-thread, CPU-budgeted link generation. The caller must keep geometry/configuration
        /// stable, own a graph BeginBuild/CommitBuild transaction, and dispose on cancellation.
        /// Each trajectory is indivisible; the budget is checked between candidate pairs.
        /// Use GenerateFilteredJumpLinksIncrementally for additional profile clearance.
        /// </summary>
        public IEnumerator<object> GenerateJumpLinksIncrementally(double budgetMilliseconds = 16d) =>
            GenerateFilteredJumpLinksIncrementally(budgetMilliseconds, null);

        /// <summary>
        /// Additional pure profile predicates, scoped to this build: candidate checks
        /// precede trajectory construction; trajectory checks supplement built-in validation.
        /// </summary>
        public IEnumerator<object> GenerateFilteredJumpLinksIncrementally(double budgetMilliseconds,
            System.Func<Vector2[], bool> jumpTrajectoryFilter,
            System.Func<PlatformNodeData, PlatformNodeData, bool> jumpCandidateFilter = null)
        {
            if (double.IsNaN(budgetMilliseconds) || double.IsInfinity(budgetMilliseconds) || budgetMilliseconds <= 0d)
                throw new System.ArgumentOutOfRangeException(nameof(budgetMilliseconds));
            return GenerateJumpLinksSteps(true, budgetMilliseconds, jumpTrajectoryFilter, jumpCandidateFilter);
        }

        private IEnumerator<object> GenerateJumpLinksSteps(bool useSpatialCandidates, double budgetMilliseconds,
            System.Func<Vector2[], bool> jumpTrajectoryFilter = null,
            System.Func<PlatformNodeData, PlatformNodeData, bool> jumpCandidateFilter = null)
        {
            if (buildActive) throw new System.InvalidOperationException("Jump link generation is already active.");
            buildActive = true;
            var counters = new BuildCounters();
            long stepStarted = 0;
            System.Func<bool> shouldYield = budgetMilliseconds > 0d
                ? () => (System.Diagnostics.Stopwatch.GetTimestamp() - stepStarted) * 1000d /
                        System.Diagnostics.Stopwatch.Frequency >= budgetMilliseconds
                : null;
            try
            {
                using var core = GenerateJumpLinksCore(counters, useSpatialCandidates, shouldYield, jumpTrajectoryFilter, jumpCandidateFilter);
                bool traversal = false;
                while (true)
                {
                    // Never hold profiler/elapsed-time scopes across a caller's frame wait.
                    stepStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool more;
                    using (budgetMilliseconds > 0d
                        ? PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.JumpLinkBuild)
                        : default)
                    {
                        if (traversal)
                        {
                            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.JumpCandidateTraversal))
                                more = core.MoveNext();
                        }
                        else more = core.MoveNext();
                    }
                    if (!more) yield break;
                    traversal = true;
                    yield return null;
                }
            }
            finally
            {
                PlatformPathfindingDiagnostics.Add(PlatformPathfindingCounterKind.JumpLinksCreated, counters.Jump);
                PlatformPathfindingDiagnostics.Add(PlatformPathfindingCounterKind.FallLinksCreated, counters.Fall);
                PlatformPathfindingDiagnostics.Add(PlatformPathfindingCounterKind.DropLinksCreated, counters.Drop);
                ResetLandingClearanceState();
                buildActive = false;
            }
        }

        private IEnumerator<object> GenerateJumpLinksCore(
            BuildCounters counters, bool useSpatialCandidates, System.Func<bool> shouldYield,
            System.Func<Vector2[], bool> jumpTrajectoryFilter,
            System.Func<PlatformNodeData, PlatformNodeData, bool> jumpCandidateFilter)
        {
            CandidatePairChecks = 0;
            ResetLandingClearanceState();

            if (graphGenerator == null)
            {
                graphGenerator = GetComponent<PlatformGraphGenerator>();
            }

            if (graphGenerator == null || !graphGenerator.IsGenerated)
            {
                Debug.LogWarning("[JumpLinkCalculator] PlatformGraphGenerator 未找到或未生成");
                yield break;
            }

            var nodes = graphGenerator.Nodes;
            LayerMask obstacleLayer = graphGenerator.Config.ObstacleLayer;
            LayerMask trajectoryBlockerLayer = graphGenerator.Config.GroundLayer | graphGenerator.Config.ObstacleLayer;
            PrepareLandingClearanceQueries(trajectoryBlockerLayer);

            // 诊断计数器
            int jumpAttempts = 0;
            int jumpFailedDistance = 0;
            int jumpFailedHeight = 0;
            int jumpFailedReachable = 0;
            int jumpFailedTrajectory = 0;
            int jumpSkippedNotEdge = 0;
            int jumpSkippedToNotEdge = 0;
            int fallSkippedToNotEdge = 0;
            int edgeNodeCount = 0;
            float effectiveMaxJumpHeight = GetEffectiveMaxJumpHeight();
            SpatialGrid2D candidateGrid = null;
            if (useSpatialCandidates)
            {
                // Rebuild from current mutable nodes; do not trust a potentially stale graph query cache.
                candidateGrid = new SpatialGrid2D(graphGenerator.Config.SpatialGridCellSize);
                candidateGrid.Build(nodes);
            }
            var candidateIndices = new List<int>();
            float horizontalReach = Mathf.Max(1f,
                Mathf.Max(config.MaxHorizontalDistance + HorizontalDistanceTolerance, config.MaxFallHorizontalDistance));
            float downwardReach = Mathf.Max(0.5f, config.MaxFallHeight);

            // 预处理：为每个平台找到最近的边缘节点（用于去重）
            // 使用 Y 坐标分组（支持 Tilemap Composite Collider 场景，所有平台共享一个 Collider）
            var platformEdgeCache = BuildPlatformEdgeCacheByHeight(nodes);
            HashSet<int> safeLandingNodeIds;
            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.JumpLandingPreparation))
                safeLandingNodeIds = BuildSafeLandingNodeIds(nodes);

            // 统计边缘节点数量
            foreach (var node in nodes)
            {
                if (node.NodeType == PlatformNodeType.LeftEdge || node.NodeType == PlatformNodeType.RightEdge)
                    edgeNodeCount++;
            }

            if (PathfindingLogSettings.EnableDetailedDiagnostics)
            {
                Debug.Log($"[JumpLink诊断] 边缘节点列表:");
                foreach (var node in nodes)
                {
                    if (node.NodeType == PlatformNodeType.LeftEdge || node.NodeType == PlatformNodeType.RightEdge)
                        Debug.Log($"  - {node.NodeType} at {node.Position} (NodeId={node.NodeId}, OneWay={node.IsOneWay})");
                }
            }

            if (PathfindingLogSettings.EnableGenerationSummary)
                Debug.Log($"[JumpLinkCalculator] 节点统计: 总数={nodes.Count}, 边缘节点={edgeNodeCount}, 平台数(按高度)={platformEdgeCache.Count}");

            // 遍历所有节点（跳跃链接仅从边缘节点发起，下落链接根据节点类型区分处理）
            yield return null; // Preparation ends here, even for the synchronous draining caller.
            for (int i = 0; i < nodes.Count; i++)
            {
                if (shouldYield != null && shouldYield()) yield return null;
                var fromNode = nodes[i];
                bool isEdgeNode = fromNode.NodeType == PlatformNodeType.LeftEdge ||
                                  fromNode.NodeType == PlatformNodeType.RightEdge;
                // Interior solid-floor nodes cannot originate any traversal here:
                // Jump/Fall require an edge, and DropThrough requires a one-way floor.
                // Do not enumerate a room-height candidate column only to reject it.
                bool canStartJump = isEdgeNode && !fromNode.IsTransitionAnchor;
                bool canStartFall = isEdgeNode && CanStartFallFromEdgeNode(fromNode);
                if (!canStartJump && !canStartFall && !fromNode.IsOneWay) continue;
                float sourceHorizontalReach = canStartJump || canStartFall ? horizontalReach : 1f;
                float upwardReach = canStartJump ? Mathf.Max(0f, effectiveMaxJumpHeight) : 0f;
                float padding = Mathf.Max(0.001f,
                    Mathf.Max(Mathf.Abs(fromNode.Position.x), Mathf.Abs(fromNode.Position.y)) * 0.000001f);
                var minimum = (Vector2)fromNode.Position - new Vector2(sourceHorizontalReach + padding, downwardReach + padding);
                var maximum = (Vector2)fromNode.Position + new Vector2(sourceHorizontalReach + padding, upwardReach + padding);
                if (candidateGrid == null || !candidateGrid.TryFindNodeIndicesInBounds(minimum, maximum, candidateIndices))
                {
                    candidateIndices.Clear();
                    for (int index = 0; index < nodes.Count; index++) candidateIndices.Add(index);
                }

                // 计算跳跃到其他平台的链接
                foreach (int j in candidateIndices)
                {
                    if (shouldYield != null && shouldYield()) yield return null;
                    CandidatePairChecks++;
                    if (i == j) continue;

                    var toNode = nodes[j];

                    // 跳过同一连续平台段的节点。Composite/Tilemap 会让多个平台段共享 Collider，
                    // 这里只能用 SurfaceGroupId 判断真实同平台。
                    float heightDiff = Mathf.Abs(toNode.Position.y - fromNode.Position.y);
                    if (fromNode.SurfaceGroupId >= 0 &&
                        fromNode.SurfaceGroupId == toNode.SurfaceGroupId &&
                        heightDiff < 0.5f)
                    {
                        continue;
                    }

                    // 检查距离限制
                    float horizontalDist = Mathf.Abs(toNode.Position.x - fromNode.Position.x);
                    float verticalDist = toNode.Position.y - fromNode.Position.y;

                    // 目标在上方或同高度 - 尝试跳跃
                    if (verticalDist >= -0.5f && verticalDist <= effectiveMaxJumpHeight)
                    {
                        // ★ 跳跃链接只从边缘节点发起（防止平台中间多个节点生成重复跳跃链接）
                        if (!isEdgeNode)
                        {
                            jumpSkippedNotEdge++;
                            continue;
                        }

                        // Transition anchors describe the exact collider boundary for Fall/Drop routing.
                        // A body cannot stand there reliably, so they must never start or receive Jump.
                        if (fromNode.IsTransitionAnchor)
                            continue;

                        // ★ 常规跳跃终点必须是边缘节点。edge-step-up fallback 额外允许落到
                        // 同一上层 surface 的安全内部点，避免把角色中心导向贴边假落点。
                        bool toIsEdge = !toNode.IsTransitionAnchor &&
                                        (toNode.NodeType == PlatformNodeType.LeftEdge ||
                                         toNode.NodeType == PlatformNodeType.RightEdge) &&
                                        safeLandingNodeIds.Contains(toNode.NodeId);
                        bool toIsOrdinarySafeSurface = toNode.NodeType == PlatformNodeType.Surface &&
                                                       safeLandingNodeIds.Contains(toNode.NodeId) &&
                                                       IsApproachSideLanding(fromNode, toNode);
                        if (!toIsEdge &&
                            !toIsOrdinarySafeSurface &&
                            !CanConsiderEdgeStepUpSurfaceTarget(fromNode, toNode, verticalDist))
                        {
                            jumpSkippedToNotEdge++;
                            continue;
                        }

                        // Ordinary edge jumps must leave the source platform through that edge.
                        // An inward link (LeftEdge -> right, or RightEdge -> left) makes the actor
                        // walk to the exposed edge and then turn back across its own platform. The
                        // command hand-off can therefore happen after ground contact is already lost.
                        // Overlapping rises and wall traversal use their dedicated post-processors.
                        if (!CanStartJumpOutward(fromNode, toNode))
                            continue;

                        // ★ 工业级方案：尝试连接所有可达边缘节点（不只是最近的）
                        // 让轨迹验证决定是否创建链接，而非位置去重
                        // 这样即使最近的边缘被遮挡，也能连接到其他开阔的边缘

                        // 跳跃链接需要最小水平距离（防止原地跳）
                        // 允许垂直跳跃：水平距离小但高度差足够大时不过滤
                        if (horizontalDist < config.MinLinkDistance && Mathf.Abs(verticalDist) < 1f) continue;

                        if (horizontalDist <= config.MaxHorizontalDistance + HorizontalDistanceTolerance)
                        {
                            if (jumpCandidateFilter != null && !jumpCandidateFilter(fromNode, toNode)) continue;
                            jumpAttempts++;
                            if (TryCreateJumpLink(fromNode, toNode, trajectoryBlockerLayer, out string failReason, jumpTrajectoryFilter))
                            {
                                counters.Jump++;
                            }
                            else
                            {
                                if (failReason == "unreachable") jumpFailedReachable++;
                                else if (failReason == "trajectory")
                                {
                                    jumpFailedTrajectory++;
                                    // 诊断日志：同一 Collider 但轨迹被阻挡
                                    if (PathfindingLogSettings.EnableDetailedDiagnostics && fromNode.PlatformCollider == toNode.PlatformCollider)
                                    {
                                        Debug.Log($"[JumpLink诊断] 同Collider轨迹阻挡: {fromNode.Position} -> {toNode.Position}, 高度差={verticalDist:F2}");
                                    }
                                }
                            }
                        }
                        else
                        {
                            jumpFailedDistance++;
                        }
                    }
                    else if (verticalDist > effectiveMaxJumpHeight)
                    {
                        // 仅统计边缘节点的超高度失败，排除 Surface 节点的噪音
                        if (isEdgeNode) jumpFailedHeight++;
                    }
                    // 目标在下方 - 尝试下落（不需要 MinLinkDistance 检查，垂直下落也有效）
                    else if (verticalDist < -0.5f && Mathf.Abs(verticalDist) <= config.MaxFallHeight)
                    {
                        // 边缘节点：完整下落检测（水平 + 垂直）
                        if (canStartFall && horizontalDist <= config.MaxFallHorizontalDistance)
                        {
                            // ★ 终点也必须是边缘节点
                            bool toIsEdge = toNode.NodeType == PlatformNodeType.LeftEdge ||
                                            toNode.NodeType == PlatformNodeType.RightEdge;
                            if (!toIsEdge)
                            {
                                fallSkippedToNotEdge++;
                                continue;
                            }

                            // ★ 工业级方案：尝试连接所有可达边缘节点（不只是最近的）
                            // 让轨迹验证决定是否创建链接，而非位置去重

                            if (TryCreateFallLink(fromNode, toNode, trajectoryBlockerLayer))
                            {
                                counters.Fall++;
                            }
                        }
                    }
                }

                // 检查穿透单向平台下落（单向平台任意位置都可下穿，不限于边缘节点）
                if (fromNode.IsOneWay)
                {
                    using var drops = CreateDropThroughLinks(fromNode, nodes, candidateIndices,
                        trajectoryBlockerLayer, counters, shouldYield);
                    while (drops.MoveNext()) yield return null;
                }
            }

            if (PathfindingLogSettings.EnableGenerationSummary)
            {
                Debug.Log($"[JumpLinkCalculator] 链接生成完成: 跳跃 {counters.Jump}, 下落 {counters.Fall}, 穿透 {counters.Drop}");
            }

            if (PathfindingLogSettings.EnableDetailedDiagnostics)
            {
                Debug.Log($"[JumpLinkCalculator] 跳跃诊断: 尝试={jumpAttempts}, 成功={counters.Jump}, " +
                          $"超距离={jumpFailedDistance}, 超高度={jumpFailedHeight}, 不可达={jumpFailedReachable}, 轨迹阻挡={jumpFailedTrajectory}");
                Debug.Log($"[JumpLinkCalculator] 过滤诊断: 起点非边缘={jumpSkippedNotEdge}, 终点非边缘(跳)={jumpSkippedToNotEdge}, 终点非边缘(落)={fallSkippedToNotEdge}");
                Debug.Log($"[JumpLinkCalculator] 配置: MaxJumpHeight={config.MaxJumpHeight}, EffectiveMaxJumpHeight={effectiveMaxJumpHeight}, MaxHorizontalDistance={config.MaxHorizontalDistance}, " +
                          $"MaxJumpVelocity={config.MaxJumpVelocity}, MaxAirHorizontalSpeed={config.MaxAirHorizontalSpeed}, " +
                          $"ObstacleLayer={obstacleLayer.value}, TrajectoryBlockerLayer={trajectoryBlockerLayer.value}");
            }

            // 构建邻接表，优化 A* 寻路性能（O(n) -> O(1)）
            graphGenerator.BuildAdjacencyList();

            if (PathfindingLogSettings.EnableGenerationSummary)
                Debug.Log($"[JumpLinkCalculator] 邻接表构建完成，共 {graphGenerator.AdjacencyList.Count} 个节点");
        }

        private bool CanStartJumpOutward(PlatformNodeData from, PlatformNodeData to)
        {
            if (graphGenerator == null ||
                from.SurfaceGroupId < 0 ||
                to.SurfaceGroupId < 0 ||
                !graphGenerator.TryGetSurfaceSegment(from.SurfaceGroupId, out PlatformSurfaceSegment fromSegment) ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out PlatformSurfaceSegment toSegment))
            {
                return true;
            }

            float horizontalTolerance = Mathf.Max(graphGenerator.Config.EdgeInset + 0.1f, 0.25f);
            if (toSegment.MinX > fromSegment.MaxX + horizontalTolerance)
                return from.NodeType == PlatformNodeType.RightEdge;
            if (toSegment.MaxX < fromSegment.MinX - horizontalTolerance)
                return from.NodeType == PlatformNodeType.LeftEdge;

            return from.NodeType switch
            {
                PlatformNodeType.LeftEdge => true,
                PlatformNodeType.RightEdge => true,
                _ => false
            };
        }

        private bool IsApproachSideLanding(PlatformNodeData from, PlatformNodeData to)
        {
            if (graphGenerator == null ||
                to.SurfaceGroupId < 0 ||
                !graphGenerator.TryGetSurfaceSegment(to.SurfaceGroupId, out PlatformSurfaceSegment segment))
            {
                return false;
            }

            float approachTolerance = Mathf.Max(0.05f, graphGenerator.Config.EdgeInset);
            float midpoint = (segment.MinX + segment.MaxX) * 0.5f;
            if (from.Position.x <= segment.MinX + approachTolerance)
                return to.Position.x <= midpoint + 0.001f;
            if (from.Position.x >= segment.MaxX - approachTolerance)
                return to.Position.x >= midpoint - 0.001f;

            if (from.NodeType == PlatformNodeType.LeftEdge)
                return to.Position.x <= midpoint + 0.001f;
            if (from.NodeType == PlatformNodeType.RightEdge)
                return to.Position.x >= midpoint - 0.001f;

            return false;
        }

        private void ResetLandingClearanceState()
        {
            landingClearanceOverlapResults.Clear();
            landingSegmentsByCollider.Clear();
            landingClearanceContactFilter = default;
        }

        private void PrepareLandingClearanceQueries(LayerMask blockerMask)
        {
            landingClearanceContactFilter = default;
            landingClearanceContactFilter.NoFilter();
            landingClearanceContactFilter.SetLayerMask(blockerMask);
            landingClearanceContactFilter.useTriggers = Physics2D.queriesHitTriggers;

            if (graphGenerator?.SurfaceSegments == null)
                return;

            for (int i = 0; i < graphGenerator.SurfaceSegments.Count; i++)
            {
                PlatformSurfaceSegment segment = graphGenerator.SurfaceSegments[i];
                if (segment == null || segment.Collider == null)
                    continue;

                if (!landingSegmentsByCollider.TryGetValue(
                        segment.Collider,
                        out List<PlatformSurfaceSegment> segments))
                {
                    segments = new List<PlatformSurfaceSegment>();
                    landingSegmentsByCollider.Add(segment.Collider, segments);
                }

                segments.Add(segment);
            }
        }

        private HashSet<int> BuildSafeLandingNodeIds(List<PlatformNodeData> nodes)
        {
            var leftmost = new Dictionary<int, PlatformNodeData>();
            var rightmost = new Dictionary<int, PlatformNodeData>();
            var result = new HashSet<int>();
            for (int i = 0; i < nodes.Count; i++)
            {
                PlatformNodeData node = nodes[i];
                if (node.IsTransitionAnchor ||
                    node.SurfaceGroupId < 0)
                {
                    continue;
                }

                if (node.NodeType == PlatformNodeType.LeftEdge ||
                    node.NodeType == PlatformNodeType.RightEdge)
                {
                    if (IsBodySafeLandingNode(node))
                        result.Add(node.NodeId);
                    continue;
                }

                if (node.NodeType != PlatformNodeType.Surface)
                    continue;

                if (!IsBodySafeLandingNode(node))
                    continue;

                if (!leftmost.TryGetValue(node.SurfaceGroupId, out PlatformNodeData left) ||
                    node.Position.x < left.Position.x)
                {
                    leftmost[node.SurfaceGroupId] = node;
                }

                if (!rightmost.TryGetValue(node.SurfaceGroupId, out PlatformNodeData right) ||
                    node.Position.x > right.Position.x)
                {
                    rightmost[node.SurfaceGroupId] = node;
                }
            }

            foreach (PlatformNodeData node in leftmost.Values)
                result.Add(node.NodeId);
            foreach (PlatformNodeData node in rightmost.Values)
                result.Add(node.NodeId);
            return result;
        }

        private bool IsBodySafeLandingNode(PlatformNodeData node)
        {
            return graphGenerator != null &&
                   node.SurfaceGroupId >= 0 &&
                   graphGenerator.TryGetSurfaceSegment(node.SurfaceGroupId, out PlatformSurfaceSegment segment) &&
                   HasSafeLandingCenter(node.Position.x, segment) &&
                   HasLandingHeadClearance(node.Position.x, segment);
        }

        /// <summary>
        /// 构建平台边缘节点缓存（按高度分组，支持 Tilemap Composite Collider）
        /// </summary>
        private Dictionary<int, List<PlatformNodeData>> BuildPlatformEdgeCacheByHeight(List<PlatformNodeData> nodes)
        {
            var cache = new Dictionary<int, List<PlatformNodeData>>();

            foreach (var node in nodes)
            {
                if (node.NodeType != PlatformNodeType.LeftEdge && node.NodeType != PlatformNodeType.RightEdge)
                    continue;

                // 使用 Y 坐标作为平台分组键（0.5 精度）
                int heightKey = Mathf.RoundToInt(node.Position.y * 2);

                if (!cache.ContainsKey(heightKey))
                {
                    cache[heightKey] = new List<PlatformNodeData>();
                }
                cache[heightKey].Add(node);
            }

            return cache;
        }

        /// <summary>
        /// 查找指定高度平台上距离起点最近的边缘节点
        /// </summary>
        private PlatformNodeData? FindNearestEdgeByHeight(
            PlatformNodeData fromNode,
            int targetHeightKey,
            Dictionary<int, List<PlatformNodeData>> edgeCache)
        {
            if (!edgeCache.TryGetValue(targetHeightKey, out var edges) || edges.Count == 0)
                return null;

            PlatformNodeData? nearest = null;
            float minDist = float.MaxValue;

            foreach (var edge in edges)
            {
                float dist = Vector2.Distance(fromNode.Position, edge.Position);
                if (dist < minDist)
                {
                    minDist = dist;
                    nearest = edge;
                }
            }

            return nearest;
        }
    }
}
