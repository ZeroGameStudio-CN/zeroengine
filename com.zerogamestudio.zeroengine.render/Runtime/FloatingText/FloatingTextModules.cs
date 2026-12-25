using System;
using UnityEngine;

namespace ZeroEngine.FloatingText
{
    /// <summary>Per-frame inputs shared by every module of one display.</summary>
    public struct FloatingTextModuleContext
    {
        /// <summary>Seconds since spawn on the style's clock.</summary>
        public float Age;
        /// <summary>Readable lifetime before the normal leave animation starts.</summary>
        public float Lifetime;
        /// <summary>Lifetime plus the normal leave duration; ScaleOverTime normalises against it.</summary>
        public float TotalDuration;
        /// <summary>Seconds since the normal leave started, or a negative value.</summary>
        public float LeaveAge;
        public float LeaveDuration;
        /// <summary>Seconds since early retirement started, or a negative value.</summary>
        public float RetireAge;
        /// <summary>Seconds since the last accumulation pulse, or a negative value.</summary>
        public float PulseAge;
        /// <summary>Current displayed numeric value (including merged total).</summary>
        public double Value;
        /// <summary>Fixed horizontal spray direction (-1 left, +1 right) assigned once at birth.</summary>
        public int SideSign;
        /// <summary>Per-group monotonic birth ordinal (used by fan lanes and 2D scatter slots).</summary>
        public int GroupOrdinal;
        /// <summary>Screen-edge inward bias at birth (-1 near right edge -> fan left, +1 near left edge -> fan right, 0 center).</summary>
        public int EdgeBias;
        /// <summary>True when this display is the hero/primary focus of its target group.</summary>
        public bool IsFocus;
        /// <summary>Locked continuous crowd density in [0, 1] captured at spawn.</summary>
        public float Crowd01;
        /// <summary>Original horizontal hit/knockback direction (-1 left, 0 none, +1 right).</summary>
        public int HitDirection;
        /// <summary>Deterministic per-group seed for 2D low-discrepancy scatter.</summary>
        public ulong GroupSeed;
        /// <summary>Seconds since spawn or last effective merge flush (protects merged totals from premature depth receding).</summary>
        public float ReadableAge;
        /// <summary>Deterministic per-display values in [0, 1).</summary>
        public float Random0, Random1;
    }

    /// <summary>Animated pose. Scale and alpha multiply; offsets and rotation add; White01 takes max. Local offsets scale with the display.</summary>
    public struct FloatingTextPose
    {
        public Vector2 WorldOffset;
        public Vector2 LocalOffset;
        public Vector2 Scale;
        public float RotationDegrees;
        public float Alpha;
        /// <summary>Partial white impact flash weight in [0, 1] blended over glyph RGB (preserving alpha and sprite icons).</summary>
        public float White01;
        public static FloatingTextPose Identity => new() { Scale = Vector2.one, Alpha = 1f };
    }

    /// <summary>
    /// A composable presentation module. Evaluation is order independent: scale and alpha multiply, offsets and
    /// rotation add, and affixes are applied before geometry is built. Modules store configuration only.
    /// </summary>
    [Serializable]
    public abstract class FloatingTextModule
    {
        [Tooltip("关闭后该模块不参与求值。")]
        public bool Enabled = true;
        public abstract string DisplayName { get; }
        public abstract void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose);
        /// <summary>Duration of the normal leave animation contributed by this module.</summary>
        public virtual float LeaveDuration => 0f;
        /// <summary>Duration of the early-retire animation contributed by this module.</summary>
        public virtual float RetireDuration => 0f;
        /// <summary>Extra scale factor reserved for layout (modules multiply together).</summary>
        public virtual float LayoutScaleReserve => 1f;
        /// <summary>Independent horizontal peak scale reserve for anisotropic modules.</summary>
        public virtual float LayoutScaleReserveX => LayoutScaleReserve;
        /// <summary>Independent vertical peak scale reserve for anisotropic modules.</summary>
        public virtual float LayoutScaleReserveY => LayoutScaleReserve;
    }

    [Serializable]
    public sealed class FloatingTextFadeIn : FloatingTextModule
    {
        [Min(0f)] public float Duration = .05f;
        [Min(0f), Tooltip("透明度淡入时长；<=0 时沿用 Duration。设为 0.012~0.025 可立刻显现。")]
        public float AlphaDuration;
        [Tooltip("启用后由本模块驱动入场缩放；若已添加「冲击弹性」模块建议关闭以避免多重过冲相乘。")]
        public bool AnimateScale = true;
        public Vector2 ScaleFrom = new(.5f, .5f);
        [Tooltip("启用后按 ScaleCurve 求值（时间轴 0..1 对应 0..Duration），可做过冲弹跳入场。")]
        public bool UseScaleCurve;
        public AnimationCurve ScaleCurve = DefaultActionCurve();
        [Tooltip("透明度按进度平方变化（与 DamageNumbersPro 一致）。")]
        public bool SquaredAlpha = true;
        public override string DisplayName => "入场";

        public override float LayoutScaleReserve
        {
            get
            {
                if (!Enabled || !AnimateScale) return 1f;
                float peak = Mathf.Max(1f, Mathf.Max(ScaleFrom.x, ScaleFrom.y));
                if (UseScaleCurve && ScaleCurve != null && ScaleCurve.length > 0)
                {
                    for (int i = 0; i < ScaleCurve.length; i++)
                        peak = Mathf.Max(peak, ScaleCurve[i].value);
                    for (int s = 1; s < 8; s++)
                        peak = Mathf.Max(peak, ScaleCurve.Evaluate(s / 8f));
                }
                return peak;
            }
        }

        public static AnimationCurve DefaultActionCurve() => new(
            new Keyframe(0f, .68f, 0f, 2.6f),
            new Keyframe(.35f, 1.06f, 0f, 0f),
            new Keyframe(1f, 1f, 0f, 0f));

        public static AnimationCurve DefaultCriticalCurve() => new(
            new Keyframe(0f, .45f, 0f, 4.6f),
            new Keyframe(.38f, 1.16f, 0f, 0f),
            new Keyframe(.77f, 1.02f, -.25f, -.15f),
            new Keyframe(1f, 1f, 0f, 0f));

        public static AnimationCurve DefaultCriticalSlamCurve() => new(
            new Keyframe(0f, .40f, 0f, 5.2f),
            new Keyframe(.34f, 1.22f, 0f, 0f),
            new Keyframe(.72f, 1.02f, -.3f, -.15f),
            new Keyframe(1f, 1f, 0f, 0f));

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float alphaDur = AlphaDuration > 0f ? AlphaDuration : Duration;
            float alphaT = alphaDur > 0f ? Mathf.Clamp01(context.Age / alphaDur) : 1f;
            if (alphaT < 1f) pose.Alpha *= SquaredAlpha ? alphaT * alphaT : alphaT;
            if (!AnimateScale) return;

            float scaleT = Duration > 0f ? Mathf.Clamp01(context.Age / Duration) : 1f;
            if (scaleT >= 1f) return;
            if (UseScaleCurve && ScaleCurve != null)
            {
                float s = Mathf.Max(.01f, ScaleCurve.Evaluate(scaleT));
                pose.Scale *= s;
            }
            else
            {
                pose.Scale *= Vector2.LerpUnclamped(ScaleFrom, Vector2.one, scaleT);
            }
        }
    }

    [Serializable]
    public sealed class FloatingTextFadeOut : FloatingTextModule
    {
        [Min(0f)] public float Duration = .2f;
        public Vector2 ScaleTo = new(.6f, 1.4f);
        [Tooltip("退场抖动的局部偏移（随显示缩放）。")]
        public Vector2 ShakeOffset = new(0f, -1f);
        public float ShakeFrequency = 2f;
        [Tooltip("启用后用 ScaleCurve / AlphaCurve 控制退场（时间轴 0..1 对应退场开始到结束）。")]
        public bool UseCurves;
        public AnimationCurve ScaleCurve = new(new Keyframe(0f, 1f), new Keyframe(1f, .86f));
        public AnimationCurve AlphaCurve = new(new Keyframe(0f, 1f, 0f, -.5f), new Keyframe(1f, 0f, -2.5f, 0f));
        public bool SquaredAlpha = true;
        [Tooltip("使用 1 - t² 干脆退场曲线（非曲线模式生效，避免与提前退场双重衰减）。")]
        public bool SmoothQuadraticAlpha;
        public override string DisplayName => "退场";
        public override float LeaveDuration => Enabled ? Mathf.Max(0f, Duration) : 0f;

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            if (context.LeaveAge < 0f) return;
            float progress = Duration > 0f ? Mathf.Clamp01(context.LeaveAge / Duration) : 1f;
            float fade = 1f - progress;
            float inverse = fade - 1f;
            if (ShakeOffset != Vector2.zero && ShakeFrequency != 0f)
                pose.LocalOffset += ShakeOffset * (Mathf.Sin(inverse * ShakeFrequency) * inverse);
            if (UseCurves)
            {
                if (ScaleCurve != null) pose.Scale *= Mathf.Max(.01f, ScaleCurve.Evaluate(progress));
                float a = AlphaCurve != null ? Mathf.Clamp01(AlphaCurve.Evaluate(progress)) : fade;
                pose.Alpha *= SquaredAlpha ? a * a : a;
            }
            else
            {
                pose.Scale *= Vector2.LerpUnclamped(ScaleTo, Vector2.one, fade);
                float a = SmoothQuadraticAlpha ? (1f - progress * progress) : (SquaredAlpha ? fade * fade : fade);
                pose.Alpha *= Mathf.Clamp01(a);
            }
        }
    }

    /// <summary>
    /// Anisotropic squash-and-stretch elastic punch on spawn plus clean merge pulse.
    /// Non-focus displays soften overshoot smoothly under crowd density so heroes lead visually.
    /// </summary>
    [Serializable]
    public sealed class FloatingTextImpact : FloatingTextModule
    {
        [Min(0f)] public float Duration = .12f;
        public AnimationCurve ScaleX = DefaultCriticalX();
        public AnimationCurve ScaleY = DefaultCriticalY();
        [Range(0f, 1f), Tooltip("高密背景数字（非主击）的过冲缩放倍率；主击永远保持 100%。")]
        public float CrowdOvershootScale = .50f;
        [Min(0f), Tooltip("合并涨数脉冲时长（秒）；0 表示关闭脉冲。出生弹性期间不叠乘脉冲。")]
        public float PulseDuration = .08f;
        public float PulseAmplitudeX = .045f;
        public float PulseAmplitudeY = .11f;
        [Min(0f), Tooltip("合并脉冲最短触发间隔（秒），防止高频 DoT 抖屏。")]
        public float MinPulseInterval = .12f;
        public override string DisplayName => "冲击弹性";

        public override float LayoutScaleReserveX =>
            Enabled ? PeakOf(ScaleX) * (1f + Mathf.Max(0f, PulseAmplitudeX)) : 1f;
        public override float LayoutScaleReserveY =>
            Enabled ? PeakOf(ScaleY) * (1f + Mathf.Max(0f, PulseAmplitudeY)) : 1f;
        public override float LayoutScaleReserve => Mathf.Max(LayoutScaleReserveX, LayoutScaleReserveY);

        private static float PeakOf(AnimationCurve curve)
        {
            float peak = 1f;
            if (curve == null || curve.length == 0) return peak;
            for (int i = 0; i < curve.length; i++) peak = Mathf.Max(peak, curve[i].value);
            for (int s = 1; s < 8; s++) peak = Mathf.Max(peak, curve.Evaluate(s / 8f));
            return peak;
        }

        private static AnimationCurve FlatCurve(params (float t, float v)[] keys)
        {
            var kf = new Keyframe[keys.Length];
            for (int i = 0; i < keys.Length; i++) kf[i] = new Keyframe(keys[i].t, keys[i].v, 0f, 0f);
            return new AnimationCurve(kf);
        }

        public static AnimationCurve DefaultNormalX() => FlatCurve((0f, .86f), (24f / 90f, 1.05f), (58f / 90f, 1.03f), (1f, 1f));
        public static AnimationCurve DefaultNormalY() => FlatCurve((0f, .76f), (24f / 90f, 1.15f), (58f / 90f, .97f), (1f, 1f));
        public static AnimationCurve DefaultCriticalX() => FlatCurve((0f, .90f), (32f / 115f, 1.09f), (74f / 115f, 1.04f), (1f, 1f));
        public static AnimationCurve DefaultCriticalY() => FlatCurve((0f, .72f), (32f / 115f, 1.25f), (74f / 115f, .95f), (1f, 1f));
        public static AnimationCurve DefaultPopupX() => FlatCurve((0f, .92f), (55f / 100f, 1.02f), (1f, 1f));
        public static AnimationCurve DefaultPopupY() => FlatCurve((0f, .92f), (55f / 100f, 1.02f), (1f, 1f));

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float overshootFactor = context.IsFocus ? 1f : Mathf.Lerp(1f, CrowdOvershootScale, context.Crowd01);
            if (Duration > 0f && context.Age < Duration)
            {
                float t = Mathf.Clamp01(context.Age / Duration);
                float sx = ScaleX != null ? ScaleX.Evaluate(t) : 1f;
                float sy = ScaleY != null ? ScaleY.Evaluate(t) : 1f;
                sx = 1f + (sx - 1f) * overshootFactor;
                sy = 1f + (sy - 1f) * overshootFactor;
                pose.Scale.x *= Mathf.Max(.05f, sx);
                pose.Scale.y *= Mathf.Max(.05f, sy);
                return; // Suppress merge pulse during birth impact so overshoots never stack.
            }
            if (PulseDuration > 0f && context.PulseAge >= 0f && context.PulseAge < PulseDuration &&
                context.LeaveAge < 0f && context.RetireAge < 0f)
            {
                float rem = 1f - context.PulseAge / PulseDuration;
                float q = rem * rem * overshootFactor;
                pose.Scale.x *= 1f + PulseAmplitudeX * q;
                pose.Scale.y *= 1f + PulseAmplitudeY * q;
            }
        }
    }

    /// <summary>
    /// Brief partial white impact flash on spawn and merge pulse. Preserves element hue, gradient, alpha and sprite icons,
    /// and softens automatically on crowd background hits.
    /// </summary>
    [Serializable]
    public sealed class FloatingTextImpactTint : FloatingTextModule
    {
        [Range(0f, 1f)] public float SpawnWhite = .32f;
        [Min(0f)] public float HoldSeconds = .024f;
        [Min(0f)] public float DecaySeconds = .065f;
        [Range(0f, 1f)] public float PulseWhite = .16f;
        [Min(0f)] public float PulseDuration = .042f;
        [Range(0f, 1f), Tooltip("高密背景数字（非主击）的白闪倍率；主击保持 100%。")]
        public float CrowdFlashScale = .20f;
        public override string DisplayName => "受击白闪";

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float spawnW = 0f;
            if (SpawnWhite > 0f && context.Age >= 0f && context.Age < DecaySeconds)
            {
                if (context.Age <= HoldSeconds) spawnW = SpawnWhite;
                else
                {
                    float span = Mathf.Max(1e-4f, DecaySeconds - HoldSeconds);
                    float u = 1f - Mathf.Clamp01((context.Age - HoldSeconds) / span);
                    spawnW = SpawnWhite * u;
                }
            }
            float pulseW = 0f;
            if (PulseWhite > 0f && PulseDuration > 0f && context.PulseAge >= 0f && context.PulseAge < PulseDuration)
                pulseW = PulseWhite * (1f - context.PulseAge / PulseDuration);
            float w = Mathf.Max(spawnW, pulseW);
            if (w <= 0f) return;
            float factor = context.IsFocus ? 1f : Mathf.Lerp(1f, CrowdFlashScale, context.Crowd01);
            pose.White01 = Mathf.Clamp01(Mathf.Max(pose.White01, w * factor));
        }
    }

    /// <summary>
    /// Depth-layered readability plateau: stays full crisp size/alpha during prime read time (refreshed on merges),
    /// then smoothly recedes in scale and alpha so fresh hits pop in front without darkening vivid colors.
    /// </summary>
    [Serializable]
    public sealed class FloatingTextDepth : FloatingTextModule
    {
        [Min(0f), Tooltip("完整阅读保鲜时长（秒），期间不缩小不降透明。")]
        public float HoldSeconds = .24f;
        [Min(0f), Tooltip("纵深平滑过渡终点（秒）。")]
        public float EndSeconds = .48f;
        [Range(.5f, 1f)] public float EndScale = .94f;
        [Range(.2f, 1f)] public float EndAlpha = .84f;
        [Range(.2f, 1f), Tooltip("满密度背景数字的纵深终点透明度。")]
        public float CrowdEndAlpha = .66f;
        public override string DisplayName => "纵深与层次";

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float readAge = context.ReadableAge > 0f ? Mathf.Min(context.Age, context.ReadableAge) : context.Age;
            if (readAge <= HoldSeconds || EndSeconds <= HoldSeconds) return;
            float u = Mathf.Clamp01((readAge - HoldSeconds) / (EndSeconds - HoldSeconds));
            float s = u * u * (3f - 2f * u);
            pose.Scale *= Mathf.Lerp(1f, EndScale, s);
            float targetAlpha = context.IsFocus ? EndAlpha : Mathf.Lerp(EndAlpha, CrowdEndAlpha, context.Crowd01);
            pose.Alpha *= Mathf.Lerp(1f, targetAlpha, s);
        }
    }

    /// <summary>
    /// Eases toward a deterministic target offset. With <see cref="UseAlternatingSide"/> enabled, horizontal spray
    /// follows a continuous fountain curve x(t) = side * A * (init + (1 - init) * (1 - exp(-xSpeed * t))) using the
    /// fixed birth side from the pipeline so displays never swap sides mid-flight.
    /// </summary>
    [Serializable]
    public sealed class FloatingTextRise : FloatingTextModule
    {
        public Vector2 MinOffset = new(-.4f, 2f);
        public Vector2 MaxOffset = new(.4f, 3f);
        [Min(0f)] public float Speed = 5f;
        [Tooltip("离散步长（秒）。>0 时按 DamageNumbersPro 的逐步插值换算衰减速度；0 为连续指数缓动。")]
        [Min(0f)] public float StepSeconds = 1f / 60f;
        [Tooltip("启用喷泉模式：MinOffset.x..MaxOffset.x 作为单侧半径，乘以出生时固定的左右方向。")]
        public bool UseAlternatingSide;
        [Range(0f, 1f), Tooltip("喷泉模式出生即具备的横向偏置比例（0.45 防止刚出生就聚在中心）。")]
        public float InitialHorizontalFraction = .45f;
        [Min(0f), Tooltip("喷泉模式横向展开速度（1/秒）。")]
        public float HorizontalSpeed = 12f;
        [Tooltip("启用 2D 出生点分散（暴击连发时围绕受击区错落定砸，不叠在同一点也不排成竖列）。")]
        public bool UseScatterOrigin;
        [Tooltip("使用 R2 二维低差异序列替代固定 6 槽循环，连续暴击永不回落到旧槽位。")]
        public bool UseLowDiscrepancyScatter;
        [Range(.1f, 1f), Tooltip("主暴击出生散射缩紧倍率，保持主击紧贴目标正上方。")]
        public float FocusScatterMultiplier = .35f;
        public Vector2 ScatterRadius = new(.75f, .62f);
        [Tooltip("启用发射-停驻-消散三段节奏：LaunchDuration 内三次缓出到位，随后稳定悬停，退场再轻抬 LeaveRiseY。")]
        public bool UseLaunchHang;
        [Min(0f)] public float LaunchDuration = .14f;
        public float LeaveRiseY = .14f;
        [Tooltip("出生时的固定初始偏移（世界单位；用于让暴击与世界提示错开血条区域）。")]
        public Vector2 InitialOffset;
        public override string DisplayName => "上飘";

        private static readonly Vector2[] CenterScatterSlots =
        {
            new(0f, .05f), new(-.85f, .68f), new(.85f, .55f),
            new(-.30f, 1.15f), new(.55f, 1.05f), new(-1.05f, .25f),
        };

        // Near screen edges, wide 7-digit criticals would otherwise clamp onto the same X border; stagger diagonally inward.
        private static readonly Vector2[] EdgeScatterSlots =
        {
            new(1.00f, .08f), new(1.80f, .68f), new(1.25f, 1.25f),
            new(2.05f, .22f), new(1.08f, .78f), new(1.75f, 1.32f),
        };

        private static float Frac(float x) => x - Mathf.Floor(x);

        private static float Seed01(ulong seed)
        {
            ulong x = seed + 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (x & 0xFFFFFFUL) / 16777216f;
        }

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            pose.WorldOffset += InitialOffset;
            if (UseScatterOrigin)
            {
                if (UseLowDiscrepancyScatter)
                {
                    float sx = Seed01(context.GroupSeed);
                    float sy = Seed01(context.GroupSeed ^ 0xA24BAED4963EE407UL);
                    int ord = Math.Abs(context.GroupOrdinal);
                    float u = Frac(sx + ord * .754877666f);
                    float v = Frac(sy + ord * .569840296f);
                    float focusScale = context.IsFocus ? Mathf.Clamp(FocusScatterMultiplier, .1f, 1f) : 1f;
                    float ox = context.EdgeBias != 0
                        ? context.EdgeBias * (.35f + u * .95f) * ScatterRadius.x * focusScale
                        : (2f * u - 1f) * ScatterRadius.x * focusScale;
                    float oy = v * ScatterRadius.y * (context.IsFocus ? Mathf.Lerp(focusScale, 1f, .35f) : 1f);
                    pose.WorldOffset += new Vector2(ox, oy);
                }
                else
                {
                    int idx = Math.Abs(context.GroupOrdinal) % CenterScatterSlots.Length;
                    if (context.EdgeBias != 0)
                    {
                        var slot = EdgeScatterSlots[idx];
                        pose.WorldOffset += new Vector2(context.EdgeBias * slot.x * ScatterRadius.x, slot.y * ScatterRadius.y);
                    }
                    else
                    {
                        var slot = CenterScatterSlots[idx];
                        pose.WorldOffset += new Vector2(slot.x * ScatterRadius.x, slot.y * ScatterRadius.y);
                    }
                }
            }

            float yTarget = Mathf.Lerp(MinOffset.y, MaxOffset.y, context.Random1);
            if (UseLaunchHang)
            {
                float u = LaunchDuration > 0f ? Mathf.Clamp01(context.Age / LaunchDuration) : 1f;
                float inv = 1f - u;
                float launch = 1f - inv * inv * inv;
                float side = context.EdgeBias != 0
                    ? context.EdgeBias
                    : (context.HitDirection != 0 ? context.HitDirection : (context.SideSign < 0 ? -1f : 1f));
                float xDist = UseAlternatingSide
                    ? side * Mathf.Lerp(Mathf.Abs(MinOffset.x), Mathf.Abs(MaxOffset.x), context.Random0)
                    : Mathf.Lerp(MinOffset.x, MaxOffset.x, context.Random0);
                float leaveLift = 0f;
                if (LeaveRiseY != 0f && context.LeaveAge >= 0f && context.LeaveDuration > 0f)
                    leaveLift = LeaveRiseY * Mathf.Clamp01(context.LeaveAge / context.LeaveDuration);
                pose.WorldOffset += new Vector2(xDist * launch, yTarget * launch + leaveLift);
                return;
            }
            if (UseAlternatingSide)
            {
                float side = context.EdgeBias != 0 ? context.EdgeBias : (context.SideSign < 0 ? -1f : 1f);
                float radius = Mathf.Lerp(Mathf.Abs(MinOffset.x), Mathf.Abs(MaxOffset.x), context.Random0);
                float xEase = HorizontalSpeed > 0f ? 1f - Mathf.Exp(-HorizontalSpeed * Mathf.Max(0f, context.Age)) : 1f;
                float xFrac = InitialHorizontalFraction + (1f - InitialHorizontalFraction) * xEase;
                pose.WorldOffset += new Vector2(side * radius * xFrac, yTarget * Progress(context.Age));
                return;
            }
            float xTarget = Mathf.Lerp(MinOffset.x, MaxOffset.x, context.Random0);
            pose.WorldOffset += new Vector2(xTarget, yTarget) * Progress(context.Age);
        }

        public float Progress(float age)
        {
            if (age <= 0f || Speed <= 0f) return 0f;
            float rate = Speed;
            if (StepSeconds > 0f)
            {
                float step = Mathf.Min(1f, Speed * StepSeconds);
                if (step >= 1f) return 1f;
                rate = -Mathf.Log(1f - step) / StepSeconds;
            }
            return 1f - Mathf.Exp(-rate * age);
        }
    }

    /// <summary>
    /// Closed-form parabolic velocity with per-axis linear drag and gravity (dv/dt = a - k*v). Pure function of Age,
    /// so Inspector timeline scrubbing is exact and zero per-frame physics state is needed. Multi-lane fanning avoids
    /// consecutive clumping and automatically deflects inward near screen edges.
    /// </summary>
    [Serializable]
    public sealed class FloatingTextVelocity : FloatingTextModule
    {
        public Vector2 MinVelocity = new(1.6f, 4.6f);
        public Vector2 MaxVelocity = new(3.4f, 6.6f);
        [Min(0f)] public Vector2 Drag = new(1.45f, .30f);
        public float Gravity = 22.0f;
        public bool UseAlternatingSide = true;
        [Tooltip("启用 8 槽低差异扇面弹道：连续命中自动错开仰角、速度与初始 2D 偏置，贴屏幕边缘自动向内展开。")]
        public bool UseFanLanes = true;
        [Tooltip("沿出生方向附加的初始横向偏置（世界单位，UseFanLanes 关闭时生效）。")]
        public float InitialHorizontalOffset = .35f;
        [Tooltip("扇面模式的初始 2D 散射半径（世界单位）。")]
        public Vector2 SpawnScatter = new(.35f, .22f);
        [Min(.5f), Tooltip("贴边向内扇形展开时的横向伸展倍率。")]
        public float InwardEdgeBoost = 1.20f;
        [Tooltip("抛物线最低纵向世界偏移限制（<-100 表示不限制，防止超长累计数字落入地面）。")]
        public float MinWorldY = -.15f;
        public override string DisplayName => "抛物线速度";

        // Permuted 8-lane fan so consecutive hits never share the same arc angle or apex height.
        private static readonly float[] LaneX = { .92f, .52f, .34f, 1.00f, .72f, .78f, .22f, .44f };
        private static readonly float[] LaneY = { .28f, .76f, .94f, .18f, .52f, .46f, 1.00f, .84f };
        private static readonly float[] LaneOffX = { .90f, .50f, .35f, 1.00f, .70f, .75f, .25f, .45f };
        private static readonly float[] LaneOffY = { .18f, .72f, .90f, .10f, .45f, .52f, 1.00f, .80f };

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float t = Mathf.Max(0f, context.Age);
            float vx, vy, x0, y0;
            if (UseFanLanes)
            {
                int lane = Math.Abs(context.GroupOrdinal) & 7;
                float side = context.EdgeBias != 0
                    ? context.EdgeBias
                    : (UseAlternatingSide ? (context.SideSign < 0 ? -1f : 1f) : ((lane & 1) == 0 ? 1f : -1f));
                float jitterX = Mathf.Lerp(.88f, 1.12f, context.Random0);
                float jitterY = Mathf.Lerp(.90f, 1.10f, context.Random1);
                float minX = Mathf.Abs(MinVelocity.x), maxX = Mathf.Abs(MaxVelocity.x);
                float speedX = context.EdgeBias != 0
                    ? Mathf.Lerp(minX * .35f, maxX * InwardEdgeBoost, LaneX[lane]) * jitterX
                    : Mathf.Lerp(minX, maxX, LaneX[lane]) * jitterX;
                vx = side * speedX;
                vy = Mathf.Lerp(MinVelocity.y, MaxVelocity.y, LaneY[lane]) * jitterY;
                x0 = side * SpawnScatter.x * LaneOffX[lane];
                y0 = SpawnScatter.y * LaneOffY[lane];
            }
            else
            {
                float side = context.EdgeBias != 0 ? context.EdgeBias : (context.SideSign < 0 ? -1f : 1f);
                vx = UseAlternatingSide
                    ? side * Mathf.Lerp(Mathf.Abs(MinVelocity.x), Mathf.Abs(MaxVelocity.x), context.Random0)
                    : Mathf.Lerp(MinVelocity.x, MaxVelocity.x, context.Random0);
                vy = Mathf.Lerp(MinVelocity.y, MaxVelocity.y, context.Random1);
                x0 = UseAlternatingSide ? side * InitialHorizontalOffset : 0f;
                y0 = 0f;
            }
            float dx = x0 + Integrate(vx, 0f, Mathf.Max(0f, Drag.x), t);
            float dy = y0 + Integrate(vy, -Gravity, Mathf.Max(0f, Drag.y), t);
            if (MinWorldY > -100f && dy < MinWorldY) dy = MinWorldY;
            pose.WorldOffset += new Vector2(dx, dy);
        }

        public static float Integrate(float v0, float a, float k, float t)
        {
            if (t <= 0f) return 0f;
            float kt = k * t;
            if (Mathf.Abs(kt) < 1e-4f)
                return v0 * t * (1f - .5f * kt + kt * kt / 6f) + .5f * a * t * t * (1f - kt / 3f);
            float f = (1f - Mathf.Exp(-kt)) / k;
            return v0 * f + a * (t - f) / k;
        }
    }

    /// <summary>Impact tilt with fast snap-back to 0° for effortless reading, plus optional continuous spin.</summary>
    [Serializable]
    public sealed class FloatingTextRotation : FloatingTextModule
    {
        public float MinAngle = .6f;
        public float MaxAngle = 1.2f;
        [Tooltip("启用后朝喷出方向轻微倾倒（右喷微右倾，左喷微左倾）。")]
        public bool UseAlternatingSide = true;
        [Min(0f), Tooltip("回正到 0° 的时间（秒）；0 表示保持初始倾角不回正。")]
        public float ReturnDuration = .09f;
        [Tooltip("可选持续角速度（度/秒）；普通战斗数字建议保持 0。")]
        public float ContinuousSpeed;
        public override string DisplayName => "倾角与旋转";

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float magnitude = Mathf.Lerp(MinAngle, MaxAngle, context.Random0);
            float side = context.EdgeBias != 0 ? context.EdgeBias : (context.SideSign < 0 ? -1f : 1f);
            // Negative Z tilts clockwise (leaning right when spraying right).
            float startAngle = UseAlternatingSide ? -side * magnitude : magnitude;
            float angle;
            if (ReturnDuration > 0f)
            {
                float u = Mathf.Clamp01(context.Age / ReturnDuration);
                float remain = 1f - u;
                angle = startAngle * remain * remain;
            }
            else
            {
                angle = startAngle;
            }
            if (ContinuousSpeed != 0f)
                angle += ContinuousSpeed * (UseAlternatingSide ? -side : 1f) * context.Age;
            pose.RotationDegrees += angle;
        }
    }

    [Serializable]
    public sealed class FloatingTextShake : FloatingTextModule
    {
        public Vector2 Offset = new(.005f, .005f);
        public float Frequency = 50f;
        [Min(0f), Tooltip("抖动衰减时长（秒）；0 表示持续抖动，>0 时在入场瞬间爆发后迅速回稳（适合暴击定砸）。")]
        public float DecayDuration;
        public override string DisplayName => "冲击与抖动";

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            float weight = 1f;
            if (DecayDuration > 0f)
            {
                if (context.Age >= DecayDuration) return;
                float remain = 1f - Mathf.Clamp01(context.Age / DecayDuration);
                weight = remain * remain;
            }
            pose.WorldOffset += Offset * (Mathf.Sin(Frequency * context.Age) * weight);
        }
    }

    [Serializable]
    public sealed class FloatingTextScaleOverTime : FloatingTextModule
    {
        public AnimationCurve Curve = new(new Keyframe(0f, 1f, 0f, 0f), new Keyframe(1f, .7f, 0f, 0f));
        public override string DisplayName => "随时间缩放";

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            if (Curve == null || context.TotalDuration <= 0f) return;
            pose.Scale *= Curve.Evaluate(context.Age / context.TotalDuration);
        }
    }

    /// <summary>Scales displays by their current numeric value (linear or logarithmic), optionally focus-only, capped by MaxScale.</summary>
    [Serializable]
    public sealed class FloatingTextScaleByNumber : FloatingTextModule
    {
        public double FromValue = 100d;
        public double ToValue = 1_000_000d;
        [Min(.1f)] public float FromScale = 1f;
        [Min(.1f)] public float ToScale = 1.3f;
        [Min(.1f)] public float MaxScale = 1.5f;
        [Tooltip("启用对数映射（适合 4K ~ 180 万跨数量级数值平滑分级）。")]
        public bool Logarithmic;
        [Tooltip("仅对主击（Hero Focus）生效，高密次级背景数字不额外放大。")]
        public bool FocusOnly;
        public override string DisplayName => "按数值缩放";
        public override float LayoutScaleReserve =>
            Enabled ? Mathf.Max(1f, Mathf.Min(MaxScale, Mathf.Max(FromScale, ToScale))) : 1f;

        public float EvaluateScale(double value, bool isFocus)
        {
            if (!Enabled || (FocusOnly && !isFocus)) return 1f;
            float t;
            if (Logarithmic)
            {
                double lo = Math.Max(1e-6d, FromValue);
                double hi = Math.Max(lo * 1.001d, ToValue);
                double v = Math.Max(lo, Math.Abs(value));
                t = (float)Math.Clamp(Math.Log(v / lo) / Math.Log(hi / lo), 0d, 1d);
            }
            else
            {
                double span = ToValue - FromValue;
                t = span > 1e-6d ? (float)Math.Clamp((Math.Abs(value) - FromValue) / span, 0d, 1d) : 0f;
            }
            return Mathf.Max(.05f, Mathf.Min(MaxScale, Mathf.Lerp(FromScale, ToScale, t)));
        }

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose) =>
            pose.Scale *= EvaluateScale(context.Value, context.IsFocus);
    }

    /// <summary>Maps numeric value onto a colour gradient at geometry build time (never overrides explicit request colour).</summary>
    [Serializable]
    public sealed class FloatingTextColorByNumber : FloatingTextModule
    {
        public double FromValue = 100d;
        public double ToValue = 1_000_000d;
        public Gradient Gradient = DefaultGradient();
        public override string DisplayName => "按数值变色";

        public Color EvaluateColor(double value)
        {
            if (Gradient == null) return Color.white;
            double span = ToValue - FromValue;
            float t = span > 1e-6d ? (float)Math.Clamp((Math.Abs(value) - FromValue) / span, 0d, 1d) : 0f;
            return Gradient.Evaluate(t);
        }

        private static Gradient DefaultGradient()
        {
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(1f, .78f, .25f), .6f), new GradientColorKey(new Color(1f, .3f, .2f), 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose) { }
    }

    [Serializable]
    public sealed class FloatingTextPulse : FloatingTextModule
    {
        [Min(0f)] public float Duration = .12f;
        public float Amplitude = .1f;
        public override string DisplayName => "涨数脉冲";
        public override float LayoutScaleReserve => Enabled ? 1f + Mathf.Max(0f, Amplitude) : 1f;

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            if (context.PulseAge < 0f || context.LeaveAge >= 0f || Duration <= 0f || context.PulseAge >= Duration) return;
            float remaining = 1f - context.PulseAge / Duration;
            pose.Scale *= 1f + Amplitude * remaining * remaining;
        }
    }

    /// <summary>Early exit used when layout makes room (DNP "Destruction").</summary>
    [Serializable]
    public sealed class FloatingTextRetire : FloatingTextModule
    {
        [Min(0f)] public float Duration = .12f;
        public AnimationCurve Scale = new(new Keyframe(0f, 1f, 0f, 0f), new Keyframe(1f, .7f, 0f, 0f));
        public AnimationCurve Alpha = new(new Keyframe(0f, 1f, 0f, 0f), new Keyframe(1f, 0f, 0f, 0f));
        public bool SquaredAlpha = true;
        public override string DisplayName => "提前退场";
        public override float RetireDuration => Enabled ? Mathf.Max(0f, Duration) : 0f;

        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose)
        {
            if (context.RetireAge < 0f) return;
            float t = Duration > 0f ? Mathf.Clamp01(context.RetireAge / Duration) : 1f;
            if (Scale != null) pose.Scale *= Scale.Evaluate(t);
            if (Alpha != null)
            {
                float a = Mathf.Max(0f, Alpha.Evaluate(t));
                pose.Alpha *= SquaredAlpha ? a * a : a;
            }
        }
    }

    /// <summary>Rich-text prefix/suffix (for example a TMP sprite icon) composed before geometry is built.</summary>
    [Serializable]
    public sealed class FloatingTextAffix : FloatingTextModule
    {
        [TextArea(1, 3)] public string Prefix = string.Empty;
        [TextArea(1, 3)] public string Suffix = string.Empty;
        public override string DisplayName => "附加文字";
        public override void Evaluate(in FloatingTextModuleContext context, ref FloatingTextPose pose) { }
    }
}
