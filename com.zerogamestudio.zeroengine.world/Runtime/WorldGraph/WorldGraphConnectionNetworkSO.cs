using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ZeroEngine.World.WorldGraph
{
    [CreateAssetMenu(fileName = "WorldGraphConnectionNetwork", menuName = "ZeroEngine/World/World Graph Connection Network")]
    public sealed class WorldGraphConnectionNetworkSO : ScriptableObject
    {
        [SerializeField] private List<WorldGraphConnectionDefinition> _connections = new();
        public IReadOnlyList<WorldGraphConnectionDefinition> Connections => _connections;

        public bool TryFindByBoundary(string sourceWorldGraphId, string sourceCellId, string sourceBoundaryId, out WorldGraphConnectionDefinition connection)
        {
            connection = _connections.FirstOrDefault(c => c != null
                && c.SourceWorldGraphId == sourceWorldGraphId && c.SourceCellId == sourceCellId && c.SourceBoundaryId == sourceBoundaryId);
            return connection != null;
        }

        public bool TryFindByConnectionId(string connectionId, out WorldGraphConnectionDefinition connection)
        {
            connection = _connections.FirstOrDefault(c => c != null && c.ConnectionId == connectionId);
            return connection != null;
        }

        public IEnumerable<WorldGraphConnectionDefinition> GetConnectionsFrom(string sourceWorldGraphId) =>
            string.IsNullOrWhiteSpace(sourceWorldGraphId) ? Array.Empty<WorldGraphConnectionDefinition>()
                : _connections.Where(c => c != null && c.SourceWorldGraphId == sourceWorldGraphId);

        public bool TryFindByTargetGraph(string sourceWorldGraphId, string targetWorldGraphId, out WorldGraphConnectionDefinition connection, WorldTravelMode? requiredMode = null)
        {
            connection = _connections.FirstOrDefault(c => c != null
                && c.SourceWorldGraphId == sourceWorldGraphId && c.TargetWorldGraphId == targetWorldGraphId
                && (!requiredMode.HasValue || c.TravelMode == requiredMode.Value));
            return connection != null;
        }

        public IReadOnlyList<string> GetReferencedGraphIds()
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in _connections)
            {
                if (c == null) continue;
                if (!string.IsNullOrWhiteSpace(c.SourceWorldGraphId)) ids.Add(c.SourceWorldGraphId);
                if (!string.IsNullOrWhiteSpace(c.TargetWorldGraphId)) ids.Add(c.TargetWorldGraphId);
            }
            return ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }

        /// <summary>统一解析同图快返与跨图快返（同图按 FastTravel Link，跨图按目标图已解锁快返点或连接网）。</summary>
        public bool TryResolveFastTravel(WorldGraphSO activeGraph, string activeCellId, WorldGraphSO targetGraph, string targetNodeId,
            string targetGraphAddress, out WorldGraphFastTravelRoute route)
        {
            route = default;
            if (activeGraph == null || string.IsNullOrWhiteSpace(activeCellId) || targetGraph == null || string.IsNullOrWhiteSpace(targetNodeId))
                return false;
            var node = targetGraph.FindFastTravelNode(targetNodeId);
            if (node == null) return false;
            var targetCell = targetGraph.FindCellContainingAnchor(node.AnchorId);
            if (targetCell == null) return false;

            if (string.Equals(activeGraph.WorldGraphId, targetGraph.WorldGraphId, StringComparison.Ordinal))
            {
                foreach (var link in activeGraph.TravelLinks.OrderBy(l => l?.LinkId, StringComparer.Ordinal))
                {
                    if (link == null || link.TravelMode != WorldTravelMode.FastTravel) continue;
                    string origin = link.ToAnchorId == node.AnchorId ? link.FromAnchorId
                        : link.Bidirectional && link.FromAnchorId == node.AnchorId ? link.ToAnchorId : null;
                    if (origin == null || activeGraph.FindCellContainingAnchor(origin)?.CellId != activeCellId) continue;
                    route = new WorldGraphFastTravelRoute(false, activeGraph.WorldGraphId, activeCellId, origin,
                        targetGraph.WorldGraphId, targetCell.CellId, node.AnchorId, link.LinkId);
                    return true;
                }
                return false;
            }

            string connectionId = TryFindByTargetGraph(activeGraph.WorldGraphId, targetGraph.WorldGraphId, out var conn, WorldTravelMode.FastTravel)
                || TryFindByTargetGraph(activeGraph.WorldGraphId, targetGraph.WorldGraphId, out conn) ? conn.ConnectionId : string.Empty;
            string resolvedAddress = !string.IsNullOrWhiteSpace(targetGraphAddress) ? targetGraphAddress : conn?.TargetWorldGraphAddress ?? string.Empty;
            route = new WorldGraphFastTravelRoute(true, activeGraph.WorldGraphId, activeCellId, string.Empty,
                targetGraph.WorldGraphId, targetCell.CellId, node.AnchorId, connectionId, resolvedAddress);
            return route.IsValid;
        }

#if UNITY_EDITOR
        public void ConfigureForTests(IEnumerable<WorldGraphConnectionDefinition> connections) =>
            _connections = connections?.ToList() ?? new();
#endif
    }
}
