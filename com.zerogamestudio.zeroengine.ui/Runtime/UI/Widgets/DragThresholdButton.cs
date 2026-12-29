using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>
    /// <see cref="Button"/> subclass that suppresses accidental pointer clicks once pointer movement exceeds the
    /// drag threshold during <see cref="OnDrag"/> or <see cref="OnPointerMove"/> (including drag-out-and-back gestures),
    /// while forwarding drag events to parent <see cref="ScrollRect"/> handlers and preserving keyboard/gamepad
    /// <see cref="ISubmitHandler"/> activation.
    /// </summary>
    public class DragThresholdButton : Button, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerMoveHandler
    {
        [SerializeField] private bool useEventSystemDragThreshold = true;
        [SerializeField] private float dragThresholdPixels = 10f;
        [SerializeField] private bool scaleOverrideByDpi = true;
        [SerializeField] private bool forwardDragToParent = true;

        private bool pointerDown;
        private int activePointerId;
        private Vector2 pressPosition;
        private bool dragged;
        private GameObject parentDragTarget;

        public bool UseEventSystemDragThreshold
        {
            get => useEventSystemDragThreshold;
            set => useEventSystemDragThreshold = value;
        }

        public float DragThresholdPixels
        {
            get => dragThresholdPixels;
            set => dragThresholdPixels = Mathf.Max(0f, value);
        }

        public bool ScaleOverrideByDpi
        {
            get => scaleOverrideByDpi;
            set => scaleOverrideByDpi = value;
        }

        public bool ForwardDragToParent
        {
            get => forwardDragToParent;
            set => forwardDragToParent = value;
        }

        /// <summary>True if the active or most recent pointer gesture exceeded the drag threshold.</summary>
        public bool IsDragSuppressed => dragged;

        /// <summary>True if the immediately preceding <see cref="OnPointerClick"/> was cancelled due to drag excursion.</summary>
        public bool WasLastClickSuppressed { get; private set; }

        /// <summary>Resolves the effective pixel drag threshold for the supplied or current <see cref="EventSystem"/>.</summary>
        public float ResolveEffectiveThresholdPixels(EventSystem eventSystem = null)
        {
            var es = eventSystem != null ? eventSystem : EventSystem.current;
            if (useEventSystemDragThreshold && es != null && es.pixelDragThreshold > 0)
                return es.pixelDragThreshold;

            float basePx = Mathf.Max(0f, dragThresholdPixels);
            if (scaleOverrideByDpi && Screen.dpi > 0f)
                return Mathf.Max(basePx, basePx * (Screen.dpi / 160f));

            return basePx;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            pointerDown = false;
            dragged = false;
            parentDragTarget = null;
        }

        public override void OnPointerDown(PointerEventData eventData)
        {
            base.OnPointerDown(eventData);
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
                return;

            // Ignore secondary fingers while a primary pointer gesture is already active.
            if (pointerDown)
                return;

            pointerDown = true;
            activePointerId = eventData.pointerId;
            pressPosition = eventData.position;
            dragged = false;
            WasLastClickSuppressed = false;
        }

        public void OnPointerMove(PointerEventData eventData)
        {
            CheckDragExcursion(eventData);
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            CheckDragExcursion(eventData);
            if (!forwardDragToParent || transform.parent == null || eventData == null)
                return;

            parentDragTarget = ExecuteEvents.GetEventHandler<IBeginDragHandler>(transform.parent.gameObject);
            if (parentDragTarget == null)
                parentDragTarget = ExecuteEvents.GetEventHandler<IDragHandler>(transform.parent.gameObject);

            if (parentDragTarget != null)
                ExecuteEvents.Execute(parentDragTarget, eventData, ExecuteEvents.beginDragHandler);
        }

        public void OnDrag(PointerEventData eventData)
        {
            CheckDragExcursion(eventData);
            if (forwardDragToParent && parentDragTarget != null && eventData != null)
                ExecuteEvents.Execute(parentDragTarget, eventData, ExecuteEvents.dragHandler);
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            CheckDragExcursion(eventData);
            if (forwardDragToParent && parentDragTarget != null && eventData != null)
                ExecuteEvents.Execute(parentDragTarget, eventData, ExecuteEvents.endDragHandler);
            parentDragTarget = null;
        }

        public override void OnPointerUp(PointerEventData eventData)
        {
            CheckDragExcursion(eventData);
            if (eventData != null && pointerDown && eventData.pointerId == activePointerId)
                pointerDown = false;
            base.OnPointerUp(eventData);
        }

        public override void OnPointerClick(PointerEventData eventData)
        {
            if (eventData != null && eventData.button != PointerEventData.InputButton.Left)
            {
                base.OnPointerClick(eventData);
                return;
            }

            CheckDragExcursion(eventData);
            if (dragged && (eventData == null || eventData.pointerId == activePointerId))
            {
                WasLastClickSuppressed = true;
                dragged = false;
                return;
            }

            WasLastClickSuppressed = false;
            base.OnPointerClick(eventData);
        }

        public override void OnSubmit(BaseEventData eventData)
        {
            // Keyboard / gamepad submit is never suppressed by prior pointer drag state.
            WasLastClickSuppressed = false;
            base.OnSubmit(eventData);
        }

        private void CheckDragExcursion(PointerEventData eventData)
        {
            if (!pointerDown || dragged || eventData == null || eventData.pointerId != activePointerId)
                return;

            float threshold = ResolveEffectiveThresholdPixels();
            Vector2 delta = eventData.position - pressPosition;
            if (delta.sqrMagnitude > threshold * threshold)
                dragged = true;
        }
    }
}
