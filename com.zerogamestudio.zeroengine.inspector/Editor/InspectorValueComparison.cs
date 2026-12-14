using System;
using System.Globalization;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    internal static class InspectorValueComparison
    {
        internal static void Append(VisualElement parent, string signature, string before, string after)
        {
            string change = Delta(signature, before, after);
            var card = new ZeDiffCard(
                fieldLabel: string.Empty,
                originalValue: before,
                proposedValue: after,
                deltaText: change != null ? "变化量 " + change : null,
                deltaTone: ZeTone.Accent);
            card.style.paddingLeft = 0;
            card.style.paddingRight = 0;
            card.style.paddingTop = 4;
            card.style.paddingBottom = 4;
            card.style.borderTopWidth = 0;
            card.style.borderBottomWidth = 0;
            card.style.borderLeftWidth = 0;
            card.style.borderRightWidth = 0;
            card.style.backgroundColor = UnityEngine.Color.clear;
            var badge = card.Q<Label>(className: "ze-badge");
            if (badge != null) badge.name = "review-delta";
            parent.Add(card);
        }

        internal static ZeDiffCard BuildCard(
            string fieldLabel,
            string contextPath,
            string signature,
            string before,
            string after,
            Action onRevert = null)
        {
            string change = Delta(signature, before, after);
            var card = new ZeDiffCard(
                fieldLabel: fieldLabel,
                originalValue: before,
                proposedValue: after,
                contextPath: contextPath,
                deltaText: change != null ? change : null,
                deltaTone: ZeTone.Accent,
                onRevert: onRevert,
                revertLabel: "撤回此项");
            var badge = card.Q<Label>(className: "ze-badge");
            if (badge != null) badge.name = "review-delta";
            var btn = card.Q<Button>();
            if (btn != null && onRevert != null)
            {
                btn.name = "draft-revert-field";
                btn.tooltip = "恢复这个字段的原值，保留其他草稿";
            }
            return card;
        }

        internal static string Delta(string signature, string before, string after)
        {
            if (signature == null ||
                !(signature.StartsWith("Float:", StringComparison.Ordinal) ||
                  signature.StartsWith("Integer:", StringComparison.Ordinal))) return null;
            // Compare the displayed invariant values. Never infer a percentage, unit or
            // direction of improvement, or turn string-like IDs into numbers.
            if (!decimal.TryParse(before, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) ||
                !decimal.TryParse(after, NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
                return null;
            try
            {
                decimal difference = b - a;
                if (difference == 0) return null;
                return (difference > 0 ? "+" : "") + difference.ToString("G29", CultureInfo.InvariantCulture);
            }
            catch (OverflowException) { return null; }
        }
    }
}
