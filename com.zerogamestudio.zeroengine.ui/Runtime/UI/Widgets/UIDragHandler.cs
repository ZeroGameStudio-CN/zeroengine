using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Drags the parent RectTransform within its owning Canvas bounds.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class UIDragHandler : MonoBehaviour, IPointerDownHandler, IDragHandler
    {
        private Vector2 _pointerOffset;
        private RectTransform _target;
        private RectTransform _parent;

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
                _target, eventData.position, eventData.pressEventCamera, out _pointerOffset);
        }

        public void OnDrag(PointerEventData eventData)
        {
            ResolveHierarchy();
            if (!_target || !_parent || eventData == null)
                return;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _parent, eventData.position, eventData.pressEventCamera, out var localPoint))
                return;

            var desiredPos = localPoint - _pointerOffset;
            _target.localPosition = UIClampBase.ClampInsideParent(desiredPos, _target, _parent);
        }
    }
}
