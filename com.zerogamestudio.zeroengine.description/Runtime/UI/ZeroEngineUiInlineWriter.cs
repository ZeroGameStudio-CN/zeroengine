using ZeroEngine.UI;

namespace ZeroEngine.Description.Unity.UI
{
    /// <summary>
    /// Bridges <see cref="IDescriptionInlineWriter"/> to <see cref="ZeroEngine.UI.InlineMarkup"/>
    /// so structured description composers render native 9-slice pills, scoped icons, and chrome dividers.
    /// </summary>
    public sealed class ZeroEngineUiInlineWriter : IDescriptionInlineWriter
    {
        public static readonly ZeroEngineUiInlineWriter Shared = new ZeroEngineUiInlineWriter();

        public string WritePill(string styleId, string content, float padEm = 0.36f, bool noBreak = true) =>
            InlineMarkup.Pill(styleId, content, padEm, noBreak);

        public string WriteIcon(string iconName) =>
            InlineMarkup.Icon(iconName);

        public string WriteDivider(DescriptionDividerKind kind, int heightPercent = 0)
        {
            var uiKind = kind == DescriptionDividerKind.Header ? InlineDividerKind.Header : InlineDividerKind.Section;
            return heightPercent > 0
                ? InlineMarkup.Divider(uiKind, heightPercent)
                : InlineMarkup.Divider(uiKind);
        }
    }
}
