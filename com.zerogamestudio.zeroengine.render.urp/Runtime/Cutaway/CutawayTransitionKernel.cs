using System;

namespace ZeroEngine.Render.Urp.Cutaway
{
    public enum CutawayTransitionStyle
    {
        Linear = 0,
        CubicEaseOut = 1,
        SineEaseInOut = 2
    }

    /// <summary>
    /// Allocation-free transition state. Retargeting always starts from the current value, so a
    /// mid-transition reversal cannot introduce an endpoint or material-pipeline jump.
    /// </summary>
    public sealed class CutawayTransitionKernel
    {
        private float _startVisibility;
        private float _elapsed;
        private float _duration;
        private CutawayTransitionStyle _style;

        public CutawayTransitionKernel(float initialVisibility = 1f)
        {
            ValidateVisibility(initialVisibility, nameof(initialVisibility));
            CurrentVisibility = initialVisibility;
            TargetVisibility = initialVisibility;
            _startVisibility = initialVisibility;
        }

        public float CurrentVisibility { get; private set; }
        public float TargetVisibility { get; private set; }
        public bool IsTransitioning { get; private set; }

        public void Retarget(
            float targetVisibility,
            float duration,
            CutawayTransitionStyle style)
        {
            ValidateVisibility(targetVisibility, nameof(targetVisibility));
            ValidateDuration(duration);
            if (!Enum.IsDefined(typeof(CutawayTransitionStyle), style))
            {
                throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown cutaway easing style.");
            }

            _startVisibility = CurrentVisibility;
            TargetVisibility = targetVisibility;
            _elapsed = 0f;
            _duration = duration;
            _style = style;
            IsTransitioning = !CurrentVisibility.Equals(TargetVisibility);
            if (!IsTransitioning || duration <= 0f)
            {
                CurrentVisibility = TargetVisibility;
                IsTransitioning = false;
            }
        }

        public float Advance(float deltaTime)
        {
            if (!float.IsFinite(deltaTime) || deltaTime < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(deltaTime),
                    deltaTime,
                    "Transition delta time must be finite and non-negative.");
            }

            if (!IsTransitioning || deltaTime <= 0f)
            {
                return CurrentVisibility;
            }

            _elapsed = Math.Min(_duration, _elapsed + deltaTime);
            var normalized = _duration <= 0f ? 1f : _elapsed / _duration;
            var eased = Evaluate(_style, normalized);
            CurrentVisibility = Lerp(_startVisibility, TargetVisibility, eased);
            if (_elapsed >= _duration)
            {
                CurrentVisibility = TargetVisibility;
                IsTransitioning = false;
            }

            return CurrentVisibility;
        }

        public void Reset(float visibility)
        {
            ValidateVisibility(visibility, nameof(visibility));
            _startVisibility = visibility;
            CurrentVisibility = visibility;
            TargetVisibility = visibility;
            _elapsed = 0f;
            _duration = 0f;
            IsTransitioning = false;
        }

        internal static float Evaluate(CutawayTransitionStyle style, float normalized)
        {
            var time = Math.Max(0f, Math.Min(1f, normalized));
            return style switch
            {
                CutawayTransitionStyle.Linear => time,
                CutawayTransitionStyle.CubicEaseOut => 1f - Cube(1f - time),
                CutawayTransitionStyle.SineEaseInOut =>
                    (float)(-(Math.Cos(Math.PI * time) - 1d) * 0.5d),
                _ => throw new ArgumentOutOfRangeException(nameof(style), style, null)
            };
        }

        private static float Lerp(float from, float to, float time)
        {
            return from + (to - from) * time;
        }

        private static float Cube(float value)
        {
            return value * value * value;
        }

        private static void ValidateVisibility(float visibility, string parameterName)
        {
            if (!float.IsFinite(visibility) || visibility < 0f || visibility > 1f)
            {
                throw new ArgumentOutOfRangeException(
                    parameterName,
                    visibility,
                    "Visibility must be finite and between zero and one.");
            }
        }

        private static void ValidateDuration(float duration)
        {
            if (!float.IsFinite(duration) || duration < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(duration),
                    duration,
                    "Transition duration must be finite and non-negative.");
            }
        }
    }
}
