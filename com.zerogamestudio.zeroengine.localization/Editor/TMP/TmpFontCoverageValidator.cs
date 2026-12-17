using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace ZeroEngine.Localization.Tmp.Editor
{
    /// <summary>
    /// Validates TMP glyph coverage against static character tables and dynamic source faces
    /// without populating or dirtying persistent font atlases.
    /// </summary>
    public static class TmpFontCoverageValidator
    {
        private static readonly Regex RichTextMarkup = new Regex(@"<[^>]*>", RegexOptions.Compiled);

        public static HashSet<uint> ExtractVisibleCharacters(string value)
        {
            var characters = new HashSet<uint>();
            if (string.IsNullOrEmpty(value))
                return characters;

            string plain = RichTextMarkup.Replace(value, string.Empty);
            for (int index = 0; index < plain.Length; index++)
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(plain, index);
                uint codePoint = (uint)char.ConvertToUtf32(plain, index);
                if (category != UnicodeCategory.Control &&
                    category != UnicodeCategory.Format &&
                    !char.IsWhiteSpace(plain, index) &&
                    !(codePoint >= 0xFE00 && codePoint <= 0xFE0F) &&
                    !(codePoint >= 0xE0100 && codePoint <= 0xE01EF))
                {
                    characters.Add(codePoint);
                }

                if (char.IsHighSurrogate(plain[index]))
                    index++;
            }

            return characters;
        }

        public static uint[] FindMissingCharacters(
            TMP_FontAsset primaryFont,
            IEnumerable<TMP_FontAsset> extraFallbacks,
            IEnumerable<string> texts)
        {
            var required = new HashSet<uint>();
            if (texts != null)
            {
                foreach (string text in texts)
                {
                    foreach (uint cp in ExtractVisibleCharacters(text))
                        required.Add(cp);
                }
            }

            if (required.Count == 0)
                return Array.Empty<uint>();

            var chain = new List<TMP_FontAsset>();
            AddFontChain(primaryFont, chain);
            if (extraFallbacks != null)
            {
                foreach (var fallback in extraFallbacks)
                    AddFontChain(fallback, chain);
            }

            var supported = CollectSupportedCharacters(chain, required);
            return required
                .Where(cp => !supported.Contains(cp))
                .OrderBy(cp => cp)
                .ToArray();
        }

        public static HashSet<uint> CollectSupportedCharacters(
            IEnumerable<TMP_FontAsset> fontChain,
            ISet<uint> candidateCharacters)
        {
            var supported = new HashSet<uint>();
            if (fontChain == null)
                return supported;

            FontEngine.InitializeFontEngine();
            try
            {
                foreach (var font in fontChain.Where(f => f != null).Distinct())
                {
                    if (font.characterTable != null)
                    {
                        foreach (var ch in font.characterTable)
                        {
                            if (ch != null)
                                supported.Add(ch.unicode);
                        }
                    }

                    if (font.atlasPopulationMode == AtlasPopulationMode.Static ||
                        font.sourceFontFile == null ||
                        candidateCharacters == null ||
                        candidateCharacters.Count == 0)
                    {
                        continue;
                    }

                    int faceIndex = 0;
                    using (var data = new SerializedObject(font))
                    {
                        var faceProp = data.FindProperty("m_FaceInfo")?.FindPropertyRelative("m_FaceIndex");
                        if (faceProp != null)
                            faceIndex = faceProp.intValue;
                    }

                    var loaded = FontEngine.LoadFontFace(
                        font.sourceFontFile,
                        Mathf.Max(1, Mathf.RoundToInt(font.faceInfo.pointSize)),
                        faceIndex);
                    if (loaded != FontEngineError.Success)
                        continue;

                    foreach (uint cp in candidateCharacters)
                    {
                        if (!supported.Contains(cp) &&
                            FontEngine.TryGetGlyphIndex(cp, out uint glyph) &&
                            glyph != 0)
                        {
                            supported.Add(cp);
                        }
                    }
                }
            }
            finally
            {
                FontEngine.UnloadFontFace();
            }

            return supported;
        }

        private static void AddFontChain(TMP_FontAsset font, List<TMP_FontAsset> chain)
        {
            if (font == null || chain.Contains(font))
                return;
            chain.Add(font);
            if (font.fallbackFontAssetTable != null)
            {
                foreach (var fallback in font.fallbackFontAssetTable)
                    AddFontChain(fallback, chain);
            }
        }
    }
}
