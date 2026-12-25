using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Favorites.Editor
{
    /// <summary>
    /// Starts a native Unity DragAndDrop session after a 5px pointer movement threshold
    /// without altering global <see cref="Selection.activeObject"/> on PointerDown,
    /// so dragging a Prefab, Material or ScriptableObject into an Inspector field never
    /// displaces the target Inspector.
    /// </summary>
    internal sealed class FavoritesDragManipulator : PointerManipulator
    {
        public const string InternalEntryIdKey = "ZeroEngine.Favorites.DraggedEntryId";
        public const string InternalSourceGroupKey = "ZeroEngine.Favorites.DraggedFromGroupId";
        private const float DragThresholdSqr = 25f;

        private readonly Func<(UnityEngine.Object Asset, string Path, string Title, string EntryId, string GroupId)> _payloadProvider;
        private readonly Action _onDragStarted;
        private Vector3 _pointerStart;
        private int _pointerId = -1;
        private bool _dragStartedInGesture;

        public FavoritesDragManipulator(
            Func<(UnityEngine.Object Asset, string Path, string Title, string EntryId, string GroupId)> payloadProvider,
            Action onDragStarted = null)
        {
            _payloadProvider = payloadProvider ?? throw new ArgumentNullException(nameof(payloadProvider));
            _onDragStarted = onDragStarted;
            activators.Add(new ManipulatorActivationFilter { button = MouseButton.LeftMouse });
        }

        public bool ConsumeDragOccurred()
        {
            if (!_dragStartedInGesture)
                return false;
            _dragStartedInGesture = false;
            return true;
        }

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<PointerDownEvent>(OnPointerDown);
            target.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            target.RegisterCallback<PointerUpEvent>(OnPointerUp);
            target.RegisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            ReleasePointer();
            target.UnregisterCallback<PointerDownEvent>(OnPointerDown);
            target.UnregisterCallback<PointerMoveEvent>(OnPointerMove);
            target.UnregisterCallback<PointerUpEvent>(OnPointerUp);
            target.UnregisterCallback<PointerCaptureOutEvent>(OnPointerCaptureOut);
        }

        private static bool IsInsideButton(VisualElement element)
        {
            return element is Button || element?.GetFirstAncestorOfType<Button>() != null;
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (_pointerId >= 0 || !CanStartManipulation(evt))
                return;

            // Don't hijack clicks on nested action buttons inside the row.
            if (IsInsideButton(evt.target as VisualElement))
                return;

            _dragStartedInGesture = false;
            _pointerStart = evt.position;
            _pointerId = evt.pointerId;
            target.CapturePointer(_pointerId);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (evt.pointerId != _pointerId || !target.HasPointerCapture(_pointerId))
                return;

            if ((evt.position - _pointerStart).sqrMagnitude < DragThresholdSqr)
                return;

            var payload = _payloadProvider();
            ReleasePointer();

            bool hasAsset = payload.Asset != null;
            bool hasInternal = !string.IsNullOrEmpty(payload.EntryId);
            if (!hasAsset && !hasInternal)
                return;

            _dragStartedInGesture = true;

            DragAndDrop.PrepareStartDrag();
            if (hasAsset)
            {
                DragAndDrop.objectReferences = new[] { payload.Asset };
                // Sub-assets must only advertise the exact object reference so path-based receivers
                // do not resolve the parent main asset instead.
                bool isSubAsset = AssetDatabase.IsSubAsset(payload.Asset);
                DragAndDrop.paths = !isSubAsset && !string.IsNullOrEmpty(payload.Path)
                    ? new[] { payload.Path }
                    : Array.Empty<string>();
            }
            else
            {
                // Missing entries only support internal group-move; never publish stale paths externally.
                DragAndDrop.objectReferences = Array.Empty<UnityEngine.Object>();
                DragAndDrop.paths = Array.Empty<string>();
            }

            if (hasInternal)
            {
                DragAndDrop.SetGenericData(InternalEntryIdKey, payload.EntryId);
                DragAndDrop.SetGenericData(InternalSourceGroupKey, payload.GroupId ?? string.Empty);
            }

            _onDragStarted?.Invoke();
            DragAndDrop.StartDrag(string.IsNullOrEmpty(payload.Title) ? "Favorite Asset" : payload.Title);
            evt.StopImmediatePropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId == _pointerId)
                ReleasePointer();
        }

        private void OnPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (evt.pointerId == _pointerId)
                _pointerId = -1;
        }

        private void ReleasePointer()
        {
            int captured = _pointerId;
            _pointerId = -1;
            if (captured >= 0 && target != null && target.HasPointerCapture(captured))
                target.ReleasePointer(captured);
        }
    }
}
