using System;

namespace ZeroEngine.World.WorldGraph
{
    /// <summary>由游戏的现有时钟发布单调行程时刻。不开第二个计时器，也不读取 Unity 时间。</summary>
    public sealed class WorldTravelTimeline
    {
        public long Now { get; private set; }
        public event Action<long> Advanced;

        public void Publish(long tick)
        {
            if (tick < Now) throw new ArgumentOutOfRangeException(nameof(tick));
            if (tick == Now) return;
            Now = tick;
            Advanced?.Invoke(tick);
        }
    }
}
