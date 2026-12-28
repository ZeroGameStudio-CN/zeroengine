using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Map
{
    /// <summary>Read-only projection of the committed cell. Never registers against the authoritative save state.</summary>
    public sealed class MinimapWorldProjection : IWorldMapMarkerProvider, IDisposable
    {
        private readonly List<WorldMapMarkerDefinition> _points = new List<WorldMapMarkerDefinition>();
        public WorldMapState State { get; } = new WorldMapState();

        public MinimapWorldProjection() => State.MarkerRegistry.RegisterProvider(this);
        public void CollectMarkers(List<WorldMapMarkerDefinition> results) => results.AddRange(_points);
        public delegate WorldMapMarkerCategory? Classify(WorldAnchorDefinition anchor, bool visited);

        public void Refresh(WorldGraphSO graph, WorldMapState source, string prefix, Classify classify) =>
            Copy(graph, source, State, _points, prefix, classify);

        public static void Copy(WorldGraphSO graph, WorldMapState source, WorldMapState destination,
            List<WorldMapMarkerDefinition> points, string prefix, Classify classify)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (ReferenceEquals(source, destination)) throw new ArgumentException("The projection must be independent.");
            if (points == null) throw new ArgumentNullException(nameof(points));
            if (classify == null) throw new ArgumentNullException(nameof(classify));
            points.Clear();
            destination.CopyLocationFrom(null);
            if (source == null || !graph || source.WorldGraphId != graph.WorldGraphId ||
                string.IsNullOrEmpty(source.ActiveCellId)) return;
            var cell = graph.FindCell(source.ActiveCellId);
            if (cell == null) return;
            destination.CopyLocationFrom(source);
            foreach (var anchor in cell.Anchors)
            {
                if (anchor == null || string.IsNullOrWhiteSpace(anchor.AnchorId)) continue;
                var category = classify(anchor, source.Discovery.IsAnchorVisited(anchor.AnchorId));
                if (!category.HasValue) continue;
                points.Add(new WorldMapMarkerDefinition(WorldMapStableIdUtility.CreateStableId(prefix, anchor.AnchorId),
                    category.Value, graph.WorldGraphId, cell.CellId, anchor.AnchorId, anchor.DisplayName,
                    cell.WorldOrigin + anchor.CellLocalPosition, Quaternion.identity, 5));
            }
        }

        public void Dispose()
        {
            State.MarkerRegistry.UnregisterProvider(this);
            State.CopyLocationFrom(null);
            _points.Clear();
        }
    }
}
