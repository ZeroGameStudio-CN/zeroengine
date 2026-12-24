using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    [Serializable]
    public struct RoleColorStyle
    {
        public string RoleId;
        public Color TextColor;
        public Color BackgroundColor;
        public Color BorderColor;
        public bool Bold;
        public bool UseInlineMark;
    }

    [Serializable]
    public struct RoleIconEntry
    {
        public string IconId;
        public Sprite Sprite;
    }

    /// <summary>Data-driven visual palette and typography for structured description cards.</summary>
    [CreateAssetMenu(fileName = "DescriptionTheme", menuName = "ZeroEngine/Description/Theme Asset")]
    public sealed class DescriptionThemeAsset : ScriptableObject
    {
        [Header("Surface")]
        public Color CardBackground = new Color(0.067f, 0.075f, 0.098f, 0.96f);
        public Color CardBorder = new Color(0.24f, 0.27f, 0.34f, 0.90f);
        public Color CardAccentBar = new Color(0.84f, 0.22f, 0.27f, 0.95f);
        public Color DividerColor = new Color(1f, 1f, 1f, 0.12f);
        public Color ExpandedSectionBackground = new Color(0.095f, 0.105f, 0.135f, 0.92f);
        public Color ExpandedAccentBar = new Color(0.84f, 0.22f, 0.27f, 0.85f);
        public Color FooterBackground = new Color(1f, 1f, 1f, 0.045f);
        public Color FooterTextColor = new Color(0.76f, 0.80f, 0.88f, 1f);

        [Header("Typography")]
        public float TitleFontSize = 26f;
        public float SubtitleFontSize = 18f;
        public float BadgeFontSize = 17f;
        public float ChipFontSize = 16f;
        public float SummaryFontSize = 20f;
        public float SectionTitleFontSize = 17f;
        public float DetailFontSize = 18f;
        public float GlossaryFontSize = 17f;
        public float FooterFontSize = 16f;

        [Header("Default Text Colors")]
        public Color DefaultTitleColor = new Color(0.96f, 0.97f, 0.99f, 1f);
        public Color DefaultSummaryColor = new Color(0.87f, 0.90f, 0.94f, 1f);
        public Color DefaultDetailColor = new Color(0.79f, 0.83f, 0.89f, 1f);
        public Color DefaultMutedColor = new Color(0.58f, 0.63f, 0.72f, 1f);

        [Header("Chip State Overrides")]
        public Color HighlightedChipBorder = new Color(0.98f, 0.78f, 0.34f, 0.98f);
        public Color HighlightedChipFillBoost = new Color(0.98f, 0.78f, 0.34f, 0.22f);
        public Color WarningChipFill = new Color(0.84f, 0.20f, 0.24f, 0.24f);
        public Color WarningChipBorder = new Color(0.95f, 0.36f, 0.40f, 0.92f);
        public Color WarningChipText = new Color(1f, 0.72f, 0.74f, 1f);

        [Header("Semantic Role Styles")]
        public List<RoleColorStyle> RoleStyles = new List<RoleColorStyle>();

        [Header("Icons")]
        public List<RoleIconEntry> Icons = new List<RoleIconEntry>();

        private Dictionary<string, RoleColorStyle> _roleCache;
        private Dictionary<string, Sprite> _iconCache;

        private void OnEnable() => InvalidateCaches();
        private void OnValidate() => InvalidateCaches();

        public void InvalidateCaches()
        {
            _roleCache = null;
            _iconCache = null;
        }

        public bool TryGetRoleStyle(string roleId, out RoleColorStyle style)
        {
            if (string.IsNullOrEmpty(roleId))
            {
                style = default;
                return false;
            }

            if (_roleCache == null)
            {
                _roleCache = new Dictionary<string, RoleColorStyle>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < RoleStyles.Count; i++)
                {
                    var item = RoleStyles[i];
                    if (!string.IsNullOrEmpty(item.RoleId))
                        _roleCache[item.RoleId] = item;
                }
            }

            return _roleCache.TryGetValue(roleId, out style);
        }

        public Sprite GetIcon(string iconId)
        {
            if (string.IsNullOrEmpty(iconId)) return null;
            if (_iconCache == null)
            {
                _iconCache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Icons.Count; i++)
                {
                    if (!string.IsNullOrEmpty(Icons[i].IconId) && Icons[i].Sprite != null)
                        _iconCache[Icons[i].IconId] = Icons[i].Sprite;
                }
            }
            return _iconCache.TryGetValue(iconId, out var sprite) ? sprite : null;
        }

        public static DescriptionThemeAsset CreateRuntimeDefault()
        {
            var theme = CreateInstance<DescriptionThemeAsset>();
            theme.hideFlags = HideFlags.HideAndDontSave;
            theme.RoleStyles = new List<RoleColorStyle>
            {
                // Generic values
                MakeRole("value.positive", "#6EE7A8", "#1A3D2E", "#4ADE80", bold: true),
                MakeRole("value.negative", "#FB7185", "#431822", "#F43F5E", bold: true),
                MakeRole("value.modified", "#FCD34D", "#423315", "#F59E0B", bold: true),
                MakeRole("value.conditional", "#FDBA74", "#3E2614", "#FB923C", bold: true),
                MakeRole("value.missing", "#94A3B8", "#1E2532", "#475569", bold: false),
                MakeRole("value.error", "#FDA4AF", "#4C1D24", "#FB7185", bold: true),
                MakeRole("value.neutral", "#E2E8F0", "#1E2532", "#475569", bold: true),
                // Generic semantic tones
                MakeRole("semantic.buff", "#F5D07E", "#E8B24A2E", "#E8B24AB0", bold: true),
                MakeRole("semantic.debuff", "#F5939B", "#DC445030", "#E85C68B8", bold: true),
                MakeRole("semantic.mechanic", "#8BD6F0", "#42AED82B", "#56BEE6A8", bold: true),
                MakeRole("semantic.scaling.attack", "#FCA572", "#F973162E", "#FB923CC0", bold: true),
                MakeRole("semantic.scaling.magic", "#C4B5FD", "#8B5CF630", "#A78BFAC4", bold: true),
                MakeRole("semantic.damage.bleed", "#F87171", "#DC262630", "#EF4444C0", bold: true),
                MakeRole("semantic.damage.ice", "#7DD3FC", "#0EA5E92E", "#38BDF8C0", bold: true),
                MakeRole("semantic.damage.true", "#FDE68A", "#EAB3082E", "#FACC15C4", bold: true),
                MakeRole("semantic.damage.physical", "#CBD5E1", "#64748B30", "#94A3B8B0", bold: true),
                MakeRole("semantic.damage.fire", "#FDBA74", "#EA580C30", "#FB923CC0", bold: true),
                MakeRole("semantic.damage.poison", "#86EFAC", "#16A34A30", "#4ADE80C0", bold: true),
                MakeRole("semantic.damage.lightning", "#93C5FD", "#2563EB30", "#60A5FAC0", bold: true),
                MakeRole("semantic.tag", "#A5B4FC", "#4F46E52A", "#818CF8A8", bold: false),
                MakeRole("semantic.synergy", "#67E8F9", "#06B6D42B", "#22D3EEB8", bold: true),
                MakeRole("semantic.risk", "#FDA4AF", "#E11D4834", "#FB7185D0", bold: true),
                // Rarity roles
                MakeRole("rarity.common", "#E2E8F0", "#33415538", "#94A3B890", bold: true),
                MakeRole("rarity.uncommon", "#6EE7B7", "#05966930", "#34D399B0", bold: true),
                MakeRole("rarity.rare", "#7DD3FC", "#0284C730", "#38BDF8B8", bold: true),
                MakeRole("rarity.epic", "#D8B4FE", "#7C3AED32", "#C084FCC0", bold: true),
                MakeRole("rarity.legendary", "#FDE047", "#CA8A0434", "#FACC15D0", bold: true),
            };
            theme.InvalidateCaches();
            return theme;
        }

        private static RoleColorStyle MakeRole(string id, string textHex, string bgHex, string borderHex, bool bold)
        {
            ColorUtility.TryParseHtmlString(textHex, out var text);
            ColorUtility.TryParseHtmlString(bgHex, out var bg);
            ColorUtility.TryParseHtmlString(borderHex, out var border);
            return new RoleColorStyle
            {
                RoleId = id,
                TextColor = text,
                BackgroundColor = bg,
                BorderColor = border,
                Bold = bold,
                UseInlineMark = false
            };
        }
    }
}
