using System;

namespace ZeroEngine.World.Presentation
{
    /// <summary>同一门洞的几何采样。由场景提供有符号深度、横向偏移、开度和本帧时长。</summary>
    public sealed class WorldDoorwaySample
    {
        public event Action<float, float, float, float> Sampled;
        public void Publish(float depth, float lateral, float open, float deltaTime)
        {
            if (!float.IsFinite(depth) || !float.IsFinite(lateral) || !float.IsFinite(open)
                || !float.IsFinite(deltaTime) || deltaTime < 0f)
                throw new ArgumentOutOfRangeException(nameof(deltaTime), "Invalid door sample.");
            Sampled?.Invoke(depth, lateral, Math.Clamp(open, 0f, 1f), deltaTime);
        }
    }
}
