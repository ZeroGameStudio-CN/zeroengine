using System;
using Sirenix.OdinInspector.Editor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class InspectorWidgetAttribute : Attribute
    {
        internal readonly InspectorFieldBinding Binding;
        internal InspectorWidgetAttribute(InspectorFieldBinding binding) => Binding = binding;
    }

    internal sealed class InspectorWidgetDrawer : OdinAttributeDrawer<InspectorWidgetAttribute>
    {
        protected override void DrawPropertyLayout(GUIContent label)
        {
            var entry = Property.ValueEntry;
            if (entry == null || entry.ValueCount != 1 || !Property.State.Enabled)
            {
                CallNextDrawer(label);
                return;
            }
            var binding = Attribute.Binding;
            using var field = Property.Tree.UnitySerializedObject?.FindProperty(binding.Path);
            if (field == null || !field.editable || !binding.Draw(field, label ?? Property.Label ?? new GUIContent(Property.NiceName),
                entry.WeakSmartValue, value => entry.WeakSmartValue = value))
                CallNextDrawer(label);
        }
    }
}
