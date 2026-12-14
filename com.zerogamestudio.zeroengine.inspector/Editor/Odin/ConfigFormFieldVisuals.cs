using System;
using System.Collections.Generic;
using System.Reflection;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities.Editor;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class ConfigFormVisualFieldAttribute : Attribute { }

    [DrawerPriority(DrawerPriorityLevel.SuperPriority)]
    internal sealed class ConfigFormVisualFieldDrawer : OdinAttributeDrawer<ConfigFormVisualFieldAttribute>
    {
        protected override void DrawPropertyLayout(GUIContent label)
        {
            CallNextDrawer(label);
            if (Property.State.Visible && Property.ValueEntry?.ValueCount == 1)
                ConfigFormFieldVisuals.Draw(Property);
        }
    }

    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class ConfigFormProfileRowAttribute : Attribute
    {
        internal readonly string Heading;
        internal readonly bool Switch;
        internal ConfigFormProfileRowAttribute(string heading, bool useSwitch) { Heading = heading; Switch = useSwitch; }
    }

    internal sealed class ConfigFormProfileRowDrawer : OdinAttributeDrawer<ConfigFormProfileRowAttribute>
    {
        private static readonly GUIStyle Row = new() { padding = new RectOffset(8,6,1,1) };

        protected override void DrawPropertyLayout(GUIContent label)
        {
            if (!string.IsNullOrEmpty(Attribute.Heading))
            {
                EditorGUILayout.Space(2);
                InspectorSection.Subheading(Attribute.Heading);
            }
            using var row = new EditorGUILayout.VerticalScope(Row);
            if (Event.current.type == EventType.Repaint)
            {
                InspectorSection.Fill(row.rect,InspectorSection.Row);
                InspectorSection.Fill(new Rect(row.rect.x+6,row.rect.yMax-1,row.rect.width-12,1),InspectorSection.Surface);
            }
            if (Attribute.Switch && Property.ValueEntry?.ValueCount == 1 && Property.State.Enabled &&
                Property.ValueEntry.WeakSmartValue is bool value)
            {
                var rect = EditorGUILayout.GetControlRect(false,22);
                bool next = InspectorWidgetGUI.DrawSwitch(rect,label ?? Property.Label ?? GUIContent.none,ConfigFormPalette.Accent,value);
                if (next != value)
                {
                    Property.RecordForUndo("编辑 " + (label?.text ?? Property.NiceName));
                    Property.ValueEntry.WeakSmartValue = next;
                }
                return;
            }

            GUIHelper.PushLabelWidth(Mathf.Clamp(EditorGUIUtility.currentViewWidth*.39f,95f,164f));
            try { CallNextDrawer(label); }
            finally { GUIHelper.PopLabelWidth(); }
        }
    }

    // Only the locator attached to an active shared Inspector requests these attributes.
    public static class ConfigFormFieldVisuals
    {
        private static readonly Dictionary<Type, IReadOnlyDictionary<string,string>> Names = new();
        private static readonly Dictionary<Type, IReadOnlyDictionary<string,string>> Titles = new();
        public static void RegisterNames(Type type, IReadOnlyDictionary<string,string> names, IReadOnlyDictionary<string,string> titles)
        {
            Names[type] = names;
            Titles[type] = titles;
        }

        internal static bool HasNames(MemberInfo member) =>
            member?.DeclaringType != null && Names.ContainsKey(member.DeclaringType);

        internal static void Localize(MemberInfo member, List<Attribute> attributes)
        {
            if (!HasNames(member)) return;
            string name = ConfigFormLayout.MemberName(member.Name);
            if (!Names[member.DeclaringType].TryGetValue(name, out var label)) return;
            if (!attributes.Exists(a => a is LabelTextAttribute)) attributes.Add(new LabelTextAttribute(label));
            string section = null;
            for (int i = attributes.Count-1; i>=0; i--)
            {
                if (attributes[i] is not TitleAttribute title || !Titles[member.DeclaringType].TryGetValue(title.Title, out var translated)) continue;
                if (member is FieldInfo && string.IsNullOrEmpty(title.Subtitle) && title.Bold && title.HorizontalLine && title.TitleAlignment == TitleAlignments.Left && section == null)
                {
                    section = translated;
                    attributes.RemoveAt(i);
                }
                else attributes[i] = new TitleAttribute(translated,title.Subtitle,title.TitleAlignment,title.HorizontalLine,title.Bold);
            }
            if (member is FieldInfo field)
            {
                bool plainBoolean = field.FieldType == typeof(bool) && CanUseSwitch(field);
                attributes.Add(new ConfigFormProfileRowAttribute(section,plainBoolean));
            }
        }

        private static bool CanUseSwitch(FieldInfo field)
        {
            foreach (var attribute in field.GetCustomAttributesData())
            {
                var type = attribute.AttributeType;
                if (type == typeof(TitleAttribute) || type == typeof(LabelTextAttribute) || type == typeof(TooltipAttribute)) continue;
                if (typeof(PropertyAttribute).IsAssignableFrom(type) ||
                    type.Namespace?.StartsWith("Sirenix.",StringComparison.Ordinal) == true) return false;
            }
            return true;
        }

        internal static bool CanPreview(MemberInfo member)
        {
            if (member is not FieldInfo field || field.IsStatic || field.IsNotSerialized ||
                (!field.IsPublic && !field.IsDefined(typeof(SerializeField), false))) return false;
            var type = field.FieldType;
            if (type == typeof(AudioClip))
                return InspectorCharts.PrimaryClip(field.DeclaringType) != field;
            return type == typeof(Rect) || type == typeof(RectInt) || InspectorCharts.PrimaryClip(type) != null;
        }

        internal static void Draw(InspectorProperty property)
        {
            var value = property.ValueEntry.WeakSmartValue;
            bool centered = InspectorCharts.IsCentered(property.Info.GetMemberInfo() as FieldInfo);
            switch (value)
            {
                case Rect rect: InspectorCharts.DrawRect(rect.position, rect.size, centered); return;
                case RectInt ints: InspectorCharts.DrawRect(ints.position, ints.size, centered); return;
                case AudioClip clip when clip: InspectorCharts.DrawAudio(clip); return;
            }
            if (value != null && InspectorCharts.PrimaryClip(value.GetType())?.GetValue(value) is AudioClip primary && primary)
                InspectorCharts.DrawAudio(primary);
        }

    }
}
