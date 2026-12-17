using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Drags a RectTransform while keeping its visible cropped bounds clamped inside its limit area.
    /// </summary>
    public class UISimpleDrag : UIClampBase, IBeginDragHandler, IDragHandler
    {
        private Canvas _canvas;
        private Vector2 _lastLocalPos;
        private Vector2 _lastScreenPos;
        private bool _hasLocalPos;

        protected override void Awake()
        {
            base.Awake();
            _canvas = GetComponentInParent<Canvas>();
        }

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            _canvas = GetComponentInParent<Canvas>();
            _hasLocalPos = false;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData == null || !rectTransform)
                return;

            if (!_canvas)
                _canvas = GetComponentInParent<Canvas>();
            _lastScreenPos = eventData.position;
            _hasLocalPos = TryGetParentLocalPoint(eventData, out _lastLocalPos);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null || rectTransform == null)
                return;

            if (!_canvas)
                _canvas = GetComponentInParent<Canvas>();

            if (TryGetParentLocalPoint(eventData, out var currentLocal))
            {
                if (_hasLocalPos)
                {
                    Vector2 delta = currentLocal - _lastLocalPos;
                    Vector3 pos = rectTransform.localPosition;
                    rectTransform.localPosition = new Vector3(pos.x + delta.x, pos.y + delta.y, pos.z);
                }
                _lastLocalPos = currentLocal;
                _hasLocalPos = true;
            }
            else if (_canvas != null)
            {
                float scaleFactor = Mathf.Max(0.0001f, _canvas.scaleFactor);
                Vector2 current = eventData.position;
                Vector2 delta = (current - _lastScreenPos) / scaleFactor;
                _lastScreenPos = current;
                rectTransform.anchoredPosition += delta;
            }

            ClampToArea();
        }

        private bool TryGetParentLocalPoint(PointerEventData eventData, out Vector2 localPoint)
        {
            localPoint = Vector2.zero;
            if (!rectTransform || rectTransform.parent is not RectTransform parentRect)
                return false;
            var cam = eventData.pressEventCamera;
            if (!cam && _canvas && _canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                cam = _canvas.worldCamera;
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(parentRect, eventData.position, cam, out localPoint);
        }
    }
}
