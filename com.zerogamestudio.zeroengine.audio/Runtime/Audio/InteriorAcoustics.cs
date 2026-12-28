using System;
using UnityEngine;

namespace ZeroEngine.Audio
{
    /// <summary>
    /// 沿门廊计算室外直达声、檐下传声、屋内活动和低通频率。
    /// 深度以门槛为零，朝室内为正。地点和天气变化都不需要重启音源。
    /// </summary>
    public sealed class InteriorAcoustics
    {
        public float Shelter { get; private set; }
        public float Opening { get; private set; }
        public float Exterior => (1f - .933f * Shelter) * (1f - .42f * Shelter) + .211f * Opening;
        public float ThroughRoof => Mathf.Sqrt(Shelter) * (1f - .278f * Opening);
        public float Interior => Mathf.SmoothStep(0f, 1f, Shelter);
        public float Cutoff => 20500f * Mathf.Pow(.061f, Mathf.Clamp01(Shelter - .31f * Opening));

        public void Advance(float depth, float lateral, float door, float deltaTime)
        {
            if (!float.IsFinite(depth) || !float.IsFinite(lateral) || !float.IsFinite(door))
                throw new ArgumentException("Non-finite doorway sample.");
            if (!float.IsFinite(deltaTime) || deltaTime < 0f) throw new ArgumentOutOfRangeException(nameof(deltaTime));
            float aperture = Mathf.Clamp01(door);
            float across = Mathf.Abs(lateral);
            float cover = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-1.31f, 1.77f, depth));
            float through = aperture * (1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.54f, 4.23f, depth)))
                * (1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.65f, 2.18f, across)));
            if (depth < 0) cover *= 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1.07f, 2.11f, across));
            float factor = 1f - Mathf.Exp(-10.15f * deltaTime);
            Shelter = Mathf.Lerp(Shelter, cover, factor);
            Opening = Mathf.Min(Shelter, Mathf.Lerp(Opening, cover * through, factor));
        }
    }
}
