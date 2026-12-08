using System;
using UnityEngine;
using Screen = UnityEngine.Device.Screen;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Pure uGUI safe-area adapter supporting per-edge toggles and edge-to-edge background compensation.
    /// Captures baseline anchors on OnEnable and restores them on OnDisable.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class SafeAreaAdapter : MonoBehaviour
    {
        [Header("Safe Area Edges")]
        [SerializeField] private bool adaptLeft = true;
        [SerializeField] private bool adaptRight = true;
        [SerializeField] private bool adaptTop = true;
        [SerializeField] private bool adaptBottom = true;

        [Tooltip("Direct full-stretch background/backdrop children that must still fill the physical screen.")]
        [SerializeField] private RectTransform[] edgeToEdgeRects = Array.Empty<RectTransform>();

        [Header("Debug")]
        [SerializeField] private bool showDebugInfo;

        public event Action<Rect> OnSafeAreaChanged;

        private RectTransform _rectTransform;
        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;
        private ScreenOrientation _lastOrientation;
        private RectTransformSnapshot _rootBaseline;
        private RectTransformSnapshot[] _edgeToEdgeBaselines = Array.Empty<RectTransformSnapshot>();
        private bool _baselineCaptured;

        private void Awake()
        {
            _rectTransform = GetComponent<RectTransform>();
        }

        private void OnEnable()
        {
            if (_rectTransform == null)
                _rectTransform = GetComponent<RectTransform>();

            CaptureBaseline();
            ApplySafeArea();
        }

        private void Start()
        {
            ApplySafeArea();
        }

        private void OnDisable()
        {
            RestoreBaseline();
        }

        private void Update()
        {
            if (_lastSafeArea != Screen.safeArea
                || _lastScreenSize.x != Screen.width
                || _lastScreenSize.y != Screen.height
                || _lastOrientation != Screen.orientation)
            {
                ApplySafeArea();
            }
        }

        public void Refresh()
        {
            ApplySafeArea();
        }

        public void ApplySafeAreaRect(Rect safeArea, Vector2 screenSize)
        {
            if (_rectTransform == null)
                _rectTransform = GetComponent<RectTransform>();
            if (_rectTransform == null)
                return;

            SafeAreaGeometry.CalculateSafeAreaAnchors(
                safeArea,
                screenSize,
                adaptLeft,
                adaptRight,
                adaptTop,
                adaptBottom,
                out Vector2 anchorMin,
                out Vector2 anchorMax);

            _rectTransform.anchorMin = anchorMin;
            _rectTransform.anchorMax = anchorMax;
            _rectTransform.offsetMin = Vector2.zero;
            _rectTransform.offsetMax = Vector2.zero;

            ApplyEdgeToEdgeCompensation(anchorMin, anchorMax);
            OnSafeAreaChanged?.Invoke(safeArea);

            if (showDebugInfo)
            {
                Debug.Log(
                    $"[SafeAreaAdapter] Applied safe area: {safeArea}, " +
                    $"Anchors: ({anchorMin.x:F2}, {anchorMin.y:F2}) - ({anchorMax.x:F2}, {anchorMax.y:F2})");
            }
        }

        private void ApplySafeArea()
        {
            Rect safeArea = Screen.safeArea;
            _lastSafeArea = safeArea;
            _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            _lastOrientation = Screen.orientation;
            ApplySafeAreaRect(safeArea, new Vector2(Screen.width, Screen.height));
        }

        private void ApplyEdgeToEdgeCompensation(Vector2 safeAnchorMin, Vector2 safeAnchorMax)
        {
            if (!SafeAreaGeometry.TryCalculateEdgeToEdgeAnchors(safeAnchorMin, safeAnchorMax, out Vector2 anchorMin, out Vector2 anchorMax))
                return;

            RectTransform[] rects = edgeToEdgeRects ?? Array.Empty<RectTransform>();
            for (int i = 0; i < rects.Length; i++)
            {
                RectTransform edgeRect = rects[i];
                if (edgeRect == null || edgeRect.parent != _rectTransform)
                    continue;

                edgeRect.anchorMin = anchorMin;
                edgeRect.anchorMax = anchorMax;
                edgeRect.offsetMin = Vector2.zero;
                edgeRect.offsetMax = Vector2.zero;
            }
        }

        private void CaptureBaseline()
        {
            _rootBaseline = new RectTransformSnapshot(_rectTransform);
            RectTransform[] edgeRects = edgeToEdgeRects ?? Array.Empty<RectTransform>();
            _edgeToEdgeBaselines = new RectTransformSnapshot[edgeRects.Length];
            for (int i = 0; i < edgeRects.Length; i++)
                _edgeToEdgeBaselines[i] = new RectTransformSnapshot(edgeRects[i]);
            _baselineCaptured = true;
        }

        private void RestoreBaseline()
        {
            if (!_baselineCaptured)
                return;

            _rootBaseline.Restore();
            for (int i = 0; i < _edgeToEdgeBaselines.Length; i++)
                _edgeToEdgeBaselines[i].Restore();
            _baselineCaptured = false;
        }

        private readonly struct RectTransformSnapshot
        {
            private readonly RectTransform _target;
            private readonly Vector2 _anchorMin;
            private readonly Vector2 _anchorMax;
            private readonly Vector2 _offsetMin;
            private readonly Vector2 _offsetMax;

            public RectTransformSnapshot(RectTransform target)
            {
                _target = target;
                _anchorMin = target != null ? target.anchorMin : Vector2.zero;
                _anchorMax = target != null ? target.anchorMax : Vector2.one;
                _offsetMin = target != null ? target.offsetMin : Vector2.zero;
                _offsetMax = target != null ? target.offsetMax : Vector2.zero;
            }

            public void Restore()
            {
                if (_target == null) return;
                _target.anchorMin = _anchorMin;
                _target.anchorMax = _anchorMax;
                _target.offsetMin = _offsetMin;
                _target.offsetMax = _offsetMax;
            }
        }
    }
}
