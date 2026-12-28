using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using ZeroEngine.GameFeel;
using ZeroEngine.Render;

namespace ZeroEngine.FloatingText
{
    /// <summary>Merge style key: a consumer-defined style id plus a variant (for example damage type and critical).</summary>
    public readonly struct FloatingTextMergeStyle : IEquatable<FloatingTextMergeStyle>
    {
        public readonly int Style, Variant;
        public FloatingTextMergeStyle(int style, int variant = 0) { Style = style; Variant = variant; }
        public bool Equals(FloatingTextMergeStyle other) => Style == other.Style && Variant == other.Variant;
        public override bool Equals(object obj) => obj is FloatingTextMergeStyle other && Equals(other);
        public override int GetHashCode() => (Style * 397) ^ Variant;
    }

    /// <summary>
    /// Unity composition root for floating text: owns the GameFeel pipeline and the batched renderer, drives
    /// layout once per frame and submits geometry to DynamicMeshBatch. Clocks, camera and target lifetimes are
    /// injectable so gameplay pause and pooled targets behave like the host game.
    /// </summary>
    [DefaultExecutionOrder(31850)]
    [AddComponentMenu("ZeroEngine/Floating Text System")]
    public sealed class FloatingTextSystem : MonoBehaviour
    {
        private static FloatingTextSystem instance;

        [SerializeField, Tooltip("可选系统级配置资产；设置后布局/安全边距实时同步并支持 PlayMode 热调。")]
        private FloatingTextProfile profile;
        [SerializeField] private FloatingTextLayoutSettings layout = new();
        [SerializeField, Min(0f), Tooltip("屏幕安全边距（1080p 参考像素）。")]
        private float safeMarginPixels = 24f;
        [SerializeField, Min(1)] private int initialCapacity = 256;
        [SerializeField, Min(1)] private int maxCapacity = 1024;
        [SerializeField] private bool clearOnSceneUnload = true;

        private FloatingTextRenderer renderer;
        private FloatingTextPipeline<object, FloatingTextMergeStyle, object, FloatingTextRequest> pipeline;
        private Action submit;
        private FloatingTextProfile appliedProfile;
        private int appliedProfileVersion;

        /// <summary>Camera used for projection; null falls back to Camera.main.</summary>
        public Camera Camera { get; set; }
        public Func<double> ScaledClock { get; set; }
        public Func<double> UnscaledClock { get; set; }
        /// <summary>Captures a target lifetime token (boxed once per target state); merges stop when
        /// <see cref="IsLifetimeCurrent"/> rejects it. Destroyed Unity objects are always rejected.</summary>
        public Func<object, object> CaptureLifetime { get; set; }
        public Func<object, object, bool> IsLifetimeCurrent { get; set; }

        public static FloatingTextSystem Instance => instance;
        public FloatingTextProfile Profile
        {
            get => profile;
            set { profile = value; SyncProfile(); }
        }
        public FloatingTextLayoutSettings Layout => layout;
        public float SafeMarginPixels { get => safeMarginPixels; set => safeMarginPixels = Mathf.Max(0f, value); }
        public int ActiveCount => renderer?.ActiveCount ?? 0;
        public FloatingTextRenderer Renderer => EnsureRuntime().renderer;
        public long Requests => pipeline?.Requests ?? 0;
        public long MergedRequests => pipeline?.MergedRequests ?? 0;
        public long GeometryBuilds => renderer?.GeometryBuilds ?? 0;
        public long GeometryHashSkips => renderer?.GeometryHashSkips ?? 0;
        public long CapacityGrowths => renderer?.CapacityGrowths ?? 0;

        /// <summary>Prewarms internal renderer buffers and geometry wrappers up to <paramref name="capacity"/>.</summary>
        public void Prewarm(int capacity)
        {
            EnsureRuntime();
            renderer.EnsureCapacity(capacity, prewarmGeometry: true);
        }

        /// <summary>Binds a <see cref="FloatingTextProfile"/> and immediately copies its layout and safe margin.</summary>
        public void ApplyProfile(FloatingTextProfile source)
        {
            profile = source;
            appliedProfile = null;
            appliedProfileVersion = 0;
            SyncProfile();
        }

        private void SyncProfile()
        {
            if (!profile) { appliedProfile = null; appliedProfileVersion = 0; return; }
            if (ReferenceEquals(appliedProfile, profile) && appliedProfileVersion == profile.Version) return;
            profile.ApplyLayoutTo(layout);
            if (renderer != null) profile.ApplyCrowdTo(renderer.Crowd);
            safeMarginPixels = Mathf.Max(0f, profile.SafeMarginPixels);
            if (renderer == null)
            {
                initialCapacity = Mathf.Max(16, profile.InitialCapacity);
                maxCapacity = Mathf.Max(initialCapacity, profile.MaxCapacity);
            }
            appliedProfile = profile;
            appliedProfileVersion = profile.Version;
        }

        /// <summary>Returns the active system, creating a hidden persistent one if needed.</summary>
        public static FloatingTextSystem GetOrCreate()
        {
            if (instance) return instance;
            var go = new GameObject("[Floating Text]");
            if (Application.isPlaying) DontDestroyOnLoad(go);
            instance = go.AddComponent<FloatingTextSystem>();
            return instance;
        }

        private FloatingTextSystem EnsureRuntime()
        {
            if (renderer != null) return this;
            renderer = new FloatingTextRenderer(initialCapacity, maxCapacity);
            if (profile) profile.ApplyCrowdTo(renderer.Crowd);
            pipeline = new FloatingTextPipeline<object, FloatingTextMergeStyle, object, FloatingTextRequest>(renderer, layout,
                target => CaptureLifetime?.Invoke(target),
                (target, life) => IsTargetCurrent(target, life),
                maxCapacity);
            return this;
        }

        private bool IsTargetCurrent(object target, object life)
        {
            if (target is UnityEngine.Object unityObject && !unityObject) return false;
            return IsLifetimeCurrent?.Invoke(target, life) ?? true;
        }

        private void Awake()
        {
            if (instance && instance != this) { Destroy(this); return; }
            instance = this;
        }

        private void OnEnable()
        {
            submit ??= SubmitFrame;
            DynamicMeshBatch.RegisterSubmitter(submit);
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        private void OnDisable()
        {
            if (submit != null) DynamicMeshBatch.UnregisterSubmitter(submit);
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        private void OnDestroy()
        {
            pipeline?.Clear();
            renderer?.Dispose();
            renderer = null; pipeline = null;
            if (instance == this) instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState() => instance = null;

        private void OnSceneUnloaded(Scene scene)
        {
            if (!clearOnSceneUnload) return;
            var active = SceneManager.GetActiveScene();
            // Do not wipe active-scene displays when an additive scene unloads.
            if (active.IsValid() && scene.handle != active.handle) return;
            Clear();
        }

        private double Scaled() => ScaledClock?.Invoke() ?? Time.timeAsDouble;
        private double Unscaled() => UnscaledClock?.Invoke() ?? Time.unscaledTimeAsDouble;

        private void SyncClock()
        {
            SyncProfile();
            EnsureRuntime();
            renderer.SetClock(Scaled(), Unscaled());
            renderer.Camera = Camera ? Camera : Camera.main;
        }

        /// <summary>
        /// Shows a number. Mergeable contexts accumulate into the existing display of the same target and style;
        /// otherwise a display is created immediately. Returns the display that shows the value.
        /// </summary>
        public FloatingTextHandle ShowNumber(object target, FloatingTextMergeStyle style, FeedbackNumberContext context,
            double value, float window, float refresh, in FloatingTextRequest request, FloatingTextLayoutKey key)
        {
            if (!request.Style) return default;
            SyncClock();
            bool unscaled = request.Style.UnscaledTime;
            double now = unscaled ? renderer.UnscaledNow : renderer.ScaledNow;
            return pipeline.SubmitNumber(target, style, context, value, now, window, refresh, unscaled, request, key);
        }

        /// <summary>Shows non-merging text that still takes part in layout.</summary>
        public FloatingTextHandle ShowText(in FloatingTextRequest request, FloatingTextLayoutKey key)
        {
            if (!request.Style) return default;
            SyncClock();
            bool unscaled = request.Style.UnscaledTime;
            return pipeline.SubmitText(request, key, unscaled ? renderer.UnscaledNow : renderer.ScaledNow, unscaled);
        }

        public void Clear()
        {
            pipeline?.Clear();
            renderer?.Clear();
        }

        public void ResetTarget(object target) => pipeline?.ResetTarget(target);

        private void LateUpdate()
        {
            if (renderer == null || renderer.ActiveCount == 0) return;
            // Self-heal if DynamicMeshBatch.DisposeAll cleared registered submitters.
            if (submit != null) DynamicMeshBatch.RegisterSubmitter(submit);
            SyncClock();
            var camera = renderer.Camera;
            if (!camera) return;
            var rect = camera.pixelRect;
            var screen = FloatingTextScreen.FromViewport(rect.width, rect.height, safeMarginPixels);
            var safe = screen.Safe.Offset(rect.x, rect.y);
            pipeline.Tick(renderer.ScaledNow, renderer.UnscaledNow, new FloatingTextScreen(safe, screen.PixelScale));
        }

        private void SubmitFrame()
        {
            if (renderer == null || renderer.ActiveCount == 0) return;
            renderer.SetClock(Scaled(), Unscaled());
            renderer.Draw(DynamicMeshBatchDrawTarget.Instance);
        }
    }
}
