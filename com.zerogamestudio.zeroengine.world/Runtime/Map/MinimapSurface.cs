using UnityEngine;

namespace ZeroEngine.World.Map
{
    /// <summary>One display lifecycle for a live camera or a borrowed chart. The host supplies UI and input.</summary>
    [DisallowMultipleComponent]
    public abstract class MinimapSurface : MonoBehaviour, IMinimapSurface
    {
        [SerializeField] private Material _skin;
        [SerializeField] private bool _enableScrollZoom = true;
        [SerializeField, Range(.1f, 2f)] private float _zoomSpeed = .5f;
        [SerializeField] private MinimapCameraSource _controller;
        [SerializeField] private WorldMapMarkerCategory[] _markerFilterCategories;
        [SerializeField] private string _selectedMarkerId;
        private MinimapPresentation _bound;
        private bool _chart;
        private string _lastSnapshotError;
        private WorldMapMarkerFilter _markerFilter;

        public string SelectedMarkerId => _bound?.Viewport.SelectedMarkerId ?? _selectedMarkerId ?? string.Empty;
        public string LastSnapshotError => _lastSnapshotError ?? string.Empty;
        public bool IsDrawing { get; private set; }
        public Transform FollowTarget => !_chart && _controller ? _controller.TargetTransform : null;
        protected abstract bool OutputReady { get; }
        protected abstract void SetOutput(Texture texture, Material material);
        protected abstract void SetOutputVisible(bool visible);
        protected virtual MinimapCameraSource ResolveSource() => null;
        protected virtual float ReadScroll() => 0;
        protected virtual void RegisterLiveDisplay() { }
        protected virtual void UnregisterLiveDisplay() { }

        protected virtual void OnEnable()
        {
            RefreshMarkerFilter();
            Show(false);
            if (!_chart) RegisterLiveDisplay();
        }

        protected virtual void Start()
        {
            if (!_chart) RegisterLiveDisplay();
        }

        protected virtual void OnDisable()
        {
            Show(false);
            if (!_chart && _controller) _controller.Detach(this);
        }

        protected virtual void OnDestroy()
        {
            if (!_chart) UnregisterLiveDisplay();
            _bound = null;
        }

        private void Show(bool visible)
        {
            IsDrawing = visible && OutputReady;
            if (OutputReady) SetOutputVisible(IsDrawing);
        }

        public void BindChart(MinimapPresentation presentation, Texture chart, Bounds bounds)
        {
            if (presentation == null) throw new System.ArgumentNullException(nameof(presentation));
            if (!OutputReady) throw new System.InvalidOperationException("Missing minimap output.");
            presentation.Bind(_skin, chart, bounds);
            if (!_chart)
            {
                if (_controller) _controller.Detach(this);
                if (isActiveAndEnabled) UnregisterLiveDisplay();
            }
            _controller = null;
            _chart = true;
            BindImage(presentation, chart);
        }

        private void BindImage(MinimapPresentation map, Texture background)
        {
            _bound = map;
            SetOutput(background, map.Material);
        }

        private bool AcquireLive()
        {
            if (!_controller || !_controller.isActiveAndEnabled) _controller = ResolveSource();
            if (!_controller || !_controller.TryPresent(this, out var map)) return false;
            if (_bound != map || !map.Material)
            {
                var texture = _controller.GetRenderTexture();
                map.Bind(_skin, texture);
                map.Viewport.SelectMarker(_selectedMarkerId);
                BindImage(map, texture);
            }
            return true;
        }

        protected virtual void LateUpdate()
        {
            if (!OutputReady || !_skin)
            {
                if (!_chart && _controller) _controller.Detach(this);
                Show(false);
                return;
            }
            if ((!_chart && !AcquireLive()) || _bound == null)
            {
                Show(false);
                return;
            }
            if (_enableScrollZoom && _bound.IsVisible)
            {
                float scroll = ReadScroll();
                if (Mathf.Abs(scroll) > .01f)
                {
                    _bound.Scroll(scroll, _zoomSpeed * 10f);
                    if (!_chart) _controller.SetZoom(_bound.Viewport.Zoom);
                }
            }
            Show(_bound.Draw(_markerFilter));
            _lastSnapshotError = _bound.LastError;
        }

        public void SelectMarker(string markerId)
        {
            _selectedMarkerId = WorldMapStableIdUtility.IsStableId(markerId) ? markerId : string.Empty;
            if (_chart) _bound.Viewport.SelectMarker(_selectedMarkerId);
            else
            {
                if (!_controller) _controller = ResolveSource();
                if (_controller) _controller.ViewportState.SelectMarker(_selectedMarkerId);
            }
            UpdateWorldMapSnapshot();
        }

        public void SetMarkerFilter(WorldMapMarkerCategory[] categories)
        {
            _markerFilterCategories = categories == null || categories.Length == 0
                ? null : (WorldMapMarkerCategory[])categories.Clone();
            RefreshMarkerFilter();
            UpdateWorldMapSnapshot();
        }

        private void RefreshMarkerFilter() => _markerFilter = new WorldMapMarkerFilter(_markerFilterCategories);

        private WorldMapViewSnapshot UpdateWorldMapSnapshot()
        {
            if (_chart)
            {
                _bound.TryBuildSnapshot(out var chart, out _lastSnapshotError, _markerFilter);
                return chart;
            }
            if (!_controller) _controller = ResolveSource();
            if (!_controller || !_controller.isActiveAndEnabled)
            {
                _lastSnapshotError = "Minimap controller is missing.";
                return default;
            }
            _controller.TryBuildWorldMapSnapshot(out var snapshot, out _lastSnapshotError, _markerFilter);
            return snapshot;
        }

        public WorldMapViewSnapshot LastSnapshot => UpdateWorldMapSnapshot();
    }
}
