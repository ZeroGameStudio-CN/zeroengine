using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Inspector
{
    /// <summary>Both Inspector hosts bind the same serialized member and validate the same proposed edit.</summary>
    internal sealed partial class InspectorFieldBinding
    {
        internal readonly string Path;
        internal readonly InspectorDisplay Display;
        private readonly Type memberType;
        private readonly string[] enumNames;
        private readonly string[] enumDisplayNames;
        private readonly InspectorWidgetGUI widget;

        private InspectorFieldBinding(SerializedProperty property, Type type, InspectorDisplay display)
        {
            Path = property.propertyPath;
            memberType = type;
            Display = display;
            enumNames = type.IsEnum ? property.enumNames : null;
            enumDisplayNames = type.IsEnum ? property.enumDisplayNames : null;
            widget = new InspectorWidgetGUI(display, type, enumNames, enumDisplayNames);
        }

        internal static InspectorFieldBinding Create(SerializedProperty property, FieldInfo field, InspectorDisplay display)
        {
            if (display.widget == InspectorWidget.Default || !display.Valid || property == null ||
                property.serializedObject.isEditingMultipleObjects ||
                Array.IndexOf(InspectorWidgetCatalog.Options(property, field), display.widget) < 0) return null;
            return new InspectorFieldBinding(property, field.FieldType, display);
        }

        private object Read(SerializedProperty property)
        {
            if (memberType == typeof(bool)) return property.boolValue;
            if (memberType == typeof(int)) return property.intValue;
            if (memberType == typeof(float)) return property.floatValue;
            if (memberType == typeof(Vector2)) return property.vector2Value;
            int index = property.enumValueIndex;
            return index >= 0 && index < enumNames.Length ? Enum.Parse(memberType, enumNames[index]) : null;
        }

        internal static bool Drawable(object value) => value switch
        {
            float n => InspectorDisplay.Finite(n),
            Vector2 v => InspectorDisplay.Finite(v.x) && InspectorDisplay.Finite(v.y),
            null => false,
            _ => true
        };

        // The native host stages a SerializedProperty; Odin owns the mutation and its ValueEntry callbacks.
        // Either route is entered only for an actual changed, correctly typed, single-target value.
        internal bool Commit(SerializedProperty property, object previous, object proposed, Action<object> hostWrite = null)
        {
            if (property == null || property.propertyPath != Path || !property.editable ||
                property.serializedObject.isEditingMultipleObjects || property.hasMultipleDifferentValues ||
                proposed?.GetType() != memberType || !Drawable(proposed) || Equals(previous, proposed)) return false;
            if (hostWrite == null && !Equals(Read(property), previous)) return false;
            int enumIndex = -1;
            if (memberType.IsEnum)
            {
                enumIndex = Array.IndexOf(enumNames, Enum.GetName(memberType, proposed));
                if (enumIndex < 0) return false;
            }

            if (hostWrite != null) hostWrite(proposed);
            else if (proposed is bool b) property.boolValue = b;
            else if (proposed is int i) property.intValue = i;
            else if (proposed is float f) property.floatValue = f;
            else if (proposed is Vector2 v) property.vector2Value = v;
            else property.enumValueIndex = enumIndex;
            return true;
        }

        internal bool Draw(SerializedProperty property, GUIContent label, object hostValue = null, Action<object> hostWrite = null, float widthHint = 0)
        {
            if (property == null || property.hasMultipleDifferentValues) return false;
            object value = hostValue ?? Read(property);
            if (value?.GetType() != memberType || !Drawable(value)) return false;
            var rect = widget.Allocate(label, widthHint, out var row);
            var caption = EditorGUI.BeginProperty(rect, label, property);
            try
            {
                using var disabled = new EditorGUI.DisabledScope(!property.editable);
                if (widget.Draw(rect, row, caption, value, out var next))
                    Commit(property, value, next, hostWrite);
                return true;
            }
            finally { EditorGUI.EndProperty(); }
        }

        internal VisualElement Native(SerializedObject source, string label)
        {
            var retained = Retained(source, label);
            if (retained != null) return retained;
            var caption = new GUIContent(label);
            IMGUIContainer container = null;
            container = new IMGUIContainer(() =>
            {
                if (!source.targetObject) return;
                bool pending = source.hasModifiedProperties;
                if (!pending) source.UpdateIfRequiredOrScript();
                using var property = source.FindProperty(Path);
                if (property == null) return;
                caption.tooltip = property.tooltip;
                if (!Draw(property, caption, widthHint: container.contentRect.width)) EditorGUILayout.PropertyField(property, caption, true);
                if (!pending && source.hasModifiedProperties) source.ApplyModifiedProperties();
            })
            {
                name = "ze-widget-" + Path,
                userData = Path
            };
            container.AddToClassList("cfg-property");
            container.style.minHeight = widget.MinimumHeight + 3;
            container.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (Mathf.Abs(evt.newRect.width - evt.oldRect.width) > .5f) container.MarkDirtyLayout();
            });
            return container;
        }
    }
}
