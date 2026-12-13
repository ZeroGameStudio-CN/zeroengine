using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Pan an impact by its extent. Repeated hits on one point do not widen the sound.</summary>
    public readonly struct FeedbackAudioPan
    {
        public readonly float Main, Detail, Weight, Width;

        internal FeedbackAudioPan(float left, float right)
        {
            float center = (left + right) * .5f;
            Width = (right - left) * .5f;
            Main = center * .46f;
            Weight = center * .10f;
            float side = Math.Max(-1, Math.Min(1, center * 4));
            Detail = center * .58f + side * Width * .46f;
        }
    }
}
