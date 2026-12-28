using UnityEngine;
using ZeroEngine.Utils;

namespace ZeroEngine.Tweening
{
    /// <summary>
    /// Stateless curve evaluator for <see cref="ZeroEase"/> and damped punch oscillations.
    /// Zero allocations and safe for both runtime and deterministic EditMode tests.
    /// </summary>
    public static class ZeroEaseEvaluator
    {
        private const float Pi = Mathf.PI;
        private const float HalfPi = Mathf.PI * 0.5f;
        private const float BackC1 = 1.70158f;
        private const float BackC2 = BackC1 * 1.525f;
        private const float BackC3 = BackC1 + 1f;
        private const float ElasticC4 = (2f * Mathf.PI) / 3f;
        private const float ElasticC5 = (2f * Mathf.PI) / 4.5f;

        public static float Evaluate(ZeroEase ease, float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f)
            {
                return ease == ZeroEase.Flash || ease == ZeroEase.InFlash || ease == ZeroEase.OutFlash || ease == ZeroEase.InOutFlash
                    ? 0f
                    : 1f;
            }

            switch (ease)
            {
                case ZeroEase.Linear: return t;

                case ZeroEase.InSine: return 1f - Mathf.Cos(t * HalfPi);
                case ZeroEase.OutSine: return Mathf.Sin(t * HalfPi);
                case ZeroEase.InOutSine: return -0.5f * (Mathf.Cos(Pi * t) - 1f);

                case ZeroEase.InQuad: return t * t;
                case ZeroEase.OutQuad: return 1f - (1f - t) * (1f - t);
                case ZeroEase.InOutQuad: return t < 0.5f ? 2f * t * t : 1f - Mathf.Pow(-2f * t + 2f, 2f) * 0.5f;

                case ZeroEase.InCubic: return t * t * t;
                case ZeroEase.OutCubic: return 1f - Mathf.Pow(1f - t, 3f);
                case ZeroEase.InOutCubic: return t < 0.5f ? 4f * t * t * t : 1f - Mathf.Pow(-2f * t + 2f, 3f) * 0.5f;

                case ZeroEase.InQuart: return t * t * t * t;
                case ZeroEase.OutQuart: return 1f - Mathf.Pow(1f - t, 4f);
                case ZeroEase.InOutQuart: return t < 0.5f ? 8f * t * t * t * t : 1f - Mathf.Pow(-2f * t + 2f, 4f) * 0.5f;

                case ZeroEase.InQuint: return t * t * t * t * t;
                case ZeroEase.OutQuint: return 1f - Mathf.Pow(1f - t, 5f);
                case ZeroEase.InOutQuint: return t < 0.5f ? 16f * t * t * t * t * t : 1f - Mathf.Pow(-2f * t + 2f, 5f) * 0.5f;

                case ZeroEase.InExpo: return Mathf.Pow(2f, 10f * t - 10f);
                case ZeroEase.OutExpo: return 1f - Mathf.Pow(2f, -10f * t);
                case ZeroEase.InOutExpo:
                    return t < 0.5f
                        ? Mathf.Pow(2f, 20f * t - 10f) * 0.5f
                        : (2f - Mathf.Pow(2f, -20f * t + 10f)) * 0.5f;

                case ZeroEase.InCirc: return 1f - Mathf.Sqrt(1f - t * t);
                case ZeroEase.OutCirc: return Mathf.Sqrt(1f - (t - 1f) * (t - 1f));
                case ZeroEase.InOutCirc:
                    return t < 0.5f
                        ? (1f - Mathf.Sqrt(1f - Mathf.Pow(2f * t, 2f))) * 0.5f
                        : (Mathf.Sqrt(1f - Mathf.Pow(-2f * t + 2f, 2f)) + 1f) * 0.5f;

                case ZeroEase.InElastic:
                    return -Mathf.Pow(2f, 10f * t - 10f) * Mathf.Sin((t * 10f - 10.75f) * ElasticC4);
                case ZeroEase.OutElastic:
                    return Mathf.Pow(2f, -10f * t) * Mathf.Sin((t * 10f - 0.75f) * ElasticC4) + 1f;
                case ZeroEase.InOutElastic:
                    return t < 0.5f
                        ? -(Mathf.Pow(2f, 20f * t - 10f) * Mathf.Sin((20f * t - 11.125f) * ElasticC5)) * 0.5f
                        : (Mathf.Pow(2f, -20f * t + 10f) * Mathf.Sin((20f * t - 11.125f) * ElasticC5)) * 0.5f + 1f;

                case ZeroEase.InBack: return BackC3 * t * t * t - BackC1 * t * t;
                case ZeroEase.OutBack: return 1f + BackC3 * Mathf.Pow(t - 1f, 3f) + BackC1 * Mathf.Pow(t - 1f, 2f);
                case ZeroEase.InOutBack:
                    return t < 0.5f
                        ? (Mathf.Pow(2f * t, 2f) * ((BackC2 + 1f) * 2f * t - BackC2)) * 0.5f
                        : (Mathf.Pow(2f * t - 2f, 2f) * ((BackC2 + 1f) * (t * 2f - 2f) + BackC2) + 2f) * 0.5f;

                case ZeroEase.InBounce: return 1f - EvaluateOutBounce(1f - t);
                case ZeroEase.OutBounce: return EvaluateOutBounce(t);
                case ZeroEase.InOutBounce:
                    return t < 0.5f
                        ? (1f - EvaluateOutBounce(1f - 2f * t)) * 0.5f
                        : (1f + EvaluateOutBounce(2f * t - 1f)) * 0.5f;

                case ZeroEase.Flash: return EvaluateFlash(t, 0);
                case ZeroEase.InFlash: return EvaluateFlash(t, 1);
                case ZeroEase.OutFlash: return EvaluateFlash(t, -1);
                case ZeroEase.InOutFlash: return EvaluateFlash(t, 2);

                default: return t;
            }
        }

        /// <summary>
        /// Evaluates a damped spring punch factor in [-elasticity, 1].
        /// Guaranteed to be 0 at t &lt;= 0 and t &gt;= 1.
        /// </summary>
        public static float EvaluatePunch(float t, int vibrato, float elasticity)
        {
            if (t <= 0f || t >= 1f) return 0f;
            int waves = Mathf.Max(1, vibrato);
            float e = Mathf.Clamp01(elasticity);
            float decay = 1f - t;
            float wave = Mathf.Sin(t * Pi * waves);
            float signed = wave < 0f ? wave * e : wave;
            return signed * decay;
        }

        private static float EvaluateOutBounce(float t)
        {
            const float n1 = 7.5625f;
            const float d1 = 2.75f;
            if (t < 1f / d1) return n1 * t * t;
            if (t < 2f / d1)
            {
                t -= 1.5f / d1;
                return n1 * t * t + 0.75f;
            }
            if (t < 2.5f / d1)
            {
                t -= 2.25f / d1;
                return n1 * t * t + 0.9375f;
            }
            t -= 2.625f / d1;
            return n1 * t * t + 0.984375f;
        }

        private static float EvaluateFlash(float t, int mode)
        {
            float triangle = t < 0.5f ? t * 2f : (1f - t) * 2f;
            switch (mode)
            {
                case 1: return triangle * triangle;
                case -1: return 1f - (1f - triangle) * (1f - triangle);
                case 2: return triangle < 0.5f ? 2f * triangle * triangle : 1f - Mathf.Pow(-2f * triangle + 2f, 2f) * 0.5f;
                default: return triangle;
            }
        }
    }
}
