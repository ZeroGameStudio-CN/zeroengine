using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>线性行程图。在主地图裁切或分块尚未驻留时仍可标出全程和当前点，无须持有地图几何。</summary>
    public sealed class MapRouteRibbon
    {
        private readonly float[] _locations;
        private readonly Graphic[] _stops;
        private readonly RectTransform _location;
        private readonly float _width;
        private readonly Color _pending, _visited, _current;

        public MapRouteRibbon(float[] locations, Graphic[] stops, RectTransform location, float width,
            Color pending, Color visited, Color current)
        {
            if (locations == null || locations.Length < 2 || stops == null || stops.Length != locations.Length)
                throw new ArgumentException("Each stop needs a location.");
            if (!location || !float.IsFinite(width) || width <= 0) throw new ArgumentException("Invalid marker.");
            for (int i = 0; i < locations.Length; i++)
                if (!stops[i] || !float.IsFinite(locations[i]) || i > 0 && locations[i - 1] >= locations[i])
                    throw new ArgumentException("Stops must be in travel order.");
            _locations = (float[])locations.Clone();
            _stops = (Graphic[])stops.Clone();
            _location = location;
            _width = width;
            _pending = pending;
            _visited = visited;
            _current = current;
        }

        public void Draw(float position, int current, IReadOnlyList<bool> visited)
        {
            if (!float.IsFinite(position)) throw new ArgumentOutOfRangeException(nameof(position));
            if (current < 0 || current >= _stops.Length || visited == null || visited.Count != _stops.Length)
                throw new ArgumentException("Invalid itinerary.");
            for (int i = 0; i < _stops.Length; i++)
            {
                Color color = i == current ? _current : visited[i] ? _visited : _pending;
                if (_stops[i].color != color) _stops[i].color = color;
            }
            var p = _location.anchoredPosition;
            p.x = Project(position, _locations) * _width - _width * .5f;
            _location.anchoredPosition = p;
        }

        /// <summary>把按里程排序的位置映射到等距刻度之间。</summary>
        public static float Project(float position, IReadOnlyList<float> stations)
        {
            if (stations == null || stations.Count < 2 || !float.IsFinite(position))
                throw new ArgumentException("Invalid route.");
            int segment = 0;
            for (int i = 0; i < stations.Count; i++)
            {
                if (!float.IsFinite(stations[i]) || i > 0 && stations[i - 1] >= stations[i])
                    throw new ArgumentException("Invalid station order.");
                if (position >= stations[i] && i < stations.Count - 1) segment = i;
            }
            return (segment + Mathf.InverseLerp(stations[segment], stations[segment+1], position)) / (stations.Count - 1);
        }
    }
}
