using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.Console.UI
{
    [DisallowMultipleComponent]
    internal sealed class ConsolePanelDragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler
    {
        internal RectTransform CanvasRect;
        internal Action<Vector2> Dragged;
        internal Action DragEnded;
        internal Action DoubleClicked;
        private Vector2 lastLocalPoint;
        private bool dragging;

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !CanvasRect) return;
            dragging = RectTransformUtility.ScreenPointToLocalPointInRectangle(CanvasRect, eventData.position, eventData.pressEventCamera, out lastLocalPoint);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!dragging || !CanvasRect) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(CanvasRect, eventData.position, eventData.pressEventCamera, out var current))
                return;
            Vector2 delta = current - lastLocalPoint;
            lastLocalPoint = current;
            if (delta.sqrMagnitude > 0f) Dragged?.Invoke(delta);
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            if (!dragging) return;
            dragging = false;
            DragEnded?.Invoke();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && eventData.clickCount >= 2)
                DoubleClicked?.Invoke();
        }
    }

    [DisallowMultipleComponent]
    internal sealed class ConsolePanelResizeHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        internal RectTransform CanvasRect;
        internal Action<Vector2> Resized;
        internal Action ResizeEnded;
        private Vector2 lastLocalPoint;
        private bool dragging;

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !CanvasRect) return;
            dragging = RectTransformUtility.ScreenPointToLocalPointInRectangle(CanvasRect, eventData.position, eventData.pressEventCamera, out lastLocalPoint);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!dragging || !CanvasRect) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(CanvasRect, eventData.position, eventData.pressEventCamera, out var current))
                return;
            Vector2 delta = current - lastLocalPoint;
            lastLocalPoint = current;
            if (delta.sqrMagnitude > 0f) Resized?.Invoke(delta);
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            if (!dragging) return;
            dragging = false;
            ResizeEnded?.Invoke();
        }
    }

    [DisallowMultipleComponent]
    internal sealed class ConsoleOutputRowInteractable : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        internal int RowIndex;
        internal long RowSequence;
        internal Text Label;
        internal Color BaseColor;
        internal Func<int, long, bool, bool> Clicked;
        internal Action<RectTransform, int> HoverEnter;
        internal Action<RectTransform> HoverExit;
        private float lastClickTime = -10f;
        private long lastClickSequence = -1L;

        internal void ResetClickState()
        {
            lastClickTime = -10f;
            lastClickSequence = -1L;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            float now = Time.unscaledTime;
            bool sameEntry = RowSequence > 0L && lastClickSequence == RowSequence;
            bool isDouble = sameEntry && (eventData.clickCount >= 2 || (now - lastClickTime <= 0.32f));
            bool accepted = Clicked != null && Clicked(RowIndex, RowSequence, isDouble);
            if (!accepted || isDouble)
            {
                lastClickTime = -10f;
                lastClickSequence = -1L;
            }
            else
            {
                lastClickTime = now;
                lastClickSequence = RowSequence;
            }
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (Label) Label.color = Color.Lerp(BaseColor, Color.white, 0.35f);
            HoverEnter?.Invoke((RectTransform)transform, RowIndex);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (Label) Label.color = BaseColor;
            HoverExit?.Invoke((RectTransform)transform);
        }
    }

    [DisallowMultipleComponent]
    internal sealed class ConsolePinChipRightClick : MonoBehaviour, IPointerClickHandler
    {
        internal Action RightClicked;

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Right)
                RightClicked?.Invoke();
        }
    }
}
