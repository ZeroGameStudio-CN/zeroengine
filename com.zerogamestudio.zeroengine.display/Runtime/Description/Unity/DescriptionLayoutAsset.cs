using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    public enum DescriptionRiskPlacement
    {
        TopBeforeMetadata = 0,
        InlineWithTags = 1,
        AfterMetadata = 2
    }

    /// <summary>Data-driven typography, spacing, risk placement, and density controls for rich-text cards.</summary>
    [Serializable]
    public struct DescriptionInlineLayoutSettings
    {
        public bool IsConfigured;
        public DescriptionRiskPlacement RiskPlacement;
        public bool MergeInlineTagsIntoTelemetry;
        public int TightBlockGapPercent;
        public int RuleFooterGapPercent;
        public int InlineLineHeightPercent;
        public int TelemetryLineHeightPercent;
        public int MaxNoBreakTokenLength;
        public bool PreventNumberUnitOrphans;
        public bool ShowGlossaryMetricsAsCompactGroup;
        public bool DemoteNonRiskNotices;

        public static DescriptionInlineLayoutSettings Default => new DescriptionInlineLayoutSettings
        {
            IsConfigured = true,
            RiskPlacement = DescriptionRiskPlacement.TopBeforeMetadata,
            MergeInlineTagsIntoTelemetry = true,
            TightBlockGapPercent = 34,
            RuleFooterGapPercent = 42,
            InlineLineHeightPercent = 146,
            TelemetryLineHeightPercent = 130,
            MaxNoBreakTokenLength = 14,
            PreventNumberUnitOrphans = true,
            ShowGlossaryMetricsAsCompactGroup = true,
            DemoteNonRiskNotices = true
        };
    }

    /// <summary>Data-driven geometry and section hierarchy rules for side companion detail cards.</summary>
    [Serializable]
    public struct DescriptionCompanionLayoutConfig
    {
        public bool IsConfigured;
        public float MinWidth;
        public float DefaultWidth;
        public float MaxWidth;
        public float MaxSafeWidthRatio;
        public float ExpandWidthHeightThreshold;
        public float WidthStep;
        public float PadLeft;
        public float PadRight;
        public float PadVertical;
        public float LineSpacing;
        public bool ShowSectionHeaders;
        public bool UseTwoLineBreakdownRows;
        public int InlineShortSecondaryMaxLength;
        public float BreakdownIndentPx;
        public int RowGapPercent;
        public int GlossaryEntryGapPercent;
        public int SectionHeaderGapPercent;
        public int GlossaryMetaGapPercent;
        public string BuildSourceArrow;

        public static DescriptionCompanionLayoutConfig Default => new DescriptionCompanionLayoutConfig
        {
            IsConfigured = true,
            MinWidth = 320f,
            DefaultWidth = 448f,
            MaxWidth = 540f,
            MaxSafeWidthRatio = 0.44f,
            ExpandWidthHeightThreshold = 460f,
            WidthStep = 30f,
            PadLeft = 18f,
            PadRight = 14f,
            PadVertical = 14f,
            LineSpacing = 2.0f,
            ShowSectionHeaders = true,
            UseTwoLineBreakdownRows = true,
            InlineShortSecondaryMaxLength = 12,
            BreakdownIndentPx = 14f,
            RowGapPercent = 22,
            GlossaryEntryGapPercent = 38,
            SectionHeaderGapPercent = 18,
            GlossaryMetaGapPercent = 24,
            BuildSourceArrow = " ← "
        };
    }

    /// <summary>Data-driven structural layout rules for 3-row uGUI cards, inline TMP cards, and companion panels.</summary>
    [CreateAssetMenu(fileName = "DescriptionLayout", menuName = "ZeroEngine/Description/Layout Asset")]
    public sealed class DescriptionLayoutAsset : ScriptableObject
    {
        [Header("Card Geometry (uGUI)")]
        public float DefaultCardWidth = 460f;
        public float CardPaddingHorizontal = 18f;
        public float CardPaddingVertical = 14f;
        public float BlockSpacing = 10f;
        public float DividerHeight = 1.5f;

        [Header("Chip Strip")]
        public float ChipHorizontalGap = 6f;
        public float ChipVerticalGap = 6f;
        public float ChipPaddingHorizontal = 9f;
        public float ChipPaddingVertical = 4f;
        public float ChipMinHeight = 26f;
        public float ChipIconSize = 15f;
        public float ChipIconGap = 5f;
        public List<string> ChipGroupOrder = new List<string>
        {
            "scaling",
            "damage",
            "synergy",
            "build-tag",
            "risk"
        };

        [Header("Expanded Section (uGUI)")]
        public float ExpandedPaddingHorizontal = 12f;
        public float ExpandedPaddingVertical = 10f;
        public float ExpandedSectionSpacing = 8f;

        [Header("Inline Rich-Text Composition")]
        public DescriptionInlineLayoutSettings Inline = DescriptionInlineLayoutSettings.Default;

        [Header("Companion Detail Panel")]
        public DescriptionCompanionLayoutConfig Companion = DescriptionCompanionLayoutConfig.Default;

        public DescriptionInlineLayoutSettings EffectiveInline =>
            Inline.IsConfigured ? Inline : DescriptionInlineLayoutSettings.Default;

        public DescriptionCompanionLayoutConfig EffectiveCompanion =>
            Companion.IsConfigured ? Companion : DescriptionCompanionLayoutConfig.Default;

        public int GetChipGroupOrder(string groupId)
        {
            if (string.IsNullOrEmpty(groupId) || ChipGroupOrder == null)
                return int.MaxValue;
            for (int i = 0; i < ChipGroupOrder.Count; i++)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(ChipGroupOrder[i], groupId))
                    return i;
            }
            return int.MaxValue;
        }

        public static DescriptionLayoutAsset CreateRuntimeDefault()
        {
            var layout = CreateInstance<DescriptionLayoutAsset>();
            layout.hideFlags = HideFlags.HideAndDontSave;
            return layout;
        }
    }
}
