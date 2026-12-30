using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Map
{
    public sealed class WorldMapMarkerRegistry
    {
        private readonly List<IWorldMapMarkerProvider> _providers = new();
        private readonly List<WorldMapMarkerDefinition> _scratch = new();
        private readonly HashSet<string> _knownIds = new(StringComparer.Ordinal);
        private static readonly IComparer<WorldMapMarkerDefinition> Order =
            Comparer<WorldMapMarkerDefinition>.Create((a, b) => { int d = a.Priority.CompareTo(b.Priority); return d != 0 ? d : StringComparer.Ordinal.Compare(a.MarkerId, b.MarkerId); });
        private string _lastError;

        public IReadOnlyList<IWorldMapMarkerProvider> Providers => _providers;
        public string LastError => _lastError ?? string.Empty;
        public bool RegisterProvider(IWorldMapMarkerProvider provider) { if (provider == null || _providers.Contains(provider)) return false; _providers.Add(provider); return true; }
        public bool UnregisterProvider(IWorldMapMarkerProvider provider) => provider != null && _providers.Remove(provider);
        public void ClearProviders() { _providers.Clear(); _lastError = string.Empty; }

        public bool TryCollectMarkers(List<WorldMapMarkerDefinition> results, out string error, WorldMapMarkerFilter filter = default, WorldMapDiscoveryState discoveryState = null)
        {
            if (results == null) { _lastError = error = "Marker result list is null."; return false; }
            results.Clear(); _scratch.Clear();
            for (int i = 0; i < _providers.Count; i++) _providers[i]?.CollectMarkers(_scratch);
            _knownIds.Clear(); _scratch.Sort(Order);
            foreach (var m in _scratch)
            {
                if (!WorldMapStableIdUtility.IsStableId(m.MarkerId)) { _lastError = error = $"World map marker id '{m.MarkerId}' must use stable lowercase id characters."; results.Clear(); return false; }
                if (!_knownIds.Add(m.MarkerId)) { _lastError = error = $"Duplicate world map marker id '{m.MarkerId}'."; results.Clear(); return false; }
                if (filter.Allows(m, discoveryState)) results.Add(m);
            }
            _lastError = error = string.Empty;
            return true;
        }
    }
}
