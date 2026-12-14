using System;
using System.Reflection;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal enum ShortFieldKind { FullRow, Number, Toggle }

    internal static class InspectorFieldPacking
    {
        internal const float Gap = 8f;

        // Narrow only ordinary, one-line fields. The host still invokes the original drawer.
        internal static ShortFieldKind Classify(FieldInfo member, InspectorWidget widget)
        {
            if (member == null || (widget != InspectorWidget.Default && widget != InspectorWidget.Switch))
                return ShortFieldKind.FullRow;
            Type type = member.FieldType;
            bool number = type == typeof(float) || type == typeof(int);
            if ((!number && type != typeof(bool)) || (number && widget != InspectorWidget.Default))
                return ShortFieldKind.FullRow;
            foreach (var attribute in member.GetCustomAttributesData())
            {
                var declared = attribute.AttributeType;
                if (typeof(PropertyAttribute).IsAssignableFrom(declared) && declared != typeof(TooltipAttribute) &&
                    declared != typeof(MinAttribute)) return ShortFieldKind.FullRow;
            }
            if (InspectorWidgetCatalog.KeepNative?.Invoke(member) == true) return ShortFieldKind.FullRow;
            return number ? ShortFieldKind.Number : ShortFieldKind.Toggle;
        }

        internal static bool Fits(float rowWidth, float labelWidth, ShortFieldKind kind)
        {
            if (kind == ShortFieldKind.FullRow || !(rowWidth > 0) || !(labelWidth >= 0)) return false;
            float cell = (rowWidth - Gap) * .5f;
            float minimum = kind == ShortFieldKind.Toggle ? labelWidth + 84f :
                Mathf.Max(labelWidth + 76f, (labelWidth + 6f) / .55f);
            return cell >= Mathf.Max(158f, minimum);
        }
    }
}
