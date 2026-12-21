using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.UI
{
    /// <summary>Visual styling for an inline pill background and optional border.</summary>
    public readonly struct InlinePillStyle
    {
        public static readonly InlinePillStyle Default = new InlinePillStyle(
            new Color32(22, 27, 34, 218),
            new Color32(143, 162, 184, 92));

        public Color32 FillColor { get; }
        public Color32 BorderColor { get; }
        public Sprite FillSprite { get; }
        public Sprite BorderSprite { get; }

        public InlinePillStyle(Color32 fillColor, Color32 borderColor, Sprite fillSprite = null, Sprite borderSprite = null)
        {
            FillColor = fillColor;
            BorderColor = borderColor;
            FillSprite = fillSprite;
            BorderSprite = borderSprite;
        }
    }

    /// <summary>Visual styling for an inline horizontal divider line.</summary>
    public readonly struct InlineDividerStyle
    {
        public static readonly InlineDividerStyle DefaultHeader = new InlineDividerStyle(
            lineColor: new Color32(255, 255, 255, 28),
            baseHeight: 1.25f,
            maxHeight: 1.8f,
            hasAccent: false,
            accentColor: default,
            accentMaxWidth: 0f,
            accentWidthRatio: 0f);

        public static readonly InlineDividerStyle DefaultSection = new InlineDividerStyle(
            lineColor: new Color32(255, 255, 255, 38),
            baseHeight: 2f,
            maxHeight: 3.1f,
            hasAccent: true,
            accentColor: new Color32(190, 206, 224, 196),
            accentMaxWidth: 44f,
            accentWidthRatio: 0.28f);

        public Color32 LineColor { get; }
        public float BaseHeight { get; }
        public float MaxHeight { get; }
        public bool HasAccent { get; }
        public Color32 AccentColor { get; }
        public float AccentMaxWidth { get; }
        public float AccentWidthRatio { get; }

        public InlineDividerStyle(
            Color32 lineColor,
            float baseHeight = 2f,
            float maxHeight = 3.1f,
            bool hasAccent = false,
            Color32 accentColor = default,
            float accentMaxWidth = 44f,
            float accentWidthRatio = 0.28f)
        {
            LineColor = lineColor;
            BaseHeight = Mathf.Max(0.5f, baseHeight);
            MaxHeight = Mathf.Max(BaseHeight, maxHeight);
            HasAccent = hasAccent;
            AccentColor = accentColor;
            AccentMaxWidth = Mathf.Max(0f, accentMaxWidth);
            AccentWidthRatio = Mathf.Clamp01(accentWidthRatio);
        }
    }

    /// <summary>Visual styling for <see cref="OverflowChrome"/> scrollbar and bottom fade.</summary>
    public readonly struct OverflowChromeStyle
    {
        public static readonly OverflowChromeStyle Default = new OverflowChromeStyle(
            trackColor: new Color32(255, 255, 255, 36),
            focusedThumbColor: new Color32(204, 214, 228, 224),
            dimmedThumbColor: new Color32(215, 215, 222, 92),
            bottomFadeColor: new Color32(18, 18, 20, 220),
            bottomFadeHeight: 36f,
            trackWidth: 4f,
            minThumbHeight: 22f);

        public Color32 TrackColor { get; }
        public Color32 FocusedThumbColor { get; }
        public Color32 DimmedThumbColor { get; }
        public Color32 BottomFadeColor { get; }
        public float BottomFadeHeight { get; }
        public float TrackWidth { get; }
        public float MinThumbHeight { get; }

        public OverflowChromeStyle(
            Color32 trackColor,
            Color32 focusedThumbColor,
            Color32 dimmedThumbColor,
            Color32 bottomFadeColor,
            float bottomFadeHeight = 36f,
            float trackWidth = 4f,
            float minThumbHeight = 22f)
        {
            TrackColor = trackColor;
            FocusedThumbColor = focusedThumbColor;
            DimmedThumbColor = dimmedThumbColor;
            BottomFadeColor = bottomFadeColor;
            BottomFadeHeight = Mathf.Max(0f, bottomFadeHeight);
            TrackWidth = Mathf.Max(1f, trackWidth);
            MinThumbHeight = Mathf.Max(8f, minThumbHeight);
        }
    }

    /// <summary>Host-provided visual theme for <see cref="InlineChrome"/> bindings.</summary>
    public sealed class InlineTheme
    {
        public static readonly InlineTheme Default = new InlineTheme();

        readonly Dictionary<string, InlinePillStyle> pillStyles;
        readonly Func<string, InlinePillStyle?> pillStyleResolver;

        public InlinePillStyle DefaultPillStyle { get; }
        public InlineDividerStyle HeaderDivider { get; }
        public InlineDividerStyle SectionDivider { get; }
        public TMP_SpriteAsset SpriteAsset { get; }
        public string SpriteNamePrefix { get; }
        public OverflowChromeStyle OverflowStyle { get; }

        public InlineTheme(
            IReadOnlyDictionary<string, InlinePillStyle> pillStyles = null,
            Func<string, InlinePillStyle?> pillStyleResolver = null,
            InlinePillStyle? defaultPillStyle = null,
            InlineDividerStyle? headerDivider = null,
            InlineDividerStyle? sectionDivider = null,
            TMP_SpriteAsset spriteAsset = null,
            string spriteNamePrefix = null,
            OverflowChromeStyle? overflowStyle = null)
        {
            if (pillStyles != null && pillStyles.Count > 0)
            {
                this.pillStyles = new Dictionary<string, InlinePillStyle>(pillStyles.Count, StringComparer.Ordinal);
                foreach (var kv in pillStyles)
                {
                    if (!string.IsNullOrEmpty(kv.Key))
                        this.pillStyles[kv.Key] = kv.Value;
                }
            }

            this.pillStyleResolver = pillStyleResolver;
            DefaultPillStyle = defaultPillStyle ?? InlinePillStyle.Default;
            HeaderDivider = headerDivider ?? InlineDividerStyle.DefaultHeader;
            SectionDivider = sectionDivider ?? InlineDividerStyle.DefaultSection;
            SpriteAsset = spriteAsset;
            SpriteNamePrefix = string.IsNullOrEmpty(spriteNamePrefix) ? null : spriteNamePrefix;
            OverflowStyle = overflowStyle ?? OverflowChromeStyle.Default;
        }

        public InlinePillStyle ResolvePillStyle(string styleId)
        {
            if (!string.IsNullOrEmpty(styleId))
            {
                if (pillStyles != null && pillStyles.TryGetValue(styleId, out var mapped))
                    return mapped;
                if (pillStyleResolver != null)
                {
                    var resolved = pillStyleResolver(styleId);
                    if (resolved.HasValue)
                        return resolved.Value;
                }
            }
            return DefaultPillStyle;
        }

        public InlineDividerStyle ResolveDividerStyle(InlineDividerKind kind) =>
            kind == InlineDividerKind.Header ? HeaderDivider : SectionDivider;
    }

    /// <summary>Optional visual chrome configuration passed to <see cref="DescriptionCardView.Bind"/>.</summary>
    public readonly struct CardAppearance
    {
        public InlineTheme Theme { get; }
        public Color32? AccentColor { get; }
        public bool ShowOverflowChrome { get; }
        public OverflowChromeStyle? OverflowStyle { get; }
        public float AccentWidth { get; }
        public float AccentVerticalInset { get; }

        public CardAppearance(
            InlineTheme theme = null,
            Color32? accentColor = null,
            bool showOverflowChrome = false,
            OverflowChromeStyle? overflowStyle = null,
            float accentWidth = 3f,
            float accentVerticalInset = 10f)
        {
            Theme = theme;
            AccentColor = accentColor;
            ShowOverflowChrome = showOverflowChrome;
            OverflowStyle = overflowStyle;
            AccentWidth = Mathf.Max(1f, accentWidth);
            AccentVerticalInset = Mathf.Max(0f, accentVerticalInset);
        }
    }
}
