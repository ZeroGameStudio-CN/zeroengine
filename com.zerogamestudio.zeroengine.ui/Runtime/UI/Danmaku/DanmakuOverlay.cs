using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.UI;

namespace ZeroEngine.UI.Danmaku
{
    /// <summary>
    /// Standalone or prefab-hosted danmaku overlay driven by a single batched <see cref="Update"/> loop and
    /// <see cref="ObjectPool{T}"/>. Supports SafeArea and viewport resize track retirement, unscaled/scaled clocks,
    /// bounded pending queue draining, and offline/standalone display with zero per-frame allocations once warmed.
    /// </summary>
    public sealed class DanmakuOverlay : MonoBehaviour
    {
        [SerializeField] private RectTransform container;
        [SerializeField] private DanmakuItemView itemPrefab;
        [SerializeField] private TMP_FontAsset defaultFontAsset;
        [SerializeField] private DanmakuSettings settings = new DanmakuSettings();
        [SerializeField] private bool isEnabled = true;

        private DanmakuTrackScheduler scheduler;
        private ObjectPool<DanmakuItemView> pool;
        private DanmakuItemView measurementScratchView;

        private readonly Dictionary<int, DanmakuItemView> activeViews = new Dictionary<int, DanmakuItemView>(64);
        private readonly List<int> retiredIdsBuffer = new List<int>(32);
        private readonly List<DanmakuPlacement> spawnedBuffer = new List<DanmakuPlacement>(32);

        private Rect? safeAreaOverrideNormalized;
        private Vector2 lastContainerSize;
        private Rect lastScreenSafeArea;
        private int lastScreenWidth;
        private int lastScreenHeight;
        private bool initialized;

        /// <summary>Optional deterministic delta-time provider for tests or custom clocks.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        /// <summary>Optional custom width measurer override (primarily for deterministic EditMode/PlayMode tests).</summary>
        public Func<DanmakuMessage, float> WidthMeasurerOverride { get; set; }

        public bool IsEnabled => isEnabled;
        public int ActiveCount => scheduler != null ? scheduler.ActiveCount : 0;
        public int PendingCount => scheduler != null ? scheduler.PendingCount : 0;
        public int PoolInactiveCount => pool != null ? pool.CountInactive : 0;
        public DanmakuSettings Settings => scheduler != null ? scheduler.Settings : settings;
        public DanmakuTrackScheduler Scheduler
        {
            get
            {
                EnsureInitialized();
                return scheduler;
            }
        }

        /// <summary>Creates a self-contained overlay Canvas + <see cref="DanmakuOverlay"/> ready for immediate use.</summary>
        public static DanmakuOverlay CreateStandalone(
            DanmakuSettings customSettings = null,
            string name = "ZeroEngine_DanmakuOverlay",
            int sortingOrder = 500)
        {
            var go = new GameObject(string.IsNullOrEmpty(name) ? "ZeroEngine_DanmakuOverlay" : name,
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler));

            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;

            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var overlay = go.AddComponent<DanmakuOverlay>();
            overlay.container = (RectTransform)go.transform;
            if (customSettings != null)
                overlay.settings = customSettings.Clone();
            overlay.EnsureInitialized();
            return overlay;
        }

        /// <summary>Configures container, optional prefab, and optional settings before first use.</summary>
        public void Configure(RectTransform targetContainer, DanmakuItemView prefab = null, DanmakuSettings customSettings = null)
        {
            container = targetContainer != null ? targetContainer : (RectTransform)transform;
            itemPrefab = prefab;
            if (customSettings != null)
            {
                settings = customSettings.Clone();
                if (scheduler != null)
                {
                    retiredIdsBuffer.Clear();
                    scheduler.ApplySettings(settings, retiredIdsBuffer);
                    ReleaseViewsByIds(retiredIdsBuffer);
                }
            }
            EnsureInitialized();
            RefreshViewport(force: true);
        }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void OnEnable()
        {
            EnsureInitialized();
            RefreshViewport(force: true);
        }

        private void OnDisable()
        {
            ClearAll();
        }

        private void OnDestroy()
        {
            ClearAll();
            if (pool != null)
                pool.Clear();
            if (measurementScratchView != null)
            {
                if (Application.isPlaying)
                    Destroy(measurementScratchView.gameObject);
                else
                    DestroyImmediate(measurementScratchView.gameObject);
                measurementScratchView = null;
            }
        }

        private void OnRectTransformDimensionsChange()
        {
            if (initialized && isActiveAndEnabled)
                RefreshViewport(force: true);
        }

        private void Update()
        {
            if (!initialized || !isEnabled)
                return;

            RefreshViewport(force: false);

            float dt;
            if (DeltaTimeProvider != null)
                dt = DeltaTimeProvider();
            else
                dt = scheduler.Settings.ClockMode == DanmakuClockMode.Unscaled ? Time.unscaledDeltaTime : Time.deltaTime;

            Step(dt);
        }

        /// <summary>Enables or disables danmaku display. Disabling immediately clears and returns all active items to the pool.</summary>
        public void SetEnabled(bool enabled)
        {
            isEnabled = enabled;
            if (!isEnabled)
                ClearAll();
        }

        /// <summary>Toggles danmaku enabled state.</summary>
        public void ToggleEnabled()
        {
            SetEnabled(!isEnabled);
        }

        /// <summary>Updates playback speed (0 pauses active motion and pending draining).</summary>
        public void SetPlaybackSpeed(float speed)
        {
            EnsureInitialized();
            scheduler.SetPlaybackSpeed(speed);
        }

        /// <summary>
        /// Sets an optional normalized safe-area rect in <c>[0, 1]</c> (overrides <see cref="Screen.safeArea"/>).
        /// Pass <c>null</c> to revert to live <see cref="Screen.safeArea"/>.
        /// </summary>
        public void SetSafeAreaOverride(Rect? normalizedSafeArea)
        {
            safeAreaOverrideNormalized = normalizedSafeArea;
            if (initialized)
                RefreshViewport(force: true);
        }

        /// <summary>Prewarms <paramref name="count"/> pooled item views so subsequent emissions avoid runtime instantiation.</summary>
        public void Prewarm(int count)
        {
            EnsureInitialized();
            int clamped = Mathf.Clamp(count, 0, scheduler.Settings.MaxActiveItems);
            if (clamped <= 0) return;

            var temp = ListPool<DanmakuItemView>.Get();
            try
            {
                for (int i = 0; i < clamped; i++)
                    temp.Add(pool.Get());
                for (int i = 0; i < temp.Count; i++)
                    pool.Release(temp[i]);
            }
            finally
            {
                ListPool<DanmakuItemView>.Release(temp);
            }
        }

        /// <summary>Submits a plain-text scrolling danmaku with default color and <c>richText = false</c>.</summary>
        public bool Enqueue(string text)
        {
            return Enqueue(new DanmakuMessage(text));
        }

        /// <summary>Submits a colored plain-text scrolling danmaku with <c>richText = false</c>.</summary>
        public bool Enqueue(string text, Color color)
        {
            return Enqueue(new DanmakuMessage(text, color));
        }

        /// <summary>
        /// Submits a structured <see cref="DanmakuMessage"/>. Returns <c>true</c> if admitted immediately or queued.
        /// </summary>
        public bool Enqueue(in DanmakuMessage message)
        {
            if (!isEnabled || !message.HasText)
                return false;

            EnsureInitialized();
            RefreshViewport(force: false);

            float measuredWidth = MeasureMessageWidth(in message);
            if (!DanmakuSettings.IsFinitePositive(measuredWidth))
                return false;

            bool admitted = scheduler.TrySubmit(in message, measuredWidth, out DanmakuPlacement placement, out bool queued, out int displacedId);
            if (displacedId != 0)
                ReleaseView(displacedId);

            if (admitted)
            {
                SpawnViewForPlacement(in placement);
                return true;
            }

            return queued;
        }

        /// <summary>Advances the scheduler and updates all active item positions in a single allocation-free batch.</summary>
        public void Step(float deltaTime)
        {
            if (!initialized || !isEnabled)
                return;

            retiredIdsBuffer.Clear();
            spawnedBuffer.Clear();
            scheduler.Step(deltaTime, retiredIdsBuffer, spawnedBuffer);

            ReleaseViewsByIds(retiredIdsBuffer);

            for (int i = 0; i < spawnedBuffer.Count; i++)
            {
                DanmakuPlacement placement = spawnedBuffer[i];
                SpawnViewForPlacement(in placement);
            }

            int activeCount = scheduler.ActiveCount;
            for (int i = 0; i < activeCount; i++)
            {
                DanmakuActiveItemState state = scheduler.GetActiveStateAt(i);
                if (activeViews.TryGetValue(state.ItemId, out DanmakuItemView view) && view != null)
                    view.SetPosition(state.CurrentX, state.Y);
            }
        }

        /// <summary>Clears all active and queued danmaku and returns every active view to the pool.</summary>
        public void ClearAll()
        {
            if (!initialized)
                return;

            retiredIdsBuffer.Clear();
            scheduler.ClearAll(retiredIdsBuffer);
            ReleaseViewsByIds(retiredIdsBuffer);
            activeViews.Clear();
        }

        private void EnsureInitialized()
        {
            if (initialized)
                return;

            if (container == null)
                container = (RectTransform)transform;

            if (settings == null)
                settings = new DanmakuSettings();
            settings.SanitizeInPlace();

            scheduler = new DanmakuTrackScheduler(settings);
            pool = new ObjectPool<DanmakuItemView>(
                createFunc: CreatePooledItem,
                actionOnGet: null,
                actionOnRelease: OnReleasePooledItem,
                actionOnDestroy: OnDestroyPooledItem,
                collectionCheck: false,
                defaultCapacity: Math.Min(16, settings.MaxActiveItems),
                maxSize: Math.Max(16, settings.MaxActiveItems));

            initialized = true;
            RefreshViewport(force: true);
        }

        private DanmakuItemView CreatePooledItem()
        {
            DanmakuItemView instance;
            if (itemPrefab != null)
            {
                instance = Instantiate(itemPrefab, container, false);
            }
            else
            {
                instance = DanmakuItemView.CreateDefault(container, defaultFontAsset);
            }

            instance.ResetForPool();
            return instance;
        }

        private static void OnReleasePooledItem(DanmakuItemView view)
        {
            if (view != null)
                view.ResetForPool();
        }

        private static void OnDestroyPooledItem(DanmakuItemView view)
        {
            if (view != null)
            {
                if (Application.isPlaying)
                    Destroy(view.gameObject);
                else
                    DestroyImmediate(view.gameObject);
            }
        }

        private float MeasureMessageWidth(in DanmakuMessage message)
        {
            if (WidthMeasurerOverride != null)
                return WidthMeasurerOverride(message);

            if (measurementScratchView == null)
            {
                measurementScratchView = CreatePooledItem();
                measurementScratchView.name = "DanmakuMeasureScratch";
            }

            return measurementScratchView.MeasurePreferredWidth(in message, scheduler.Settings.DefaultFontSize);
        }

        private void SpawnViewForPlacement(in DanmakuPlacement placement)
        {
            DanmakuItemView view = pool.Get();
            view.ApplyPlacement(in placement, scheduler.Settings.DefaultFontSize, scheduler.Settings.TrackHeight);
            activeViews[placement.ItemId] = view;
        }

        private void ReleaseViewsByIds(List<int> ids)
        {
            for (int i = 0; i < ids.Count; i++)
                ReleaseView(ids[i]);
        }

        private void ReleaseView(int itemId)
        {
            if (activeViews.TryGetValue(itemId, out DanmakuItemView view))
            {
                activeViews.Remove(itemId);
                if (view != null)
                    pool.Release(view);
            }
        }

        private void RefreshViewport(bool force)
        {
            if (container == null || scheduler == null)
                return;

            Vector2 size = container.rect.size;
            Rect screenSafe = Screen.safeArea;
            int sw = Screen.width;
            int sh = Screen.height;

            if (!force &&
                Mathf.Approximately(size.x, lastContainerSize.x) &&
                Mathf.Approximately(size.y, lastContainerSize.y) &&
                sw == lastScreenWidth &&
                sh == lastScreenHeight &&
                screenSafe == lastScreenSafeArea)
            {
                return;
            }

            lastContainerSize = size;
            lastScreenWidth = sw;
            lastScreenHeight = sh;
            lastScreenSafeArea = screenSafe;

            float topInset = 0f;
            float bottomInset = 0f;
            float leftInset = 0f;
            float rightInset = 0f;

            if (scheduler.Settings.UseSafeArea && size.x > 0f && size.y > 0f)
            {
                Rect norm;
                if (safeAreaOverrideNormalized.HasValue)
                {
                    norm = safeAreaOverrideNormalized.Value;
                }
                else if (sw > 0 && sh > 0)
                {
                    norm = new Rect(
                        screenSafe.xMin / sw,
                        screenSafe.yMin / sh,
                        screenSafe.width / sw,
                        screenSafe.height / sh);
                }
                else
                {
                    norm = new Rect(0f, 0f, 1f, 1f);
                }

                float xMin = Mathf.Clamp01(norm.xMin);
                float xMax = Mathf.Clamp01(norm.xMax);
                float yMin = Mathf.Clamp01(norm.yMin);
                float yMax = Mathf.Clamp01(norm.yMax);

                leftInset = xMin * size.x;
                rightInset = (1f - xMax) * size.x;
                bottomInset = yMin * size.y;
                topInset = (1f - yMax) * size.y;
            }

            retiredIdsBuffer.Clear();
            scheduler.UpdateViewport(size.x, size.y, topInset, bottomInset, leftInset, rightInset, retiredIdsBuffer);
            ReleaseViewsByIds(retiredIdsBuffer);

            int activeCount = scheduler.ActiveCount;
            for (int i = 0; i < activeCount; i++)
            {
                DanmakuActiveItemState state = scheduler.GetActiveStateAt(i);
                if (activeViews.TryGetValue(state.ItemId, out DanmakuItemView view) && view != null)
                    view.SetPosition(state.CurrentX, state.Y);
            }
        }
    }
}
