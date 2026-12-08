using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Pure deterministic UI/screen geometry helpers for SafeArea anchors, edge-to-edge compensation,
    /// per-corner rounded-corner shifts (with non-double-deduction option), touch keyboard avoidance,
    /// and responsive canvas aspect expansion.
    /// </summary>
    public static class SafeAreaGeometry
    {
        private const float Sin45 = 0.70710678f;

        public static void CalculateSafeAreaAnchors(
            Rect safeArea,
            Vector2 screenSize,
            bool useLeft,
            bool useRight,
            bool useTop,
            bool useBottom,
            out Vector2 anchorMin,
            out Vector2 anchorMax)
        {
            if (screenSize.x <= 0f || screenSize.y <= 0f)
            {
                anchorMin = Vector2.zero;
                anchorMax = Vector2.one;
                return;
            }

            anchorMin = new Vector2(safeArea.xMin / screenSize.x, safeArea.yMin / screenSize.y);
            anchorMax = new Vector2(safeArea.xMax / screenSize.x, safeArea.yMax / screenSize.y);

            if (!useLeft) anchorMin.x = 0f;
            if (!useRight) anchorMax.x = 1f;
            if (!useBottom) anchorMin.y = 0f;
            if (!useTop) anchorMax.y = 1f;

            anchorMin = Vector2.Max(Vector2.zero, Vector2.Min(Vector2.one, anchorMin));
            anchorMax = Vector2.Max(anchorMin, Vector2.Min(Vector2.one, anchorMax));
        }

        public static bool TryCalculateEdgeToEdgeAnchors(
            Vector2 safeAnchorMin,
            Vector2 safeAnchorMax,
            out Vector2 anchorMin,
            out Vector2 anchorMax)
        {
            Vector2 span = safeAnchorMax - safeAnchorMin;
            if (span.x <= Mathf.Epsilon || span.y <= Mathf.Epsilon)
            {
                anchorMin = Vector2.zero;
                anchorMax = Vector2.one;
                return false;
            }

            anchorMin = new Vector2(-safeAnchorMin.x / span.x, -safeAnchorMin.y / span.y);
            anchorMax = new Vector2(
                (1f - safeAnchorMin.x) / span.x,
                (1f - safeAnchorMin.y) / span.y);
            return true;
        }

        /// <summary>
        /// Computes minimal pixel shift to keep a corner control clear of safe-area bounds and screen rounded corners.
        /// Because the target's actual screen-space rect is compared directly against Screen.safeArea and rounded-corner
        /// coordinates, targets already positioned inside a SafeAreaAdapter naturally receive zero redundant safe-area shift.
        /// Set <paramref name="skipSafeAreaEdgeShift"/> to true if only rounded-corner clearance should be evaluated.
        /// </summary>
        public static Vector2 CalculateCornerGuardShift(
            Rect targetScreenRect,
            MobileScreenInsets insets,
            DisplayScreenCorner corner,
            float comfortPixels,
            bool skipSafeAreaEdgeShift = false)
        {
            float comfort = Mathf.Max(0f, comfortPixels);
            Vector2 shift = skipSafeAreaEdgeShift
                ? Vector2.zero
                : CalculateSafeAreaShift(targetScreenRect, insets.SafeArea, corner, comfort);

            Rect shiftedTarget = targetScreenRect;
            shiftedTarget.position += shift;

            ScreenRoundedCorner roundedCorner = insets.GetCorner(corner);
            if (!roundedCorner.IsValid)
                return shift;

            float offset = roundedCorner.Radius * Sin45;
            Vector2 roundedShift = corner switch
            {
                DisplayScreenCorner.TopLeft => CalculateTopLeftRoundedShift(shiftedTarget, roundedCorner.Center, offset, comfort),
                DisplayScreenCorner.TopRight => CalculateTopRightRoundedShift(shiftedTarget, roundedCorner.Center, offset, comfort),
                DisplayScreenCorner.BottomLeft => CalculateBottomLeftRoundedShift(shiftedTarget, roundedCorner.Center, offset, comfort),
                DisplayScreenCorner.BottomRight => CalculateBottomRightRoundedShift(shiftedTarget, roundedCorner.Center, offset, comfort),
                _ => Vector2.zero
            };
            return shift + roundedShift;
        }

        public static float ComputeTouchKeyboardShiftPixels(
            bool keyboardVisible,
            float fieldBottomScreenY,
            float screenHeight,
            float assumedKeyboardHeightRatio,
            float maxShiftPixels)
        {
            if (!keyboardVisible || screenHeight <= 0f || maxShiftPixels <= 0f)
                return 0f;

            float keyboardTopScreenY = screenHeight * Mathf.Clamp01(assumedKeyboardHeightRatio);
            float overlap = keyboardTopScreenY - fieldBottomScreenY;
            if (overlap <= 0f)
                return 0f;

            return Mathf.Clamp(overlap, 0f, maxShiftPixels);
        }

        public static float PixelsToCanvasUnits(float pixels, float canvasScaleFactor)
        {
            float safeScale = canvasScaleFactor > 0.01f ? canvasScaleFactor : 1f;
            return pixels / safeScale;
        }

        public static bool ShouldUseExpandMatchMode(
            Vector2Int viewport,
            Vector2 referenceResolution,
            float baselineAspectRatio = 16f / 9f,
            float aspectTolerance = 0.002f)
        {
            if (viewport.x <= 0 || viewport.y <= 0 || referenceResolution.x <= 0f || referenceResolution.y <= 0f)
                return false;

            float referenceAspect = referenceResolution.x / referenceResolution.y;
            float viewportAspect = viewport.x / (float)viewport.y;
            if (Mathf.Abs(referenceAspect - baselineAspectRatio) > aspectTolerance)
                return false;

            return Mathf.Abs(viewportAspect - referenceAspect) > aspectTolerance;
        }

        private static Vector2 CalculateSafeAreaShift(Rect target, Rect safeArea, DisplayScreenCorner corner, float comfort)
        {
            float left = safeArea.xMin + comfort;
            float right = safeArea.xMax - comfort;
            float bottom = safeArea.yMin + comfort;
            float top = safeArea.yMax - comfort;

            return corner switch
            {
                DisplayScreenCorner.TopLeft => new Vector2(
                    Mathf.Max(0f, left - target.xMin),
                    Mathf.Min(0f, top - target.yMax)),
                DisplayScreenCorner.TopRight => new Vector2(
                    Mathf.Min(0f, right - target.xMax),
                    Mathf.Min(0f, top - target.yMax)),
                DisplayScreenCorner.BottomLeft => new Vector2(
                    Mathf.Max(0f, left - target.xMin),
                    Mathf.Max(0f, bottom - target.yMin)),
                DisplayScreenCorner.BottomRight => new Vector2(
                    Mathf.Min(0f, right - target.xMax),
                    Mathf.Max(0f, bottom - target.yMin)),
                _ => Vector2.zero
            };
        }

        private static Vector2 CalculateTopLeftRoundedShift(Rect target, Vector2 center, float offset, float comfort)
        {
            float leftBoundary = center.x - offset + comfort;
            float topBoundary = center.y + offset - comfort;
            return target.xMin < leftBoundary && target.yMax > topBoundary
                ? new Vector2(leftBoundary - target.xMin, topBoundary - target.yMax)
                : Vector2.zero;
        }

        private static Vector2 CalculateTopRightRoundedShift(Rect target, Vector2 center, float offset, float comfort)
        {
            float rightBoundary = center.x + offset - comfort;
            float topBoundary = center.y + offset - comfort;
            return target.xMax > rightBoundary && target.yMax > topBoundary
                ? new Vector2(rightBoundary - target.xMax, topBoundary - target.yMax)
                : Vector2.zero;
        }

        private static Vector2 CalculateBottomLeftRoundedShift(Rect target, Vector2 center, float offset, float comfort)
        {
            float leftBoundary = center.x - offset + comfort;
            float bottomBoundary = center.y - offset + comfort;
            return target.xMin < leftBoundary && target.yMin < bottomBoundary
                ? new Vector2(leftBoundary - target.xMin, bottomBoundary - target.yMin)
                : Vector2.zero;
        }

        private static Vector2 CalculateBottomRightRoundedShift(Rect target, Vector2 center, float offset, float comfort)
        {
            float rightBoundary = center.x + offset - comfort;
            float bottomBoundary = center.y - offset + comfort;
            return target.xMax > rightBoundary && target.yMin < bottomBoundary
                ? new Vector2(rightBoundary - target.xMax, bottomBoundary - target.yMin)
                : Vector2.zero;
        }
    }
}
