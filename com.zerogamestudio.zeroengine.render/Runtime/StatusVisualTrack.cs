using System;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>A caller-clocked visual pulse with a variable lead-in, crest, hold and tail.</summary>
    public readonly struct VisualPulseTiming
    {
        public readonly float Delay, Crest, Ebb, End;

        public VisualPulseTiming(float delay, float crest, float ebb, float end)
        {
            if (!(delay >= 0f && delay < crest && crest <= ebb && ebb < end) || !float.IsFinite(end))
                throw new ArgumentException("Expected 0 <= delay < crest <= ebb < end.");
            Delay = delay;
            Crest = crest;
            Ebb = ebb;
            End = end;
        }

        public Vector2 Sample(float age)
        {
            if (age <= Delay || age >= End || !float.IsFinite(age)) return Vector2.zero;
            float rise = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Delay, Crest, age));
            float fade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Ebb, End, age));
            return new Vector2(Mathf.InverseLerp(Delay, End, age), rise * (1f - fade));
        }
    }

    /// <summary>Independent persistent strength and transient accents. Retargeting never replays an accent.</summary>
    public sealed class StatusVisualTrack
    {
        private readonly VisualPulseTiming accentTiming, reliefTiming;
        private float accentAge = float.PositiveInfinity;
        private float reliefAge = float.PositiveInfinity;
        private float velocity;

        public StatusVisualTrack(VisualPulseTiming accent, VisualPulseTiming relief)
        {
            accentTiming = accent;
            reliefTiming = relief;
        }

        public float Strength { get; private set; }
        public float Variation { get; private set; }
        public Vector2 Accent => accentTiming.Sample(accentAge);
        public Vector2 Relief => reliefTiming.Sample(reliefAge);

        public static float Normalize(int count, int maximum) =>
            maximum > 0 ? Mathf.Clamp01((float)count / maximum) : 0f;

        public void Emphasize()
        {
            Variation = Mathf.Repeat(Variation + .618034f, 1f);
            accentAge = 0f;
            reliefAge = float.PositiveInfinity;
        }

        public void Relieve()
        {
            reliefAge = 0f;
            accentAge = float.PositiveInfinity;
        }

        public void Advance(float delta, float target, float smoothTime)
        {
            if (!float.IsFinite(target)) target = 0f;
            if (target <= 0f) accentAge = float.PositiveInfinity;
            if (!float.IsFinite(delta) || delta <= 0f) return;
            accentAge += delta;
            reliefAge += delta;
            if (!float.IsFinite(smoothTime) || smoothTime <= 0f)
            {
                Strength = Mathf.Clamp01(target);
                velocity = 0f;
                return;
            }
            Strength = Mathf.SmoothDamp(Strength, Mathf.Clamp01(target), ref velocity, smoothTime,
                Mathf.Infinity, delta);
        }
    }
}
