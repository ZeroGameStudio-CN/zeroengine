using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Timing
{
    /// <summary>
    /// Generation-guarded handle identifying a timer registered in <see cref="ManagedTimerScheduler"/>.
    /// </summary>
    public readonly struct ManagedTimerHandle : IEquatable<ManagedTimerHandle>
    {
        public static readonly ManagedTimerHandle None = default;

        internal readonly int SlotIndex;
        internal readonly int Generation;

        internal ManagedTimerHandle(int slotIndex, int generation)
        {
            SlotIndex = slotIndex;
            Generation = generation;
        }

        public bool IsValid => Generation > 0 && SlotIndex >= 0;

        public bool Equals(ManagedTimerHandle other) =>
            SlotIndex == other.SlotIndex && Generation == other.Generation;

        public override bool Equals(object obj) => obj is ManagedTimerHandle other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (SlotIndex * 397) ^ Generation;
            }
        }

        public static bool operator ==(ManagedTimerHandle left, ManagedTimerHandle right) => left.Equals(right);
        public static bool operator !=(ManagedTimerHandle left, ManagedTimerHandle right) => !left.Equals(right);
    }

    /// <summary>
    /// Zero-allocation managed timer scheduler backed by a generation-guarded struct slot pool.
    /// Replaces per-timer tween allocations while preserving FIFO order, independent time scaling,
    /// pause/resume semantics, and re-entrant callback safety.
    /// </summary>
    public static class ManagedTimerScheduler
    {
        private const int DefaultCapacity = 64;
        private const int MaxLoopStepsPerTick = 64;

        private static class TypedInvoker<TState> where TState : class
        {
            public static readonly Action<Delegate, object> Invoke = InvokeCore;

            private static void InvokeCore(Delegate callback, object state)
            {
                ((Action<TState>)callback)((TState)state);
            }
        }

        private readonly struct PendingStopCallback
        {
            public readonly Action Action;
            public readonly Delegate StateStop;
            public readonly object State;
            public readonly Action<Delegate, object> StateInvoker;

            public PendingStopCallback(Action action, Delegate stateStop, object state, Action<Delegate, object> stateInvoker)
            {
                Action = action;
                StateStop = stateStop;
                State = state;
                StateInvoker = stateInvoker;
            }
        }

        private struct TimerSlot
        {
            public int Generation;
            public bool Active;
            public bool Paused;
            public bool Loop;
            public bool Unscaled;
            public bool InActiveOrder;
            public float Duration;
            public float Elapsed;
            public float TimeScale;
            public int CreatedTickSequence;
            public Action OnNotify;
            public Action OnStop;
            public object State;
            public Delegate StateNotify;
            public Delegate StateStop;
            public Action<Delegate, object> StateInvoker;
        }

        private static TimerSlot[] slots = new TimerSlot[DefaultCapacity];
        private static int allocatedSlotCount;
        private static int[] freeSlots = new int[DefaultCapacity];
        private static int freeSlotCount;
        private static readonly List<int> activeOrder = new List<int>(DefaultCapacity);
        private static int activeCount;
        private static int inactiveInOrderCount;
        private static int tickSequence;
        private static int tickDepth;
        private static int resetVersion;
        private static ManagedTimerDriver driver;

        /// <summary>Number of currently active (playing or paused) timers.</summary>
        public static int ActiveCount => activeCount;

        /// <summary>Current allocated slot capacity.</summary>
        public static int Capacity => slots.Length;

        /// <summary>
        /// Ensures the scheduler's internal slot, free-list, and active-order buffers can hold at least
        /// <paramref name="capacity"/> timers without resizing during steady-state play.
        /// </summary>
        public static void EnsureCapacity(int capacity)
        {
            if (capacity <= 0)
                return;

            if (slots.Length < capacity)
                Array.Resize(ref slots, capacity);
            if (freeSlots.Length < capacity)
                Array.Resize(ref freeSlots, capacity);
            if (activeOrder.Capacity < capacity)
                activeOrder.Capacity = capacity;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            ResetAll(destroyDriver: true);
        }

        /// <summary>
        /// Clears all timers and resets scheduler state. Primarily intended for domain reload and unit tests.
        /// </summary>
        public static void ResetAll(bool destroyDriver = false)
        {
            resetVersion++;
            List<PendingStopCallback> pendingStops = null;
            for (int i = 0; i < allocatedSlotCount; i++)
            {
                if (slots[i].Active && (slots[i].OnStop != null || (slots[i].StateStop != null && slots[i].StateInvoker != null)))
                {
                    pendingStops ??= new List<PendingStopCallback>(activeCount);
                    pendingStops.Add(new PendingStopCallback(slots[i].OnStop, slots[i].StateStop, slots[i].State, slots[i].StateInvoker));
                }
                slots[i].Active = false;
                slots[i].Paused = false;
                slots[i].InActiveOrder = false;
                slots[i].OnNotify = null;
                slots[i].OnStop = null;
                slots[i].State = null;
                slots[i].StateNotify = null;
                slots[i].StateStop = null;
                slots[i].StateInvoker = null;
                slots[i].Generation = NextGeneration(slots[i].Generation);
            }

            allocatedSlotCount = 0;
            freeSlotCount = 0;
            activeOrder.Clear();
            activeCount = 0;
            inactiveInOrderCount = 0;
            tickSequence = 0;
            tickDepth = 0;

            if (destroyDriver)
            {
                GameObject destroyedDriverGo = null;
                if (driver != null)
                {
                    destroyedDriverGo = driver.gameObject;
                    DestroyDriverObject(destroyedDriverGo);
                    driver = null;
                }

                var strayDrivers = Resources.FindObjectsOfTypeAll<ManagedTimerDriver>();
                for (int i = 0; i < strayDrivers.Length; i++)
                {
                    var stray = strayDrivers[i];
                    if (stray == null || stray.gameObject == destroyedDriverGo) continue;
                    DestroyDriverObject(stray.gameObject);
                }
            }

            if (pendingStops != null)
            {
                for (int i = 0; i < pendingStops.Count; i++)
                {
                    var stop = pendingStops[i];
                    InvokeCallbackSafe(stop.Action, stop.StateStop, stop.State, stop.StateInvoker);
                }
            }
        }

        private static void EnsureDriver()
        {
            if (driver != null || !Application.isPlaying)
                return;

            var go = new GameObject("ZeroEngine_ManagedTimerDriver")
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild
            };
            UnityEngine.Object.DontDestroyOnLoad(go);
            driver = go.AddComponent<ManagedTimerDriver>();
        }

        private static int NextGeneration(int current)
        {
            int next = current + 1;
            return next <= 0 ? 1 : next;
        }

        /// <summary>
        /// Starts a new timer and returns its generation-guarded handle.
        /// Timers started during a tick callback begin advancing on the following tick.
        /// </summary>
        public static ManagedTimerHandle Start(
            float duration,
            Action onNotify,
            bool loop = false,
            bool unscaled = false,
            Action onStop = null,
            float timeScale = 1f)
        {
            return StartCore(duration, onNotify, onStop, null, null, null, null, loop, unscaled, timeScale);
        }

        /// <summary>
        /// Starts a new zero-closure timer carrying a reference-type <paramref name="state"/> passed to
        /// <paramref name="onNotify"/> and optional <paramref name="onStop"/> without per-start closure allocations.
        /// Timers started during a tick callback begin advancing on the following tick.
        /// </summary>
        public static ManagedTimerHandle Start<TState>(
            float duration,
            TState state,
            Action<TState> onNotify,
            bool loop = false,
            bool unscaled = false,
            Action<TState> onStop = null,
            float timeScale = 1f) where TState : class
        {
            return StartCore(
                duration,
                null,
                null,
                state,
                onNotify,
                onStop,
                (onNotify != null || onStop != null) ? TypedInvoker<TState>.Invoke : null,
                loop,
                unscaled,
                timeScale);
        }

        private static ManagedTimerHandle StartCore(
            float duration,
            Action onNotify,
            Action onStop,
            object state,
            Delegate stateNotify,
            Delegate stateStop,
            Action<Delegate, object> stateInvoker,
            bool loop,
            bool unscaled,
            float timeScale)
        {
            EnsureDriver();

            if (freeSlotCount == 0 && tickDepth == 0 && inactiveInOrderCount > 0)
                CompactActiveOrder();

            int slotIndex;
            if (freeSlotCount > 0)
            {
                slotIndex = freeSlots[--freeSlotCount];
            }
            else
            {
                if (allocatedSlotCount >= slots.Length)
                    Array.Resize(ref slots, slots.Length * 2);
                slotIndex = allocatedSlotCount++;
            }

            ref TimerSlot slot = ref slots[slotIndex];
            int generation = NextGeneration(slot.Generation);
            slot.Generation = generation;
            slot.Active = true;
            slot.Paused = false;
            slot.Loop = loop;
            slot.Unscaled = unscaled;
            slot.InActiveOrder = true;
            slot.Duration = float.IsFinite(duration) && duration > 0f ? duration : 0f;
            slot.Elapsed = 0f;
            slot.TimeScale = float.IsFinite(timeScale) && timeScale > 0f ? timeScale : 0f;
            slot.CreatedTickSequence = tickSequence;
            slot.OnNotify = onNotify;
            slot.OnStop = onStop;
            slot.State = state;
            slot.StateNotify = stateNotify;
            slot.StateStop = stateStop;
            slot.StateInvoker = stateInvoker;

            activeOrder.Add(slotIndex);
            activeCount++;

            return new ManagedTimerHandle(slotIndex, generation);
        }

        public static bool IsActive(ManagedTimerHandle handle)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return false;

            ref readonly TimerSlot slot = ref slots[handle.SlotIndex];
            return slot.Active && slot.Generation == handle.Generation;
        }

        public static bool IsPlaying(ManagedTimerHandle handle)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return false;

            ref readonly TimerSlot slot = ref slots[handle.SlotIndex];
            return slot.Active && !slot.Paused && slot.Generation == handle.Generation;
        }

        public static float? GetRemainingTime(ManagedTimerHandle handle)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return null;

            ref readonly TimerSlot slot = ref slots[handle.SlotIndex];
            if (!slot.Active || slot.Generation != handle.Generation)
                return null;

            return Mathf.Max(0f, slot.Duration - slot.Elapsed);
        }

        public static void Pause(ManagedTimerHandle handle)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return;

            ref TimerSlot slot = ref slots[handle.SlotIndex];
            if (slot.Active && slot.Generation == handle.Generation)
                slot.Paused = true;
        }

        public static void Resume(ManagedTimerHandle handle)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return;

            ref TimerSlot slot = ref slots[handle.SlotIndex];
            if (slot.Active && slot.Generation == handle.Generation)
                slot.Paused = false;
        }

        public static void SetTimeScale(ManagedTimerHandle handle, float scale)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return;

            ref TimerSlot slot = ref slots[handle.SlotIndex];
            if (slot.Active && slot.Generation == handle.Generation)
                slot.TimeScale = float.IsFinite(scale) && scale > 0f ? scale : 0f;
        }

        /// <summary>
        /// Advances a non-looping active timer's elapsed progress by <paramref name="seconds"/>
        /// regardless of pause or time-scale state. If the timer reaches or exceeds its duration,
        /// it settles immediately and invokes its notify and stop callbacks synchronously (matching
        /// <c>DOTween.Goto(Mathf.Min(dur, elapsed + seconds), isPlaying)</c> completion semantics).
        /// </summary>
        public static bool Advance(ManagedTimerHandle handle, float seconds)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return false;
            if (!(seconds > 0f) || !float.IsFinite(seconds))
                return false;

            int slotIndex = handle.SlotIndex;
            ref TimerSlot slot = ref slots[slotIndex];
            if (!slot.Active || slot.Generation != handle.Generation || slot.Loop)
                return false;

            if (slot.Duration > 0f)
            {
                slot.Elapsed += seconds;
                if (slot.Elapsed < slot.Duration)
                    return true;
                slot.Elapsed = slot.Duration;
            }

            // Settle slot before invoking callbacks so re-entrant Advance/Stop on the same handle
            // cannot double-fire and callbacks observe the timer as no longer active.
            Action onNotify = slot.OnNotify;
            Action onStop = slot.OnStop;
            object state = slot.State;
            Delegate stateNotify = slot.StateNotify;
            Delegate stateStop = slot.StateStop;
            Action<Delegate, object> stateInvoker = slot.StateInvoker;
            slot.Active = false;
            slot.Paused = false;
            slot.OnNotify = null;
            slot.OnStop = null;
            slot.State = null;
            slot.StateNotify = null;
            slot.StateStop = null;
            slot.StateInvoker = null;
            slot.Generation = NextGeneration(slot.Generation);
            activeCount = Math.Max(0, activeCount - 1);
            inactiveInOrderCount++;

            InvokeCallbackSafe(onNotify, stateNotify, state, stateInvoker);
            if (onStop != null || (stateStop != null && stateInvoker != null))
                InvokeCallbackSafe(onStop, stateStop, state, stateInvoker);

            if (tickDepth == 0 && inactiveInOrderCount >= 32 && inactiveInOrderCount * 2 >= activeOrder.Count)
                CompactActiveOrder();

            return true;
        }

        /// <summary>
        /// Stops an active timer and invokes its <c>onStop</c> callback synchronously if still active.
        /// Safe to call repeatedly or with stale handles.
        /// </summary>
        public static bool Stop(ManagedTimerHandle handle)
        {
            if (!handle.IsValid || handle.SlotIndex >= allocatedSlotCount)
                return false;

            ref TimerSlot slot = ref slots[handle.SlotIndex];
            if (!slot.Active || slot.Generation != handle.Generation)
                return false;

            Action onStop = slot.OnStop;
            object state = slot.State;
            Delegate stateStop = slot.StateStop;
            Action<Delegate, object> stateInvoker = slot.StateInvoker;
            slot.Active = false;
            slot.Paused = false;
            slot.OnNotify = null;
            slot.OnStop = null;
            slot.State = null;
            slot.StateNotify = null;
            slot.StateStop = null;
            slot.StateInvoker = null;
            slot.Generation = NextGeneration(slot.Generation);
            activeCount = Math.Max(0, activeCount - 1);
            inactiveInOrderCount++;

            InvokeCallbackSafe(onStop, stateStop, state, stateInvoker);

            if (tickDepth == 0 && inactiveInOrderCount >= 32 && inactiveInOrderCount * 2 >= activeOrder.Count)
                CompactActiveOrder();

            return true;
        }

        /// <summary>
        /// Advances all eligible active timers by one frame. Exposed publicly for deterministic tests
        /// and custom simulation loops; in PlayMode this is driven automatically once per frame.
        /// </summary>
        public static void Tick(float scaledDeltaTime, float unscaledDeltaTime)
        {
            if (tickDepth > 0 || activeOrder.Count == 0)
                return;

            float safeScaled = float.IsFinite(scaledDeltaTime) && scaledDeltaTime > 0f ? scaledDeltaTime : 0f;
            float safeUnscaled = float.IsFinite(unscaledDeltaTime) && unscaledDeltaTime > 0f ? unscaledDeltaTime : 0f;

            int startResetVersion = resetVersion;
            tickSequence++;
            int currentTick = tickSequence;
            int snapshotCount = activeOrder.Count;

            tickDepth++;
            try
            {
                for (int i = 0; i < snapshotCount; i++)
                {
                    if (resetVersion != startResetVersion)
                        return;

                    int slotIndex = activeOrder[i];
                    if (slotIndex < 0 || slotIndex >= allocatedSlotCount)
                        continue;

                    ref TimerSlot slot = ref slots[slotIndex];
                    if (!slot.Active || slot.Paused || slot.CreatedTickSequence == currentTick)
                        continue;

                    float baseDt = slot.Unscaled ? safeUnscaled : safeScaled;
                    float dt = baseDt * slot.TimeScale;
                    if (dt <= 0f && slot.Duration > 0f)
                        continue;

                    int generation = slot.Generation;
                    Action onNotify = slot.OnNotify;
                    Delegate stateNotify = slot.StateNotify;
                    object state = slot.State;
                    Action<Delegate, object> stateInvoker = slot.StateInvoker;

                    if (slot.Duration <= 0f)
                    {
                        if (!slot.Loop)
                        {
                            // Keep slot active during onNotify so re-entrant Stop/Start observes the
                            // exact same OnComplete -> OnKill ordering as DOTween.
                            InvokeCallbackSafe(onNotify, stateNotify, state, stateInvoker);
                            if (resetVersion != startResetVersion)
                                return;
                            if (slotIndex < allocatedSlotCount && slots[slotIndex].Active && slots[slotIndex].Generation == generation)
                                Stop(new ManagedTimerHandle(slotIndex, generation));
                        }
                        else
                        {
                            InvokeCallbackSafe(onNotify, stateNotify, state, stateInvoker);
                            if (resetVersion != startResetVersion)
                                return;
                        }
                        continue;
                    }

                    slot.Elapsed += dt;
                    if (slot.Elapsed < slot.Duration)
                        continue;

                    if (!slot.Loop)
                    {
                        slot.Elapsed = slot.Duration;
                        InvokeCallbackSafe(onNotify, stateNotify, state, stateInvoker);
                        if (resetVersion != startResetVersion)
                            return;
                        if (slotIndex < allocatedSlotCount && slots[slotIndex].Active && slots[slotIndex].Generation == generation)
                            Stop(new ManagedTimerHandle(slotIndex, generation));
                        continue;
                    }

                    int steps = (int)(slot.Elapsed / slot.Duration);
                    if (steps > MaxLoopStepsPerTick)
                    {
                        slot.Elapsed %= slot.Duration;
                        steps = MaxLoopStepsPerTick;
                    }
                    else
                    {
                        slot.Elapsed -= steps * slot.Duration;
                    }

                    for (int s = 0; s < steps; s++)
                    {
                        InvokeCallbackSafe(onNotify, stateNotify, state, stateInvoker);
                        if (resetVersion != startResetVersion)
                            return;
                        if (slotIndex >= allocatedSlotCount)
                            break;
                        ref readonly TimerSlot after = ref slots[slotIndex];
                        if (!after.Active || after.Generation != generation || after.Paused)
                            break;
                    }
                }
            }
            finally
            {
                if (resetVersion == startResetVersion)
                {
                    if (tickDepth > 0)
                        tickDepth--;
                    if (tickDepth == 0 && inactiveInOrderCount > 0)
                        CompactActiveOrder();
                }
            }
        }

        private static void InvokeCallbackSafe(Action callback, Delegate stateCallback, object state, Action<Delegate, object> stateInvoker)
        {
            if (callback != null)
            {
                try
                {
                    callback();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
                return;
            }

            if (stateCallback != null && stateInvoker != null)
            {
                try
                {
                    stateInvoker(stateCallback, state);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        private static void CompactActiveOrder()
        {
            int write = 0;
            int count = activeOrder.Count;
            for (int read = 0; read < count; read++)
            {
                int slotIndex = activeOrder[read];
                if (slotIndex >= 0 && slotIndex < allocatedSlotCount && slots[slotIndex].Active)
                {
                    if (write != read)
                        activeOrder[write] = slotIndex;
                    write++;
                }
                else if (slotIndex >= 0 && slotIndex < allocatedSlotCount && slots[slotIndex].InActiveOrder)
                {
                    slots[slotIndex].InActiveOrder = false;
                    if (freeSlotCount >= freeSlots.Length)
                        Array.Resize(ref freeSlots, Math.Max(DefaultCapacity, freeSlots.Length * 2));
                    freeSlots[freeSlotCount++] = slotIndex;
                }
            }

            if (write < count)
                activeOrder.RemoveRange(write, count - write);
            inactiveInOrderCount = 0;
        }

        private static void DestroyDriverObject(GameObject go)
        {
            if (go == null) return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(go);
            else
                UnityEngine.Object.DestroyImmediate(go);
        }

        [DefaultExecutionOrder(-100)]
        private sealed class ManagedTimerDriver : MonoBehaviour
        {
            private void Update()
            {
                if (!ReferenceEquals(driver, this))
                {
                    DestroyDriverObject(gameObject);
                    return;
                }

                Tick(Time.deltaTime, Time.unscaledDeltaTime);
            }

            private void OnDestroy()
            {
                if (ReferenceEquals(driver, this))
                    driver = null;
            }
        }
    }
}
