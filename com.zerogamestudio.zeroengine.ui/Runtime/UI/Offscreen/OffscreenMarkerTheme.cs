using System;
using UnityEngine;

namespace ZeroEngine.UI.Offscreen
{
    /// <summary>
    /// Complete visual and motion configuration for <see cref="OffscreenMarkerOverlay"/>.
    /// Construct from one of the curated presets via <see cref="CreatePreset"/> or load from
    /// an <see cref="OffscreenMarkerThemeAsset"/>, then override any color, size, motion, or sprite field.
    /// </summary>
    [Serializable]
    public sealed class OffscreenMarkerTheme
    {
        [Header("Preset & Shader Style")]
        public OffscreenMarkerPreset Preset = OffscreenMarkerPreset.SciFiTactical;
        public OffscreenEdgeGlowStyle EdgeGlowStyle = OffscreenEdgeGlowStyle.SciFiScanline;

        [Header("Semantic Palette")]
        // Monochrome neutral white/silver for all non-attack presence (Hades/God of War pop-out principle):
        // only active off-screen attacks introduce color so players react reflexively with zero color decoding.
        public Color GuidanceColor = new(0.90f, 0.94f, 0.98f, 0.92f);
        public Color DoorColor = new(0.95f, 0.98f, 1.00f, 0.98f);
        public Color EnemyIdleColor = new(0.82f, 0.86f, 0.90f, 0.72f);
        public Color TeammateColor = new(0.32f, 0.78f, 1.00f, 0.94f);
        public Color TeammateDownedColor = new(1.00f, 0.24f, 0.30f, 1.00f);
        // Single unified high-contrast crimson for all active off-screen attacks; projects may still customize per kind or via ColorOverride.
        public Color AlertParryableColor = new(1.00f, 0.14f, 0.22f, 1.00f);
        public Color AlertUnparryableColor = new(1.00f, 0.14f, 0.22f, 1.00f);
        public Color AlertRangedColor = new(1.00f, 0.14f, 0.22f, 1.00f);
        public Color IconFrameTint = new(0.92f, 0.96f, 1.00f, 0.94f);
        public Color ShadowTint = new(0.02f, 0.03f, 0.06f, 0.68f);

        [Header("Pointer & Icon Tray Layout (1080p Reference)")]
        [Min(12f)] public float GuidanceArrowSizePx = 38f;
        [Min(12f)] public float EnemyIdleArrowSizePx = 30f;
        [Min(12f)] public float TeammateArrowSizePx = 36f;
        [Min(12f)] public float TeammateDownedArrowSizePx = 40f;
        [Min(12f)] public float AlertArrowSizePx = 36f;
        public bool ShowIconFrame = false;
        [Min(16f)] public float IconFrameSizePx = 54f;
        [Min(12f)] public float IconSizePx = 38f;
        [Min(0f)] public float IconOpticalGapPx = 6f;
        public bool ShowAlertBorderArrow = true;
        public bool ShowPassiveBreath = true;

        [Header("Flush Bezel Edge-Glow")]
        [Min(80f)] public float EdgeGlowLengthPx = 385f;
        [Min(16f)] public float EdgeGlowDepthPx = 62f;
        [Range(0f, 0.6f)] public float EdgeGlowUrgencyTighten = 0.34f;
        [Range(0.2f, 2.2f)] public float EdgeGlowIntensity = 1.05f;
        [Range(0.6f, 4.0f)] public float EdgeGlowArcTightness = 1.66f;
        [Range(8f, 64f)] public float EdgeGlowScanlineDensity = 26f;
        [Range(0.2f, 4.0f)] public float EdgeGlowWaveSpeed = 1.45f;

        [Header("Motion, Smoothing & Distance")]
        [Range(0f, 0.25f)] public float PositionSmoothTime = 0.055f;
        [Range(0f, 0.25f)] public float AngleSmoothTime = 0.045f;
        public bool EnableScreenEntryFade = true;
        public bool EnableDistanceScale = true;
        [Range(0.6f, 1.2f)] public float MinDistanceScale = 0.88f;
        [Range(0.8f, 1.5f)] public float MaxDistanceScale = 1.10f;

        [Header("Projection & Anti-Overlap")]
        public OffscreenProjectionSettings GuidanceProjection = OffscreenProjectionSettings.DefaultGuidance;
        public OffscreenProjectionSettings AlertProjection = OffscreenProjectionSettings.DefaultAlert;

        [Header("Optional Artist Sprite Overrides")]
        public Sprite GuidanceArrowSpriteOverride;
        public Sprite TeammateArrowSpriteOverride;
        public Sprite TeammateDownedArrowSpriteOverride;
        public Sprite AlertArrowSpriteOverride;
        public Sprite AlertParryableSpriteOverride;
        public Sprite AlertUnparryableSpriteOverride;
        public Sprite AlertRangedSpriteOverride;
        public Sprite IconFrameSpriteOverride;
        public Material EdgeGlowMaterialTemplate;

        public static OffscreenMarkerTheme CreatePreset(OffscreenMarkerPreset preset)
        {
            switch (preset)
            {
                case OffscreenMarkerPreset.CleanMinimal:
                    return new OffscreenMarkerTheme
                    {
                        Preset = OffscreenMarkerPreset.CleanMinimal,
                        EdgeGlowStyle = OffscreenEdgeGlowStyle.Smooth,
                        GuidanceColor = new Color(0.90f, 0.94f, 0.98f, 0.92f),
                        DoorColor = new Color(0.95f, 0.98f, 1.00f, 0.98f),
                        EnemyIdleColor = new Color(0.82f, 0.86f, 0.90f, 0.70f),
                        TeammateColor = new Color(0.32f, 0.78f, 1.00f, 0.94f),
                        TeammateDownedColor = new Color(1.00f, 0.24f, 0.30f, 1.00f),
                        AlertParryableColor = new Color(1.00f, 0.14f, 0.22f, 1.00f),
                        AlertUnparryableColor = new Color(1.00f, 0.14f, 0.22f, 1.00f),
                        AlertRangedColor = new Color(1.00f, 0.14f, 0.22f, 1.00f),
                        IconFrameTint = new Color(0.92f, 0.96f, 1.00f, 0.90f),
                        ShadowTint = new Color(0.02f, 0.03f, 0.05f, 0.64f),
                        GuidanceArrowSizePx = 36f,
                        EnemyIdleArrowSizePx = 28f,
                        TeammateArrowSizePx = 34f,
                        TeammateDownedArrowSizePx = 38f,
                        AlertArrowSizePx = 34f,
                        ShowIconFrame = false,
                        IconFrameSizePx = 46f,
                        IconSizePx = 36f,
                        IconOpticalGapPx = 6f,
                        ShowAlertBorderArrow = true,
                        ShowPassiveBreath = false,
                        EdgeGlowLengthPx = 365f,
                        EdgeGlowDepthPx = 58f,
                        EdgeGlowUrgencyTighten = 0.32f,
                        EdgeGlowIntensity = 1.02f,
                        EdgeGlowArcTightness = 1.72f,
                        EdgeGlowScanlineDensity = 24f,
                        EdgeGlowWaveSpeed = 1.45f,
                        PositionSmoothTime = 0.048f,
                        AngleSmoothTime = 0.040f,
                        EnableScreenEntryFade = true,
                        EnableDistanceScale = true,
                        MinDistanceScale = 0.90f,
                        MaxDistanceScale = 1.08f,
                        GuidanceProjection = new OffscreenProjectionSettings
                        {
                            ViewportMargin = 0.022f,
                            ScreenEntryFadeMargin = 0.042f,
                            EdgeMarginPx = 36f,
                            SeparationSpacingPx = 62f,
                            MaxVisibleMarkers = 8,
                        },
                        AlertProjection = OffscreenProjectionSettings.DefaultAlert,
                    };

                case OffscreenMarkerPreset.SciFiTactical:
                default:
                    return new OffscreenMarkerTheme
                    {
                        Preset = OffscreenMarkerPreset.SciFiTactical,
                        EdgeGlowStyle = OffscreenEdgeGlowStyle.SciFiScanline,
                        GuidanceColor = new Color(0.90f, 0.94f, 0.98f, 0.92f),
                        DoorColor = new Color(0.95f, 0.98f, 1.00f, 0.98f),
                        EnemyIdleColor = new Color(0.82f, 0.86f, 0.90f, 0.72f),
                        TeammateColor = new Color(0.32f, 0.78f, 1.00f, 0.94f),
                        TeammateDownedColor = new Color(1.00f, 0.24f, 0.30f, 1.00f),
                        AlertParryableColor = new Color(1.00f, 0.14f, 0.22f, 1.00f),
                        AlertUnparryableColor = new Color(1.00f, 0.14f, 0.22f, 1.00f),
                        AlertRangedColor = new Color(1.00f, 0.14f, 0.22f, 1.00f),
                        IconFrameTint = new Color(0.92f, 0.96f, 1.00f, 0.94f),
                        ShadowTint = new Color(0.02f, 0.03f, 0.06f, 0.68f),
                        GuidanceArrowSizePx = 38f,
                        EnemyIdleArrowSizePx = 30f,
                        TeammateArrowSizePx = 36f,
                        TeammateDownedArrowSizePx = 40f,
                        AlertArrowSizePx = 36f,
                        ShowIconFrame = false,
                        IconFrameSizePx = 54f,
                        IconSizePx = 38f,
                        IconOpticalGapPx = 6f,
                        ShowAlertBorderArrow = true,
                        ShowPassiveBreath = true,
                        EdgeGlowLengthPx = 385f,
                        EdgeGlowDepthPx = 62f,
                        EdgeGlowUrgencyTighten = 0.34f,
                        EdgeGlowIntensity = 1.05f,
                        EdgeGlowArcTightness = 1.66f,
                        EdgeGlowScanlineDensity = 26f,
                        EdgeGlowWaveSpeed = 1.45f,
                        PositionSmoothTime = 0.055f,
                        AngleSmoothTime = 0.045f,
                        EnableScreenEntryFade = true,
                        EnableDistanceScale = true,
                        MinDistanceScale = 0.88f,
                        MaxDistanceScale = 1.10f,
                        GuidanceProjection = new OffscreenProjectionSettings
                        {
                            ViewportMargin = 0.022f,
                            ScreenEntryFadeMargin = 0.045f,
                            EdgeMarginPx = 40f,
                            SeparationSpacingPx = 68f,
                            MaxVisibleMarkers = 8,
                        },
                        AlertProjection = new OffscreenProjectionSettings
                        {
                            ViewportMargin = 0.022f,
                            ScreenEntryFadeMargin = 0.035f,
                            EdgeMarginPx = 34f,
                            SeparationSpacingPx = 110f,
                            MaxVisibleMarkers = 6,
                        },
                    };
            }
        }

        public OffscreenMarkerTheme Clone()
        {
            return (OffscreenMarkerTheme)MemberwiseClone();
        }

        public Color ResolveColor(OffscreenMarkerKind kind, Color? overrideColor = null)
        {
            if (overrideColor.HasValue)
                return overrideColor.Value;

            return kind switch
            {
                OffscreenMarkerKind.Door => DoorColor,
                OffscreenMarkerKind.EnemyIdle => EnemyIdleColor,
                OffscreenMarkerKind.Teammate => TeammateColor,
                OffscreenMarkerKind.TeammateDowned => TeammateDownedColor,
                OffscreenMarkerKind.AlertParryable => AlertParryableColor,
                OffscreenMarkerKind.AlertUnparryable => AlertUnparryableColor,
                OffscreenMarkerKind.AlertRanged => AlertRangedColor,
                _ => GuidanceColor,
            };
        }

        public Sprite ResolveAlertSpriteOverride(OffscreenMarkerKind kind)
        {
            return kind switch
            {
                OffscreenMarkerKind.AlertParryable => AlertParryableSpriteOverride ? AlertParryableSpriteOverride : AlertArrowSpriteOverride,
                OffscreenMarkerKind.AlertUnparryable => AlertUnparryableSpriteOverride ? AlertUnparryableSpriteOverride : AlertArrowSpriteOverride,
                OffscreenMarkerKind.AlertRanged => AlertRangedSpriteOverride ? AlertRangedSpriteOverride : AlertArrowSpriteOverride,
                _ => AlertArrowSpriteOverride,
            };
        }

        public float ResolveArrowSize(OffscreenMarkerKind kind)
        {
            if (OffscreenMarkerProjector.IsAlertKind(kind))
                return AlertArrowSizePx;
            return kind switch
            {
                OffscreenMarkerKind.EnemyIdle => EnemyIdleArrowSizePx,
                OffscreenMarkerKind.Teammate => TeammateArrowSizePx,
                OffscreenMarkerKind.TeammateDowned => TeammateDownedArrowSizePx,
                _ => GuidanceArrowSizePx,
            };
        }

        public float ResolveIconInwardOffsetPx(OffscreenMarkerKind kind)
        {
            float arrowHalf = ResolveArrowSize(kind) * 0.44f;
            float visualDiameter = ShowIconFrame ? Mathf.Max(IconFrameSizePx, IconSizePx) : IconSizePx;
            float trayHalf = visualDiameter * 0.50f;
            return arrowHalf + trayHalf + Mathf.Max(2f, IconOpticalGapPx);
        }
    }
}
