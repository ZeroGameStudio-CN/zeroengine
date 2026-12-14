using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Inspector
{
    internal static class InspectorFieldView
    {
        internal static void AppendValueFields(VisualElement parent, SerializedObject source,
            IReadOnlyList<ConfigFormGroup> groups, ConfigFormResolution resolution, bool writable,
            string query = null, bool nativeInspector = false)
        {
            var terms = ConfigFormFieldQuery.Terms(query);
            var displayed = new HashSet<string>(StringComparer.Ordinal);
            var common = new VisualElement();
            common.AddToClassList("cfg-common-fields");
            common.SetEnabled(writable);
            var cells = new VisualElement();
            cells.AddToClassList("cfg-common-cells");
            int first = parent.childCount;
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                if (group?.fields == null || group.fields.Count == 0) continue;
                var section = ValueSection(GroupName(group), $"value-group-{index}", writable);
                var foldout = section.Q<Toggle>();
                if (foldout != null && group.role != InspectorSectionRole.General)
                {
                    foldout.style.borderLeftWidth = 3;
                    foldout.style.borderLeftColor = InspectorSection.Tint(group.role);
                    foldout.style.paddingLeft = 5;
                }
                VisualElement pending = null;
                string previousLabel = null;
                ShortFieldKind previousKind = ShortFieldKind.FullRow;
                int sectionFields = 0;
                foreach (var slot in group.fields)
                {
                    var field = ResolveSlot(slot, resolution);
                    if (string.IsNullOrEmpty(field.Path) || !displayed.Add(field.Path)) continue;
                    using var property = source.FindProperty(field.Path);
                    if (property == null) continue;
                    string label = DisplayLabel(slot, field);
                    if (!ConfigFormFieldQuery.Matches(terms, label, field.Label, field.Path, group.label)) continue;
                    if (slot.pinned && ConfigFormLayout.CanPin(property))
                    {
                        AddCommonField(cells, property, field, label, slot.display);
                        continue;
                    }

                    sectionFields++;
                    var kind = group.pairShortFields && !source.isEditingMultipleObjects
                        ? InspectorFieldPacking.Classify(ConfigFormSuggestedLayout.FindField(source.targetObject.GetType(),field.Path),slot.display.widget)
                        : ShortFieldKind.FullRow;
                    if (kind == ShortFieldKind.FullRow)
                    {
                        pending = null;
                        DrawValue(section,property,field,label,slot.display);
                        continue;
                    }

                    var cell = new VisualElement { userData = field.Path };
                    cell.AddToClassList("cfg-field-cell");
                    DrawValue(cell,property,field,label,slot.display);
                    if (pending != null && previousKind == kind)
                    {
                        JoinPair(section,pending,cell,previousLabel,label,kind);
                        pending = null;
                    }
                    else
                    {
                        section.Add(cell);
                        pending = cell;
                        previousLabel = label;
                        previousKind = kind;
                    }
                }
                if (sectionFields != 0)
                {
                    if (nativeInspector)
                    {
                        section.viewDataKey = terms.Length > 0 ? null : $"cfg.{source.targetObject.GetType().FullName}.{group.label}";
                        section.SetValueWithoutNotify(terms.Length > 0 || groups.Count <= 3 || index < 2);
                        var total = new Label(sectionFields.ToString());
                        total.AddToClassList("cfg-native-count");
                        section.Q<Toggle>()?.Add(total);
                    }
                    parent.Add(section);
                }
            }

            if (cells.childCount != 0)
            {
                var heading = new Label("常用参数");
                heading.AddToClassList("cfg-common-title");
                common.Add(heading);
                common.Add(cells);
                parent.Insert(first, common);
            }

            var remaining = ValueSection("未分组", "unassigned-values", writable);
            int remainingCount = 0;
            foreach (var field in resolution.Unassigned)
            {
                if (!displayed.Add(field.Path)) continue;
                if (!ConfigFormFieldQuery.Matches(terms, field.Label, field.Path, "未分组")) continue;
                using var property = source.FindProperty(field.Path);
                if (property == null) continue;
                DrawValue(remaining, property, field, field.Label);
                remainingCount++;
            }

            if (remainingCount > 0) parent.Add(remaining);
            if (terms.Length > 0 && parent.childCount == first)
                parent.Add(new HelpBox("没有匹配字段。", HelpBoxMessageType.Info));
        }

        private static void JoinPair(Foldout section, VisualElement left, VisualElement right,
            string leftLabel, string rightLabel, ShortFieldKind kind)
        {
            var parent = section.contentContainer;
            int position = parent.IndexOf(left);
            var pair = new VisualElement();
            pair.AddToClassList("cfg-field-pair");
            left.RemoveFromHierarchy();
            parent.Insert(position,pair);
            pair.Add(left);
            pair.Add(right);

            pair.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                var title = section.Q<Toggle>()?.Q<Label>(className:"unity-toggle__text") ?? section.Q<Toggle>()?.Q<Label>();
                if (title == null) return;
                float Width(string text) => title.MeasureTextSize(text,0,VisualElement.MeasureMode.Undefined,0,VisualElement.MeasureMode.Undefined).x;
                float labelWidth = Mathf.Max(Width(leftLabel),Width(rightLabel));
                bool wide = labelWidth > 0 && InspectorFieldPacking.Fits(evt.newRect.width-8,labelWidth,kind);
                pair.EnableInClassList("cfg-pair-wide",wide);
            });
        }

        private static void AddCommonField(VisualElement cells, SerializedProperty property, ConfigFormField field, string label, InspectorDisplay display)
        {
            var cell = new VisualElement();
            cell.AddToClassList("cfg-common-cell");
            bool compact = display.widget==InspectorWidget.Default && property.propertyType is (SerializedPropertyType.Float or SerializedPropertyType.Integer or SerializedPropertyType.Enum);
            if (compact)
            {
                cell.AddToClassList("cfg-common-compact");
                var heading = new Label(label) { tooltip = property.tooltip };
                heading.AddToClassList("cfg-common-label");
                cell.Add(heading);
            }
            if (property.propertyType == SerializedPropertyType.ObjectReference)
            {
                var row = new VisualElement();
                row.AddToClassList("cfg-reference-row");
                var image = new Image { name = "config-artwork-thumb", scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                image.AddToClassList("cfg-reference-image");
                image.style.backgroundColor = ConfigFormPalette.PreviewTile;
                row.Add(image);
                var value = new VisualElement();
                value.AddToClassList("cfg-reference-value");
                DrawValue(value, property, field, label,display);
                row.Add(value);
                cell.Add(row);
                UpdateArtwork(property);
                image.TrackPropertyValue(property, UpdateArtwork);

                void UpdateArtwork(SerializedProperty reference)
                {
                    var target = reference.hasMultipleDifferentValues ? null : reference.objectReferenceValue;
                    image.sprite = null;
                    image.image = null;
                    if (target is Sprite sprite) image.sprite = sprite;
                    else if (target is Texture2D texture) image.image = texture;
                    image.style.display = target && (target is Sprite || target is Texture2D)
                        ? DisplayStyle.Flex : DisplayStyle.None;
                }
            }
            else
            {
                DrawValue(cell, property, field, compact ? string.Empty : label,display);
            }
            cells.Add(cell);
        }

        private static void DrawValue(VisualElement parent, SerializedProperty property, ConfigFormField field, string label, InspectorDisplay display=default)
        {
            var source=property.serializedObject;
            var member=ConfigFormSuggestedLayout.FindField(source.targetObject.GetType(),field.Path);
            var binding = InspectorFieldBinding.Create(property, member, display);
            if (binding != null)
            {
                var custom = binding.Native(source, label);
                custom.tooltip=property.tooltip;
                parent.Add(custom);
                return;
            }
            var control = new PropertyField
            {
                bindingPath = field.Path,
                label = label,
                tooltip = property.tooltip
            };
            control.AddToClassList("unity-base-field__aligned");
            var preview=InspectorNativePreview.For(source,property,member,control);
            if(preview!=null)
            {
                parent.Add(preview);
                return;
            }
            control.AddToClassList("cfg-property");
            parent.Add(control);
        }

        internal static ConfigFormField ResolveSlot(ConfigFormSlot slot, ConfigFormResolution resolution)
        {
            if (slot != null && !string.IsNullOrEmpty(slot.path) &&
                resolution.Fields.TryGetValue(slot.path, out var field) && field.Signature == slot.signature)
                return field;

            return default;
        }

        internal static string DisplayLabel(ConfigFormSlot slot, ConfigFormField field) =>
            string.IsNullOrWhiteSpace(slot.label) ? field.Label : slot.label;

        internal static string GroupName(ConfigFormGroup group) =>
            string.IsNullOrWhiteSpace(group.label) ? "未命名分组" : group.label;

        private static Foldout ValueSection(string title, string key, bool writable)
        {
            var section = new Foldout { text = title, value = true, viewDataKey = key };
            section.AddToClassList("cfg-value-group");
            section.contentContainer.SetEnabled(writable);
            return section;
        }

    }
}
