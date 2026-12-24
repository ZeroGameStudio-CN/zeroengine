using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// High-level ZeroEngine rich-text card composer transforming Summary + Detail
    /// <see cref="DescriptionViewProjection"/>s + host <see cref="DescriptionPresentationSlots"/>
    /// into an immutable <see cref="DescriptionCardPresentation"/> driven purely by
    /// <see cref="DescriptionThemeAsset"/> and <see cref="DescriptionLayoutAsset"/>.
    /// </summary>
    public static class DescriptionRichTextComposer
    {
        public static DescriptionCardPresentation Compose(
            DescriptionViewProjection summaryProjection,
            DescriptionViewProjection detailProjection,
            DescriptionThemeAsset theme,
            DescriptionLayoutAsset layout = null,
            IDescriptionInlineWriter writer = null,
            DescriptionPresentationSlots slots = null)
        {
            theme ??= DescriptionThemeAsset.CreateRuntimeDefault();
            var inlineCfg = layout != null ? layout.EffectiveInline : DescriptionInlineLayoutSettings.Default;
            writer ??= new PlainTmpInlineWriter(theme);
            slots ??= new DescriptionPresentationSlots();
            var typo = theme.EffectiveTypography;

            string title = ResolveTitle(summaryProjection, slots, theme, typo);
            string summary = ComposeSummaryBody(summaryProjection, slots, theme, inlineCfg, writer, typo);
            string details = detailProjection != null
                ? DescriptionDetailMarkupFormatter.Format(detailProjection, theme, layout, writer, slots)
                : null;

            return new DescriptionCardPresentation(
                title,
                summary,
                details,
                slots.AccentColorOverride,
                summaryProjection,
                detailProjection);
        }

        /// <summary>
        /// Formats non-warning chips according to policy (Hidden / InlineText / CompactPills / FullPills)
        /// separately from mandatory risks so layout rules control risk priority placement cleanly.
        /// </summary>
        public static string FormatTagStrip(
            DescriptionViewProjection projection,
            DescriptionThemeAsset theme,
            IDescriptionInlineWriter writer,
            out string inlineTagsInner,
            out string mandatoryRisksMarkup)
        {
            inlineTagsInner = null;
            mandatoryRisksMarkup = null;
            if (projection == null) return null;

            theme ??= DescriptionThemeAsset.CreateRuntimeDefault();
            writer ??= new PlainTmpInlineWriter(theme);
            var typo = theme.EffectiveTypography;

            mandatoryRisksMarkup = FormatMandatoryRisks(projection.MandatoryWarningChips, theme, writer, typo.PillPercent);

            string mode = projection.Policy?.ChipDisplayMode ?? ChipDisplayModeIds.InlineText;
            if (StringComparer.OrdinalIgnoreCase.Equals(mode, ChipDisplayModeIds.Hidden))
                return null;

            if (StringComparer.OrdinalIgnoreCase.Equals(mode, ChipDisplayModeIds.InlineText))
            {
                var parts = new List<string>(4);
                string sepHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveDetailSeparatorColor);
                for (int i = 0; i < projection.Chips.Count; i++)
                {
                    var chip = projection.Chips[i];
                    if (chip.State == ChipVisualState.Warning) continue;
                    string hex = ResolveChipTextHex(chip, theme);
                    parts.Add($"<color={hex}>{chip.Label}</color>");
                }

                if (parts.Count == 0) return null;
                inlineTagsInner = string.Join($"<color={sepHex}> · </color>", parts);
                return $"<size={typo.TagStripPercent}%>{inlineTagsInner}</size>";
            }

            // CompactPills / FullPills
            var pills = new List<string>(projection.Chips.Count);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < projection.Chips.Count; i++)
            {
                var chip = projection.Chips[i];
                if (chip.State == ChipVisualState.Warning) continue;
                if (!seenIds.Add(chip.GroupId + ":" + chip.Id)) continue;
                pills.Add(BuildChipPill(chip, theme, writer));
            }

            if (pills.Count == 0) return null;
            return $"<line-height=146%><size={typo.PillPercent}%>{string.Join(" ", pills)}</size></line-height>";
        }

        public static string FormatMandatoryRisks(
            IReadOnlyList<DescriptionChip> risks,
            DescriptionThemeAsset theme,
            IDescriptionInlineWriter writer,
            int pillSizePercent = 78)
        {
            if (risks == null || risks.Count == 0) return null;
            theme ??= DescriptionThemeAsset.CreateRuntimeDefault();
            writer ??= new PlainTmpInlineWriter(theme);

            var riskSpec = theme.ResolvePillStyle(DescriptionPillStyleIds.MandatoryRisk);
            string fgHex = DescriptionMarkupRenderer.ToHex(riskSpec.TextColor);
            float padEm = riskSpec.HorizontalPaddingEm > 0.01f ? riskSpec.HorizontalPaddingEm : 0.36f;
            var pills = new List<string>(risks.Count);
            for (int i = 0; i < risks.Count; i++)
            {
                string label = risks[i].Label;
                if (string.IsNullOrWhiteSpace(label)) continue;
                string inner = riskSpec.Bold
                    ? $"<color={fgHex}><b>{label}</b></color>"
                    : $"<color={fgHex}>{label}</color>";
                pills.Add($"<size={pillSizePercent}%>{writer.WritePill(DescriptionPillStyleIds.MandatoryRisk, inner, padEm, noBreak: true)}</size>");
            }
            return pills.Count > 0 ? string.Join(" ", pills) : null;
        }

        private static string ResolveTitle(
            DescriptionViewProjection summaryProj,
            DescriptionPresentationSlots slots,
            DescriptionThemeAsset theme,
            DescriptionTypographyScale typo)
        {
            if (!string.IsNullOrEmpty(slots.TitleOverride))
                return slots.TitleOverride;
            if (summaryProj == null) return string.Empty;
            var h = summaryProj.Header;
            if (string.IsNullOrEmpty(h.Title)) return string.Empty;
            string hex = DescriptionMarkupRenderer.ResolveTextHex(theme, h.TitleRole, theme.DefaultTitleColor);
            return $"<size={typo.TitlePercent}%><color={hex}><b>{h.Title}</b></color></size>";
        }

        private static string ComposeSummaryBody(
            DescriptionViewProjection summaryProj,
            DescriptionPresentationSlots slots,
            DescriptionThemeAsset theme,
            DescriptionInlineLayoutSettings inlineCfg,
            IDescriptionInlineWriter writer,
            DescriptionTypographyScale typo)
        {
            var sb = new StringBuilder(320);
            string tagStrip = FormatTagStrip(summaryProj, theme, writer, out string inlineTagsInner, out string riskMarkup);

            bool hasTelemetry = !string.IsNullOrWhiteSpace(slots.TelemetryInnerMarkup);
            bool hasSeries = !string.IsNullOrWhiteSpace(slots.SeriesLinesMarkup);
            bool hasTags = !string.IsNullOrWhiteSpace(tagStrip);
            bool hasRisks = !string.IsNullOrWhiteSpace(riskMarkup);
            string sepHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveDetailSeparatorColor);

            // 1. Header metadata region
            bool wroteHeaderMeta = false;
            if (hasTelemetry)
            {
                if (hasRisks && inlineCfg.RiskPlacement == DescriptionRiskPlacement.TopBeforeMetadata)
                {
                    sb.Append(riskMarkup);
                    wroteHeaderMeta = true;
                }

                bool mergeInlineTags = inlineCfg.MergeInlineTagsIntoTelemetry && !string.IsNullOrEmpty(inlineTagsInner);
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("<line-height=").Append(Mathf.Max(110, inlineCfg.TelemetryLineHeightPercent))
                  .Append("%><size=").Append(typo.SubtitlePercent).Append("%>")
                  .Append(slots.TelemetryInnerMarkup);
                if (mergeInlineTags)
                {
                    sb.Append("<space=0.55em><color=").Append(sepHex).Append(">|</color><space=0.55em></size>")
                      .Append("<size=").Append(typo.TagStripPercent).Append("%>")
                      .Append(inlineTagsInner)
                      .Append("</size></line-height>");
                }
                else
                {
                    sb.Append("</size></line-height>");
                }
                wroteHeaderMeta = true;

                if (!mergeInlineTags && hasTags)
                {
                    sb.Append('\n').Append(tagStrip);
                }
                if (hasRisks && inlineCfg.RiskPlacement != DescriptionRiskPlacement.TopBeforeMetadata)
                {
                    sb.Append('\n').Append(riskMarkup);
                }
            }
            else
            {
                if (hasSeries)
                {
                    // Cards with series progress (e.g. [血液] +40): place MandatoryRisk ABOVE series when TopBeforeMetadata!
                    if (hasRisks && inlineCfg.RiskPlacement == DescriptionRiskPlacement.TopBeforeMetadata)
                    {
                        sb.Append(riskMarkup);
                        if (hasTags && !string.IsNullOrEmpty(inlineTagsInner))
                            sb.Append("<space=0.5em>").Append(tagStrip);
                        wroteHeaderMeta = true;
                    }

                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(slots.SeriesLinesMarkup.TrimEnd('\r', '\n'));
                    wroteHeaderMeta = true;

                    if (hasTags && !(hasRisks && inlineCfg.RiskPlacement == DescriptionRiskPlacement.TopBeforeMetadata && !string.IsNullOrEmpty(inlineTagsInner)))
                    {
                        sb.Append('\n').Append(tagStrip);
                    }
                    if (hasRisks && inlineCfg.RiskPlacement != DescriptionRiskPlacement.TopBeforeMetadata)
                    {
                        sb.Append('\n').Append(riskMarkup);
                    }
                }
                else if (hasTags || hasRisks)
                {
                    if (hasTags && hasRisks && !string.IsNullOrEmpty(inlineTagsInner))
                    {
                        // Single compact row: e.g. "法强加成  [注意：自伤]"
                        sb.Append(tagStrip).Append("<space=0.45em>").Append(riskMarkup);
                    }
                    else if (hasRisks && inlineCfg.RiskPlacement == DescriptionRiskPlacement.TopBeforeMetadata)
                    {
                        sb.Append(riskMarkup);
                        if (hasTags) sb.Append('\n').Append(tagStrip);
                    }
                    else
                    {
                        if (hasTags) sb.Append(tagStrip);
                        if (hasRisks)
                        {
                            if (sb.Length > 0) sb.Append('\n');
                            sb.Append(riskMarkup);
                        }
                    }
                    wroteHeaderMeta = true;
                }
            }

            if (wroteHeaderMeta)
            {
                sb.Append('\n').Append(writer.WriteDivider(DescriptionDividerKind.Header)).Append('\n');
            }

            // 2. Non-risk notices (e.g. HaveExclusive) & Stat modifiers
            bool hasPreBodyBlock = false;
            if (slots.NonRiskNoticeLines != null && slots.NonRiskNoticeLines.Count > 0)
            {
                string noticeHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveSecondaryNoticeColor);
                for (int i = 0; i < slots.NonRiskNoticeLines.Count; i++)
                {
                    string rawNotice = slots.NonRiskNoticeLines[i];
                    if (string.IsNullOrWhiteSpace(rawNotice)) continue;
                    if (hasPreBodyBlock) sb.Append('\n');
                    if (inlineCfg.DemoteNonRiskNotices)
                    {
                        sb.Append("<size=").Append(typo.SecondaryNoticePercent).Append("%><color=")
                          .Append(noticeHex).Append('>').Append(rawNotice.Trim()).Append("</color></size>");
                    }
                    else
                    {
                        sb.Append(rawNotice.Trim());
                    }
                    hasPreBodyBlock = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(slots.StatModifiersMarkup))
            {
                if (hasPreBodyBlock) sb.Append('\n');
                sb.Append(slots.StatModifiersMarkup.TrimEnd('\r', '\n'));
                hasPreBodyBlock = true;
            }

            // 3. Semantically resolved summary text (tight gap after stats, orphan unit guard!)
            if (summaryProj?.Summary != null && summaryProj.Summary.Count > 0)
            {
                Color bodyColor = slots.DefaultBodyColorOverride ?? theme.DefaultSummaryColor;
                string renderedSummary = DescriptionMarkupRenderer.RenderInlineSpansPreservingMarkup(
                    summaryProj.Summary,
                    theme,
                    outerDefaultColor: bodyColor,
                    maxNoBreakTokenLength: inlineCfg.MaxNoBreakTokenLength,
                    useThemeBoldForSemanticRefs: false,
                    boldValues: true,
                    useRgbaColorTags: false);

                if (inlineCfg.PreventNumberUnitOrphans)
                    renderedSummary = DescriptionMarkupRenderer.PreventShortUnitOrphans(renderedSummary);

                if (!string.IsNullOrWhiteSpace(renderedSummary))
                {
                    if (hasPreBodyBlock)
                    {
                        int gapPct = Mathf.Clamp(inlineCfg.TightBlockGapPercent, 12, 80);
                        sb.Append("\n<size=").Append(gapPct).Append("%> \n</size>");
                    }
                    int bodyPct = slots.BodyFontSizePercentOverride > 0
                        ? slots.BodyFontSizePercentOverride
                        : typo.BodyPercent;
                    if (bodyPct != 100)
                        sb.Append("<size=").Append(bodyPct).Append("%>").Append(renderedSummary).Append("</size>");
                    else
                        sb.Append(renderedSummary);
                }
            }

            // 4. Optional body footer lines (live DoT callout, trigger counts, block notice)
            if (slots.BodyFooterLines != null)
            {
                for (int i = 0; i < slots.BodyFooterLines.Count; i++)
                {
                    string footer = slots.BodyFooterLines[i];
                    if (string.IsNullOrWhiteSpace(footer)) continue;
                    if (sb.Length > 0 && !sb.ToString().EndsWith("\n", StringComparison.Ordinal))
                        sb.Append("\n<size=36%> \n</size>");
                    sb.Append(footer.TrimEnd('\r', '\n'));
                }
            }

            // 5. Optional rule footer pills (Buff stack/refresh/room-change rules)
            if (!string.IsNullOrWhiteSpace(slots.RuleFooterMarkup))
            {
                int ruleGap = Mathf.Clamp(inlineCfg.RuleFooterGapPercent, 16, 80);
                if (sb.Length > 0)
                    sb.Append("\n<size=").Append(ruleGap).Append("%> \n</size>");
                sb.Append(slots.RuleFooterMarkup);
            }

            return sb.ToString().TrimEnd('\r', '\n');
        }

        private static string BuildChipPill(DescriptionChip chip, DescriptionThemeAsset theme, IDescriptionInlineWriter writer)
        {
            string fg = ResolveChipTextHex(chip, theme);
            if (chip.State == ChipVisualState.Highlighted)
            {
                var hi = theme.ResolvePillStyle(DescriptionPillStyleIds.Highlighted);
                return writer.WritePill(DescriptionPillStyleIds.Highlighted, $"<color={fg}><b>{chip.Label}</b></color>", hi.HorizontalPaddingEm);
            }

            if (!string.IsNullOrEmpty(chip.SemanticRole) && theme.TryGetRoleStyle(chip.SemanticRole, out _))
            {
                return writer.WritePill(DescriptionPillStyleIds.ForRole(chip.SemanticRole), $"<color={fg}>{chip.Label}</color>", 0.34f);
            }

            var ruleSpec = theme.ResolvePillStyle(DescriptionPillStyleIds.Rule);
            return writer.WritePill(DescriptionPillStyleIds.Rule, $"<color={fg}>{chip.Label}</color>", ruleSpec.HorizontalPaddingEm);
        }

        private static string ResolveChipTextHex(DescriptionChip chip, DescriptionThemeAsset theme)
        {
            Color fallback = theme != null ? theme.DefaultDetailColor : new Color(0.70f, 0.76f, 0.83f, 1f);
            if (chip.State == ChipVisualState.Warning)
                return DescriptionMarkupRenderer.ToHex(theme.ResolvePillStyle(DescriptionPillStyleIds.MandatoryRisk).TextColor);
            if (StringComparer.OrdinalIgnoreCase.Equals(chip.GroupId, "build-tag") && chip.State == ChipVisualState.Highlighted)
                return DescriptionMarkupRenderer.ResolveTextHex(theme, "semantic.tag.highlighted", theme.HighlightedChipBorder);
            return DescriptionMarkupRenderer.ResolveTextHex(theme, chip.SemanticRole, fallback);
        }
    }
}
