using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    // Values are persisted in layout assets. Append new kinds; keep the original ordinal values stable.
    internal enum InspectorWidget { Default = 0, Meter = 1, Interval = 2, Segments = 3, Position = 4, Switch = 5 }
    internal enum InspectorTone { Blue, Amber, Violet, Cyan }

    [Serializable]
    internal struct InspectorDisplay
    {
        public InspectorWidget widget;
        public InspectorTone tone;
        public float minimum, maximum;
        public float minimumY, maximumY;
        public string unit;

        internal bool ValidBounds => ValidScale(minimum, maximum);
        internal bool Valid => widget switch
        {
            InspectorWidget.Default or InspectorWidget.Segments or InspectorWidget.Switch => true,
            InspectorWidget.Meter or InspectorWidget.Interval => ValidBounds,
            InspectorWidget.Position => ValidBounds && ValidScale(minimumY, maximumY),
            _ => false
        };

        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool ValidScale(float a, float b) => Finite(a) && Finite(b) && b > a && Finite(b - a);

        internal Color Ink => tone switch
        {
            InspectorTone.Amber => ConfigFormPalette.WindowInk,
            InspectorTone.Cyan => ConfigFormPalette.AudioInk,
            InspectorTone.Violet => EditorGUIUtility.isProSkin ? new Color32(172, 160, 190, 255) : new Color32(108, 92, 134, 255),
            _ => ConfigFormPalette.Accent
        };
    }

    internal static class InspectorWidgetCatalog
    {
        private static readonly InspectorWidget[] Plain = { InspectorWidget.Default };
        private static readonly InspectorWidget[] Numbers = { InspectorWidget.Default, InspectorWidget.Meter };
        private static readonly InspectorWidget[] Vectors = { InspectorWidget.Default, InspectorWidget.Interval, InspectorWidget.Position };
        private static readonly InspectorWidget[] Switches = { InspectorWidget.Default, InspectorWidget.Switch, InspectorWidget.Segments };
        private static readonly InspectorWidget[] Choices = { InspectorWidget.Default, InspectorWidget.Segments };

        // Installed integrations can reserve a member for their own attributed drawer.
        internal static Func<FieldInfo, bool> KeepNative;

        internal static InspectorWidget[] Options(SerializedProperty property, FieldInfo field)
        {
            if (property == null || field == null || (property.isArray && property.propertyType != SerializedPropertyType.String)) return Plain;
            foreach (var attribute in field.GetCustomAttributesData())
            {
                var type = attribute.AttributeType;
                if (typeof(PropertyAttribute).IsAssignableFrom(type) && type != typeof(TooltipAttribute) &&
                    type != typeof(HeaderAttribute) && type != typeof(SpaceAttribute)) return Plain;
            }
            if (KeepNative?.Invoke(field) == true) return Plain;
            var member = field.FieldType;
            if (member == typeof(float) || member == typeof(int)) return Numbers;
            if (member == typeof(Vector2)) return Vectors;
            if (member == typeof(bool)) return Switches;
            return member.IsEnum && !member.IsDefined(typeof(FlagsAttribute), false) &&
                property.enumNames.Length >= 2 && property.enumNames.Length <= 5 ? Choices : Plain;
        }

        internal static string Caption(InspectorWidget kind) => kind switch
        {
            InspectorWidget.Switch => "单行开关",
            InspectorWidget.Meter => "数值条",
            InspectorWidget.Interval => "双端区间",
            InspectorWidget.Segments => "分段选择",
            InspectorWidget.Position => "二维坐标",
            _ => "原生字段"
        };

        internal static InspectorDisplay Default(InspectorWidget kind, SerializedProperty field)
        {
            var display = new InspectorDisplay { widget = kind, minimum = 0, maximum = 1, minimumY = -1, maximumY = 1, unit = "" };
            if (kind == InspectorWidget.Meter)
            {
                float value = field.propertyType == SerializedPropertyType.Integer ? field.intValue : field.floatValue;
                if (InspectorDisplay.Finite(value))
                {
                    display.minimum = Mathf.Min(0, Mathf.Floor(value));
                    display.maximum = Mathf.Max(1, Mathf.Ceil(value));
                }
            }
            else if (kind == InspectorWidget.Interval || kind == InspectorWidget.Position)
            {
                var value = field.vector2Value;
                if (!InspectorDisplay.Finite(value.x) || !InspectorDisplay.Finite(value.y)) return display;
                if (kind == InspectorWidget.Interval)
                {
                    display.minimum = Mathf.Min(0, Mathf.Floor(Mathf.Min(value.x, value.y)));
                    display.maximum = Mathf.Max(1, Mathf.Ceil(Mathf.Max(value.x, value.y)));
                }
                else
                {
                    display.maximum = Mathf.Max(1, Mathf.Ceil(Mathf.Abs(value.x)));
                    display.minimum = -display.maximum;
                    display.maximumY = Mathf.Max(1, Mathf.Ceil(Mathf.Abs(value.y)));
                    display.minimumY = -display.maximumY;
                }
            }
            return display;
        }
    }
}
