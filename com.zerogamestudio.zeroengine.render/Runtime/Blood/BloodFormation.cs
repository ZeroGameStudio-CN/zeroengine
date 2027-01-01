using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Caller-clocked droplet formation, surface coating and dispersal. Construct one instance per
    /// set of borrowed resources. Dispose it at the owning session's end, on the Unity thread.
    /// The caller owns the source sprite, its visibility, native timing and palette policy.
    /// </summary>
    public sealed partial class BloodFormation : IDisposable
    {
        private static readonly int Fade = Shader.PropertyToID("_Fade");
        private readonly HashSet<IDisposable> active = new();
        private readonly HashSet<SurfaceCache> caches = new();
        private readonly Stack<Scatter.ParticleBatch> idle = new();
        private readonly Dictionary<Sprite, NearestGrid> nearestLookups = new();
        private int nearestLookupStamp;
        private readonly Func<Color, Color> remap;
        private readonly int idleLimit;
        private bool disposed;
        private readonly Shader bodyShader;
        private readonly Texture flowTexture, mistTexture;
        private readonly Color bloodDark, bloodLight;
        private readonly float opacity, wetHighlight, edgeShade;
        public float ReadyPhase { get; }
        public int IdleBatchCount => idle.Count;
        public int ActiveEffectCount => active.Count;
        public int CreatedBatches { get; private set; }
        public int CreatedMeshes { get; private set; }
        public int CreatedSurfaces { get; private set; }

        /// <summary>Shader modes: 0 for cells, 2 for droplets, 3 for strands. Textures are borrowed.</summary>
        public BloodFormation(Shader shader, Texture flow, Texture mist, Color dark, Color light,
            Func<Color, Color> remap = null, float opacity = 1f, float wetHighlight = .42f,
            float edgeShade = .22f, float readyPhase = 1f, int maxIdleBatches = 8)
        {
            if (!shader || !shader.isSupported) throw new ArgumentException("A supported formation shader is required.", nameof(shader));
            if (!float.IsFinite(readyPhase) || readyPhase <= 0 || readyPhase > 1)
                throw new ArgumentOutOfRangeException(nameof(readyPhase));
            if (maxIdleBatches < 0 || maxIdleBatches > 64) throw new ArgumentOutOfRangeException(nameof(maxIdleBatches));
            bodyShader = shader;
            flowTexture = flow;
            mistTexture = mist;
            bloodDark = dark;
            bloodLight = light;
            this.remap = remap;
            this.opacity = Unit(opacity, nameof(opacity));
            this.wetHighlight = Unit(wetHighlight, nameof(wetHighlight));
            this.edgeShade = Unit(edgeShade, nameof(edgeShade));
            ReadyPhase = readyPhase;
            idleLimit = maxIdleBatches;
        }

        private static float Unit(float value, string name) =>
            value >= 0 && value <= 1 ? value : throw new ArgumentOutOfRangeException(name);

        private Color Map(Color color) => remap == null ? color : remap(color);

        public static bool Supports(Pose pose) => pose != null && FormationSurface.Supports(pose);

        /// <summary>Keep a cache for one independently displayed layer. Clear it on rebinding.</summary>
        public SurfaceCache CreateCache()
        {
            CheckAlive();
            var result = new SurfaceCache(this);
            caches.Add(result);
            return result;
        }

        public Arrival Gather(Pose pose, BodyVisualSample[] samples, uint serial, float started, Vector3 origin,
            Profile profile, SurfaceCache cache, Outline outline, float seconds, bool compact = false)
        {
            CheckPose(pose, samples);
            if (cache == null || !caches.Contains(cache)) throw new ArgumentException("Cache is not owned by this session.", nameof(cache));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (!float.IsFinite(seconds) || seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
            profile.Validate();
            var effect = new Arrival(this, pose, samples, serial, started, origin, profile, cache, outline, seconds, compact);
            active.Add(effect);
            return effect;
        }

        /// <summary>Detached droplets use world coordinates and outlive the source renderer.</summary>
        public Scatter Disperse(Pose pose, BodyVisualSample[] samples, uint seed, float started, Vector3 origin,
            bool compact = false)
        {
            CheckPose(pose, samples);
            var effect = new Scatter(this, pose, samples, !compact, true, seed, started, origin, compact, gatherOnly: false);
            active.Add(effect);
            return effect;
        }

        /// <summary>Standalone incoming droplets without a coating surface, e.g. compact projectiles.</summary>
        public Scatter GatherDrops(Pose pose, BodyVisualSample[] samples, uint seed, float started, Vector3 origin,
            Outline outline, float directionalFlow = 0, float incomingEmphasis = 0, bool followEmitter = false,
            bool compact = true)
        {
            CheckPose(pose, samples);
            float flow = Unit(directionalFlow, nameof(directionalFlow));
            float emphasis = Unit(incomingEmphasis, nameof(incomingEmphasis));
            var effect = new Scatter(this, pose, samples, !compact, true, seed, started, origin, compact, gatherOnly: true);
            effect.SetGatherFlow(flow, emphasis, origin, outline, followEmitter);
            active.Add(effect);
            return effect;
        }

        private void CheckAlive()
        {
            if (disposed) throw new ObjectDisposedException(nameof(BloodFormation));
        }

        private void CheckPose(Pose pose, BodyVisualSample[] samples)
        {
            CheckAlive();
            if (pose == null || !pose.sprite) throw new ArgumentException("A valid sprite pose is required.", nameof(pose));
            if (samples == null || samples.Length == 0) throw new ArgumentException("A nonempty contour is required.", nameof(samples));
        }

        private Scatter.ParticleBatch TakeBatch()
        {
            while (idle.Count != 0)
            {
                var item = idle.Pop();
                if (item.Root && item.Beads && item.Spray && item.Strands && item.Drops && item.Lines &&
                    item.Quad && item.Drops.shader == bodyShader) return item;
                item.Release();
            }
            return NewBatch();
        }

        private Scatter.ParticleBatch NewBatch()
        {
            CreatedBatches++;
            return new Scatter.ParticleBatch(this);
        }

        private void ReturnBatch(Scatter.ParticleBatch batch)
        {
            batch.Park();
            if (!disposed && batch.Root && idle.Count < idleLimit) idle.Push(batch);
            else batch.Release();
        }

        public void ClearPool()
        {
            while (idle.Count > 0) idle.Pop().Release();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ClearWarmup();
            foreach (var effect in new List<IDisposable>(active)) effect.Dispose();
            foreach (var cache in new List<SurfaceCache>(caches)) cache.Dispose();
            nearestLookups.Clear();
            ClearPool();
        }

        private const int NearestGridSize = 16;
        private const int MaxNearestLookups = 64;

        private sealed class NearestGrid
        {
            public readonly Vector3[] Cells;
            public int LastUsed;
            public NearestGrid(Vector3[] cells, int lastUsed) { Cells = cells; LastUsed = lastUsed; }
        }

        internal Vector3[] GetNearestLookup(Sprite sprite, BodyVisualSample[] samples)
        {
            int stamp = ++nearestLookupStamp;
            if (nearestLookups.TryGetValue(sprite, out var cached))
            {
                cached.LastUsed = stamp;
                return cached.Cells;
            }
            var cells = BuildNearestLookup(sprite.bounds, samples);
            if (nearestLookups.Count >= MaxNearestLookups)
            {
                Sprite oldest = null;
                int oldestStamp = int.MaxValue;
                foreach (var pair in nearestLookups)
                {
                    if (pair.Value.LastUsed < oldestStamp)
                    {
                        oldestStamp = pair.Value.LastUsed;
                        oldest = pair.Key;
                    }
                }
                if (oldest != null) nearestLookups.Remove(oldest);
            }
            nearestLookups.Add(sprite, new NearestGrid(cells, stamp));
            return cells;
        }

        internal void ForgetNearestLookup(Sprite sprite)
        {
            if (sprite != null) nearestLookups.Remove(sprite);
        }

        private static Vector3[] BuildNearestLookup(Bounds bounds, BodyVisualSample[] samples)
        {
            const int totalCells = NearestGridSize * NearestGridSize;
            var cells = new Vector3[totalCells];
            Span<float> bestDistSq = stackalloc float[totalCells];
            Span<int> occupied = stackalloc int[totalCells];
            for (int i = 0; i < totalCells; i++) bestDistSq[i] = float.PositiveInfinity;

            float minX = bounds.min.x, minY = bounds.min.y;
            float sizeX = bounds.size.x, sizeY = bounds.size.y;
            float invSizeX = sizeX > 1e-5f ? 1f / sizeX : 0f;
            float invSizeY = sizeY > 1e-5f ? 1f / sizeY : 0f;
            const float maxIndex = NearestGridSize - 1;
            const float invMaxIndex = 1f / maxIndex;

            int sampleCount = samples.Length;
            int step = sampleCount > 512 ? Mathf.Max(1, sampleCount / 512) : 1;
            for (int i = 0; i < sampleCount; i += step)
            {
                var p = samples[i].point;
                float u = Mathf.Clamp01((p.x - minX) * invSizeX);
                float v = Mathf.Clamp01((p.y - minY) * invSizeY);
                int gx = Mathf.Clamp((int)(u * maxIndex + .5f), 0, NearestGridSize - 1);
                int gy = Mathf.Clamp((int)(v * maxIndex + .5f), 0, NearestGridSize - 1);
                float cx = minX + sizeX * (gx * invMaxIndex);
                float cy = minY + sizeY * (gy * invMaxIndex);
                float dx = p.x - cx, dy = p.y - cy;
                float dSq = dx * dx + dy * dy + p.z * p.z;
                int idx = gy * NearestGridSize + gx;
                if (dSq < bestDistSq[idx])
                {
                    bestDistSq[idx] = dSq;
                    cells[idx] = p;
                }
            }

            int occCount = 0;
            for (int i = 0; i < totalCells; i++)
                if (!float.IsPositiveInfinity(bestDistSq[i])) occupied[occCount++] = i;

            if (occCount == 0)
            {
                var fallback = samples[0].point;
                for (int i = 0; i < totalCells; i++) cells[i] = fallback;
                return cells;
            }

            for (int gy = 0; gy < NearestGridSize; gy++)
            {
                float cy = minY + sizeY * (gy * invMaxIndex);
                int row = gy * NearestGridSize;
                for (int gx = 0; gx < NearestGridSize; gx++)
                {
                    int idx = row + gx;
                    if (!float.IsPositiveInfinity(bestDistSq[idx])) continue;
                    float cx = minX + sizeX * (gx * invMaxIndex);
                    float best = float.PositiveInfinity;
                    Vector3 closest = cells[occupied[0]];
                    for (int o = 0; o < occCount; o++)
                    {
                        var p = cells[occupied[o]];
                        float dx = p.x - cx, dy = p.y - cy;
                        float dSq = dx * dx + dy * dy + p.z * p.z;
                        if (dSq < best) { best = dSq; closest = p; }
                    }
                    cells[idx] = closest;
                }
            }
            return cells;
        }

        private static void DestroyOwned(UnityEngine.Object value) => BloodVisualResources.DestroyOwned(value);
    }
}
