using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.World.WorldGraph
{
    public sealed class WorldNavigationService
    {
        private readonly WorldGraphSO _graph;
        private readonly HashSet<string> _readyCellIds = new();

        public WorldNavigationService(WorldGraphSO graph) { _graph = graph; }
        public bool IsCellNavigationReady(string cellId) => !string.IsNullOrWhiteSpace(cellId) && _readyCellIds.Contains(cellId);
        public void RegisterCellNavigationReady(string cellId) { if (!string.IsNullOrWhiteSpace(cellId)) _readyCellIds.Add(cellId); }
        public void UnregisterCellNavigation(string cellId) { if (!string.IsNullOrWhiteSpace(cellId)) _readyCellIds.Remove(cellId); }

        public void ReplaceReadyCells(IEnumerable<string> cellIds)
        {
            _readyCellIds.Clear();
            if (cellIds == null) return;
            foreach (var id in cellIds) RegisterCellNavigationReady(id);
        }

        public WorldNavigationRouteResult ValidateTravelLink(string linkId, string fromAnchorId = null, bool requireNavigationReady = true)
        {
            if (_graph == null) return Res(WorldNavigationRouteStatus.GraphMissing, "World graph is missing.");
            var link = _graph.FindTravelLink(linkId);
            if (link == null) return Res(WorldNavigationRouteStatus.LinkNotFound, $"World travel link '{linkId}' was not found.");
            if (!WorldGraphSO.TryResolveTravelAnchors(link, fromAnchorId, out var startId, out var targetId))
                return Res(WorldNavigationRouteStatus.OriginMismatch, $"World travel link '{link.LinkId}' cannot start from anchor '{fromAnchorId}'.", linkId: link.LinkId);
            if (!_graph.TryResolveAnchorPosition(startId, out var from, out _) || !_graph.TryResolveAnchorPosition(targetId, out var to, out _))
                return Res(WorldNavigationRouteStatus.AnchorNotFound, $"World travel link '{link.LinkId}' references a missing anchor.", linkId: link.LinkId);
            return ValidateAvailability(from, to, link.LinkId, requireNavigationReady);
        }

        public WorldNavigationRouteResult ValidateAnchorRoute(string fromAnchorId, string toAnchorId, bool requireNavigationReady = true)
        {
            if (_graph == null) return Res(WorldNavigationRouteStatus.GraphMissing, "World graph is missing.");
            if (!_graph.TryResolveAnchorPosition(fromAnchorId, out var from, out _) || !_graph.TryResolveAnchorPosition(toAnchorId, out var to, out _))
                return Res(WorldNavigationRouteStatus.AnchorNotFound, "World navigation route references a missing anchor.");
            if (from.CellId == to.CellId) return ValidateAvailability(from, to, null, requireNavigationReady);
            var link = _graph.TravelLinks.FirstOrDefault(l => l != null && ((l.FromAnchorId == fromAnchorId && l.ToAnchorId == toAnchorId)
                || (l.Bidirectional && l.FromAnchorId == toAnchorId && l.ToAnchorId == fromAnchorId)));
            if (link == null)
                return Res(WorldNavigationRouteStatus.RouteNotConnected, $"World navigation route '{fromAnchorId}' -> '{toAnchorId}' is not connected by a travel link.");
            return ValidateAvailability(from, to, link.LinkId, requireNavigationReady);
        }

        private WorldNavigationRouteResult ValidateAvailability(WorldPosition from, WorldPosition to, string linkId, bool requireReady)
        {
            if (requireReady && !IsCellNavigationReady(from.CellId))
                return Res(WorldNavigationRouteStatus.NavigationUnavailable, $"World cell navigation is not ready: {from.CellId}.", from, to, linkId);
            if (requireReady && !IsCellNavigationReady(to.CellId))
                return Res(WorldNavigationRouteStatus.NavigationUnavailable, $"World cell navigation is not ready: {to.CellId}.", from, to, linkId);
            return Res(WorldNavigationRouteStatus.Succeeded, null, from, to, linkId);
        }

        private static WorldNavigationRouteResult Res(WorldNavigationRouteStatus status, string msg, WorldPosition from = default, WorldPosition to = default, string linkId = null) =>
            new(status, from, to, linkId, msg);
    }
}
