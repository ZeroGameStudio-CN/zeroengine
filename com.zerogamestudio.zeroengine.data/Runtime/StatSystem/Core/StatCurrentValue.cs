using System;

namespace ZeroEngine.StatSystem.Core
{
    /// <summary>Arithmetic only. Hosts retain their event conditions, order and non-finite diagnostics.</summary>
    public static class StatCurrentValue
    {
        public static float Clamp(float value, float minimum, float maximum)
        {
            if (value < minimum) value = minimum;
            else if (value > maximum) value = maximum;
            return value;
        }

        public static float PreserveRatioCeiling(float maximum, float previousRatio) =>
            (float)Math.Ceiling(maximum * previousRatio);

        /// <summary>
        /// Resolves the ratio to preserve across a maximum-capacity change.
        /// When <paramref name="previousMaximum"/> is non-positive, falls back to
        /// <c>0</c> if <paramref name="initializeZero"/> is true, otherwise <c>1</c>.
        /// </summary>
        public static float ResolveRatioForMaximumChange(
            float previousCurrent,
            float previousMaximum,
            bool initializeZero = false)
        {
            if (float.IsNaN(previousMaximum))
                return float.NaN;
            if (previousMaximum > 0f)
                return previousCurrent / previousMaximum;
            return initializeZero ? 0f : 1f;
        }

        /// <summary>
        /// Preserves the current-to-maximum ratio across a maximum change using ceiling rounding.
        /// Transitions from a non-positive previous maximum to a positive maximum resolve to
        /// <c>0</c> when <paramref name="initializeZero"/> is true, or <paramref name="newMaximum"/> otherwise.
        /// </summary>
        public static float PreserveRatioCeiling(
            float previousCurrent,
            float previousMaximum,
            float newMaximum,
            bool initializeZero = false)
        {
            if (float.IsNaN(newMaximum))
                return float.NaN;
            if (newMaximum <= 0f)
                return 0f;
            if (previousMaximum <= 0f)
                return initializeZero ? 0f : newMaximum;
            return PreserveRatioCeiling(newMaximum, previousCurrent / previousMaximum);
        }

        public static float AdjustLegacyMaximum(float current, float oldMaximum,
            float newMaximum, bool preserveRatio)
        {
            if (preserveRatio && oldMaximum > 0)
            {
                float ratio = current / oldMaximum;
                current = ratio * newMaximum;
            }
            else
            {
                float delta = newMaximum - oldMaximum;
                if (delta > 0) current += delta;
            }
            return Clamp(current, 0, newMaximum);
        }
    }
}
