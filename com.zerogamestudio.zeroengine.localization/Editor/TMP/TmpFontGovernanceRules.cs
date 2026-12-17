using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;

namespace ZeroEngine.Localization.Tmp.Editor
{
    public readonly struct TmpFontAtlasBudget
    {
        public TmpFontAtlasBudget(
            int maxAtlasWidth = 2048,
            int maxAtlasHeight = 2048,
            int maxAtlasTextureCountPerFont = 4,
            bool requireStaticAtlasForRelease = true,
            long maxDynamicAssetDiskBytes = 4L * 1024L * 1024L)
        {
            MaxAtlasWidth = maxAtlasWidth;
            MaxAtlasHeight = maxAtlasHeight;
            MaxAtlasTextureCountPerFont = maxAtlasTextureCountPerFont;
            RequireStaticAtlasForRelease = requireStaticAtlasForRelease;
            MaxDynamicAssetDiskBytes = maxDynamicAssetDiskBytes;
        }

        public int MaxAtlasWidth { get; }
        public int MaxAtlasHeight { get; }
        public int MaxAtlasTextureCountPerFont { get; }
        public bool RequireStaticAtlasForRelease { get; }
        public long MaxDynamicAssetDiskBytes { get; }
    }

    public static class TmpFontGovernanceRules
    {
        public static void ValidateReleasePrimaryFont(
            string routeId,
            TMP_FontAsset font,
            TmpFontAtlasBudget budget,
            string placeholderAssetPath,
            ICollection<string> blockers)
        {
            if (font == null)
            {
                blockers.Add($"Route '{routeId}' primary font is missing.");
                return;
            }

            ValidateAtlasBudget(routeId, font, budget, blockers);

            if (!string.IsNullOrEmpty(placeholderAssetPath))
            {
                string primaryPath = AssetDatabase.GetAssetPath(font);
                if (string.Equals(primaryPath, placeholderAssetPath, StringComparison.Ordinal))
                {
                    blockers.Add($"Route '{routeId}' still uses the Framework Freeze placeholder font.");
                }
            }
        }

        public static void ValidateAtlasBudget(
            string routeId,
            TMP_FontAsset font,
            TmpFontAtlasBudget budget,
            ICollection<string> blockers)
        {
            if (font == null)
                return;

            if (budget.RequireStaticAtlasForRelease &&
                font.atlasPopulationMode != AtlasPopulationMode.Static)
            {
                blockers.Add($"Locale '{routeId}' primary font must use a static atlas for Release.");
            }

            if (font.atlasWidth > budget.MaxAtlasWidth || font.atlasHeight > budget.MaxAtlasHeight)
            {
                blockers.Add($"Locale '{routeId}' primary font exceeds the active atlas dimension budget.");
            }

            if ((font.atlasTextures?.Length ?? 0) > budget.MaxAtlasTextureCountPerFont)
            {
                blockers.Add($"Locale '{routeId}' primary font exceeds the active atlas texture-count budget.");
            }

            if (font.atlasPopulationMode == AtlasPopulationMode.Dynamic &&
                budget.MaxDynamicAssetDiskBytes > 0)
            {
                string path = AssetDatabase.GetAssetPath(font);
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    long bytes = new FileInfo(path).Length;
                    if (bytes > budget.MaxDynamicAssetDiskBytes)
                    {
                        blockers.Add(
                            $"Locale '{routeId}' dynamic font disk size ({bytes} bytes) exceeds budget ({budget.MaxDynamicAssetDiskBytes} bytes).");
                    }
                }
            }
        }

        public static void ValidateFallbackBinding(
            string routeId,
            TMP_FontAsset primaryFont,
            string fallbackId,
            TMP_FontAsset fallbackFont,
            bool release,
            ICollection<string> blockers)
        {
            if (release && fallbackFont == null)
            {
                blockers.Add($"Locale '{routeId}' fallback '{fallbackId}' has no font asset.");
                return;
            }

            if (release && fallbackFont != null && primaryFont != null &&
                !(primaryFont.fallbackFontAssetTable?.Contains(fallbackFont) ?? false))
            {
                blockers.Add(
                    $"Locale '{routeId}' primary font does not include fallback '{fallbackId}' in its TMP fallback table.");
            }
        }
    }
}
