using System;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Zero-GC, non-blocking pixel-perfect ScreenSpaceOverlay presenter for independent cursor accessories
    /// (hanging charms and chibi mascots). Supports integer pixel scaling, active/idle/click frame loops,
    /// stationary AFK/idle breathing animation, optional pixel-snapped Verlet tether cord locked directly
    /// into the accessory's hand pixel, click cooldown debounce, and optional animation toggle — works
    /// alongside both custom cursors and the OS system cursor.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CursorAccessoryOverlay : MonoBehaviour, ICursorAccessoryPresenter
    {
        public const int OverlaySortingOrder = 32010;
        public static readonly Vector2 DefaultReferenceResolution = new Vector2(1920f, 1080f);
        private const float StationaryPixelThreshold = 1.5f;
        private const float FollowDeadzonePixels = 1.25f;
        private const int MaxTetherNodes = 10;
        private const int TetherConstraintIterations = 8;

        private Canvas _overlayCanvas;
        private CanvasScaler _overlayScaler;
        private RectTransform _overlayRect;
        private CursorPixelTetherGraphic _tetherGraphic;
        private RectTransform _spriteRect;
        private Image _spriteImage;

        private CursorAccessoryProfile _profile;
        private Sprite[] _activeFrames = Array.Empty<Sprite>();
        private Sprite[] _idleFrames = Array.Empty<Sprite>();
        private Sprite[] _clickFrames = Array.Empty<Sprite>();

        private readonly Vector2[] _tetherNodes = new Vector2[MaxTetherNodes];
        private readonly Vector2[] _tetherPrevNodes = new Vector2[MaxTetherNodes];
        private bool _tetherInitialized;
        private int _tetherActiveCount;
        private bool _pendingTetherClickImpulse;

        private bool _isShowing;
        private bool _animationsEnabled = true;
        private bool _elasticityEnabled = true;
        private bool _hasPreviousPosition;
        private Vector2 _previousScreenPosition;
        private bool _hasFollowPosition;
        private Vector2 _followLocalPosition;
        private float _stationarySeconds;
        private float _idleBobPhase;
        private float _clickRemainingSeconds;
        private float _clickCooldownRemaining;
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
        public bool AnimationsEnabled => _animationsEnabled;
        public bool ElasticityEnabled => _elasticityEnabled;
        public CursorAccessoryMotionState CurrentMotionState => _motionState;
        public int ActiveFrameIndex => _activeFrameIndex;
        public Sprite DisplayedSprite => _spriteImage != null && _spriteImage.enabled ? _spriteImage.sprite : null;
        public Vector2 CurrentAnchoredPosition => _spriteRect != null ? _spriteRect.anchoredPosition : Vector2.zero;
        public Vector2 CurrentSizeDelta => _spriteRect != null ? _spriteRect.sizeDelta : Vector2.zero;
        public bool IsTetherVisible => _tetherGraphic != null && _tetherGraphic.enabled && _tetherGraphic.CorePixelCount > 0;
        public int TetherNodeCount => _tetherActiveCount;
        public Vector2 CurrentTetherStartPosition => _tetherActiveCount > 0 ? _tetherNodes[0] : Vector2.zero;
        public Vector2 CurrentTetherEndPosition => _tetherActiveCount > 0 ? _tetherNodes[_tetherActiveCount - 1] : Vector2.zero;

        public void SetAnimationsEnabled(bool enabled)
        {
            if (_animationsEnabled == enabled)
                return;

            _animationsEnabled = enabled;
            if (!_animationsEnabled)
            {
                _motionState = CursorAccessoryMotionState.Active;
                _activeFrameIndex = 0;
                _frameTimer = 0f;
                _stationarySeconds = 0f;
                _idleBobPhase = 0f;
                _clickRemainingSeconds = 0f;
                _pendingTetherClickImpulse = false;
                if (_activeFrames.Length > 0 && _activeFrames[0] != null)
                    ApplyVisualFrame(_activeFrames[0]);
            }
        }

        public void SetElasticityEnabled(bool enabled)
        {
            if (_elasticityEnabled == enabled)
                return;

            _elasticityEnabled = enabled;
            if (!_elasticityEnabled)
            {
                _pendingTetherClickImpulse = false;
                _idleBobPhase = 0f;
                _tetherInitialized = false;
                _hasFollowPosition = false;
            }
        }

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
            _clickCooldownRemaining = 0f;
            _hasPreviousPosition = false;
            _hasFollowPosition = false;
            _tetherInitialized = false;
            _tetherActiveCount = 0;
            _pendingTetherClickImpulse = false;
            _appliedSprite = null;

            enabled = true;
            _overlayCanvas.gameObject.SetActive(true);
            ApplyVisualFrame(_activeFrames[0]);
            _spriteImage.enabled = false; // Becomes visible on first valid in-bounds pointer sample
            if (_tetherGraphic != null)
            {
                _tetherGraphic.ClearPath();
                _tetherGraphic.enabled = false;
            }
        }

        public void TriggerClick()
        {
            if (!_isShowing || _profile == null || !_profile.Enabled || !_animationsEnabled)
                return;

            if (_clickCooldownRemaining > 0f)
                return;

            _clickRemainingSeconds = Mathf.Max(0.05f, _profile.ClickDurationSeconds);
            _clickCooldownRemaining = Mathf.Max(0f, _profile.ClickCooldownSeconds);
            _stationarySeconds = 0f;
            _idleBobPhase = 0f;
            _pendingTetherClickImpulse = true;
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
            _clickCooldownRemaining = 0f;
            _hasPreviousPosition = false;
            _hasFollowPosition = false;
            _tetherInitialized = false;
            _tetherActiveCount = 0;
            _pendingTetherClickImpulse = false;

            if (_spriteImage != null)
            {
                _spriteImage.enabled = false;
                _spriteImage.sprite = null;
            }

            if (_tetherGraphic != null)
            {
                _tetherGraphic.ClearPath();
                _tetherGraphic.enabled = false;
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

            if (!applicationFocused || !pointerSample.IsAvailable || !IsScreenPositionWithinBounds(pointerSample.ScreenPosition))
            {
                HideVisualsForInvalidSample();
                return;
            }

            Vector2 screenPos = pointerSample.ScreenPosition;
            if (!TryScreenToOverlayLocal(screenPos, out Vector2 localPointerPos))
                return;

            if (_clickCooldownRemaining > 0f)
                _clickCooldownRemaining = Mathf.Max(0f, _clickCooldownRemaining - unscaledDeltaTime);

            if (pointerSample.PrimaryPressedThisFrame)
                TriggerClick();

            float moveDistance = _hasPreviousPosition ? Vector2.Distance(screenPos, _previousScreenPosition) : 0f;
            float dx = _hasPreviousPosition ? screenPos.x - _previousScreenPosition.x : 0f;
            _previousScreenPosition = screenPos;
            _hasPreviousPosition = true;

            bool isStationary = moveDistance < StationaryPixelThreshold;
            StepAnimationState(unscaledDeltaTime, isStationary);

            Vector2 finalPos = _profile.TetherEnabled
                ? StepTetheredPosition(localPointerPos, unscaledDeltaTime)
                : StepUntetheredPosition(localPointerPos, unscaledDeltaTime);

            _spriteRect.anchoredPosition = finalPos;
            float swayDeg = ComputeSwayDegrees(unscaledDeltaTime, dx, isStationary);
            _spriteRect.localRotation = swayDeg != 0f
                ? Quaternion.Euler(0f, 0f, swayDeg)
                : Quaternion.identity;
            _spriteImage.color = _profile.Tint;
            _spriteImage.enabled = true;
        }

        private static bool IsScreenPositionWithinBounds(Vector2 screenPos)
        {
            if (!IsFiniteVector(screenPos))
                return false;
            if (Screen.width <= 0 || Screen.height <= 0)
                return true;
            return screenPos.x >= 0f && screenPos.x <= Screen.width && screenPos.y >= 0f && screenPos.y <= Screen.height;
        }

        private void StepAnimationState(float unscaledDeltaTime, bool isStationary)
        {
            if (!_animationsEnabled)
            {
                _motionState = CursorAccessoryMotionState.Active;
                _activeFrameIndex = 0;
                _frameTimer = 0f;
                _stationarySeconds = 0f;
                _idleBobPhase = 0f;
                _clickRemainingSeconds = 0f;
                _pendingTetherClickImpulse = false;
                ApplyVisualFrame(_activeFrames[0]);
                return;
            }

            if (isStationary)
            {
                _stationarySeconds += unscaledDeltaTime;
            }
            else
            {
                _stationarySeconds = 0f;
                _idleBobPhase = 0f;
            }

            CursorAccessoryMotionState nextState = ResolveNextMotionState(unscaledDeltaTime);
            bool stateChanged = nextState != _motionState;
            if (stateChanged)
            {
                _motionState = nextState;
                _activeFrameIndex = 0;
                _frameTimer = 0f;
            }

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
        }

        private CursorAccessoryMotionState ResolveNextMotionState(float unscaledDeltaTime)
        {
            if (_clickRemainingSeconds > 0f)
            {
                _clickRemainingSeconds = Mathf.Max(0f, _clickRemainingSeconds - unscaledDeltaTime);
                if (_clickRemainingSeconds > 0f)
                    return CursorAccessoryMotionState.Click;
            }

            return _stationarySeconds >= _profile.IdleDelaySeconds
                ? CursorAccessoryMotionState.Idle
                : CursorAccessoryMotionState.Active;
        }

        private Vector2 StepUntetheredPosition(Vector2 localPointerPos, float unscaledDeltaTime)
        {
            if (_tetherGraphic != null)
            {
                _tetherGraphic.ClearPath();
                _tetherGraphic.enabled = false;
            }
            _tetherInitialized = false;
            _tetherActiveCount = 0;
            return StepDirectFollowPosition(localPointerPos, unscaledDeltaTime);
        }

        private float ComputeSwayDegrees(float unscaledDeltaTime, float dx, bool isStationary)
        {
            if (!_animationsEnabled || !_elasticityEnabled || _profile.TetherEnabled || _profile.SwayDegrees <= 0.01f || isStationary)
                return 0f;

            float horizSpeed = unscaledDeltaTime > 0.0001f ? dx / unscaledDeltaTime : 0f;
            return -Mathf.Clamp(horizSpeed / 900f, -1f, 1f) * _profile.SwayDegrees;
        }

        private Vector2 StepTetheredPosition(Vector2 localPointerPos, float unscaledDeltaTime)
        {
            int scale = Mathf.Clamp(_profile.PixelScale, 1, 6);
            int nodeCount = Mathf.Clamp(_profile.TetherSegments, 2, MaxTetherNodes);
            float segLen = Mathf.Max(1f, _profile.TetherSegmentLength);
            float totalLen = segLen * (nodeCount - 1);

            Vector2 startPos = localPointerPos + _profile.TetherStartOffset;
            if (_profile.PixelSnapPosition)
                startPos = SnapToGrid(startPos, scale);

            // Natural poised SE keychain resting hang relative to start anchor (Canvas Y-up: +x right, -y down)
            Vector2 restDelta = new Vector2(totalLen * 0.78f, -totalLen * 0.62f);
            float maxJumpDist = Mathf.Max(160f, totalLen * 10f);

            if (ShouldResetTether(nodeCount, startPos, maxJumpDist, unscaledDeltaTime))
            {
                ResetTetherNodes(nodeCount, startPos, restDelta);
            }
            else
            {
                IntegrateTetherNodes(nodeCount, startPos, restDelta, Mathf.Min(unscaledDeltaTime, 0.05f));
                SolveTetherConstraints(nodeCount, startPos, segLen);
                ClampTetherStretch(nodeCount, startPos, restDelta, segLen * 2.0f);
            }

            // Lock the terminal node to exact integer art-pixel grid AND derive sprite position directly from it
            // so the cord endpoint is mathematically guaranteed to plug dead-on into the accessory's hand pixel!
            Vector2 handPos = _tetherNodes[nodeCount - 1];
            Vector2 snappedHand = _profile.PixelSnapPosition ? SnapToGrid(handPos, scale) : handPos;
            _tetherNodes[nodeCount - 1] = snappedHand;

            Vector2 spritePos = snappedHand - _profile.TetherHandOffset;
            if (_profile.PixelSnapPosition)
            {
                spritePos = SnapToGrid(spritePos, scale);
                _tetherNodes[nodeCount - 1] = spritePos + _profile.TetherHandOffset;
            }

            if (_tetherGraphic != null)
            {
                _tetherGraphic.enabled = true;
                _tetherGraphic.SetPath(
                    _tetherNodes,
                    nodeCount,
                    scale,
                    _profile.TetherCoreColor,
                    _profile.TetherHighlightColor,
                    _profile.TetherOutlineColor);
            }

            return spritePos;
        }

        private bool ShouldResetTether(int nodeCount, Vector2 startPos, float maxJumpDist, float unscaledDeltaTime)
        {
            if (!_tetherInitialized || _tetherActiveCount != nodeCount || !_animationsEnabled || !_elasticityEnabled || unscaledDeltaTime <= 0f)
                return true;

            if (!IsFiniteVector(_tetherNodes[0]) || !IsFiniteVector(_tetherNodes[nodeCount - 1]))
                return true;

            return Vector2.SqrMagnitude(startPos - _tetherNodes[0]) > maxJumpDist * maxJumpDist;
        }

        private void ResetTetherNodes(int nodeCount, Vector2 startPos, Vector2 restDelta)
        {
            for (int i = 0; i < nodeCount; i++)
            {
                Vector2 p = startPos + restDelta * (i / (float)(nodeCount - 1));
                _tetherNodes[i] = p;
                _tetherPrevNodes[i] = p;
            }

            _tetherInitialized = true;
            _tetherActiveCount = nodeCount;
            _pendingTetherClickImpulse = false;
        }

        private void IntegrateTetherNodes(int nodeCount, Vector2 startPos, Vector2 restDelta, float dt)
        {
            float dtSq = dt * dt;
            float damping = Mathf.Clamp(_profile.TetherDamping, 0.1f, 0.99f);
            float restPull = Mathf.Max(0f, _profile.TetherRestPull);
            float gravity = Mathf.Max(0f, _profile.TetherGravity);

            float idleBob = 0f;
            if (_motionState == CursorAccessoryMotionState.Idle && _profile.IdleBobAmplitude > 0f && _profile.IdleBobFrequency > 0f)
            {
                _idleBobPhase += dt * _profile.IdleBobFrequency * Mathf.PI * 2f;
                idleBob = Mathf.Sin(_idleBobPhase) * _profile.IdleBobAmplitude;
            }

            _tetherNodes[0] = startPos;
            _tetherPrevNodes[0] = startPos;

            for (int i = 1; i < nodeCount; i++)
            {
                Vector2 cur = _tetherNodes[i];
                Vector2 vel = (cur - _tetherPrevNodes[i]) * damping;
                _tetherPrevNodes[i] = cur;

                Vector2 restTarget = startPos + restDelta * (i / (float)(nodeCount - 1));
                bool isTip = i == nodeCount - 1;
                if (isTip)
                    restTarget.y += idleBob;

                Vector2 force = (restTarget - cur) * restPull + new Vector2(0f, -gravity * (isTip ? 0.55f : 0.35f));
                Vector2 next = cur + vel + force * dtSq;
                if (_pendingTetherClickImpulse && isTip)
                {
                    next.y += Mathf.Max(1.5f, _profile.ClickBouncePixels * 0.7f);
                    _pendingTetherClickImpulse = false;
                }

                _tetherNodes[i] = next;
            }
        }

        private void SolveTetherConstraints(int nodeCount, Vector2 startPos, float segLen)
        {
            for (int iter = 0; iter < TetherConstraintIterations; iter++)
            {
                _tetherNodes[0] = startPos;
                for (int i = 0; i < nodeCount - 1; i++)
                {
                    Vector2 delta = _tetherNodes[i + 1] - _tetherNodes[i];
                    float dist = delta.magnitude;
                    if (dist < 0.0001f)
                        continue;

                    float diff = (dist - segLen) / dist;
                    if (i == 0)
                    {
                        _tetherNodes[i + 1] -= delta * diff;
                    }
                    else
                    {
                        _tetherNodes[i] += delta * (diff * 0.5f);
                        _tetherNodes[i + 1] -= delta * (diff * 0.5f);
                    }
                }
            }
        }

        private void ClampTetherStretch(int nodeCount, Vector2 startPos, Vector2 restDelta, float maxSegLen)
        {
            _tetherNodes[0] = startPos;
            for (int i = 1; i < nodeCount; i++)
            {
                Vector2 prev = _tetherNodes[i - 1];
                Vector2 cur = _tetherNodes[i];
                if (!IsFiniteVector(cur))
                {
                    cur = prev + restDelta / (nodeCount - 1);
                    _tetherNodes[i] = cur;
                    _tetherPrevNodes[i] = cur;
                    continue;
                }

                Vector2 delta = cur - prev;
                float dist = delta.magnitude;
                if (dist > maxSegLen)
                    _tetherNodes[i] = prev + delta * (maxSegLen / dist);
            }
        }

        private Vector2 StepDirectFollowPosition(Vector2 localPointerPos, float unscaledDeltaTime)
        {
            Vector2 targetPos = localPointerPos + _profile.AnchorOffset;
            bool physicsActive = _animationsEnabled && _elasticityEnabled;
            if (!_hasFollowPosition || !physicsActive || _profile.FollowSmoothTime <= 0.0001f || unscaledDeltaTime <= 0f)
            {
                _followLocalPosition = targetPos;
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
                else if (deltaFromTarget.sqrMagnitude <= FollowDeadzonePixels * FollowDeadzonePixels)
                    nextPos = targetPos;
                _followLocalPosition = nextPos;
            }

            float verticalOffset = 0f;
            if (physicsActive)
            {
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
            }

            Vector2 finalPos = new Vector2(_followLocalPosition.x, _followLocalPosition.y + verticalOffset);
            if (_profile.PixelSnapPosition)
            {
                int scale = Mathf.Clamp(_profile.PixelScale, 1, 6);
                finalPos = SnapToGrid(finalPos, scale);
            }

            return finalPos;
        }

        private void HideVisualsForInvalidSample()
        {
            _hasPreviousPosition = false;
            _hasFollowPosition = false;
            _tetherInitialized = false;
            _tetherActiveCount = 0;
            _spriteImage.enabled = false;
            if (_tetherGraphic != null)
            {
                _tetherGraphic.ClearPath();
                _tetherGraphic.enabled = false;
            }
        }

        private static Vector2 SnapToGrid(Vector2 pos, int step)
        {
            if (step <= 1)
                return new Vector2(Mathf.Round(pos.x), Mathf.Round(pos.y));
            return new Vector2(
                Mathf.Round(pos.x / step) * step,
                Mathf.Round(pos.y / step) * step);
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

            // Tether graphic sits directly behind the accessory sprite in sibling order
            var tetherObject = new GameObject(
                "CursorAccessoryTether",
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(CursorPixelTetherGraphic));
            tetherObject.transform.SetParent(_overlayRect, false);
            var tetherRect = (RectTransform)tetherObject.transform;
            tetherRect.anchorMin = new Vector2(0.5f, 0.5f);
            tetherRect.anchorMax = new Vector2(0.5f, 0.5f);
            tetherRect.pivot = new Vector2(0.5f, 0.5f);
            tetherRect.anchoredPosition = Vector2.zero;
            tetherRect.sizeDelta = Vector2.zero;

            _tetherGraphic = tetherObject.GetComponent<CursorPixelTetherGraphic>();
            _tetherGraphic.raycastTarget = false;
            _tetherGraphic.enabled = false;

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

        private static bool IsFiniteVector(Vector2 v) =>
            !float.IsNaN(v.x) && !float.IsInfinity(v.x) && !float.IsNaN(v.y) && !float.IsInfinity(v.y);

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
