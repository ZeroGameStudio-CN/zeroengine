using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace ZeroEngine.Inspector
{
    internal static class InspectorWidgetDesigner
    {
        internal static VisualElement Build(InspectorDisplay previous, InspectorWidget[] choices,
            Dictionary<InspectorWidget, InspectorDisplay> defaults, Action<InspectorDisplay> apply)
        {
            var panel = new VisualElement { name = "ze-widget-designer" };
            panel.AddToClassList("ze-widget-designer");
            int start = Array.IndexOf(choices, previous.widget);
            if (start >= 0) defaults[previous.widget] = previous;
            else start = 0;
            var mode = new PopupField<string>("显示控件", choices.Select(InspectorWidgetCatalog.Caption).ToList(), start) { name = "ze-widget-kind" };
            var xScale = new VisualElement();
            var low = Number("下限", "ze-widget-min");
            var high = Number("上限", "ze-widget-max");
            var yScale = new VisualElement();
            var lowY = Number("Y 下限", "ze-widget-y-min");
            var highY = Number("Y 上限", "ze-widget-y-max");
            var unit = new TextField("单位") { name = "ze-widget-unit", isDelayed = true };
            var tones = new List<string> { "Unity 蓝", "琥珀", "紫罗兰", "青蓝" };
            var tone = new PopupField<string>("强调色", tones, 0) { name = "ze-widget-tone" };
            var warning = new HelpBox("每个坐标轴的上限必须大于下限，两端都必须是有限数。", HelpBoxMessageType.Warning);
            InspectorWidget current = choices[start];
            var button = new Button(() => apply(Selected())) { name = "ze-widget-apply", text = "应用到草稿" };
            xScale.Add(low); xScale.Add(high);
            yScale.Add(lowY); yScale.Add(highY);
            panel.Add(mode); panel.Add(xScale); panel.Add(yScale); panel.Add(unit); panel.Add(tone); panel.Add(warning); panel.Add(button);

            Restore(current);
            mode.RegisterValueChangedCallback(_ =>
            {
                defaults[current] = Selected();
                current = choices[mode.index];
                Restore(current);
            });
            foreach (var number in new[] { low, high, lowY, highY }) number.RegisterValueChangedCallback(_ => Refresh());
            return panel;

            InspectorDisplay Selected() => new()
            {
                widget = current,
                minimum = low.value, maximum = high.value,
                minimumY = lowY.value, maximumY = highY.value,
                unit = unit.value?.Trim(), tone = (InspectorTone)tone.index
            };

            void Restore(InspectorWidget kind)
            {
                var value = defaults[kind];
                low.SetValueWithoutNotify(value.minimum); high.SetValueWithoutNotify(value.maximum);
                lowY.SetValueWithoutNotify(value.minimumY); highY.SetValueWithoutNotify(value.maximumY);
                unit.SetValueWithoutNotify(value.unit ?? "");
                tone.SetValueWithoutNotify(tones[Math.Clamp((int)value.tone, 0, tones.Count - 1)]);
                Refresh();
            }

            void Refresh()
            {
                bool xy = current == InspectorWidget.Position;
                bool bounded = xy || current is InspectorWidget.Meter or InspectorWidget.Interval;
                low.label = xy ? "X 下限" : "下限";
                high.label = xy ? "X 上限" : "上限";
                xScale.style.display = bounded ? DisplayStyle.Flex : DisplayStyle.None;
                yScale.style.display = xy ? DisplayStyle.Flex : DisplayStyle.None;
                unit.style.display = bounded ? DisplayStyle.Flex : DisplayStyle.None;
                tone.style.display = current == InspectorWidget.Default ? DisplayStyle.None : DisplayStyle.Flex;
                bool valid = Selected().Valid;
                warning.style.display = valid ? DisplayStyle.None : DisplayStyle.Flex;
                button.SetEnabled(valid);
            }
        }

        private static FloatField Number(string label, string name) => new(label) { name = name, isDelayed = true };
    }
}
