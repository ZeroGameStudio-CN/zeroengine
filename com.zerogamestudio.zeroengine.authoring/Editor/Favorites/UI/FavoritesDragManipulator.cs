using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Favorites.Editor
{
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

        public bool ConsumeDragOccurred() { if (!_dragStartedInGesture) return false; _dragStartedInGesture = false; return true; }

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

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (_pointerId >= 0 || !CanStartManipulation(evt)) return;
            var el = evt.target as VisualElement;
            if (el is Button || el?.GetFirstAncestorOfType<Button>() != null) return;
            _dragStartedInGesture = false; _pointerStart = evt.position; _pointerId = evt.pointerId;
            target.CapturePointer(_pointerId);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (evt.pointerId != _pointerId || !target.HasPointerCapture(_pointerId) || (evt.position - _pointerStart).sqrMagnitude < DragThresholdSqr) return;
            var payload = _payloadProvider();
            ReleasePointer();
            bool hasAsset = payload.Asset != null, hasInternal = !string.IsNullOrEmpty(payload.EntryId);
            if (!hasAsset && !hasInternal) return;

            _dragStartedInGesture = true;
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.objectReferences = hasAsset ? new[] { payload.Asset } : Array.Empty<UnityEngine.Object>();
            DragAndDrop.paths = hasAsset && !AssetDatabase.IsSubAsset(payload.Asset) && !string.IsNullOrEmpty(payload.Path) ? new[] { payload.Path } : Array.Empty<string>();
            if (hasInternal)
            {
                DragAndDrop.SetGenericData(InternalEntryIdKey, payload.EntryId);
                DragAndDrop.SetGenericData(InternalSourceGroupKey, payload.GroupId ?? string.Empty);
            }
            _onDragStarted?.Invoke();
            DragAndDrop.StartDrag(string.IsNullOrEmpty(payload.Title) ? "Favorite Asset" : payload.Title);
            evt.StopImmediatePropagation();
        }

        private void OnPointerUp(PointerUpEvent evt) { if (evt.pointerId == _pointerId) ReleasePointer(); }
        private void OnPointerCaptureOut(PointerCaptureOutEvent evt) { if (evt.pointerId == _pointerId) _pointerId = -1; }
        private void ReleasePointer() { int id = _pointerId; _pointerId = -1; if (id >= 0 && target != null && target.HasPointerCapture(id)) target.ReleasePointer(id); }
    }
}
