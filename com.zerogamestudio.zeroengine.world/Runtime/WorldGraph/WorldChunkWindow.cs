using System;

namespace ZeroEngine.World.WorldGraph
{
    /// <summary>沿路径投影后的分块驻留。近圈提前申请，越过远圈才释放。边界和距离使用同一单位。</summary>
    public readonly struct WorldChunkWindow
    {
        public readonly float Prefetch;
        public readonly float Retain;

        public WorldChunkWindow(float prefetch, float retain)
        {
            if (!float.IsFinite(prefetch) || prefetch < 0) throw new ArgumentOutOfRangeException(nameof(prefetch));
            if (!float.IsFinite(retain) || retain < prefetch) throw new ArgumentOutOfRangeException(nameof(retain));
            Prefetch = prefetch;
            Retain = retain;
        }

        public static float Distance(float at, float from, float to)
        {
            if (!float.IsFinite(at)) throw new ArgumentOutOfRangeException(nameof(at));
            if (!float.IsFinite(from) || !float.IsFinite(to) || from >= to)
                throw new ArgumentException("Invalid chunk span.");
            return Math.Max(0f, Math.Max(from - at, at - to));
        }

        public bool Contains(float at, float from, float to, bool requested)
            => Distance(at, from, to) <= (requested ? Retain : Prefetch);
    }
}
