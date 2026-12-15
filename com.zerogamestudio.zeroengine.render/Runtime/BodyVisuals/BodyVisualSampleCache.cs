using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Main-thread, session-owned async sampler. Pump once per game frame. Pending work is bounded,
    /// visible sprites can overtake speculative requests, and clearing cannot publish a stale result.
    /// </summary>
    public sealed class BodyVisualSampleCache : IDisposable
    {
        private readonly Dictionary<Sprite, (BodyVisualSample[] samples, LinkedListNode<Sprite> node)> completed = new();
        private readonly LinkedList<Sprite> lru = new();
        private readonly Dictionary<Sprite, LinkedListNode<Sprite>> queued = new();
        private readonly LinkedList<Sprite> queue = new();
        private readonly List<(Sprite sprite, Task<BodyVisualSample[]> task)> running = new();
        private readonly int capacity, maxInFlight, maxSamples;
        private CancellationTokenSource cancellation = new();
        private int lastFrame = -1;
        public int Count => completed.Count;
        public int SampleCount { get; private set; }
        public int PendingCount => queued.Count + running.Count;
        public int Failures { get; private set; }

        public BodyVisualSampleCache(int capacity = 256, int maxInFlight = 3, int maxSamples = 262144)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (maxInFlight < 1 || maxInFlight > 8) throw new ArgumentOutOfRangeException(nameof(maxInFlight));
            if (maxSamples < 1) throw new ArgumentOutOfRangeException(nameof(maxSamples));
            this.capacity = capacity;
            this.maxInFlight = maxInFlight;
            this.maxSamples = maxSamples;
        }

        public bool TryGetValue(Sprite sprite, out BodyVisualSample[] result)
        {
            result = null;
            if (!sprite || !completed.TryGetValue(sprite, out var entry)) return false;
            Touch(entry.node);
            result = entry.samples;
            return true;
        }

        private void Touch(LinkedListNode<Sprite> node)
        {
            if (node != lru.First) { lru.Remove(node); lru.AddFirst(node); }
        }

        public void Request(Sprite sprite, bool visible = false)
        {
            CheckAlive();
            if (!sprite) return;
            if (completed.TryGetValue(sprite, out var entry))
            {
                if (visible) Touch(entry.node);
                return;
            }
            foreach (var item in running)
                if (item.sprite == sprite) return;
            if (queued.TryGetValue(sprite, out var node))
            {
                if (visible && node != queue.First) { queue.Remove(node); queue.AddFirst(node); }
                return;
            }
            if (queued.Count >= capacity)
            {
                if (!visible) return;
                queued.Remove(queue.Last.Value);
                queue.RemoveLast();
            }
            queued.Add(sprite, visible ? queue.AddFirst(sprite) : queue.AddLast(sprite));
        }

        /// <summary>Collect finished jobs and dispatch at most one new read for this frame.</summary>
        public void Pump(int frame)
        {
            CheckAlive();
            if (lastFrame == frame) return;
            lastFrame = frame;
            for (int i = running.Count - 1; i >= 0; i--)
            {
                var item = running[i];
                if (!item.task.IsCompleted) continue;
                running.RemoveAt(i);
                if (item.task.IsFaulted)
                {
                    var error = item.task.Exception.GetBaseException();
                    Fail(item.sprite, error);
                }
                else if (!item.task.IsCanceled && item.sprite)
                    Remember(item.sprite, item.task.GetAwaiter().GetResult());
            }

            if (running.Count >= maxInFlight || queue.Count == 0) return;
            while (queue.Count > 0)
            {
                var sprite = queue.First.Value;
                queue.RemoveFirst();
                queued.Remove(sprite);
                if (!sprite) continue;
                try { running.Add((sprite, BodyVisualSampler.ReadSpriteAsync(sprite, cancellation.Token))); }
                catch (Exception error) { Fail(sprite, error); }
                break;
            }
        }

        private void Remember(Sprite sprite, BodyVisualSample[] samples)
        {
            if (samples.Length > maxSamples) samples = Array.Empty<BodyVisualSample>();
            while (completed.Count >= capacity || SampleCount + samples.Length > maxSamples)
            {
                var oldest = lru.Last.Value;
                lru.RemoveLast();
                SampleCount -= completed[oldest].samples.Length;
                completed.Remove(oldest);
            }
            completed.Add(sprite, (samples, lru.AddFirst(sprite)));
            SampleCount += samples.Length;
        }

        private void Fail(Sprite sprite, Exception error)
        {
            Failures++;
            if (!sprite) return;
            Remember(sprite, Array.Empty<BodyVisualSample>());
            Debug.LogWarning($"[BodyVisualSampleCache] {sprite.name}: {error.Message}", sprite);
        }

        private void CheckAlive()
        {
            if (cancellation == null) throw new ObjectDisposedException(nameof(BodyVisualSampleCache));
        }

        public void Clear()
        {
            CheckAlive();
            Reset();
            cancellation = new CancellationTokenSource();
        }

        private void Reset()
        {
            cancellation.Cancel();
            cancellation.Dispose();
            cancellation = null;
            foreach (var item in running)
                _ = item.task.ContinueWith(t => { _ = t.Exception; },
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            running.Clear();
            queue.Clear();
            queued.Clear();
            lru.Clear();
            completed.Clear();
            lastFrame = -1;
            SampleCount = Failures = 0;
        }

        public void Dispose()
        {
            if (cancellation != null) Reset();
        }
    }
}
