using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Inspector
{
    internal sealed partial class ConfigFormWindow
    {
        private readonly Dictionary<VisualElement, (ConfigFormGroup Group, int Index, string Before)> dropTargets = new();
        private VisualElement activeGrip, dropHover, dragPreview, insertionLine;
        private Label dragDestination;
        private FieldDrag dragField;
        private int dragPointer;
        private Vector2 dragStart, dragPoint;
        private bool movingField;
        private IVisualElementScheduledItem dragScroll;

        private void BindGrip(VisualElement grip, FieldDrag field)
        {
            grip.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0 || activeGrip != null || !IsCurrentDrag(field)) return;
                activeGrip = grip;
                dragField = field;
                dragPointer = e.pointerId;
                dragStart = dragPoint = e.position;
                grip.Focus();
                grip.CapturePointer(dragPointer);
                e.StopPropagation();
            });
            grip.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (grip != activeGrip || e.pointerId != dragPointer) return;
                if ((e.pressedButtons & 1) == 0) { EndFieldDrag(); return; }
                dragPoint = e.position;
                if (!movingField && (dragPoint - dragStart).sqrMagnitude < 16f) return;
                if (!movingField)
                {
                    movingField = true;
                    BeginDragPreview();
                    dragScroll = grip.schedule.Execute(ScrollDuringDrag).Every(35);
                }
                PickDropTarget();
                PositionPreview();
                e.StopPropagation();
            });
            grip.RegisterCallback<PointerUpEvent>(e =>
            {
                if (grip != activeGrip || e.pointerId != dragPointer || e.button != 0) return;
                dragPoint = e.position;
                if (movingField) PickDropTarget();
                var item = dragField;
                var destination = dropHover;
                EndFieldDrag();
                if (destination != null && dropTargets.TryGetValue(destination, out var slot))
                    MoveField(item, slot.Group, slot.Index);
                e.StopPropagation();
            });
            grip.RegisterCallback<KeyDownEvent>(e =>
            {
                if (activeGrip == grip && e.keyCode == KeyCode.Escape) { EndFieldDrag(); e.StopPropagation(); }
            });
            grip.RegisterCallback<PointerCaptureOutEvent>(e => { if (activeGrip == grip && e.pointerId == dragPointer) EndFieldDrag(); });
            grip.RegisterCallback<PointerCancelEvent>(e => { if (activeGrip == grip && e.pointerId == dragPointer) EndFieldDrag(); });
            grip.RegisterCallback<DetachFromPanelEvent>(_ => { if (activeGrip == grip) EndFieldDrag(); });
        }

        private void BeginDragPreview()
        {
            activeGrip.parent.AddToClassList("cfg-drag-source");
            dragPreview = new VisualElement
            {
                name = "field-drag-preview", pickingMode = PickingMode.Ignore, usageHints = UsageHints.DynamicTransform
            };
            dragPreview.AddToClassList("cfg-drag-preview");
            string name = dragField.Slot == null ? dragField.Field.Label : InspectorFieldView.DisplayLabel(dragField.Slot, dragField.Field);
            var title = new Label(name) { name = "field-drag-name", pickingMode = PickingMode.Ignore };
            title.AddToClassList("cfg-drag-name");
            dragDestination = new Label { name = "field-drag-destination", pickingMode = PickingMode.Ignore };
            dragDestination.AddToClassList("cfg-drag-destination");
            dragDestination.style.display = DisplayStyle.None;
            dragPreview.Add(title);
            dragPreview.Add(dragDestination);
            dragPreview.RegisterCallback<GeometryChangedEvent>(_ => PositionPreview());
            insertionLine = new VisualElement { name = "field-insertion-line", pickingMode = PickingMode.Ignore };
            insertionLine.AddToClassList("cfg-insertion-line");
            rootVisualElement.Add(dragPreview);
        }

        private void PositionPreview()
        {
            if (dragPreview == null) return;
            var root = rootVisualElement;
            var point = root.WorldToLocal(dragPoint);
            Rect area = root.contentRect;
            float maxWidth = Mathf.Max(1, Mathf.Min(260, area.width - 8));
            dragPreview.style.maxWidth = maxWidth;
            float width = dragPreview.layout.width > 0 ? dragPreview.layout.width : maxWidth;
            float height = dragPreview.layout.height > 0 ? dragPreview.layout.height : 44;
            const float gap = 12;
            float x = point.x + gap + width <= area.xMax - 4 ? point.x + gap : point.x - gap - width;
            float y = point.y + gap + height <= area.yMax - 4 ? point.y + gap : point.y - gap - height;
            dragPreview.style.translate = new Translate(
                Mathf.Clamp(x, area.xMin + 4, Mathf.Max(area.xMin + 4, area.xMax - 4 - width)),
                Mathf.Clamp(y, area.yMin + 4, Mathf.Max(area.yMin + 4, area.yMax - 4 - height)));
        }

        private void PickDropTarget()
        {
            var pick = activeGrip?.panel?.Pick(dragPoint);
            while (pick != null && !dropTargets.ContainsKey(pick)) pick = pick.parent;
            if (pick != null)
            {
                var target = dropTargets[pick];
                if (!IsCurrentDrag(dragField) || !TryGetDropIndex(dragField.Group, dragField.Slot, target.Group, target.Index, out _))
                    pick = null;
            }
            if (dropHover == pick) return;
            dropHover?.RemoveFromClassList("cfg-drop-active");
            insertionLine.RemoveFromHierarchy();
            dropHover = pick;
            if (pick == null)
            {
                dragDestination.style.display = DisplayStyle.None;
                return;
            }

            var slot = dropTargets[pick];
            pick.AddToClassList("cfg-drop-active");
            pick.Add(insertionLine);
            string group = slot.Group == null ? "移出分组" : InspectorFieldView.GroupName(slot.Group);
            dragDestination.text = slot.Group == null ? group : slot.Before == null
                ? group + " · 放在组末" : group + " · 放在「" + slot.Before + "」前";
            dragDestination.style.display = DisplayStyle.Flex;
        }

        // Every target represents the gap before a field or the tail of a group.
        // Account for removing the source before inserting it in the same list.
        internal static bool TryGetDropIndex(ConfigFormGroup source, ConfigFormSlot field, ConfigFormGroup destination,
            int before, out int index)
        {
            index = Mathf.Clamp(before, 0, destination?.fields?.Count ?? 0);
            if (source == null) return destination != null;
            int original = source.fields?.IndexOf(field) ?? -1;
            if (original < 0) return false;
            if (source != destination) return true;
            if (index > original) index--;
            return index != original;
        }

        private void ScrollDuringDrag()
        {
            var scroll = activeGrip?.GetFirstAncestorOfType<ScrollView>();
            if (scroll == null || !scroll.contentViewport.worldBound.Contains(dragPoint)) return;
            var bounds = scroll.contentViewport.worldBound;
            const float edge = 22f;
            float velocity = Mathf.Clamp01((dragPoint.y - bounds.yMax + edge) / edge) -
                             Mathf.Clamp01((bounds.yMin + edge - dragPoint.y) / edge);
            if (velocity == 0) return;
            scroll.scrollOffset += Vector2.up * (velocity * 14f);
            PickDropTarget();
        }

        private void EndFieldDrag()
        {
            var grip = activeGrip;
            grip?.parent?.RemoveFromClassList("cfg-drag-source");
            dragPreview?.RemoveFromHierarchy();
            insertionLine?.RemoveFromHierarchy();
            dragPreview = insertionLine = null;
            dragDestination = null;
            activeGrip = null;
            dragField = null;
            movingField = false;
            dragScroll?.Pause();
            dragScroll = null;
            dropHover?.RemoveFromClassList("cfg-drop-active");
            dropHover = null;
            if (grip?.panel != null && grip.HasPointerCapture(dragPointer)) grip.ReleasePointer(dragPointer);
        }

        private void ClearDragTargets() { EndFieldDrag(); dropTargets.Clear(); }
    }
}
