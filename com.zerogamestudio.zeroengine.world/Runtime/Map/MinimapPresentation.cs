using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.World.Map
{
    /// <summary>A shared HUD can bind a chart in place of its usual camera feed.</summary>
    public interface IMinimapSurface
    {
        void BindChart(MinimapPresentation presentation, Texture chart, Bounds bounds);
    }

    /// <summary>
    /// One session, one square map. The caller owns the source texture, camera, marker providers and skin.
    /// A presentation owns only its material instance. No UI framework or input dependency.
    /// </summary>
    public sealed class MinimapPresentation : IDisposable
    {
        public const int Capacity = 32;
        public const float Edge = 0.85f;
        private static readonly int RegionId = Shader.PropertyToID("_MapRegion");
        private static readonly int PoseId = Shader.PropertyToID("_MapPose");
        private static readonly int PinsId = Shader.PropertyToID("_MapPins");
        private static readonly int CountId = Shader.PropertyToID("_MapPinCount");
        private static readonly int OpacityId = Shader.PropertyToID("_MapOpacity");

        private readonly List<WorldMapMarkerDefinition> _markers = new List<WorldMapMarkerDefinition>(Capacity);
        private readonly Vector4[] _pins = new Vector4[Capacity];
        private readonly WorldMapViewModel _model;
        private Bounds? _chart;
        private bool _disposed;
        private Vector2 _heading = Vector2.up;

        public WorldMapState State { get; }
        public WorldMapViewportState Viewport { get; }
        public Material Material { get; private set; }
        public float Opacity { get; set; } = 1f;
        public bool Visible { get; set; } = true;
        public bool IsVisible => !_disposed && Visible && Opacity > 0.01f;
        public int Count { get; private set; }
        public int Overflow { get; private set; }
        public string LastError { get; private set; } = string.Empty;
        public Vector2 Heading => _heading;
        public Vector4 Region { get; private set; }
        public Vector4 Pin(int index) => index >= 0 && index < Count
            ? _pins[index] : throw new ArgumentOutOfRangeException(nameof(index));

        public MinimapPresentation(WorldMapState state, WorldMapViewportState viewport)
        {
            State = state ?? throw new ArgumentNullException(nameof(state));
            Viewport = viewport ?? throw new ArgumentNullException(nameof(viewport));
            _model = new WorldMapViewModel(state);
        }

        public void Bind(Material skin, Texture background, Bounds? chart = null)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MinimapPresentation));
            if (!skin) throw new ArgumentNullException(nameof(skin));
            if (!background) throw new ArgumentNullException(nameof(background));
            if (chart.HasValue && !MinimapChart.Valid(chart.Value))
                throw new ArgumentException("Invalid map bounds.", nameof(chart));
            ReleaseMaterial();
            _chart = chart;
            Material = new Material(skin) { hideFlags = HideFlags.DontSave, mainTexture = background };
            Material.SetFloat(OpacityId, 0f);
        }

        public void SetPose(Vector3 center, Vector2 direction, float yaw = 0f)
        {
            if (!Finite(center.x) || !Finite(center.z) || !Finite(yaw))
                throw new ArgumentException("Non-finite minimap pose.");
            Viewport.SetCenter(center);
            Viewport.SetRotationDegrees(yaw);
            if (Finite(direction.x) && Finite(direction.y) && direction.sqrMagnitude > 0.000001f)
                _heading = direction.normalized;
        }

        public void Scroll(float delta, float step)
        {
            if (IsVisible && Finite(delta) && Finite(step) && Mathf.Abs(delta) > 0.01f && step > 0f)
                Viewport.ZoomBy(delta > 0f ? -step : step);
        }

        public bool TryBuildSnapshot(out WorldMapViewSnapshot snapshot, out string error,
            WorldMapMarkerFilter filter = default, bool includeOutOfBounds = false) =>
            _model.TryBuildSnapshot(Viewport, out snapshot, out error, filter, includeOutOfBounds: includeOutOfBounds);

        // The camera and marker projection use exactly the same pose, even on a teleport or zoom frame.
        // A missing RT must never turn the minimap into a second full-screen camera.
        public void ApplyCamera(Camera camera, RenderTexture target, float height, int layerMask)
        {
            if (!camera) return;
            bool active = IsVisible && target && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null;
            if (!active && camera.enabled) camera.enabled = false;
            var texture = active ? target : null;
            if (camera.targetTexture != texture) camera.targetTexture = texture;
            camera.orthographic = true;
            camera.orthographicSize = Viewport.Zoom;
            camera.aspect = 1f;
            if (layerMask != 0) camera.cullingMask = layerMask;
            camera.transform.SetPositionAndRotation(Viewport.CenterWorldPosition + Vector3.up * height,
                Quaternion.Euler(90f, Viewport.RotationDegrees, 0f));
            if (active && !camera.enabled) camera.enabled = true;
        }

        // XY is the signed position in the dial. Z is WorldMapMarkerCategory. W = normal (0),
        // selected (1) or edge pointer (2). The selected point always has first claim on capacity.
        public bool Prepare(WorldMapMarkerFilter filter = default)
        {
            Count = Overflow = 0;
            LastError = string.Empty;
            if (!IsVisible) return false;
            var center = Viewport.CenterWorldPosition;
            if (!Finite(center.x) || !Finite(center.z) || !Finite(Viewport.Zoom) || Viewport.Zoom <= 0 ||
                !Finite(Viewport.RotationDegrees) || !Finite(Opacity))
                return Fail("Invalid minimap viewport.");
            Region = new Vector4(.5f, .5f, .5f, .5f);
            if (_chart.HasValue)
            {
                var bounds = _chart.Value;
                var mapper = new WorldMapCoordinateMapper(bounds);
                mapper.TryWorldToNormalized(center, out var uv);
                Region = new Vector4(uv.x, uv.y, Viewport.Zoom / bounds.size.x, Viewport.Zoom / bounds.size.z);
            }
            if (!State.MarkerRegistry.TryCollectMarkers(_markers, out var error, filter, State.Discovery))
                return Fail(error);

            int selected = -1;
            for (int i = 0; i < _markers.Count; i++)
            {
                var marker = _markers[i];
                if (marker.WorldGraphId.Length != 0 && State.WorldGraphId.Length != 0 &&
                    marker.WorldGraphId != State.WorldGraphId) continue;
                if (marker.MarkerId == Viewport.SelectedMarkerId) { selected = i; continue; }
                Add(marker, false);
            }
            if (selected >= 0) Add(_markers[selected], true);
            return true;
        }

        private bool Fail(string error)
        {
            LastError = error;
            return false;
        }

        private void Add(WorldMapMarkerDefinition marker, bool selected)
        {
            Viewport.TryWorldToNormalized(marker.WorldPosition, out var normalized);
            Vector2 point = normalized * 2f - Vector2.one;
            if (!Finite(point.x) || !Finite(point.y)) return;
            bool outside = point.sqrMagnitude > Edge * Edge;
            if (outside && !selected) return;
            if (outside) point = point.normalized * Edge;
            // Registry order is ascending priority. Keep the most important entries and paint them last.
            if (Count == Capacity)
            {
                Overflow++;
                Array.Copy(_pins, 1, _pins, 0, Capacity - 1);
                Count--;
            }
            _pins[Count++] = new Vector4(point.x, point.y, (int)marker.Category, outside ? 2 : selected ? 1 : 0);
        }

        public bool Draw(WorldMapMarkerFilter filter = default)
        {
            bool ready = Prepare(filter);
            if (!Material) return false;
            Material.SetFloat(OpacityId, ready ? Mathf.Clamp01(Opacity) : 0f);
            Material.SetInt(CountId, Count);
            if (!ready) return false;
            float radians = Viewport.RotationDegrees * Mathf.Deg2Rad;
            Vector2 rotation = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
            Vector2 heading = new Vector2(rotation.x * _heading.x - rotation.y * _heading.y,
                rotation.y * _heading.x + rotation.x * _heading.y);
            if (!_chart.HasValue) rotation = Vector2.right; // Camera image already follows yaw.
            Material.SetVector(RegionId, Region);
            Material.SetVector(PoseId, new Vector4(heading.x, heading.y, rotation.x, rotation.y));
            Material.SetVectorArray(PinsId, _pins);
            return true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private void ReleaseMaterial()
        {
            if (Material)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(Material);
                else UnityEngine.Object.DestroyImmediate(Material);
            }
            Material = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Count = Overflow = 0;
            _markers.Clear();
            ReleaseMaterial();
        }
    }
}
