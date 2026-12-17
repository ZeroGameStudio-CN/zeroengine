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
        private RectTransform _targetParent;

        private void Awake()
        {
            ResolveHierarchy();
        }

        private void OnTransformParentChanged()
        {
            _target = null;
            _targetParent = null;
            ResolveHierarchy();
        }

        private void ResolveHierarchy()
        {
            var expectedTarget = transform.parent as RectTransform;
            if (_target != expectedTarget)
            {
                _target = expectedTarget;
                _targetParent = null;
            }
            if (!_target) return;

            var directParent = _target.parent as RectTransform;
            if (directParent)
            {
                _targetParent = directParent;
            }
            else if (!_targetParent)
            {
                var canvas = GetComponentInParent<Canvas>();
                _targetParent = canvas ? canvas.transform as RectTransform : null;
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            ResolveHierarchy();
            if (!_target || !_targetParent || eventData == null)
                return;

            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _targetParent, eventData.position, eventData.pressEventCamera, out var localPoint))
                _pointerOffset = localPoint - (Vector2)_target.localPosition;
        }

        public void OnDrag(PointerEventData eventData)
        {
            ResolveHierarchy();
            if (!_target || !_targetParent || eventData == null)
                return;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _targetParent, eventData.position, eventData.pressEventCamera, out var localPoint))
                return;

            Vector3 desiredPos = new(
                localPoint.x - _pointerOffset.x,
                localPoint.y - _pointerOffset.y,
                _target.localPosition.z);
            _target.localPosition = UIClampBase.ClampInsideParent(desiredPos, _target, _targetParent);
        }
    }
}
