using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    public partial class Platform2DPathfinder
    {
        private PlatformNodeData? ResolveStartNode(Vector3 startPosition)
        {
            if (graphGenerator == null)
                return null;

            var startPlatform = DetectPlatformBelow(startPosition);
            if (startPlatform != null)
            {
                var surfaceNode = graphGenerator.FindNearestNodeOnPlatform(
                    startPosition,
                    startPlatform,
                    config.MaxNodeSearchRadius);
                if (surfaceNode.HasValue)
                    return surfaceNode;
            }

            return graphGenerator.FindNearestNode(startPosition, config.MaxNodeSearchRadius);
        }

        /// <summary>
        /// 尝试创建同平台快速路径（直接行走，跳过 A*）
        /// </summary>
        private Platform2DPath TryCreateSamePlatformPath(Vector3 start, Vector3 end)
        {
            // 检测起点和终点脚下的平台
            var startPlatform = DetectPlatformBelow(start);
            var endPlatform = DetectPlatformBelow(end);

            if (startPlatform == null || endPlatform == null)
            {
                return null;
            }

            var startNode = graphGenerator.FindNearestNodeOnPlatform(start, startPlatform, config.MaxNodeSearchRadius);
            var endNode = graphGenerator.FindNearestNodeOnPlatform(end, endPlatform, config.MaxNodeSearchRadius);
            if (!startNode.HasValue ||
                !endNode.HasValue ||
                startNode.Value.SurfaceGroupId < 0 ||
                startNode.Value.SurfaceGroupId != endNode.Value.SurfaceGroupId)
            {
                return null;
            }

            // 检查高度差是否在允许范围内
            float heightDiff = Mathf.Abs(start.y - end.y);
            if (heightDiff > config.SamePlatformMaxHeightDiff)
            {
                return null;
            }

            // 检查中间是否有间隙（简单的射线检测）
            if (!CanWalkDirectly(start, end))
            {
                return null;
            }

            // 创建直接行走指令
            float deltaX = end.x - start.x;
            int facing = deltaX > 0.1f ? 1 : (deltaX < -0.1f ? -1 : 0);

            var commands = new List<MoveCommand>
            {
                MoveCommand.Walk(end, Vector2.Distance(start, end) / config.WalkSpeed, facing)
            };

            return new Platform2DPath(start, end, commands);
        }

        /// <summary>
        /// 检测位置下方的平台
        /// </summary>
        private Collider2D DetectPlatformBelow(Vector3 position)
        {
            // 射线长度需要足够长，覆盖角色可能站立的高度范围
            var hit = Physics2D.Raycast(
                position + Vector3.up * 0.1f,
                Vector2.down,
                config.MaxNodeSearchRadius,  // 使用节点搜索半径，确保能检测到脚下平台
                graphGenerator.Config.AllPlatformLayers
            );
            return hit.collider;
        }

        /// <summary>
        /// 检查是否可以直接行走到目标
        /// </summary>
        private bool CanWalkDirectly(Vector3 start, Vector3 end)
        {
            float distance = Vector2.Distance(start, end);
            int checkCount = Mathf.CeilToInt(distance / 0.5f);

            for (int i = 0; i <= checkCount; i++)
            {
                float t = (float)i / checkCount;
                Vector2 checkPos = Vector2.Lerp(start, end, t);

                // 向下检测地面
                var hit = Physics2D.Raycast(
                    checkPos + Vector2.up * 0.5f,
                    Vector2.down,
                    1f,
                    graphGenerator.Config.AllPlatformLayers
                );

                if (hit.collider == null)
                {
                    return false; // 有间隙
                }
            }

            return true;
        }

        /// <summary>
        /// 尝试创建部分路径（起点或终点找不到节点时的回退）
        /// </summary>
        private Platform2DPath TryCreatePartialPath(Vector3 start, Vector3 end,
            PlatformNodeData? startNode, PlatformNodeData? endNode)
        {
            PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.PartialFallbackAttempts);

            // 如果只是终点找不到节点，走到最近的可达位置
            if (startNode.HasValue && !endNode.HasValue)
            {
                // 找到离终点最近的节点作为临时目标
                var nearestToEnd = graphGenerator.FindNearestNode(end, float.MaxValue);
                if (nearestToEnd.HasValue)
                {
                    var path = FindPath(startNode.Value, nearestToEnd.Value, start, nearestToEnd.Value.Position);
                    return IsPathCloseEnoughToTarget(path, end)
                        ? path
                        : ToPartialPath(path);
                }
            }

            return null;
        }

        /// <summary>
        /// 尝试找到部分路径（A* 失败时的回退）
        /// </summary>
        private Platform2DPath TryFindPartialPath(PlatformNodeData startNode, PlatformNodeData endNode,
            Vector3 actualStart, Vector3 actualEnd)
        {
            PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.PartialFallbackAttempts);

            // 找到离终点最近的可达节点
            var closestReachable = FindClosestReachableNode(startNode, endNode);

            if (closestReachable.HasValue && closestReachable.Value.NodeId != startNode.NodeId)
            {
                var path = FindPath(startNode, closestReachable.Value, actualStart, closestReachable.Value.Position);
                return IsPathCloseEnoughToTarget(path, actualEnd)
                    ? path
                    : ToPartialPath(path);
            }

            return null;
        }

        private bool IsPathCloseEnoughToTarget(Platform2DPath path, Vector3 actualEnd)
        {
            if (path == null || path.Status != PathStatus.Valid)
                return false;

            float horizontalDistance = Mathf.Abs(path.EndPosition.x - actualEnd.x);
            float verticalDistance = Mathf.Abs(path.EndPosition.y - actualEnd.y);
            float verticalTargetTolerance = config.ArriveDistance + config.WalkCommandVerticalTolerance;
            return horizontalDistance <= config.ArriveDistance &&
                   verticalDistance <= verticalTargetTolerance;
        }

        private static Platform2DPath ToPartialPath(Platform2DPath path)
        {
            if (path == null || path.Status != PathStatus.Valid)
                return path;

            return Platform2DPath.Partial(path.StartPosition, path.EndPosition, path.Commands);
        }

        private bool IsBadElevatedPartialPath(Platform2DPath path, Vector3 actualStart, Vector3 actualEnd)
        {
            if (path == null || path.Commands == null || path.Commands.Count == 0)
                return false;

            if (actualEnd.y <= actualStart.y + config.SamePlatformMaxHeightDiff)
                return false;

            bool hasJump = false;
            foreach (var command in path.Commands)
            {
                if (command.CommandType == MoveCommandType.Jump)
                {
                    hasJump = true;
                    break;
                }
            }

            if (hasJump)
                return false;

            var finalTarget = path.Commands[path.Commands.Count - 1].Target;
            return finalTarget.y < actualEnd.y - config.SamePlatformMaxHeightDiff;
        }

        private Platform2DPath FindBestPathToTarget(
            PlatformNodeData startNode,
            PlatformNodeData nearestEndNode,
            Vector3 actualStart,
            Vector3 actualEnd)
        {
            Platform2DPath bestPath = null;
            float bestScore = float.MaxValue;
            var candidates = BuildTargetNodeCandidates(nearestEndNode, actualEnd);

            foreach (var candidate in candidates)
            {
                var path = FindPath(startNode, candidate, actualStart, actualEnd);
                if (path.Status != PathStatus.Valid)
                    continue;

                if (IsInvalidElevatedPath(path, actualStart, actualEnd))
                    continue;

                if (!ValidatePathCommands(path, out _))
                    continue;

                float score = ScoreTargetPath(path, actualEnd);
                if (score < bestScore)
                {
                    bestPath = path;
                    bestScore = score;
                }
            }

            PlatformPathfindingDiagnostics.Add(
                PlatformPathfindingCounterKind.CandidateTargetsEvaluated,
                candidates.Count);
            return bestPath ?? Platform2DPath.NotFound(actualStart, actualEnd);
        }

        private List<PlatformNodeData> BuildTargetNodeCandidates(
            PlatformNodeData nearestEndNode,
            Vector3 actualEnd)
        {
            var candidates = new List<PlatformNodeData> { nearestEndNode };
            var seen = new HashSet<int> { nearestEndNode.NodeId };

            int targetSurfaceGroupId = nearestEndNode.SurfaceGroupId;
            if (targetSurfaceGroupId < 0)
                return candidates;

            foreach (var node in graphGenerator.Nodes)
            {
                if (node.SurfaceGroupId != targetSurfaceGroupId || seen.Contains(node.NodeId))
                    continue;

                bool isEdge = node.NodeType == PlatformNodeType.LeftEdge ||
                              node.NodeType == PlatformNodeType.RightEdge;
                if (!isEdge)
                    continue;

                candidates.Add(node);
                seen.Add(node.NodeId);
            }

            candidates.Sort((a, b) =>
            {
                int heightCompare = Mathf.Abs(a.Position.y - actualEnd.y)
                    .CompareTo(Mathf.Abs(b.Position.y - actualEnd.y));
                if (heightCompare != 0)
                    return heightCompare;

                return Vector2.Distance(a.Position, actualEnd)
                    .CompareTo(Vector2.Distance(b.Position, actualEnd));
            });

            return candidates;
        }

        private float ScoreTargetPath(Platform2DPath path, Vector3 actualEnd)
        {
            float score = path.TotalDuration;
            bool hasTraversal = false;
            bool hasJump = false;
            bool hasDownwardTraversal = false;

            foreach (var command in path.Commands)
            {
                if (command.CommandType == MoveCommandType.Jump)
                {
                    hasJump = true;
                    hasTraversal = true;
                }
                else if (command.CommandType == MoveCommandType.Fall ||
                         command.CommandType == MoveCommandType.DropDown)
                {
                    hasTraversal = true;
                    hasDownwardTraversal = true;
                }
            }

            if (!hasTraversal && actualEnd.y > path.StartPosition.y + config.SamePlatformMaxHeightDiff)
                score += 1000f;

            if (hasDownwardTraversal && actualEnd.y > path.StartPosition.y + config.SamePlatformMaxHeightDiff)
                score += hasJump ? 25f : 2000f;

            if (path.Commands.Count > 0)
                score += Vector2.Distance(path.Commands[path.Commands.Count - 1].Target, actualEnd);

            return score;
        }

        private bool IsInvalidElevatedPath(Platform2DPath path, Vector3 actualStart, Vector3 actualEnd)
        {
            if (path == null || path.Commands == null || path.Commands.Count == 0)
                return false;

            if (actualEnd.y <= actualStart.y + config.SamePlatformMaxHeightDiff)
                return false;

            // A complete route may climb above an elevated target and descend
            // onto it. Traversal ordering is not evidence of an invalid endpoint;
            // command and partial-endpoint validation remain responsible for that.
            foreach (var command in path.Commands)
                if (command.CommandType == MoveCommandType.Jump) return false;
            return true;
        }

        /// <summary>
        /// 找到从起点可达的、离终点最近的节点
        /// </summary>
        private PlatformNodeData? FindClosestReachableNode(PlatformNodeData startNode, PlatformNodeData endNode)
        {
            PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.ReachableFallbackAttempts);
            var nodes = graphGenerator.Nodes;

            // 使用 BFS 找到所有可达节点
            var reachable = new HashSet<int>();
            var queue = new Queue<int>();
            queue.Enqueue(startNode.NodeId);
            reachable.Add(startNode.NodeId);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                var links = graphGenerator.GetOutgoingLinks(current);

                foreach (var link in links)
                {
                    if (!reachable.Contains(link.ToNodeId))
                    {
                        reachable.Add(link.ToNodeId);
                        queue.Enqueue(link.ToNodeId);
                    }
                }
            }

            // 在可达节点中找到离终点最近的
            PlatformNodeData? closest = null;
            float closestDist = float.MaxValue;

            foreach (int nodeId in reachable)
            {
                var node = graphGenerator.GetNode(nodeId);
                if (!node.HasValue) continue;

                float dist = Vector2.Distance(node.Value.Position, endNode.Position);
                if (dist < closestDist)
                {
                    closestDist = dist;
                    closest = node;
                }
            }

            return closest;
        }

        /// <summary>
        /// 验证当前路径是否仍然有效
        /// </summary>
        /// <param name="currentPosition">当前位置</param>
        /// <param name="targetPosition">目标位置（可能已移动）</param>
        /// <returns>验证结果</returns>
        public PathValidationResult ValidatePath(Vector3 currentPosition, Vector3 targetPosition)
        {
            if (CurrentPath == null || CurrentPath.Status != PathStatus.Valid)
            {
                return PathValidationResult.NoPath;
            }

            // 检查路径是否过期
            if (CurrentPath.IsExpired(config.PathExpireTime))
            {
                return PathValidationResult.Expired;
            }

            // 检查目标是否移动过远
            float targetMoveDist = Vector2.Distance(CurrentPath.EndPosition, targetPosition);
            if (targetMoveDist > config.TargetMoveThreshold)
            {
                return PathValidationResult.TargetMoved;
            }

            // 检查是否偏离路径
            var currentCmd = CurrentPath.GetCurrentCommand();
            if (currentCmd.HasValue)
            {
                var command = currentCmd.Value;
                bool deviated = command.CommandType switch
                {
                    MoveCommandType.Walk => Vector2.Distance(currentPosition, command.Target) > config.PathDeviationThreshold,
                    MoveCommandType.Jump => Mathf.Abs(currentPosition.x - command.Target.x) > config.PathDeviationThreshold,
                    MoveCommandType.Fall => Mathf.Abs(currentPosition.x - command.Target.x) > config.PathDeviationThreshold,
                    MoveCommandType.DropDown => Mathf.Abs(currentPosition.x - command.Target.x) > config.PathDeviationThreshold,
                    _ => false
                };

                if (deviated)
                {
                    return PathValidationResult.Deviated;
                }
            }

            return PathValidationResult.Valid;
        }

        /// <summary>
        /// 自动验证并在需要时重新寻路
        /// </summary>
        /// <param name="currentPosition">当前位置</param>
        /// <param name="targetPosition">目标位置</param>
        /// <returns>如果重新寻路返回 true</returns>
        public bool TryAutoRevalidate(Vector3 currentPosition, Vector3 targetPosition)
        {
            if (!config.AutoValidatePath) return false;

            var result = ValidatePath(currentPosition, targetPosition);

            if (result != PathValidationResult.Valid && result != PathValidationResult.NoPath)
            {
                return RequestPath(currentPosition, targetPosition, forceRequest: true);
            }

            return false;
        }

        /// <summary>
        /// 获取当前移动指令
        /// </summary>
        public MoveCommand? GetCurrentCommand()
        {
            if (CurrentPath == null || CurrentPath.Status != PathStatus.Valid)
            {
                return null;
            }

            return CurrentPath.GetCurrentCommand();
        }

        /// <summary>
        /// 完成当前指令，前进到下一个
        /// </summary>
        public bool AdvanceToNextCommand()
        {
            if (CurrentPath == null) return false;
            return CurrentPath.AdvanceToNext();
        }

        /// <summary>
        /// 检查当前指令是否完成
        /// </summary>
        /// <param name="currentPosition">当前位置</param>
        /// <param name="isGrounded">是否在地面</param>
        /// <returns>是否完成</returns>
        public bool IsCurrentCommandComplete(Vector3 currentPosition, bool isGrounded)
        {
            var cmd = GetCurrentCommand();
            if (!cmd.HasValue) return true;

            var command = cmd.Value;

            switch (command.CommandType)
            {
                case MoveCommandType.Walk:
                    float horizontalDelta = command.Target.x - currentPosition.x;
                    float arriveDistance = IsNextCommandTraversal()
                        ? Mathf.Min(config.WalkCommandArriveDistance, config.TraversalApproachArriveDistance)
                        : config.WalkCommandArriveDistance;
                    bool reachedOrPassedTarget =
                        Mathf.Abs(horizontalDelta) < Mathf.Max(0f, arriveDistance) ||
                        (command.FacingDirection > 0 && horizontalDelta < 0f) ||
                        (command.FacingDirection < 0 && horizontalDelta > 0f);
                    if (!reachedOrPassedTarget)
                        return false;

                    float verticalDelta = currentPosition.y - command.Target.y;
                    if (Mathf.Abs(verticalDelta) <= config.WalkCommandVerticalTolerance)
                        return true;

                    // Non-terminal lower walk nodes may be crossed while the actor is still airborne or climbing.
                    // The final walk command, however, represents the resolved destination plane and must not complete
                    // until the actor is actually on that plane.
                    return !IsCurrentCommandTerminal() && verticalDelta > config.WalkCommandVerticalTolerance;

                case MoveCommandType.Jump:
                    if (!isGrounded) return false;
                    if (currentPosition.y < command.Target.y - config.WalkCommandVerticalTolerance)
                        return false;
                    return Mathf.Abs(currentPosition.x - command.Target.x) < config.ArriveDistance * 2f;

                case MoveCommandType.Fall:
                case MoveCommandType.DropDown:
                    // 跳跃/下落：落地且接近目标位置
                    if (!isGrounded) return false;
                    return Vector2.Distance(currentPosition, command.Target) < config.ArriveDistance * 2f;

                default:
                    return true;
            }
        }

        private bool IsCurrentCommandTerminal()
        {
            return CurrentPath == null ||
                   CurrentPath.Commands == null ||
                   CurrentPath.CurrentIndex >= CurrentPath.Commands.Count - 1;
        }

        private bool IsNextCommandTraversal()
        {
            if (CurrentPath?.Commands == null)
                return false;

            int nextIndex = CurrentPath.CurrentIndex + 1;
            if (nextIndex < 0 || nextIndex >= CurrentPath.Commands.Count)
                return false;

            MoveCommandType nextType = CurrentPath.Commands[nextIndex].CommandType;
            return nextType == MoveCommandType.Jump ||
                   nextType == MoveCommandType.Fall ||
                   nextType == MoveCommandType.DropDown;
        }

        /// <summary>
        /// 清除当前路径
        /// </summary>
        public void ClearPath()
        {
            CancelPendingPathQuery();
            CurrentPath = null;
        }

        /// <summary>
        /// 获取当前寻路诊断快照。
        /// </summary>
        public PlatformNavigationSnapshot GetSnapshot()
        {
            int currentSegmentId = ResolveSurfaceSegmentId(transform.position);
            int targetSegmentId = CurrentPath != null
                ? ResolveSurfaceSegmentId(CurrentPath.EndPosition)
                : -1;
            float routeCost = CurrentPath != null ? CalculateRouteCost(CurrentPath).Total : 0f;

            return new PlatformNavigationSnapshot(
                graphGenerator != null,
                graphGenerator != null && graphGenerator.IsGenerated,
                graphGenerator != null ? graphGenerator.Nodes.Count : 0,
                graphGenerator != null ? graphGenerator.Links.Count : 0,
                HasValidPath,
                CurrentPath != null && CurrentPath.Commands != null ? CurrentPath.Commands.Count : 0,
                CurrentPath != null ? CurrentPath.CurrentIndex : -1,
                LastFailureReason,
                CurrentPath != null ? CurrentPath.CompletionKind : PlatformPathCompletionKind.Failed,
                BuildCommandDebug(CurrentPath),
                graphGenerator != null ? graphGenerator.SurfaceSegments.Count : 0,
                graphGenerator != null ? graphGenerator.BuildSurfaceSegmentDebug() : "none",
                routeCost,
                currentSegmentId,
                targetSegmentId,
                CurrentPath != null && CurrentPath.CommandsValidated);
        }

        private int ResolveSurfaceSegmentId(Vector3 position)
        {
            if (graphGenerator == null)
                return -1;

            return graphGenerator.TryFindSurfaceSegmentAt(position, config.WalkCommandVerticalTolerance, out var segment)
                ? segment.Id
                : -1;
        }

        private string BuildCommandDebug(Platform2DPath path)
        {
            if (path?.Commands == null || path.Commands.Count == 0)
                return "none";

            var parts = new List<string>(path.Commands.Count);
            for (int i = 0; i < path.Commands.Count; i++)
            {
                var command = path.Commands[i];
                int groupId = ResolveCommandTargetSurfaceGroup(command);
                string currentMarker = i == path.CurrentIndex ? "*" : "";
                parts.Add($"{currentMarker}{i}:{command.CommandType}@{command.Target:F2}/face={command.FacingDirection}/group={groupId}");
            }

            return string.Join(" -> ", parts);
        }

        private int ResolveCommandTargetSurfaceGroup(MoveCommand command)
        {
            if (graphGenerator == null)
                return -1;

            var node = graphGenerator.FindNearestNode(command.Target, config.MaxNodeSearchRadius);
            return node.HasValue ? node.Value.SurfaceGroupId : -1;
        }
    }
}
