using UnityEngine;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Clamps a UI RectTransform within a parent or explicit limit area, optionally honoring inner pixel crops.
    /// </summary>
    public class UIClampBase : MonoBehaviour
    {
        [Header("Movable Area (defaults to parent RectTransform)")]
        [SerializeField] private RectTransform limitArea;

        [Header("Inner Visible Crop (local pixels)")]
        [SerializeField] private float cropLeft;
        [SerializeField] private float cropRight;
        [SerializeField] private float cropTop;
        [SerializeField] private float cropBottom;

        // A pooled handle or its window can be reparented between pointer events.
        // Resolve the current hierarchy once per event without retaining the old canvas.
        internal static bool TryResolveWindow(Transform handle, out RectTransform window, out RectTransform parent)
        {
            window = handle.parent as RectTransform;
            parent = window ? window.parent as RectTransform : null;
            if (window && !parent)
            {
                var canvas = handle.GetComponentInParent<Canvas>();
                parent = canvas ? canvas.transform as RectTransform : null;
            }
            return window && parent;
        }

        private const float Eps = 0.01f;

        protected RectTransform rectTransform => _rectTransform ??= transform as RectTransform;
        private RectTransform _rectTransform;

        private readonly Vector3[] _selfCorners = new Vector3[4];
        private bool _explicitLimitArea;

        protected virtual void Awake()
        {
            _explicitLimitArea = limitArea != null;
            RefreshDefaultLimitArea();
        }

        protected virtual void OnTransformParentChanged()
        {
            if (!_explicitLimitArea)
                limitArea = null;
            RefreshDefaultLimitArea();
        }

        private void RefreshDefaultLimitArea()
        {
            if (limitArea == null && rectTransform != null && rectTransform.parent is RectTransform parent)
                limitArea = parent;
        }

        public void SetLimitArea(RectTransform area)
        {
            limitArea = area;
            _explicitLimitArea = area != null;
        }

        public void ClampToArea()
        {
            if (!limitArea || !rectTransform)
                return;

            Rect areaRect = limitArea.rect;
            float areaLeft = areaRect.xMin;
            float areaRight = areaRect.xMax;
            float areaBottom = areaRect.yMin;
            float areaTop = areaRect.yMax;

            rectTransform.GetWorldCorners(_selfCorners);
            float fullLeft = float.PositiveInfinity;
            float fullRight = float.NegativeInfinity;
            float fullBottom = float.PositiveInfinity;
            float fullTop = float.NegativeInfinity;
            for (int i = 0; i < 4; ++i)
            {
                Vector3 local = limitArea.InverseTransformPoint(_selfCorners[i]);
                if (local.x < fullLeft) fullLeft = local.x;
                if (local.x > fullRight) fullRight = local.x;
                if (local.y < fullBottom) fullBottom = local.y;
                if (local.y > fullTop) fullTop = local.y;
            }

            Vector2 selfSize = rectTransform.rect.size;
            float scaleX = selfSize.x > Eps ? (fullRight - fullLeft) / selfSize.x : Mathf.Abs(rectTransform.localScale.x);
            float scaleY = selfSize.y > Eps ? (fullTop - fullBottom) / selfSize.y : Mathf.Abs(rectTransform.localScale.y);

            float visibleLeft = fullLeft + cropLeft * scaleX;
            float visibleRight = fullRight - cropRight * scaleX;
            float visibleBottom = fullBottom + cropBottom * scaleY;
            float visibleTop = fullTop - cropTop * scaleY;

            if (visibleLeft > visibleRight)
            {
                visibleLeft = fullLeft;
                visibleRight = fullRight;
            }

            if (visibleBottom > visibleTop)
            {
                visibleBottom = fullBottom;
                visibleTop = fullTop;
            }

            float visibleWidth = visibleRight - visibleLeft;
            float visibleHeight = visibleTop - visibleBottom;
            float areaWidth = areaRight - areaLeft;
            float areaHeight = areaTop - areaBottom;

            Vector2 localOffset = Vector2.zero;

            if (visibleWidth <= areaWidth + Eps)
            {
                if (visibleLeft < areaLeft)
                    localOffset.x += areaLeft - visibleLeft;
                else if (visibleRight > areaRight)
                    localOffset.x += areaRight - visibleRight;
            }
            else
            {
                if (visibleLeft > areaLeft)
                    localOffset.x += areaLeft - visibleLeft;
                else if (visibleRight < areaRight)
                    localOffset.x += areaRight - visibleRight;
            }

            if (visibleHeight <= areaHeight + Eps)
            {
                if (visibleBottom < areaBottom)
                    localOffset.y += areaBottom - visibleBottom;
                else if (visibleTop > areaTop)
                    localOffset.y += areaTop - visibleTop;
            }
            else
            {
                if (visibleBottom > areaBottom)
                    localOffset.y += areaBottom - visibleBottom;
                else if (visibleTop < areaTop)
                    localOffset.y += areaTop - visibleTop;
            }

            if (localOffset.sqrMagnitude > 0f)
                rectTransform.position += limitArea.TransformVector(new Vector3(localOffset.x, localOffset.y, 0f));
        }

        public static Vector3 ClampInsideParent(Vector3 desired, RectTransform target, RectTransform parent)
        {
            if (!target || !parent)
                return desired;

            Vector2 pivot = target.pivot;
            Vector2 size = Vector2.Scale(target.rect.size, new Vector2(Mathf.Abs(target.localScale.x), Mathf.Abs(target.localScale.y)));
            Rect parentRect = parent.rect;

            float minX = parentRect.xMin + size.x * pivot.x;
            float maxX = parentRect.xMax - size.x * (1f - pivot.x);
            float minY = parentRect.yMin + size.y * pivot.y;
            float maxY = parentRect.yMax - size.y * (1f - pivot.y);

            float x = minX <= maxX ? Mathf.Clamp(desired.x, minX, maxX) : (minX + maxX) * 0.5f;
            float y = minY <= maxY ? Mathf.Clamp(desired.y, minY, maxY) : (minY + maxY) * 0.5f;
            return new Vector3(x, y, desired.z);
        }
    }
}
