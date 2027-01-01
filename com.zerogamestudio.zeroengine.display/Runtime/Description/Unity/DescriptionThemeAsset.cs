using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>Canonical inline pill style identifiers consumed by ZE composers and UI adapters.</summary>
    public static class DescriptionPillStyleIds
    {
        public const string MandatoryRisk = "ze-risk";
        public const string RuleWarning = "ze-rule-warn";
        public const string Rule = "ze-rule";
        public const string Metric = "ze-metric";
        public const string Category = "ze-cat";
        public const string Highlighted = "ze-highlight";
        public const string GlossaryTermFallback = "ze-term-fallback";
        public const string RolePrefix = "ze-role:";

        public static string ForRole(string roleId) =>
            string.IsNullOrEmpty(roleId) ? GlossaryTermFallback : RolePrefix + roleId;
    }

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

    [Serializable]
    public struct DescriptionPillStyleSpec
    {
        public Color FillColor;
        public Color BorderColor;
        public Color TextColor;
        public bool Bold;
        public float HorizontalPaddingEm;

        public bool IsConfigured => FillColor.a > 0.001f || BorderColor.a > 0.001f || TextColor.a > 0.001f;

        public static DescriptionPillStyleSpec Create(Color fill, Color border, Color text, bool bold = false, float padEm = 0.36f) =>
            new DescriptionPillStyleSpec
            {
                FillColor = fill,
                BorderColor = border,
                TextColor = text,
                Bold = bold,
                HorizontalPaddingEm = padEm
            };

        public static DescriptionPillStyleSpec DefaultMandatoryRisk => Create(
            new Color32(74, 18, 24, 242),
            new Color32(244, 78, 92, 224),
            new Color32(255, 214, 218, 255),
            bold: true,
            padEm: 0.36f);

        public static DescriptionPillStyleSpec DefaultRuleWarning => Create(
            new Color32(42, 29, 18, 228),
            new Color32(242, 160, 92, 178),
            new Color32(255, 214, 176, 255),
            bold: false,
            padEm: 0.38f);

        public static DescriptionPillStyleSpec DefaultRule => Create(
            new Color32(22, 27, 35, 196),
            new Color32(128, 144, 166, 68),
            new Color32(203, 213, 225, 255),
            bold: false,
            padEm: 0.36f);

        public static DescriptionPillStyleSpec DefaultMetric => Create(
            new Color32(20, 24, 31, 224),
            new Color32(148, 163, 184, 108),
            new Color32(226, 232, 240, 255),
            bold: false,
            padEm: 0.36f);

        public static DescriptionPillStyleSpec DefaultCategory => Create(
            new Color32(34, 30, 24, 144),
            new Color32(220, 196, 140, 88),
            new Color32(240, 217, 154, 255),
            bold: false,
            padEm: 0.38f);

        public static DescriptionPillStyleSpec DefaultHighlighted => Create(
            new Color32(44, 35, 18, 228),
            new Color32(244, 196, 88, 162),
            new Color32(255, 229, 158, 255),
            bold: true,
            padEm: 0.36f);

        public static DescriptionPillStyleSpec DefaultGlossaryTermFallback => Create(
            new Color32(19, 34, 43, 226),
            new Color32(88, 194, 234, 142),
            new Color32(156, 228, 252, 255),
            bold: true,
            padEm: 0.34f);
    }

    [Serializable]
    public struct DescriptionInlineDividerSpec
    {
        public Color LineColor;
        public float BaseHeight;
        public float MaxHeight;
        public bool HasAccent;
        public Color AccentColor;
        public float AccentMaxWidth;
        public float AccentWidthRatio;

        public bool IsConfigured => LineColor.a > 0.001f || AccentColor.a > 0.001f;

        public static DescriptionInlineDividerSpec DefaultHeader => new DescriptionInlineDividerSpec
        {
            LineColor = new Color32(255, 255, 255, 28),
            BaseHeight = 1.25f,
            MaxHeight = 1.8f,
            HasAccent = false,
            AccentColor = default,
            AccentMaxWidth = 0f,
            AccentWidthRatio = 0f
        };

        public static DescriptionInlineDividerSpec DefaultSection => new DescriptionInlineDividerSpec
        {
            LineColor = new Color32(255, 255, 255, 38),
            BaseHeight = 2f,
            MaxHeight = 3.1f,
            HasAccent = true,
            AccentColor = new Color32(218, 56, 66, 205),
            AccentMaxWidth = 44f,
            AccentWidthRatio = 0.28f
        };
    }

    [Serializable]
    public struct DescriptionOverflowStyleSpec
    {
        public Color TrackColor;
        public Color FocusedThumbColor;
        public Color DimmedThumbColor;
        public Color BottomFadeColor;
        public float BottomFadeHeight;
        public float TrackWidth;
        public float MinThumbHeight;

        public bool IsConfigured => FocusedThumbColor.a > 0.001f || TrackColor.a > 0.001f;

        public static DescriptionOverflowStyleSpec Default => new DescriptionOverflowStyleSpec
        {
            TrackColor = new Color32(255, 255, 255, 36),
            FocusedThumbColor = new Color32(212, 48, 56, 235),
            DimmedThumbColor = new Color32(215, 215, 222, 92),
            BottomFadeColor = new Color32(18, 18, 20, 220),
            BottomFadeHeight = 36f,
            TrackWidth = 4f,
            MinThumbHeight = 22f
        };
    }

    /// <summary>Relative TMP percentage typography scale driven by the host text's base font size.</summary>
    [Serializable]
    public struct DescriptionTypographyScale
    {
        public int TitlePercent;
        public int SubtitlePercent;
        public int TagStripPercent;
        public int BodyPercent;
        public int SecondaryNoticePercent;
        public int SectionHeaderPercent;
        public int DetailRowPercent;
        public int DetailSecondaryPercent;
        public int GlossaryEntryPercent;
        public int GlossaryMetaPercent;
        public int PillPercent;

        public bool IsConfigured => BodyPercent > 0;

        public static DescriptionTypographyScale Default => new DescriptionTypographyScale
        {
            TitlePercent = 132,
            SubtitlePercent = 84,
            TagStripPercent = 80,
            BodyPercent = 90,
            SecondaryNoticePercent = 82,
            SectionHeaderPercent = 76,
            DetailRowPercent = 90,
            DetailSecondaryPercent = 78,
            GlossaryEntryPercent = 86,
            GlossaryMetaPercent = 76,
            PillPercent = 78
        };
    }

    /// <summary>Data-driven visual palette, semantic pill styles, and typography for structured description cards.</summary>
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

        [Header("Typography (uGUI Cards)")]
        public float TitleFontSize = 26f;
        public float SubtitleFontSize = 18f;
        public float BadgeFontSize = 17f;
        public float ChipFontSize = 16f;
        public float SummaryFontSize = 20f;
        public float SectionTitleFontSize = 17f;
        public float DetailFontSize = 18f;
        public float GlossaryFontSize = 17f;
        public float FooterFontSize = 16f;

        [Header("Relative TMP Typography Scale (%)")]
        public DescriptionTypographyScale Typography = DescriptionTypographyScale.Default;

        [Header("Default Text Colors")]
        public Color DefaultTitleColor = new Color(0.96f, 0.97f, 0.99f, 1f);
        public Color DefaultSummaryColor = new Color(0.87f, 0.90f, 0.94f, 1f);
        public Color DefaultDetailColor = new Color(0.79f, 0.83f, 0.89f, 1f);
        public Color DefaultMutedColor = new Color(0.58f, 0.63f, 0.72f, 1f);
        public Color SecondaryNoticeColor = new Color32(184, 168, 138, 255);
        public Color SectionHeaderColor = new Color32(143, 158, 178, 255);
        public Color DetailBulletColor = new Color32(224, 83, 93, 255);
        public Color DetailSeparatorColor = new Color32(94, 111, 132, 255);
        public Color DetailPrimaryTextColor = new Color32(238, 242, 247, 255);
        public Color DetailSecondaryTextColor = new Color32(142, 158, 178, 255);
        public Color GlossaryColonColor = new Color32(131, 145, 166, 255);
        public Color GlossaryBodyColor = new Color32(213, 222, 233, 255);

        [Header("Chip State Overrides")]
        public Color HighlightedChipBorder = new Color(0.98f, 0.78f, 0.34f, 0.98f);
        public Color HighlightedChipFillBoost = new Color(0.98f, 0.78f, 0.34f, 0.22f);
        public Color WarningChipFill = new Color(0.84f, 0.20f, 0.24f, 0.24f);
        public Color WarningChipBorder = new Color(0.95f, 0.36f, 0.40f, 0.92f);
        public Color WarningChipText = new Color(1f, 0.72f, 0.74f, 1f);

        [Header("Semantic Pill Purpose Styles (7 Categories)")]
        public DescriptionPillStyleSpec MandatoryRiskPill = DescriptionPillStyleSpec.DefaultMandatoryRisk;
        public DescriptionPillStyleSpec RuleWarningPill = DescriptionPillStyleSpec.DefaultRuleWarning;
        public DescriptionPillStyleSpec RulePill = DescriptionPillStyleSpec.DefaultRule;
        public DescriptionPillStyleSpec MetricPill = DescriptionPillStyleSpec.DefaultMetric;
        public DescriptionPillStyleSpec CategoryPill = DescriptionPillStyleSpec.DefaultCategory;
        public DescriptionPillStyleSpec HighlightedPill = DescriptionPillStyleSpec.DefaultHighlighted;
        public DescriptionPillStyleSpec GlossaryTermFallbackPill = DescriptionPillStyleSpec.DefaultGlossaryTermFallback;

        [Header("Inline Dividers & Overflow Chrome")]
        public DescriptionInlineDividerSpec HeaderDivider = DescriptionInlineDividerSpec.DefaultHeader;
        public DescriptionInlineDividerSpec SectionDivider = DescriptionInlineDividerSpec.DefaultSection;
        public DescriptionOverflowStyleSpec OverflowChrome = DescriptionOverflowStyleSpec.Default;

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

        public DescriptionTypographyScale EffectiveTypography =>
            Typography.IsConfigured ? Typography : DescriptionTypographyScale.Default;

        public DescriptionInlineDividerSpec EffectiveHeaderDivider =>
            HeaderDivider.IsConfigured ? HeaderDivider : DescriptionInlineDividerSpec.DefaultHeader;

        public DescriptionInlineDividerSpec EffectiveSectionDivider =>
            SectionDivider.IsConfigured ? SectionDivider : DescriptionInlineDividerSpec.DefaultSection;

        public DescriptionOverflowStyleSpec EffectiveOverflowChrome =>
            OverflowChrome.IsConfigured ? OverflowChrome : DescriptionOverflowStyleSpec.Default;

        public Color EffectiveSecondaryNoticeColor => PickColor(SecondaryNoticeColor, new Color32(184, 168, 138, 255));
        public Color EffectiveSectionHeaderColor => PickColor(SectionHeaderColor, new Color32(143, 158, 178, 255));
        public Color EffectiveDetailBulletColor => PickColor(DetailBulletColor, new Color32(224, 83, 93, 255));
        public Color EffectiveDetailSeparatorColor => PickColor(DetailSeparatorColor, new Color32(94, 111, 132, 255));
        public Color EffectiveDetailPrimaryTextColor => PickColor(DetailPrimaryTextColor, new Color32(238, 242, 247, 255));
        public Color EffectiveDetailSecondaryTextColor => PickColor(DetailSecondaryTextColor, new Color32(142, 158, 178, 255));
        public Color EffectiveGlossaryColonColor => PickColor(GlossaryColonColor, new Color32(131, 145, 166, 255));
        public Color EffectiveGlossaryBodyColor => PickColor(GlossaryBodyColor, new Color32(213, 222, 233, 255));

        /// <summary>
        /// Resolves any canonical pill purpose ID (ze-risk, ze-rule-warn, ze-rule, ze-metric, ze-cat,
        /// ze-highlight, ze-term-fallback) or role-derived ID (ze-role:&lt;roleId&gt;) into concrete colors.
        /// </summary>
        public DescriptionPillStyleSpec ResolvePillStyle(string styleId)
        {
            if (string.IsNullOrEmpty(styleId))
                return PickPill(RulePill, DescriptionPillStyleSpec.DefaultRule);

            switch (styleId)
            {
                case DescriptionPillStyleIds.MandatoryRisk:
                    return PickPill(MandatoryRiskPill, DescriptionPillStyleSpec.DefaultMandatoryRisk);
                case DescriptionPillStyleIds.RuleWarning:
                    return PickPill(RuleWarningPill, DescriptionPillStyleSpec.DefaultRuleWarning);
                case DescriptionPillStyleIds.Rule:
                    return PickPill(RulePill, DescriptionPillStyleSpec.DefaultRule);
                case DescriptionPillStyleIds.Metric:
                    return PickPill(MetricPill, DescriptionPillStyleSpec.DefaultMetric);
                case DescriptionPillStyleIds.Category:
                    return PickPill(CategoryPill, DescriptionPillStyleSpec.DefaultCategory);
                case DescriptionPillStyleIds.Highlighted:
                    return PickPill(HighlightedPill, DescriptionPillStyleSpec.DefaultHighlighted);
                case DescriptionPillStyleIds.GlossaryTermFallback:
                    return PickPill(GlossaryTermFallbackPill, DescriptionPillStyleSpec.DefaultGlossaryTermFallback);
            }

            if (styleId.StartsWith(DescriptionPillStyleIds.RolePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string roleId = styleId.Substring(DescriptionPillStyleIds.RolePrefix.Length);
                if (TryDeriveRolePillStyle(roleId, out var derived))
                    return derived;
            }

            return PickPill(GlossaryTermFallbackPill, DescriptionPillStyleSpec.DefaultGlossaryTermFallback);
        }

        /// <summary>
        /// Derives a dark-surface inline pill style harmoniously tinted from a semantic role's palette
        /// (e.g. gold border/fill for semantic.damage.true, lightning blue for semantic.damage.lightning).
        /// </summary>
        public bool TryDeriveRolePillStyle(string roleId, out DescriptionPillStyleSpec spec)
        {
            if (TryGetRoleStyle(roleId, out var role))
            {
                Color baseSurface = CardBackground.a > 0.01f
                    ? new Color(CardBackground.r, CardBackground.g, CardBackground.b, 1f)
                    : new Color(0.07f, 0.08f, 0.10f, 1f);
                Color tintSource = role.BorderColor.a > 0.05f ? role.BorderColor : role.TextColor;
                Color fill = Color.Lerp(baseSurface, new Color(tintSource.r, tintSource.g, tintSource.b, 1f), 0.16f);
                fill.a = 0.89f;
                Color border = new Color(tintSource.r, tintSource.g, tintSource.b, 0.56f);
                spec = new DescriptionPillStyleSpec
                {
                    FillColor = fill,
                    BorderColor = border,
                    TextColor = role.TextColor,
                    Bold = role.Bold,
                    HorizontalPaddingEm = 0.34f
                };
                return true;
            }

            spec = PickPill(GlossaryTermFallbackPill, DescriptionPillStyleSpec.DefaultGlossaryTermFallback);
            return false;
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
                MakeRole("semantic.tag.highlighted", "#F4C972", "#FACC1534", "#F4C972D8", bold: true),
                MakeRole("semantic.synergy", "#67E8F9", "#06B6D42B", "#22D3EEB8", bold: true),
                MakeRole("semantic.risk", "#FFD6DA", "#4A1218F2", "#F44E5CE0", bold: true),
                // Ability metadata roles
                MakeRole("semantic.ability.metric", "#CBD5E1", "#14181FE0", "#94A3B86C", bold: false),
                MakeRole("semantic.ability.cost", "#E2E8F0", "#14181FE0", "#94A3B86C", bold: false),
                MakeRole("semantic.ability.condition", "#9CE4FC", "#13222BE2", "#58C2EA8E", bold: true),
                MakeRole("semantic.ability.condition.highlight", "#FFE59E", "#2C2312E4", "#F4C458A2", bold: true),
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

        private static Color PickColor(Color configured, Color fallback) =>
            configured.a > 0.001f ? configured : fallback;

        private static DescriptionPillStyleSpec PickPill(DescriptionPillStyleSpec configured, DescriptionPillStyleSpec fallback)
        {
            if (!configured.IsConfigured) return fallback;
            if (configured.HorizontalPaddingEm <= 0.01f)
                configured.HorizontalPaddingEm = fallback.HorizontalPaddingEm;
            return configured;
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
