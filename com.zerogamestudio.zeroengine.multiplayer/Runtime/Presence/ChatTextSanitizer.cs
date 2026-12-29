using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZeroEngine.Multiplayer.Presence
{
    /// <summary>
    /// Strictly netstandard2.1-safe text sanitizer (no System.Text.Rune).
    /// Strips BOM, C0/C1 controls, Bidi overrides/isolates, lone UTF-16 surrogates, and excessive
    /// combining marks (Zalgo), normalizes newlines, and truncates cleanly by BOTH grapheme cluster
    /// count and UTF-8 byte count without splitting multi-byte codepoints or ZWJ emoji sequences.
    /// </summary>
    public static class ChatTextSanitizer
    {
        private const char BomChar = '\uFEFF';
        private const char ZeroWidthJoiner = '\u200D';
        private const char VariationSelectorText = '\uFE0E';
        private const char VariationSelectorEmoji = '\uFE0F';

        public static string SanitizeBody(string input, ChatPolicy policy = null)
        {
            ChatPolicy effective = (policy ?? ChatPolicy.Default).Normalize();
            return Sanitize(
                input,
                effective.MaxGraphemeLength,
                effective.MaxUtf8Bytes,
                effective.NewlineMode,
                effective.MaxCombiningMarksPerBase,
                trim: true);
        }

        public static string SanitizeDisplayName(string input, ChatPolicy policy = null)
        {
            ChatPolicy effective = (policy ?? ChatPolicy.Default).Normalize();
            return Sanitize(
                input,
                effective.MaxDisplayNameGraphemes,
                effective.MaxDisplayNameUtf8Bytes,
                ChatNewlineMode.CollapseToSpace,
                effective.MaxCombiningMarksPerBase,
                trim: true);
        }

        public static string SanitizeArg(string input, ChatPolicy policy = null)
        {
            ChatPolicy effective = (policy ?? ChatPolicy.Default).Normalize();
            return Sanitize(
                input,
                effective.MaxArgGraphemeLength,
                effective.MaxArgUtf8Bytes,
                ChatNewlineMode.CollapseToSpace,
                effective.MaxCombiningMarksPerBase,
                trim: true);
        }

        public static string SanitizeStyleKey(string input, int maxLength = PointerPresenceConstants.DefaultMaxStyleKeyLength)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            int clampedMax = maxLength < 1 ? 1 : maxLength;
            return Sanitize(
                input,
                clampedMax,
                clampedMax * 4,
                ChatNewlineMode.Strip,
                maxCombiningMarksPerBase: 0,
                trim: true);
        }

        public static string Sanitize(
            string input,
            int maxGraphemes,
            int maxUtf8Bytes,
            ChatNewlineMode newlineMode = ChatNewlineMode.CollapseToSpace,
            int maxCombiningMarksPerBase = 2,
            bool trim = true)
        {
            if (string.IsNullOrEmpty(input) || maxGraphemes <= 0 || maxUtf8Bytes <= 0)
            {
                return string.Empty;
            }

            int safeCombiningCap = maxCombiningMarksPerBase < 0 ? 0 : maxCombiningMarksPerBase;
            int maxScanChars = ComputeRawScanCap(input.Length, maxGraphemes, maxUtf8Bytes);
            string cleaned = CleanCodePoints(input, maxScanChars, newlineMode, safeCombiningCap, maxUtf8Bytes);
            if (trim)
            {
                cleaned = cleaned.Trim();
            }

            if (cleaned.Length == 0)
            {
                return string.Empty;
            }

            string truncated = TruncateGraphemesInternal(cleaned, maxGraphemes, maxUtf8Bytes);
            return trim ? truncated.TrimEnd() : truncated;
        }

        public static string TruncateGraphemes(string input, int maxGraphemes, int maxUtf8Bytes = int.MaxValue)
        {
            if (string.IsNullOrEmpty(input) || maxGraphemes <= 0 || maxUtf8Bytes <= 0)
            {
                return string.Empty;
            }

            string validUtf16 = StripLoneSurrogatesOnly(input);
            if (validUtf16.Length == 0)
            {
                return string.Empty;
            }

            return TruncateGraphemesInternal(validUtf16, maxGraphemes, maxUtf8Bytes);
        }

        public static int CountGraphemes(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return 0;
            }

            string validUtf16 = StripLoneSurrogatesOnly(input);
            if (validUtf16.Length == 0)
            {
                return 0;
            }

            List<string> clusters = SplitExtendedGraphemes(validUtf16);
            return clusters.Count;
        }

        public static int GetUtf8ByteCount(string input)
        {
            return string.IsNullOrEmpty(input) ? 0 : Encoding.UTF8.GetByteCount(input);
        }

        private static int ComputeRawScanCap(int inputLength, int maxGraphemes, int maxUtf8Bytes)
        {
            long byBytes = (long)maxUtf8Bytes * 8L;
            long byGraphemes = (long)maxGraphemes * 16L;
            long budget = Math.Max(4096L, Math.Max(byBytes, byGraphemes));
            return (int)Math.Min((long)inputLength, budget);
        }

        private static string CleanCodePoints(
            string input,
            int maxScanChars,
            ChatNewlineMode newlineMode,
            int maxCombiningMarksPerBase,
            int maxUtf8Bytes)
        {
            int scanLength = Math.Min(input.Length, maxScanChars);
            int initialCapacity = Math.Min(scanLength, Math.Max(64, maxUtf8Bytes));
            StringBuilder sb = new StringBuilder(initialCapacity);
            bool hasBase = false;
            int combiningCount = 0;
            bool lastWasLineBreakSpace = false;

            for (int i = 0; i < scanLength; i++)
            {
                char c = input[i];

                // Strip BOM anywhere.
                if (c == BomChar)
                {
                    continue;
                }

                // Handle line breaks (CRLF, CR, LF, NEL, LS, PS).
                if (c == '\r' || c == '\n' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    if (c == '\r' && i + 1 < scanLength && input[i + 1] == '\n')
                    {
                        i++;
                    }

                    hasBase = false;
                    combiningCount = 0;

                    if (newlineMode == ChatNewlineMode.PreserveSingleLf)
                    {
                        sb.Append('\n');
                        lastWasLineBreakSpace = false;
                    }
                    else if (newlineMode == ChatNewlineMode.CollapseToSpace)
                    {
                        if (!lastWasLineBreakSpace && sb.Length > 0 && sb[sb.Length - 1] != ' ')
                        {
                            sb.Append(' ');
                        }

                        lastWasLineBreakSpace = true;
                    }

                    continue;
                }

                // Strip C0 controls (U+0000..U+001F), DEL (U+007F), and C1 controls (U+0080..U+009F).
                if (c <= '\u001F' || c == '\u007F' || (c >= '\u0080' && c <= '\u009F'))
                {
                    continue;
                }

                // Strip Bidi override/isolate/mark controls.
                if (IsBidiControl(c))
                {
                    continue;
                }

                // Validate UTF-16 surrogate pairs.
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < scanLength && char.IsLowSurrogate(input[i + 1]))
                    {
                        char low = input[i + 1];
                        UnicodeCategory pairCategory = CharUnicodeInfo.GetUnicodeCategory(input, i);
                        i++;

                        if (IsCombiningCategory(pairCategory))
                        {
                            if (!hasBase || combiningCount >= maxCombiningMarksPerBase)
                            {
                                continue;
                            }

                            combiningCount++;
                            sb.Append(c);
                            sb.Append(low);
                        }
                        else
                        {
                            sb.Append(c);
                            sb.Append(low);
                            hasBase = true;
                            combiningCount = 0;
                            lastWasLineBreakSpace = false;
                        }
                    }

                    // Lone high surrogate is dropped.
                    continue;
                }

                if (char.IsLowSurrogate(c))
                {
                    // Lone low surrogate is dropped.
                    continue;
                }

                // Keep ZWJ only between valid bases (collapse duplicate/leading ZWJs).
                if (c == ZeroWidthJoiner)
                {
                    if (hasBase && sb.Length > 0 && sb[sb.Length - 1] != ZeroWidthJoiner)
                    {
                        sb.Append(ZeroWidthJoiner);
                        combiningCount = 0;
                        lastWasLineBreakSpace = false;
                    }

                    continue;
                }

                // Variation selectors preserve emoji presentation without counting against Zalgo budget.
                if (c == VariationSelectorEmoji || c == VariationSelectorText)
                {
                    if (hasBase && sb.Length > 0 && sb[sb.Length - 1] != c)
                    {
                        sb.Append(c);
                    }

                    continue;
                }

                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (IsCombiningCategory(category))
                {
                    if (!hasBase || combiningCount >= maxCombiningMarksPerBase)
                    {
                        continue;
                    }

                    combiningCount++;
                    sb.Append(c);
                    lastWasLineBreakSpace = false;
                    continue;
                }

                sb.Append(c);
                hasBase = true;
                combiningCount = 0;
                lastWasLineBreakSpace = false;
            }

            // Remove trailing dangling ZWJ if nothing followed it.
            while (sb.Length > 0 && sb[sb.Length - 1] == ZeroWidthJoiner)
            {
                sb.Length--;
            }

            return sb.ToString();
        }

        private static string StripLoneSurrogatesOnly(string input)
        {
            StringBuilder sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
                    {
                        sb.Append(c);
                        sb.Append(input[i + 1]);
                        i++;
                    }
                }
                else if (!char.IsLowSurrogate(c))
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string TruncateGraphemesInternal(string validUtf16, int maxGraphemes, int maxUtf8Bytes)
        {
            List<string> clusters = SplitExtendedGraphemes(validUtf16);
            StringBuilder sb = new StringBuilder(validUtf16.Length);
            int graphemes = 0;
            int bytes = 0;

            for (int i = 0; i < clusters.Count; i++)
            {
                if (graphemes >= maxGraphemes)
                {
                    break;
                }

                string cluster = clusters[i];
                int clusterBytes = Encoding.UTF8.GetByteCount(cluster);
                if (bytes + clusterBytes > maxUtf8Bytes)
                {
                    break;
                }

                sb.Append(cluster);
                graphemes++;
                bytes += clusterBytes;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Uses System.Globalization.StringInfo.GetTextElementEnumerator and additionally coalesces
        /// ZWJ emoji chains, variation selectors, skin-tone modifiers, and Regional Indicator flag pairs
        /// so behavior is identical on both .NET Core/10 and Unity Mono netstandard2.1 runtimes.
        /// </summary>
        private static List<string> SplitExtendedGraphemes(string text)
        {
            List<string> clusters = new List<string>();
            TextElementEnumerator enumerator = StringInfo.GetTextElementEnumerator(text);

            StringBuilder current = new StringBuilder();
            bool hasCurrent = false;
            int currentRegionalIndicatorCount = 0;

            while (enumerator.MoveNext())
            {
                string element = enumerator.GetTextElement();
                if (string.IsNullOrEmpty(element))
                {
                    continue;
                }

                if (!hasCurrent)
                {
                    current.Append(element);
                    hasCurrent = true;
                    currentRegionalIndicatorCount = IsSingleRegionalIndicator(element) ? 1 : 0;
                    continue;
                }

                bool coalesce = false;
                if (current.Length > 0 && current[current.Length - 1] == ZeroWidthJoiner)
                {
                    coalesce = true;
                }
                else if (StartsWithJoinerOrModifier(element))
                {
                    coalesce = true;
                }
                else if (currentRegionalIndicatorCount == 1 && IsSingleRegionalIndicator(element))
                {
                    coalesce = true;
                    currentRegionalIndicatorCount = 2;
                }

                if (coalesce)
                {
                    current.Append(element);
                }
                else
                {
                    clusters.Add(current.ToString());
                    current.Clear();
                    current.Append(element);
                    currentRegionalIndicatorCount = IsSingleRegionalIndicator(element) ? 1 : 0;
                }
            }

            if (hasCurrent && current.Length > 0)
            {
                clusters.Add(current.ToString());
            }

            return clusters;
        }

        private static bool StartsWithJoinerOrModifier(string element)
        {
            char first = element[0];
            if (first == ZeroWidthJoiner || first == VariationSelectorEmoji || first == VariationSelectorText)
            {
                return true;
            }

            if (char.IsHighSurrogate(first) && element.Length >= 2 && char.IsLowSurrogate(element[1]))
            {
                int cp = char.ConvertToUtf32(first, element[1]);
                // Fitzpatrick skin-tone modifiers (U+1F3FB..U+1F3FF) and emoji tag characters (U+E0020..U+E007F).
                if ((cp >= 0x1F3FB && cp <= 0x1F3FF) || (cp >= 0xE0020 && cp <= 0xE007F))
                {
                    return true;
                }
            }

            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(element, 0);
            return IsCombiningCategory(cat);
        }

        private static bool IsSingleRegionalIndicator(string element)
        {
            if (element.Length != 2 || !char.IsHighSurrogate(element[0]) || !char.IsLowSurrogate(element[1]))
            {
                return false;
            }

            int cp = char.ConvertToUtf32(element[0], element[1]);
            return cp >= 0x1F1E6 && cp <= 0x1F1FF;
        }

        private static bool IsBidiControl(char c)
        {
            return (c >= '\u202A' && c <= '\u202E') ||
                   (c >= '\u2066' && c <= '\u2069') ||
                   c == '\u200E' ||
                   c == '\u200F' ||
                   c == '\u061C';
        }

        private static bool IsCombiningCategory(UnicodeCategory category)
        {
            return category == UnicodeCategory.NonSpacingMark ||
                   category == UnicodeCategory.SpacingCombiningMark ||
                   category == UnicodeCategory.EnclosingMark;
        }
    }
}
