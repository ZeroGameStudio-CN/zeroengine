using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Timing;
using ZeroEngine.Utils;

namespace ZeroEngine.Tweening
{
    internal enum ZeroTweenKind : byte
    {
        None = 0,
        Delay = 1,
        FloatCallback = 2,
        Vector2Callback = 3,
        Vector3Callback = 4,
        ColorCallback = 5,
        CanvasGroupAlpha = 6,
        TransformLocalScale = 7,
        TransformLocalPosition = 8,
        TransformWorldPosition = 9,
        RectTransformAnchoredPosition = 10,
        GraphicColor = 11,
        TransformPunchScale = 12,
    }

    /// <summary>
    /// Zero-allocation managed tween scheduler backed by a generation-guarded struct slot pool.
    /// Integrates directly with <see cref="ZeroEase"/>, <see cref="TimeControlLocator"/>,
    /// Unity object lifetime checks, and deterministic EditMode ticking.
    /// </summary>
    public static class ZeroTweenScheduler
    {
        private const int DefaultCapacity = 64;
        private const int MaxLoopsPerTick = 32;

        private struct TweenSlot
        {
            public int Generation;
            public bool Active;
            public bool Paused;
            public bool Unscaled;
            public bool HasTimeDomain;
            public bool HasUnityTarget;
            public bool InActiveOrder;
            public bool Started;
            public ZeroTweenKind Kind;
            public ZeroEase Ease;
            public ZeroTweenLoopType LoopType;
            public TimeDomainId TimeDomain;
            public float Duration;
            public float DelayRemaining;
            public float Elapsed;
            public int Loops;
            public int CompletedLoops;
            public int Vibrato;
            public float Elasticity;
            public int CreatedTickSequence;

            public float StartFloat;
            public float EndFloat;
            public Vector2 StartVec2;
            public Vector2 EndVec2;
            public Vector3 StartVec3;
            public Vector3 EndVec3;
            public Color StartColor;
            public Color EndColor;

            public object Target;
            public UnityEngine.Object UnityTarget;
            public CanvasGroup CanvasGroupTarget;
            public Transform TransformTarget;
            public RectTransform RectTransformTarget;
            public Graphic GraphicTarget;

            public Action<float> FloatSetter;
            public Action<Vector2> Vector2Setter;
            public Action<Vector3> Vector3Setter;
            public Action<Color> ColorSetter;
            public Action OnComplete;
            public Action OnKill;
            public TaskCompletionSource<bool> CompletionSource;
        }

        private static TweenSlot[] slots = new TweenSlot[DefaultCapacity];
        private static int allocatedSlotCount;
        private static readonly Stack<int> freeSlots = new Stack<int>(DefaultCapacity);
        private static readonly List<int> activeOrder = new List<int>(DefaultCapacity);
        private static int activeCount;
        private static int inactiveInOrderCount;
        private static int tickSequence;
        private static int tickDepth;
        private static int resetVersion;
        private static ZeroTweenDriver driver;

        public static int ActiveCount => activeCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            ResetAll(destroyDriver: true);
        }

        public static void ResetAll(bool destroyDriver = false)
        {
            resetVersion++;
            List<Action> pendingKills = null;
            List<TaskCompletionSource<bool>> pendingCompletions = null;

            for (int i = 0; i < allocatedSlotCount; i++)
            {
                if (slots[i].Active)
                {
                    if (slots[i].OnKill != null)
                    {
                        pendingKills ??= new List<Action>(activeCount);
                        pendingKills.Add(slots[i].OnKill);
                    }
                    if (slots[i].CompletionSource != null)
                    {
                        pendingCompletions ??= new List<TaskCompletionSource<bool>>(activeCount);
                        pendingCompletions.Add(slots[i].CompletionSource);
                    }
                }

                ClearSlotData(ref slots[i], advanceGeneration: true);
            }

            allocatedSlotCount = 0;
            freeSlots.Clear();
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

                var strayDrivers = Resources.FindObjectsOfTypeAll<ZeroTweenDriver>();
                for (int i = 0; i < strayDrivers.Length; i++)
                {
                    var stray = strayDrivers[i];
                    if (stray == null || stray.gameObject == destroyedDriverGo) continue;
                    DestroyDriverObject(stray.gameObject);
                }
            }

            if (pendingKills != null)
            {
                for (int i = 0; i < pendingKills.Count; i++)
                    InvokeSafe(pendingKills[i]);
            }

            if (pendingCompletions != null)
            {
                for (int i = 0; i < pendingCompletions.Count; i++)
                    pendingCompletions[i].TrySetResult(false);
            }
        }

        internal static ZeroTweenHandle ScheduleDelay(float duration, Action onComplete, object target)
        {
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.Delay, duration, target);
            slot.OnComplete = onComplete;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleFloat(float from, float to, float duration, Action<float> setter, object target)
        {
            if (setter == null) return ZeroTweenHandle.None;
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.FloatCallback, duration, target);
            slot.StartFloat = from;
            slot.EndFloat = to;
            slot.FloatSetter = setter;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleVector2(Vector2 from, Vector2 to, float duration, Action<Vector2> setter, object target)
        {
            if (setter == null) return ZeroTweenHandle.None;
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.Vector2Callback, duration, target);
            slot.StartVec2 = from;
            slot.EndVec2 = to;
            slot.Vector2Setter = setter;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleVector3(Vector3 from, Vector3 to, float duration, Action<Vector3> setter, object target)
        {
            if (setter == null) return ZeroTweenHandle.None;
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.Vector3Callback, duration, target);
            slot.StartVec3 = from;
            slot.EndVec3 = to;
            slot.Vector3Setter = setter;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleColor(Color from, Color to, float duration, Action<Color> setter, object target)
        {
            if (setter == null) return ZeroTweenHandle.None;
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.ColorCallback, duration, target);
            slot.StartColor = from;
            slot.EndColor = to;
            slot.ColorSetter = setter;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleCanvasGroupAlpha(CanvasGroup target, float endValue, float duration)
        {
            if (target == null) return ZeroTweenHandle.None;
            KillMatchingKind(target, ZeroTweenKind.CanvasGroupAlpha, restorePunch: false);
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.CanvasGroupAlpha, duration, target);
            slot.CanvasGroupTarget = target;
            slot.StartFloat = target.alpha;
            slot.EndFloat = endValue;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleTransformScale(Transform target, Vector3 endValue, float duration)
        {
            if (target == null) return ZeroTweenHandle.None;
            KillMatchingKind(target, ZeroTweenKind.TransformLocalScale, restorePunch: false);
            KillMatchingKind(target, ZeroTweenKind.TransformPunchScale, restorePunch: true);
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.TransformLocalScale, duration, target);
            slot.TransformTarget = target;
            slot.StartVec3 = target.localScale;
            slot.EndVec3 = endValue;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleTransformMove(Transform target, Vector3 endValue, float duration, bool local)
        {
            if (target == null) return ZeroTweenHandle.None;
            ZeroTweenKind kind = local ? ZeroTweenKind.TransformLocalPosition : ZeroTweenKind.TransformWorldPosition;
            KillMatchingKind(target, kind, restorePunch: false);
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, kind, duration, target);
            slot.TransformTarget = target;
            slot.StartVec3 = local ? target.localPosition : target.position;
            slot.EndVec3 = endValue;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleRectAnchorPos(RectTransform target, Vector2 endValue, float duration)
        {
            if (target == null) return ZeroTweenHandle.None;
            KillMatchingKind(target, ZeroTweenKind.RectTransformAnchoredPosition, restorePunch: false);
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.RectTransformAnchoredPosition, duration, target);
            slot.RectTransformTarget = target;
            slot.StartVec2 = target.anchoredPosition;
            slot.EndVec2 = endValue;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleGraphicColor(Graphic target, Color endValue, float duration)
        {
            if (target == null) return ZeroTweenHandle.None;
            KillMatchingKind(target, ZeroTweenKind.GraphicColor, restorePunch: false);
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.GraphicColor, duration, target);
            slot.GraphicTarget = target;
            slot.StartColor = target.color;
            slot.EndColor = endValue;
            return FinalizeSchedule(idx);
        }

        internal static ZeroTweenHandle ScheduleTransformPunchScale(Transform target, Vector3 punch, float duration, int vibrato, float elasticity)
        {
            if (target == null) return ZeroTweenHandle.None;
            // Restore base scale from any active punch on this transform so rapid clicks never drift scale.
            KillMatchingKind(target, ZeroTweenKind.TransformPunchScale, restorePunch: true);
            int idx = AllocateSlot();
            ref TweenSlot slot = ref slots[idx];
            InitCommon(ref slot, ZeroTweenKind.TransformPunchScale, duration, target);
            slot.TransformTarget = target;
            slot.StartVec3 = target.localScale;
            slot.EndVec3 = punch;
            slot.Vibrato = Mathf.Max(1, vibrato);
            slot.Elasticity = Mathf.Clamp01(elasticity);
            return FinalizeSchedule(idx);
        }

        public static bool IsActive(ZeroTweenHandle handle)
        {
            return TryGetSlotIndex(handle, out _);
        }

        public static bool IsPlaying(ZeroTweenHandle handle)
        {
            return TryGetSlotIndex(handle, out int idx) && !slots[idx].Paused;
        }

        public static bool IsPaused(ZeroTweenHandle handle)
        {
            return TryGetSlotIndex(handle, out int idx) && slots[idx].Paused;
        }

        internal static void SetEase(ZeroTweenHandle handle, ZeroEase ease)
        {
            if (TryGetSlotIndex(handle, out int idx)) slots[idx].Ease = ease;
        }

        internal static void SetUnscaled(ZeroTweenHandle handle, bool unscaled)
        {
            if (TryGetSlotIndex(handle, out int idx)) slots[idx].Unscaled = unscaled;
        }

        internal static void SetTimeDomain(ZeroTweenHandle handle, TimeDomainId domain)
        {
            if (TryGetSlotIndex(handle, out int idx))
            {
                slots[idx].HasTimeDomain = domain.IsValid;
                slots[idx].TimeDomain = domain;
            }
        }

        internal static void SetDelay(ZeroTweenHandle handle, float delaySeconds)
        {
            if (TryGetSlotIndex(handle, out int idx))
                slots[idx].DelayRemaining = Mathf.Max(0f, delaySeconds);
        }

        internal static void SetLoops(ZeroTweenHandle handle, int loops, ZeroTweenLoopType loopType)
        {
            if (TryGetSlotIndex(handle, out int idx))
            {
                slots[idx].Loops = loops == 0 ? 1 : loops;
                slots[idx].LoopType = loopType;
            }
        }

        internal static void SetTarget(ZeroTweenHandle handle, object target)
        {
            if (TryGetSlotIndex(handle, out int idx))
            {
                slots[idx].Target = target;
                if (target is UnityEngine.Object uo)
                {
                    slots[idx].UnityTarget = uo;
                    slots[idx].HasUnityTarget = uo != null;
                }
                else
                {
                    slots[idx].UnityTarget = null;
                    slots[idx].HasUnityTarget = false;
                }
            }
        }

        internal static void SetOnComplete(ZeroTweenHandle handle, Action callback)
        {
            if (TryGetSlotIndex(handle, out int idx))
                slots[idx].OnComplete = callback;
        }

        internal static void SetOnKill(ZeroTweenHandle handle, Action callback)
        {
            if (TryGetSlotIndex(handle, out int idx))
                slots[idx].OnKill = callback;
        }

        internal static void SetPaused(ZeroTweenHandle handle, bool paused)
        {
            if (TryGetSlotIndex(handle, out int idx))
                slots[idx].Paused = paused;
        }

        public static void Kill(ZeroTweenHandle handle, bool complete = false)
        {
            if (!TryGetSlotIndex(handle, out int idx)) return;
            DeactivateSlot(idx, complete: complete, cancelled: false);
        }

        public static int KillTarget(object target, bool complete = false)
        {
            if (target == null) return 0;
            int killed = 0;
            int count = activeOrder.Count;
            for (int i = 0; i < count; i++)
            {
                int idx = activeOrder[i];
                if (idx < 0 || idx >= allocatedSlotCount || !slots[idx].Active) continue;
                if (ReferenceEquals(slots[idx].Target, target) || ReferenceEquals(slots[idx].UnityTarget, target))
                {
                    DeactivateSlot(idx, complete: complete, cancelled: false);
                    killed++;
                }
            }
            if (tickDepth == 0 && inactiveInOrderCount > 0)
                CompactActiveOrder();
            return killed;
        }

        public static void KillAll(bool complete = false)
        {
            int count = activeOrder.Count;
            for (int i = 0; i < count; i++)
            {
                int idx = activeOrder[i];
                if (idx < 0 || idx >= allocatedSlotCount || !slots[idx].Active) continue;
                DeactivateSlot(idx, complete: complete, cancelled: false);
            }
            if (tickDepth == 0 && inactiveInOrderCount > 0)
                CompactActiveOrder();
        }

        public static Task AwaitAsync(ZeroTweenHandle handle, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                Kill(handle, complete: false);
                return Task.FromCanceled(cancellationToken);
            }

            if (!TryGetSlotIndex(handle, out int idx))
                return Task.CompletedTask;

            ref TweenSlot slot = ref slots[idx];
            slot.CompletionSource ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tcs = slot.CompletionSource;

            if (!cancellationToken.CanBeCanceled)
                return tcs.Task;

            return AwaitWithCancellation(handle, tcs.Task, cancellationToken);
        }

        private sealed class CancelAwaitState
        {
            public readonly ZeroTweenHandle Handle;
            public readonly TaskCompletionSource<bool> Tcs;
            public readonly CancellationToken Token;
            public CancelAwaitState(ZeroTweenHandle handle, TaskCompletionSource<bool> tcs, CancellationToken token)
            {
                Handle = handle;
                Tcs = tcs;
                Token = token;
            }
        }

        private sealed class ContinueAwaitState
        {
            public readonly TaskCompletionSource<bool> Tcs;
            public readonly CancellationTokenRegistration Registration;
            public readonly CancellationToken Token;
            public ContinueAwaitState(TaskCompletionSource<bool> tcs, CancellationTokenRegistration registration, CancellationToken token)
            {
                Tcs = tcs;
                Registration = registration;
                Token = token;
            }
        }

        private static Task AwaitWithCancellation(ZeroTweenHandle handle, Task tweenTask, CancellationToken ct)
        {
            var linkedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reg = ct.Register(static state =>
            {
                var ctx = (CancelAwaitState)state;
                Kill(ctx.Handle, complete: false);
                ctx.Tcs.TrySetCanceled(ctx.Token);
            }, new CancelAwaitState(handle, linkedTcs, ct));

            tweenTask.ContinueWith(static (t, state) =>
            {
                var pair = (ContinueAwaitState)state;
                pair.Registration.Dispose();
                if (pair.Token.IsCancellationRequested) pair.Tcs.TrySetCanceled(pair.Token);
                else if (t.IsCanceled) pair.Tcs.TrySetCanceled();
                else if (t.IsFaulted && t.Exception != null) pair.Tcs.TrySetException(t.Exception.InnerExceptions);
                else pair.Tcs.TrySetResult(true);
            }, new ContinueAwaitState(linkedTcs, reg, ct), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            return linkedTcs.Task;
        }

        public static void Tick(float deltaTime, float unscaledDeltaTime)
        {
            if (activeCount <= 0) return;

            int startResetVersion = resetVersion;
            int currentTick = ++tickSequence;
            tickDepth++;
            try
            {
                int count = activeOrder.Count;
                for (int i = 0; i < count; i++)
                {
                    if (resetVersion != startResetVersion) return;
                    int idx = activeOrder[i];
                    if (idx < 0 || idx >= allocatedSlotCount) continue;

                    ref TweenSlot slot = ref slots[idx];
                    if (!slot.Active || slot.Paused) continue;
                    if (slot.CreatedTickSequence == currentTick) continue;

                    if (slot.HasUnityTarget && slot.UnityTarget == null)
                    {
                        DeactivateSlot(idx, complete: false, cancelled: false);
                        continue;
                    }

                    float dt = ResolveDeltaTime(in slot, deltaTime, unscaledDeltaTime);
                    if (dt < 0f) dt = 0f;

                    if (slot.DelayRemaining > 0f)
                    {
                        slot.DelayRemaining -= dt;
                        if (slot.DelayRemaining > 0f) continue;
                        dt = -slot.DelayRemaining;
                        slot.DelayRemaining = 0f;
                    }

                    if (!slot.Started)
                    {
                        CaptureStartValueIfNeeded(ref slot);
                        slot.Started = true;
                    }

                    int generation = slot.Generation;
                    if (slot.Duration <= 0f)
                    {
                        DeactivateSlot(idx, complete: true, cancelled: false);
                        continue;
                    }

                    slot.Elapsed += dt;

                    int loopGuard = 0;
                    while (slot.Elapsed >= slot.Duration && loopGuard++ < MaxLoopsPerTick)
                    {
                        bool infinite = slot.Loops < 0;
                        bool isLastCycle = !infinite && (slot.CompletedLoops + 1 >= slot.Loops);
                        if (isLastCycle)
                        {
                            DeactivateSlot(idx, complete: true, cancelled: false);
                            break;
                        }

                        slot.Elapsed -= slot.Duration;
                        slot.CompletedLoops++;
                    }

                    if (resetVersion != startResetVersion) return;
                    if (idx >= allocatedSlotCount) continue;
                    ref readonly TweenSlot after = ref slots[idx];
                    if (!after.Active || after.Generation != generation) continue;

                    float rawT = Mathf.Clamp01(after.Elapsed / after.Duration);
                    float cycleT = ResolveCycleProgress(after.CompletedLoops, after.LoopType, rawT);
                    ApplySlotValue(in after, cycleT);
                }
            }
            finally
            {
                if (resetVersion == startResetVersion)
                {
                    if (tickDepth > 0) tickDepth--;
                    if (tickDepth == 0 && inactiveInOrderCount > 0)
                        CompactActiveOrder();
                }
            }
        }

        private static float ResolveDeltaTime(in TweenSlot slot, float deltaTime, float unscaledDeltaTime)
        {
            if (slot.HasTimeDomain)
            {
                float domainScale = Mathf.Max(0f, TimeControlLocator.Service.GetScale(slot.TimeDomain));
                return unscaledDeltaTime * domainScale;
            }
            return slot.Unscaled ? unscaledDeltaTime : deltaTime;
        }

        private static float ResolveCycleProgress(int completedLoops, ZeroTweenLoopType loopType, float rawT)
        {
            if (loopType == ZeroTweenLoopType.Yoyo && (completedLoops & 1) == 1)
                return 1f - rawT;
            return rawT;
        }

        private static void CaptureStartValueIfNeeded(ref TweenSlot slot)
        {
            switch (slot.Kind)
            {
                case ZeroTweenKind.CanvasGroupAlpha:
                    if (slot.CanvasGroupTarget != null) slot.StartFloat = slot.CanvasGroupTarget.alpha;
                    break;
                case ZeroTweenKind.TransformLocalScale:
                    if (slot.TransformTarget != null) slot.StartVec3 = slot.TransformTarget.localScale;
                    break;
                case ZeroTweenKind.TransformLocalPosition:
                    if (slot.TransformTarget != null) slot.StartVec3 = slot.TransformTarget.localPosition;
                    break;
                case ZeroTweenKind.TransformWorldPosition:
                    if (slot.TransformTarget != null) slot.StartVec3 = slot.TransformTarget.position;
                    break;
                case ZeroTweenKind.RectTransformAnchoredPosition:
                    if (slot.RectTransformTarget != null) slot.StartVec2 = slot.RectTransformTarget.anchoredPosition;
                    break;
                case ZeroTweenKind.GraphicColor:
                    if (slot.GraphicTarget != null) slot.StartColor = slot.GraphicTarget.color;
                    break;
            }
        }

        private static void ApplySlotValue(in TweenSlot slot, float cycleT)
        {
            if (slot.HasUnityTarget && slot.UnityTarget == null) return;

            if (slot.Kind == ZeroTweenKind.TransformPunchScale)
            {
                if (slot.TransformTarget != null)
                {
                    float punchFactor = ZeroEaseEvaluator.EvaluatePunch(cycleT, slot.Vibrato, slot.Elasticity);
                    slot.TransformTarget.localScale = slot.StartVec3 + slot.EndVec3 * punchFactor;
                }
                return;
            }

            float eased = ZeroEaseEvaluator.Evaluate(slot.Ease, cycleT);
            switch (slot.Kind)
            {
                case ZeroTweenKind.FloatCallback:
                    slot.FloatSetter?.Invoke(Mathf.LerpUnclamped(slot.StartFloat, slot.EndFloat, eased));
                    break;
                case ZeroTweenKind.Vector2Callback:
                    slot.Vector2Setter?.Invoke(Vector2.LerpUnclamped(slot.StartVec2, slot.EndVec2, eased));
                    break;
                case ZeroTweenKind.Vector3Callback:
                    slot.Vector3Setter?.Invoke(Vector3.LerpUnclamped(slot.StartVec3, slot.EndVec3, eased));
                    break;
                case ZeroTweenKind.ColorCallback:
                    slot.ColorSetter?.Invoke(Color.LerpUnclamped(slot.StartColor, slot.EndColor, eased));
                    break;
                case ZeroTweenKind.CanvasGroupAlpha:
                    if (slot.CanvasGroupTarget != null)
                        slot.CanvasGroupTarget.alpha = Mathf.LerpUnclamped(slot.StartFloat, slot.EndFloat, eased);
                    break;
                case ZeroTweenKind.TransformLocalScale:
                    if (slot.TransformTarget != null)
                        slot.TransformTarget.localScale = Vector3.LerpUnclamped(slot.StartVec3, slot.EndVec3, eased);
                    break;
                case ZeroTweenKind.TransformLocalPosition:
                    if (slot.TransformTarget != null)
                        slot.TransformTarget.localPosition = Vector3.LerpUnclamped(slot.StartVec3, slot.EndVec3, eased);
                    break;
                case ZeroTweenKind.TransformWorldPosition:
                    if (slot.TransformTarget != null)
                        slot.TransformTarget.position = Vector3.LerpUnclamped(slot.StartVec3, slot.EndVec3, eased);
                    break;
                case ZeroTweenKind.RectTransformAnchoredPosition:
                    if (slot.RectTransformTarget != null)
                        slot.RectTransformTarget.anchoredPosition = Vector2.LerpUnclamped(slot.StartVec2, slot.EndVec2, eased);
                    break;
                case ZeroTweenKind.GraphicColor:
                    if (slot.GraphicTarget != null)
                        slot.GraphicTarget.color = Color.LerpUnclamped(slot.StartColor, slot.EndColor, eased);
                    break;
            }
        }

        private static void KillMatchingKind(object target, ZeroTweenKind kind, bool restorePunch)
        {
            int count = activeOrder.Count;
            for (int i = 0; i < count; i++)
            {
                int idx = activeOrder[i];
                if (idx < 0 || idx >= allocatedSlotCount || !slots[idx].Active) continue;
                if (slots[idx].Kind == kind && ReferenceEquals(slots[idx].Target, target))
                {
                    if (restorePunch && slots[idx].TransformTarget != null)
                        slots[idx].TransformTarget.localScale = slots[idx].StartVec3;
                    DeactivateSlot(idx, complete: false, cancelled: false);
                }
            }
        }

        private static void DeactivateSlot(int idx, bool complete, bool cancelled)
        {
            ref TweenSlot slot = ref slots[idx];
            if (!slot.Active) return;

            if (complete)
            {
                if (!slot.Started)
                {
                    CaptureStartValueIfNeeded(ref slot);
                    slot.Started = true;
                }
                bool isYoyoEven = slot.LoopType == ZeroTweenLoopType.Yoyo && slot.Loops > 0 && (slot.Loops & 1) == 0;
                float finalT = isYoyoEven ? 0f : 1f;
                ApplySlotValue(in slot, finalT);
            }

            Action onComplete = complete ? slot.OnComplete : null;
            Action onKill = slot.OnKill;
            var tcs = slot.CompletionSource;
            bool inOrder = slot.InActiveOrder;

            ClearSlotData(ref slot, advanceGeneration: true);
            slot.InActiveOrder = inOrder;
            activeCount--;

            if (inOrder)
            {
                inactiveInOrderCount++;
                if (tickDepth == 0)
                    CompactActiveOrder();
            }
            else
            {
                freeSlots.Push(idx);
            }

            if (onComplete != null) InvokeSafe(onComplete);
            if (onKill != null) InvokeSafe(onKill);
            if (tcs != null)
            {
                if (cancelled) tcs.TrySetCanceled();
                else tcs.TrySetResult(complete);
            }
        }

        private static int AllocateSlot()
        {
            if (freeSlots.Count > 0)
                return freeSlots.Pop();

            if (allocatedSlotCount >= slots.Length)
                Array.Resize(ref slots, slots.Length * 2);

            return allocatedSlotCount++;
        }

        private static void InitCommon(ref TweenSlot slot, ZeroTweenKind kind, float duration, object target)
        {
            slot.Generation = NextGeneration(slot.Generation);
            slot.Active = true;
            slot.Paused = false;
            slot.Unscaled = false;
            slot.HasTimeDomain = false;
            slot.TimeDomain = default;
            slot.Started = false;
            slot.Kind = kind;
            slot.Ease = ZeroEase.OutQuad;
            slot.LoopType = ZeroTweenLoopType.Restart;
            slot.Duration = Mathf.Max(0f, duration);
            slot.DelayRemaining = 0f;
            slot.Elapsed = 0f;
            slot.Loops = 1;
            slot.CompletedLoops = 0;
            slot.Vibrato = 1;
            slot.Elasticity = 0.5f;
            slot.CreatedTickSequence = tickDepth > 0 ? tickSequence : -1;
            slot.Target = target;
            if (target is UnityEngine.Object uo)
            {
                slot.UnityTarget = uo;
                slot.HasUnityTarget = uo != null;
            }
            else
            {
                slot.UnityTarget = null;
                slot.HasUnityTarget = false;
            }
        }

        private static ZeroTweenHandle FinalizeSchedule(int idx)
        {
            ref TweenSlot slot = ref slots[idx];
            if (!slot.InActiveOrder)
            {
                slot.InActiveOrder = true;
                activeOrder.Add(idx);
            }
            activeCount++;
            EnsureDriver();
            return new ZeroTweenHandle(idx, slot.Generation);
        }

        private static bool TryGetSlotIndex(ZeroTweenHandle handle, out int idx)
        {
            idx = handle.SlotIndex;
            if (!handle.IsValid || idx < 0 || idx >= allocatedSlotCount)
                return false;
            ref readonly TweenSlot slot = ref slots[idx];
            return slot.Active && slot.Generation == handle.Generation;
        }

        private static void ClearSlotData(ref TweenSlot slot, bool advanceGeneration)
        {
            int gen = advanceGeneration ? NextGeneration(slot.Generation) : slot.Generation;
            slot = default;
            slot.Generation = gen;
        }

        private static int NextGeneration(int current)
        {
            return current >= int.MaxValue - 1 ? 1 : current + 1;
        }

        private static void CompactActiveOrder()
        {
            int write = 0;
            int count = activeOrder.Count;
            for (int read = 0; read < count; read++)
            {
                int idx = activeOrder[read];
                if (idx >= 0 && idx < allocatedSlotCount && slots[idx].Active)
                {
                    if (write != read) activeOrder[write] = idx;
                    write++;
                }
                else if (idx >= 0 && idx < allocatedSlotCount && slots[idx].InActiveOrder)
                {
                    slots[idx].InActiveOrder = false;
                    freeSlots.Push(idx);
                }
            }
            if (write < count)
                activeOrder.RemoveRange(write, count - write);
            inactiveInOrderCount = 0;
        }

        private static void InvokeSafe(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        private static void EnsureDriver()
        {
            if (driver != null || !Application.isPlaying) return;
            var go = new GameObject("[ZeroEngine.TweenDriver]")
            {
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild,
            };
            UnityEngine.Object.DontDestroyOnLoad(go);
            driver = go.AddComponent<ZeroTweenDriver>();
        }

        private static void DestroyDriverObject(GameObject go)
        {
            if (go == null) return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(go);
            else
                UnityEngine.Object.DestroyImmediate(go);
        }

        [DefaultExecutionOrder(-90)]
        private sealed class ZeroTweenDriver : MonoBehaviour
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
