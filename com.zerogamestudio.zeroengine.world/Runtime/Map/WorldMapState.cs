using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Map
{
    public sealed class WorldMapState
    {
        public WorldMapState(string worldGraphId = null)
        {
            WorldGraphId = worldGraphId ?? string.Empty;
            Discovery = new WorldMapDiscoveryState();
            MarkerRegistry = new WorldMapMarkerRegistry();
        }

        public string WorldGraphId { get; private set; }
        public string ActiveCellId { get; private set; }
        public string ActiveAnchorId { get; private set; }
        public WorldMapDiscoveryState Discovery { get; }
        public WorldMapMarkerRegistry MarkerRegistry { get; }

        public bool ApplyRuntimeLocation(WorldGraphRuntimeLocation location)
        {
            if (!location.IsValid)
            {
                return false;
            }

            WorldGraphId = location.WorldGraphId;
            ActiveCellId = location.CellId;
            ActiveAnchorId = location.AnchorId;
            Discovery.DiscoverCell(location.CellId);
            if (!string.IsNullOrWhiteSpace(location.AnchorId))
            {
                Discovery.VisitAnchor(location.AnchorId);
            }

            return true;
        }

        internal void CopyLocationFrom(WorldMapState source)
        {
            if (ReferenceEquals(source, this)) return;
            WorldGraphId = source?.WorldGraphId ?? string.Empty;
            ActiveCellId = source?.ActiveCellId ?? string.Empty;
            ActiveAnchorId = source?.ActiveAnchorId ?? string.Empty;
            if (source == null) Discovery.Clear();
            else Discovery.RestoreSnapshot(source.Discovery.CaptureSnapshot());
        }

        public void ClearRuntimeLocation()
        {
            ActiveCellId = string.Empty;
            ActiveAnchorId = string.Empty;
        }
    }
}
