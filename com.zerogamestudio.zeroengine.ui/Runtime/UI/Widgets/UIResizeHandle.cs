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

        private RectTransform _target;
        private RectTransform _parent;
        private Vector2 _startSize;
        private Vector2 _startPointerLocal;

        private void Awake()
        {
            ResolveHierarchy();
        }

        private void ResolveHierarchy()
        {
            if (!_target)
                _target = transform.parent as RectTransform;
            if (!_parent)
            {
                var canvas = GetComponentInParent<Canvas>();
                _parent = canvas ? canvas.transform as RectTransform : null;
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            ResolveHierarchy();
            if (!_target || eventData == null)
                return;

            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _target, eventData.position, eventData.pressEventCamera, out _startPointerLocal);
            _startSize = _target.sizeDelta;
        }

        public void OnDrag(PointerEventData eventData)
        {
            ResolveHierarchy();
            if (!_target || !_parent || eventData == null)
                return;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _target, eventData.position, eventData.pressEventCamera, out var currentLocal))
                return;

            Vector2 delta = currentLocal - _startPointerLocal;
            Vector2 newSize = _startSize + new Vector2(delta.x, delta.y);
            newSize = new Vector2(
                Mathf.Clamp(newSize.x, minSize.x, maxSize.x),
                Mathf.Clamp(newSize.y, minSize.y, maxSize.y));
            newSize = ClampSizeToParent(_target, _parent, newSize);
            _target.sizeDelta = newSize;
        }

        private Vector2 ClampSizeToParent(RectTransform win, RectTransform parent, Vector2 candidate)
        {
            Vector2 parentHalf = parent.rect.size * 0.5f;
            Vector2 pivot = win.pivot;
            Vector2 pos = win.localPosition;

            float left = pos.x - candidate.x * pivot.x;
            float right = pos.x + candidate.x * (1f - pivot.x);
            float top = pos.y + candidate.y * (1f - pivot.y);
            float bottom = pos.y - candidate.y * pivot.y;

            float maxWidth = candidate.x;
            float maxHeight = candidate.y;

            if (pivot.x > 0 && left < -parentHalf.x) maxWidth = (pos.x + parentHalf.x) / pivot.x;
            if (pivot.x < 1 && right > parentHalf.x) maxWidth = (parentHalf.x - pos.x) / (1f - pivot.x);
            if (pivot.y < 1 && top > parentHalf.y) maxHeight = (parentHalf.y - pos.y) / (1f - pivot.y);
            if (pivot.y > 0 && bottom < -parentHalf.y) maxHeight = (pos.y + parentHalf.y) / pivot.y;

            maxWidth = Mathf.Clamp(maxWidth, minSize.x, maxSize.x);
            maxHeight = Mathf.Clamp(maxHeight, minSize.y, maxSize.y);
            return new Vector2(maxWidth, maxHeight);
        }
    }
}
