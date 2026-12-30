using System;
using System.Collections.Generic;
using System.Linq;
using ZeroEngine.World.Authoring;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldGraphConnectionValidator
    {
        public static IReadOnlyList<AreaAuthoringIssue> Validate(WorldGraphConnectionNetworkSO network, IReadOnlyDictionary<string, WorldGraphSO> graphsById)
        {
            if (network == null) return Array.Empty<AreaAuthoringIssue>();
            var graphs = graphsById ?? new Dictionary<string, WorldGraphSO>();
            var issues = new List<AreaAuthoringIssue>();
            void Err(string code, string msg, string ctx) => issues.Add(new(AreaAuthoringIssueSeverity.Error, code, msg, null, ctx));

            foreach (var c in network.Connections.Where(x => x != null))
            {
                if (!c.IsWalkable && c.TravelMode != WorldTravelMode.FastTravel && c.TravelMode != WorldTravelMode.PortalTransition) continue;
                if (string.IsNullOrWhiteSpace(c.TargetWorldGraphAddress))
                    Err("WORLD_GRAPH_CONNECTION_TARGET_ADDRESS_MISSING", $"Connection {c.ConnectionId} from {c.SourceWorldGraphId} to {c.TargetWorldGraphId} is missing target graph address.", c.ConnectionId);
                if (!graphs.TryGetValue(c.SourceWorldGraphId, out var srcGraph) || srcGraph == null)
                {
                    Err("WORLD_GRAPH_CONNECTION_SOURCE_GRAPH_MISSING", $"Connection {c.ConnectionId} source graph is missing: {c.SourceWorldGraphId}.", c.SourceWorldGraphId);
                    continue;
                }
                if (!graphs.TryGetValue(c.TargetWorldGraphId, out var dstGraph) || dstGraph == null)
                {
                    Err("WORLD_GRAPH_CONNECTION_TARGET_GRAPH_MISSING", $"Connection {c.ConnectionId} from {c.SourceWorldGraphId} targets missing graph {c.TargetWorldGraphId}.", c.TargetWorldGraphId);
                    continue;
                }

                var srcCell = srcGraph.FindCell(c.SourceCellId);
                if (srcCell == null) Err("WORLD_GRAPH_CONNECTION_SOURCE_CELL_MISSING", $"Connection {c.ConnectionId} source cell is missing: {c.SourceCellId}.", c.SourceCellId);
                else
                {
                    if (c.IsWalkable && !srcCell.StreamingBoundaries.Any(b => b != null && b.BoundaryId == c.SourceBoundaryId))
                        Err("WORLD_GRAPH_CONNECTION_SOURCE_BOUNDARY_MISSING", $"Connection {c.ConnectionId} source boundary is missing: {c.SourceBoundaryId}.", c.SourceBoundaryId);
                    if (!srcCell.ContainsAnchor(c.SourceAnchorId))
                        Err("WORLD_GRAPH_CONNECTION_SOURCE_ANCHOR_MISSING", $"Connection {c.ConnectionId} source anchor is missing from source cell: {c.SourceAnchorId}.", c.SourceAnchorId);
                }

                var dstCell = dstGraph.FindCell(c.TargetCellId);
                if (dstCell == null) Err("WORLD_GRAPH_CONNECTION_TARGET_CELL_MISSING", $"Connection {c.ConnectionId} target cell is missing: {c.TargetCellId}.", c.TargetCellId);
                else
                {
                    if (string.IsNullOrWhiteSpace(dstCell.SceneAddress))
                        Err("WORLD_GRAPH_CONNECTION_TARGET_SCENE_ADDRESS_MISSING", $"Connection {c.ConnectionId} target cell has no additive scene address: {c.TargetCellId}.", c.TargetCellId);
                    if (!dstCell.ContainsAnchor(c.TargetAnchorId))
                        Err("WORLD_GRAPH_CONNECTION_TARGET_ANCHOR_MISSING", $"Connection {c.ConnectionId} target anchor is missing from target cell: {c.TargetAnchorId}.", c.TargetAnchorId);
                }
            }

            return issues.OrderBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.ContextId, StringComparer.Ordinal).ThenBy(i => i.Message, StringComparer.Ordinal).ToArray();
        }
    }
}
