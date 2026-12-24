using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>Data-driven structural layout rules for 3-row cards and chip ordering.</summary>
    [CreateAssetMenu(fileName = "DescriptionLayout", menuName = "ZeroEngine/Description/Layout Asset")]
    public sealed class DescriptionLayoutAsset : ScriptableObject
    {
        [Header("Card Geometry")]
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

        [Header("Expanded Section")]
        public float ExpandedPaddingHorizontal = 12f;
        public float ExpandedPaddingVertical = 10f;
        public float ExpandedSectionSpacing = 8f;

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
