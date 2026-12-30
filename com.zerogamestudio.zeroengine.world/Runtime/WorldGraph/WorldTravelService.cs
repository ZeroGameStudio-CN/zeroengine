using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.World.WorldGraph
{
    public sealed class WorldTravelService
    {
        private readonly WorldGraphSO _graph;
        private readonly WorldStreamingService _streaming;
        private bool _travelInProgress;

        public WorldTravelService(WorldGraphSO graph, WorldStreamingService streaming) { _graph = graph; _streaming = streaming; }

        public async Task<WorldTravelResult> TravelAsync(WorldTravelRequest request, CancellationToken ct)
        {
            if (_travelInProgress) return new(WorldTravelResultStatus.Busy, default, "A world travel operation is already in progress.");
            _travelInProgress = true;
            try
            {
                if (_graph == null || _streaming == null) return new(WorldTravelResultStatus.GraphMissing, default, "World graph or streaming service is missing.");
                if (ct.IsCancellationRequested) return new(WorldTravelResultStatus.Cancelled, default, "World travel was cancelled.");
                if (string.IsNullOrWhiteSpace(request.LinkId)) return new(WorldTravelResultStatus.LinkNotFound, default, "World travel link id is missing.");
                var link = _graph.FindTravelLink(request.LinkId);
                if (link == null) return new(WorldTravelResultStatus.LinkNotFound, default, $"World travel link '{request.LinkId}' was not found.");
                if (!WorldGraphSO.TryResolveTravelAnchors(link, request.FromAnchorId, out var originId, out var destId))
                    return new(WorldTravelResultStatus.OriginMismatch, default, $"World travel link '{request.LinkId}' cannot start from anchor '{request.FromAnchorId}'.");
                if (!_graph.TryResolveAnchorPosition(originId, out var origin, out _))
                    return new(WorldTravelResultStatus.AnchorNotFound, default, $"World travel anchor '{originId}' was not found.");
                if (string.IsNullOrWhiteSpace(_streaming.ActiveCellId))
                    return new(WorldTravelResultStatus.OriginMismatch, default, $"World travel link '{request.LinkId}' requires an active source cell.");
                if (!string.Equals(_streaming.ActiveCellId, origin.CellId, StringComparison.Ordinal))
                    return new(WorldTravelResultStatus.OriginMismatch, default, $"World travel link '{request.LinkId}' starts from cell '{origin.CellId}' but active cell is '{_streaming.ActiveCellId}'.");
                if (!_graph.TryResolveAnchorPosition(destId, out var dest, out var destCell))
                    return new(WorldTravelResultStatus.AnchorNotFound, default, $"World travel anchor '{destId}' was not found.");

                var sr = await _streaming.ActivateCellAsync(dest.CellId, destCell.Layers, loadBoundaryCells: true, ct);
                if (sr.Status == WorldStreamingResultStatus.Busy) return new(WorldTravelResultStatus.Busy, default, sr.Message);
                if (sr.Status == WorldStreamingResultStatus.Cancelled) return new(WorldTravelResultStatus.Cancelled, default, sr.Message);
                return sr.Succeeded ? new(WorldTravelResultStatus.Succeeded, dest) : new(WorldTravelResultStatus.StreamingFailed, default, sr.Message);
            }
            catch (OperationCanceledException) { return new(WorldTravelResultStatus.Cancelled, default, "World travel was cancelled."); }
            finally { _travelInProgress = false; }
        }
    }
}
