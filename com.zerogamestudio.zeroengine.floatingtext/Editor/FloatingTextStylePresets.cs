using UnityEngine;

namespace ZeroEngine.FloatingText.Editor
{
    /// <summary>
    /// Built-in style presets that artists can apply in one click from the Inspector. Presets replace motion,
    /// timing and format settings while preserving the asset's Font, MaterialOverride, SpriteAsset and Sorting.
    /// </summary>
    public static class FloatingTextStylePresets
    {
        public enum Preset
        {
            ActionFountain,
            CriticalImpact,
            ParabolicArcade,
            CleanStack,
            GentleHeal,
            WorldPopup,
        }

        public static readonly string[] DisplayNames =
        {
            "动作喷泉（普攻推荐）",
            "暴击重击",
            "抛物线弹跳",
            "清晰清单（低动态）",
            "轻柔回血",
            "中文世界提示",
        };

        public static void Apply(FloatingTextStyle style, Preset preset)
        {
            if (!style) return;
            style.PlacementSmoothing = 0f;
            style.Modules.Clear();
            switch (preset)
            {
                case Preset.ActionFountain:
                    style.Scale = 1f;
                    style.Lifetime = .48f;
                    style.Modules.Add(new FloatingTextFadeIn
                    {
                        Duration = .10f, AlphaDuration = .025f, UseScaleCurve = true,
                        ScaleCurve = FloatingTextFadeIn.DefaultActionCurve(), SquaredAlpha = true,
                    });
                    style.Modules.Add(new FloatingTextFadeOut
                    {
                        Duration = .12f, UseCurves = true, ShakeOffset = Vector2.zero, ShakeFrequency = 0f,
                        ScaleCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, .86f)),
                        AlphaCurve = new AnimationCurve(new Keyframe(0f, 1f, 0f, -.4f), new Keyframe(1f, 0f, -2.4f, 0f)),
                    });
                    style.Modules.Add(new FloatingTextRise
                    {
                        UseAlternatingSide = true, InitialHorizontalFraction = .52f, HorizontalSpeed = 14f,
                        MinOffset = new Vector2(1.35f, .60f), MaxOffset = new Vector2(2.05f, 1.05f),
                        Speed = 6.5f, StepSeconds = 0f,
                    });
                    style.Modules.Add(new FloatingTextRotation
                    {
                        MinAngle = .6f, MaxAngle = 1.2f, UseAlternatingSide = true, ReturnDuration = .09f,
                    });
                    style.Modules.Add(new FloatingTextPulse { Duration = .09f, Amplitude = .08f });
                    style.Modules.Add(new FloatingTextRetire { Duration = .08f });
                    break;

                case Preset.CriticalImpact:
                    style.Scale = 1.65f;
                    style.Lifetime = .50f;
                    style.MinPostMergeReadableSeconds = .18f;
                    style.Modules.Add(new FloatingTextFadeIn
                    {
                        Duration = .014f, AlphaDuration = .014f, AnimateScale = false, SquaredAlpha = false,
                    });
                    style.Modules.Add(new FloatingTextImpact
                    {
                        Duration = .115f, ScaleX = FloatingTextImpact.DefaultCriticalX(), ScaleY = FloatingTextImpact.DefaultCriticalY(),
                        CrowdOvershootScale = .45f, PulseDuration = .080f, PulseAmplitudeX = .045f, PulseAmplitudeY = .11f, MinPulseInterval = .12f,
                    });
                    style.Modules.Add(new FloatingTextImpactTint
                    {
                        SpawnWhite = .38f, HoldSeconds = .024f, DecaySeconds = .070f, PulseWhite = .18f, PulseDuration = .045f, CrowdFlashScale = .16f,
                    });
                    style.Modules.Add(new FloatingTextDepth
                    {
                        HoldSeconds = .26f, EndSeconds = .49f, EndScale = .94f, EndAlpha = .90f, CrowdEndAlpha = .48f,
                    });
                    style.Modules.Add(new FloatingTextFadeOut
                    {
                        Duration = .15f, UseCurves = false, ScaleTo = new Vector2(.88f, .76f),
                        ShakeOffset = Vector2.zero, ShakeFrequency = 0f, SquaredAlpha = false, SmoothQuadraticAlpha = true,
                    });
                    style.Modules.Add(new FloatingTextRise
                    {
                        UseAlternatingSide = true, UseScatterOrigin = true, UseLowDiscrepancyScatter = true,
                        FocusScatterMultiplier = .35f, UseLaunchHang = true, LaunchDuration = .14f, LeaveRiseY = .14f,
                        InitialOffset = new Vector2(0f, .22f), ScatterRadius = new Vector2(.70f, .52f),
                        MinOffset = new Vector2(.24f, .56f), MaxOffset = new Vector2(.50f, .90f),
                        Speed = 0f, StepSeconds = 0f,
                    });
                    style.Modules.Add(new FloatingTextScaleByNumber
                    {
                        FromValue = 4000d, ToValue = 1_800_000d, FromScale = 1f, ToScale = 1.12f, MaxScale = 1.12f,
                        Logarithmic = true, FocusOnly = true,
                    });
                    style.Modules.Add(new FloatingTextShake
                    {
                        Offset = new Vector2(.045f, .025f), Frequency = 90f, DecayDuration = .065f,
                    });
                    style.Modules.Add(new FloatingTextRotation
                    {
                        MinAngle = 2.0f, MaxAngle = 3.5f, UseAlternatingSide = true, ReturnDuration = .09f,
                    });
                    style.Modules.Add(new FloatingTextRetire { Duration = .10f });
                    break;

                case Preset.ParabolicArcade:
                    style.Scale = 1.08f;
                    style.Lifetime = .46f;
                    style.MinPostMergeReadableSeconds = .18f;
                    style.Modules.Add(new FloatingTextFadeIn
                    {
                        Duration = .012f, AlphaDuration = .012f, AnimateScale = false, SquaredAlpha = false,
                    });
                    style.Modules.Add(new FloatingTextImpact
                    {
                        Duration = .090f, ScaleX = FloatingTextImpact.DefaultNormalX(), ScaleY = FloatingTextImpact.DefaultNormalY(),
                        CrowdOvershootScale = .55f, PulseDuration = .065f, PulseAmplitudeX = .03f, PulseAmplitudeY = .075f, MinPulseInterval = .10f,
                    });
                    style.Modules.Add(new FloatingTextImpactTint
                    {
                        SpawnWhite = .18f, HoldSeconds = .018f, DecaySeconds = .048f, PulseWhite = .08f, PulseDuration = .032f, CrowdFlashScale = .20f,
                    });
                    style.Modules.Add(new FloatingTextDepth
                    {
                        HoldSeconds = .24f, EndSeconds = .44f, EndScale = .93f, EndAlpha = .85f, CrowdEndAlpha = .60f,
                    });
                    style.Modules.Add(new FloatingTextFadeOut
                    {
                        Duration = .14f, UseCurves = false, ScaleTo = new Vector2(.80f, .80f),
                        ShakeOffset = Vector2.zero, ShakeFrequency = 0f, SquaredAlpha = false, SmoothQuadraticAlpha = true,
                    });
                    style.Modules.Add(new FloatingTextVelocity
                    {
                        MinVelocity = new Vector2(1.6f, 4.6f), MaxVelocity = new Vector2(3.4f, 6.6f),
                        Drag = new Vector2(1.45f, .30f), Gravity = 22.0f,
                        UseAlternatingSide = true, UseFanLanes = true, SpawnScatter = new Vector2(.35f, .22f),
                        InwardEdgeBoost = 1.20f, MinWorldY = -.15f,
                    });
                    style.Modules.Add(new FloatingTextRotation
                    {
                        MinAngle = 2.0f, MaxAngle = 4.0f, UseAlternatingSide = true, ReturnDuration = .10f,
                    });
                    style.Modules.Add(new FloatingTextRetire { Duration = .08f });
                    break;

                case Preset.CleanStack:
                    style.Scale = 1f;
                    style.Lifetime = .75f;
                    style.Modules.Add(new FloatingTextFadeIn { Duration = .04f, ScaleFrom = new Vector2(.9f, .9f) });
                    style.Modules.Add(new FloatingTextFadeOut
                    {
                        Duration = .16f, UseCurves = true, ShakeOffset = Vector2.zero, ShakeFrequency = 0f,
                        ScaleCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, .95f)),
                    });
                    style.Modules.Add(new FloatingTextRise
                    {
                        UseAlternatingSide = false,
                        MinOffset = new Vector2(0f, 1.1f), MaxOffset = new Vector2(0f, 1.1f), Speed = 6f, StepSeconds = 0f,
                    });
                    style.Modules.Add(new FloatingTextPulse { Duration = .09f, Amplitude = .06f });
                    style.Modules.Add(new FloatingTextRetire { Duration = .10f });
                    break;

                case Preset.GentleHeal:
                    style.Scale = 1f;
                    style.Lifetime = .95f;
                    style.Modules.Add(new FloatingTextFadeIn { Duration = .08f, ScaleFrom = new Vector2(.75f, .75f) });
                    style.Modules.Add(new FloatingTextFadeOut
                    {
                        Duration = .25f, UseCurves = true, ShakeOffset = Vector2.zero, ShakeFrequency = 0f,
                        ScaleCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 1.05f)),
                    });
                    style.Modules.Add(new FloatingTextRise
                    {
                        UseAlternatingSide = false,
                        MinOffset = new Vector2(-.25f, 1.4f), MaxOffset = new Vector2(.25f, 1.8f), Speed = 3.2f, StepSeconds = 0f,
                    });
                    style.Modules.Add(new FloatingTextRetire { Duration = .14f });
                    break;

                case Preset.WorldPopup:
                    style.Scale = 1f;
                    style.Lifetime = 1.0f;
                    style.Modules.Add(new FloatingTextFadeIn
                    {
                        Duration = .030f, AlphaDuration = .030f, AnimateScale = false, SquaredAlpha = false,
                    });
                    style.Modules.Add(new FloatingTextImpact
                    {
                        Duration = .100f, ScaleX = FloatingTextImpact.DefaultPopupX(), ScaleY = FloatingTextImpact.DefaultPopupY(),
                        CrowdOvershootScale = 1f, PulseDuration = 0f,
                    });
                    style.Modules.Add(new FloatingTextFadeOut
                    {
                        Duration = .18f, UseCurves = false, ScaleTo = new Vector2(.90f, .90f),
                        ShakeOffset = Vector2.zero, ShakeFrequency = 0f, SquaredAlpha = false, SmoothQuadraticAlpha = true,
                    });
                    style.Modules.Add(new FloatingTextRise
                    {
                        UseAlternatingSide = false, InitialOffset = new Vector2(0f, 1.05f),
                        MinOffset = new Vector2(0f, .85f), MaxOffset = new Vector2(0f, 1.15f), Speed = 4.5f, StepSeconds = 0f,
                    });
                    style.Modules.Add(new FloatingTextRetire { Duration = .12f });
                    break;
            }
            style.MarkChanged();
        }
    }
}
