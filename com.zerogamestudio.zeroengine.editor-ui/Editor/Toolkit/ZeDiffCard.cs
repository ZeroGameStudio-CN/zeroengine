using System;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Side-by-side Original vs Proposed diff comparison card with delta badge,
    /// long-value disclosure foldout, single-item revert button, and responsive stacking in narrow panes.
    /// </summary>
    public sealed class ZeDiffCard : VisualElement
    {
        public const float StackedThresholdWidth = 380f;
        private const int LongValueThreshold = 32;

        public string FieldLabel { get; }
        public string OriginalValue { get; }
        public string ProposedValue { get; }

        public ZeDiffCard(
            string fieldLabel,
            string originalValue,
            string proposedValue,
            string contextPath = null,
            string deltaText = null,
            ZeTone deltaTone = ZeTone.Accent,
            Action onRevert = null,
            string revertLabel = "撤回此项")
        {
            FieldLabel = fieldLabel ?? string.Empty;
            OriginalValue = originalValue ?? string.Empty;
            ProposedValue = proposedValue ?? string.Empty;

            AddToClassList("ze-diff");
            ZeTheme.AttachContainerScope(this, StackedThresholdWidth, "ze-diff--stacked");

            var header = new VisualElement();
            header.AddToClassList("ze-diff__header");

            var meta = new VisualElement();
            meta.AddToClassList("ze-diff__meta");

            var titleRow = new VisualElement();
            titleRow.AddToClassList("ze-diff__title-row");

            var field = new Label(FieldLabel) { enableRichText = false };
            field.AddToClassList("ze-diff__field");
            titleRow.Add(field);

            if (!string.IsNullOrEmpty(deltaText))
                titleRow.Add(ZeTheme.CreateBadge(deltaText, deltaTone));

            meta.Add(titleRow);

            if (!string.IsNullOrEmpty(contextPath))
            {
                var ctx = new Label(contextPath) { enableRichText = false };
                ctx.AddToClassList("ze-diff__context");
                meta.Add(ctx);
            }

            header.Add(meta);

            if (onRevert != null)
            {
                var revertBtn = ZeTheme.CreateButton(revertLabel, onRevert, ZeButtonVariant.Secondary, small: true);
                header.Add(revertBtn);
            }

            Add(header);

            bool symmetricTextMode = IsLong(OriginalValue) || IsLong(ProposedValue);

            var values = new VisualElement();
            values.AddToClassList("ze-diff__values");
            values.Add(BuildCell("原值", OriginalValue, proposed: false, symmetricTextMode: symmetricTextMode));
            values.Add(BuildCell("草稿", ProposedValue, proposed: true, symmetricTextMode: symmetricTextMode));
            Add(values);
        }

        private static bool IsLong(string value) =>
            value.Length > LongValueThreshold || value.Contains("\n") || value.Contains("\r");

        private static VisualElement BuildCell(string caption, string value, bool proposed, bool symmetricTextMode)
        {
            var cell = new VisualElement();
            cell.AddToClassList("ze-diff__cell");
            if (proposed) cell.AddToClassList("ze-diff__cell--proposed");

            var label = new Label(caption) { enableRichText = false };
            label.AddToClassList("ze-diff__cell-label");
            cell.Add(label);

            if (!symmetricTextMode)
            {
                var val = new Label(value.Length == 0 ? "∅" : value) { enableRichText = false };
                val.AddToClassList("ze-diff__cell-value");
                cell.Add(val);
            }
            else
            {
                var preview = new Label(value.Length == 0 ? "∅" : value.Replace('\r', ' ').Replace('\n', ' '))
                {
                    enableRichText = false,
                    tooltip = value
                };
                preview.AddToClassList("ze-diff__cell-value--text");
                cell.Add(preview);

                if (IsLong(value))
                {
                    var foldout = new Foldout { text = "展开完整文本", value = false };
                    foldout.style.marginTop = 4;
                    var full = new TextField { multiline = true, isReadOnly = true, value = value };
                    full.AddToClassList("ze-diff__long-field");
                    foldout.Add(full);
                    foldout.RegisterValueChangedCallback(evt =>
                        preview.style.display = evt.newValue ? DisplayStyle.None : DisplayStyle.Flex);
                    cell.Add(foldout);
                }
            }

            return cell;
        }
    }
}
