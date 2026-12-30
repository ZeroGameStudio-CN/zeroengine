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
    /// Optional collision policy for one category. Radii are fractions of the map radius.
    /// The default value leaves all categories unmodified.
    /// </summary>
    public readonly struct MinimapPinLayout
    {
        public WorldMapMarkerCategory Category { get; }
        public int EmphasisPriority { get; }
        public int OrdinaryLimit { get; }
        public float OrdinaryRadius { get; }
        public float EmphasisRadius { get; }
        public float CenterRadius { get; }
        public float OtherRadius { get; }
        public bool Enabled => OrdinaryRadius > 0;

        public MinimapPinLayout(WorldMapMarkerCategory category, int emphasisPriority, int ordinaryLimit,
            float ordinaryRadius, float emphasisRadius, float centerRadius, float otherRadius)
        {
            if (ordinaryLimit < 0 || ordinaryLimit > MinimapPresentation.Capacity)
                throw new ArgumentOutOfRangeException(nameof(ordinaryLimit));
            if (!(ordinaryRadius > 0 && ordinaryRadius <= MinimapPresentation.Edge))
                throw new ArgumentOutOfRangeException(nameof(ordinaryRadius));
            if (!(emphasisRadius >= ordinaryRadius && emphasisRadius <= MinimapPresentation.Edge))
                throw new ArgumentOutOfRangeException(nameof(emphasisRadius));
            if (!(centerRadius >= 0 && centerRadius <= 1))
                throw new ArgumentOutOfRangeException(nameof(centerRadius));
            if (!(otherRadius >= 0 && otherRadius <= 1))
                throw new ArgumentOutOfRangeException(nameof(otherRadius));
            Category = category;
            EmphasisPriority = emphasisPriority;
            OrdinaryLimit = ordinaryLimit;
            OrdinaryRadius = ordinaryRadius;
            EmphasisRadius = emphasisRadius;
            CenterRadius = centerRadius;
            OtherRadius = otherRadius;
        }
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
        private static readonly int StylesId = Shader.PropertyToID("_MapPinStyles");
        private static readonly int CountId = Shader.PropertyToID("_MapPinCount");
        private static readonly int OpacityId = Shader.PropertyToID("_MapOpacity");

        private readonly List<WorldMapMarkerDefinition> _markers = new List<WorldMapMarkerDefinition>(Capacity);
        private readonly Vector4[] _pins = new Vector4[Capacity];
        private readonly Vector4[] _styles = new Vector4[Capacity];
        private int _ordinaryCount;
        private bool _sentStyles;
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
        public int Suppressed { get; private set; }
        public MinimapPinLayout PinLayout { get; set; }
        public string LastError { get; private set; } = string.Empty;
        public Vector2 Heading => _heading;
        public Vector4 Region { get; private set; }
        public Vector4 Pin(int index) => index >= 0 && index < Count
            ? _pins[index] : throw new ArgumentOutOfRangeException(nameof(index));

        /// <summary>X is the reserved radius, Y is 1 for an emphasized pin. ZW are reserved.</summary>
        public Vector4 PinStyle(int index) => index >= 0 && index < Count
            ? _styles[index] : throw new ArgumentOutOfRangeException(nameof(index));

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
            Count = Overflow = Suppressed = _ordinaryCount = 0;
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

            // Reserve the selection, then fixed pins, then optional pins. Within each group
            // the registry's stable (priority, id) order determines who gets the space.
            string selected = Viewport.SelectedMarkerId;
            if (!string.IsNullOrEmpty(selected))
            {
                for (int i = _markers.Count - 1; i >= 0; i--)
                    if (_markers[i].MarkerId == selected) { Add(_markers[i], true, false); break; }
            }
            for (int pass = 0; pass < (PinLayout.Enabled ? 2 : 1); pass++)
            {
                for (int i = _markers.Count - 1; i >= 0; i--)
                {
                    var marker = _markers[i];
                    if (marker.MarkerId == selected) continue;
                    bool optional = PinLayout.Enabled && marker.Category == PinLayout.Category;
                    if (optional == (pass == 1)) Add(marker, false, optional);
                }
            }
            // The shader paints high-priority pins last. Keep style and geometry paired.
            for (int i = 0, j = Count - 1; i < j; ++i, --j)
            {
                (_pins[i], _pins[j]) = (_pins[j], _pins[i]);
                (_styles[i], _styles[j]) = (_styles[j], _styles[i]);
            }
            return true;
        }

        private bool Fail(string error)
        {
            LastError = error;
            return false;
        }

        private bool Fits(Vector2 point, float radius)
        {
            float gap = PinLayout.CenterRadius + radius;
            if (point.sqrMagnitude < gap * gap) return false;
            for (int i = 0; i < Count; i++)
            {
                float x = _pins[i].x - point.x, y = _pins[i].y - point.y;
                gap = _styles[i].x + radius;
                if (x * x + y * y < gap * gap) return false;
            }
            return true;
        }

        private void Add(WorldMapMarkerDefinition marker, bool selected, bool optional)
        {
            if (marker.WorldGraphId.Length != 0 && State.WorldGraphId.Length != 0 &&
                marker.WorldGraphId != State.WorldGraphId) return;
            Viewport.TryWorldToNormalized(marker.WorldPosition, out var normalized);
            Vector2 point = normalized * 2f - Vector2.one;
            if (!Finite(point.x) || !Finite(point.y)) return;
            bool outside = point.sqrMagnitude > Edge * Edge;
            if (outside && !selected) return;
            if (outside) point = point.normalized * Edge;
            if (Count == Capacity) { Overflow++; return; }
            bool emphasized = PinLayout.Enabled && marker.Category == PinLayout.Category &&
                              marker.Priority >= PinLayout.EmphasisPriority;
            float radius = PinLayout.OtherRadius;
            if (optional)
            {
                radius = emphasized ? PinLayout.EmphasisRadius : PinLayout.OrdinaryRadius;
                if ((!emphasized && _ordinaryCount >= PinLayout.OrdinaryLimit) || !Fits(point, radius))
                {
                    Suppressed++;
                    return;
                }
                if (!emphasized) _ordinaryCount++;
            }
            _styles[Count] = new Vector4(radius, emphasized ? 1f : 0f, 0, 0);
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
            // Clear the entire buffer when a skin stops using styles. A later frame can
            // contain more pins than this one and must not inherit old emphasis bits.
            if (_sentStyles && !PinLayout.Enabled) Array.Clear(_styles, 0, Capacity);
            if (PinLayout.Enabled || _sentStyles)
                Material.SetVectorArray(StylesId, _styles);
            _sentStyles = PinLayout.Enabled;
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
            Count = Overflow = Suppressed = _ordinaryCount = 0;
            _markers.Clear();
            ReleaseMaterial();
        }
    }
}
