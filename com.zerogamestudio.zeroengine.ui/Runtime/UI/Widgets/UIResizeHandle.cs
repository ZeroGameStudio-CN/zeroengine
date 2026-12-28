using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Drag handle that resizes its parent RectTransform within min/max and Canvas bounds.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class UIResizeHandle : MonoBehaviour, IPointerDownHandler, IDragHandler
    {
        [Header("Size Limits")]
        public Vector2 minSize = new(500, 300);
        public Vector2 maxSize = new(800, 600);

        private Vector2 _startSize;
        private Vector2 _startPointerLocal;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData == null || !UIClampBase.TryResolveWindow(transform, out var target, out var parent))
                return;

            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                parent, eventData.position, eventData.pressEventCamera, out _startPointerLocal);
            _startSize = target.rect.size;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null || !UIClampBase.TryResolveWindow(transform, out var target, out var parent))
                return;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    parent, eventData.position, eventData.pressEventCamera, out var currentLocal))
                return;

            Vector2 delta = currentLocal - _startPointerLocal;
            Vector2 newSize = _startSize + new Vector2(delta.x, delta.y);
            newSize = new Vector2(
                Mathf.Clamp(newSize.x, minSize.x, maxSize.x),
                Mathf.Clamp(newSize.y, minSize.y, maxSize.y));
            newSize = ClampSizeToParent(target, parent, newSize);
            target.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, newSize.x);
            target.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, newSize.y);
        }

        private Vector2 ClampSizeToParent(RectTransform win, RectTransform parent, Vector2 candidate)
        {
            Rect parentRect = parent.rect;
            Vector2 pivot = win.pivot;
            Vector2 pos = win.localPosition;
            float scaleX = Mathf.Max(0.0001f, Mathf.Abs(win.localScale.x));
            float scaleY = Mathf.Max(0.0001f, Mathf.Abs(win.localScale.y));

            float maxWidth = candidate.x;
            float maxHeight = candidate.y;

            if (pivot.x > 0f)
                maxWidth = Mathf.Min(maxWidth, Mathf.Max(0f, (pos.x - parentRect.xMin) / (pivot.x * scaleX)));
            if (pivot.x < 1f)
                maxWidth = Mathf.Min(maxWidth, Mathf.Max(0f, (parentRect.xMax - pos.x) / ((1f - pivot.x) * scaleX)));
            if (pivot.y < 1f)
                maxHeight = Mathf.Min(maxHeight, Mathf.Max(0f, (parentRect.yMax - pos.y) / ((1f - pivot.y) * scaleY)));
            if (pivot.y > 0f)
                maxHeight = Mathf.Min(maxHeight, Mathf.Max(0f, (pos.y - parentRect.yMin) / (pivot.y * scaleY)));

            maxWidth = Mathf.Clamp(maxWidth, minSize.x, maxSize.x);
            maxHeight = Mathf.Clamp(maxHeight, minSize.y, maxSize.y);
            return new Vector2(maxWidth, maxHeight);
        }
    }
}
