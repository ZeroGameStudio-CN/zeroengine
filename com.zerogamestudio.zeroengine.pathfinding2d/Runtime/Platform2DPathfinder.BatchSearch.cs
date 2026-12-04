using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace ZeroEngine.Pathfinding2D
{
    public partial class Platform2DPathfinder
    {
        private PlatformPathQueryResult ConvertSearchResult(
            long expectedRequestRevision,
            PlatformPathRequest request,
            Vector3 resolvedTarget,
            PlatformNodeData startNode,
            PlatformSearchResult searchResult)
        {
            if (searchResult == null)
            {
                PlatformPathResult fault = PlatformPathResult.Failed(
                    PlatformPathFailureReason.BackendFault,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    CurrentPath);
                PlatformPathfindingDiagnostics.RecordPathResult(fault);
                return CreatePathQueryResult(expectedRequestRevision, fault);
            }

            PlatformSearchGraphSnapshot snapshot = graphGenerator != null
                ? graphGenerator.SearchSnapshot
                : null;
            if (snapshot == null ||
                searchResult.GraphIdentity != snapshot.GraphIdentity ||
                searchResult.GraphRevision != snapshot.GraphRevision ||
                searchResult.RequestRevision != expectedRequestRevision ||
                expectedRequestRevision != latestSubmittedRequestRevision)
            {
                PlatformPathResult stale = PlatformPathResult.Failed(
                    PlatformPathFailureReason.StaleResult,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    CurrentPath);
                PlatformPathfindingDiagnostics.RecordPathResult(stale);
                return new PlatformPathQueryResult(
                    searchResult.RequestRevision,
                    searchResult.GraphIdentity,
                    searchResult.GraphRevision,
                    searchResult.BackendId,
                    searchResult.BackendRevision,
                    stale,
                    searchResult.ExpandedNodes,
                    searchResult.OpenSetPeak);
            }

            if (searchResult.FailureReason != PlatformSearchFailureReason.None)
            {
                PlatformPathResult failed = PlatformPathResult.Failed(
                    MapSearchFailure(searchResult.FailureReason, request),
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    Platform2DPath.NotFound(request.Start, resolvedTarget));
                PlatformPathfindingDiagnostics.RecordPathResult(failed);
                return CreatePathQueryResult(
                    searchResult.RequestRevision,
                    failed,
                    searchResult.ExpandedNodes,
                    searchResult.OpenSetPeak);
            }

            Platform2DPath bestPath = null;
            float bestScore = float.PositiveInfinity;
            bool hasPartial = false;
            PlatformSearchTargetResult firstPartial = default;
            for (int i = 0; i < searchResult.TargetCount; i++)
            {
                PlatformSearchTargetResult targetResult = searchResult.GetTarget(i);
                if (!targetResult.Found)
                    continue;

                if (targetResult.IsPartial)
                {
                    if (!hasPartial)
                    {
                        firstPartial = targetResult;
                        hasPartial = true;
                    }
                    continue;
                }

                Platform2DPath candidatePath = ReconstructSearchPath(
                    snapshot,
                    searchResult.GraphRevision,
                    startNode.NodeId,
                    targetResult,
                    request.Start,
                    resolvedTarget);
                if (candidatePath == null || candidatePath.Status != PathStatus.Valid ||
                    IsInvalidElevatedPath(candidatePath, request.Start, resolvedTarget) ||
                    !ValidatePathCommands(candidatePath, out _))
                {
                    continue;
                }

                float score = ScoreTargetPath(candidatePath, resolvedTarget);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestPath = candidatePath;
                }
            }

            PlatformPathResult pathResult;
            if (bestPath != null)
            {
                ApplyRouteDiagnostics(bestPath, commandsValidated: true);
                pathResult = PlatformPathResult.Succeeded(
                    request.Start,
                    request.Target,
                    bestPath.EndPosition,
                    bestPath,
                    bestPath.GetCurrentCommand());
            }
            else if (hasPartial && request.ShouldAllowPartialPath(config.AllowPartialPath) &&
                     snapshot.TryGetNodeIndex(firstPartial.ResolvedNodeId, out int partialNodeIndex))
            {
                Vector3 partialEnd = snapshot.GetNode(partialNodeIndex).Position;
                Platform2DPath partialPath = ReconstructSearchPath(
                    snapshot,
                    searchResult.GraphRevision,
                    startNode.NodeId,
                    firstPartial,
                    request.Start,
                    partialEnd);
                partialPath = ToPartialPath(partialPath);
                if (partialPath != null &&
                    !IsBadElevatedPartialPath(partialPath, request.Start, resolvedTarget) &&
                    ValidatePathCommands(partialPath, out _))
                {
                    ApplyRouteDiagnostics(partialPath, commandsValidated: true);
                    pathResult = PlatformPathResult.Partial(
                        PlatformPathFailureReason.PartialPath,
                        request.Start,
                        request.Target,
                        partialPath.EndPosition,
                        partialPath,
                        partialPath.GetCurrentCommand());
                }
                else
                {
                    pathResult = PlatformPathResult.Failed(
                        PlatformPathFailureReason.PartialPathUnavailable,
                        request.Start,
                        request.Target,
                        resolvedTarget,
                        Platform2DPath.NotFound(request.Start, resolvedTarget));
                }
            }
            else
            {
                pathResult = PlatformPathResult.Failed(
                    request.ShouldAllowPartialPath(config.AllowPartialPath)
                        ? PlatformPathFailureReason.PartialPathUnavailable
                        : PlatformPathFailureReason.PathNotFound,
                    request.Start,
                    request.Target,
                    resolvedTarget,
                    Platform2DPath.NotFound(request.Start, resolvedTarget));
            }

            PlatformPathfindingDiagnostics.RecordPathResult(pathResult);
            return new PlatformPathQueryResult(
                searchResult.RequestRevision,
                searchResult.GraphIdentity,
                searchResult.GraphRevision,
                searchResult.BackendId,
                searchResult.BackendRevision,
                pathResult,
                searchResult.ExpandedNodes,
                searchResult.OpenSetPeak);
        }

        private Platform2DPath ReconstructSearchPath(
            PlatformSearchGraphSnapshot snapshot,
            long graphRevision,
            int sourceNodeId,
            PlatformSearchTargetResult targetResult,
            Vector3 actualStart,
            Vector3 actualEnd)
        {
            // Reconstruction is synchronous; none of these maps escape into a returned path.
            using var cameFromScope = DictionaryPool<int, int>.Get(out var cameFrom);
            using var cameFromLinkScope = DictionaryPool<int, PlatformLinkData>.Get(out var cameFromLink);
            int currentNodeId = sourceNodeId;
            for (int i = 0; i < targetResult.LinkCount; i++)
            {
                int linkId = targetResult.GetLinkId(i);
                if ((uint)linkId >= (uint)snapshot.LinkCount ||
                    !graphGenerator.TryGetCommittedLink(graphRevision, linkId, out PlatformLinkData binding) ||
                    binding.FromNodeId != currentNodeId)
                {
                    return Platform2DPath.NotFound(actualStart, actualEnd);
                }

                PlatformSearchLink searchLink = snapshot.GetLink(linkId);
                if (searchLink.FromNodeId != binding.FromNodeId ||
                    searchLink.ToNodeId != binding.ToNodeId)
                {
                    return Platform2DPath.NotFound(actualStart, actualEnd);
                }

                cameFrom[binding.ToNodeId] = binding.FromNodeId;
                cameFromLink[binding.ToNodeId] = binding;
                currentNodeId = binding.ToNodeId;
            }

            if (currentNodeId != targetResult.ResolvedNodeId)
                return Platform2DPath.NotFound(actualStart, actualEnd);

            return ReconstructPath(
                cameFrom,
                cameFromLink,
                currentNodeId,
                actualStart,
                actualEnd);
        }

        private PlatformPathFailureReason MapSearchFailure(
            PlatformSearchFailureReason failureReason,
            PlatformPathRequest request)
        {
            switch (failureReason)
            {
                case PlatformSearchFailureReason.StartNodeNotFound:
                    return PlatformPathFailureReason.StartNodeNotFound;
                case PlatformSearchFailureReason.TargetNodeNotFound:
                    return PlatformPathFailureReason.EndNodeNotFound;
                case PlatformSearchFailureReason.NoPath:
                    return request.ShouldAllowPartialPath(config.AllowPartialPath)
                        ? PlatformPathFailureReason.PartialPathUnavailable
                        : PlatformPathFailureReason.PathNotFound;
                case PlatformSearchFailureReason.Cancelled:
                    return PlatformPathFailureReason.Cancelled;
                case PlatformSearchFailureReason.Timeout:
                    return PlatformPathFailureReason.BackendTimeout;
                case PlatformSearchFailureReason.StaleGraph:
                    return PlatformPathFailureReason.StaleResult;
                case PlatformSearchFailureReason.BackendFault:
                    return PlatformPathFailureReason.BackendFault;
                default:
                    return PlatformPathFailureReason.BackendUnavailable;
            }
        }

        private void ApplyRouteBatchGroupResult(
            PlatformSearchGraphSnapshot snapshot,
            PlatformNodeData startNode,
            RouteBatchGroup group,
            PlatformSearchResult searchResult,
            PlatformRouteQueryResult[] results,
            bool[] resultAssigned)
        {
            bool stale = searchResult == null ||
                         searchResult.GraphIdentity != snapshot.GraphIdentity ||
                         searchResult.GraphRevision != snapshot.GraphRevision ||
                         graphGenerator == null ||
                         graphGenerator.SearchSnapshot != snapshot;
            if (stale || searchResult.FailureReason != PlatformSearchFailureReason.None)
            {
                PlatformPathFailureReason reason = stale
                    ? PlatformPathFailureReason.StaleResult
                    : MapRouteSearchFailure(searchResult.FailureReason, group.AllowPartialPath);
                for (int itemIndex = 0; itemIndex < group.Items.Count; itemIndex++)
                {
                    RouteBatchItem item = group.Items[itemIndex];
                    results[item.QueryIndex] = PlatformRouteQueryResult.Failed(
                        reason,
                        item.ResolvedTarget,
                        $"RouteBatchSearchFailure={reason}");
                    resultAssigned[item.QueryIndex] = true;
                }
                return;
            }

            for (int itemIndex = 0; itemIndex < group.Items.Count; itemIndex++)
            {
                RouteBatchItem item = group.Items[itemIndex];
                Platform2DPath bestPath = null;
                float bestScore = float.PositiveInfinity;
                bool hasPartial = false;
                PlatformSearchTargetResult firstPartial = default;
                int targetEnd = item.TargetStart + item.TargetCount;
                if (item.TargetStart < 0 || targetEnd > searchResult.TargetCount)
                {
                    results[item.QueryIndex] = PlatformRouteQueryResult.Failed(
                        PlatformPathFailureReason.BackendFault,
                        item.ResolvedTarget,
                        "RouteBatchTargetCountMismatch");
                    resultAssigned[item.QueryIndex] = true;
                    continue;
                }

                for (int targetIndex = item.TargetStart; targetIndex < targetEnd; targetIndex++)
                {
                    PlatformSearchTargetResult targetResult = searchResult.GetTarget(targetIndex);
                    if (!targetResult.Found)
                        continue;
                    if (targetResult.IsPartial)
                    {
                        if (!hasPartial)
                        {
                            firstPartial = targetResult;
                            hasPartial = true;
                        }
                        continue;
                    }

                    Platform2DPath candidatePath = ReconstructSearchPath(
                        snapshot,
                        searchResult.GraphRevision,
                        startNode.NodeId,
                        targetResult,
                        item.Query.StartPosition,
                        item.ResolvedTarget);
                    if (candidatePath == null || candidatePath.Status != PathStatus.Valid ||
                        IsInvalidElevatedPath(candidatePath, item.Query.StartPosition, item.ResolvedTarget) ||
                        !ValidatePathCommands(candidatePath, out _))
                    {
                        continue;
                    }

                    float score = ScoreTargetPath(candidatePath, item.ResolvedTarget);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestPath = candidatePath;
                    }
                }

                if (bestPath != null)
                {
                    ApplyRouteDiagnostics(bestPath, commandsValidated: true);
                    PlatformPathResult pathResult = PlatformPathResult.Succeeded(
                        item.Query.StartPosition,
                        item.Query.TargetPosition,
                        bestPath.EndPosition,
                        bestPath,
                        bestPath.GetCurrentCommand());
                    PlatformRouteCost cost = CalculateRouteCost(bestPath);
                    results[item.QueryIndex] = new PlatformRouteQueryResult(
                        true,
                        bestPath.CompletionKind,
                        PlatformPathFailureReason.None,
                        cost,
                        bestPath.EndPosition,
                        bestPath,
                        BuildRouteDebugSummary(pathResult, cost));
                    resultAssigned[item.QueryIndex] = true;
                    continue;
                }

                if (hasPartial && group.AllowPartialPath &&
                    snapshot.TryGetNodeIndex(firstPartial.ResolvedNodeId, out int partialNodeIndex))
                {
                    Vector3 partialEnd = snapshot.GetNode(partialNodeIndex).Position;
                    Platform2DPath partialPath = ReconstructSearchPath(
                        snapshot,
                        searchResult.GraphRevision,
                        startNode.NodeId,
                        firstPartial,
                        item.Query.StartPosition,
                        partialEnd);
                    partialPath = ToPartialPath(partialPath);
                    if (partialPath != null &&
                        !IsBadElevatedPartialPath(partialPath, item.Query.StartPosition, item.ResolvedTarget) &&
                        ValidatePathCommands(partialPath, out _))
                    {
                        ApplyRouteDiagnostics(partialPath, commandsValidated: true);
                        PlatformPathResult partialResult = PlatformPathResult.Partial(
                            PlatformPathFailureReason.PartialPath,
                            item.Query.StartPosition,
                            item.Query.TargetPosition,
                            partialPath.EndPosition,
                            partialPath,
                            partialPath.GetCurrentCommand());
                        PlatformRouteCost partialCost = CalculateRouteCost(partialPath);
                        results[item.QueryIndex] = new PlatformRouteQueryResult(
                            false,
                            PlatformPathCompletionKind.Partial,
                            PlatformPathFailureReason.PartialPath,
                            partialCost,
                            partialPath.EndPosition,
                            partialPath,
                            BuildRouteDebugSummary(partialResult, partialCost));
                        resultAssigned[item.QueryIndex] = true;
                        continue;
                    }
                }

                PlatformPathFailureReason unavailableReason = group.AllowPartialPath
                    ? PlatformPathFailureReason.PartialPathUnavailable
                    : PlatformPathFailureReason.PathNotFound;
                results[item.QueryIndex] = PlatformRouteQueryResult.Failed(
                    unavailableReason,
                    item.ResolvedTarget,
                    $"RouteBatchSearchFailure={unavailableReason}");
                resultAssigned[item.QueryIndex] = true;
            }
        }

        private PlatformRouteBatchResult CreateRouteBatchResult(
            long batchRevision,
            PlatformSearchGraphSnapshot snapshot,
            PlatformRouteQueryResult[] results)
        {
            return new PlatformRouteBatchResult(
                batchRevision,
                snapshot?.GraphIdentity ?? 0,
                snapshot?.GraphRevision ?? 0,
                searchBackend?.BackendId ?? string.Empty,
                searchBackend?.BackendRevision ?? 0,
                results);
        }

        private PlatformRouteBatchResult CreateFailedRouteBatch(
            long batchRevision,
            PlatformRouteBatchQuery batch,
            PlatformPathFailureReason reason,
            string summary)
        {
            int count = batch?.Count ?? 0;
            var results = new PlatformRouteQueryResult[count];
            for (int i = 0; i < count; i++)
            {
                PlatformRouteQuery query = batch.GetQuery(i);
                results[i] = PlatformRouteQueryResult.Failed(reason, query.TargetPosition, summary);
            }

            return CreateRouteBatchResult(
                batchRevision,
                graphGenerator != null ? graphGenerator.SearchSnapshot : null,
                results);
        }

        private static PlatformPathFailureReason MapRouteSearchFailure(
            PlatformSearchFailureReason reason,
            bool allowPartialPath)
        {
            switch (reason)
            {
                case PlatformSearchFailureReason.NoPath:
                    return allowPartialPath
                        ? PlatformPathFailureReason.PartialPathUnavailable
                        : PlatformPathFailureReason.PathNotFound;
                case PlatformSearchFailureReason.Cancelled:
                    return PlatformPathFailureReason.Cancelled;
                case PlatformSearchFailureReason.Timeout:
                    return PlatformPathFailureReason.BackendTimeout;
                case PlatformSearchFailureReason.StaleGraph:
                    return PlatformPathFailureReason.StaleResult;
                case PlatformSearchFailureReason.BackendFault:
                    return PlatformPathFailureReason.BackendFault;
                case PlatformSearchFailureReason.StartNodeNotFound:
                    return PlatformPathFailureReason.StartNodeNotFound;
                case PlatformSearchFailureReason.TargetNodeNotFound:
                    return PlatformPathFailureReason.EndNodeNotFound;
                default:
                    return PlatformPathFailureReason.BackendUnavailable;
            }
        }

        private readonly struct RouteBatchGroupKey : System.IEquatable<RouteBatchGroupKey>
        {
            private readonly PlatformPathSearchCostContext costContext;
            private readonly bool allowPartialPath;

            public RouteBatchGroupKey(
                PlatformPathSearchCostContext costContext,
                bool allowPartialPath)
            {
                this.costContext = costContext;
                this.allowPartialPath = allowPartialPath;
            }

            public bool Equals(RouteBatchGroupKey other)
            {
                return allowPartialPath == other.allowPartialPath && costContext.Equals(other.costContext);
            }

            public override bool Equals(object obj)
            {
                return obj is RouteBatchGroupKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (costContext.GetHashCode() * 397) ^ (allowPartialPath ? 1 : 0);
                }
            }
        }

        private sealed class RouteBatchGroup
        {
            public readonly PlatformPathSearchCostContext CostContext;
            public readonly bool AllowPartialPath;
            public readonly List<int> TargetNodeIds = new List<int>();
            public readonly List<RouteBatchItem> Items = new List<RouteBatchItem>();

            public RouteBatchGroup(
                PlatformPathSearchCostContext costContext,
                bool allowPartialPath)
            {
                CostContext = costContext;
                AllowPartialPath = allowPartialPath;
            }
        }

        private readonly struct RouteBatchItem
        {
            public readonly int QueryIndex;
            public readonly PlatformRouteQuery Query;
            public readonly Vector3 ResolvedTarget;
            public readonly int TargetStart;
            public readonly int TargetCount;

            public RouteBatchItem(
                int queryIndex,
                PlatformRouteQuery query,
                Vector3 resolvedTarget,
                int targetStart,
                int targetCount)
            {
                QueryIndex = queryIndex;
                Query = query;
                ResolvedTarget = resolvedTarget;
                TargetStart = targetStart;
                TargetCount = targetCount;
            }
        }
    }
}
