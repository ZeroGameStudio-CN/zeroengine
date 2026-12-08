using UnityEngine;
using Screen = UnityEngine.Device.Screen;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Pure uGUI adapter that shifts a corner-anchored control clear of Screen.safeArea and per-corner
    /// screen rounded corners without double-deducting insets already applied by a parent SafeAreaAdapter.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CornerGuardAdapter : MonoBehaviour
    {
        [SerializeField] private RectTransform targetRect;
        [SerializeField] private DisplayScreenCorner corner = DisplayScreenCorner.TopRight;
        [SerializeField, Min(0f)] private float comfortDp = 12f;

        private Canvas _targetCanvas;
        private Vector2 _baselineAnchoredPosition;
        private Rect _lastSafeArea;
        private Vector2Int _lastScreenSize;
        private ScreenOrientation _lastOrientation;
        private float _nextRetryAt;
        private bool _retryPending;
        private bool _applyAfterLayout;
        private bool _baselineCaptured;

        private void Awake()
        {
            ResolveReferences();
        }

        private void OnEnable()
        {
            ResolveReferences();
            if (targetRect == null)
                return;

            _baselineAnchoredPosition = targetRect.anchoredPosition;
            _baselineCaptured = true;
            _applyAfterLayout = true;
            ApplyCurrentInsets();
        }

        private void Start()
        {
            ApplyCurrentInsets();
        }

        private void LateUpdate()
        {
            bool windowChanged = _lastSafeArea != Screen.safeArea
                                 || _lastScreenSize.x != Screen.width
                                 || _lastScreenSize.y != Screen.height
                                 || _lastOrientation != Screen.orientation;
            bool retryDue = _retryPending && Time.unscaledTime >= _nextRetryAt;
            if (!_applyAfterLayout && !windowChanged && !retryDue)
                return;

            _applyAfterLayout = false;
            ApplyCurrentInsets();
        }

        private void OnDisable()
        {
            if (_baselineCaptured && targetRect != null)
                targetRect.anchoredPosition = _baselineAnchoredPosition;

            _baselineCaptured = false;
            _retryPending = false;
        }

        public void Refresh()
        {
            MobileScreenInsetsProvider.InvalidateCache();
            ApplyCurrentInsets();
        }

        private void ResolveReferences()
        {
            if (targetRect == null)
                targetRect = transform as RectTransform;
            if (targetRect != null)
                _targetCanvas = targetRect.GetComponentInParent<Canvas>()?.rootCanvas;
        }

        private void ApplyCurrentInsets()
        {
            if (!_baselineCaptured || targetRect == null)
                return;

            targetRect.anchoredPosition = _baselineAnchoredPosition;
            Canvas.ForceUpdateCanvases();

            MobileScreenInsets insets = MobileScreenInsetsProvider.GetCurrent();
            _lastSafeArea = insets.SafeArea;
            _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
            _lastOrientation = Screen.orientation;
            _retryPending = insets.ShouldRetry;
            if (_retryPending)
                _nextRetryAt = Time.unscaledTime + 0.5f;

            Rect targetScreenRect = GetScreenRect(targetRect, _targetCanvas);
            float comfortPixels = insets.ApplyCornerComfort ? comfortDp * insets.Density : 0f;
            Vector2 shiftPixels = SafeAreaGeometry.CalculateCornerGuardShift(
                targetScreenRect, insets, corner, comfortPixels);
            float scaleFactor = _targetCanvas != null ? _targetCanvas.scaleFactor : 1f;
            targetRect.anchoredPosition = _baselineAnchoredPosition + new Vector2(
                SafeAreaGeometry.PixelsToCanvasUnits(shiftPixels.x, scaleFactor),
                SafeAreaGeometry.PixelsToCanvasUnits(shiftPixels.y, scaleFactor));
        }

        private static Rect GetScreenRect(RectTransform target, Canvas canvas)
        {
            Camera cam = canvas != null && canvas.renderMode == RenderMode.ScreenSpaceCamera
                ? canvas.worldCamera
                : null;
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);

            Vector2 first = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
            float minX = first.x;
            float maxX = first.x;
            float minY = first.y;
            float maxY = first.y;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector2 point = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                minX = Mathf.Min(minX, point.x);
                maxX = Mathf.Max(maxX, point.x);
                minY = Mathf.Min(minY, point.y);
                maxY = Mathf.Max(maxY, point.y);
            }

            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }
    }
}
