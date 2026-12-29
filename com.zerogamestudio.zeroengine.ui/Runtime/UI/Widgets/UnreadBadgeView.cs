using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Reusable unread dot or numeric count badge (<c>1..99</c> / <c>99+</c>) with unscaled-time pop/hide animation
    /// and panel-open suppression. Zero third-party dependencies (no DOTween/Odin).
    /// </summary>
    public sealed class UnreadBadgeView : MonoBehaviour
    {
        [SerializeField] private GameObject visualRoot;
        [SerializeField] private CanvasGroup canvasGroup;
        [SerializeField] private Graphic dotGraphic;
        [SerializeField] private TMP_Text countLabel;
        [SerializeField] private int maxDisplayCount = 99;
        [SerializeField] private float animationDuration = 0.2f;
        [SerializeField] private float popScale = 1.25f;

        private int count;
        private bool dotOnly;
        private bool suppressed;
        private bool targetVisible;
        private bool animating;
        private bool animatingIn;
        private float animElapsed;
        private string formattedCount = string.Empty;
        private Transform animatedTransform;

        /// <summary>Optional deterministic delta-time provider for tests or custom clocks.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        public int Count => count;
        public bool DotOnly => dotOnly;
        public bool IsSuppressed => suppressed;
        public bool IsVisible => targetVisible;
        public int MaxDisplayCount
        {
            get => Mathf.Max(1, maxDisplayCount);
            set
            {
                int clamped = Mathf.Max(1, value);
                if (maxDisplayCount == clamped) return;
                maxDisplayCount = clamped;
                RefreshVisualState(restartPop: false);
            }
        }

        public string FormattedCount => formattedCount;

        /// <summary>Formats a badge count with a cap (e.g. <c>0 -> ""</c>, <c>99 -> "99"</c>, <c>100 -> "99+"</c>).</summary>
        public static string FormatBadgeCount(int value, int maxCount = 99)
        {
            if (value <= 0)
                return string.Empty;
            int cap = maxCount < 1 ? 1 : maxCount;
            if (value > cap)
                return cap.ToString(CultureInfo.InvariantCulture) + "+";
            return value.ToString(CultureInfo.InvariantCulture);
        }

        public void Configure(
            GameObject targetVisualRoot,
            CanvasGroup targetCanvasGroup = null,
            Graphic targetDotGraphic = null,
            TMP_Text targetCountLabel = null)
        {
            visualRoot = targetVisualRoot;
            canvasGroup = targetCanvasGroup;
            dotGraphic = targetDotGraphic;
            countLabel = targetCountLabel;
            EnsureRefs();
            RefreshVisualState(restartPop: false, immediate: true);
        }

        private void Awake()
        {
            EnsureRefs();
            RefreshVisualState(restartPop: false, immediate: true);
        }

        private void OnDisable()
        {
            animating = false;
            if (!targetVisible)
                ApplyHiddenImmediate();
            else
                ApplyShownImmediate();
        }

        private void Update()
        {
            if (!animating) return;
            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            StepAnimation(dt);
        }

        /// <summary>Sets the numeric unread count. Passing <c>&lt;= 0</c> clears both count and dot mode.</summary>
        public void SetCount(int newCount)
        {
            int clamped = newCount > 0 ? newCount : 0;
            bool increased = clamped > count;
            count = clamped;
            if (clamped > 0 || dotOnly)
                dotOnly = false;

            RefreshVisualState(restartPop: increased);
        }

        /// <summary>Increments unread count by <paramref name="delta"/> (ignored if <paramref name="delta"/> &lt;= 0).</summary>
        public void Increment(int delta = 1)
        {
            if (delta <= 0) return;
            long sum = (long)count + delta;
            SetCount(sum > int.MaxValue ? int.MaxValue : (int)sum);
        }

        /// <summary>Shows or hides the badge in dot-only mode (no numeric text).</summary>
        public void SetDotVisible(bool visible)
        {
            bool changed = dotOnly != visible || (visible && count != 0);
            dotOnly = visible;
            if (visible)
                count = 0;
            RefreshVisualState(restartPop: visible && changed);
        }

        /// <summary>Suppresses or unsuppresses visual display (e.g. while the target panel is already open).</summary>
        public void SetSuppressed(bool isSuppressed)
        {
            if (suppressed == isSuppressed) return;
            suppressed = isSuppressed;
            RefreshVisualState(restartPop: !suppressed);
        }

        /// <summary>Clears unread count and dot state and hides the badge.</summary>
        public void Clear()
        {
            count = 0;
            dotOnly = false;
            RefreshVisualState(restartPop: false);
        }

        /// <summary>Advances the pop/hide transition deterministically using unscaled time.</summary>
        public void StepAnimation(float deltaTime)
        {
            EnsureRefs();
            if (!animating) return;

            float dt = !float.IsNaN(deltaTime) && !float.IsInfinity(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
            float duration = animationDuration > 0f ? animationDuration : 0f;
            if (duration <= 0f)
            {
                animating = false;
                if (animatingIn)
                    ApplyShownImmediate();
                else
                    ApplyHiddenImmediate();
                return;
            }

            animElapsed += dt;
            float t = Mathf.Clamp01(animElapsed / duration);

            if (animatingIn)
            {
                // Single-arch pop overshoot: 0.7 -> popScale -> 1.0
                float scale = t < 0.5f
                    ? Mathf.Lerp(0.7f, Mathf.Max(1f, popScale), t * 2f)
                    : Mathf.Lerp(Mathf.Max(1f, popScale), 1f, (t - 0.5f) * 2f);
                SetVisualTransformAndAlpha(scale, t);

                if (t >= 1f)
                {
                    animating = false;
                    ApplyShownImmediate();
                }
            }
            else
            {
                float inv = 1f - t;
                SetVisualTransformAndAlpha(inv, inv);

                if (t >= 1f)
                {
                    animating = false;
                    ApplyHiddenImmediate();
                }
            }
        }

        private void EnsureRefs()
        {
            if (visualRoot == null)
                visualRoot = gameObject;

            animatedTransform = visualRoot.transform;

            if (canvasGroup == null)
                canvasGroup = visualRoot.GetComponent<CanvasGroup>();

            if (dotGraphic == null && visualRoot != null)
                dotGraphic = visualRoot.GetComponentInChildren<Image>(true);

            if (countLabel == null && visualRoot != null)
                countLabel = visualRoot.GetComponentInChildren<TMP_Text>(true);
        }

        private void RefreshVisualState(bool restartPop, bool immediate = false)
        {
            EnsureRefs();

            formattedCount = !dotOnly && count > 0
                ? FormatBadgeCount(count, MaxDisplayCount)
                : string.Empty;

            if (countLabel != null)
            {
                bool showText = !string.IsNullOrEmpty(formattedCount);
                countLabel.gameObject.SetActive(showText);
                countLabel.SetText(formattedCount);
            }

            bool shouldShow = !suppressed && (count > 0 || dotOnly);
            bool visibilityChanged = shouldShow != targetVisible;
            targetVisible = shouldShow;

            if (immediate || animationDuration <= 0f || !isActiveAndEnabled)
            {
                animating = false;
                if (shouldShow)
                    ApplyShownImmediate();
                else
                    ApplyHiddenImmediate();
                return;
            }

            if (shouldShow)
            {
                if (visibilityChanged || restartPop)
                {
                    SetVisualRootActive(true);
                    animating = true;
                    animatingIn = true;
                    animElapsed = 0f;
                    SetVisualTransformAndAlpha(0.7f, 0f);
                }
            }
            else if (visibilityChanged)
            {
                animating = true;
                animatingIn = false;
                animElapsed = 0f;
            }
        }

        private void ApplyShownImmediate()
        {
            SetVisualRootActive(true);
            SetVisualTransformAndAlpha(1f, 1f);
        }

        private void ApplyHiddenImmediate()
        {
            SetVisualTransformAndAlpha(0f, 0f);
            SetVisualRootActive(false);
        }

        private void SetVisualRootActive(bool active)
        {
            if (visualRoot != null && visualRoot != gameObject && visualRoot.activeSelf != active)
                visualRoot.SetActive(active);
        }

        private void SetVisualTransformAndAlpha(float scale, float alpha)
        {
            if (animatedTransform != null)
                animatedTransform.localScale = new Vector3(scale, scale, 1f);

            if (canvasGroup != null)
            {
                canvasGroup.alpha = alpha;
                canvasGroup.blocksRaycasts = false;
                canvasGroup.interactable = false;
            }
            else
            {
                if (dotGraphic != null)
                {
                    Color c = dotGraphic.color;
                    c.a = alpha;
                    dotGraphic.color = c;
                }
                if (countLabel != null)
                {
                    Color tc = countLabel.color;
                    tc.a = alpha;
                    countLabel.color = tc;
                }
            }
        }
    }
}
