using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using ZeroEngine.UI;

namespace ZeroEngine.Description.Unity.UI
{
    /// <summary>
    /// Builds a <see cref="ZeroEngine.UI.InlineTheme"/> directly from a <see cref="DescriptionThemeAsset"/>,
    /// exposing all 7 semantic pill purpose styles and dynamic role-derived pill resolution (<c>ze-role:&lt;id&gt;</c>).
    /// </summary>
    public static class DescriptionUiThemeFactory
    {
        public static InlineTheme BuildInlineTheme(
            DescriptionThemeAsset themeAsset,
            IReadOnlyDictionary<string, InlinePillStyle> hostExtraPillStyles = null,
            TMP_SpriteAsset spriteAsset = null,
            string spriteNamePrefix = null)
        {
            var asset = themeAsset != null ? themeAsset : DescriptionThemeAsset.CreateRuntimeDefault();

            var pillMap = new Dictionary<string, InlinePillStyle>(StringComparer.Ordinal);
            if (hostExtraPillStyles != null)
            {
                foreach (var kv in hostExtraPillStyles)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        pillMap[kv.Key] = kv.Value;
                }
            }

            RegisterSpec(pillMap, DescriptionPillStyleIds.MandatoryRisk, asset.ResolvePillStyle(DescriptionPillStyleIds.MandatoryRisk));
            RegisterSpec(pillMap, DescriptionPillStyleIds.RuleWarning, asset.ResolvePillStyle(DescriptionPillStyleIds.RuleWarning));
            RegisterSpec(pillMap, DescriptionPillStyleIds.Rule, asset.ResolvePillStyle(DescriptionPillStyleIds.Rule));
            RegisterSpec(pillMap, DescriptionPillStyleIds.Metric, asset.ResolvePillStyle(DescriptionPillStyleIds.Metric));
            RegisterSpec(pillMap, DescriptionPillStyleIds.Category, asset.ResolvePillStyle(DescriptionPillStyleIds.Category));
            RegisterSpec(pillMap, DescriptionPillStyleIds.Highlighted, asset.ResolvePillStyle(DescriptionPillStyleIds.Highlighted));
            RegisterSpec(pillMap, DescriptionPillStyleIds.GlossaryTermFallback, asset.ResolvePillStyle(DescriptionPillStyleIds.GlossaryTermFallback));

            var defaultSpec = asset.ResolvePillStyle(DescriptionPillStyleIds.Rule);
            var headerSpec = asset.EffectiveHeaderDivider;
            var sectionSpec = asset.EffectiveSectionDivider;
            var overflowSpec = asset.EffectiveOverflowChrome;

            return new InlineTheme(
                pillStyles: pillMap,
                pillStyleResolver: styleId => ResolveDynamicRolePill(asset, styleId),
                defaultPillStyle: ToInlinePillStyle(defaultSpec),
                headerDivider: ToInlineDividerStyle(headerSpec),
                sectionDivider: ToInlineDividerStyle(sectionSpec),
                spriteAsset: spriteAsset,
                spriteNamePrefix: spriteNamePrefix,
                overflowStyle: ToOverflowStyle(overflowSpec));
        }

        public static OverflowChromeStyle ToOverflowStyle(DescriptionOverflowStyleSpec spec) =>
            new OverflowChromeStyle(
                trackColor: (Color32)spec.TrackColor,
                focusedThumbColor: (Color32)spec.FocusedThumbColor,
                dimmedThumbColor: (Color32)spec.DimmedThumbColor,
                bottomFadeColor: (Color32)spec.BottomFadeColor,
                bottomFadeHeight: spec.BottomFadeHeight,
                trackWidth: spec.TrackWidth,
                minThumbHeight: spec.MinThumbHeight);

        public static InlineDividerStyle ToInlineDividerStyle(DescriptionInlineDividerSpec spec) =>
            new InlineDividerStyle(
                lineColor: (Color32)spec.LineColor,
                baseHeight: spec.BaseHeight,
                maxHeight: spec.MaxHeight,
                hasAccent: spec.HasAccent,
                accentColor: (Color32)spec.AccentColor,
                accentMaxWidth: spec.AccentMaxWidth,
                accentWidthRatio: spec.AccentWidthRatio);

        public static InlinePillStyle ToInlinePillStyle(DescriptionPillStyleSpec spec) =>
            new InlinePillStyle((Color32)spec.FillColor, (Color32)spec.BorderColor);

        private static void RegisterSpec(Dictionary<string, InlinePillStyle> map, string id, DescriptionPillStyleSpec spec) =>
            map[id] = ToInlinePillStyle(spec);

        private static InlinePillStyle? ResolveDynamicRolePill(DescriptionThemeAsset asset, string styleId)
        {
            if (asset == null || string.IsNullOrEmpty(styleId)) return null;
            if (!styleId.StartsWith(DescriptionPillStyleIds.RolePrefix, StringComparison.OrdinalIgnoreCase))
                return null;
            var spec = asset.ResolvePillStyle(styleId);
            return ToInlinePillStyle(spec);
        }
    }
}
