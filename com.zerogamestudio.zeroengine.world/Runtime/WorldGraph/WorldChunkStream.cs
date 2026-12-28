using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.World.WorldGraph
{
    /// <summary>
    /// 单一路径上的流式窗口。Read 返回托管数据，后台读取不得接触场景。
    /// Stage 和 Release 仅在调用方的 Tick/Dispose 内运行，允许渐进式上传。
    /// </summary>
    public sealed class WorldChunkStream<T> : IDisposable where T : class
    {
        public interface IHost
        {
            Task<T> Read(int index, CancellationToken token);
            bool Stage(int index, T data, int step);
            void Release(int index);
        }

        private sealed class Slot
        {
            public CancellationTokenSource Stop;
            public Task<T> Source;
            public bool Ready;
            public int Step;
        }

        private readonly Slot[] _slots;
        private readonly float[] _edges;
        private readonly WorldChunkWindow _window;
        private readonly IHost _host;
        private readonly int _concurrency;
        private bool _disposed;

        public WorldChunkStream(float[] edges, WorldChunkWindow window, IHost host, int concurrency = 2)
        {
            if (edges == null || edges.Length < 2) throw new ArgumentException(nameof(edges));
            if (concurrency < 1) throw new ArgumentOutOfRangeException(nameof(concurrency));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _edges = (float[])edges.Clone();
            _slots = new Slot[edges.Length - 1];
            for (int i = 0; i < _slots.Length; i++)
                WorldChunkWindow.Distance(0, _edges[i], _edges[i + 1]);
            _window = window;
            _concurrency = concurrency;
        }

        public int Pending { get; private set; }
        public int Resident { get; private set; }
        public int Loaded { get; private set; }
        public int Unloaded { get; private set; }
        public int Peak { get; private set; }
        public bool Ready(int index) => _slots[index]?.Ready == true;

        public bool CanEnter(float at)
        {
            if (!float.IsFinite(at)) return false;
            if (at < _edges[0] || at > _edges[_slots.Length]) return true;
            int i = Array.BinarySearch(_edges, at);
            if (i < 0) i = ~i - 1;
            return Ready(Math.Min(_slots.Length - 1, i));
        }

        public void Tick(float at)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WorldChunkStream<T>));
            if (!float.IsFinite(at)) throw new ArgumentOutOfRangeException(nameof(at));
            for (int i = 0; i < _slots.Length; i++)
                if (_slots[i] != null && !_window.Contains(at, _edges[i], _edges[i + 1], true)) Drop(i);
            while (Pending < _concurrency)
            {
                int next = Nearest(at, false);
                if (next < 0) break;
                var slot = new Slot { Stop = new CancellationTokenSource() };
                try
                {
                    slot.Source = _host.Read(next, slot.Stop.Token) ?? throw new InvalidOperationException("Null read.");
                    _slots[next] = slot;
                    Pending++;
                }
                catch
                {
                    slot.Stop.Dispose();
                    throw;
                }
            }
            // 每帧最多提交一片。绝不在主线程阻塞等待读取。
            int index = Nearest(at, true);
            if (index < 0) return;
            var live = _slots[index];
            try
            {
                T data = live.Source.GetAwaiter().GetResult() ?? throw new InvalidOperationException("Empty chunk.");
                if (!_host.Stage(index, data, live.Step++)) return;
                live.Ready = true;
                live.Source = null;
                live.Stop.Dispose();
                live.Stop = null;
                Pending--;
                Loaded++;
                Resident++;
                Peak = Math.Max(Peak, Resident);
            }
            catch
            {
                Drop(index);
                throw;
            }
        }

        private int Nearest(float at, bool completed)
        {
            float best = float.PositiveInfinity;
            int result = -1;
            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (completed ? slot?.Source?.IsCompleted != true : slot != null) continue;
                float d = WorldChunkWindow.Distance(at, _edges[i], _edges[i + 1]);
                if (d >= best || (!completed && d > _window.Prefetch)) continue;
                result = i;
                best = d;
            }
            return result;
        }

        private void Drop(int index)
        {
            var slot = _slots[index];
            if (slot == null) return;
            _slots[index] = null;
            if (slot.Ready)
            {
                Resident--;
                Unloaded++;
            }
            else
            {
                Pending--;
                slot.Stop.Cancel();
                // 弃用读请求只观察结果，绝不把旧数据提交给新一轮同名区块。
                slot.Source.ContinueWith((t, state) =>
                {
                    if (t.IsFaulted) _ = t.Exception;
                    ((CancellationTokenSource)state).Dispose();
                }, slot.Stop, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            if (slot.Ready || slot.Step > 0) _host.Release(index);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _slots.Length; i++) Drop(i);
        }
    }
}
