using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Toast
{
    public sealed class ToastManager
    {
        private sealed class AnchorHoldRecord
        {
            public ToastAnchor Anchor;
            public ToastAnchorHoldOptions Options;
        }

        private sealed class DeferredRequestEntry
        {
            public ToastRequest Request;
            public float EnqueuedAt;
            public float FreshnessSeconds;
        }

        private readonly List<ToastHandle> active = new List<ToastHandle>();
        private readonly Queue<ToastHandle> queued = new Queue<ToastHandle>();
        private readonly Dictionary<string, ToastHandle> dedupeLookup = new Dictionary<string, ToastHandle>();
        private readonly List<AnchorHoldRecord> anchorHolds = new List<AnchorHoldRecord>();
        private readonly List<DeferredRequestEntry> deferred = new List<DeferredRequestEntry>();
        private readonly Func<float> timeProvider;
        private int nextId = 1;
        private ToastSettings settings;
        private IToastTextResolver resolver;
        private IToastPresenter presenter;
        private bool warnedMissingPresenter;
        private float nextAllowedShowTime;

        public ToastManager() : this(null)
        {
        }

        public ToastManager(Func<float> timeProvider)
        {
            this.timeProvider = timeProvider;
        }

        public int ActiveCount => active.Count;
        public int QueuedCount => queued.Count;
        public int DeferredCount => deferred.Count;

        public event Action<ToastHandle> ToastShown;
        public event Action<ToastHandle> ToastRefreshed;
        public event Action<ToastHandle, ToastDismissReason> ToastDismissed;
        public event Action<ToastAnchor, ToastAnchorHoldSnapshot> AnchorHoldStateChanged;

        public void Configure(ToastSettings toastSettings, IToastTextResolver textResolver, IToastPresenter toastPresenter)
        {
            settings = toastSettings;
            resolver = textResolver;
            presenter = toastPresenter;
            warnedMissingPresenter = false;
            nextAllowedShowTime = 0f;
        }

        public ToastHandle Show(ToastRequest request)
        {
            if (request == null || !request.HasText) return null;
            EnsureSettings();
            if (presenter == null && Application.isPlaying)
                ToastRuntimeBootstrap.EnsurePresenter(settings);

            var now = Now();
            if (TryHandleAnchorHold(request, now))
                return null;

            var duplicate = FindDuplicate(request);
            if (duplicate != null)
                return HandleDuplicate(duplicate, request);

            if (ShouldDelayForInterval(now))
                return QueueNew(request);

            if (active.Count >= settings.MaxVisible)
                return HandleOverflow(request, now);

            return ShowNow(CreateHandle(request), now);
        }

        public ToastAnchorHold HoldAnchor(ToastAnchor anchor, ToastAnchorHoldOptions? options = null)
        {
            var record = new AnchorHoldRecord
            {
                Anchor = anchor,
                Options = options ?? ToastAnchorHoldOptions.Default
            };
            anchorHolds.Add(record);
            NotifyAnchorHoldStateChanged(anchor);
            return new ToastAnchorHold(anchor, replay => ReleaseAnchorHold(record, replay));
        }

        public bool IsAnchorHeld(ToastAnchor anchor)
        {
            for (int i = 0; i < anchorHolds.Count; i++)
            {
                if (anchorHolds[i].Anchor == anchor)
                    return true;
            }

            return false;
        }

        public bool IsRequestSuppressedByHold(ToastRequest request)
        {
            if (request == null || anchorHolds.Count == 0) return false;
            for (int i = 0; i < anchorHolds.Count; i++)
            {
                var record = anchorHolds[i];
                if (record.Anchor == request.Anchor && record.Options.Covers(request))
                    return true;
            }

            return false;
        }

        public bool HasPiercingVisibleToast(ToastAnchor anchor)
        {
            if (!IsAnchorHeld(anchor)) return false;
            for (int i = 0; i < active.Count; i++)
            {
                var req = active[i].Request;
                if (req.Anchor == anchor && !IsRequestSuppressedByHold(req))
                    return true;
            }

            return false;
        }

        public ToastAnchorHoldSnapshot GetAnchorHoldSnapshot(ToastAnchor anchor)
        {
            int count = 0;
            bool hideNonPiercing = false;
            Vector2 piercingOffset = Vector2.zero;
            int piercingSortingOrder = 0;

            for (int i = 0; i < anchorHolds.Count; i++)
            {
                var record = anchorHolds[i];
                if (record.Anchor != anchor) continue;
                count++;
                if (record.Options.HideNonPiercingVisible)
                    hideNonPiercing = true;
                if (record.Options.PiercingOffset.sqrMagnitude > piercingOffset.sqrMagnitude)
                    piercingOffset = record.Options.PiercingOffset;
                if (record.Options.PiercingSortingOrderOverride > piercingSortingOrder)
                    piercingSortingOrder = record.Options.PiercingSortingOrderOverride;
            }

            bool hasPiercing = count > 0 && HasPiercingVisibleToast(anchor);
            return new ToastAnchorHoldSnapshot(anchor, count, hideNonPiercing, hasPiercing, piercingOffset, piercingSortingOrder);
        }

        public void ClearDeferred(ToastAnchor? anchor = null)
        {
            if (!anchor.HasValue)
            {
                deferred.Clear();
                return;
            }

            for (int i = deferred.Count - 1; i >= 0; i--)
            {
                if (deferred[i].Request.Anchor == anchor.Value)
                    deferred.RemoveAt(i);
            }
        }

        public void ClearAllHolds()
        {
            if (anchorHolds.Count == 0) return;
            var affected = new HashSet<ToastAnchor>();
            for (int i = 0; i < anchorHolds.Count; i++)
                affected.Add(anchorHolds[i].Anchor);
            anchorHolds.Clear();
            deferred.Clear();
            foreach (var anchor in affected)
                NotifyAnchorHoldStateChanged(anchor);
        }

        internal void Tick(float unscaledTime)
        {
            TryDrainQueue(unscaledTime);
        }

        public void ClearAll()
        {
            deferred.Clear();

            while (queued.Count > 0)
                CompleteDismiss(queued.Dequeue(), ToastDismissReason.Cleared, false);

            for (int i = active.Count - 1; i >= 0; i--)
                DismissInternal(active[i], ToastDismissReason.Cleared);

            presenter?.ClearAll();
            NotifyAllHeldAnchors();
        }

        public void ClearGroup(string groupKey)
        {
            if (string.IsNullOrWhiteSpace(groupKey)) return;
            RemoveDeferredGroup(groupKey);
            DismissQueuedGroup(groupKey);

            for (int i = active.Count - 1; i >= 0; i--)
            {
                if (string.Equals(active[i].Request.GroupKey, groupKey, StringComparison.Ordinal))
                    DismissInternal(active[i], ToastDismissReason.Cleared);
            }
        }

        private ToastHandle ShowNow(ToastRequest request)
        {
            return ShowNow(CreateHandle(request), Now());
        }

        private ToastHandle ShowNow(ToastHandle handle, float unscaledTime)
        {
            if (handle == null || handle.IsDismissed) return null;
            active.Add(handle);
            nextAllowedShowTime = unscaledTime + settings.ShowInterval;

            if (presenter != null)
                presenter.ShowToast(handle, ResolveText(handle.Request), ResolveStyle(handle.Request), ResolveTimings(handle.Request));
            else
                WarnMissingPresenter();

            Reposition();
            if (IsAnchorHeld(handle.Request.Anchor))
                NotifyAnchorHoldStateChanged(handle.Request.Anchor);
            ToastShown?.Invoke(handle);
            return handle;
        }

        private ToastHandle HandleOverflow(ToastRequest incoming, float unscaledTime)
        {
            switch (settings.OverflowPolicy)
            {
                case ToastOverflowPolicy.DropIncoming:
                    return null;
                case ToastOverflowPolicy.Queue:
                    return QueueNew(incoming);
                case ToastOverflowPolicy.ReplaceLowestPriority:
                    var lowest = FindLowestPriority();
                    if (lowest != null && lowest.Request.Priority <= incoming.Priority)
                    {
                        DismissInternal(lowest, ToastDismissReason.Overflow, false);
                        return ShowNow(CreateHandle(incoming), unscaledTime);
                    }
                    return null;
                case ToastOverflowPolicy.DropOldest:
                default:
                    if (active.Count > 0) DismissInternal(active[0], ToastDismissReason.Overflow, false);
                    return ShowNow(CreateHandle(incoming), unscaledTime);
            }
        }

        private ToastHandle HandleDuplicate(ToastHandle existing, ToastRequest request)
        {
            switch (settings.DuplicatePolicy)
            {
                case ToastDuplicatePolicy.IgnoreDuplicate:
                    return existing;
                case ToastDuplicatePolicy.ReplaceExisting:
                    DismissInternal(existing, ToastDismissReason.Replaced, false);
                    return Show(request);
                case ToastDuplicatePolicy.RefreshExisting:
                    UnregisterDedupe(existing);
                    existing.ReplaceRequest(request);
                    RegisterDedupe(existing);
                    if (active.Contains(existing))
                    {
                        presenter?.RefreshToast(existing, ResolveText(request), ResolveStyle(request), ResolveTimings(request));
                        ToastRefreshed?.Invoke(existing);
                    }
                    return existing;
                case ToastDuplicatePolicy.StackDuplicate:
                default:
                    return Show(request);
            }
        }

        private ToastHandle FindDuplicate(ToastRequest request)
        {
            if (settings.DuplicatePolicy == ToastDuplicatePolicy.StackDuplicate) return null;
            if (string.IsNullOrWhiteSpace(request.DedupeKey)) return null;
            return dedupeLookup.TryGetValue(request.DedupeKey, out var handle) ? handle : null;
        }

        private ToastHandle FindLowestPriority()
        {
            ToastHandle lowest = null;
            for (int i = 0; i < active.Count; i++)
            {
                if (lowest == null || active[i].Request.Priority < lowest.Request.Priority)
                    lowest = active[i];
            }

            return lowest;
        }

        private void DismissInternal(ToastHandle handle, ToastDismissReason reason)
        {
            DismissInternal(handle, reason, true);
        }

        private void DismissInternal(ToastHandle handle, ToastDismissReason reason, bool drainQueue)
        {
            if (handle == null) return;
            var anchor = handle.Request.Anchor;
            if (active.Remove(handle))
            {
                CompleteDismiss(handle, reason, true);
                Reposition();
                if (IsAnchorHeld(anchor))
                    NotifyAnchorHoldStateChanged(anchor);
                if (drainQueue)
                    TryDrainQueue(Now());
                return;
            }

            if (RemoveQueued(handle))
                CompleteDismiss(handle, reason, false);
        }

        private bool ShouldDelayForInterval(float unscaledTime)
        {
            return settings.OverflowPolicy == ToastOverflowPolicy.Queue
                   && settings.ShowInterval > 0f
                   && active.Count > 0
                   && unscaledTime < nextAllowedShowTime;
        }

        private ToastHandle QueueNew(ToastRequest incoming)
        {
            if (settings.MaxQueued <= 0) return null;

            var handle = CreateHandle(incoming);
            Enqueue(handle);
            return handle;
        }

        private void Enqueue(ToastHandle handle)
        {
            if (handle == null || handle.IsDismissed) return;
            if (queued.Count >= settings.MaxQueued)
                CompleteDismiss(queued.Dequeue(), ToastDismissReason.Overflow, false);

            queued.Enqueue(handle);
        }

        private void TryDrainQueue(float unscaledTime)
        {
            if (queued.Count == 0 || active.Count >= settings.MaxVisible) return;

            if (settings.ShowInterval > 0f)
            {
                if (active.Count > 0 && nextAllowedShowTime - unscaledTime > 0.0001f) return;
                var next = DequeueFirstEligible();
                if (next != null)
                    ShowNow(next, unscaledTime);
                return;
            }

            while (queued.Count > 0 && active.Count < settings.MaxVisible)
            {
                var next = DequeueFirstEligible();
                if (next == null) break;
                ShowNow(next, unscaledTime);
            }
        }

        private ToastHandle DequeueFirstEligible()
        {
            if (queued.Count == 0) return null;
            if (anchorHolds.Count == 0)
                return queued.Dequeue();

            ToastHandle selected = null;
            int count = queued.Count;
            for (int i = 0; i < count; i++)
            {
                var candidate = queued.Dequeue();
                if (selected == null && !IsRequestSuppressedByHold(candidate.Request))
                {
                    selected = candidate;
                    continue;
                }

                queued.Enqueue(candidate);
            }

            return selected;
        }

        private bool TryHandleAnchorHold(ToastRequest request, float now)
        {
            if (anchorHolds.Count == 0) return false;

            bool covered = false;
            var effectiveMode = ToastAnchorHoldMode.DeferAll;
            float effectiveFreshness = 0f;

            for (int i = 0; i < anchorHolds.Count; i++)
            {
                var record = anchorHolds[i];
                if (record.Anchor != request.Anchor || !record.Options.Covers(request))
                    continue;

                covered = true;
                if (record.Options.Mode == ToastAnchorHoldMode.Drop)
                    effectiveMode = ToastAnchorHoldMode.Drop;
                else if (record.Options.Mode == ToastAnchorHoldMode.DeferLatest && effectiveMode != ToastAnchorHoldMode.Drop)
                    effectiveMode = ToastAnchorHoldMode.DeferLatest;

                if (record.Options.DeferredFreshnessSeconds > 0f)
                {
                    effectiveFreshness = effectiveFreshness <= 0f
                        ? record.Options.DeferredFreshnessSeconds
                        : Mathf.Min(effectiveFreshness, record.Options.DeferredFreshnessSeconds);
                }
            }

            if (!covered) return false;
            if (effectiveMode == ToastAnchorHoldMode.Drop) return true;

            if (effectiveMode == ToastAnchorHoldMode.DeferLatest)
            {
                for (int i = deferred.Count - 1; i >= 0; i--)
                {
                    if (deferred[i].Request.Anchor == request.Anchor)
                        deferred.RemoveAt(i);
                }

                deferred.Add(new DeferredRequestEntry
                {
                    Request = request,
                    EnqueuedAt = now,
                    FreshnessSeconds = effectiveFreshness
                });
                return true;
            }

            if (settings.MaxQueued <= 0) return true;
            while (deferred.Count >= settings.MaxQueued)
                deferred.RemoveAt(0);

            deferred.Add(new DeferredRequestEntry
            {
                Request = request,
                EnqueuedAt = now,
                FreshnessSeconds = effectiveFreshness
            });
            return true;
        }

        private void ReleaseAnchorHold(AnchorHoldRecord record, bool replayDeferred)
        {
            if (!anchorHolds.Remove(record)) return;

            var anchor = record.Anchor;
            NotifyAnchorHoldStateChanged(anchor);

            if (!replayDeferred)
            {
                if (!IsAnchorHeld(anchor))
                    ClearDeferred(anchor);
                return;
            }

            var now = Now();
            List<DeferredRequestEntry> readyToReplay = null;
            for (int i = 0; i < deferred.Count; i++)
            {
                var entry = deferred[i];
                if (entry.Request.Anchor != anchor) continue;
                if (IsRequestSuppressedByHold(entry.Request)) continue;

                readyToReplay ??= new List<DeferredRequestEntry>();
                readyToReplay.Add(entry);
            }

            if (readyToReplay != null)
            {
                for (int i = 0; i < readyToReplay.Count; i++)
                    deferred.Remove(readyToReplay[i]);

                for (int i = 0; i < readyToReplay.Count; i++)
                {
                    var entry = readyToReplay[i];
                    if (entry.FreshnessSeconds > 0f && now - entry.EnqueuedAt > entry.FreshnessSeconds)
                        continue;
                    Show(entry.Request);
                }
            }

            TryDrainQueue(now);
        }

        private void RemoveDeferredGroup(string groupKey)
        {
            for (int i = deferred.Count - 1; i >= 0; i--)
            {
                if (string.Equals(deferred[i].Request.GroupKey, groupKey, StringComparison.Ordinal))
                    deferred.RemoveAt(i);
            }
        }

        private void NotifyAnchorHoldStateChanged(ToastAnchor anchor)
        {
            AnchorHoldStateChanged?.Invoke(anchor, GetAnchorHoldSnapshot(anchor));
        }

        private void NotifyAllHeldAnchors()
        {
            if (anchorHolds.Count == 0 || AnchorHoldStateChanged == null) return;
            var notified = new HashSet<ToastAnchor>();
            for (int i = 0; i < anchorHolds.Count; i++)
            {
                var anchor = anchorHolds[i].Anchor;
                if (notified.Add(anchor))
                    AnchorHoldStateChanged.Invoke(anchor, GetAnchorHoldSnapshot(anchor));
            }
        }

        private float Now()
        {
            return timeProvider != null ? timeProvider() : Time.unscaledTime;
        }

        private void Reposition()
        {
            var anchorCounts = new Dictionary<ToastAnchor, int>();
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var anchor = active[i].Request.Anchor;
                anchorCounts.TryGetValue(anchor, out var anchorIndex);
                anchorCounts[anchor] = anchorIndex + 1;

                var signedIndex = IsBottomAnchor(anchor) ? -anchorIndex : anchorIndex;
                presenter?.RepositionToast(active[i], signedIndex, settings.Spacing);
            }
        }

        private ToastHandle CreateHandle(ToastRequest request)
        {
            var handle = new ToastHandle(nextId++, request, DismissInternal);
            RegisterDedupe(handle);
            return handle;
        }

        private void CompleteDismiss(ToastHandle handle, ToastDismissReason reason, bool wasVisible)
        {
            if (handle == null || handle.IsDismissed) return;

            UnregisterDedupe(handle);
            handle.MarkDismissed();
            if (wasVisible)
                presenter?.DismissToast(handle, reason);

            handle.Request.OnDismissed?.Invoke(handle);
            ToastDismissed?.Invoke(handle, reason);
        }

        private bool RemoveQueued(ToastHandle handle)
        {
            if (handle == null || queued.Count == 0) return false;

            var removed = false;
            var count = queued.Count;
            for (int i = 0; i < count; i++)
            {
                var current = queued.Dequeue();
                if (!removed && current == handle)
                {
                    removed = true;
                    continue;
                }

                queued.Enqueue(current);
            }

            return removed;
        }

        private void DismissQueuedGroup(string groupKey)
        {
            if (queued.Count == 0) return;

            var kept = new Queue<ToastHandle>(queued.Count);
            while (queued.Count > 0)
            {
                var handle = queued.Dequeue();
                if (string.Equals(handle.Request.GroupKey, groupKey, StringComparison.Ordinal))
                    CompleteDismiss(handle, ToastDismissReason.Cleared, false);
                else
                    kept.Enqueue(handle);
            }

            while (kept.Count > 0)
                queued.Enqueue(kept.Dequeue());
        }

        private void RegisterDedupe(ToastHandle handle)
        {
            var key = handle.Request.DedupeKey;
            if (!string.IsNullOrWhiteSpace(key)) dedupeLookup[key] = handle;
        }

        private void UnregisterDedupe(ToastHandle handle)
        {
            var key = handle.Request.DedupeKey;
            if (!string.IsNullOrWhiteSpace(key) && dedupeLookup.TryGetValue(key, out var current) && current == handle)
                dedupeLookup.Remove(key);
        }

        private string ResolveText(ToastRequest request)
        {
            return ToastSettings.ResolveText(request, resolver);
        }

        private ToastStyle ResolveStyle(ToastRequest request)
        {
            var style = settings.GetStyle(request.Severity);
            if (!request.OverrideColor.HasValue)
                return style;

            return new ToastStyle
            {
                Severity = style.Severity,
                BackgroundColor = style.BackgroundColor,
                AccentColor = request.OverrideColor.Value,
                TextColor = style.TextColor,
                Icon = style.Icon,
                Duration = style.Duration
            };
        }

        private ToastAnimationTimings ResolveTimings(ToastRequest request)
        {
            var timings = settings.AnimationTimings;
            timings.holdSeconds = request.Duration >= 0f ? request.Duration : settings.GetDuration(request.Severity);
            return timings;
        }

        private void EnsureSettings()
        {
            if (settings != null) return;
            settings = ScriptableObject.CreateInstance<ToastSettings>();
            settings.ResetToDefaults();
        }

        private static bool IsBottomAnchor(ToastAnchor anchor)
        {
            return anchor == ToastAnchor.BottomLeft
                   || anchor == ToastAnchor.BottomCenter
                   || anchor == ToastAnchor.BottomRight;
        }

        private void WarnMissingPresenter()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (warnedMissingPresenter || !Application.isPlaying) return;
            warnedMissingPresenter = true;
            Debug.LogWarning("[ZeroEngine.Toast] Toast was shown before a ToastRootPresenter was configured. Add ToastRootPresenter to an active UI Canvas.");
#endif
        }
    }

    internal static class ToastRuntimeBootstrap
    {
        private const string RootName = "ZeroEngine Toast Canvas";

        public static void EnsurePresenter(ToastSettings settings)
        {
            if (UnityEngine.Object.FindObjectOfType<ToastRootPresenter>() != null) return;

            var root = new GameObject(RootName, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            UnityEngine.Object.DontDestroyOnLoad(root);

            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;

            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var rootRect = (RectTransform)root.transform;
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;

            var itemPrefab = CreateItemPrefab(root.transform);
            itemPrefab.gameObject.SetActive(false);

            var containers = CreateContainers(root.transform, itemPrefab, prefabLayout: false);
            var presenter = root.AddComponent<ToastRootPresenter>();
            presenter.Configure(settings, containers);
        }

        // Installer and runtime use the same hierarchy. Keep the serialized prefab's
        // original dimensions and child names for existing themes and overrides.
        internal static ToastContainer[] CreateContainers(Transform parent, ToastItemView item, bool prefabLayout) =>
            new[]
            {
                CreateContainer(parent, ToastAnchor.TopCenter, new Vector2(.5f, 1f), new Vector2(0f, -96f), item, prefabLayout),
                CreateContainer(parent, ToastAnchor.TopRight, Vector2.one, new Vector2(-174f, -74f), item, prefabLayout),
                CreateContainer(parent, ToastAnchor.BottomCenter, new Vector2(.5f, 0f), new Vector2(0f, 96f), item, prefabLayout)
            };

        private static ToastContainer CreateContainer(Transform parent, ToastAnchor anchor, Vector2 pivot,
            Vector2 position, ToastItemView itemPrefab, bool prefabLayout)
        {
            string name = anchor.ToString();
            var containerObject = new GameObject(name, typeof(RectTransform), typeof(ToastContainer));
            containerObject.transform.SetParent(parent, false);

            var rect = (RectTransform)containerObject.transform;
            rect.anchorMin = pivot;
            rect.anchorMax = pivot;
            rect.pivot = pivot;
            rect.anchoredPosition = position;
            if (!prefabLayout) rect.sizeDelta = Vector2.zero;

            var container = containerObject.GetComponent<ToastContainer>();
            container.Configure(anchor, rect, itemPrefab);
            return container;
        }

        internal static ToastItemView CreateItemPrefab(Transform parent, bool prefabLayout = false)
        {
            var root = new GameObject("ToastItemView", typeof(RectTransform), typeof(CanvasGroup), typeof(Image), typeof(Button), typeof(ToastItemView));
            if (parent) root.transform.SetParent(parent, false);

            var rect = (RectTransform)root.transform;
            rect.sizeDelta = new Vector2(300f, 100f);

            var background = root.GetComponent<Image>();
            background.color = new Color(0f, 0f, 0f, 0.88235295f);

            var button = root.GetComponent<Button>();
            button.targetGraphic = background;

            var indicatorObject = new GameObject(prefabLayout ? "Accent" : "Indicator", typeof(RectTransform), typeof(Image));
            indicatorObject.transform.SetParent(root.transform, false);
            var indicatorRect = (RectTransform)indicatorObject.transform;
            indicatorRect.anchorMin = new Vector2(0f, 0f);
            indicatorRect.anchorMax = new Vector2(0f, 1f);
            if (!prefabLayout)
            {
                indicatorRect.pivot = new Vector2(0f, 0.5f);
                indicatorRect.anchoredPosition = Vector2.zero;
            }
            indicatorRect.sizeDelta = new Vector2(10f, 0f);
            var indicator = indicatorObject.GetComponent<Image>();
            indicator.color = new Color(1f, 0f, 0.01f, 1f);
            if (!prefabLayout) indicator.raycastTarget = false;

            var textObject = new GameObject(prefabLayout ? "Message" : "Alert Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            textObject.transform.SetParent(root.transform, false);
            var textRect = (RectTransform)textObject.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            float padding = prefabLayout ? 8f : 6f;
            textRect.offsetMin = new Vector2(18f, padding);
            textRect.offsetMax = new Vector2(-12f, -padding);

            var text = textObject.GetComponent<TextMeshProUGUI>();
            text.fontSize = 34f;
            if (!prefabLayout) text.color = Color.white;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.textWrappingMode = TMPro.TextWrappingModes.Normal;
            text.raycastTarget = false;

            var view = root.GetComponent<ToastItemView>();
            view.Configure(root.GetComponent<CanvasGroup>(), background, indicator, null, text, button);
            return view;
        }
    }
}
