using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.World.Map
{
    public interface IMinimapAnchor
    {
        string AnchorId { get; }
        string DisplayName { get; }
    }

    /// <summary>Stable marker identity is resolved once on first use. The transform remains live.</summary>
    public abstract class MinimapSceneMarker : MonoBehaviour
    {
        [SerializeField] private string _markerId;
        [SerializeField] private string _worldGraphId;
        [SerializeField] private string _cellId;
        [SerializeField] private string _anchorId;
        [SerializeField] private string _label;
        [SerializeField] private int _priority;
        [SerializeField] private WorldMapMarkerVisibility _worldMapVisibility = WorldMapMarkerVisibility.Always;
        [SerializeField] private bool _alwaysVisible = true;
        [SerializeField, Range(1f, 100f)] private float _visibleRange = 50f;
        private string _resolvedId;
        private string _anchor;
        private string _caption;

        protected abstract string IdPrefix { get; }
        protected abstract WorldMapMarkerCategory Category { get; }
        public string WorldGraphId => _worldGraphId?.Trim() ?? string.Empty;
        public string CellId => _cellId?.Trim() ?? string.Empty;
        public string AnchorId { get { Resolve(); return _anchor; } }
        public string MarkerId { get { Resolve(); return _resolvedId; } }
        public string Label { get { Resolve(); return _caption; } }
        public int Priority => _priority;
        public WorldMapMarkerVisibility WorldMapVisibility => _worldMapVisibility;
        public bool AlwaysVisible => _alwaysVisible;
        public float VisibleRange => _visibleRange;
        public bool IsVisibleFrom(Vector3 viewer) =>
            _alwaysVisible || (viewer - transform.position).sqrMagnitude <= _visibleRange * _visibleRange;

        public void InvalidateIdentity() => _resolvedId = null;
        protected virtual void OnValidate() => InvalidateIdentity();

        private void Resolve()
        {
            if (_resolvedId != null) return;
            var source = GetComponent<IMinimapAnchor>();
            var anchor = _anchorId?.Trim();
            if (!WorldMapStableIdUtility.IsStableId(anchor)) anchor = source?.AnchorId?.Trim();
            _anchor = WorldMapStableIdUtility.IsStableId(anchor) ? anchor : string.Empty;
            string id = _markerId?.Trim();
            _resolvedId = WorldMapStableIdUtility.IsStableId(id) ? id :
                WorldMapStableIdUtility.CreateStableId(IdPrefix, _anchor.Length > 0 ? _anchor : gameObject.name);
            _caption = _label?.Trim();
            if (string.IsNullOrEmpty(_caption) && source != null && source.AnchorId?.Trim() == _anchor)
                _caption = source.DisplayName?.Trim();
            if (string.IsNullOrEmpty(_caption)) _caption = gameObject.name?.Trim() ?? _anchor;
        }

        public WorldMapMarkerDefinition ToWorldMapMarkerDefinition()
        {
            Resolve();
            var pose = transform;
            return new WorldMapMarkerDefinition(_resolvedId, Category, WorldGraphId, CellId, _anchor, _caption,
                pose.position, pose.rotation, _priority, _worldMapVisibility);
        }
    }

    /// <summary>
    /// A live view can submit already sampled positions without creating objects per marker.
    /// BeginFrame starts an empty batch and tracks the current session. Detach on disable.
    /// </summary>
    public sealed class MinimapMarkerBatch : IWorldMapMarkerProvider
    {
        private readonly List<WorldMapMarkerDefinition> _markers = new List<WorldMapMarkerDefinition>();
        private WorldMapState _owner;
        private string _graph;
        private string _cell;

        public void BeginFrame(WorldMapState state)
        {
            _markers.Clear();
            if (_owner != state)
            {
                _owner?.MarkerRegistry.UnregisterProvider(this);
                _owner = state;
                _owner?.MarkerRegistry.RegisterProvider(this);
            }
            _graph = state?.WorldGraphId;
            _cell = state?.ActiveCellId;
        }

        public void Add(string markerId, WorldMapMarkerCategory category, Vector3 position, int priority = 0)
        {
            if (_owner == null) return;
            _markers.Add(new WorldMapMarkerDefinition(markerId, category, _graph, _cell, "", "",
                position, Quaternion.identity, priority));
        }

        public void CollectMarkers(List<WorldMapMarkerDefinition> results)
        {
            if (_owner != null && _owner.WorldGraphId == _graph && _owner.ActiveCellId == _cell)
                results.AddRange(_markers);
        }

        public void Detach() => BeginFrame(null);
    }

    /// <summary>Per-scope registrations. Only explicitly requested enumerations snapshot the membership.</summary>
    public sealed class MinimapMarkerSet<T> : IWorldMapMarkerProvider where T : MinimapSceneMarker
    {
        private readonly HashSet<T> _markers = new HashSet<T>();
        public void Register(T marker)
        {
            if (!marker) return;
            marker.InvalidateIdentity();
            _markers.Add(marker);
        }

        public void Unregister(T marker) => _markers.Remove(marker);

        public IEnumerable<T> Active()
        {
            var items = new List<T>(_markers.Count);
            foreach (var marker in _markers)
                if (marker && marker.isActiveAndEnabled) items.Add(marker);
            return items;
        }

        public void CollectMarkers(List<WorldMapMarkerDefinition> results) => CollectMarkers(results, null);

        public void CollectMarkers(ICollection<WorldMapMarkerDefinition> results, Transform viewer)
        {
            foreach (var marker in _markers)
                if (marker && marker.isActiveAndEnabled && (!viewer || marker.IsVisibleFrom(viewer.position)))
                    results.Add(marker.ToWorldMapMarkerDefinition());
        }

        public bool TryCollect(List<WorldMapMarkerDefinition> results, out string error,
            WorldMapMarkerFilter filter = default, WorldMapDiscoveryState discovery = null)
        {
            var registry = new WorldMapMarkerRegistry();
            registry.RegisterProvider(this);
            return registry.TryCollectMarkers(results, out error, filter, discovery);
        }
    }
}
