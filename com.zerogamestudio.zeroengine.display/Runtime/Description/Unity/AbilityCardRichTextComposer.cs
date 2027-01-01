using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Describes one ability section (e.g. Skill, Ultimate, Passive) on a structured V2 ability/class card.
    /// </summary>
    public sealed class AbilityCardSectionSpec
    {
        public string Title;
        public string TitleIconAnchor;
        public string TitleIconSpace;
        public AbilityMetadataSpec? Metadata;
        public IReadOnlyList<InlineSpan> BodySpans;
        public string RawBodyFallback;
    }

    /// <summary>
    /// Host-provided inputs for composing a structured multi-section ability card (class/character/kit sheet)
    /// aligned with <see cref="DescriptionThemeAsset"/>, <see cref="DescriptionLayoutAsset"/>, and
    /// <see cref="IDescriptionInlineWriter"/>.
    /// </summary>
    public sealed class AbilityCardComposeInput
    {
        public string TitleMarkup;
        public string StatModifiersMarkup;
        public IReadOnlyList<AbilityCardSectionSpec> Sections;
        public IReadOnlyList<string> DetailSupplements;
        public IReadOnlyList<GlossaryEntry> GlossaryEntries;
        public DescriptionPresentationPolicy DetailPolicy;
        public string LocaleCode;
        public ITemplateSource LabelTemplateOverride;
        public string LabelTableId = DescriptionLabelKeys.DefaultHostTableId;
        public CultureInfo NumberCulture;
        public string GlossarySectionTitle;
        public Func<GlossaryEntry, DescriptionThemeAsset, DescriptionLayoutAsset, IDescriptionInlineWriter, string> GlossaryMetaProvider;
        public Color32? AccentColorOverride;
        public Color? HeadingColorOverride;
        public Color? BodyColorOverride;
        public int BodyFontSizePercentOverride;
    }

    /// <summary>
    /// Theme- and layout-driven ZeroEngine V2 rich-text composer for multi-section ability cards.
    /// Keeps numeric ability metrics (cooldown/cost) cleanly aligned beside section headings,
    /// promotes exceptional cast conditions into a dedicated 9-slice pill strip, separates sections
    /// with theme hairline dividers, and delegates details/glossary to <see cref="DescriptionDetailMarkupFormatter"/>.
    /// </summary>
    public static class AbilityCardRichTextComposer
    {
        private static readonly DescriptionPresentationPolicy DefaultAbilityDetailPolicy =
            new DescriptionPresentationPolicy(
                policyId: "ability-card.detail",
                tier: DescriptionTier.Detail,
                chipDisplayMode: ChipDisplayModeIds.InlineText,
                allowedChipGroups: Array.Empty<string>(),
                mandatoryChipGroups: Array.Empty<string>(),
                maxChips: 0,
                matchedBuildTagsOnly: false,
                maxMatchedBuildTags: 0,
                numberDisplayMode: NumberDisplayModeIds.LiveOnly,
                missingValueFallback: MissingValueFallbackIds.Dash,
                allowedSectionCategories: Array.Empty<string>(),
                maxSections: 4,
                maxRowsPerSection: 8,
                includeGlossary: true,
                allowedGlossaryNamespaces: Array.Empty<string>(),
                includeBasicReferenceGlossary: true,
                maxGlossaryEntries: 16,
                maxGlossaryDepth: 3,
                computeBreakdownDetails: false,
                computeBuildSources: false,
                computeDependencyAudit: false,
                showGlossaryTypeBadges: false,
                showDividerWhenNoDetails: false);

        public static DescriptionCardPresentation Compose(
            AbilityCardComposeInput input,
            DescriptionThemeAsset theme = null,
            DescriptionLayoutAsset layout = null,
            IDescriptionInlineWriter writer = null)
        {
            if (input == null)
                return new DescriptionCardPresentation(string.Empty, string.Empty, null);

            bool createdFallbackTheme = theme == null;
            var effectiveTheme = createdFallbackTheme ? DescriptionThemeAsset.CreateRuntimeDefault() : theme;
            try
            {
                var inlineCfg = layout != null ? layout.EffectiveInline : DescriptionInlineLayoutSettings.Default;
                var effectiveWriter = writer ?? new PlainTmpInlineWriter(effectiveTheme);
                var typo = effectiveTheme.EffectiveTypography;

                string headingHex = input.HeadingColorOverride.HasValue
                    ? DescriptionMarkupRenderer.ToHex(input.HeadingColorOverride.Value)
                    : DescriptionMarkupRenderer.ResolveTextHex(effectiveTheme, "rarity.rare", effectiveTheme.DefaultTitleColor);
                string metricLabelHex = DescriptionMarkupRenderer.ToHex(effectiveTheme.DefaultDetailColor);
                string metricValueHex = DescriptionMarkupRenderer.ResolveTextHex(effectiveTheme, "value.modified", effectiveTheme.DefaultTitleColor);
                string sepHex = DescriptionMarkupRenderer.ToHex(effectiveTheme.EffectiveDetailSeparatorColor);
                Color bodyColor = input.BodyColorOverride ?? effectiveTheme.DefaultSummaryColor;
                string bodyHex = DescriptionMarkupRenderer.ToHex(bodyColor);
                int bodyPct = input.BodyFontSizePercentOverride > 0 ? input.BodyFontSizePercentOverride : typo.BodyPercent;

                var summarySb = new StringBuilder(512);
                bool wroteHeaderStats = false;
                if (!string.IsNullOrWhiteSpace(input.StatModifiersMarkup))
                {
                    summarySb.Append("<size=").Append(Mathf.Max(78, typo.BodyPercent - 2)).Append("%>")
                             .Append(input.StatModifiersMarkup.Trim())
                             .Append("</size>");
                    wroteHeaderStats = true;
                }

                bool wroteSection = false;
                var sections = input.Sections;
                if (sections != null)
                {
                    var sectionSb = new StringBuilder(256);
                    for (int i = 0; i < sections.Count; i++)
                    {
                        var sec = sections[i];
                        if (sec == null) continue;

                        sectionSb.Clear();
                        AppendSectionHeaderAndMetrics(
                            sectionSb,
                            sec,
                            input,
                            effectiveTheme,
                            effectiveWriter,
                            typo,
                            headingHex,
                            metricLabelHex,
                            metricValueHex,
                            sepHex);

                        AppendSectionBody(
                            sectionSb,
                            sec,
                            effectiveTheme,
                            inlineCfg,
                            bodyColor,
                            bodyHex,
                            bodyPct);

                        if (sectionSb.Length == 0) continue;

                        if (!wroteSection && wroteHeaderStats)
                        {
                            summarySb.Append('\n')
                                     .Append(effectiveWriter.WriteDivider(DescriptionDividerKind.Header))
                                     .Append('\n');
                        }
                        else if (wroteSection)
                        {
                            summarySb.Append('\n')
                                     .Append(effectiveWriter.WriteDivider(DescriptionDividerKind.Section))
                                     .Append('\n');
                        }

                        summarySb.Append(sectionSb);
                        wroteSection = true;
                    }
                }

                string detailsMarkup = ComposeDetails(input, effectiveTheme, layout, effectiveWriter);

                return new DescriptionCardPresentation(
                    input.TitleMarkup ?? string.Empty,
                    summarySb.ToString().TrimEnd('\r', '\n'),
                    detailsMarkup,
                    input.AccentColorOverride);
            }
            finally
            {
                if (createdFallbackTheme && effectiveTheme != null)
                    UnityEngine.Object.DestroyImmediate(effectiveTheme);
            }
        }

        private static void AppendSectionHeaderAndMetrics(
            StringBuilder sb,
            AbilityCardSectionSpec sec,
            AbilityCardComposeInput input,
            DescriptionThemeAsset theme,
            IDescriptionInlineWriter writer,
            DescriptionTypographyScale typo,
            string headingHex,
            string metricLabelHex,
            string metricValueHex,
            string sepHex)
        {
            bool hasTitle = !string.IsNullOrWhiteSpace(sec.Title);
            if (hasTitle)
            {
                string heading = $"<color={headingHex}><b>{sec.Title}</b></color>";
                if (AbilityMetadataProjector.IsValidTmpToken(sec.TitleIconAnchor))
                {
                    sb.Append("<nobr><link=\"").Append(sec.TitleIconAnchor.Trim()).Append("\">")
                      .Append(heading)
                      .Append("</link>")
                      .Append(sec.TitleIconSpace ?? string.Empty)
                      .Append("</nobr>");
                }
                else
                {
                    sb.Append(heading);
                }
            }

            if (!sec.Metadata.HasValue)
                return;

            var spec = sec.Metadata.Value;
            var items = AbilityMetadataProjector.Project(
                in spec,
                input.LocaleCode,
                input.LabelTemplateOverride,
                input.LabelTableId,
                input.NumberCulture);

            if (items.Count == 0)
                return;

            List<AbilityMetricItem> numericItems = null;
            List<AbilityMetricItem> conditions = null;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Kind == AbilityMetricKind.CastCondition)
                {
                    conditions ??= new List<AbilityMetricItem>(2);
                    conditions.Add(item);
                }
                else
                {
                    numericItems ??= new List<AbilityMetricItem>(4);
                    numericItems.Add(item);
                }
            }

            if (numericItems != null && numericItems.Count > 0)
            {
                var metricStyle = new AbilityMetricMarkupStyle(
                    metricColorHex: metricLabelHex,
                    valueColorHex: metricValueHex,
                    sizePercent: Mathf.Clamp(typo.SubtitlePercent, 78, 92),
                    leadingSpace: " ",
                    separator: "· ",
                    boldValues: true,
                    separatorColorHex: sepHex,
                    firstLeadingSpace: hasTitle ? "  " : string.Empty);
                sb.Append(AbilityMetadataProjector.FormatInlineTmpMetrics(numericItems, in metricStyle));
            }

            if (conditions != null && conditions.Count > 0)
            {
                if (hasTitle || (numericItems != null && numericItems.Count > 0))
                    sb.Append("\n<size=18%> \n</size>");
                sb.Append("<line-height=138%><size=")
                  .Append(typo.PillPercent)
                  .Append("%>");
                for (int i = 0; i < conditions.Count; i++)
                {
                    if (i > 0) sb.Append(' ');
                    sb.Append(FormatConditionPill(conditions[i], theme, writer));
                }
                sb.Append("</size></line-height>");
            }
        }

        private static string FormatConditionPill(
            in AbilityMetricItem item,
            DescriptionThemeAsset theme,
            IDescriptionInlineWriter writer)
        {
            string styleId;
            if (!string.IsNullOrEmpty(item.SemanticRole) && theme.TryGetRoleStyle(item.SemanticRole, out _))
            {
                styleId = DescriptionPillStyleIds.ForRole(item.SemanticRole);
            }
            else
            {
                styleId = item.IsHighlightCondition
                    ? DescriptionPillStyleIds.Highlighted
                    : DescriptionPillStyleIds.ForRole("semantic.mechanic");
            }

            var spec = theme.ResolvePillStyle(styleId);
            string fgHex = DescriptionMarkupRenderer.ToHex(
                spec.TextColor.a > 0.01f ? spec.TextColor : theme.DefaultSummaryColor);
            float padEm = spec.HorizontalPaddingEm > 0.01f ? spec.HorizontalPaddingEm : 0.36f;
            string inner = spec.Bold || item.IsHighlightCondition
                ? $"<color={fgHex}><b>{item.PlainText}</b></color>"
                : $"<color={fgHex}>{item.PlainText}</color>";
            return writer.WritePill(styleId, inner, padEm, noBreak: true);
        }

        private static void AppendSectionBody(
            StringBuilder sb,
            AbilityCardSectionSpec sec,
            DescriptionThemeAsset theme,
            DescriptionInlineLayoutSettings inlineCfg,
            Color bodyColor,
            string bodyHex,
            int bodyPct)
        {
            string renderedBody = null;
            if (sec.BodySpans != null && sec.BodySpans.Count > 0)
            {
                renderedBody = DescriptionMarkupRenderer.RenderInlineSpansPreservingMarkup(
                    sec.BodySpans,
                    theme,
                    outerDefaultColor: bodyColor,
                    maxNoBreakTokenLength: inlineCfg.MaxNoBreakTokenLength,
                    useThemeBoldForSemanticRefs: false,
                    boldValues: true,
                    useRgbaColorTags: false);
            }
            else if (!string.IsNullOrWhiteSpace(sec.RawBodyFallback))
            {
                renderedBody = $"<color={bodyHex}>{sec.RawBodyFallback.Trim()}</color>";
            }

            if (string.IsNullOrWhiteSpace(renderedBody))
                return;

            if (inlineCfg.PreventNumberUnitOrphans)
                renderedBody = DescriptionMarkupRenderer.PreventShortUnitOrphans(renderedBody);

            if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
                sb.Append("\n<size=24%> \n</size>");
            if (bodyPct != 100)
                sb.Append("<size=").Append(bodyPct).Append("%>").Append(renderedBody).Append("</size>");
            else
                sb.Append(renderedBody);
        }

        private static string ComposeDetails(
            AbilityCardComposeInput input,
            DescriptionThemeAsset theme,
            DescriptionLayoutAsset layout,
            IDescriptionInlineWriter writer)
        {
            bool hasSupplements = false;
            if (input.DetailSupplements != null)
            {
                for (int i = 0; i < input.DetailSupplements.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(input.DetailSupplements[i]))
                    {
                        hasSupplements = true;
                        break;
                    }
                }
            }

            bool hasGlossary = input.GlossaryEntries != null && input.GlossaryEntries.Count > 0;
            if (!hasSupplements && !hasGlossary)
                return null;

            var detailDoc = new DescriptionDocument(
                default,
                Array.Empty<DescriptionChip>(),
                Array.Empty<InlineSpan>(),
                Array.Empty<DescriptionSection>(),
                hasGlossary ? input.GlossaryEntries : Array.Empty<GlossaryEntry>(),
                DependencySet.Empty,
                Array.Empty<DescriptionDiagnostic>(),
                canExpand: true);

            var detailProj = DescriptionViewProjection.Apply(
                detailDoc,
                input.DetailPolicy ?? DefaultAbilityDetailPolicy);

            var slots = new DescriptionPresentationSlots
            {
                LeadingDetailSupplements = hasSupplements ? input.DetailSupplements : null,
                GlossarySectionTitle = input.GlossarySectionTitle,
                GlossaryMetaProvider = input.GlossaryMetaProvider,
                LocaleCode = input.LocaleCode,
                LabelTemplateOverride = input.LabelTemplateOverride,
                LabelTableId = input.LabelTableId
            };

            string formatted = DescriptionDetailMarkupFormatter.Format(
                detailProj,
                theme,
                layout,
                writer,
                slots);
            return string.IsNullOrWhiteSpace(formatted) ? null : formatted;
        }
    }
}
