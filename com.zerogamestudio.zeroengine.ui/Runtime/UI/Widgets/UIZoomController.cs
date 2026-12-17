using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Zooms a RectTransform around the pointer position on scroll events and clamps it inside its limit area.
    /// Uses uGUI IScrollHandler so it requires no direct InputSystem or project camera singleton dependency.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class UIZoomController : UIClampBase, IScrollHandler
    {
        [SerializeField] private float minScale = 0.5f;
        [SerializeField] private float maxScale = 2.5f;
        [SerializeField] private float zoomSpeed = 0.1f;

        private Canvas _canvas;

        public float MinScale { get => minScale; set => minScale = Mathf.Max(0.01f, value); }
        public float MaxScale { get => maxScale; set => maxScale = Mathf.Max(minScale, value); }
        public float ZoomSpeed { get => zoomSpeed; set => zoomSpeed = value; }

        protected override void Awake()
        {
            base.Awake();
            _canvas = GetComponentInParent<Canvas>();
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (eventData == null || !rectTransform)
                return;

            float scrollDelta = eventData.scrollDelta.y;
            if (Mathf.Abs(scrollDelta) <= 0.01f)
                return;

            var uiCam = ResolveCamera(eventData);
            if (!RectTransformUtility.RectangleContainsScreenPoint(rectTransform, eventData.position, uiCam))
                return;

            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, eventData.position, uiCam, out Vector2 pivot))
                ApplyZoom(scrollDelta * zoomSpeed * 0.1f, pivot);
        }

        public void ApplyZoom(float delta, Vector2 pivotLocal)
        {
            if (!rectTransform)
                return;

            float scale = Mathf.Clamp(rectTransform.localScale.x * (1f + delta), minScale, maxScale);
            Vector3 before = rectTransform.TransformPoint(new Vector3(pivotLocal.x, pivotLocal.y, 0f));
            rectTransform.localScale = Vector3.one * scale;
            Vector3 after = rectTransform.TransformPoint(new Vector3(pivotLocal.x, pivotLocal.y, 0f));
            rectTransform.position += before - after;
            ClampToArea();
        }

        private Camera ResolveCamera(PointerEventData eventData)
        {
            if (eventData.enterEventCamera)
                return eventData.enterEventCamera;
            if (!_canvas)
                _canvas = GetComponentInParent<Canvas>();
            if (!_canvas || _canvas.renderMode == RenderMode.ScreenSpaceOverlay)
                return null;
            return _canvas.worldCamera;
        }
    }
}
