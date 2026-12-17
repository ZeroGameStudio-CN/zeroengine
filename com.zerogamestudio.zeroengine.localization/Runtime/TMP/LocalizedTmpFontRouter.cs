using System;
using TMPro;
using UnityEngine;

namespace ZeroEngine.Localization.Tmp
{
    public static class LocalizedTmpFontRouter
    {
#if UNITY_INCLUDE_TESTS
        public static Func<TMP_FontAsset, TMP_FontAsset> ResolveFontForTests { get; set; }
#endif

        public static void ApplyTo(GameObject root, TmpFontLocaleConfig config, string localeCode)
        {
            if (root == null || config == null)
            {
                return;
            }

            foreach (var text in root.GetComponentsInChildren<TMP_Text>(true))
            {
                ApplyToText(text, config, localeCode);
            }
        }

        public static bool ApplyToText(TMP_Text text, TmpFontLocaleConfig config, string localeCode)
        {
            if (text == null || config == null || !config.ShouldRoute(text))
            {
                return false;
            }

            if (!config.TryGetRoute(localeCode, out var route) || !route.IsValid)
            {
                return false;
            }

            return ApplyFont(text, route.Font);
        }

        public static bool ApplyFont(TMP_Text text, TMP_FontAsset font)
        {
            if (text == null || font == null)
            {
                return false;
            }

#if UNITY_INCLUDE_TESTS
            font = ResolveFontForTests?.Invoke(font) ?? font;
            if (font == null)
            {
                return false;
            }
#endif
            bool unchanged = text.font == font && (font.material == null || text.fontSharedMaterial == font.material);
            text.font = font;
            if (font.material != null)
            {
                text.fontSharedMaterial = font.material;
            }

            if (unchanged)
            {
                text.havePropertiesChanged = true;
                text.SetAllDirty();
            }

            return true;
        }
    }
}
