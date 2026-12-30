using UnityEngine;

namespace ZeroEngine.World.Map
{
    /// <summary>A session-scoped camera feed. The scene owns the camera and render texture.</summary>
    [DisallowMultipleComponent]
    public abstract class MinimapCameraSource : MonoBehaviour
    {
        [Header("Map camera")]
        [SerializeField] private Camera _minimapCamera;
        [SerializeField] private float _cameraHeight = 50f;
        [SerializeField, Range(10f, 100f)] private float _orthographicSize = 30f;
        [SerializeField] private bool _followPlayer = true;
        [SerializeField] private bool _rotateWithPlayer;
        [SerializeField] private RenderTexture _renderTexture;
        [SerializeField] private LayerMask _cullingMask;

        private MinimapPresentation _presentation;
        private WorldMapState _session;
        private IWorldMapMarkerProvider _provider;
        private MinimapSurface _owner;
        private float _nextRefresh;
        private Vector3 _fixedCenter;
        private bool _capturedCenter;

        public Transform TargetTransform { get; protected set; }
        public WorldMapViewportState ViewportState => Presentation.Viewport;
        public RenderTexture GetRenderTexture() => _renderTexture;
        protected virtual WorldMapState ResolveState() => null;
        protected virtual IWorldMapMarkerProvider CreateProvider() => null;
        protected virtual void RefreshTarget() { }
        protected virtual Vector2 GetHeading()
        {
            var forward = TargetTransform.forward;
            return new Vector2(forward.x, forward.z);
        }

        private MinimapPresentation Presentation
        {
            get
            {
                if (_presentation == null)
                {
                    _session = ResolveState();
                    var state = _session ?? new WorldMapState();
                    _provider = CreateProvider();
                    if (_provider != null && !state.MarkerRegistry.RegisterProvider(_provider))
                        _provider = null; // A borrowed registration must outlive this instance.
                    _presentation = new MinimapPresentation(state,
                        new WorldMapViewportState(Vector3.zero, _orthographicSize, 10f, 100f));
                }
                return _presentation;
            }
        }

        protected virtual void OnEnable()
        {
            _nextRefresh = 0f;
            StopCamera();
        }

        protected virtual void OnDisable() => ResetSession();
        protected virtual void OnDestroy() => ResetSession();
        protected virtual void OnApplicationQuit() => StopCamera();

        protected void ResetSession()
        {
            StopCamera();
            _nextRefresh = 0f;
            _capturedCenter = false;
            _owner = null;
            if (_presentation != null)
            {
                if (_provider != null) _presentation.State.MarkerRegistry.UnregisterProvider(_provider);
                _presentation.Dispose();
            }
            _provider = null;
            _session = null;
            _presentation = null;
        }

        private void StopCamera()
        {
            if (!_minimapCamera) return;
            _minimapCamera.enabled = false;
            if (_minimapCamera.targetTexture == _renderTexture) _minimapCamera.targetTexture = null;
        }

        private MinimapPresentation SyncPose()
        {
            var map = Presentation;
            if (_followPlayer && TargetTransform)
            {
                Vector2 heading = GetHeading();
                bool headingUp = _owner ? _owner.HeadingUp(_rotateWithPlayer) : _rotateWithPlayer;
                map.SetPose(TargetTransform.position, heading,
                    headingUp ? Mathf.Atan2(heading.x, heading.y) * Mathf.Rad2Deg : 0f);
            }
            else
            {
                if (!_capturedCenter)
                {
                    _fixedCenter = _minimapCamera ? _minimapCamera.transform.position : transform.position;
                    _fixedCenter.y = 0;
                    _capturedCenter = true;
                }
                map.SetPose(_fixedCenter, Vector2.up);
            }
            return map;
        }

        // Navigation may need live markers while the map is folded. Never acquire a render owner here.
        internal MinimapPresentation ReadPresentation(MinimapSurface reader)
        {
            if (_owner && _owner != reader && _owner.isActiveAndEnabled) return null;
            RefreshPoseOwner(true);
            return Presentation;
        }

        private void RefreshPoseOwner(bool checkSession = false)
        {
            float now = Time.unscaledTime;
            if (now < _nextRefresh && !checkSession) return;
            if (_presentation != null && ResolveState() != _session) ResetSession();
            if (now < _nextRefresh) return;
            RefreshTarget();
            _nextRefresh = now + .25f;
        }

        internal bool TryPresent(MinimapSurface owner, out MinimapPresentation map)
        {
            map = null;
            if (!isActiveAndEnabled || (_owner && _owner != owner && _owner.isActiveAndEnabled)) return false;
            RefreshPoseOwner();
            _owner = owner;
            if (!_minimapCamera || !_renderTexture ||
                (_followPlayer && (!TargetTransform || !TargetTransform.gameObject.activeInHierarchy)))
            {
                StopCamera();
                return false;
            }
            map = SyncPose();
            owner.PrepareCamera(map);
            _orthographicSize = map.Viewport.Zoom;
            map.ApplyCamera(_minimapCamera, _renderTexture, _cameraHeight, _cullingMask.value);
            return _minimapCamera.enabled;
        }

        internal void Detach(MinimapSurface owner)
        {
            if (_owner != owner) return;
            StopCamera();
            _owner = null;
        }

        public void SetZoom(float size)
        {
            var viewport = ViewportState;
            viewport.SetZoom(size);
            _orthographicSize = viewport.Zoom;
            if (_minimapCamera) _minimapCamera.orthographicSize = viewport.Zoom;
        }

        public void ZoomIn(float amount = 5f) => SetZoom(ViewportState.Zoom - amount);
        public void ZoomOut(float amount = 5f) => SetZoom(ViewportState.Zoom + amount);
        public Vector2 WorldToMinimapNormalized(Vector3 position) =>
            SyncPose().Viewport.WorldToNormalizedClamped(position);
        public bool IsInMinimapBounds(Vector3 position) =>
            SyncPose().Viewport.TryWorldToNormalized(position, out _);

        public bool TryBuildWorldMapSnapshot(out WorldMapViewSnapshot snapshot, out string error,
            WorldMapMarkerFilter filter = default, bool includeOutOfBounds = false) =>
            SyncPose().TryBuildSnapshot(out snapshot, out error, filter, includeOutOfBounds);
    }
}
