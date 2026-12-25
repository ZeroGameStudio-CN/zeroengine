using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Host-provided localized slot inputs merged by <see cref="DescriptionRichTextComposer"/> without
    /// hardcoding game-specific schemas inside ZeroEngine.Description.
    /// </summary>
    public sealed class DescriptionPresentationSlots
    {
        public string TitleOverride;
        public string TelemetryInnerMarkup;
        public string SeriesLinesMarkup;
        public IReadOnlyList<string> NonRiskNoticeLines;
        public string StatModifiersMarkup;
        public IReadOnlyList<string> BodyFooterLines;
        public string RuleFooterMarkup;
        public IReadOnlyList<string> LeadingDetailSupplements;

        /// <summary>Optional per-glossary-entry compact metadata formatter (e.g. stack/duration/rules).</summary>
        public Func<GlossaryEntry, DescriptionThemeAsset, DescriptionLayoutAsset, IDescriptionInlineWriter, string> GlossaryMetaProvider;

        public string ExcludeGlossaryCanonicalKey;
        public Color32? AccentColorOverride;
        public Color? DefaultBodyColorOverride;
        public int BodyFontSizePercentOverride;
        public string GlossarySectionTitle;
        public bool GroupKeyDiffRows;
        public Func<int, string> KeyDiffHitsCountFormatter;

        /// <summary>Optional BCP-47 locale code used to auto-resolve built-in 14-locale defaults (glossary title, hit counts) when explicit overrides are omitted.</summary>
        public string LocaleCode;
        /// <summary>Optional host override template source checked before built-in <see cref="DescriptionLabelCatalog"/> defaults.</summary>
        public ITemplateSource LabelTemplateOverride;
        /// <summary>Host table ID for <see cref="LabelTemplateOverride"/> (defaults to "UI_Content").</summary>
        public string LabelTableId = "UI_Content";
    }

    /// <summary>
    /// Immutable structured presentation payload produced by <see cref="DescriptionRichTextComposer"/>.
    /// Carries preformatted main card and companion markup so hosts never reverse-parse rich text.
    /// </summary>
    public sealed class DescriptionCardPresentation
    {
        public string TitleMarkup { get; }
        public string SummaryMarkup { get; }
        public string DetailsMarkup { get; }
        public Color32? AccentColor { get; }
        public bool HasDetails => !string.IsNullOrWhiteSpace(DetailsMarkup);
        public DescriptionViewProjection SummaryProjection { get; }
        public DescriptionViewProjection DetailProjection { get; }

        public DescriptionCardPresentation(
            string titleMarkup,
            string summaryMarkup,
            string detailsMarkup,
            Color32? accentColor = null,
            DescriptionViewProjection summaryProjection = null,
            DescriptionViewProjection detailProjection = null)
        {
            TitleMarkup = titleMarkup ?? string.Empty;
            SummaryMarkup = summaryMarkup ?? string.Empty;
            DetailsMarkup = detailsMarkup;
            AccentColor = accentColor;
            SummaryProjection = summaryProjection;
            DetailProjection = detailProjection;
        }

        public string BuildInlineExpandedMarkup(IDescriptionInlineWriter writer = null)
        {
            if (!HasDetails) return SummaryMarkup;
            writer ??= PlainTmpInlineWriter.Shared;
            string divider = writer.WriteDivider(DescriptionDividerKind.Section);
            return string.IsNullOrEmpty(SummaryMarkup)
                ? DetailsMarkup
                : $"{SummaryMarkup}\n{divider}\n<align=left>{DetailsMarkup}</align>";
        }
    }
}
