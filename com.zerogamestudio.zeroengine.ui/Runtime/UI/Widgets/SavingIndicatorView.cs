using System;
using UnityEngine;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Ref-counted saving indicator with minimum unscaled visible duration and smooth fade-in/fade-out.
    /// Prevents flicker on fast saves and stays visible across overlapping async save operations without DOTween.
    /// </summary>
    public sealed class SavingIndicatorView : MonoBehaviour
    {
        [SerializeField] private CanvasGroup canvasGroup;
        [SerializeField] private GameObject visualRoot;
        [SerializeField] private float minDisplayDuration = 0.25f;
        [SerializeField] private float fadeInDuration = 0.08f;
        [SerializeField] private float fadeOutDuration = 0.15f;

        private int activeSaveCount;
        private bool isShowing;
        private bool isFadingOut;
        private float visibleElapsed;
        private float currentAlpha;

        /// <summary>Optional deterministic delta-time provider for tests or custom clocks.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        public int ActiveSaveCount => activeSaveCount;
        public bool IsShowing => isShowing;
        public float CurrentAlpha => currentAlpha;
        public float MinDisplayDuration
        {
            get => Mathf.Max(0f, minDisplayDuration);
            set => minDisplayDuration = Mathf.Max(0f, value);
        }

        public float FadeInDuration
        {
            get => Mathf.Max(0f, fadeInDuration);
            set => fadeInDuration = Mathf.Max(0f, value);
        }

        public float FadeOutDuration
        {
            get => Mathf.Max(0f, fadeOutDuration);
            set => fadeOutDuration = Mathf.Max(0f, value);
        }

        public void Configure(
            CanvasGroup targetCanvasGroup,
            GameObject targetVisualRoot = null,
            float targetMinDisplayDuration = 0.25f,
            float targetFadeInDuration = 0.08f,
            float targetFadeOutDuration = 0.15f)
        {
            canvasGroup = targetCanvasGroup;
            visualRoot = targetVisualRoot;
            minDisplayDuration = Mathf.Max(0f, targetMinDisplayDuration);
            fadeInDuration = Mathf.Max(0f, targetFadeInDuration);
            fadeOutDuration = Mathf.Max(0f, targetFadeOutDuration);
            EnsureRefs();
            HideImmediate();
        }

        private void Awake()
        {
            EnsureRefs();
            ApplyAlphaAndVisibility(0f, false);
        }

        private void OnDisable()
        {
            if (activeSaveCount == 0)
                HideImmediate();
        }

        private void Update()
        {
            if (!isShowing) return;
            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            Step(dt);
        }

        /// <summary>Begins a tracked save operation (reference-counted).</summary>
        public void BeginSave()
        {
            EnsureRefs();
            activeSaveCount++;
            StartOrResumeShowing();
        }

        /// <summary>Ends one tracked save operation. Indicator stays visible until ref count is 0 and <see cref="MinDisplayDuration"/> elapses.</summary>
        public void EndSave()
        {
            if (activeSaveCount > 0)
                activeSaveCount--;
        }

        /// <summary>Adapter for boolean save callbacks (<c>true</c> calls <see cref="BeginSave"/>, <c>false</c> calls <see cref="EndSave"/>).</summary>
        public void SetSaving(bool saving)
        {
            if (saving)
                BeginSave();
            else
                EndSave();
        }

        /// <summary>Displays a one-shot saving pulse guaranteed to stay visible for at least <see cref="MinDisplayDuration"/>.</summary>
        public void TriggerPulse()
        {
            EnsureRefs();
            StartOrResumeShowing();
        }

        /// <summary>Immediately clears ref count and hides the indicator.</summary>
        public void HideImmediate()
        {
            EnsureRefs();
            activeSaveCount = 0;
            isShowing = false;
            isFadingOut = false;
            visibleElapsed = 0f;
            ApplyAlphaAndVisibility(0f, false);
        }

        /// <summary>Advances visibility timer and fade transitions deterministically using unscaled time.</summary>
        public void Step(float deltaTime)
        {
            EnsureRefs();
            if (!isShowing) return;

            float dt = !float.IsNaN(deltaTime) && !float.IsInfinity(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
            visibleElapsed += dt;

            bool shouldHoldVisible = activeSaveCount > 0 || visibleElapsed < MinDisplayDuration;
            if (shouldHoldVisible)
            {
                isFadingOut = false;
                if (fadeInDuration <= 0f)
                {
                    ApplyAlphaAndVisibility(1f, true);
                }
                else
                {
                    float nextAlpha = Mathf.MoveTowards(currentAlpha, 1f, dt / fadeInDuration);
                    ApplyAlphaAndVisibility(nextAlpha, true);
                }
                return;
            }

            isFadingOut = true;
            if (fadeOutDuration <= 0f)
            {
                isShowing = false;
                isFadingOut = false;
                visibleElapsed = 0f;
                ApplyAlphaAndVisibility(0f, false);
                return;
            }

            float fadedAlpha = Mathf.MoveTowards(currentAlpha, 0f, dt / fadeOutDuration);
            if (fadedAlpha <= 0f)
            {
                isShowing = false;
                isFadingOut = false;
                visibleElapsed = 0f;
                ApplyAlphaAndVisibility(0f, false);
            }
            else
            {
                ApplyAlphaAndVisibility(fadedAlpha, true);
            }
        }

        private void StartOrResumeShowing()
        {
            visibleElapsed = 0f;
            if (!isShowing)
            {
                isShowing = true;
                isFadingOut = false;
                float startAlpha = fadeInDuration <= 0f ? 1f : 0f;
                ApplyAlphaAndVisibility(startAlpha, true);
            }
            else if (isFadingOut)
            {
                isFadingOut = false;
                ApplyAlphaAndVisibility(currentAlpha, true);
            }
        }

        private void EnsureRefs()
        {
            if (canvasGroup == null)
                canvasGroup = GetComponent<CanvasGroup>() ?? gameObject.AddComponent<CanvasGroup>();
            if (visualRoot == null)
                visualRoot = canvasGroup.gameObject;
        }

        private void ApplyAlphaAndVisibility(float alpha, bool visible)
        {
            currentAlpha = Mathf.Clamp01(alpha);

            if (visualRoot != null && visualRoot != gameObject && visualRoot.activeSelf != visible)
                visualRoot.SetActive(visible);

            if (canvasGroup != null)
            {
                canvasGroup.alpha = currentAlpha;
                canvasGroup.blocksRaycasts = false;
                canvasGroup.interactable = false;
            }
        }
    }
}
