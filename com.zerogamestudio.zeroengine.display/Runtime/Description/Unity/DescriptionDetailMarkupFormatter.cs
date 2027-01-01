using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Formats structured <see cref="DescriptionViewProjection"/> sections and glossary entries directly
    /// into rich companion TMP markup driven by <see cref="DescriptionThemeAsset"/> and <see cref="DescriptionLayoutAsset"/>.
    /// Separates breakdown rows, build sources, and glossary with distinct visual hierarchy and zero regex reverse-parsing.
    /// </summary>
    public static class DescriptionDetailMarkupFormatter
    {
        public static string Format(
            DescriptionViewProjection detailProjection,
            DescriptionThemeAsset theme,
            DescriptionLayoutAsset layout = null,
            IDescriptionInlineWriter writer = null,
            DescriptionPresentationSlots slots = null,
            float detailsScale = 1f)
        {
            theme ??= DescriptionThemeAsset.CreateRuntimeDefault();
            var inlineCfg = layout != null ? layout.EffectiveInline : DescriptionInlineLayoutSettings.Default;
            var compCfg = layout != null ? layout.EffectiveCompanion : DescriptionCompanionLayoutConfig.Default;
            writer ??= new PlainTmpInlineWriter(theme);
            slots ??= new DescriptionPresentationSlots();

            float scale = Mathf.Clamp(detailsScale, 0.4f, 1f);
            bool scaled = scale < 0.995f;
            var typo = theme.EffectiveTypography;

            int headerSize = ScalePct(typo.SectionHeaderPercent, scale, 48, scaled);
            int rowSize = ScalePct(typo.DetailRowPercent, scale, 48, scaled);
            int secSize = ScalePct(typo.DetailSecondaryPercent, scale, 44, scaled);
            int glosSize = ScalePct(typo.GlossaryEntryPercent, scale, 46, scaled);
            int glosMetaSize = ScalePct(typo.GlossaryMetaPercent, scale, 42, scaled);
            int indentPx = Mathf.Max(8, Mathf.RoundToInt(compCfg.BreakdownIndentPx * scale));

            string rowGap = MakeGap(ScalePct(compCfg.RowGapPercent, scale, 10, scaled));
            string headerGap = MakeGap(ScalePct(compCfg.SectionHeaderGapPercent, scale, 10, scaled));
            string glosGap = MakeGap(ScalePct(compCfg.GlossaryEntryGapPercent, scale, 18, scaled));
            string glosMetaGap = MakeGap(ScalePct(compCfg.GlossaryMetaGapPercent, scale, 12, scaled));

            string bulletHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveDetailBulletColor);
            string primaryHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveDetailPrimaryTextColor);
            string secondaryHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveDetailSecondaryTextColor);
            string sepHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveDetailSeparatorColor);
            string secHeaderHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveSectionHeaderColor);

            var sb = new StringBuilder(384);
            bool hasLeadingOrSections = AppendLeadingSupplements(
                sb, slots.LeadingDetailSupplements, inlineCfg, indentPx, rowSize, bulletHex, primaryHex, rowGap);

            // 2. Structured sections by CategoryId
            var sections = detailProjection?.Sections;
            var glossary = FilterGlossaryEntries(detailProjection?.Glossary, slots.ExcludeGlossaryCanonicalKey);
            int nonEmptySectionCount = CountNonEmptySections(sections);
            bool multiGroup = (nonEmptySectionCount > 1) || ((nonEmptySectionCount > 0 || hasLeadingOrSections) && glossary.Count > 0);
            bool showHeaders = compCfg.ShowSectionHeaders && multiGroup;

            if (sections != null)
            {
                for (int s = 0; s < sections.Count; s++)
                {
                    var sec = sections[s];
                    if (sec == null || !sec.HasContent) continue;

                    if (sb.Length > 0)
                    {
                        sb.Append('\n')
                          .Append(writer.WriteDivider(DescriptionDividerKind.Header))
                          .Append('\n');
                    }

                    if (showHeaders && !string.IsNullOrWhiteSpace(sec.Title))
                    {
                        sb.Append("<size=").Append(headerSize).Append("%><color=").Append(secHeaderHex)
                          .Append("><b>").Append(sec.Title).Append("</b></color></size>")
                          .Append(headerGap);
                    }

                    AppendSectionContent(
                        sb, sec, theme, inlineCfg, compCfg, slots, indentPx, rowSize, secSize,
                        bulletHex, primaryHex, secondaryHex, sepHex, rowGap);
                    hasLeadingOrSections = true;
                }
            }

            // 3. Structured Glossary entries with role-derived pills and compact metadata
            if (glossary.Count > 0)
            {
                if (hasLeadingOrSections)
                {
                    sb.Append('\n')
                      .Append(writer.WriteDivider(DescriptionDividerKind.Section))
                      .Append('\n');

                    string glossaryTitle = ResolveGlossarySectionTitle(slots);
                    if (showHeaders && !string.IsNullOrWhiteSpace(glossaryTitle))
                    {
                        sb.Append("<size=").Append(headerSize).Append("%><color=").Append(secHeaderHex)
                          .Append("><b>").Append(glossaryTitle).Append("</b></color></size>")
                          .Append(headerGap);
                    }
                }

                string glosMarkup = FormatGlossaryEntries(
                    glossary,
                    theme,
                    layout,
                    writer,
                    slots.GlossaryMetaProvider,
                    glosSize,
                    glosMetaSize,
                    glosGap,
                    glosMetaGap);
                sb.Append(glosMarkup);
            }

            return sb.ToString();
        }

        private static bool AppendLeadingSupplements(
            StringBuilder sb,
            IReadOnlyList<string> supplements,
            DescriptionInlineLayoutSettings inlineCfg,
            int indentPx,
            int rowSize,
            string bulletHex,
            string primaryHex,
            string rowGap)
        {
            if (supplements == null) return false;
            bool appended = false;
            for (int i = 0; i < supplements.Count; i++)
            {
                string sup = supplements[i];
                if (string.IsNullOrWhiteSpace(sup)) continue;
                if (sb.Length > 0) sb.Append(rowGap);
                string text = inlineCfg.PreventNumberUnitOrphans
                    ? DescriptionMarkupRenderer.PreventShortUnitOrphans(sup.Trim())
                    : sup.Trim();
                sb.Append("<indent=").Append(indentPx).Append("><line-indent=-").Append(indentPx)
                  .Append("><size=").Append(rowSize).Append("%><color=").Append(bulletHex)
                  .Append(">·</color> <color=").Append(primaryHex).Append('>').Append(text)
                  .Append("</color></size></line-indent></indent>");
                appended = true;
            }
            return appended;
        }

        private static void AppendSectionContent(
            StringBuilder sb,
            DescriptionSection sec,
            DescriptionThemeAsset theme,
            DescriptionInlineLayoutSettings inlineCfg,
            DescriptionCompanionLayoutConfig compCfg,
            DescriptionPresentationSlots slots,
            int indentPx,
            int rowSize,
            int secSize,
            string bulletHex,
            string primaryHex,
            string secondaryHex,
            string sepHex,
            string rowGap)
        {
            bool isBuildSources = StringComparer.OrdinalIgnoreCase.Equals(sec.CategoryId, SectionCategoryIds.BuildSources);
            bool isKeyDiff = StringComparer.OrdinalIgnoreCase.Equals(sec.CategoryId, SectionCategoryIds.KeyDifference);
            bool isBreakdown = isKeyDiff
                || StringComparer.OrdinalIgnoreCase.Equals(sec.CategoryId, SectionCategoryIds.ActionBreakdown)
                || StringComparer.OrdinalIgnoreCase.Equals(sec.CategoryId, SectionCategoryIds.FormulaBreakdown);

            if (sec.Rows != null && sec.Rows.Count > 0)
            {
                if (isBuildSources)
                {
                    AppendBuildSourceRows(sb, sec.Rows, rowSize, secondaryHex, sepHex, primaryHex, compCfg.BuildSourceArrow, rowGap);
                }
                else if (isKeyDiff && slots.GroupKeyDiffRows)
                {
                    Func<int, string> hitsFormatter = slots.KeyDiffHitsCountFormatter;
                    if (hitsFormatter == null && !string.IsNullOrWhiteSpace(slots.LocaleCode))
                    {
                        string loc = slots.LocaleCode;
                        var ov = slots.LabelTemplateOverride;
                        string tid = slots.LabelTableId;
                        hitsFormatter = count => DescriptionLabelCatalog.FormatHitsCount(count, loc, ov, tid);
                    }
                    var grouped = GroupNumericKeyDiffRows(sec.Rows, hitsFormatter);
                    AppendBreakdownRows(sb, grouped, theme, compCfg, indentPx, rowSize, secSize, bulletHex, primaryHex, secondaryHex, rowGap);
                }
                else if (isBreakdown)
                {
                    AppendBreakdownRows(sb, sec.Rows, theme, compCfg, indentPx, rowSize, secSize, bulletHex, primaryHex, secondaryHex, rowGap);
                }
                else
                {
                    AppendGenericRows(sb, sec.Rows, theme, rowSize, secSize, primaryHex, secondaryHex, rowGap);
                }
            }
            else if (sec.Spans != null && sec.Spans.Count > 0)
            {
                string rendered = DescriptionMarkupRenderer.RenderInlineSpansPreservingMarkup(
                    sec.Spans,
                    theme,
                    outerDefaultColor: theme.EffectiveDetailPrimaryTextColor,
                    maxNoBreakTokenLength: inlineCfg.MaxNoBreakTokenLength,
                    useThemeBoldForSemanticRefs: false,
                    boldValues: true,
                    useRgbaColorTags: false);
                if (inlineCfg.PreventNumberUnitOrphans)
                    rendered = DescriptionMarkupRenderer.PreventShortUnitOrphans(rendered);
                sb.Append("<size=").Append(rowSize).Append("%>").Append(rendered).Append("</size>");
            }
        }

        private static string ResolveGlossarySectionTitle(DescriptionPresentationSlots slots)
        {
            if (!string.IsNullOrWhiteSpace(slots.GlossarySectionTitle))
                return slots.GlossarySectionTitle;
            if (string.IsNullOrWhiteSpace(slots.LocaleCode))
                return null;
            return DescriptionLabelCatalog.Resolve(
                DescriptionLabelKeys.SectionGlossary,
                slots.LocaleCode,
                slots.LabelTemplateOverride,
                slots.LabelTableId);
        }

        public static string FormatGlossaryEntries(
            IReadOnlyList<GlossaryEntry> entries,
            DescriptionThemeAsset theme,
            DescriptionLayoutAsset layout = null,
            IDescriptionInlineWriter writer = null,
            Func<GlossaryEntry, DescriptionThemeAsset, DescriptionLayoutAsset, IDescriptionInlineWriter, string> metaProvider = null,
            int entrySizePercent = 0,
            int metaSizePercent = 0,
            string entryGap = null,
            string metaGap = null)
        {
            if (entries == null || entries.Count == 0) return string.Empty;
            theme ??= DescriptionThemeAsset.CreateRuntimeDefault();
            var inlineCfg = layout != null ? layout.EffectiveInline : DescriptionInlineLayoutSettings.Default;
            var compCfg = layout != null ? layout.EffectiveCompanion : DescriptionCompanionLayoutConfig.Default;
            writer ??= new PlainTmpInlineWriter(theme);
            var typo = theme.EffectiveTypography;

            int glosSize = entrySizePercent > 0 ? entrySizePercent : typo.GlossaryEntryPercent;
            int glosMetaSize = metaSizePercent > 0 ? metaSizePercent : typo.GlossaryMetaPercent;
            string gap = entryGap ?? MakeGap(compCfg.GlossaryEntryGapPercent);
            string mGap = metaGap ?? MakeGap(compCfg.GlossaryMetaGapPercent);

            var sb = new StringBuilder(256);
            for (int i = 0; i < entries.Count; i++)
            {
                string formatted = FormatSingleGlossaryEntry(
                    entries[i], theme, layout, writer, metaProvider, glosSize, glosMetaSize, mGap, inlineCfg);
                if (string.IsNullOrWhiteSpace(formatted)) continue;
                if (sb.Length > 0) sb.Append(gap);
                sb.Append(formatted);
            }
            return sb.ToString();
        }

        public static string FormatSingleGlossaryEntry(
            GlossaryEntry entry,
            DescriptionThemeAsset theme,
            DescriptionLayoutAsset layout,
            IDescriptionInlineWriter writer,
            Func<GlossaryEntry, DescriptionThemeAsset, DescriptionLayoutAsset, IDescriptionInlineWriter, string> metaProvider,
            int entrySizePercent,
            int metaSizePercent,
            string metaGap,
            DescriptionInlineLayoutSettings inlineCfg)
        {
            if (entry == null) return string.Empty;
            string token = $"[{entry.DisplayName}]";
            string pillStyleId = !string.IsNullOrEmpty(entry.SemanticRole)
                ? DescriptionPillStyleIds.ForRole(entry.SemanticRole)
                : DescriptionPillStyleIds.GlossaryTermFallback;
            var pillSpec = theme.ResolvePillStyle(pillStyleId);
            string chipFg = DescriptionMarkupRenderer.ResolveTextHex(
                theme,
                entry.SemanticRole,
                pillSpec.TextColor.a > 0.01f ? pillSpec.TextColor : theme.DefaultSummaryColor);
            float padEm = pillSpec.HorizontalPaddingEm > 0.01f ? pillSpec.HorizontalPaddingEm : 0.34f;
            bool noBreak = inlineCfg.MaxNoBreakTokenLength <= 0 || token.Length <= inlineCfg.MaxNoBreakTokenLength;

            string body = DescriptionMarkupRenderer.RenderInlineSpansPreservingMarkup(
                entry.DefinitionSpans,
                theme,
                outerDefaultColor: null,
                maxNoBreakTokenLength: inlineCfg.MaxNoBreakTokenLength,
                useThemeBoldForSemanticRefs: false,
                boldValues: true,
                useRgbaColorTags: false);
            if (inlineCfg.PreventNumberUnitOrphans)
                body = DescriptionMarkupRenderer.PreventShortUnitOrphans(body);

            string meta = metaProvider != null ? metaProvider(entry, theme, layout, writer) : null;
            if (string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(meta))
                return string.Empty;

            string colonHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveGlossaryColonColor);
            string bodyHex = DescriptionMarkupRenderer.ToHex(theme.EffectiveGlossaryBodyColor);

            var sb = new StringBuilder(160);
            sb.Append("<size=").Append(entrySizePercent).Append("%>");
            sb.Append(writer.WritePill(pillStyleId, $"<color={chipFg}><b>{token}</b></color>", padEm, noBreak));
            if (!string.IsNullOrWhiteSpace(body))
            {
                sb.Append("<color=").Append(colonHex).Append(">:</color> <color=").Append(bodyHex).Append('>')
                  .Append(body).Append("</color>");
            }
            sb.Append("</size>");

            if (!string.IsNullOrWhiteSpace(meta))
            {
                sb.Append(metaGap)
                  .Append("<line-height=").Append(Mathf.Max(120, inlineCfg.InlineLineHeightPercent)).Append("%>")
                  .Append("<size=").Append(metaSizePercent).Append("%>")
                  .Append(meta)
                  .Append("</size></line-height>");
            }

            return sb.ToString();
        }

        private static void AppendBreakdownRows(
            StringBuilder sb,
            IReadOnlyList<DescriptionRow> rows,
            DescriptionThemeAsset theme,
            DescriptionCompanionLayoutConfig compCfg,
            int indentPx,
            int rowSize,
            int secSize,
            string bulletHex,
            string primaryHex,
            string secondaryHex,
            string rowGap)
        {
            for (int r = 0; r < rows.Count; r++)
            {
                if (r > 0) sb.Append(rowGap);
                var row = rows[r];
                string valHex = DescriptionMarkupRenderer.ResolveTextHex(theme, row.ValueRole, theme.EffectiveDetailPrimaryTextColor);

                SplitTrailingParenthetical(row.Label, out string mainLabel, out string parenSuffix);
                sb.Append("<indent=").Append(indentPx).Append("><line-indent=-").Append(indentPx)
                  .Append("><size=").Append(rowSize).Append("%><color=").Append(bulletHex).Append(">·</color> ")
                  .Append("<color=").Append(primaryHex).Append('>').Append(mainLabel).Append("</color>");

                if (!string.IsNullOrEmpty(parenSuffix))
                {
                    int parenSize = Mathf.Max(42, Mathf.RoundToInt(rowSize * 0.86f));
                    sb.Append(" <size=").Append(parenSize).Append("%><color=").Append(secondaryHex).Append('>')
                      .Append(parenSuffix).Append("</color></size>");
                }

                if (!string.IsNullOrEmpty(row.ValueText))
                {
                    sb.Append("  <color=").Append(valHex).Append("><b>").Append(row.ValueText).Append("</b></color>");
                }

                string cleanSec = StripOuterParens(row.SecondaryText);
                bool hasSecondary = !string.IsNullOrWhiteSpace(cleanSec);
                bool inlineSecondary = hasSecondary &&
                    (!compCfg.UseTwoLineBreakdownRows || cleanSec.Length <= compCfg.InlineShortSecondaryMaxLength);

                if (inlineSecondary)
                {
                    sb.Append(" <size=").Append(secSize).Append("%><color=").Append(secondaryHex).Append('>')
                      .Append(row.SecondaryText.Trim()).Append("</color></size>");
                }

                sb.Append("</size></line-indent></indent>");

                if (hasSecondary && !inlineSecondary)
                {
                    sb.Append("\n<indent=").Append(indentPx).Append("><size=").Append(secSize)
                      .Append("%><color=").Append(secondaryHex).Append('>').Append(cleanSec)
                      .Append("</color></size></indent>");
                }
            }
        }

        private static void AppendBuildSourceRows(
            StringBuilder sb,
            IReadOnlyList<DescriptionRow> rows,
            int rowSize,
            string secondaryHex,
            string sepHex,
            string primaryHex,
            string arrow,
            string rowGap)
        {
            string effectiveArrow = string.IsNullOrEmpty(arrow) ? " ← " : arrow;
            int sourceSize = Mathf.Max(46, rowSize - 4);
            for (int r = 0; r < rows.Count; r++)
            {
                if (r > 0) sb.Append(rowGap);
                var row = rows[r];
                sb.Append("<size=").Append(sourceSize).Append("%>")
                  .Append("<color=").Append(secondaryHex).Append('>').Append(row.Label).Append("</color>");
                if (!string.IsNullOrWhiteSpace(row.ValueText))
                {
                    sb.Append("<color=").Append(sepHex).Append('>').Append(effectiveArrow).Append("</color>")
                      .Append("<color=").Append(primaryHex).Append('>').Append(row.ValueText).Append("</color>");
                }
                sb.Append("</size>");
            }
        }

        private static void AppendGenericRows(
            StringBuilder sb,
            IReadOnlyList<DescriptionRow> rows,
            DescriptionThemeAsset theme,
            int rowSize,
            int secSize,
            string primaryHex,
            string secondaryHex,
            string rowGap)
        {
            for (int r = 0; r < rows.Count; r++)
            {
                if (r > 0) sb.Append(rowGap);
                var row = rows[r];
                string valHex = DescriptionMarkupRenderer.ResolveTextHex(theme, row.ValueRole, theme.EffectiveDetailPrimaryTextColor);
                sb.Append("<size=").Append(rowSize).Append("%>")
                  .Append("<color=").Append(secondaryHex).Append('>').Append(row.Label).Append("</color>");
                if (!string.IsNullOrWhiteSpace(row.ValueText))
                {
                    sb.Append("  <color=").Append(valHex).Append("><b>").Append(row.ValueText).Append("</b></color>");
                }
                if (!string.IsNullOrWhiteSpace(row.SecondaryText))
                {
                    sb.Append(" <size=").Append(secSize).Append("%><color=").Append(secondaryHex).Append('>')
                      .Append(row.SecondaryText).Append("</color></size>");
                }
                sb.Append("</size>");
            }
        }

        private static List<DescriptionRow> GroupNumericKeyDiffRows(
            IReadOnlyList<DescriptionRow> rows,
            Func<int, string> hitsCountFormatter)
        {
            var groups = new List<(string Label, List<DescriptionRow> Rows)>();
            var indexByLabel = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                string key = row.Label ?? string.Empty;
                if (!indexByLabel.TryGetValue(key, out int idx))
                {
                    idx = groups.Count;
                    indexByLabel[key] = idx;
                    groups.Add((key, new List<DescriptionRow> { row }));
                }
                else
                {
                    groups[idx].Rows.Add(row);
                }
            }

            var output = new List<DescriptionRow>(groups.Count);
            for (int g = 0; g < groups.Count; g++)
            {
                var grp = groups[g];
                if (grp.Rows.Count == 1)
                {
                    output.Add(grp.Rows[0]);
                    continue;
                }

                bool allNumeric = true;
                float minVal = float.MaxValue;
                float maxVal = float.MinValue;
                for (int i = 0; i < grp.Rows.Count; i++)
                {
                    if (float.TryParse(grp.Rows[i].ValueText, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    {
                        if (parsed < minVal) minVal = parsed;
                        if (parsed > maxVal) maxVal = parsed;
                    }
                    else
                    {
                        allNumeric = false;
                        break;
                    }
                }

                var first = grp.Rows[0];
                if (allNumeric)
                {
                    string numStr = Mathf.Approximately(minVal, maxVal)
                        ? $"{minVal:0.#}"
                        : $"{minVal:0.#}~{maxVal:0.#}";
                    string hitsText = hitsCountFormatter != null
                        ? $"({hitsCountFormatter(grp.Rows.Count)})"
                        : $"({grp.Rows.Count})";
                    output.Add(new DescriptionRow(grp.Label, numStr, first.LabelRole, first.ValueRole, hitsText));
                }
                else
                {
                    string distinct = string.Join(" / ", grp.Rows.Select(r => r.ValueText).Distinct());
                    output.Add(new DescriptionRow(grp.Label, distinct, first.LabelRole, first.ValueRole));
                }
            }

            return output;
        }

        private static List<GlossaryEntry> FilterGlossaryEntries(
            IReadOnlyList<GlossaryEntry> entries,
            string excludeSelfCanonicalKey)
        {
            var result = new List<GlossaryEntry>();
            if (entries == null || entries.Count == 0) return result;
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(excludeSelfCanonicalKey) &&
                    string.Equals(e.Reference.CanonicalKey, excludeSelfCanonicalKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seenNames.Add(e.DisplayName ?? string.Empty))
                    continue;
                result.Add(e);
            }
            return result;
        }

        private static int CountNonEmptySections(IReadOnlyList<DescriptionSection> sections)
        {
            if (sections == null) return 0;
            int count = 0;
            for (int i = 0; i < sections.Count; i++)
                if (sections[i] != null && sections[i].HasContent)
                    count++;
            return count;
        }

        private static void SplitTrailingParenthetical(string label, out string main, out string paren)
        {
            main = label ?? string.Empty;
            paren = null;
            if (string.IsNullOrEmpty(main)) return;
            string trimmed = main.TrimEnd();
            if (!trimmed.EndsWith(")", StringComparison.Ordinal)) return;
            int open = trimmed.LastIndexOf('(');
            if (open <= 1) return;
            string inside = trimmed.Substring(open);
            if (inside.IndexOf('(', 1) >= 0) return;
            main = trimmed.Substring(0, open).TrimEnd();
            paren = inside;
        }

        private static string StripOuterParens(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string t = text.Trim();
            if (t.Length >= 2 && t[0] == '(' && t[t.Length - 1] == ')')
            {
                int depth = 0;
                bool closesBeforeEnd = false;
                for (int i = 0; i < t.Length - 1; i++)
                {
                    if (t[i] == '(') depth++;
                    else if (t[i] == ')')
                    {
                        depth--;
                        if (depth == 0) { closesBeforeEnd = true; break; }
                    }
                }
                if (!closesBeforeEnd)
                    return t.Substring(1, t.Length - 2).Trim();
            }
            return t;
        }

        private static int ScalePct(int basePercent, float scale, int minPercent, bool scaled) =>
            scaled ? Mathf.Clamp(Mathf.RoundToInt(basePercent * scale), minPercent, basePercent) : basePercent;

        private static string MakeGap(int sizePercent) =>
            $"\n<size={Mathf.Max(8, sizePercent)}%> \n</size>";
    }
}
