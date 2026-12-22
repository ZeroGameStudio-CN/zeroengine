using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Lightweight, data-driven scene atmosphere override bundle (key light, trilight ambient,
    /// URP Volume post-processing knobs, and SpriteRimLighting multiplier/tint).
    /// Applied reversibly via <see cref="SceneLookOverrideLease"/> without mutating serialized assets.
    /// </summary>
    [Serializable]
    public struct SceneLookOverrides
    {
        [Header("Key Light")]
        public bool overrideKeyLight;
        public Color keyLightColor;
        [Range(0.2f, 2f)] public float keyLightIntensityMultiplier;

        [Header("Trilight Ambient")]
        public bool overrideAmbient;
        [ColorUsage(true, true)] public Color ambientSkyColor;
        [ColorUsage(true, true)] public Color ambientEquatorColor;
        [ColorUsage(true, true)] public Color ambientGroundColor;

        [Header("URP Volume · Bloom")]
        public bool overrideBloom;
        [Range(0.5f, 2.5f)] public float bloomThreshold;
        [Range(0f, 3f)] public float bloomIntensity;
        [Range(0.1f, 0.9f)] public float bloomScatter;
        public Color bloomTint;

        [Header("URP Volume · Vignette")]
        public bool overrideVignette;
        [Range(0f, 0.6f)] public float vignetteIntensity;
        [Range(0.1f, 1f)] public float vignetteSmoothness;

        [Header("URP Volume · Film Grain")]
        public bool overrideFilmGrain;
        [Range(0f, 0.5f)] public float filmGrainIntensity;

        [Header("URP Volume · Chromatic Aberration")]
        public bool overrideChromaticAberration;
        [Range(0f, 0.5f)] public float chromaticAberrationIntensity;

        [Header("URP Volume · Shadows/Midtones/Highlights")]
        public bool overrideMidtones;
        public Vector4 midtonesTint;

        [Header("URP Volume · Color Adjustments")]
        public bool overrideColorAdjustments;
        [Range(-2f, 2f)] public float postExposure;
        [Range(-50f, 50f)] public float contrast;
        [Range(-50f, 50f)] public float saturation;
        [ColorUsage(false, true)] public Color colorFilter;

        [Header("Sprite Rim Lighting")]
        public bool overrideRim;
        [Range(0f, 1.5f)] public float rimStrengthMultiplier;
        [ColorUsage(true, true)] public Color rimEdgeTint;

        public bool HasAnyVolumeOverride =>
            overrideBloom
            || overrideVignette
            || overrideFilmGrain
            || overrideChromaticAberration
            || overrideMidtones
            || overrideColorAdjustments;

        public bool HasAnyOverride =>
            overrideKeyLight || overrideAmbient || HasAnyVolumeOverride || overrideRim;

        public static SceneLookOverrides Identity => new SceneLookOverrides
        {
            keyLightColor = Color.white,
            keyLightIntensityMultiplier = 1f,
            ambientSkyColor = new Color(0.32f, 0.46f, 0.72f, 1f),
            ambientEquatorColor = new Color(0.86f, 0.73f, 0.60f, 1f),
            ambientGroundColor = new Color(0.34f, 0.39f, 0.50f, 1f),
            bloomThreshold = 1.26f,
            bloomIntensity = 0.68f,
            bloomScatter = 0.45f,
            bloomTint = new Color(1f, 0.97f, 0.93f, 1f),
            vignetteIntensity = 0.18f,
            vignetteSmoothness = 0.58f,
            filmGrainIntensity = 0.06f,
            chromaticAberrationIntensity = 0f,
            midtonesTint = new Vector4(1.02f, 0.99f, 0.96f, 0.015f),
            postExposure = 0f,
            contrast = 0f,
            saturation = 0f,
            colorFilter = Color.white,
            rimStrengthMultiplier = 1f,
            rimEdgeTint = Color.white
        };
    }
}
