using System;

namespace ZeroEngine.World.WorldGraph
{
    /// <summary>共享坐标系中一条双向的有宽度边界。沿路径的投影为纵向，离中心线的偏差为横向。</summary>
    public readonly struct WorldGate
    {
        public readonly string Before;
        public readonly string After;
        public readonly float At;
        public readonly float HalfWidth;
        public readonly float Margin;

        public WorldGate(string before, string after, float at, float halfWidth, float margin)
        {
            if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after) || before == after)
                throw new ArgumentException("A gate requires two distinct cells.");
            if (!float.IsFinite(at)) throw new ArgumentOutOfRangeException(nameof(at));
            if (!float.IsFinite(halfWidth) || halfWidth <= 0f) throw new ArgumentOutOfRangeException(nameof(halfWidth));
            if (!float.IsFinite(margin) || margin < 0f) throw new ArgumentOutOfRangeException(nameof(margin));
            Before = before;
            After = after;
            At = at;
            HalfWidth = halfWidth;
            Margin = margin;
        }

        public bool TryCross(string source, float along, float lateral, out string target)
        {
            target = source;
            if (!float.IsFinite(along) || !float.IsFinite(lateral) || Math.Abs(lateral) > HalfWidth) return false;
            if (source == Before && along > At + Margin) target = After;
            else if (source == After && along < At - Margin) target = Before;
            return target != source;
        }

        public bool CanHandoff(string source, string target, float along, float lateral, float maximumOvershoot)
            => float.IsFinite(maximumOvershoot) && maximumOvershoot >= 0
                && Math.Abs(along - At) <= Margin + maximumOvershoot
                && TryCross(source, along, lateral, out var next) && next == target;
    }
}
