using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Stateless renderer converting structured DescriptionDocument spans/sections/glossary into
    /// clean TextMeshPro markup driven purely by DescriptionThemeAsset. Zero string reverse-parsing.
    /// </summary>
    public static class DescriptionMarkupRenderer
    {
        private static readonly Regex ShortCjkUnitRegex = new Regex(
            @"(?<![A-Za-z0-9_.])(\d+(?:[.,~/-]\d+)?(?:\s?[次秒层層把格点點名个個段发發枚颗顆条條回회초%])[。，、！？.,!?]?)",
            RegexOptions.Compiled);

        private static readonly Regex ShortMultiLocaleUnitRegex = new Regex(
            @"(?<![A-Za-z0-9_.])(\d+(?:[.,~/-]\d+)?(?:\s?(?:[次秒层層把格点點名个個段发發枚颗顆条條回회초%][。，、！？.,!?]?|(?:ms|s|m|cm|hp|mp|dmg|atk|def|stk|sec|sek|seg|sn|с|×)(?![A-Za-z\p{L}])\.?)))",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Wraps short trailing number+unit tokens (both CJK like "6 次。" / "3 秒" and European like
        /// "3 s." / "25 %" / "2×") outside TMP tags and &lt;noparse&gt; blocks in &lt;nobr&gt; so a lone
        /// unit or punctuation mark never orphans on its own line.
        /// </summary>
        public static string PreventShortUnitOrphans(string markup)
        {
            return PreventShortUnitOrphans(markup, customUnitRegex: null);
        }

        public static string PreventShortUnitOrphans(string markup, Regex customUnitRegex)
        {
            if (string.IsNullOrEmpty(markup)) return markup;
            var activeRegex = customUnitRegex ?? ShortMultiLocaleUnitRegex;
            var sb = new StringBuilder(markup.Length + 24);
            int i = 0;
            int noParseDepth = 0;
            int noBreakDepth = 0;
            int plainStart = 0;

            void FlushPlain(int end)
            {
                if (end <= plainStart) return;
                string seg = markup.Substring(plainStart, end - plainStart);
                if (noParseDepth == 0 && noBreakDepth == 0)
                    sb.Append(activeRegex.Replace(seg, "<nobr>$1</nobr>"));
                else
                    sb.Append(seg);
            }

            while (i < markup.Length)
            {
                if (markup[i] == '<')
                {
                    int close = markup.IndexOf('>', i + 1);
                    if (close > i)
                    {
                        FlushPlain(i);
                        string tag = markup.Substring(i, close - i + 1);
                        if (string.Equals(tag, "<noparse>", StringComparison.OrdinalIgnoreCase))
                            noParseDepth++;
                        else if (string.Equals(tag, "</noparse>", StringComparison.OrdinalIgnoreCase) && noParseDepth > 0)
                            noParseDepth--;
                        else if (noParseDepth == 0)
                        {
                            if (string.Equals(tag, "<nobr>", StringComparison.OrdinalIgnoreCase))
                                noBreakDepth++;
                            else if (string.Equals(tag, "</nobr>", StringComparison.OrdinalIgnoreCase) && noBreakDepth > 0)
                                noBreakDepth--;
                        }
                        sb.Append(tag);
                        i = close + 1;
                        plainStart = i;
                        continue;
                    }
                }
                i++;
            }

            FlushPlain(markup.Length);
            return sb.ToString();
        }

        public static string ToHex(Color color, bool includeAlpha = false) =>
            "#" + (includeAlpha ? ColorUtility.ToHtmlStringRGBA(color) : ColorUtility.ToHtmlStringRGB(color));

        public static string RenderSpans(
            IReadOnlyList<InlineSpan> spans,
            DescriptionThemeAsset theme,
            Color defaultColor)
        {
            return RenderInlineSpansPreservingMarkup(
                spans,
                theme,
                outerDefaultColor: defaultColor,
                maxNoBreakTokenLength: 0,
                useThemeBoldForSemanticRefs: true,
                boldValues: true,
                useRgbaColorTags: true);
        }

        /// <summary>
        /// Renders InlineSpans while preserving caller rich-text color scopes across embedded terms.
        /// Plain spans are emitted verbatim; an optional outer default color wraps the full sequence once.
        /// </summary>
        public static string RenderInlineSpansPreservingMarkup(
            IReadOnlyList<InlineSpan> spans,
            DescriptionThemeAsset theme,
            Color? outerDefaultColor = null,
            int maxNoBreakTokenLength = 14,
            bool useThemeBoldForSemanticRefs = false,
            bool boldValues = true,
            bool useRgbaColorTags = false)
        {
            if (spans == null || spans.Count == 0)
                return string.Empty;

            Color fallbackColor = outerDefaultColor ?? (theme != null ? theme.DefaultSummaryColor : Color.white);
            var sb = new StringBuilder(128);
            if (outerDefaultColor.HasValue)
            {
                sb.Append("<color=#")
                  .Append(FormatColorHex(outerDefaultColor.Value, useRgbaColorTags))
                  .Append('>');
            }

            for (int i = 0; i < spans.Count; i++)
            {
                AppendSpanPreservingMarkup(
                    sb,
                    spans[i],
                    theme,
                    fallbackColor,
                    maxNoBreakTokenLength,
                    useThemeBoldForSemanticRefs,
                    boldValues,
                    useRgbaColorTags);
            }

            if (outerDefaultColor.HasValue)
                sb.Append("</color>");

            return sb.ToString();
        }

        public static string ResolveTextHex(
            DescriptionThemeAsset theme,
            string roleId,
            Color fallback,
            bool includeAlpha = false)
        {
            Color color = ResolveTextColor(theme, roleId, fallback);
            return "#" + FormatColorHex(color, includeAlpha);
        }

        private static string FormatColorHex(Color color, bool includeAlpha) =>
            includeAlpha ? ColorUtility.ToHtmlStringRGBA(color) : ColorUtility.ToHtmlStringRGB(color);

        private static void AppendSpanPreservingMarkup(
            StringBuilder sb,
            InlineSpan span,
            DescriptionThemeAsset theme,
            Color fallbackColor,
            int maxNoBreakTokenLength,
            bool useThemeBoldForSemanticRefs,
            bool boldValues,
            bool useRgbaColorTags)
        {
            if (string.IsNullOrEmpty(span.Text))
                return;

            if (span.Kind == InlineSpanKind.Plain && string.IsNullOrEmpty(span.SemanticRole))
            {
                sb.Append(span.Text);
                return;
            }

            RoleColorStyle style = default;
            bool hasStyle = theme != null && theme.TryGetRoleStyle(span.SemanticRole, out style);
            Color fg = hasStyle ? style.TextColor : fallbackColor;

            bool bold;
            if (span.Kind == InlineSpanKind.SemanticRef)
                bold = useThemeBoldForSemanticRefs && (hasStyle ? style.Bold : true);
            else if (span.Kind == InlineSpanKind.Value)
                bold = boldValues && (!hasStyle || style.Bold);
            else
                bold = hasStyle && style.Bold;

            string displayText = span.Kind == InlineSpanKind.SemanticRef &&
                span.WrapInBrackets &&
                !(span.Text.StartsWith("[", System.StringComparison.Ordinal) && span.Text.EndsWith("]", System.StringComparison.Ordinal))
                ? "[" + span.Text + "]"
                : span.Text;

            bool noBreak = span.Kind == InlineSpanKind.SemanticRef &&
                maxNoBreakTokenLength > 0 &&
                displayText.Length <= maxNoBreakTokenLength;

            if (noBreak) sb.Append("<nobr>");
            if (hasStyle && style.UseInlineMark && style.BackgroundColor.a > 0.01f)
                sb.Append("<mark=#").Append(ColorUtility.ToHtmlStringRGBA(style.BackgroundColor)).Append('>');

            sb.Append("<color=#").Append(FormatColorHex(fg, useRgbaColorTags)).Append('>');
            if (bold) sb.Append("<b>");
            sb.Append(displayText);
            if (bold) sb.Append("</b>");
            sb.Append("</color>");

            if (hasStyle && style.UseInlineMark && style.BackgroundColor.a > 0.01f)
                sb.Append("</mark>");
            if (noBreak) sb.Append("</nobr>");
        }

        public static string RenderSection(DescriptionSection section, DescriptionThemeAsset theme)
        {
            if (section == null || !section.HasContent)
                return string.Empty;

            var sb = new StringBuilder(192);
            if (!string.IsNullOrEmpty(section.Title))
            {
                Color titleColor = ResolveTextColor(theme, section.TitleRole, theme.DefaultMutedColor);
                sb.Append("<size=86%><color=#").Append(ColorUtility.ToHtmlStringRGBA(titleColor))
                  .Append("><b>").Append(section.Title).Append("</b></color></size>");
            }

            if (section.Spans.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(RenderSpans(section.Spans, theme, theme.DefaultDetailColor));
            }

            for (int i = 0; i < section.Rows.Count; i++)
            {
                var row = section.Rows[i];
                if (sb.Length > 0) sb.Append('\n');

                if (row.Spans != null && row.Spans.Count > 0)
                {
                    if (!string.IsNullOrEmpty(row.Label))
                    {
                        Color lColor = ResolveTextColor(theme, row.LabelRole, theme.DefaultMutedColor);
                        sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(lColor))
                          .Append('>').Append(row.Label).Append("  </color>");
                    }
                    sb.Append(RenderSpans(row.Spans, theme, theme.DefaultDetailColor));
                }
                else
                {
                    Color lColor = ResolveTextColor(theme, row.LabelRole, theme.DefaultMutedColor);
                    Color vColor = ResolveTextColor(theme, row.ValueRole, theme.DefaultTitleColor);
                    sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(lColor)).Append(">· ")
                      .Append(row.Label).Append("</color>");
                    if (!string.IsNullOrEmpty(row.ValueText))
                    {
                        sb.Append("  <color=#").Append(ColorUtility.ToHtmlStringRGBA(vColor))
                          .Append("><b>").Append(row.ValueText).Append("</b></color>");
                    }
                    if (!string.IsNullOrEmpty(row.SecondaryText))
                    {
                        sb.Append("  <size=88%><color=#").Append(ColorUtility.ToHtmlStringRGBA(theme.DefaultMutedColor))
                          .Append('>').Append(row.SecondaryText).Append("</color></size>");
                    }
                }
            }

            return sb.ToString();
        }

        public static string RenderGlossary(
            IReadOnlyList<GlossaryEntry> glossary,
            DescriptionThemeAsset theme,
            bool showTypeBadges = true)
        {
            if (glossary == null || glossary.Count == 0)
                return string.Empty;

            var sb = new StringBuilder(256);
            for (int i = 0; i < glossary.Count; i++)
            {
                if (i > 0) sb.Append("\n<size=35%> \n</size>");
                sb.Append(RenderGlossaryEntry(glossary[i], theme, showTypeBadges));
            }
            return sb.ToString();
        }

        public static string RenderGlossaryEntry(
            GlossaryEntry entry,
            DescriptionThemeAsset theme,
            bool showTypeBadges = true)
        {
            if (entry == null) return string.Empty;
            var sb = new StringBuilder(128);
            RoleColorStyle style = default;
            bool hasStyle = theme != null && theme.TryGetRoleStyle(entry.SemanticRole, out style);
            Color fg = hasStyle ? style.TextColor : theme.DefaultTitleColor;
            Color bg = hasStyle ? style.BackgroundColor : new Color(0.26f, 0.68f, 0.85f, 0.16f);

            if (showTypeBadges)
            {
                sb.Append("<mark=#").Append(ColorUtility.ToHtmlStringRGBA(bg))
                  .Append("><space=3><color=#").Append(ColorUtility.ToHtmlStringRGBA(fg))
                  .Append("><b>[").Append(entry.DisplayName).Append("]</b></color><space=3></mark>");
            }
            else
            {
                sb.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(fg))
                  .Append("><b>").Append(entry.DisplayName).Append("</b></color>");
            }

            if (showTypeBadges && !string.IsNullOrEmpty(entry.BadgeText))
            {
                sb.Append(" <size=84%><color=#").Append(ColorUtility.ToHtmlStringRGBA(theme.DefaultMutedColor))
                  .Append('>').Append(entry.BadgeText).Append("</color></size>");
            }

            sb.Append(showTypeBadges
                ? "<color=#" + ColorUtility.ToHtmlStringRGBA(theme.DefaultMutedColor) + "> : </color>"
                : "\n");
            sb.Append(RenderSpans(entry.DefinitionSpans, theme, theme.DefaultDetailColor));
            return sb.ToString();
        }

        public static Color ResolveTextColor(DescriptionThemeAsset theme, string roleId, Color fallback)
        {
            if (theme != null && theme.TryGetRoleStyle(roleId, out var style))
                return style.TextColor;
            return fallback;
        }
    }
}
