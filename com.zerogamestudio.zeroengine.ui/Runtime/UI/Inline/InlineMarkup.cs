using System;
using System.Globalization;
using UnityEngine;

namespace ZeroEngine.UI
{
    /// <summary>Semantic kind for an inline horizontal rule emitted into a TMP rich-text stream.</summary>
    public enum InlineDividerKind
    {
        Header = 0,
        Section = 1
    }

    /// <summary>Project-agnostic TMP rich-text builders for inline pills, sprite icons, and horizontal rules.</summary>
    public static class InlineMarkup
    {
        internal const string PillLinkPrefix = "ze-pill:";
        internal const string HeaderDividerLinkId = "ze_header_rule";
        internal const string SectionDividerLinkId = "ze_section_rule";
        internal const string DefaultPillStyleId = "default";

        /// <summary>Wraps rich-text content in an inline pill marker styled by <paramref name="styleId"/>.</summary>
        public static string Pill(string styleId, string content, float padEm = 0.40f, bool noBreak = true)
        {
            string normalizedStyle = string.IsNullOrEmpty(styleId) ? DefaultPillStyleId : ValidateTagToken(styleId, nameof(styleId));
            string body = content ?? string.Empty;
            float clampedPad = Mathf.Max(0f, padEm);
            string inner;
            if (clampedPad > 0.0001f)
            {
                string pad = clampedPad.ToString("0.##", CultureInfo.InvariantCulture);
                inner = $"<space={pad}em><link=\"{PillLinkPrefix}{normalizedStyle}\">{body}</link><space={pad}em>";
            }
            else
            {
                inner = $"<link=\"{PillLinkPrefix}{normalizedStyle}\">{body}</link>";
            }
            return noBreak ? $"<nobr>{inner}</nobr>" : inner;
        }

        /// <summary>Emits a TMP inline sprite tag with optional tinting and trailing spacing.</summary>
        public static string Icon(string spriteName, float trailingSpaceEm = 0f, bool tint = true)
        {
            string validated = ValidateTagToken(spriteName, nameof(spriteName));
            string tag = tint ? $"<sprite name=\"{validated}\" tint=1>" : $"<sprite name=\"{validated}\">";
            float clampedSpace = Mathf.Max(0f, trailingSpaceEm);
            if (clampedSpace <= 0.0001f)
                return tag;
            return tag + $"<space={clampedSpace.ToString("0.##", CultureInfo.InvariantCulture)}em>";
        }

        /// <summary>Emits a TMP link marker line positioned as a horizontal divider by <see cref="InlineChrome"/>.</summary>
        public static string Divider(InlineDividerKind kind, int lineSizePercent = 0)
        {
            int sizePercent = lineSizePercent > 0
                ? Mathf.Clamp(lineSizePercent, 1, 400)
                : (kind == InlineDividerKind.Header ? 56 : 72);
            string id = kind == InlineDividerKind.Header ? HeaderDividerLinkId : SectionDividerLinkId;
            return $"<size={sizePercent}%><link=\"{id}\"> </link></size>";
        }

        public static bool ContainsPills(string text) =>
            !string.IsNullOrEmpty(text) && text.IndexOf(PillLinkPrefix, StringComparison.Ordinal) >= 0;

        public static bool ContainsDividers(string text) =>
            !string.IsNullOrEmpty(text) &&
            (text.IndexOf(HeaderDividerLinkId, StringComparison.Ordinal) >= 0 ||
             text.IndexOf(SectionDividerLinkId, StringComparison.Ordinal) >= 0);

        public static bool ContainsSpriteReference(string text, string spriteNamePrefix = null)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (!string.IsNullOrEmpty(spriteNamePrefix))
                return text.IndexOf(spriteNamePrefix, StringComparison.Ordinal) >= 0;
            return text.IndexOf("<sprite", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool ContainsAnyChrome(string text, string spriteNamePrefix = null) =>
            ContainsPills(text) || ContainsDividers(text) || ContainsSpriteReference(text, spriteNamePrefix);

        internal static bool TryParsePillStyleId(string linkId, out string styleId)
        {
            if (!string.IsNullOrEmpty(linkId) && linkId.StartsWith(PillLinkPrefix, StringComparison.Ordinal))
            {
                styleId = linkId.Substring(PillLinkPrefix.Length);
                return true;
            }
            styleId = null;
            return false;
        }

        internal static bool TryParseDividerKind(string linkId, out InlineDividerKind kind)
        {
            if (string.Equals(linkId, HeaderDividerLinkId, StringComparison.Ordinal))
            {
                kind = InlineDividerKind.Header;
                return true;
            }
            if (string.Equals(linkId, SectionDividerLinkId, StringComparison.Ordinal))
            {
                kind = InlineDividerKind.Section;
                return true;
            }
            kind = default;
            return false;
        }

        static string ValidateTagToken(string value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Value cannot be null or whitespace.", paramName);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '"' || c == '<' || c == '>' || c == '\r' || c == '\n')
                    throw new ArgumentException($"Token contains unsupported TMP tag character '{c}'.", paramName);
            }
            return value;
        }
    }
}
