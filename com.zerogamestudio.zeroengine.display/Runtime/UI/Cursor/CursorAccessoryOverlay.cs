using System;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Zero-GC, non-blocking pixel-perfect ScreenSpaceOverlay presenter for independent cursor accessories
    /// (hanging charms and chibi mascots). Supports integer pixel scaling, active/idle/click frame loops,
    /// stationary AFK/idle breathing animation, follow inertia, and click bounce — works alongside both
    /// custom cursors and the OS system cursor.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CursorAccessoryOverlay : MonoBehaviour, ICursorAccessoryPresenter
    {
        public const int OverlaySortingOrder = 32010;
        public static readonly Vector2 DefaultReferenceResolution = new Vector2(1920f, 1080f);
        private const float StationaryPixelThreshold = 1.5f;

        private Canvas _overlayCanvas;
        private CanvasScaler _overlayScaler;
        private RectTransform _overlayRect;
        private RectTransform _spriteRect;
        private Image _spriteImage;

        private CursorAccessoryProfile _profile;
        private Sprite[] _activeFrames = Array.Empty<Sprite>();
        private Sprite[] _idleFrames = Array.Empty<Sprite>();
        private Sprite[] _clickFrames = Array.Empty<Sprite>();

        private bool _isShowing;
        private bool _hasPreviousPosition;
        private Vector2 _previousScreenPosition;
        private bool _hasFollowPosition;
        private Vector2 _followLocalPosition;
        private Vector2 _followVelocity;
        private float _stationarySeconds;
        private float _idleBobPhase;
        private float _clickRemainingSeconds;
        private float _frameTimer;
        private int _activeFrameIndex;
        private CursorAccessoryMotionState _motionState = CursorAccessoryMotionState.Active;
        private Sprite _appliedSprite;

        /// <summary>
        /// Host-injected pointer input delegate (for example wrapping Unity InputSystem Mouse.current).
        /// Falls back to legacy Input when ENABLE_LEGACY_INPUT_MANAGER is active.
        /// </summary>
        public Func<CursorPointerSample> PointerSampleProvider { get; set; }

        public bool IsShowing => _isShowing;
        public CursorAccessoryMotionState CurrentMotionState => _motionState;
        public int ActiveFrameIndex => _activeFrameIndex;
        public Sprite DisplayedSprite => _spriteImage != null && _spriteImage.enabled ? _spriteImage.sprite : null;
        public Vector2 CurrentAnchoredPosition => _spriteRect != null ? _spriteRect.anchoredPosition : Vector2.zero;
        public Vector2 CurrentSizeDelta => _spriteRect != null ? _spriteRect.sizeDelta : Vector2.zero;

        public void Show(
            CursorAccessoryProfile profile,
            Sprite[] activeFrames,
            Sprite[] idleFrames = null,
            Sprite[] clickFrames = null)
        {
            if (profile == null || !profile.Enabled || activeFrames == null || activeFrames.Length == 0 || activeFrames[0] == null)
            {
                Hide();
                return;
            }

            EnsureOverlay();
            _profile = profile;
            _activeFrames = FilterNonNull(activeFrames);
            _idleFrames = FilterNonNull(idleFrames);
            _clickFrames = FilterNonNull(clickFrames);

            if (_activeFrames.Length == 0)
            {
                Hide();
                return;
            }

            _isShowing = true;
            _motionState = CursorAccessoryMotionState.Active;
            _activeFrameIndex = 0;
            _frameTimer = 0f;
            _stationarySeconds = 0f;
            _idleBobPhase = 0f;
            _clickRemainingSeconds = 0f;
            _hasPreviousPosition = false;
            _hasFollowPosition = false;
            _followVelocity = Vector2.zero;
            _appliedSprite = null;

            enabled = true;
            _overlayCanvas.gameObject.SetActive(true);
            ApplyVisualFrame(_activeFrames[0]);
            _spriteImage.enabled = false; // Becomes visible on first valid in-bounds pointer sample
        }

        public void TriggerClick()
        {
            if (!_isShowing || _profile == null || !_profile.Enabled)
                return;

            _clickRemainingSeconds = Mathf.Max(0.05f, _profile.ClickDurationSeconds);
            _stationarySeconds = 0f;
            _idleBobPhase = 0f;
            if (_motionState != CursorAccessoryMotionState.Click)
            {
                _motionState = CursorAccessoryMotionState.Click;
                _activeFrameIndex = 0;
                _frameTimer = 0f;
            }
        }

        public void Hide()
        {
            _isShowing = false;
            _profile = null;
            _activeFrames = Array.Empty<Sprite>();
            _idleFrames = Array.Empty<Sprite>();
            _clickFrames = Array.Empty<Sprite>();
            _appliedSprite = null;
            _motionState = CursorAccessoryMotionState.Active;
            _activeFrameIndex = 0;
            _frameTimer = 0f;
            _stationarySeconds = 0f;
            _idleBobPhase = 0f;
            _clickRemainingSeconds = 0f;
            _hasPreviousPosition = false;
            _hasFollowPosition = false;
            _followVelocity = Vector2.zero;

            if (_spriteImage != null)
            {
                _spriteImage.enabled = false;
                _spriteImage.sprite = null;
            }

            if (_overlayCanvas != null)
                _overlayCanvas.gameObject.SetActive(false);

            enabled = false;
        }

        private void LateUpdate()
        {
            if (!_isShowing || _profile == null || !_profile.Enabled || _overlayCanvas == null)
                return;

            Step(Time.unscaledDeltaTime, SamplePointer(), Application.isFocused);
        }

        /// <summary>
        /// Deterministic simulation step callable directly from EditMode tests or capture harnesses.
        /// </summary>
        public void Step(float unscaledDeltaTime, CursorPointerSample pointerSample, bool applicationFocused = true)
        {
            if (!_isShowing || _profile == null || !_profile.Enabled || _overlayCanvas == null || _spriteRect == null || _spriteImage == null)
                return;

            if (float.IsNaN(unscaledDeltaTime) || float.IsInfinity(unscaledDeltaTime) || unscaledDeltaTime < 0f)
                return;

            if (!applicationFocused || !pointerSample.IsAvailable)
            {
                _hasPreviousPosition = false;
                _hasFollowPosition = false;
                _spriteImage.enabled = false;
                return;
            }

            Vector2 screenPos = pointerSample.ScreenPosition;
            if (Screen.width > 0 && Screen.height > 0 &&
                (screenPos.x < 0f || screenPos.x > Screen.width || screenPos.y < 0f || screenPos.y > Screen.height))
            {
                _hasPreviousPosition = false;
                _hasFollowPosition = false;
                _spriteImage.enabled = false;
                return;
            }

            if (!TryScreenToOverlayLocal(screenPos, out Vector2 localPointerPos))
                return;

            if (pointerSample.PrimaryPressedThisFrame)
                TriggerClick();

            float moveDistance = _hasPreviousPosition ? Vector2.Distance(screenPos, _previousScreenPosition) : 0f;
            float dx = _hasPreviousPosition ? screenPos.x - _previousScreenPosition.x : 0f;
            _previousScreenPosition = screenPos;
            _hasPreviousPosition = true;

            bool isStationary = moveDistance < StationaryPixelThreshold;
            if (isStationary)
            {
                _stationarySeconds += unscaledDeltaTime;
            }
            else
            {
                _stationarySeconds = 0f;
                _idleBobPhase = 0f;
            }

            // Resolve motion state priority: Click > Idle > Active
            CursorAccessoryMotionState nextState;
            if (_clickRemainingSeconds > 0f)
            {
                _clickRemainingSeconds = Mathf.Max(0f, _clickRemainingSeconds - unscaledDeltaTime);
                nextState = _clickRemainingSeconds > 0f
                    ? CursorAccessoryMotionState.Click
                    : (_stationarySeconds >= _profile.IdleDelaySeconds ? CursorAccessoryMotionState.Idle : CursorAccessoryMotionState.Active);
            }
            else
            {
                nextState = _stationarySeconds >= _profile.IdleDelaySeconds
                    ? CursorAccessoryMotionState.Idle
                    : CursorAccessoryMotionState.Active;
            }

            bool stateChanged = nextState != _motionState;
            if (stateChanged)
            {
                _motionState = nextState;
                _activeFrameIndex = 0;
                _frameTimer = 0f;
            }

            // Advance frame loop for current motion state (display frame 0 cleanly on state entry)
            Sprite[] frames = ResolveFramesForState(_motionState, out float interval);
            if (!stateChanged && frames.Length > 1 && interval >= CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)
            {
                _frameTimer += unscaledDeltaTime;
                if (_frameTimer >= interval)
                {
                    int steps = (int)(_frameTimer / interval);
                    _frameTimer -= steps * interval;
                    _activeFrameIndex = (_activeFrameIndex + steps) % frames.Length;
                }
            }
            else if (frames.Length <= 1 || interval < CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)
            {
                _activeFrameIndex = 0;
            }

            ApplyVisualFrame(frames[_activeFrameIndex]);

            // Spring-damped follow around target anchor offset (capped to MaxLagPixels)
            Vector2 targetPos = localPointerPos + _profile.AnchorOffset;
            if (!_hasFollowPosition || _profile.FollowSmoothTime <= 0.0001f || unscaledDeltaTime <= 0f)
            {
                _followLocalPosition = targetPos;
                _followVelocity = Vector2.zero;
                _hasFollowPosition = true;
            }
            else
            {
                float alpha = 1f - Mathf.Exp(-unscaledDeltaTime / Mathf.Max(0.004f, _profile.FollowSmoothTime));
                Vector2 nextPos = Vector2.Lerp(_followLocalPosition, targetPos, alpha);
                Vector2 deltaFromTarget = nextPos - targetPos;
                float maxLag = Mathf.Max(0f, _profile.MaxLagPixels);
                if (maxLag > 0f && deltaFromTarget.sqrMagnitude > maxLag * maxLag)
                    nextPos = targetPos + deltaFromTarget.normalized * maxLag;
                _followVelocity = unscaledDeltaTime > 0.0001f ? (nextPos - _followLocalPosition) / unscaledDeltaTime : Vector2.zero;
                _followLocalPosition = nextPos;
            }

            // Idle breathing bob (when stationary in Idle state) & click bounce hop
            float verticalOffset = 0f;
            if (_motionState == CursorAccessoryMotionState.Idle && _profile.IdleBobAmplitude > 0f && _profile.IdleBobFrequency > 0f)
            {
                _idleBobPhase += unscaledDeltaTime * _profile.IdleBobFrequency * Mathf.PI * 2f;
                verticalOffset += Mathf.Sin(_idleBobPhase) * _profile.IdleBobAmplitude;
            }

            if (_clickRemainingSeconds > 0f && _profile.ClickBouncePixels > 0f)
            {
                float clickDuration = Mathf.Max(0.05f, _profile.ClickDurationSeconds);
                float normalized = 1f - Mathf.Clamp01(_clickRemainingSeconds / clickDuration);
                verticalOffset += Mathf.Sin(normalized * Mathf.PI) * _profile.ClickBouncePixels;
            }

            Vector2 finalPos = new Vector2(_followLocalPosition.x, _followLocalPosition.y + verticalOffset);
            if (_profile.PixelSnapPosition)
            {
                finalPos.x = Mathf.Round(finalPos.x);
                finalPos.y = Mathf.Round(finalPos.y);
            }

            _spriteRect.anchoredPosition = finalPos;

            // Optional subtle keychain sway rotation (0 degrees by default for strict pixel-perfect alignment)
            float swayDeg = 0f;
            if (_profile.SwayDegrees > 0.01f && !isStationary)
            {
                float horizSpeed = unscaledDeltaTime > 0.0001f ? dx / unscaledDeltaTime : 0f;
                float swayT = Mathf.Clamp(horizSpeed / 900f, -1f, 1f);
                swayDeg = -swayT * _profile.SwayDegrees;
            }

            _spriteRect.localRotation = swayDeg != 0f
                ? Quaternion.Euler(0f, 0f, swayDeg)
                : Quaternion.identity;
            _spriteImage.color = _profile.Tint;
            _spriteImage.enabled = true;
        }

        private Sprite[] ResolveFramesForState(CursorAccessoryMotionState state, out float interval)
        {
            if (state == CursorAccessoryMotionState.Click && _clickFrames.Length > 0)
            {
                interval = Mathf.Max(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds, _profile.FrameInterval);
                return _clickFrames;
            }

            if (state == CursorAccessoryMotionState.Idle && _idleFrames.Length > 0)
            {
                interval = Mathf.Max(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds, _profile.IdleFrameInterval);
                return _idleFrames;
            }

            interval = Mathf.Max(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds, _profile.FrameInterval);
            return _activeFrames;
        }

        private void ApplyVisualFrame(Sprite sprite)
        {
            if (sprite == null || _spriteImage == null || _spriteRect == null)
                return;

            int scale = Mathf.Clamp(_profile != null ? _profile.PixelScale : 2, 1, 6);
            Vector2 expectedSize = new Vector2(
                Mathf.Round(sprite.rect.width * scale),
                Mathf.Round(sprite.rect.height * scale));

            if (_appliedSprite != sprite)
            {
                _appliedSprite = sprite;
                _spriteImage.sprite = sprite;
            }

            if (_spriteRect.sizeDelta != expectedSize)
                _spriteRect.sizeDelta = expectedSize;
        }

        private CursorPointerSample SamplePointer()
        {
            if (PointerSampleProvider != null)
                return PointerSampleProvider();

#if ENABLE_LEGACY_INPUT_MANAGER
            return new CursorPointerSample(
                true,
                Input.mousePosition,
                Input.GetMouseButtonDown(0),
                Input.GetMouseButton(0));
#else
            return default;
#endif
        }

        private bool TryScreenToOverlayLocal(Vector2 screenPosition, out Vector2 localPosition)
        {
            if (_overlayRect == null)
            {
                localPosition = Vector2.zero;
                return false;
            }

            return RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _overlayRect,
                screenPosition,
                null,
                out localPosition);
        }

        private void EnsureOverlay()
        {
            if (_overlayCanvas != null)
                return;

            var overlayObject = new GameObject(
                "CursorAccessoryOverlay",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(CanvasGroup));
            overlayObject.transform.SetParent(transform, false);

            _overlayRect = (RectTransform)overlayObject.transform;
            _overlayCanvas = overlayObject.GetComponent<Canvas>();
            _overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _overlayCanvas.sortingOrder = OverlaySortingOrder;

            _overlayScaler = overlayObject.GetComponent<CanvasScaler>();
            _overlayScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            _overlayScaler.referenceResolution = DefaultReferenceResolution;
            _overlayScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            _overlayScaler.matchWidthOrHeight = 0.5f;

            CanvasGroup canvasGroup = overlayObject.GetComponent<CanvasGroup>();
            canvasGroup.blocksRaycasts = false;
            canvasGroup.interactable = false;

            var spriteObject = new GameObject(
                "CursorAccessorySprite",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image));
            spriteObject.transform.SetParent(_overlayRect, false);

            _spriteRect = (RectTransform)spriteObject.transform;
            _spriteRect.anchorMin = new Vector2(0.5f, 0.5f);
            _spriteRect.anchorMax = new Vector2(0.5f, 0.5f);
            _spriteRect.pivot = new Vector2(0.5f, 0.5f);

            _spriteImage = spriteObject.GetComponent<Image>();
            _spriteImage.raycastTarget = false;
            _spriteImage.preserveAspect = true;
            _spriteImage.enabled = false;
        }

        private static Sprite[] FilterNonNull(Sprite[] source)
        {
            if (source == null || source.Length == 0)
                return Array.Empty<Sprite>();

            int count = 0;
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] != null)
                    count++;
            }

            if (count == 0)
                return Array.Empty<Sprite>();
            if (count == source.Length)
                return source;

            var filtered = new Sprite[count];
            int write = 0;
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] != null)
                    filtered[write++] = source[i];
            }

            return filtered;
        }
    }
}
