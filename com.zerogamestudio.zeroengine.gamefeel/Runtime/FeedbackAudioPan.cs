using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Pan an impact by its extent. Repeated hits on one point do not widen the sound.</summary>
    public readonly struct FeedbackAudioPan
    {
        public readonly float Main, Detail, Weight, Width;

        internal FeedbackAudioPan(float left, float right, float direction = 0)
        {
            float center = (left + right) * .5f;
            Width = (right - left) * .5f;
            // Preserve the full extent. A protected cue may bias opposing contacts
            // toward the matching edge, but cannot invent a hit on the other side.
            if (left < 0 && right > 0)
                center += ((direction < 0 ? left : right) - center) * Math.Abs(direction) * .78f;
            Main = center * .46f;
            Weight = center * .10f;
            float side = Math.Max(-1, Math.Min(1, center * 4));
            Detail = center * .58f + side * Width * .46f;
        }
    }
}
