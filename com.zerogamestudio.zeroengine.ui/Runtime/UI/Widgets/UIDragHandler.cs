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

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData == null || !UIClampBase.TryResolveWindow(transform, out var target, out var parent))
                return;

            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    parent, eventData.position, eventData.pressEventCamera, out var localPoint))
                _pointerOffset = localPoint - (Vector2)target.localPosition;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (eventData == null || !UIClampBase.TryResolveWindow(transform, out var target, out var parent))
                return;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    parent, eventData.position, eventData.pressEventCamera, out var localPoint))
                return;

            Vector3 desiredPos = new(
                localPoint.x - _pointerOffset.x,
                localPoint.y - _pointerOffset.y,
                target.localPosition.z);
            target.localPosition = UIClampBase.ClampInsideParent(desiredPos, target, parent);
        }
    }
}
