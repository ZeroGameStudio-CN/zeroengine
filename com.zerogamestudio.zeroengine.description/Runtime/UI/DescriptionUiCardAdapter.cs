using UnityEngine;
using ZeroEngine.UI;

namespace ZeroEngine.Description.Unity.UI
{
    /// <summary>
    /// High-level binder connecting <see cref="DescriptionCardPresentation"/>, <see cref="DescriptionThemeAsset"/>,
    /// and <see cref="DescriptionLayoutAsset"/> to <see cref="DescriptionCardView"/> and <see cref="DescriptionCompanionView"/>.
    /// </summary>
    public static class DescriptionUiCardAdapter
    {
        public static DescriptionCompanionLayoutSettings BuildCompanionLayout(
            DescriptionLayoutAsset layoutAsset,
            float? maxWidthOverride = null)
        {
            var cfg = layoutAsset != null ? layoutAsset.EffectiveCompanion : DescriptionCompanionLayoutConfig.Default;
            float maxW = maxWidthOverride.HasValue ? Mathf.Max(cfg.MinWidth, maxWidthOverride.Value) : cfg.MaxWidth;
            return new DescriptionCompanionLayoutSettings(
                minWidth: cfg.MinWidth,
                defaultWidth: Mathf.Min(cfg.DefaultWidth, maxW),
                maxWidth: maxW,
                maxSafeWidthRatio: cfg.MaxSafeWidthRatio,
                expandWidthHeightThreshold: cfg.ExpandWidthHeightThreshold,
                widthStep: cfg.WidthStep,
                padLeft: cfg.PadLeft,
                padRight: cfg.PadRight,
                padVertical: cfg.PadVertical,
                lineSpacing: cfg.LineSpacing,
                paragraphSpacing: 0f);
        }

        public static void BindMainCard(
            DescriptionCardView cardView,
            DescriptionDisclosure disclosure,
            DescriptionCardPresentation presentation,
            InlineTheme inlineTheme,
            float width = 400f,
            float screenPadding = 10f,
            bool resetScroll = true,
            bool inlineExpandDetails = false,
            bool showOverflowChrome = true)
        {
            if (!cardView || presentation == null) return;
            string details = inlineExpandDetails ? presentation.DetailsMarkup : null;
            string sep = inlineExpandDetails
                ? "\n" + InlineMarkup.Divider(InlineDividerKind.Section) + "\n"
                : "\n\n";
            var content = new DescriptionContent(presentation.TitleMarkup, presentation.SummaryMarkup, details, sep);
            var appearance = new CardAppearance(
                theme: inlineTheme,
                accentColor: presentation.AccentColor,
                showOverflowChrome: showOverflowChrome);
            cardView.Bind(disclosure, content, width, screenPadding, resetScroll, appearance);
        }

        public static void BindCompanionCard(
            DescriptionCompanionView companionView,
            DescriptionCardPresentation presentation,
            DescriptionThemeAsset themeAsset,
            DescriptionLayoutAsset layoutAsset,
            InlineTheme inlineTheme,
            Vector2 availableSafeSize,
            bool resetScroll = true,
            float? maxWidthOverride = null)
        {
            if (!companionView) return;
            if (presentation == null || !presentation.HasDetails)
            {
                companionView.Hide();
                return;
            }

            Color32 accent = presentation.AccentColor ?? (Color32)(themeAsset != null ? themeAsset.ExpandedAccentBar : new Color32(218, 56, 66, 225));
            var appearance = new CardAppearance(
                theme: inlineTheme,
                accentColor: accent,
                showOverflowChrome: true);
            companionView.SetAppearance(appearance);
            companionView.Bind(
                presentation.DetailsMarkup,
                availableSafeSize,
                BuildCompanionLayout(layoutAsset, maxWidthOverride),
                resetScroll: resetScroll,
                show: true);
        }
    }
}
