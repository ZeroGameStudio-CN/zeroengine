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
                    MapRouteSearchFailure(searchResult.FailureReason, request.ShouldAllowPartialPath(config.AllowPartialPath)),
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

            bool allowPartial = request.ShouldAllowPartialPath(config.AllowPartialPath);
            var path = SelectSearchPath(snapshot, startNode.NodeId, searchResult, 0, searchResult.TargetCount,
                request.Start, resolvedTarget, allowPartial, out bool partial);
            var pathResult = path != null
                ? ResolvedPath(path, request.Start, request.Target, partial)
                : PlatformPathResult.Failed(NoRoute(allowPartial), request.Start, request.Target, resolvedTarget,
                    Platform2DPath.NotFound(request.Start, resolvedTarget));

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

        // Single queries and same-source batches rank the same candidate interval.
        // A partial route is a fallback, never a competitor to a validated full path.
        private Platform2DPath SelectSearchPath(PlatformSearchGraphSnapshot snapshot, int sourceNodeId,
            PlatformSearchResult searchResult, int begin, int end, Vector3 start, Vector3 resolvedTarget,
            bool allowPartial, out bool partial)
        {
            partial = false;
            Platform2DPath bestPath = null;
            float bestScore = float.PositiveInfinity;
            bool hasPartial = false;
            PlatformSearchTargetResult firstPartial = default;
            for (int i = begin; i < end; i++)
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

                var candidatePath = ReconstructSearchPath(snapshot, searchResult.GraphRevision,
                    sourceNodeId, targetResult, start, resolvedTarget);
                if (candidatePath == null || candidatePath.Status != PathStatus.Valid ||
                    IsInvalidElevatedPath(candidatePath, start, resolvedTarget) ||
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

            if (bestPath != null || !hasPartial || !allowPartial ||
                !snapshot.TryGetNodeIndex(firstPartial.ResolvedNodeId, out int index))
                return bestPath;

            var fallback = ToPartialPath(ReconstructSearchPath(snapshot, searchResult.GraphRevision,
                sourceNodeId, firstPartial, start, snapshot.GetNode(index).Position));
            if (fallback == null || IsBadElevatedPartialPath(fallback, start, resolvedTarget) ||
                !ValidatePathCommands(fallback, out _)) return null;
            partial = true;
            return fallback;
        }

        private PlatformPathResult ResolvedPath(Platform2DPath path, Vector3 start, Vector3 requestedTarget, bool partial)
        {
            ApplyRouteDiagnostics(path, commandsValidated: true);
            return partial
                ? PlatformPathResult.Partial(PlatformPathFailureReason.PartialPath, start, requestedTarget,
                    path.EndPosition, path, path.GetCurrentCommand())
                : PlatformPathResult.Succeeded(start, requestedTarget, path.EndPosition, path, path.GetCurrentCommand());
        }

        private PlatformRouteQueryResult ToRouteResult(in PlatformPathResult path)
        {
            var cost = CalculateRouteCost(path.Path);
            return new PlatformRouteQueryResult(path.Success, path.CompletionKind, path.FailureReason,
                cost, path.ResolvedTarget, path.Path, BuildRouteDebugSummary(path, cost));
        }

        private static PlatformPathFailureReason NoRoute(bool allowPartial) =>
            allowPartial ? PlatformPathFailureReason.PartialPathUnavailable : PlatformPathFailureReason.PathNotFound;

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
                string summary = $"RouteBatchSearchFailure={reason}";
                for (int itemIndex = 0; itemIndex < group.Items.Count; itemIndex++)
                {
                    RouteBatchItem item = group.Items[itemIndex];
                    results[item.QueryIndex] = PlatformRouteQueryResult.Failed(reason, item.ResolvedTarget, summary);
                    resultAssigned[item.QueryIndex] = true;
                }
                return;
            }

            for (int itemIndex = 0; itemIndex < group.Items.Count; itemIndex++)
            {
                RouteBatchItem item = group.Items[itemIndex];
                resultAssigned[item.QueryIndex] = true;
                if (item.TargetStart < 0 || item.TargetCount < 0 || item.TargetStart > searchResult.TargetCount - item.TargetCount)
                {
                    results[item.QueryIndex] = PlatformRouteQueryResult.Failed(PlatformPathFailureReason.BackendFault,
                        item.ResolvedTarget, "RouteBatchTargetCountMismatch");
                    continue;
                }

                var path = SelectSearchPath(snapshot, startNode.NodeId, searchResult,
                    item.TargetStart, item.TargetStart + item.TargetCount, item.Query.StartPosition,
                    item.ResolvedTarget, group.AllowPartialPath, out bool partial);
                if (path != null)
                {
                    results[item.QueryIndex] = ToRouteResult(ResolvedPath(path, item.Query.StartPosition,
                        item.Query.TargetPosition, partial));
                    continue;
                }
                var reason = NoRoute(group.AllowPartialPath);
                results[item.QueryIndex] = PlatformRouteQueryResult.Failed(reason,
                    item.ResolvedTarget, $"RouteBatchSearchFailure={reason}");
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
                    return NoRoute(allowPartialPath);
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
