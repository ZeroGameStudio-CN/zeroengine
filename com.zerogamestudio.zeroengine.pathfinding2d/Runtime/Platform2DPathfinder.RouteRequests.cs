using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    public partial class Platform2DPathfinder
    {
        /// <summary>
        /// 请求新路径
        /// </summary>
        /// <param name="start">起点位置</param>
        /// <param name="end">终点位置</param>
        /// <param name="forceRequest">强制请求（忽略间隔限制）</param>
        /// <returns>是否成功发起请求</returns>
        public bool RequestPath(Vector3 start, Vector3 end, bool forceRequest = false)
        {
            return TryRequestPath(new PlatformPathRequest(start, end, forceRequest), out _);
        }

        /// <summary>
        /// 请求新路径，并返回可诊断的结果。
        /// </summary>
        public bool TryRequestPath(PlatformPathRequest request, out PlatformPathResult result)
        {
            PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.RequestSubmitted);
            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.PathRequest))
            {
                bool success = TryCreatePathResult(request, mutateCurrentPath: true, out result);
                PlatformPathfindingDiagnostics.RecordPathResult(result);
                return success;
            }
        }

        public bool TryEvaluateRoute(PlatformRouteQuery query, out PlatformRouteQueryResult result)
        {
            PlatformPathfindingDiagnostics.Increment(PlatformPathfindingCounterKind.RequestSubmitted);
            using (PlatformPathfindingDiagnostics.Measure(PlatformPathfindingMetricKind.RouteEvaluation))
            {
                var request = new PlatformPathRequest(
                    query.StartPosition,
                    query.TargetPosition,
                    forceRequest: true,
                    projectTargetToGround: query.ProjectTargetToGround,
                    allowPartialPathOverride: query.AllowPartialPath);

                bool success = TryCreatePathResult(request, mutateCurrentPath: false, out var pathResult);
                PlatformPathfindingDiagnostics.RecordPathResult(pathResult);
                if (!success || !pathResult.Success || pathResult.Path == null)
                {
                    result = PlatformRouteQueryResult.Failed(
                        pathResult.FailureReason,
                        pathResult.ResolvedTarget,
                        BuildRouteDebugSummary(pathResult, PlatformRouteCost.Unreachable));
                    return false;
                }

                var cost = CalculateRouteCost(pathResult.Path);
                result = new PlatformRouteQueryResult(
                    true,
                    pathResult.CompletionKind,
                    pathResult.FailureReason,
                    cost,
                    pathResult.ResolvedTarget,
                    pathResult.Path,
                    BuildRouteDebugSummary(pathResult, cost));
                return true;
            }
        }

        /// <summary>
        /// Evaluates compatible same-source routes through backend multi-target search without changing CurrentPath.
        /// Queries with different search-cost contexts are separated into independent backend groups.
        /// </summary>
        public PlatformRouteBatchSubmission SubmitRouteBatch(
            PlatformRouteBatchQuery batch,
            System.Action<PlatformRouteBatchResult> completed = null)
        {
            EnsureSearchBackend();
            long batchRevision = ++nextRouteBatchRevision;
            if (batch == null || batch.Count == 0)
                return PlatformRouteBatchSubmission.Rejected(CreateFailedRouteBatch(
                    batchRevision,
                    batch,
                    PlatformPathFailureReason.InvalidCommand,
                    "EmptyRouteBatch"));

            PlatformPathfindingDiagnostics.Add(
                PlatformPathfindingCounterKind.RequestSubmitted,
                batch.Count);

            PlatformSearchGraphSnapshot snapshot = graphGenerator != null
                ? graphGenerator.SearchSnapshot
                : null;
            if (graphGenerator == null || !graphGenerator.IsGenerated || snapshot == null)
            {
                return PlatformRouteBatchSubmission.Rejected(CreateFailedRouteBatch(
                    batchRevision,
                    batch,
                    graphGenerator == null
                        ? PlatformPathFailureReason.MissingGraphGenerator
                        : PlatformPathFailureReason.GraphNotGenerated,
                    "RouteBatchGraphUnavailable"));
            }

            PlatformRouteQuery firstQuery = batch.GetQuery(0);
            PlatformNodeData? startNode = ResolveStartNode(firstQuery.StartPosition);
            if (!startNode.HasValue)
            {
                return PlatformRouteBatchSubmission.Immediate(CreateFailedRouteBatch(
                    batchRevision,
                    batch,
                    PlatformPathFailureReason.StartNodeNotFound,
                    "RouteBatchStartNodeNotFound"));
            }

            var routeResults = new PlatformRouteQueryResult[batch.Count];
            var resultAssigned = new bool[batch.Count];
            var groups = new Dictionary<RouteBatchGroupKey, RouteBatchGroup>();
            for (int queryIndex = 0; queryIndex < batch.Count; queryIndex++)
            {
                PlatformRouteQuery query = batch.GetQuery(queryIndex);
                if (Vector2.Distance(query.StartPosition, firstQuery.StartPosition) > 0.001f)
                {
                    routeResults[queryIndex] = PlatformRouteQueryResult.Failed(
                        PlatformPathFailureReason.InvalidCommand,
                        query.TargetPosition,
                        "RouteBatchRequiresSameSource");
                    resultAssigned[queryIndex] = true;
                    continue;
                }

                Vector3 resolvedTarget = query.ProjectTargetToGround
                    ? PlatformTargetProjection.ProjectTargetToGround(
                        query.TargetPosition,
                        graphGenerator.Config.AllPlatformLayers,
                        1.5f)
                    : query.TargetPosition;

                if (Vector2.Distance(query.StartPosition, resolvedTarget) <= config.ArriveDistance)
                {
                    Platform2DPath arrived = Platform2DPath.Arrived(query.StartPosition, resolvedTarget);
                    ApplyRouteDiagnostics(arrived, commandsValidated: true);
                    PlatformPathResult arrivedPathResult = PlatformPathResult.Succeeded(
                        query.StartPosition,
                        query.TargetPosition,
                        resolvedTarget,
                        arrived,
                        null);
                    PlatformRouteCost arrivedCost = CalculateRouteCost(arrived);
                    routeResults[queryIndex] = new PlatformRouteQueryResult(
                        true,
                        arrived.CompletionKind,
                        PlatformPathFailureReason.None,
                        arrivedCost,
                        resolvedTarget,
                        arrived,
                        BuildRouteDebugSummary(arrivedPathResult, arrivedCost));
                    resultAssigned[queryIndex] = true;
                    continue;
                }

                Platform2DPath samePlatformPath = TryCreateSamePlatformPath(query.StartPosition, resolvedTarget);
                if (samePlatformPath != null)
                {
                    ApplyRouteDiagnostics(samePlatformPath, commandsValidated: true);
                    PlatformPathResult samePathResult = PlatformPathResult.Succeeded(
                        query.StartPosition,
                        query.TargetPosition,
                        resolvedTarget,
                        samePlatformPath,
                        samePlatformPath.GetCurrentCommand());
                    PlatformRouteCost sameCost = CalculateRouteCost(samePlatformPath);
                    routeResults[queryIndex] = new PlatformRouteQueryResult(
                        true,
                        samePlatformPath.CompletionKind,
                        PlatformPathFailureReason.None,
                        sameCost,
                        resolvedTarget,
                        samePlatformPath,
                        BuildRouteDebugSummary(samePathResult, sameCost));
                    resultAssigned[queryIndex] = true;
                    continue;
                }

                Collider2D endPlatform = DetectPlatformBelow(resolvedTarget);
                PlatformNodeData? endNode = graphGenerator.FindNearestNodeOnPlatform(
                    resolvedTarget,
                    endPlatform,
                    config.MaxNodeSearchRadius);
                if (!endNode.HasValue)
                {
                    routeResults[queryIndex] = PlatformRouteQueryResult.Failed(
                        PlatformPathFailureReason.EndNodeNotFound,
                        resolvedTarget,
                        "RouteBatchEndNodeNotFound");
                    resultAssigned[queryIndex] = true;
                    continue;
                }

                bool targetIsElevated = resolvedTarget.y >
                                        startNode.Value.Position.y + config.WalkCommandVerticalTolerance;
                var costContext = new PlatformPathSearchCostContext(
                    targetIsElevated,
                    startNode.Value.Position.y,
                    config.WalkCommandVerticalTolerance);
                var key = new RouteBatchGroupKey(costContext, query.AllowPartialPath);
                if (!groups.TryGetValue(key, out RouteBatchGroup group))
                {
                    group = new RouteBatchGroup(costContext, query.AllowPartialPath);
                    groups.Add(key, group);
                }

                List<PlatformNodeData> candidates = BuildTargetNodeCandidates(endNode.Value, resolvedTarget);
                int targetStart = group.TargetNodeIds.Count;
                for (int i = 0; i < candidates.Count; i++)
                    group.TargetNodeIds.Add(candidates[i].NodeId);
                group.Items.Add(new RouteBatchItem(
                    queryIndex,
                    query,
                    resolvedTarget,
                    targetStart,
                    candidates.Count));
            }

            if (groups.Count == 0)
            {
                return PlatformRouteBatchSubmission.Immediate(CreateRouteBatchResult(
                    batchRevision,
                    snapshot,
                    routeResults));
            }

            if (!searchBackend.IsGraphReady(snapshot.GraphIdentity, snapshot.GraphRevision))
            {
                PlatformSearchGraphPreparation preparation = searchBackend.PrepareGraph(snapshot);
                if (preparation.Kind != PlatformSearchGraphPreparationKind.Ready)
                {
                    return PlatformRouteBatchSubmission.Rejected(CreateFailedRouteBatch(
                        batchRevision,
                        batch,
                        PlatformPathFailureReason.BackendUnavailable,
                        "RouteBatchBackendUnavailable"));
                }
            }

            int pendingCount = 0;
            var childHandles = new List<PlatformPathSearchHandle>(groups.Count);
            PlatformPathSearchHandle aggregateHandle = null;
            foreach (RouteBatchGroup group in groups.Values)
            {
                RouteBatchGroup callbackGroup = group;
                var request = new PlatformSearchRequest(
                    batchRevision,
                    snapshot,
                    startNode.Value.NodeId,
                    group.TargetNodeIds.ToArray(),
                    group.CostContext,
                    group.AllowPartialPath);
                PlatformSearchSubmission submission = searchBackend.Submit(
                    request,
                    searchResult =>
                    {
                        ApplyRouteBatchGroupResult(
                            snapshot,
                            startNode.Value,
                            callbackGroup,
                            searchResult,
                            routeResults,
                            resultAssigned);
                        pendingCount--;
                        if (pendingCount == 0 && aggregateHandle != null && aggregateHandle.TryComplete())
                        {
                            completed?.Invoke(CreateRouteBatchResult(
                                batchRevision,
                                snapshot,
                                routeResults));
                        }
                    });

                if (submission.Kind == PlatformSearchSubmissionKind.Pending)
                {
                    pendingCount++;
                    childHandles.Add(submission.Handle);
                }
                else
                {
                    ApplyRouteBatchGroupResult(
                        snapshot,
                        startNode.Value,
                        group,
                        submission.ImmediateResult,
                        routeResults,
                        resultAssigned);
                }
            }

            if (pendingCount == 0)
            {
                return PlatformRouteBatchSubmission.Immediate(CreateRouteBatchResult(
                    batchRevision,
                    snapshot,
                    routeResults));
            }

            aggregateHandle = new PlatformPathSearchHandle(batchRevision);
            aggregateHandle.SetCancelAction(() =>
            {
                for (int i = 0; i < childHandles.Count; i++)
                    childHandles[i]?.Cancel();
            });
            return PlatformRouteBatchSubmission.Pending(aggregateHandle);
        }

        private bool TryCreatePathResult(PlatformPathRequest request, bool mutateCurrentPath, out PlatformPathResult result)
        {
            // 检查请求间隔
            if (mutateCurrentPath && !request.ForceRequest && Time.time - lastPathRequestTime < config.PathRequestInterval)
            {
                CommitPathState(CurrentPath, PlatformPathFailureReason.Throttled, mutateCurrentPath);
                result = PlatformPathResult.Failed(
                    PlatformPathFailureReason.Throttled,
                    request.Start,
                    request.Target,
                    request.Target,
                    CurrentPath,
                    requestStarted: false);
                return false;
            }

            // 检查图是否已生成
            if (graphGenerator == null)
            {
                CommitPathState(null, PlatformPathFailureReason.MissingGraphGenerator, mutateCurrentPath);
                result = PlatformPathResult.Failed(
                    PlatformPathFailureReason.MissingGraphGenerator,
                    request.Start,
                    request.Target,
                    request.Target,
                    requestStarted: false);
                return false;
            }

            if (!graphGenerator.IsGenerated)
            {
                var notFound = Platform2DPath.NotFound(request.Start, request.Target);
                CommitPathState(notFound, PlatformPathFailureReason.GraphNotGenerated, mutateCurrentPath);
                result = PlatformPathResult.Failed(
                    PlatformPathFailureReason.GraphNotGenerated,
                    request.Start,
                    request.Target,
                    request.Target,
                    notFound,
                    requestStarted: false);
                return false;
            }

            if (mutateCurrentPath)
                lastPathRequestTime = Time.time;

            var resolvedTarget = request.Target;
            if (request.ProjectTargetToGround)
            {
                resolvedTarget = PlatformTargetProjection.ProjectTargetToGround(
                    request.Target,
                    graphGenerator.Config.AllPlatformLayers,
                    request.ProjectionDistance);
            }

            // 检查是否已经到达目标
            if (Vector2.Distance(request.Start, resolvedTarget) <= config.ArriveDistance)
            {
                var arrived = Platform2DPath.Arrived(request.Start, resolvedTarget);
                ApplyRouteDiagnostics(arrived, commandsValidated: true);
                CommitPathState(arrived, PlatformPathFailureReason.None, mutateCurrentPath);
                result = PlatformPathResult.Succeeded(
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    arrived,
                    null);
                return true;
            }

            // 尝试同平台快速路径（跳过 A*）
            var samePlatformPath = TryCreateSamePlatformPath(request.Start, resolvedTarget);
            if (samePlatformPath != null)
            {
                ApplyRouteDiagnostics(samePlatformPath, commandsValidated: true);
                CommitPathState(samePlatformPath, PlatformPathFailureReason.None, mutateCurrentPath);
                result = PlatformPathResult.Succeeded(
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    samePlatformPath,
                    samePlatformPath.GetCurrentCommand());
                return true;
            }

            // 查找起点和终点节点
            // 优先选择脚下平台上的节点，避免错误选择头顶平台节点
            var endPlatform = DetectPlatformBelow(resolvedTarget);
            var startNode = ResolveStartNode(request.Start);
            var endNode = graphGenerator.FindNearestNodeOnPlatform(resolvedTarget, endPlatform, config.MaxNodeSearchRadius);

            if (!startNode.HasValue)
            {
                var notFound = Platform2DPath.NotFound(request.Start, resolvedTarget);
                CommitPathState(notFound, PlatformPathFailureReason.StartNodeNotFound, mutateCurrentPath);
                result = PlatformPathResult.Failed(
                    PlatformPathFailureReason.StartNodeNotFound,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    notFound);
                return false;
            }

            if (!endNode.HasValue)
            {
                if (request.ShouldAllowPartialPath(config.AllowPartialPath))
                {
                    var partialPath = TryCreatePartialPath(request.Start, resolvedTarget, startNode, endNode);
                    if (partialPath != null && !IsBadElevatedPartialPath(partialPath, request.Start, resolvedTarget))
                    {
                        ApplyRouteDiagnostics(partialPath, commandsValidated: true);
                        bool recoveredFullPath = partialPath.Status == PathStatus.Valid &&
                                                 partialPath.CompletionKind == PlatformPathCompletionKind.FullPath;
                        var recoveredFailureReason = recoveredFullPath
                            ? PlatformPathFailureReason.None
                            : PlatformPathFailureReason.PartialPath;
                        CommitPathState(partialPath, recoveredFailureReason, mutateCurrentPath);
                        result = recoveredFullPath
                            ? PlatformPathResult.Succeeded(
                                request.Start,
                                request.Target,
                                partialPath.EndPosition,
                                partialPath,
                                partialPath.GetCurrentCommand())
                            : PlatformPathResult.Partial(
                                recoveredFailureReason,
                                request.Start,
                                request.Target,
                                partialPath.EndPosition,
                                partialPath,
                                partialPath.GetCurrentCommand());
                        return recoveredFullPath;
                    }
                }

                var notFound = Platform2DPath.NotFound(request.Start, resolvedTarget);
                CommitPathState(notFound, PlatformPathFailureReason.EndNodeNotFound, mutateCurrentPath);
                result = PlatformPathResult.Failed(
                    PlatformPathFailureReason.EndNodeNotFound,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    notFound);
                return false;
            }

            // 执行 A* 寻路。对高处目标同时尝试目标平台边缘节点，避免锁到平台中点后只在下方顶头。
            var path = FindBestPathToTarget(startNode.Value, endNode.Value, request.Start, resolvedTarget);

            // 如果找不到路径，尝试回退策略
            if (path.Status == PathStatus.NotFound && request.ShouldAllowPartialPath(config.AllowPartialPath))
            {
                var partialPath = TryFindPartialPath(startNode.Value, endNode.Value, request.Start, resolvedTarget);
                if (partialPath != null && !IsBadElevatedPartialPath(partialPath, request.Start, resolvedTarget))
                {
                    path = partialPath;
                }
            }

            bool partial = path.Status == PathStatus.Valid &&
                           path.CompletionKind == PlatformPathCompletionKind.Partial;
            bool success = path.Status == PathStatus.Valid && !partial;

            bool commandsValidated = false;
            PlatformPathFailureReason failureReason = success
                ? PlatformPathFailureReason.None
                : partial
                    ? PlatformPathFailureReason.PartialPath
                : request.ShouldAllowPartialPath(config.AllowPartialPath)
                    ? PlatformPathFailureReason.PartialPathUnavailable
                    : PlatformPathFailureReason.PathNotFound;
            Platform2DPath invalidPath = null;
            if (success && !ValidatePathCommands(path, out failureReason))
            {
                invalidPath = path;
                path = Platform2DPath.NotFound(request.Start, resolvedTarget);
                success = false;
                partial = false;
            }
            else
            {
                commandsValidated = success || partial;
            }

            ApplyRouteDiagnostics(path, commandsValidated);
            CommitPathState(path, failureReason, mutateCurrentPath);
            var resultResolvedTarget = (success || partial) && path != null
                ? path.EndPosition
                : resolvedTarget;
            result = success
                ? PlatformPathResult.Succeeded(request.Start, request.Target, resultResolvedTarget, path, path.GetCurrentCommand())
                : partial
                    ? PlatformPathResult.Partial(failureReason, request.Start, request.Target, resultResolvedTarget, path, path.GetCurrentCommand())
                : PlatformPathResult.Failed(failureReason, request.Start, request.Target, resolvedTarget, invalidPath ?? path);
            return success;
        }

        private void CommitPathState(Platform2DPath path, PlatformPathFailureReason failureReason, bool mutateCurrentPath)
        {
            if (!mutateCurrentPath)
                return;

            CurrentPath = path;
            LastFailureReason = failureReason;
        }

        private PlatformRouteCost CalculateRouteCost(Platform2DPath path)
        {
            if (path == null || path.Commands == null)
                return PlatformRouteCost.Unreachable;

            float horizontal = 0f;
            float vertical = 0f;
            int jumps = 0;
            int falls = 0;
            int dropDowns = 0;
            Vector3 previous = path.StartPosition;

            foreach (var command in path.Commands)
            {
                Vector3 target = command.Target;
                horizontal += Mathf.Abs(target.x - previous.x);
                vertical += Mathf.Abs(target.y - previous.y);

                switch (command.CommandType)
                {
                    case MoveCommandType.Jump:
                        jumps++;
                        break;
                    case MoveCommandType.Fall:
                        falls++;
                        break;
                    case MoveCommandType.DropDown:
                        dropDowns++;
                        break;
                }

                previous = target;
            }

            float traversalPenalty = jumps * 3f + falls * 1.5f + dropDowns * 1.5f;
            float commandPenalty = path.Commands.Count * 0.05f;
            float total = horizontal + vertical * 0.75f + traversalPenalty + commandPenalty;
            return new PlatformRouteCost(
                total,
                horizontal,
                vertical,
                jumps,
                falls,
                dropDowns,
                path.Commands.Count);
        }

        private void ApplyRouteDiagnostics(Platform2DPath path, bool commandsValidated)
        {
            if (path == null)
                return;

            path.SetRouteDiagnostics(CalculateRouteCost(path), commandsValidated);
        }

        private string BuildRouteDebugSummary(PlatformPathResult result, PlatformRouteCost cost)
        {
            string commands = BuildCommandDebug(result.Path);
            return $"Success={result.Success}, Kind={result.CompletionKind}, Failure={result.FailureReason}, Resolved={result.ResolvedTarget:F2}, Cost={cost.Total:F2}, Commands={commands}";
        }

        private bool ValidatePathCommands(Platform2DPath path, out PlatformPathFailureReason failureReason)
        {
            if (path == null || path.Commands == null)
            {
                failureReason = PlatformPathFailureReason.InvalidCommand;
                return false;
            }

            Vector3 previous = path.StartPosition;
            foreach (var command in path.Commands)
            {
                switch (command.CommandType)
                {
                    case MoveCommandType.Walk:
                        if (!CanCreateWalkCommand(previous, command.Target))
                        {
                            failureReason = PlatformPathFailureReason.InvalidCommand;
                            return false;
                        }
                        break;
                    case MoveCommandType.Fall:
                        if (!IsFallCommandExecutable(previous, command.Target, allowOneWayInterior: false))
                        {
                            failureReason = PlatformPathFailureReason.InvalidCommand;
                            return false;
                        }
                        break;
                    case MoveCommandType.DropDown:
                        if (!IsFallCommandExecutable(previous, command.Target, allowOneWayInterior: true))
                        {
                            failureReason = PlatformPathFailureReason.InvalidCommand;
                            return false;
                        }
                        break;
                }

                previous = command.Target;
            }

            failureReason = PlatformPathFailureReason.None;
            return true;
        }

        private bool IsFallCommandExecutable(Vector3 from, Vector3 to, bool allowOneWayInterior)
        {
            if (graphGenerator == null ||
                !graphGenerator.TryFindSurfaceSegmentAt(from, config.WalkCommandVerticalTolerance, out var fromSegment))
            {
                return false;
            }

            if (to.y >= from.y - config.WalkCommandVerticalTolerance)
                return false;

            float edgeTolerance = Mathf.Max(config.ArriveDistance, 0.25f);
            bool nearLeftEdge = Mathf.Abs(from.x - fromSegment.MinX) <= edgeTolerance;
            bool nearRightEdge = Mathf.Abs(from.x - fromSegment.MaxX) <= edgeTolerance;
            return nearLeftEdge || nearRightEdge || (allowOneWayInterior && fromSegment.IsOneWay);
        }
    }
}
