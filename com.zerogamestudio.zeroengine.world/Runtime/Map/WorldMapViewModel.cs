using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.World.Map
{
    public readonly struct WorldMapCoordinateMapper
    {
        public WorldMapCoordinateMapper(Bounds worldBounds) { WorldBounds = worldBounds; }
        public Bounds WorldBounds { get; }

        public bool TryWorldToNormalized(Vector3 worldPosition, out Vector2 normalized)
        {
            normalized = default;
            var sz = WorldBounds.size;
            if (sz.x <= 0f || sz.z <= 0f) return false;
            var min = WorldBounds.min;
            normalized = new Vector2((worldPosition.x - min.x) / sz.x, (worldPosition.z - min.z) / sz.z);
            return normalized.x >= 0f && normalized.x <= 1f && normalized.y >= 0f && normalized.y <= 1f;
        }

        public Vector2 WorldToNormalizedClamped(Vector3 worldPosition)
        {
            if (!TryWorldToNormalized(worldPosition, out var n)) { n.x = Mathf.Clamp01(n.x); n.y = Mathf.Clamp01(n.y); }
            return n;
        }
    }

    public readonly struct WorldMapMarkerViewData
    {
        public WorldMapMarkerViewData(WorldMapMarkerDefinition marker, Vector2 normalizedPosition, bool isInViewport, bool isSelected)
        {
            Marker = marker; NormalizedPosition = normalizedPosition; IsInViewport = isInViewport; IsSelected = isSelected;
        }
        public WorldMapMarkerDefinition Marker { get; }
        public Vector2 NormalizedPosition { get; }
        public bool IsInViewport { get; }
        public bool IsSelected { get; }
    }

    public readonly struct WorldMapViewSnapshot
    {
        public WorldMapViewSnapshot(Vector3 centerWorldPosition, float zoom, float rotationDegrees, string selectedMarkerId, IReadOnlyList<WorldMapMarkerViewData> markers)
        {
            CenterWorldPosition = centerWorldPosition; Zoom = zoom; RotationDegrees = rotationDegrees;
            SelectedMarkerId = selectedMarkerId ?? string.Empty;
            if (markers == null || markers.Count == 0) { Markers = Array.Empty<WorldMapMarkerViewData>(); return; }
            var copy = new WorldMapMarkerViewData[markers.Count];
            for (int i = 0; i < markers.Count; i++) copy[i] = markers[i];
            Markers = copy;
        }
        public Vector3 CenterWorldPosition { get; }
        public float Zoom { get; }
        public float RotationDegrees { get; }
        public string SelectedMarkerId { get; }
        public IReadOnlyList<WorldMapMarkerViewData> Markers { get; }
    }

    public sealed class WorldMapViewModel
    {
        private readonly WorldMapState _state;
        private readonly List<WorldMapMarkerDefinition> _markers = new();
        private readonly List<WorldMapMarkerViewData> _viewMarkers = new();

        public WorldMapViewModel(WorldMapState state) { _state = state; }

        public bool TryBuildSnapshot(WorldMapViewportState viewport, out WorldMapViewSnapshot snapshot, out string error,
            WorldMapMarkerFilter filter = default, float aspectRatio = 1f, bool includeOutOfBounds = false)
        {
            snapshot = default;
            if (_state == null) { error = "World map state is null."; return false; }
            if (viewport == null) { error = "World map viewport is null."; return false; }
            if (!_state.MarkerRegistry.TryCollectMarkers(_markers, out error, filter, _state.Discovery)) { _viewMarkers.Clear(); return false; }

            _viewMarkers.Clear();
            for (int i = 0; i < _markers.Count; i++)
            {
                var m = _markers[i];
                bool inView = viewport.TryWorldToNormalized(m.WorldPosition, out var norm, aspectRatio);
                if (!inView) { if (!includeOutOfBounds) continue; norm = viewport.WorldToNormalizedClamped(m.WorldPosition, aspectRatio); }
                _viewMarkers.Add(new(m, norm, inView, m.MarkerId == viewport.SelectedMarkerId));
            }
            snapshot = new(viewport.CenterWorldPosition, viewport.Zoom, viewport.RotationDegrees, viewport.SelectedMarkerId, _viewMarkers);
            error = string.Empty;
            return true;
        }
    }
}
