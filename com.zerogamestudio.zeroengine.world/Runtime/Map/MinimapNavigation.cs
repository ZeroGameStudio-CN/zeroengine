using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.World.Map
{
    public enum MinimapCue { Hidden, Map, World, MapAndWorld }

    /// <summary>Automatic preserves target-driven behavior. Persistent and Hidden
    /// define the resting dial state independently of nearby world cues.</summary>
    public enum MinimapDisplayMode { Automatic, Persistent, Hidden }

    /// <summary>
    /// Optional navigation for one surface. Poll markers at the host's cadence and evaluate
    /// the display on each frame. The host supplies a priority rule, labels, input and artwork.
    /// </summary>
    public sealed class MinimapNavigation : IDisposable, IWorldMapMarkerProvider
    {
        private readonly MinimapSurface _surface;
        private readonly string _pinId;
        private readonly List<WorldMapMarkerDefinition> _markers = new List<WorldMapMarkerDefinition>();
        private MinimapPresentation _map;
        private string _graph, _cell, _owned, _dismissed;
        private WorldMapMarkerDefinition _pin;
        private bool _near, _disposed;
        private MinimapDisplayMode _displayMode;

        public MinimapNavigation(MinimapSurface surface, string waypointId)
        {
            if (!surface) throw new ArgumentNullException(nameof(surface));
            if (!WorldMapStableIdUtility.IsStableId(waypointId))
                throw new ArgumentException("Expected a stable, reserved waypoint id.", nameof(waypointId));
            _surface = surface;
            _pinId = waypointId;
        }

        public WorldMapMarkerDefinition Target { get; private set; }
        public bool HasPin => _pin.IsValid && IsCurrent;
        public bool Manual { get; private set; }
        public MinimapCue Cue { get; private set; }
        public bool MapVisible => Cue == MinimapCue.Map || Cue == MinimapCue.MapAndWorld;
        public bool WorldCueVisible => Cue == MinimapCue.World || Cue == MinimapCue.MapAndWorld;
        public bool DetailsVisible => MapVisible && Manual;

        /// <summary>Owned by the host. A load, suspension or change of cell
        /// clears temporary details without changing this preference.</summary>
        public MinimapDisplayMode DisplayMode
        {
            get => _displayMode;
            set
            {
                if (_displayMode == value) return;
                _displayMode = value;
                _dismissed = null;
                Suspend();
            }
        }

        public string LastError { get; private set; } = string.Empty;
        private bool IsCurrent => _map != null && _map.State.WorldGraphId == _graph && _map.State.ActiveCellId == _cell;

        public void CollectMarkers(List<WorldMapMarkerDefinition> results)
        {
            if (HasPin) results.Add(_pin);
        }

        /// <summary>External selections take precedence. Positive ranks opt markers in.
        /// Ties preserve the registry's draw priority, including its deterministic ID order.</summary>
        public bool Refresh(Vector3 viewer, float arrivalRadius, Func<WorldMapMarkerDefinition, int> rank)
        {
            if (_disposed) return false;
            if (!_surface)
            {
                Reset();
                return false;
            }
            var map = _surface.ReadPresentation();
            if (map != _map || !IsCurrent)
            {
                Reset();
                if (map == null) return false;
                _map = map;
                _graph = map.State.WorldGraphId;
                _cell = map.State.ActiveCellId;
            }
            if (HasPin && Within(_pin.WorldPosition, viewer, arrivalRadius)) ClearPin();

            bool ok = map.State.MarkerRegistry.TryCollectMarkers(_markers, out var error, _surface.Filter, map.State.Discovery);
            // A conflicting provider must not leave an invisible pin that the user can no longer clear.
            if (!ok) ClearPin();
            LastError = error ?? string.Empty;
            string selected = _surface.ReadSelection(map);
            string external = selected == _owned ? string.Empty : selected;
            if (!string.IsNullOrEmpty(external)) _owned = null;
            var best = ok ? Pick(external, rank) : default;
            if (Target.MarkerId != best.MarkerId)
            {
                _near = false;
                _dismissed = null;
            }
            Target = best;
            if (string.IsNullOrEmpty(external) && selected != (best.MarkerId ?? string.Empty))
            {
                _owned = best.MarkerId;
                _surface.WriteSelection(map, _owned);
            }
            return ok;
        }

        private WorldMapMarkerDefinition Pick(string external, Func<WorldMapMarkerDefinition, int> rank)
        {
            int highest = 0;
            WorldMapMarkerDefinition best = default;
            for (int i = _markers.Count - 1; i >= 0; --i)
            {
                var marker = _markers[i];
                if ((!string.IsNullOrEmpty(marker.WorldGraphId) && marker.WorldGraphId != _graph) ||
                    (!string.IsNullOrEmpty(marker.CellId) && marker.CellId != _cell) ||
                    !(marker.WorldPosition.sqrMagnitude < float.PositiveInfinity)) continue;
                if (!string.IsNullOrEmpty(external))
                {
                    if (marker.MarkerId == external) return marker;
                    continue;
                }
                if (HasPin && marker.MarkerId == _pinId) return marker;
                int score = rank?.Invoke(marker) ?? 0;
                if (score <= highest) continue;
                best = marker;
                highest = score;
            }
            return best;
        }

        /// <summary>Toggle a session-only waypoint at a signed dial coordinate from the displayed frame.</summary>
        public bool TogglePin(Vector2 point, int priority = 100)
        {
            if (_disposed || !_surface || !IsCurrent || !_surface.TryWorldPoint(point, out var world) ||
                _surface.ReadPresentation() != _map) return false;
            if (HasPin)
            {
                ClearPin();
                return true;
            }
            string selected = _surface.ReadSelection(_map);
            if (!string.IsNullOrEmpty(selected) && selected != _owned) return false;
            foreach (var marker in _markers)
                if (marker.MarkerId == _pinId) return false;
            if (!_map.State.MarkerRegistry.RegisterProvider(this)) return false;
            _pin = new WorldMapMarkerDefinition(_pinId, WorldMapMarkerCategory.Waypoint, _graph, _cell,
                string.Empty, string.Empty, world, Quaternion.identity, priority);
            return true;
        }

        public void ClearPin()
        {
            if (!_pin.IsValid) return;
            _map?.State.MarkerRegistry.UnregisterProvider(this);
            _pin = default;
            if (_owned == _pinId) ReleaseSelection();
            if (Target.MarkerId == _pinId) Target = default;
        }

        /// <summary>Toggle map visibility in automatic mode. With a fixed preference,
        /// toggle details and temporarily reveal a hidden dial without changing the preference.</summary>
        public void ToggleMap()
        {
            if (_disposed) return;
            if (DisplayMode != MinimapDisplayMode.Automatic)
            {
                Manual = !Manual;
                return;
            }
            Manual = Cue != MinimapCue.Map;
            _dismissed = Manual ? null : Target.MarkerId;
        }

        /// <summary>The projected anchor is in camera viewport units. Z must be positive
        /// and XY must fit the host's safe area before showing a nearby target.</summary>
        public MinimapCue Evaluate(Vector3 viewer, Vector3 projected, Rect safeArea, float nearRadius, float hysteresis)
        {
            if (_disposed || !_surface) return Cue = MinimapCue.Hidden;
            bool automatic = DisplayMode == MinimapDisplayMode.Automatic;
            if (automatic && Manual) return Cue = MinimapCue.Map;
            bool showMap = DisplayMode == MinimapDisplayMode.Persistent || Manual;
            if (!IsCurrent || !Target.IsValid)
                return Cue = showMap ? MinimapCue.Map : MinimapCue.Hidden;
            float distance = nearRadius + (_near ? Mathf.Max(0f, hysteresis) : 0f);
            _near = projected.z > 0f && projected.z < float.PositiveInfinity &&
                safeArea.Contains(new Vector2(projected.x, projected.y)) && Within(viewer, Target.WorldPosition, distance);
            if (_near) return Cue = showMap ? MinimapCue.MapAndWorld : MinimapCue.World;
            if (automatic) showMap = _dismissed != Target.MarkerId;
            return Cue = showMap ? MinimapCue.Map : MinimapCue.Hidden;
        }

        private static bool Within(Vector3 a, Vector3 b, float radius)
        {
            if (!(radius > 0f && radius < float.PositiveInfinity)) return false;
            float x = a.x - b.x, z = a.z - b.z;
            return x * x + z * z <= radius * radius;
        }

        /// <summary>Yield the screen to other UI without removing a location pin.</summary>
        public void Suspend()
        {
            Manual = _near = false;
            Cue = MinimapCue.Hidden;
        }

        private void ReleaseSelection()
        {
            if (_surface && _map != null && !string.IsNullOrEmpty(_owned))
                _surface.ReleaseSelection(_map, _owned);
            _owned = null;
        }

        public void Reset()
        {
            Suspend();
            ClearPin();
            ReleaseSelection();
            _markers.Clear();
            _graph = _cell = _dismissed = null;
            _map = null;
            Target = default;
            LastError = string.Empty;
        }

        public void Dispose()
        {
            Reset();
            _disposed = true;
        }
    }
}
