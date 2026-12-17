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

        private const float Eps = 0.01f;

        protected RectTransform rectTransform => _rectTransform ??= transform as RectTransform;
        private RectTransform _rectTransform;

        private readonly Vector3[] _areaCorners = new Vector3[4];
        private readonly Vector3[] _selfCorners = new Vector3[4];

        protected virtual void Awake()
        {
            if (limitArea == null && rectTransform != null && rectTransform.parent is RectTransform parent)
                limitArea = parent;
        }

        public void SetLimitArea(RectTransform area) => limitArea = area;

        public void ClampToArea()
        {
            if (!limitArea || !rectTransform)
                return;

            limitArea.GetWorldCorners(_areaCorners);
            float areaLeft = _areaCorners[0].x;
            float areaBottom = _areaCorners[0].y;
            float areaTop = _areaCorners[1].y;
            float areaRight = _areaCorners[2].x;

            rectTransform.GetWorldCorners(_selfCorners);

            float scaleX = rectTransform.lossyScale.x;
            float scaleY = rectTransform.lossyScale.y;

            float fullLeft = _selfCorners[0].x;
            float fullBottom = _selfCorners[0].y;
            float fullTop = _selfCorners[1].y;
            float fullRight = _selfCorners[2].x;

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

            Vector2 offset = Vector2.zero;

            if (visibleWidth <= areaWidth + Eps)
            {
                if (visibleLeft < areaLeft)
                    offset.x += areaLeft - visibleLeft;
                else if (visibleRight > areaRight)
                    offset.x += areaRight - visibleRight;
            }
            else
            {
                if (visibleLeft > areaLeft)
                    offset.x += areaLeft - visibleLeft;
                else if (visibleRight < areaRight)
                    offset.x += areaRight - visibleRight;
            }

            if (visibleHeight <= areaHeight + Eps)
            {
                if (visibleBottom < areaBottom)
                    offset.y += areaBottom - visibleBottom;
                else if (visibleTop > areaTop)
                    offset.y += areaTop - visibleTop;
            }
            else
            {
                if (visibleBottom > areaBottom)
                    offset.y += areaBottom - visibleBottom;
                else if (visibleTop < areaTop)
                    offset.y += areaTop - visibleTop;
            }

            if (offset.sqrMagnitude > 0f)
                rectTransform.position += (Vector3)offset;
        }

        public static Vector3 ClampInsideParent(Vector3 desired, RectTransform target, RectTransform parent)
        {
            if (!target || !parent)
                return desired;

            Vector2 pivot = target.pivot;
            Vector2 size = target.rect.size;
            Vector2 half = new(size.x * pivot.x, size.y * pivot.y);
            Vector2 parentHalf = parent.rect.size * 0.5f;

            Vector2 min = new(-parentHalf.x + half.x, -parentHalf.y + half.y);
            Vector2 max = new(parentHalf.x - (size.x - half.x), parentHalf.y - (size.y - half.y));

            float x = min.x <= max.x ? Mathf.Clamp(desired.x, min.x, max.x) : (min.x + max.x) * 0.5f;
            float y = min.y <= max.y ? Mathf.Clamp(desired.y, min.y, max.y) : (min.y + max.y) * 0.5f;
            return new Vector3(x, y, desired.z);
        }
    }
}
