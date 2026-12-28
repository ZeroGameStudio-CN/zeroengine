using System;

namespace ZeroEngine.World.Presentation
{
    /// <summary>按观测点与矩形包围盒的最近水平距离判断显示。保留带避免镜头在边缘抖动时反复开关。</summary>
    public readonly struct SceneVisibilityBand
    {
        private readonly float _enterSquared;
        private readonly float _leaveSquared;

        public SceneVisibilityBand(float enter, float leave)
        {
            if (!float.IsFinite(enter) || enter <= 0) throw new ArgumentOutOfRangeException(nameof(enter));
            if (!float.IsFinite(leave) || leave < enter) throw new ArgumentOutOfRangeException(nameof(leave));
            _enterSquared = enter * enter;
            _leaveSquared = leave * leave;
        }

        public bool Visible(float dx, float dz, float extentX, float extentZ, bool wasVisible)
        {
            if (extentX < 0 || extentZ < 0) throw new ArgumentException("Negative bounds.");
            float x = Math.Max(0, Math.Abs(dx) - extentX);
            float z = Math.Max(0, Math.Abs(dz) - extentZ);
            return x * x + z * z <= (wasVisible ? _leaveSquared : _enterSquared);
        }
    }
}
