using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Static helper and optional MonoBehaviour adapter for mobile soft-keyboard occlusion avoidance.
    /// Avoids TouchScreenKeyboard.area (unreliable on Android) and restores the exact baseline when hidden.
    /// </summary>
    public static class TouchKeyboardAvoidance
    {
        public static float ComputeShiftPixels(
            bool keyboardVisible,
            float fieldBottomScreenY,
            float screenHeight,
            float assumedKeyboardHeightRatio,
            float maxShiftPixels) =>
            SafeAreaGeometry.ComputeTouchKeyboardShiftPixels(
                keyboardVisible, fieldBottomScreenY, screenHeight, assumedKeyboardHeightRatio, maxShiftPixels);

        public static float PixelsToCanvasUnits(float pixels, float canvasScaleFactor) =>
            SafeAreaGeometry.PixelsToCanvasUnits(pixels, canvasScaleFactor);
    }

    [DisallowMultipleComponent]
    public sealed class TouchKeyboardAvoidanceAdapter : MonoBehaviour
    {
        [SerializeField] private RectTransform targetPanel;
        [SerializeField, Range(0.1f, 0.8f)] private float assumedKeyboardHeightRatio = 0.45f;
        [SerializeField, Min(0f)] private float maxShiftScreenRatio = 0.5f;

        private Canvas _rootCanvas;
        private Vector2 _baselineAnchoredPosition;
        private bool _baselineCaptured;
        private float _appliedShiftCanvasUnits;

        private void OnEnable()
        {
            EnsureBaselineCaptured();
        }

        private void EnsureBaselineCaptured()
        {
            if (_baselineCaptured && targetPanel != null)
                return;

            if (targetPanel == null)
                targetPanel = transform as RectTransform;
            if (targetPanel != null)
            {
                _rootCanvas = targetPanel.GetComponentInParent<Canvas>()?.rootCanvas;
                _baselineAnchoredPosition = targetPanel.anchoredPosition;
                _baselineCaptured = true;
                _appliedShiftCanvasUnits = 0f;
            }
        }

        private void OnDisable()
        {
            RestoreBaseline();
            _baselineCaptured = false;
        }

        private void LateUpdate()
        {
            if (!_baselineCaptured || targetPanel == null)
                return;

            bool visible = TouchScreenKeyboard.visible;
            if (!visible)
            {
                RestoreBaseline();
                return;
            }

            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            RectTransform fieldRect = selected != null ? selected.transform as RectTransform : null;
            if (fieldRect == null || !fieldRect.IsChildOf(targetPanel))
            {
                RestoreBaseline();
                return;
            }

            float fieldBottomY = GetBottomScreenY(fieldRect, _rootCanvas);
            float unshiftedBottomY = fieldBottomY - _appliedShiftCanvasUnits * GetScaleFactor();
            ApplyShiftForField(true, unshiftedBottomY, Screen.height);
        }

        public void ApplyShiftForField(bool keyboardVisible, float fieldBottomScreenY, float screenHeight)
        {
            EnsureBaselineCaptured();
            if (!_baselineCaptured || targetPanel == null)
                return;

            float maxShiftPixels = Mathf.Max(0f, screenHeight * maxShiftScreenRatio);
            float shiftPixels = TouchKeyboardAvoidance.ComputeShiftPixels(
                keyboardVisible, fieldBottomScreenY, screenHeight, assumedKeyboardHeightRatio, maxShiftPixels);
            float shiftCanvasUnits = TouchKeyboardAvoidance.PixelsToCanvasUnits(shiftPixels, GetScaleFactor());
            _appliedShiftCanvasUnits = shiftCanvasUnits;
            targetPanel.anchoredPosition = _baselineAnchoredPosition + new Vector2(0f, shiftCanvasUnits);
        }

        public void RestoreBaseline()
        {
            if (_baselineCaptured && targetPanel != null && !Mathf.Approximately(_appliedShiftCanvasUnits, 0f))
            {
                targetPanel.anchoredPosition = _baselineAnchoredPosition;
                _appliedShiftCanvasUnits = 0f;
            }
        }

        private float GetScaleFactor() => _rootCanvas != null && _rootCanvas.scaleFactor > 0.01f ? _rootCanvas.scaleFactor : 1f;

        private static float GetBottomScreenY(RectTransform rect, Canvas canvas)
        {
            Camera cam = canvas != null && canvas.renderMode == RenderMode.ScreenSpaceCamera
                ? canvas.worldCamera
                : null;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            float minY = float.MaxValue;
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 pt = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                if (pt.y < minY) minY = pt.y;
            }
            return minY;
        }
    }
}
