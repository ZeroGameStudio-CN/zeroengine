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
        private Vector2 _lastPos;

        protected override void Awake()
        {
            base.Awake();
            _canvas = GetComponentInParent<Canvas>();
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData == null)
                return;

            if (!_canvas)
                _canvas = GetComponentInParent<Canvas>();
            _lastPos = eventData.position;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null || rectTransform == null)
                return;

            if (!_canvas)
                _canvas = GetComponentInParent<Canvas>();
            if (_canvas == null)
                return;

            float scaleFactor = Mathf.Max(0.0001f, _canvas.scaleFactor);
            Vector2 current = eventData.position;
            Vector2 delta = (current - _lastPos) / scaleFactor;
            _lastPos = current;

            rectTransform.anchoredPosition += delta;
            ClampToArea();
        }
    }
}
