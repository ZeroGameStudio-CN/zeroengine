using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.UI.Toast
{
    public sealed class ToastRootPresenter : MonoBehaviour, IToastPresenter
    {
        [SerializeField] private ToastSettings settings;
        [SerializeField] private ToastContainer[] containers;

        private readonly Dictionary<ToastAnchor, ToastContainer> byAnchor = new Dictionary<ToastAnchor, ToastContainer>();
        private readonly Dictionary<ToastAnchor, Vector2> baseAnchoredPositions = new Dictionary<ToastAnchor, Vector2>();
        private readonly HashSet<ToastAnchor> positionOverriddenAnchors = new HashSet<ToastAnchor>();

        private IToastAnchorLayoutProvider layoutProvider;
        private ToastSafeAreaLayoutProvider builtInSafeAreaProvider;
        private bool safeAreaInsetsEnabled;
        private bool hasExplicitBaseSortingOrder;
        private int baseSortingOrder;
        private bool sortingOrderElevated;
        private bool hasTrackedHoldState;
        private bool holdSubscribed;
        private Rect cachedSafeArea;
        private Vector2 cachedScreenSize;
        private Vector2 cachedCanvasSize;

        private void Awake()
        {
            RebuildLookup();
            EnsureHoldSubscription();
            Toast.Configure(settings, null, this);
        }

        private void OnEnable()
        {
            EnsureHoldSubscription();
            if (layoutProvider != null || safeAreaInsetsEnabled || hasTrackedHoldState)
                RefreshAnchorLayouts(force: true);
        }

        public void Configure(ToastSettings toastSettings, ToastContainer[] toastContainers)
        {
            settings = toastSettings;
            containers = toastContainers;
            RebuildLookup();
            EnsureHoldSubscription();
            Toast.Configure(settings, null, this);
            if (layoutProvider != null || safeAreaInsetsEnabled || hasTrackedHoldState)
                RefreshAnchorLayouts(force: true);
        }

        public void SetLayoutProvider(IToastAnchorLayoutProvider provider)
        {
            layoutProvider = provider;
            RefreshAnchorLayouts(force: true);
        }

        public void SetSafeAreaInsetsEnabled(bool enabled, Vector2? edgeMargins = null)
        {
            safeAreaInsetsEnabled = enabled;
            builtInSafeAreaProvider = enabled
                ? new ToastSafeAreaLayoutProvider(edgeMargins)
                : null;
            RefreshAnchorLayouts(force: true);
        }

        public void SetBaseSortingOrder(int sortingOrder)
        {
            hasExplicitBaseSortingOrder = true;
            baseSortingOrder = sortingOrder;
            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null && !sortingOrderElevated)
                canvas.sortingOrder = sortingOrder;
            RefreshAnchorLayouts(force: true);
        }

        public bool TryGetExactContainer(ToastAnchor anchor, out ToastContainer container)
        {
            return byAnchor.TryGetValue(anchor, out container) && container != null;
        }

        public void RefreshAnchorLayouts(bool force = false)
        {
            if (byAnchor.Count == 0) return;

            var canvas = GetComponentInParent<Canvas>();
            var canvasRectTransform = canvas != null ? canvas.transform as RectTransform : transform as RectTransform;
            Rect canvasRect = canvasRectTransform != null ? canvasRectTransform.rect : new Rect(0f, 0f, Screen.width, Screen.height);
            Vector2 screenSize = new Vector2(Mathf.Max(1f, Screen.width), Mathf.Max(1f, Screen.height));
            Rect safeArea = Screen.safeArea;
            if (safeArea.width <= 1f || safeArea.height <= 1f)
                safeArea = new Rect(0f, 0f, screenSize.x, screenSize.y);

            if (!force && safeArea == cachedSafeArea && screenSize == cachedScreenSize && canvasRect.size == cachedCanvasSize)
                return;

            cachedSafeArea = safeArea;
            cachedScreenSize = screenSize;
            cachedCanvasSize = canvasRect.size;

            var activeProvider = layoutProvider ?? (safeAreaInsetsEnabled ? builtInSafeAreaProvider : null);
            bool anyHeld = false;
            int maxPiercingSortingOrder = 0;

            foreach (var pair in byAnchor)
            {
                var anchor = pair.Key;
                var container = pair.Value;
                if (container == null) continue;

                var rect = container.transform as RectTransform;
                if (rect == null) continue;

                var holdState = Toast.Runtime.GetAnchorHoldSnapshot(anchor);
                if (holdState.IsHeld) anyHeld = true;
                if (holdState.ShouldApplyPiercingLayout && holdState.PiercingSortingOrderOverride > maxPiercingSortingOrder)
                    maxPiercingSortingOrder = holdState.PiercingSortingOrderOverride;

                if (!baseAnchoredPositions.TryGetValue(anchor, out var basePos))
                {
                    basePos = rect.anchoredPosition;
                    baseAnchoredPositions[anchor] = basePos;
                }

                float alpha = holdState.ShouldHideContainer ? 0f : 1f;
                bool blocksRaycasts = !holdState.ShouldHideContainer;

                if (activeProvider != null)
                {
                    var context = new ToastAnchorLayoutContext(anchor, safeArea, screenSize, canvasRect, basePos, holdState);
                    if (activeProvider.TryResolveAnchorPlacement(in context, out var placement))
                    {
                        rect.anchoredPosition = placement.AnchoredPosition;
                        if (placement.Pivot.HasValue)
                            rect.pivot = placement.Pivot.Value;
                        positionOverriddenAnchors.Add(anchor);
                        alpha = placement.AlphaMultiplier;
                        blocksRaycasts = placement.BlocksRaycasts;
                    }
                    else if (positionOverriddenAnchors.Remove(anchor))
                    {
                        rect.anchoredPosition = basePos;
                    }
                }
                else if (holdState.ShouldApplyPiercingLayout && holdState.PiercingOffset != Vector2.zero)
                {
                    rect.anchoredPosition = basePos + holdState.PiercingOffset;
                    positionOverriddenAnchors.Add(anchor);
                }
                else if (positionOverriddenAnchors.Remove(anchor))
                {
                    rect.anchoredPosition = basePos;
                }

                ApplyContainerVisibility(container, alpha, blocksRaycasts);
            }

            hasTrackedHoldState = anyHeld;
            ApplySortingOrder(canvas, maxPiercingSortingOrder);
        }

        private void OnDisable()
        {
            ReleaseHoldSubscription();
            Toast.ClearAll();
        }

        private void OnDestroy()
        {
            ReleaseHoldSubscription();
        }

        private void EnsureHoldSubscription()
        {
            if (holdSubscribed) return;
            Toast.Runtime.AnchorHoldStateChanged += HandleAnchorHoldStateChanged;
            holdSubscribed = true;
        }

        private void ReleaseHoldSubscription()
        {
            if (!holdSubscribed) return;
            Toast.Runtime.AnchorHoldStateChanged -= HandleAnchorHoldStateChanged;
            holdSubscribed = false;
        }

        private void Update()
        {
            Toast.Runtime.Tick(Time.unscaledTime);
        }

        private void LateUpdate()
        {
            if (layoutProvider != null || safeAreaInsetsEnabled || hasTrackedHoldState)
                RefreshAnchorLayouts(force: false);
        }

        public void RebuildLookup()
        {
            byAnchor.Clear();
            baseAnchoredPositions.Clear();
            positionOverriddenAnchors.Clear();
            if (containers == null) return;

            for (int i = 0; i < containers.Length; i++)
            {
                var container = containers[i];
                if (container == null) continue;
                byAnchor[container.Anchor] = container;
                if (container.transform is RectTransform rect)
                    baseAnchoredPositions[container.Anchor] = rect.anchoredPosition;
            }

            if (!hasExplicitBaseSortingOrder)
            {
                var canvas = GetComponentInParent<Canvas>();
                if (canvas != null)
                    baseSortingOrder = canvas.sortingOrder;
            }
        }

        public void ShowToast(ToastHandle handle, string resolvedText, ToastStyle style, ToastAnimationTimings timings)
        {
            if (handle == null) return;
            if (TryGetContainer(handle.Request.Anchor, out var container))
                container.ShowToast(handle, resolvedText, style, timings);
        }

        public void RefreshToast(ToastHandle handle, string resolvedText, ToastStyle style, ToastAnimationTimings timings)
        {
            if (handle == null) return;
            if (!TryGetContainer(handle.Request.Anchor, out var target)) return;

            if (target.HasToast(handle))
            {
                target.RefreshToast(handle, resolvedText, style, timings);
                return;
            }

            foreach (var container in byAnchor.Values)
            {
                if (container != null && container.HasToast(handle))
                    container.DismissToast(handle, ToastDismissReason.Replaced);
            }

            target.ShowToast(handle, resolvedText, style, timings);
        }

        public void DismissToast(ToastHandle handle, ToastDismissReason reason)
        {
            if (handle == null) return;
            foreach (var container in byAnchor.Values)
                container?.DismissToast(handle, reason);
        }

        public void RepositionToast(ToastHandle handle, int index, float spacing)
        {
            if (handle == null) return;
            if (TryGetContainer(handle.Request.Anchor, out var container))
                container.RepositionToast(handle, index, spacing);
        }

        public void ClearAll()
        {
            foreach (var container in byAnchor.Values)
                container?.ClearAll();
        }

        private void HandleAnchorHoldStateChanged(ToastAnchor anchor, ToastAnchorHoldSnapshot snapshot)
        {
            RefreshAnchorLayouts(force: true);
        }

        private static void ApplyContainerVisibility(ToastContainer container, float alpha, bool blocksRaycasts)
        {
            var group = container.GetComponent<CanvasGroup>();
            bool needsNonDefault = alpha < 0.999f || !blocksRaycasts;
            if (group == null && !needsNonDefault) return;
            if (group == null)
                group = container.gameObject.AddComponent<CanvasGroup>();

            group.alpha = alpha;
            group.blocksRaycasts = blocksRaycasts;
            group.interactable = blocksRaycasts;
        }

        private void ApplySortingOrder(Canvas canvas, int maxPiercingSortingOrder)
        {
            if (canvas == null) return;
            if (maxPiercingSortingOrder > 0)
            {
                if (!hasExplicitBaseSortingOrder && !sortingOrderElevated)
                    baseSortingOrder = canvas.sortingOrder;
                int desired = Mathf.Max(baseSortingOrder, maxPiercingSortingOrder);
                if (canvas.sortingOrder != desired)
                    canvas.sortingOrder = desired;
                sortingOrderElevated = true;
            }
            else if (sortingOrderElevated)
            {
                canvas.sortingOrder = baseSortingOrder;
                sortingOrderElevated = false;
            }
        }

        private bool TryGetContainer(ToastAnchor anchor, out ToastContainer container)
        {
            if (byAnchor.TryGetValue(anchor, out container) && container != null) return true;
            if (byAnchor.TryGetValue(ToastAnchor.TopRight, out container) && container != null) return true;
            foreach (var pair in byAnchor)
            {
                if (pair.Value == null) continue;
                container = pair.Value;
                return true;
            }

            container = null;
            return false;
        }
    }
}
