using System;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Preview.Editor
{
    /// <summary>Read-only view of a single gate. No discovery, registration, activation or asset scan.</summary>
    public static class PreviewSessionView
    {
        public static VisualElement Build(FeatureGateDescriptor declaration)
        {
            if (declaration == null) throw new ArgumentNullException(nameof(declaration));
            var body = new VisualElement { name = "preview-session" };
            body.AddToClassList("ze-shell__content");
            ZeTheme.Attach(body);

            bool found = FeatureGateRuntime.TryGet(declaration.Id, out var registered);
            if (found && !registered.Matches(declaration))
            {
                body.Add(new ZeNoticeBanner("功能声明不一致", "同一编号的功能声明不一致。请核对来源。", ZeTone.Warning));
                return body;
            }

            var values = new VisualElement();
            values.AddToClassList("ze-diff__values");
            values.style.marginBottom = 8;
            ZeTheme.AttachContainerScope(values, 320f, "ze-diff--stacked");

            bool enabled = FeatureGateRuntime.IsEnabled(declaration.Id);
            var current = BuildStateCell("当前会话", enabled ? "开启" : "关闭", highlighted: true);
            current.name = "preview-session-current";
            values.Add(current);
            values.Add(BuildStateCell("正式运行默认值", declaration.ProductionEnabled ? "开启" : "关闭", highlighted: false));
            body.Add(values);

            if (!string.IsNullOrEmpty(declaration.Summary))
            {
                var summary = new Label(declaration.Summary) { enableRichText = false };
                summary.AddToClassList("ze-text-caption");
                body.Add(summary);
            }
            return body;
        }

        private static VisualElement BuildStateCell(string caption, string value, bool highlighted)
        {
            var cell = new VisualElement();
            cell.AddToClassList("ze-diff__cell");
            if (highlighted)
            {
                cell.AddToClassList("ze-diff__cell--proposed");
                cell.style.marginLeft = 0;
                cell.style.marginRight = 8;
            }
            var lbl = new Label(caption) { enableRichText = false };
            lbl.AddToClassList("ze-diff__cell-label");
            cell.Add(lbl);

            var val = new Label(value) { enableRichText = false };
            val.AddToClassList("ze-diff__cell-value");
            val.AddToClassList("ze-number");
            cell.Add(val);
            return cell;
        }
    }
}
