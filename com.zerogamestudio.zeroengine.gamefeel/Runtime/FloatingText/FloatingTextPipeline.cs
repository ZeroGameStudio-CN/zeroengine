using System;
using System.Collections.Generic;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// Orchestrates floating text: number merging, cadence-limited total refreshes, per-group alternating birth
    /// identity, display lifetimes, layout and early retirement. Rendering, formatting and clocks stay with the
    /// <see cref="IFloatingTextSink{TSpec}"/>. Each successful display commits to the merger once; retired or
    /// expired displays stop accepting totals.
    /// </summary>
    public sealed class FloatingTextPipeline<TTarget, TStyle, TLifetime, TSpec>
        where TTarget : class where TStyle : struct, IEquatable<TStyle>
    {
        /// <summary>Merge identity attached to a committed display.</summary>
        public sealed class Display
        {
            internal FloatingTextHandle Handle;
            internal uint Activation;
            internal bool Alive, Retiring, Dirty, Unscaled, IsFocus, LastLeaving, HasLockedOffset;
            internal FloatingTextLayoutKey Key;
            internal long Order;
            internal int SideSign;
            internal double CreatedAt, LastMergeAt, Total, Rendered, LastRefresh, MergeEndsAt, Refresh;
            internal uint LockedContentVersion;
            internal float LockedOffsetX, LockedOffsetY;
            internal int Slot;
        }

        private struct FocusRecord
        {
            public double ExpiresAt;
            public int Priority;
            public double AbsValue;
            public Display Owner;
            public uint Activation;
        }

        private const int MaxTrackedGroups = 2048;

        private readonly IFloatingTextSink<TSpec> sink;
        private readonly FloatingTextLayout layout;
        private readonly FeedbackNumberMerger<TTarget, TStyle, Display, TLifetime> merger;
        private readonly List<Display> live;
        private readonly Stack<Display> pool;
        private readonly Dictionary<ulong, int> groupOrdinals = new(32);
        private readonly Dictionary<ulong, int> priorityOrdinals = new(32);
        private readonly Dictionary<ulong, FocusRecord> groupFocus = new(32);
        private FloatingTextLayoutItem[] items;
        private Display[] itemOwners;
        private long order;
        private uint layoutVersion;

        public FloatingTextPipeline(IFloatingTextSink<TSpec> sink, FloatingTextLayoutSettings settings,
            Func<TTarget, TLifetime> capture, Func<TTarget, TLifetime, bool> targetIsCurrent,
            int capacity = 256, int styleCapacity = 32, FeedbackNumberPolicy? policy = null)
        {
            this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            layout = new FloatingTextLayout(settings);
            merger = new FeedbackNumberMerger<TTarget, TStyle, Display, TLifetime>(capture, targetIsCurrent,
                (display, activation) => display.Alive && !display.Retiring && display.Activation == activation,
                styleCapacity, policy);
            live = new List<Display>(capacity);
            pool = new Stack<Display>(capacity);
            for (int i = 0; i < capacity; i++) pool.Push(new Display());
            items = new FloatingTextLayoutItem[capacity];
            itemOwners = new Display[capacity];
        }

        public FloatingTextLayoutSettings Settings => layout.Settings;
        /// <summary>Displays currently owned by the pipeline, including leaving ones.</summary>
        public int ActiveCount => live.Count;
        public long Requests => merger.Requests;
        public long MergedRequests => merger.MergedRequests;

        /// <summary>
        /// Submits one number. Merged requests update an existing display (no new geometry); otherwise the sink
        /// creates a display immediately. <paramref name="refresh"/> throttles intermediate totals; the final total
        /// is always flushed by the merge deadline. Returns the display handle that shows the value, if any.
        /// </summary>
        public FloatingTextHandle SubmitNumber(TTarget target, TStyle style, FeedbackNumberContext context,
            double value, double now, double window, double refresh, bool unscaled, in TSpec spec,
            FloatingTextLayoutKey key)
        {
            var request = merger.Prepare(target, style, context, value, now, window, unscaled);
            if (request.Merge.Merged)
            {
                var merged = request.Merge.Display;
                if (merged != null && merged.Alive)
                {
                    merged.Total = request.Merge.Total;
                    merged.Dirty = true;
                    return merged.Handle;
                }
            }
            var display = Create(spec, value, key, now, unscaled);
            if (display == null) return default;
            display.Refresh = refresh > 0d && !double.IsNaN(refresh) ? refresh : 0d;
            if (request.IsTracked && merger.Commit(request, display, display.Activation))
                display.MergeEndsAt = request.EndsAt;
            return display.Handle;
        }

        /// <summary>Submits a non-merging display (status text, pickups) that still shares the layout.</summary>
        public FloatingTextHandle SubmitText(in TSpec spec, FloatingTextLayoutKey key, double now, bool unscaled = false)
        {
            var display = Create(spec, 0d, key, now, unscaled);
            return display?.Handle ?? default;
        }

        private int CountVisibleDamageDisplays()
        {
            int visible = 0;
            for (int i = 0; i < live.Count; i++)
            {
                var d = live[i];
                if (d.Alive && !d.Retiring && !d.LastLeaving && d.Key.Group != 0) visible++;
            }
            return visible;
        }

        private float EvaluateCrowd01(int visibleDamage)
        {
            var s = layout.Settings;
            float start = s.CrowdStart;
            float span = Math.Max(1f, s.CrowdFull - start);
            float u = Math.Clamp((visibleDamage - start) / span, 0f, 1f);
            return u * u * (3f - 2f * u);
        }

        private bool ResolveHeroFocus(in FloatingTextLayoutKey key, double value, double now, float crowd01)
        {
            if (key.Group == 0) return true; // World popups are standalone focal notices.
            double absVal = Math.Abs(value);
            if (!groupFocus.TryGetValue(key.Group, out var rec) ||
                rec.Owner == null || !rec.Owner.Alive || rec.Owner.Retiring || rec.Owner.LastLeaving ||
                rec.Owner.Activation != rec.Activation || now >= rec.ExpiresAt)
                return true;
            // Promote during the active hold window only for a strictly higher tier (crit over normal)
            // or a clearly larger standout hit in the same tier (stricter in dense crowds to avoid icon thrashing).
            if (key.Priority > rec.Priority) return true;
            double escalateRatio = crowd01 >= .25f ? 1.35d + 1.15d * crowd01 : 1.35d;
            if (key.Priority == rec.Priority && absVal >= rec.AbsValue * escalateRatio && absVal > 0d) return true;
            return false;
        }

        private FloatingTextSpawnHint PeekBirthHint(in FloatingTextLayoutKey key, double value, double now)
        {
            int ordinal;
            int sideSign;
            if (key.Priority > 0)
            {
                // High-priority hits (criticals) use their own per-group sequence so they scatter cleanly without
                // disturbing ordinary left/right alternation.
                priorityOrdinals.TryGetValue(key.Group, out ordinal);
                sideSign = key.Direction != 0 ? key.Direction : ((ordinal & 1) == 0 ? 1 : -1);
            }
            else
            {
                groupOrdinals.TryGetValue(key.Group, out ordinal);
                // 3:1 directional knockback fan on ordinary multi-pellet hits so pellets stay kinetic without clumping.
                if (key.Direction != 0)
                    sideSign = (ordinal & 3) == 3 ? -key.Direction : key.Direction;
                else
                    sideSign = (ordinal & 1) == 0 ? 1 : -1;
            }
            int visibleDamage = key.Group != 0 ? CountVisibleDamageDisplays() : 0;
            float crowd01 = key.Group != 0 ? EvaluateCrowd01(visibleDamage) : 0f;
            bool isFocus = ResolveHeroFocus(in key, value, now, crowd01);
            return new FloatingTextSpawnHint(ordinal, sideSign, key.Priority, isFocus, crowd01, visibleDamage, key.Direction, key.Group);
        }

        private Display Create(in TSpec spec, double value, FloatingTextLayoutKey key, double now, bool unscaled)
        {
            long nextOrder = order + 1;
            var hint = PeekBirthHint(key, value, now);
            if (!sink.TryCreate(spec, value, hint, out var handle) || !handle.IsValid) return null;
            order = nextOrder;
            var table = key.Priority > 0 ? priorityOrdinals : groupOrdinals;
            if (table.Count >= MaxTrackedGroups) table.Clear();
            table[key.Group] = hint.GroupOrdinal + 1;
            var display = pool.Count > 0 ? pool.Pop() : new Display();
            display.Handle = handle;
            display.Activation = unchecked(display.Activation + 1u);
            if (display.Activation == 0) display.Activation = 1;
            display.Alive = true; display.Retiring = false; display.Dirty = false; display.Unscaled = unscaled;
            display.IsFocus = hint.IsFocus; display.LastLeaving = false; display.HasLockedOffset = false;
            display.LockedContentVersion = 0; display.LockedOffsetX = display.LockedOffsetY = 0f;
            display.Key = key; display.Order = nextOrder; display.SideSign = hint.SideSign;
            display.CreatedAt = display.LastMergeAt = now;
            display.Total = display.Rendered = value; display.LastRefresh = now; display.MergeEndsAt = 0d; display.Refresh = 0d;
            display.Slot = live.Count;
            live.Add(display);
            if (key.Group != 0 && hint.IsFocus)
            {
                if (groupFocus.TryGetValue(key.Group, out var prev) &&
                    prev.Owner != null && prev.Owner.Alive && prev.Owner.Activation == prev.Activation)
                {
                    prev.Owner.IsFocus = false;
                    // In dense crowds, smoothly retire the superseded hero so each target carries at most 1 crown icon.
                    if (hint.Crowd01 >= .25f && !prev.Owner.Retiring && !prev.Owner.LastLeaving)
                    {
                        prev.Owner.Retiring = true;
                        sink.Retire(prev.Owner.Handle);
                    }
                }
                if (groupFocus.Count >= MaxTrackedGroups) groupFocus.Clear();
                float hold = Math.Max(0f, layout.Settings.FocusHoldSeconds);
                float crowdHold = Math.Max(hold, layout.Settings.FocusHoldCrowdSeconds);
                groupFocus[key.Group] = new FocusRecord
                {
                    ExpiresAt = now + hold + (crowdHold - hold) * hint.Crowd01,
                    Priority = key.Priority,
                    AbsValue = Math.Abs(value),
                    Owner = display,
                    Activation = display.Activation,
                };
            }
            return display;
        }

        /// <summary>Flushes totals, samples displays, solves layout and applies placements for one frame.</summary>
        public void Tick(double now, double unscaledNow, in FloatingTextScreen screen)
        {
            for (int i = live.Count - 1; i >= 0; i--)
            {
                var display = live[i];
                if (!display.Dirty) continue;
                double clock = display.Unscaled ? unscaledNow : now;
                bool final = display.MergeEndsAt <= 0d || clock >= display.MergeEndsAt;
                if (!final && display.Refresh > 0d && clock - display.LastRefresh < display.Refresh) continue;
                bool pulse = display.Total > display.Rendered;
                var result = sink.TryUpdateNumber(display.Handle, display.Total, pulse);
                if (result == FloatingTextApplyResult.Pending) continue;
                display.Dirty = false;
                if (result == FloatingTextApplyResult.Expired) { Remove(i); continue; }
                if (display.Total != display.Rendered) display.LastMergeAt = clock;
                display.Rendered = display.Total;
                display.LastRefresh = clock;
            }

            if (items.Length < live.Count)
            {
                Array.Resize(ref items, Math.Max(live.Count, items.Length * 2));
                Array.Resize(ref itemOwners, items.Length);
            }
            int count = 0;
            for (int i = live.Count - 1; i >= 0; i--)
            {
                var display = live[i];
                var state = sink.TrySample(display.Handle, out var sample);
                if (state == FloatingTextSampleState.Expired) { Remove(i); continue; }
                if (state != FloatingTextSampleState.Ready) continue;
                double clock = display.Unscaled ? unscaledNow : now;
                bool leaving = sample.Leaving || display.Retiring;
                display.LastLeaving = leaving;
                items[count] = new FloatingTextLayoutItem
                {
                    Group = display.Key.Group,
                    Priority = display.Key.Priority,
                    Protected = display.Key.Protected || clock < display.MergeEndsAt,
                    IsFocus = display.IsFocus,
                    Order = display.Order,
                    SideSign = display.SideSign,
                    Age = Math.Max(0d, clock - display.CreatedAt),
                    ReadableAge = Math.Max(0d, clock - display.LastMergeAt),
                    Leaving = leaving,
                    FloorY = sample.FloorY,
                    HasFloor = sample.HasFloor,
                    Bounds = sample.Bounds,
                    ContentVersion = sample.ContentVersion,
                    HasLockedOffset = display.HasLockedOffset,
                    LockedContentVersion = display.LockedContentVersion,
                    LockedOffsetX = display.LockedOffsetX,
                    LockedOffsetY = display.LockedOffsetY,
                };
                itemOwners[count++] = display;
            }

            layout.Solve(items, count, screen);
            layoutVersion = unchecked(layoutVersion + 1u);
            for (int k = 0; k < count; k++)
            {
                var display = itemOwners[k];
                itemOwners[k] = null;
                ref var item = ref items[k];
                if (item.HasLockedOffset)
                {
                    display.HasLockedOffset = true;
                    display.LockedContentVersion = item.LockedContentVersion;
                    display.LockedOffsetX = item.LockedOffsetX;
                    display.LockedOffsetY = item.LockedOffsetY;
                }
                sink.ApplyPlacement(display.Handle, new FloatingTextPlacement
                {
                    OffsetX = item.OffsetX, OffsetY = item.OffsetY, Visible = true, LayoutVersion = layoutVersion,
                });
                if (item.RetireRequested && !display.Retiring)
                {
                    display.Retiring = true; // Detaches it from the merge window: later hits create a new display.
                    sink.Retire(display.Handle);
                }
            }
        }

        private void Remove(int index)
        {
            var display = live[index];
            int last = live.Count - 1;
            live[index] = live[last];
            live[index].Slot = index;
            live.RemoveAt(last);
            sink.Release(display.Handle);
            display.Alive = false; display.Retiring = false; display.Dirty = false;
            display.Activation = unchecked(display.Activation + 1u);
            display.Handle = default;
            pool.Push(display);
        }

        /// <summary>Releases every display and invalidates all merge windows (scene or session teardown).</summary>
        public void Clear()
        {
            for (int i = live.Count - 1; i >= 0; i--) Remove(i);
            merger.Clear();
            groupOrdinals.Clear();
            priorityOrdinals.Clear();
            groupFocus.Clear();
            order = 0;
        }

        public void ResetTarget(TTarget target) => merger.Reset(target);
    }
}
