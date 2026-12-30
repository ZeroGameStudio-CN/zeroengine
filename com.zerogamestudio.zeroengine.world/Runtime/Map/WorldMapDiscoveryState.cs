using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.World.Map
{
    public sealed class WorldMapDiscoveryState
    {
        private readonly HashSet<string> _discoveredCells = new();
        private readonly HashSet<string> _visitedAnchors = new();
        private readonly HashSet<string> _unlockedNodes = new();

        public int DiscoveredCellCount => _discoveredCells.Count;
        public int VisitedAnchorCount => _visitedAnchors.Count;
        public int UnlockedFastTravelNodeCount => _unlockedNodes.Count;
        public bool DiscoverCell(string cellId) => WorldMapStableIdUtility.IsStableId(cellId) && _discoveredCells.Add(cellId);
        public bool VisitAnchor(string anchorId) => WorldMapStableIdUtility.IsStableId(anchorId) && _visitedAnchors.Add(anchorId);
        public bool UnlockFastTravelNode(string nodeId) => WorldMapStableIdUtility.IsStableId(nodeId) && _unlockedNodes.Add(nodeId);
        public bool IsCellDiscovered(string cellId) => !string.IsNullOrWhiteSpace(cellId) && _discoveredCells.Contains(cellId);
        public bool IsAnchorVisited(string anchorId) => !string.IsNullOrWhiteSpace(anchorId) && _visitedAnchors.Contains(anchorId);
        public bool IsFastTravelNodeUnlocked(string nodeId) => !string.IsNullOrWhiteSpace(nodeId) && _unlockedNodes.Contains(nodeId);

        public WorldMapDiscoverySnapshot CaptureSnapshot() =>
            new(_discoveredCells.OrderBy(id => id).ToArray(), _visitedAnchors.OrderBy(id => id).ToArray(), _unlockedNodes.OrderBy(id => id).ToArray());

        public void RestoreSnapshot(WorldMapDiscoverySnapshot snapshot)
        {
            Clear();
            AddRange(_discoveredCells, snapshot.DiscoveredCellIds);
            AddRange(_visitedAnchors, snapshot.VisitedAnchorIds);
            AddRange(_unlockedNodes, snapshot.UnlockedFastTravelNodeIds);
        }

        public void Clear() { _discoveredCells.Clear(); _visitedAnchors.Clear(); _unlockedNodes.Clear(); }
        private static void AddRange(HashSet<string> target, IReadOnlyList<string> ids) { if (ids != null) for (int i = 0; i < ids.Count; i++) if (WorldMapStableIdUtility.IsStableId(ids[i])) target.Add(ids[i]); }
    }

    public readonly struct WorldMapDiscoverySnapshot
    {
        public WorldMapDiscoverySnapshot(IReadOnlyList<string> discoveredCellIds, IReadOnlyList<string> visitedAnchorIds, IReadOnlyList<string> unlockedFastTravelNodeIds)
        {
            DiscoveredCellIds = Copy(discoveredCellIds); VisitedAnchorIds = Copy(visitedAnchorIds); UnlockedFastTravelNodeIds = Copy(unlockedFastTravelNodeIds);
        }
        public IReadOnlyList<string> DiscoveredCellIds { get; }
        public IReadOnlyList<string> VisitedAnchorIds { get; }
        public IReadOnlyList<string> UnlockedFastTravelNodeIds { get; }

        private static string[] Copy(IReadOnlyList<string> src)
        {
            if (src == null || src.Count == 0) return Array.Empty<string>();
            var r = new string[src.Count];
            for (int i = 0; i < src.Count; i++) r[i] = src[i] ?? string.Empty;
            return r;
        }
    }
}
