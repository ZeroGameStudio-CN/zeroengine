using System;
using UnityEngine;
using ZeroEngine.GameFeel;

namespace ZeroEngine.FloatingText
{
    /// <summary>
    /// Allocation-free floating text backend: instance state lives in contiguous arrays, glyph geometry is built
    /// once per content change by a shared TMP generator, and every frame all displays are animated and drawn
    /// through one <see cref="IFloatingTextDrawTarget"/> pass. Sampling and drawing share one exact pose evaluation
    /// (including rotation, overshoot and camera scaling) so rendered glyphs stay inside their sampled bounds.
    /// </summary>
    public sealed class FloatingTextRenderer : IFloatingTextSink<FloatingTextRequest>, IDisposable
    {
        private struct Instance
        {
            public bool Used;
            public uint Generation;
            public FloatingTextRequest Request;
            public int StyleVersion;
            public int SideSign, GroupOrdinal, Priority, EdgeBias, HitDirection, VisibleDamageCount;
            public ulong GroupSeed;
            public bool IsFocus, CompactBackground;
            public float Crowd01, CrowdScale;
            public long CreationOrder;
            public double Spawn, LastMerge, RetireStart, PulseStart, Value;
            public float Random0, Random1;
            public float Lifetime, LeaveDuration, RetireDuration, ReserveX, ReserveY;
            public Vector2 Placement, PlacementTarget;
            public bool HasPlacement, PlacementVisible;
            public uint ContentVersion;
        }

        private Instance[] instances;
        private FloatingTextGeometry[] geometry;
        private int[] free;
        private int[] drawOrder;
        private Color32[] flashColors = new Color32[64];
        private int freeCount, used, highWater;
        private readonly int maxCapacity;
        private readonly FloatingTextGeometryBuilder builder = new();
        private readonly FloatingTextCrowdSettings crowd = new();
        private uint seedCounter = 0x9E3779B9u;
        private long creationCounter;
        private double lastDrawClock = double.NaN;

        public Camera Camera { get; set; }
        public FloatingTextCrowdSettings Crowd => crowd;
        public double ScaledNow { get; private set; }
        public double UnscaledNow { get; private set; }
        public int ActiveCount => used;
        public int Capacity => instances.Length;
        /// <summary>Geometry rebuilds since creation (content changes and style edits).</summary>
        public long GeometryBuilds { get; private set; }
        /// <summary>Geometry rebuilds skipped because the formatted text and colour hash were unchanged.</summary>
        public long GeometryHashSkips => builder.HashSkips;
        /// <summary>Number of internal capacity growth events since creation.</summary>
        public long CapacityGrowths { get; private set; }

        /// <summary>
        /// Pre-allocates slot buffers up to <paramref name="targetCapacity"/> (clamped to max capacity) and
        /// optionally pre-creates <see cref="FloatingTextGeometry"/> holders so burst spawns avoid initial wrapper churn.
        /// </summary>
        public void EnsureCapacity(int targetCapacity, bool prewarmGeometry = true)
        {
            int clamped = Mathf.Clamp(targetCapacity, instances.Length, maxCapacity);
            if (clamped > instances.Length)
            {
                int oldSize = instances.Length;
                Array.Resize(ref instances, clamped);
                Array.Resize(ref geometry, clamped);
                Array.Resize(ref free, clamped);
                Array.Resize(ref drawOrder, clamped);
                for (int i = clamped - 1; i >= oldSize; i--) free[freeCount++] = i;
            }

            if (prewarmGeometry)
            {
                int prewarmLimit = Mathf.Min(clamped, Math.Max(0, targetCapacity));
                for (int i = 0; i < prewarmLimit; i++)
                    geometry[i] ??= new FloatingTextGeometry();
            }
        }

        public FloatingTextRenderer(int initialCapacity = 128, int maxCapacity = 1024)
        {
            initialCapacity = Mathf.Max(1, initialCapacity);
            this.maxCapacity = Mathf.Max(initialCapacity, maxCapacity);
            instances = new Instance[initialCapacity];
            geometry = new FloatingTextGeometry[initialCapacity];
            free = new int[initialCapacity];
            drawOrder = new int[initialCapacity];
            for (int i = initialCapacity - 1; i >= 0; i--) free[freeCount++] = i;
        }

        public void SetClock(double scaledNow, double unscaledNow) { ScaledNow = scaledNow; UnscaledNow = unscaledNow; }

        private double Now(in Instance instance) => instance.Request.Style && instance.Request.Style.UnscaledTime ? UnscaledNow : ScaledNow;

        /// <summary>Convenience overload using default birth hint (useful for standalone tests and previews).</summary>
        public bool TryCreate(in FloatingTextRequest spec, double value, out FloatingTextHandle handle) =>
            TryCreate(spec, value, new FloatingTextSpawnHint(0, 1), out handle);

        public bool TryCreate(in FloatingTextRequest spec, double value, in FloatingTextSpawnHint hint, out FloatingTextHandle handle)
        {
            handle = default;
            var style = spec.Style;
            if (!style) return false;
            if (freeCount == 0 && !Grow()) return false;
            int index = free[--freeCount];
            ref var instance = ref instances[index];
            uint generation = unchecked(instance.Generation + 1u);
            if (generation == 0) generation = 1;
            instance = default;
            instance.Used = true;
            instance.Generation = generation;
            instance.Request = spec;
            instance.SideSign = hint.SideSign < 0 ? -1 : 1;
            instance.GroupOrdinal = hint.GroupOrdinal;
            instance.Priority = hint.Priority;
            instance.IsFocus = hint.IsFocus;
            instance.Crowd01 = hint.Crowd01;
            instance.VisibleDamageCount = hint.VisibleDamageCount;
            instance.HitDirection = hint.HitDirection;
            instance.GroupSeed = hint.GroupSeed;
            instance.CrowdScale = ResolveCrowdScale(hint);
            instance.CompactBackground = ShouldUseCompactBackground(hint.IsFocus, hint.VisibleDamageCount);
            instance.EdgeBias = ComputeEdgeBias(Camera, spec.WorldPosition);
            instance.CreationOrder = ++creationCounter;
            instance.Value = value;
            instance.RetireStart = double.NaN;
            instance.PulseStart = double.NaN;
            instance.Spawn = instance.LastMerge = style.UnscaledTime ? UnscaledNow : ScaledNow;
            uint seed = spec.Seed != 0 ? spec.Seed : (seedCounter = unchecked(seedCounter * 1664525u + 1013904223u));
            instance.Random0 = Hash01(seed);
            instance.Random1 = Hash01(seed ^ 0x68E31DA4u);
            CacheStyle(ref instance);
            if (!Rebuild(index, skipIfUnchanged: false))
            {
                instance.Used = false;
                free[freeCount++] = index;
                return false;
            }
            used++;
            if (index + 1 > highWater) highWater = index + 1;
            handle = new FloatingTextHandle(index, generation);
            return true;
        }

        private static int ComputeEdgeBias(Camera camera, Vector3 worldPosition)
        {
            if (!camera) return 0;
            var rect = camera.pixelRect;
            if (rect.width <= 1f || rect.height <= 1f) return 0;
            var screen = camera.WorldToScreenPoint(worldPosition);
            if (screen.z <= 0f) return 0;
            float margin = Mathf.Min(rect.width * .28f, 260f * (rect.height / 1080f));
            if (screen.x > rect.xMax - margin) return -1;
            if (screen.x < rect.xMin + margin) return 1;
            return 0;
        }

        private bool Grow()
        {
            int size = instances.Length;
            if (size >= maxCapacity) return false;
            int next = Mathf.Min(maxCapacity, size * 2);
            Array.Resize(ref instances, next);
            Array.Resize(ref geometry, next);
            Array.Resize(ref free, next);
            Array.Resize(ref drawOrder, next);
            for (int i = next - 1; i >= size; i--) free[freeCount++] = i;
            CapacityGrowths++;
            return true;
        }

        private float ResolveCrowdScale(in FloatingTextSpawnHint hint)
        {
            if (hint.GroupSeed == 0UL && hint.VisibleDamageCount == 0 && hint.Crowd01 <= 0f) return 1f;
            if (hint.Priority > 0)
            {
                return hint.IsFocus
                    ? crowd.FocusCritScale
                    : Mathf.Lerp(crowd.SecondaryCritScaleNormal, crowd.SecondaryCritScaleCrowd, hint.Crowd01);
            }
            return hint.GroupSeed != 0UL
                ? Mathf.Lerp(crowd.NormalScaleNormal, crowd.NormalScaleCrowd, hint.Crowd01)
                : 1f;
        }

        private bool ShouldUseCompactBackground(bool isFocus, int visibleDamageCount) =>
            !isFocus && crowd.CompactBackgroundThreshold > 0 && visibleDamageCount >= crowd.CompactBackgroundThreshold;

        private static void CacheStyle(ref Instance instance)
        {
            var style = instance.Request.Style;
            instance.StyleVersion = style.Version;
            instance.Lifetime = instance.Request.Lifetime > 0f ? instance.Request.Lifetime : Mathf.Max(0f, style.Lifetime);
            instance.LeaveDuration = style.LeaveDuration;
            instance.RetireDuration = style.RetireDuration;
            instance.ReserveX = style.LayoutScaleReserveX;
            instance.ReserveY = style.LayoutScaleReserveY;
        }

        private bool Rebuild(int index, bool skipIfUnchanged)
        {
            ref var instance = ref instances[index];
            var style = instance.Request.Style;
            var g = geometry[index] ??= new FloatingTextGeometry();
            uint before = g.Version;
            string prefix, suffix;
            if (instance.CompactBackground && crowd.OmitBackgroundCritAffixInCrowd)
            {
                prefix = suffix = null;
            }
            else
            {
                style.GetAffixes(out prefix, out suffix);
            }
            int length = instance.Request.Content == FloatingTextContent.Number
                ? builder.FormatNumber(instance.Value, style, prefix, suffix, instance.CompactBackground, crowd.CompactBackgroundMinValue)
                : builder.FormatText(instance.Request.Text, prefix, suffix);
            bool ok = builder.Build(style, instance.Request, instance.Value, length, g, skipIfUnchanged);
            if (g.Version != before)
            {
                instance.ContentVersion = unchecked(instance.ContentVersion + 1u);
                GeometryBuilds++;
            }
            return ok;
        }

        private bool TryGet(FloatingTextHandle handle, out int index)
        {
            index = handle.Index;
            return handle.IsValid && index < instances.Length && instances[index].Used &&
                   instances[index].Generation == handle.Generation;
        }

        private bool Expired(in Instance instance, double now)
        {
            if (!instance.Request.Style) return true;
            if (!double.IsNaN(instance.RetireStart)) return now - instance.RetireStart >= instance.RetireDuration;
            return now - instance.Spawn >= instance.Lifetime + instance.LeaveDuration;
        }

        public FloatingTextApplyResult TryUpdateNumber(FloatingTextHandle handle, double total, bool pulse)
        {
            if (!TryGet(handle, out int index)) return FloatingTextApplyResult.Expired;
            ref var instance = ref instances[index];
            double now = Now(instance);
            if (Expired(instance, now)) return FloatingTextApplyResult.Expired;
            bool changed = instance.Value != total;
            if (changed)
            {
                instance.Value = total;
                instance.LastMerge = now;
                Rebuild(index, skipIfUnchanged: true);
                // Guarantee the final merged total stays readable even if flushed right before normal expiry.
                float minLife = (float)Math.Max(0d, now - instance.Spawn) + Mathf.Max(0f, instance.Request.Style.MinPostMergeReadableSeconds);
                if (minLife > instance.Lifetime) instance.Lifetime = minLife;
            }
            if (pulse && changed && now - instance.Spawn < instance.Lifetime)
            {
                var impact = instance.Request.Style.GetModule<FloatingTextImpact>();
                double minInterval = impact != null ? impact.MinPulseInterval : 0d;
                if (double.IsNaN(instance.PulseStart) || now - instance.PulseStart >= minInterval)
                    instance.PulseStart = now;
            }
            return FloatingTextApplyResult.Applied;
        }

        public FloatingTextSampleState TrySample(FloatingTextHandle handle, out FloatingTextSample sample)
        {
            sample = default;
            if (!TryGet(handle, out int index)) return FloatingTextSampleState.Expired;
            ref var instance = ref instances[index];
            double now = Now(instance);
            if (Expired(instance, now)) return FloatingTextSampleState.Expired;
            RefreshStyle(index);
            var camera = Camera;
            var g = geometry[index];
            if (!camera || g == null || g.SubMeshCount == 0) return FloatingTextSampleState.Pending;

            EvaluateDisplay(in instance, now, camera, out var context, out var pose, out var natural, out float baseScale);
            Vector3 screen = camera.WorldToScreenPoint(natural);
            if (screen.z <= 0f) return FloatingTextSampleState.Pending;
            Vector3 anchorScreen = camera.WorldToScreenPoint(instance.Request.WorldPosition);
            float ppu = PixelsPerUnit(camera, natural);

            // Reserve covers independent X/Y peak scales, crowd scale and numeric scaling so drawn vertices stay inside sampled bounds.
            float steady = SteadyScale(instance, context);
            float scaleX = Mathf.Max(baseScale * instance.ReserveX * steady, baseScale * Mathf.Abs(pose.Scale.x));
            float scaleY = Mathf.Max(baseScale * instance.ReserveY * steady, baseScale * Mathf.Abs(pose.Scale.y));
            sample.Bounds = ComputeScreenRect(screen, g.Bounds, scaleX, scaleY, pose.RotationDegrees, ppu);
            if (anchorScreen.z > 0f)
            {
                sample.FloorY = anchorScreen.y;
                sample.HasFloor = true;
            }
            sample.ContentVersion = instance.ContentVersion;
            sample.Leaving = context.LeaveAge >= 0f || context.RetireAge >= 0f;
            return FloatingTextSampleState.Ready;
        }

        /// <summary>Computes the exact rotated screen-space AABB around the local bounds centre and half-extents.</summary>
        public static FloatingTextRect ComputeScreenRect(Vector3 screenPivot, Rect localBounds,
            float scaleX, float scaleY, float rotationDegrees, float ppu)
        {
            float rad = rotationDegrees * Mathf.Deg2Rad;
            float cos = Mathf.Cos(rad), sin = Mathf.Sin(rad);
            float lx = localBounds.center.x * scaleX * ppu;
            float ly = localBounds.center.y * scaleY * ppu;
            float cx = screenPivot.x + (lx * cos - ly * sin);
            float cy = screenPivot.y + (lx * sin + ly * cos);
            float w = localBounds.width * .5f * scaleX * ppu;
            float h = localBounds.height * .5f * scaleY * ppu;
            float acos = Mathf.Abs(cos), asin = Mathf.Abs(sin);
            float hw = acos * w + asin * h;
            float hh = asin * w + acos * h;
            return new FloatingTextRect(cx - hw, cy - hh, cx + hw, cy + hh);
        }

        public void ApplyPlacement(FloatingTextHandle handle, in FloatingTextPlacement placement)
        {
            if (!TryGet(handle, out int index)) return;
            ref var instance = ref instances[index];
            instance.PlacementTarget = new Vector2(placement.OffsetX, placement.OffsetY);
            instance.PlacementVisible = placement.Visible;
            if (!instance.HasPlacement || !instance.Request.Style || instance.Request.Style.PlacementSmoothing <= 0f)
            {
                instance.Placement = instance.PlacementTarget;
                instance.HasPlacement = true;
            }
        }

        public void Retire(FloatingTextHandle handle)
        {
            if (!TryGet(handle, out int index)) return;
            ref var instance = ref instances[index];
            if (double.IsNaN(instance.RetireStart)) instance.RetireStart = Now(instance);
        }

        public void Release(FloatingTextHandle handle)
        {
            if (!TryGet(handle, out int index)) return;
            ReleaseAt(index);
        }

        private void ReleaseAt(int index)
        {
            ref var instance = ref instances[index];
            instance.Used = false;
            instance.Request = default;
            geometry[index]?.Clear();
            free[freeCount++] = index;
            used--;
        }

        /// <summary>Releases every display immediately and resets deterministic seeds for reproducible replay/scrub.</summary>
        public void Clear()
        {
            for (int i = 0; i < highWater; i++) if (instances[i].Used) ReleaseAt(i);
            highWater = 0;
            seedCounter = 0x9E3779B9u;
            creationCounter = 0;
            lastDrawClock = double.NaN;
        }

        private void RefreshStyle(int index)
        {
            ref var instance = ref instances[index];
            var style = instance.Request.Style;
            if (!style || instance.StyleVersion == style.Version) return;
            CacheStyle(ref instance);
            Rebuild(index, skipIfUnchanged: false);
        }

        private static void EvaluateDisplay(in Instance instance, double now, Camera camera,
            out FloatingTextModuleContext context, out FloatingTextPose pose, out Vector3 natural, out float baseScale)
        {
            var style = instance.Request.Style;
            context = Context(in instance, now);
            pose = style.Evaluate(context);
            float multiplier = instance.Request.Scale > 0f ? instance.Request.Scale : 1f;
            float camScale = style.ComputeCameraScale(camera, instance.Request.WorldPosition);
            float crowdScale = instance.CrowdScale > 0f ? instance.CrowdScale : 1f;
            baseScale = style.Scale * multiplier * camScale * crowdScale;
            natural = instance.Request.WorldPosition + (Vector3)pose.WorldOffset + (Vector3)(pose.LocalOffset * baseScale);
        }

        private static float SteadyScale(in Instance instance, in FloatingTextModuleContext context)
        {
            var curve = instance.Request.Style.GetModule<FloatingTextScaleOverTime>();
            if (curve?.Curve == null || context.TotalDuration <= 0f) return 1f;
            return Mathf.Max(.01f, curve.Curve.Evaluate(context.Age / context.TotalDuration));
        }

        private static FloatingTextModuleContext Context(in Instance instance, double now)
        {
            float age = (float)Math.Max(0d, now - instance.Spawn);
            float readableAge = (float)Math.Max(0d, now - instance.LastMerge);
            bool retiring = !double.IsNaN(instance.RetireStart) && now >= instance.RetireStart;
            return new FloatingTextModuleContext
            {
                Age = age,
                Lifetime = instance.Lifetime,
                TotalDuration = instance.Lifetime + instance.LeaveDuration,
                LeaveAge = !retiring && age >= instance.Lifetime ? age - instance.Lifetime : -1f,
                LeaveDuration = instance.LeaveDuration,
                RetireAge = retiring ? (float)(now - instance.RetireStart) : -1f,
                PulseAge = !double.IsNaN(instance.PulseStart) && now >= instance.PulseStart
                    ? (float)(now - instance.PulseStart) : -1f,
                Value = instance.Value,
                SideSign = instance.SideSign,
                GroupOrdinal = instance.GroupOrdinal,
                EdgeBias = instance.EdgeBias,
                IsFocus = instance.IsFocus,
                Crowd01 = instance.Crowd01,
                HitDirection = instance.HitDirection,
                GroupSeed = instance.GroupSeed,
                ReadableAge = readableAge,
                Random0 = instance.Random0,
                Random1 = instance.Random1,
            };
        }

        /// <summary>Screen pixels per world unit at <paramref name="position"/>.</summary>
        public static float PixelsPerUnit(Camera camera, Vector3 position)
        {
            if (!camera) return 1f;
            float height = camera.pixelHeight;
            if (camera.orthographic) return height / Mathf.Max(1e-4f, 2f * camera.orthographicSize);
            float depth = Vector3.Dot(position - camera.transform.position, camera.transform.forward);
            return height / Mathf.Max(1e-4f, 2f * Mathf.Max(.01f, depth) * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad));
        }

        /// <summary>Animates and draws every live display in back-to-front painter's order (priority, live, recency).</summary>
        public void Draw(IFloatingTextDrawTarget target)
        {
            if (target == null) return;
            float dt = double.IsNaN(lastDrawClock) ? 0f : (float)Math.Max(0d, UnscaledNow - lastDrawClock);
            lastDrawClock = UnscaledNow;
            var camera = Camera;
            int drawCount = 0;
            for (int index = 0; index < highWater; index++)
            {
                if (instances[index].Used) drawOrder[drawCount++] = index;
            }
            if (drawCount > 1) SortDrawOrder(drawCount);

            for (int k = 0; k < drawCount; k++)
            {
                int index = drawOrder[k];
                ref var instance = ref instances[index];
                var style = instance.Request.Style;
                var g = geometry[index];
                if (!style || g == null || g.SubMeshCount == 0) continue;
                double now = Now(instance);
                if (Expired(instance, now)) continue;
                RefreshStyle(index);
                EvaluateDisplay(in instance, now, camera, out _, out var pose, out var position, out float baseScale);
                if (pose.Alpha <= .0001f) continue;

                if (instance.HasPlacement && instance.Placement != instance.PlacementTarget)
                {
                    float kSmooth = style.PlacementSmoothing > 0f ? 1f - Mathf.Exp(-style.PlacementSmoothing * dt) : 1f;
                    instance.Placement = Vector2.Lerp(instance.Placement, instance.PlacementTarget, kSmooth);
                    if ((instance.Placement - instance.PlacementTarget).sqrMagnitude < 1e-4f) instance.Placement = instance.PlacementTarget;
                }

                if (instance.HasPlacement && camera)
                {
                    float ppu = PixelsPerUnit(camera, position);
                    var offset = instance.Placement / ppu;
                    position += camera.transform.right * offset.x + camera.transform.up * offset.y;
                }
                var camRot = camera ? camera.transform.rotation : Quaternion.identity;
                var rotation = pose.RotationDegrees != 0f
                    ? camRot * Quaternion.AngleAxis(pose.RotationDegrees, Vector3.forward) : camRot;
                var matrix = Matrix4x4.TRS(position, rotation,
                    new Vector3(baseScale * pose.Scale.x, baseScale * pose.Scale.y, 1f));
                float uv1YScale = Mathf.Abs(baseScale * pose.Scale.y);
                float white01 = Mathf.Clamp01(pose.White01);
                for (int s = 0; s < g.SubMeshCount; s++)
                {
                    var sub = g.SubMeshes[s];
                    if (sub.VertexCount <= 0 || !sub.Material) continue;
                    if (white01 > .001f && s == 0)
                    {
                        if (flashColors.Length < sub.VertexCount)
                            flashColors = new Color32[Mathf.NextPowerOfTwo(sub.VertexCount)];
                        var orig = sub.Colors;
                        for (int v = 0; v < sub.VertexCount; v++)
                        {
                            var c = orig[v];
                            flashColors[v] = new Color32(
                                (byte)(c.r + (int)((255 - c.r) * white01)),
                                (byte)(c.g + (int)((255 - c.g) * white01)),
                                (byte)(c.b + (int)((255 - c.b) * white01)),
                                c.a);
                        }
                        sub.Colors = flashColors;
                        try { target.Draw(style, sub, matrix, pose.Alpha, uv1YScale); }
                        finally { sub.Colors = orig; }
                    }
                    else
                    {
                        target.Draw(style, sub, matrix, pose.Alpha, uv1YScale);
                    }
                }
            }
            while (highWater > 0 && !instances[highWater - 1].Used) highWater--;
        }

        // Back-to-front painter's order: lower priority first, leaving/fading behind live, older behind newest.
        private int CompareDrawBackToFront(int aIdx, int bIdx)
        {
            ref var a = ref instances[aIdx];
            ref var b = ref instances[bIdx];
            int c = a.Priority.CompareTo(b.Priority);
            if (c != 0) return c;
            bool aLeaving = IsLeaving(in a);
            bool bLeaving = IsLeaving(in b);
            c = bLeaving.CompareTo(aLeaving); // leaving (true) draws first (behind live)
            if (c != 0) return c;
            c = a.IsFocus.CompareTo(b.IsFocus); // non-focus draws behind hero focus
            if (c != 0) return c;
            return a.CreationOrder.CompareTo(b.CreationOrder);
        }

        private bool IsLeaving(in Instance instance)
        {
            double now = Now(in instance);
            return (!double.IsNaN(instance.RetireStart) && now >= instance.RetireStart) ||
                   (now - instance.Spawn >= instance.Lifetime);
        }

        private void SortDrawOrder(int count)
        {
            if (count <= 32)
            {
                for (int i = 1; i < count; i++)
                {
                    int key = drawOrder[i], j = i - 1;
                    while (j >= 0 && CompareDrawBackToFront(drawOrder[j], key) > 0)
                    {
                        drawOrder[j + 1] = drawOrder[j];
                        j--;
                    }
                    drawOrder[j + 1] = key;
                }
                return;
            }
            for (int i = count / 2 - 1; i >= 0; i--) SiftDrawDown(i, count);
            for (int end = count - 1; end > 0; end--)
            {
                (drawOrder[0], drawOrder[end]) = (drawOrder[end], drawOrder[0]);
                SiftDrawDown(0, end);
            }
        }

        private void SiftDrawDown(int root, int count)
        {
            while (true)
            {
                int child = root * 2 + 1;
                if (child >= count) return;
                if (child + 1 < count && CompareDrawBackToFront(drawOrder[child], drawOrder[child + 1]) < 0) child++;
                if (CompareDrawBackToFront(drawOrder[root], drawOrder[child]) >= 0) return;
                (drawOrder[root], drawOrder[child]) = (drawOrder[child], drawOrder[root]);
                root = child;
            }
        }

        private static float Hash01(uint x)
        {
            x ^= x >> 16; x *= 0x7FEB352Du; x ^= x >> 15; x *= 0x846CA68Bu; x ^= x >> 16;
            return (x & 0xFFFFFF) / 16777216f;
        }

        public void Dispose()
        {
            Clear();
            builder.Dispose();
        }
    }
}
