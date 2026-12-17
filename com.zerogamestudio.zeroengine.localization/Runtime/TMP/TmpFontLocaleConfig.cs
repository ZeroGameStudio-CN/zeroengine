using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.Localization.Tmp
{
    /// <summary>
    /// Marker interface for authoring/preview text components that must retain their explicit font.
    /// </summary>
    public interface ITmpFontTextAnnotation
    {
    }

    public enum TmpFontRoutingMode
    {
        AllExceptSkipped = 0,
        ExplicitAllowList = 1
    }

    [Serializable]
    public struct TmpFontFallbackEntry
    {
        [SerializeField] private string _fontId;
        [SerializeField] private TMP_FontAsset _font;

        public TmpFontFallbackEntry(string fontId, TMP_FontAsset font)
        {
            _fontId = fontId;
            _font = font;
        }

        public string FontId => _fontId;
        public TMP_FontAsset Font => _font;
    }

    [Serializable]
    public struct TmpFontLocaleEntry
    {
        [SerializeField] private string _localeCode;
        [SerializeField] private TMP_FontAsset _font;
        [SerializeField] private string _fontId;
        [SerializeField] private TmpFontFallbackEntry[] _fallbacks;

        public TmpFontLocaleEntry(string localeCode, TMP_FontAsset font)
            : this(localeCode, string.Empty, font, Array.Empty<TmpFontFallbackEntry>())
        {
        }

        public TmpFontLocaleEntry(
            string localeCode,
            string fontId,
            TMP_FontAsset font,
            TmpFontFallbackEntry[] fallbacks)
        {
            _localeCode = localeCode;
            _font = font;
            _fontId = fontId;
            _fallbacks = fallbacks ?? Array.Empty<TmpFontFallbackEntry>();
        }

        public string LocaleCode => _localeCode;
        public string FontId => _fontId;
        public TMP_FontAsset Font => _font;
        public IReadOnlyList<TmpFontFallbackEntry> Fallbacks =>
            Array.AsReadOnly(_fallbacks ?? Array.Empty<TmpFontFallbackEntry>());
    }

    public readonly struct TmpFontRoute
    {
        public TmpFontRoute(
            string localeCode,
            string fontId,
            TMP_FontAsset font,
            IReadOnlyList<TmpFontFallbackEntry> fallbacks)
        {
            LocaleCode = localeCode ?? string.Empty;
            FontId = fontId ?? string.Empty;
            Font = font;
            Fallbacks = fallbacks ?? Array.Empty<TmpFontFallbackEntry>();
        }

        public string LocaleCode { get; }
        public string FontId { get; }
        public TMP_FontAsset Font { get; }
        public IReadOnlyList<TmpFontFallbackEntry> Fallbacks { get; }
        public bool IsValid => Font != null;
    }

    [CreateAssetMenu(fileName = "TmpFontLocaleConfig", menuName = "ZeroEngine/Localization/TMP Font Locale Config")]
    public sealed class TmpFontLocaleConfig : ScriptableObject
    {
        [SerializeField] private TMP_FontAsset _defaultFont;
        [SerializeField] private string _defaultFontId = "font.primary.default";
        [SerializeField] private TmpFontFallbackEntry[] _defaultFallbacks = Array.Empty<TmpFontFallbackEntry>();
        [SerializeField] private TmpFontRoutingMode _routingMode = TmpFontRoutingMode.AllExceptSkipped;
        [SerializeField] private TmpFontLocaleEntry[] _localeFonts = Array.Empty<TmpFontLocaleEntry>();
        [SerializeField] private TMP_FontAsset[] _routedFonts = Array.Empty<TMP_FontAsset>();
        [SerializeField] private Material[] _routedMaterials = Array.Empty<Material>();
        [SerializeField] private string[] _skippedFontNames = Array.Empty<string>();
        [SerializeField] private string[] _skippedMaterialNames = Array.Empty<string>();

        public TMP_FontAsset DefaultFont => _defaultFont;
        public string DefaultFontId => _defaultFontId;
        public IReadOnlyList<TmpFontFallbackEntry> DefaultFallbacks =>
            Array.AsReadOnly(_defaultFallbacks ?? Array.Empty<TmpFontFallbackEntry>());
        public TmpFontRoutingMode RoutingMode => _routingMode;
        public IReadOnlyList<TmpFontLocaleEntry> LocaleFonts =>
            Array.AsReadOnly(_localeFonts ?? Array.Empty<TmpFontLocaleEntry>());
        public IReadOnlyList<string> SkippedFontNames =>
            Array.AsReadOnly(_skippedFontNames ?? Array.Empty<string>());
        public IReadOnlyList<string> SkippedMaterialNames =>
            Array.AsReadOnly(_skippedMaterialNames ?? Array.Empty<string>());

        public TMP_FontAsset GetFontForLocale(string localeCode)
        {
            return TryGetRoute(localeCode, out var route) ? route.Font : null;
        }

        public bool TryGetExactRoute(string localeCode, out TmpFontRoute route)
        {
            string normalized = LocaleCode.Normalize(localeCode);
            if (normalized.Length == 0)
            {
                route = default;
                return false;
            }

            foreach (var entry in _localeFonts ?? Array.Empty<TmpFontLocaleEntry>())
            {
                if (entry.Font != null &&
                    string.Equals(LocaleCode.Normalize(entry.LocaleCode), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    route = CreateRoute(entry);
                    return true;
                }
            }

            route = default;
            return false;
        }

        public bool TryGetRoute(string localeCode, out TmpFontRoute route)
        {
            if (TryGetExactRoute(localeCode, out route))
            {
                return true;
            }

            string languageCode = GetLanguageCode(LocaleCode.Normalize(localeCode));
            bool found = false;
            var languageRoute = default(TmpFontRoute);
            if (languageCode.Length > 0)
            {
                foreach (var entry in _localeFonts ?? Array.Empty<TmpFontLocaleEntry>())
                {
                    if (entry.Font == null ||
                        !string.Equals(
                            GetLanguageCode(LocaleCode.Normalize(entry.LocaleCode)),
                            languageCode,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (found)
                    {
                        found = false;
                        languageRoute = default;
                        break;
                    }

                    found = true;
                    languageRoute = CreateRoute(entry);
                }
            }

            if (found)
            {
                route = languageRoute;
                return true;
            }

            if (_defaultFont != null)
            {
                route = new TmpFontRoute(
                    string.Empty,
                    _defaultFontId,
                    _defaultFont,
                    Array.AsReadOnly(_defaultFallbacks ?? Array.Empty<TmpFontFallbackEntry>()));
                return true;
            }

            route = default;
            return false;
        }

        public bool ShouldRoute(TMP_Text text)
        {
            if (text == null)
            {
                return false;
            }

            if (text.GetComponent<ITmpFontTextAnnotation>() is UnityEngine.Object annotation && annotation != null)
            {
                return false;
            }

            if (ContainsName(_skippedFontNames, text.font) ||
                ContainsName(_skippedMaterialNames, text.fontSharedMaterial))
            {
                return false;
            }

            if (_routingMode == TmpFontRoutingMode.AllExceptSkipped)
            {
                return true;
            }

            return ContainsReference(_routedFonts, text.font)
                || ContainsReference(_routedMaterials, text.fontSharedMaterial);
        }

        public void Configure(
            TMP_FontAsset defaultFont,
            string defaultFontId,
            TmpFontFallbackEntry[] defaultFallbacks,
            TmpFontLocaleEntry[] localeFonts,
            TmpFontRoutingMode routingMode = TmpFontRoutingMode.AllExceptSkipped,
            TMP_FontAsset[] routedFonts = null,
            Material[] routedMaterials = null,
            string[] skippedFontNames = null,
            string[] skippedMaterialNames = null)
        {
            _defaultFont = defaultFont;
            _defaultFontId = string.IsNullOrWhiteSpace(defaultFontId) ? "font.primary.default" : defaultFontId;
            _defaultFallbacks = defaultFallbacks ?? Array.Empty<TmpFontFallbackEntry>();
            _localeFonts = localeFonts ?? Array.Empty<TmpFontLocaleEntry>();
            _routingMode = routingMode;
            _routedFonts = routedFonts ?? Array.Empty<TMP_FontAsset>();
            _routedMaterials = routedMaterials ?? Array.Empty<Material>();
            _skippedFontNames = skippedFontNames ?? Array.Empty<string>();
            _skippedMaterialNames = skippedMaterialNames ?? Array.Empty<string>();
        }

        private static TmpFontRoute CreateRoute(TmpFontLocaleEntry entry)
        {
            return new TmpFontRoute(entry.LocaleCode, entry.FontId, entry.Font, entry.Fallbacks);
        }

        private static string GetLanguageCode(string localeCode)
        {
            if (string.IsNullOrWhiteSpace(localeCode))
            {
                return string.Empty;
            }

            int separatorIndex = localeCode.IndexOf('-');
            return separatorIndex > 0 ? localeCode.Substring(0, separatorIndex) : localeCode;
        }

        private static bool ContainsReference<T>(T[] values, T target) where T : UnityEngine.Object
        {
            if (target == null || values == null)
            {
                return false;
            }

            foreach (var value in values)
            {
                if (value == target)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsName<T>(string[] names, T target) where T : UnityEngine.Object
        {
            if (target == null || names == null)
            {
                return false;
            }

            foreach (var name in names)
            {
                if (string.Equals(name, target.name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
