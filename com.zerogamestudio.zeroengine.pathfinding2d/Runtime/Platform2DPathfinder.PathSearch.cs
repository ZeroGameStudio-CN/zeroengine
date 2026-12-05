using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    public partial class Platform2DPathfinder
    {
        /// <summary>
        /// A* 寻路实现
        /// </summary>
        private Platform2DPath FindPath(PlatformNodeData startNode, PlatformNodeData endNode, Vector3 actualStart, Vector3 actualEnd)
        {
            bool captureDiagnostics = PlatformPathfindingDiagnostics.IsCapturing;
            if (captureDiagnostics)
                PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.FindPathCalls);

            long expandedNodes = captureDiagnostics ? 0 : -1;
            long openSetPeak = captureDiagnostics ? 1 : 0;
            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.FindPath))
            {
                try
                {
                    return FindPathCore(
                        startNode,
                        endNode,
                        actualStart,
                        actualEnd,
                        captureDiagnostics,
                        ref expandedNodes,
                        ref openSetPeak);
                }
                finally
                {
                    if (captureDiagnostics)
                    {
                        PlatformPathfindingDiagnostics.Add(
                            PlatformPathfindingCounterKind.ExpandedNodes,
                            expandedNodes);
                        PlatformPathfindingDiagnostics.RecordMaximum(
                            PlatformPathfindingCounterKind.OpenSetPeak,
                            openSetPeak);
                    }
                }
            }
        }

        private Platform2DPath FindPathCore(
            PlatformNodeData startNode,
            PlatformNodeData endNode,
            Vector3 actualStart,
            Vector3 actualEnd,
            bool captureDiagnostics,
            ref long expandedNodes,
            ref long openSetPeak)
        {
            var nodes = graphGenerator.Nodes;
            var nodeCount = nodes.Count;
            bool targetIsElevated = actualEnd.y > startNode.Position.y + config.WalkCommandVerticalTolerance;

            // 初始化寻路数据
            var gScore = new Dictionary<int, float>();
            var fScore = new Dictionary<int, float>();
            var cameFrom = new Dictionary<int, int>();
            var cameFromLink = new Dictionary<int, PlatformLinkData>();

            var openSet = new List<int>();
            var closedSet = new HashSet<int>();

            // 初始化起点
            gScore[startNode.NodeId] = 0;
            fScore[startNode.NodeId] = Heuristic(startNode.Position, endNode.Position);
            openSet.Add(startNode.NodeId);

            while (openSet.Count > 0)
            {
                // 找到 fScore 最小的节点
                int current = GetLowestFScore(openSet, fScore);

                // 到达终点
                if (current == endNode.NodeId)
                {
                    if (captureDiagnostics)
                        expandedNodes = closedSet.Count + 1;
                    return ReconstructPath(cameFrom, cameFromLink, current, actualStart, actualEnd);
                }

                openSet.Remove(current);
                closedSet.Add(current);

                // 遍历所有出边
                var outgoingLinks = graphGenerator.GetOutgoingLinks(current);

                foreach (var link in outgoingLinks)
                {
                    if (closedSet.Contains(link.ToNodeId)) continue;

                    var toNode = graphGenerator.GetNode(link.ToNodeId);
                    if (!toNode.HasValue)
                        continue;

                    float tentativeG = gScore[current] + link.Cost +
                                       GetElevatedRouteLowNodePenalty(targetIsElevated, startNode.Position.y, toNode.Value);

                    if (!gScore.ContainsKey(link.ToNodeId) || tentativeG < gScore[link.ToNodeId])
                    {
                        cameFrom[link.ToNodeId] = current;
                        cameFromLink[link.ToNodeId] = link;
                        gScore[link.ToNodeId] = tentativeG;

                        fScore[link.ToNodeId] = tentativeG + Heuristic(toNode.Value.Position, endNode.Position);

                        if (!openSet.Contains(link.ToNodeId))
                        {
                            openSet.Add(link.ToNodeId);
                            if (captureDiagnostics && openSet.Count > openSetPeak)
                                openSetPeak = openSet.Count;
                        }
                    }
                }
            }

            // 找不到路径
            if (captureDiagnostics)
                expandedNodes = closedSet.Count;
            return Platform2DPath.NotFound(actualStart, actualEnd);
        }

        private float GetElevatedRouteLowNodePenalty(bool targetIsElevated, float startSurfaceY, PlatformNodeData toNode)
        {
            if (!targetIsElevated)
                return 0f;

            return toNode.Position.y < startSurfaceY - config.WalkCommandVerticalTolerance
                ? 1000f
                : 0f;
        }

        /// <summary>
        /// 启发式函数（曼哈顿距离 + 高度惩罚）
        /// </summary>
        private float Heuristic(Vector3 a, Vector3 b)
        {
            float dx = Mathf.Abs(a.x - b.x);
            float dy = Mathf.Abs(a.y - b.y);

            // 向上移动代价更高
            if (b.y > a.y)
            {
                dy *= 1.5f;
            }

            return dx + dy;
        }

        /// <summary>
        /// 获取 fScore 最小的节点
        /// </summary>
        private int GetLowestFScore(List<int> openSet, Dictionary<int, float> fScore)
        {
            int best = openSet[0];
            float bestScore = fScore.ContainsKey(best) ? fScore[best] : float.MaxValue;

            for (int i = 1; i < openSet.Count; i++)
            {
                int node = openSet[i];
                float score = fScore.ContainsKey(node) ? fScore[node] : float.MaxValue;

                if (score < bestScore)
                {
                    bestScore = score;
                    best = node;
                }
            }

            return best;
        }

        /// <summary>
        /// 重建路径并生成 MoveCommand
        /// </summary>
        private Platform2DPath ReconstructPath(
            Dictionary<int, int> cameFrom,
            Dictionary<int, PlatformLinkData> cameFromLink,
            int current,
            Vector3 actualStart,
            Vector3 actualEnd)
        {
            // Only the temporary route sequences are pooled. Each result retains its own commands.
            using var nodePathScope = ListPool<int>.Get(out var nodePath);
            using var linkPathScope = ListPool<PlatformLinkData>.Get(out var linkPath);

            // 回溯路径
            while (cameFrom.ContainsKey(current))
            {
                nodePath.Insert(0, current);
                if (cameFromLink.ContainsKey(current))
                {
                    linkPath.Insert(0, cameFromLink[current]);
                }
                current = cameFrom[current];
            }
            nodePath.Insert(0, current); // 添加起点

            // 转换为 MoveCommand
            var commands = new List<MoveCommand>();
            Vector3 commandStart = actualStart;
            Vector3 generatedEnd = actualStart;

            // 从实际起点走到第一个节点
            if (nodePath.Count > 0)
            {
                var firstNode = graphGenerator.GetNode(nodePath[0]);
                if (firstNode.HasValue)
                {
                    float dist = Vector2.Distance(actualStart, firstNode.Value.Position);
                    generatedEnd = firstNode.Value.Position;
                    bool firstLinkIsTraversal = linkPath.Count > 0 &&
                                                (linkPath[0].LinkType == PlatformLinkType.Jump ||
                                                 linkPath[0].LinkType == PlatformLinkType.Fall ||
                                                 linkPath[0].LinkType == PlatformLinkType.DropThrough);
                    float initialWalkArriveDistance = firstLinkIsTraversal
                        ? Mathf.Min(config.WalkCommandArriveDistance, config.TraversalApproachArriveDistance)
                        : config.WalkCommandArriveDistance;
                    if (dist > initialWalkArriveDistance &&
                        CanCreateWalkCommand(actualStart, firstNode.Value.Position) &&
                        !IsShortInitialBacktrack(actualStart, firstNode.Value.Position, dist, linkPath))
                    {
                        // 计算朝向：根据目标 X 与起点 X 的差值
                        float deltaX = firstNode.Value.Position.x - actualStart.x;
                        int facing = CalculateFacingDirection(deltaX);

                        commands.Add(MoveCommand.Walk(
                            firstNode.Value.Position,
                            dist / config.WalkSpeed,
                            facing
                        ));
                    }
                    else
                    {
                        commandStart = firstNode.Value.Position;
                    }
                }
            }

            // 处理路径中的每个链接
            Vector3 prevPosition = nodePath.Count > 0 ? graphGenerator.GetNode(nodePath[0])?.Position ?? actualStart : actualStart;

            foreach (var link in linkPath)
            {
                var fromNode = graphGenerator.GetNode(link.FromNodeId);
                var toNode = graphGenerator.GetNode(link.ToNodeId);
                if (!toNode.HasValue) continue;

                // 计算朝向：根据目标位置与前一个位置的 X 差值
                float deltaX = toNode.Value.Position.x - prevPosition.x;
                int facing = CalculateFacingDirection(deltaX);

                switch (link.LinkType)
                {
                    case PlatformLinkType.Walk:
                        if (!CanCreateWalkCommand(prevPosition, toNode.Value.Position))
                            return Platform2DPath.NotFound(actualStart, actualEnd);

                        commands.Add(MoveCommand.Walk(toNode.Value.Position, link.Duration, facing));
                        break;

                    case PlatformLinkType.Jump:
                        if (link.FacingDirectionOverride != 0)
                            facing = link.FacingDirectionOverride > 0 ? 1 : -1;

                        commands.Add(MoveCommand.Jump(
                            toNode.Value.Position,
                            link.JumpVelocityY,
                            link.JumpVelocityX,
                            link.Duration,
                            link.JumpTrajectory,  // 传递预计算的轨迹点用于可视化
                            facing,
                            link.HasWallContactAnchor,
                            link.WallContactX
                        ));
                        break;

                    case PlatformLinkType.Fall:
                        if (facing == 0 && fromNode.HasValue)
                            facing = ResolveEdgeExitFacing(fromNode.Value);
                        commands.Add(MoveCommand.Fall(toNode.Value.Position, link.Duration, facing));
                        break;

                    case PlatformLinkType.DropThrough:
                        if (facing == 0 && fromNode.HasValue)
                            facing = ResolveEdgeExitFacing(fromNode.Value);
                        commands.Add(MoveCommand.DropDown(
                            toNode.Value.Position,
                            toNode.Value.PlatformCollider,
                            link.Duration,
                            facing
                        ));
                        break;
                }

                prevPosition = toNode.Value.Position;
                generatedEnd = toNode.Value.Position;
            }

            // 从最后一个节点走到实际终点
            if (nodePath.Count > 0)
            {
                var lastNode = graphGenerator.GetNode(nodePath[nodePath.Count - 1]);
                if (lastNode.HasValue)
                {
                    float dist = Vector2.Distance(lastNode.Value.Position, actualEnd);
                    if (dist > config.WalkCommandArriveDistance && CanCreateWalkCommand(lastNode.Value.Position, actualEnd))
                    {
                        // 计算朝向
                        float deltaX = actualEnd.x - lastNode.Value.Position.x;
                        int facing = CalculateFacingDirection(deltaX);

                        commands.Add(MoveCommand.Walk(
                            actualEnd,
                            dist / config.WalkSpeed,
                            facing
                        ));
                        generatedEnd = actualEnd;
                    }
                }
            }

            return new Platform2DPath(commandStart, generatedEnd, commands);
        }

        private bool IsShortInitialBacktrack(
            Vector3 actualStart,
            Vector3 firstNodePosition,
            float distanceToFirstNode,
            List<PlatformLinkData> linkPath)
        {
            if (distanceToFirstNode > config.ArriveDistance ||
                linkPath == null ||
                linkPath.Count == 0 ||
                graphGenerator == null)
            {
                return false;
            }

            var nextNode = graphGenerator.GetNode(linkPath[0].ToNodeId);
            if (!nextNode.HasValue)
                return false;

            const float directionEpsilon = 0.05f;
            float initialDx = firstNodePosition.x - actualStart.x;
            float routeDx = nextNode.Value.Position.x - firstNodePosition.x;

            return Mathf.Abs(initialDx) > directionEpsilon &&
                   Mathf.Abs(routeDx) > directionEpsilon &&
                   Mathf.Sign(initialDx) != Mathf.Sign(routeDx);
        }

        private int ResolveEdgeExitFacing(PlatformNodeData node)
        {
            if (node.NodeType == PlatformNodeType.LeftEdge)
                return -1;
            if (node.NodeType == PlatformNodeType.RightEdge)
                return 1;
            return 0;
        }

        private bool CanCreateWalkCommand(Vector3 from, Vector3 to)
        {
            return Mathf.Abs(from.y - to.y) <= config.WalkCommandVerticalTolerance;
        }

        /// <summary>
        /// 根据 X 轴差值计算朝向
        /// </summary>
        /// <param name="deltaX">目标 X - 当前 X</param>
        /// <returns>-1=左, 0=保持, 1=右</returns>
        private int CalculateFacingDirection(float deltaX)
        {
            const float threshold = 0.1f;
            if (deltaX > threshold) return 1;   // 向右
            if (deltaX < -threshold) return -1; // 向左
            return 0; // 保持当前朝向
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            if (CurrentPath == null || CurrentPath.Status != PathStatus.Valid) return;

            // 绘制当前路径
            Gizmos.color = Color.magenta;

            for (int i = CurrentPath.CurrentIndex; i < CurrentPath.Commands.Count; i++)
            {
                var cmd = CurrentPath.Commands[i];

                // 绘制目标点
                switch (cmd.CommandType)
                {
                    case MoveCommandType.Walk:
                        Gizmos.color = Color.green;
                        break;
                    case MoveCommandType.Jump:
                        Gizmos.color = Color.yellow;
                        break;
                    case MoveCommandType.Fall:
                    case MoveCommandType.DropDown:
                        Gizmos.color = Color.blue;
                        break;
                }

                Gizmos.DrawWireSphere(cmd.Target, 0.3f);

                // 绘制连线
                if (i > CurrentPath.CurrentIndex)
                {
                    var prevCmd = CurrentPath.Commands[i - 1];
                    Gizmos.DrawLine(prevCmd.Target, cmd.Target);
                }
            }
        }
#endif
    }
}
