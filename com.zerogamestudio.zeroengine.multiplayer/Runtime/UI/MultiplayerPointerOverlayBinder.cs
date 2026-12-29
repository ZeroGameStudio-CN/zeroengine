#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Presence;

namespace ZeroEngine.Multiplayer.UI
{
    public readonly struct RenderedCursorSnapshot
    {
        public RenderedCursorSnapshot(
            int seatIndex,
            ulong occupancyGeneration,
            Vector2 localPosition,
            float alpha,
            string badgeText,
            string displayNameText,
            bool displayNameRichText,
            bool anyRaycastTargetEnabled,
            Sprite iconSprite,
            float pulseScale,
            uint styleVersion,
            PointerCoordinateSpace coordinateSpace,
            PointerInputSourceKind inputSource)
        {
            SeatIndex = seatIndex;
            OccupancyGeneration = occupancyGeneration;
            LocalPosition = localPosition;
            Alpha = alpha;
            BadgeText = badgeText ?? string.Empty;
            DisplayNameText = displayNameText ?? string.Empty;
            DisplayNameRichText = displayNameRichText;
            AnyRaycastTargetEnabled = anyRaycastTargetEnabled;
            IconSprite = iconSprite;
            PulseScale = pulseScale;
            StyleVersion = styleVersion;
            CoordinateSpace = coordinateSpace;
            InputSource = inputSource;
        }

        public int SeatIndex { get; }
        public ulong OccupancyGeneration { get; }
        public Vector2 LocalPosition { get; }
        public float Alpha { get; }
        public string BadgeText { get; }
        public string DisplayNameText { get; }
        public bool DisplayNameRichText { get; }
        public bool AnyRaycastTargetEnabled { get; }
        public Sprite IconSprite { get; }
        public float PulseScale { get; }
        public uint StyleVersion { get; }
        public PointerCoordinateSpace CoordinateSpace { get; }
        public PointerInputSourceKind InputSource { get; }
    }

    /// <summary>
    /// Pooled UGUI renderer and local-input sampler for <see cref="PointerPresenceMirror"/>.
    /// Supports <see cref="PointerCoordinateSpace.NormalizedContentRect"/> (against a shared content RectTransform),
    /// semantic UI target anchors, and <see cref="PointerCoordinateSpace.World2D"/>/<see cref="PointerCoordinateSpace.World3D"/>
    /// projection with strict behind-camera culling. Enforces <c>raycastTarget = false</c> on all cursor graphics,
    /// <c>richText = false</c> on untrusted player names, and strictly opt-in hardware cursor override (default OFF).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MultiplayerPointerOverlayBinder : MonoBehaviour
    {
        private sealed class CursorVisualInstance
        {
            public GameObject RootObject;
            public RectTransform RootRect;
            public CanvasGroup CanvasGroup;
            public Image IconImage;
            public Image PulseRingImage;
            public TMP_Text BadgeLabel;
            public TMP_Text DisplayNameLabel;
            public Graphic[] AllGraphics;

            public int SeatIndex = -1;
            public ulong OccupancyGeneration;
            public uint LoadedStyleVersion;
            public string LoadedStyleKey = string.Empty;
            public CancellationTokenSource StyleLoadCts;
            public float PulseRemainingSeconds;
            public float PulseDurationSeconds;
            public float CurrentPulseScale = 1f;

            public void CancelStyleLoad()
            {
                if (StyleLoadCts != null)
                {
                    try
                    {
                        StyleLoadCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }

                    StyleLoadCts.Dispose();
                    StyleLoadCts = null;
                }
            }

            public void DisableAllRaycastTargets()
            {
                if (CanvasGroup != null)
                {
                    CanvasGroup.blocksRaycasts = false;
                    CanvasGroup.interactable = false;
                }

                if (AllGraphics == null)
                {
                    return;
                }

                for (int i = 0; i < AllGraphics.Length; i++)
                {
                    if (AllGraphics[i] != null)
                    {
                        AllGraphics[i].raycastTarget = false;
                    }
                }
            }

            public bool HasAnyRaycastTargetEnabled()
            {
                if (CanvasGroup != null && (CanvasGroup.blocksRaycasts || CanvasGroup.interactable))
                {
                    return true;
                }

                if (AllGraphics == null)
                {
                    return false;
                }

                for (int i = 0; i < AllGraphics.Length; i++)
                {
                    if (AllGraphics[i] != null && AllGraphics[i].raycastTarget)
                    {
                        return true;
                    }
                }

                return false;
            }

            public void ResetForPool(Sprite defaultSprite)
            {
                CancelStyleLoad();
                SeatIndex = -1;
                OccupancyGeneration = 0ul;
                LoadedStyleVersion = 0u;
                LoadedStyleKey = string.Empty;
                PulseRemainingSeconds = 0f;
                PulseDurationSeconds = 0f;
                CurrentPulseScale = 1f;

                if (RootRect != null)
                {
                    RootRect.localScale = Vector3.one;
                }

                if (CanvasGroup != null)
                {
                    CanvasGroup.alpha = 0f;
                    CanvasGroup.blocksRaycasts = false;
                    CanvasGroup.interactable = false;
                }

                if (IconImage != null)
                {
                    IconImage.sprite = defaultSprite;
                    IconImage.color = Color.white;
                    IconImage.raycastTarget = false;
                }

                if (PulseRingImage != null)
                {
                    PulseRingImage.gameObject.SetActive(false);
                    PulseRingImage.raycastTarget = false;
                }

                if (BadgeLabel != null)
                {
                    BadgeLabel.richText = false;
                    BadgeLabel.raycastTarget = false;
                    BadgeLabel.SetText(string.Empty);
                }

                if (DisplayNameLabel != null)
                {
                    DisplayNameLabel.richText = false;
                    DisplayNameLabel.raycastTarget = false;
                    DisplayNameLabel.SetText(string.Empty);
                }

                if (RootObject != null)
                {
                    RootObject.SetActive(false);
                }
            }
        }

        [Header("Coordinate Space & Layer")]
        [SerializeField] private RectTransform contentRect;
        [SerializeField] private RectTransform cursorLayer;
        [SerializeField] private Camera worldCamera;
        [SerializeField] private Sprite defaultCursorSprite;
        [SerializeField] private Vector2 cursorVisualSize = new Vector2(28f, 28f);

        [Header("Behavior")]
        [SerializeField] private bool showLocalRemoteMirror;
        [SerializeField] private bool enableHardwareCursorOverride;
        [SerializeField] private float localSendRateHz = 20f;
        [SerializeField] private float localDeadzoneNormalized = 0.002f;
        [SerializeField] private float actionPulseDurationSeconds = 0.35f;
        [SerializeField] private float actionPulsePeakScale = 1.45f;
        [SerializeField] private bool showSeatBadges = true;
        [SerializeField] private bool showDisplayNames = true;

        private PointerPresenceMirror _mirror;
        private IPointerInputSampler _inputSampler;
        private MultiplayerHardwareCursorScope _hardwareCursorScope;
        private bool _ownsHardwareCursorScope;

        private ObjectPool<CursorVisualInstance> _cursorPool;
        private readonly Dictionary<int, CursorVisualInstance> _activeCursors =
            new Dictionary<int, CursorVisualInstance>(PointerPresenceConstants.MaxSeats);
        private readonly Dictionary<uint, RectTransform> _semanticTargets =
            new Dictionary<uint, RectTransform>(16);
        private readonly List<PointerMirrorSeatView> _visibleSeatsBuffer =
            new List<PointerMirrorSeatView>(PointerPresenceConstants.MaxSeats);
        private readonly HashSet<int> _seenSeatsBuffer = new HashSet<int>();
        private readonly List<int> _seatsToReleaseBuffer = new List<int>(PointerPresenceConstants.MaxSeats);

        private byte _localSeatIndex;
        private ulong _localOccupancyGeneration;
        private PointerCoordinateSpace _localCoordinateSpace = PointerCoordinateSpace.NormalizedContentRect;
        private uint _localPoseSequence;
        private uint _localActionSequence;
        private double _lastLocalSendSeconds = double.NegativeInfinity;
        private Vector3 _lastSentCoords;
        private bool _hasLastSentPose;
        private bool _localPointerActive;
        private PointerInputSourceKind _lastLocalSourceKind = PointerInputSourceKind.Mouse;
        private bool _isBound;

        /// <summary>Optional resolver mapping seat index to untrusted display name (rendered with richText=false).</summary>
        public Func<int, string> SeatDisplayNameResolver { get; set; }

        /// <summary>Optional async loader mapping styleKey -> Sprite (guarded by per-seat StyleVersion & cancellation).</summary>
        public Func<string, CancellationToken, Task<Sprite>> StyleSpriteLoader { get; set; }

        /// <summary>Optional resolver mapping screen position -> world position for World2D/World3D local sampling.</summary>
        public Func<Vector2, PointerCoordinateSpace, Vector3?> LocalWorldPointResolver { get; set; }

        /// <summary>Raised when a local pointer pose sample passes deadzone and rate limits.</summary>
        public event Action<PointerPoseSample> LocalPoseSampled;

        /// <summary>Raised when a local pointer action (ClickPulse, Ping, Hide) is produced.</summary>
        public event Action<PointerActionEvent> LocalActionSampled;

        /// <summary>Optional deterministic delta-time override for EditMode/PlayMode tests.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        /// <summary>Optional deterministic monotonic clock override (seconds) for EditMode/PlayMode tests.</summary>
        public Func<double> ClockSecondsProvider { get; set; }

        public PointerPresenceMirror Mirror => _mirror;
        public IPointerInputSampler InputSampler => _inputSampler;
        public MultiplayerHardwareCursorScope HardwareCursorScope => _hardwareCursorScope;
        public bool IsBound => _isBound;
        public int ActiveCursorCount => _activeCursors.Count;

        /// <summary>Strictly opt-in (default OFF) so multiplayer cursors never collide with ZeroEngine.Display.</summary>
        public bool EnableHardwareCursorOverride
        {
            get => enableHardwareCursorOverride;
            set
            {
                enableHardwareCursorOverride = value;
                if (_hardwareCursorScope != null)
                {
                    _hardwareCursorScope.IsEnabled = value;
                }
            }
        }

        public void ConfigureReferences(
            RectTransform sharedContentRect,
            RectTransform targetCursorLayer = null,
            Camera targetWorldCamera = null,
            Sprite defaultSprite = null)
        {
            contentRect = sharedContentRect;
            cursorLayer = targetCursorLayer != null ? targetCursorLayer : sharedContentRect;
            if (targetWorldCamera != null)
            {
                worldCamera = targetWorldCamera;
            }

            if (defaultSprite != null)
            {
                defaultCursorSprite = defaultSprite;
            }
        }

        public void Bind(
            PointerPresenceMirror mirror,
            IPointerInputSampler inputSampler = null,
            RectTransform sharedContentRect = null,
            Camera targetWorldCamera = null,
            MultiplayerHardwareCursorScope hardwareCursorScope = null)
        {
            Unbind();

            _mirror = mirror ?? throw new ArgumentNullException(nameof(mirror));
            _inputSampler = inputSampler ?? PointerInputSamplerRegistry.CreateDefault();
            if (sharedContentRect != null)
            {
                contentRect = sharedContentRect;
            }

            if (cursorLayer == null)
            {
                cursorLayer = contentRect != null ? contentRect : transform as RectTransform;
            }

            if (contentRect == null)
            {
                contentRect = cursorLayer != null ? cursorLayer : transform as RectTransform;
            }

            if (targetWorldCamera != null)
            {
                worldCamera = targetWorldCamera;
            }

            if (hardwareCursorScope != null)
            {
                _hardwareCursorScope = hardwareCursorScope;
                _ownsHardwareCursorScope = false;
                _hardwareCursorScope.IsEnabled = enableHardwareCursorOverride;
            }
            else if (enableHardwareCursorOverride)
            {
                _hardwareCursorScope = new MultiplayerHardwareCursorScope { IsEnabled = true };
                _ownsHardwareCursorScope = true;
            }

            EnsurePool();
            _mirror.ActionAccepted += HandleMirrorActionAccepted;
            _mirror.StyleChanged += HandleMirrorStyleChanged;
            _isBound = true;
        }

        public void Unbind()
        {
            if (_mirror != null)
            {
                _mirror.ActionAccepted -= HandleMirrorActionAccepted;
                _mirror.StyleChanged -= HandleMirrorStyleChanged;
                _mirror = null;
            }

            _isBound = false;
            _inputSampler = null;
            _localPointerActive = false;
            _hasLastSentPose = false;
            _lastLocalSendSeconds = double.NegativeInfinity;

            ReleaseAllActiveCursors();

            if (_hardwareCursorScope != null)
            {
                if (_ownsHardwareCursorScope)
                {
                    _hardwareCursorScope.Dispose();
                }
                else
                {
                    _hardwareCursorScope.RestoreSystemCursor();
                }

                _hardwareCursorScope = null;
                _ownsHardwareCursorScope = false;
            }
        }

        public void SetLocalSeatContext(
            byte localSeatIndex,
            ulong localOccupancyGeneration,
            PointerCoordinateSpace coordinateSpace = PointerCoordinateSpace.NormalizedContentRect)
        {
            _localSeatIndex = localSeatIndex;
            _localOccupancyGeneration = localOccupancyGeneration;
            _localCoordinateSpace = coordinateSpace;
            _hasLastSentPose = false;
        }

        public bool ApplyLocalHardwareCursor(Texture2D sourceTexture, Vector2 defaultHotspot, string styleKey = "")
        {
            if (!enableHardwareCursorOverride)
            {
                return false;
            }

            if (_hardwareCursorScope == null)
            {
                _hardwareCursorScope = new MultiplayerHardwareCursorScope { IsEnabled = true };
                _ownsHardwareCursorScope = true;
            }

            _hardwareCursorScope.IsEnabled = true;
            return _hardwareCursorScope.ApplyCursor(sourceTexture, defaultHotspot, styleKey);
        }

        public void RegisterSemanticTarget(uint semanticTargetId, RectTransform target)
        {
            if (semanticTargetId == 0u || target == null)
            {
                return;
            }

            _semanticTargets[semanticTargetId] = target;
        }

        public void UnregisterSemanticTarget(uint semanticTargetId)
        {
            if (semanticTargetId == 0u)
            {
                return;
            }

            _semanticTargets.Remove(semanticTargetId);
        }

        public void ClearSemanticTargets()
        {
            _semanticTargets.Clear();
        }

        /// <summary>
        /// Projects a <see cref="PointerCoordinateSpace.World2D"/> or <see cref="PointerCoordinateSpace.World3D"/>
        /// world coordinate to screen pixels, strictly culling non-finite values and points behind the camera
        /// (<c>vp.z &lt;= 0.001f</c>).
        /// </summary>
        public static bool TryProjectWorldPoint(
            Camera camera,
            PointerCoordinateSpace space,
            Vector3 worldPoint,
            out Vector2 screenPoint)
        {
            screenPoint = Vector2.zero;
            if (camera == null || space == PointerCoordinateSpace.NormalizedContentRect)
            {
                return false;
            }

            if (!IsFinite(worldPoint.x) || !IsFinite(worldPoint.y) || !IsFinite(worldPoint.z))
            {
                return false;
            }

            Vector3 vp = camera.WorldToViewportPoint(worldPoint);
            if (!IsFinite(vp.x) || !IsFinite(vp.y) || !IsFinite(vp.z) || vp.z <= 0.001f)
            {
                return false;
            }

            Vector3 sp = camera.WorldToScreenPoint(worldPoint);
            if (!IsFinite(sp.x) || !IsFinite(sp.y))
            {
                return false;
            }

            screenPoint = new Vector2(sp.x, sp.y);
            return true;
        }

        /// <summary>
        /// Samples local pointer input and emits quantized poses/actions when bound with a valid local occupancy.
        /// </summary>
        public void StepLocalSampling(double nowSeconds)
        {
            if (!_isBound || _mirror == null || _inputSampler == null ||
                _localOccupancyGeneration == 0ul || !_mirror.IsEnabled)
            {
                return;
            }

            if (!_inputSampler.TrySample(out PointerInputSample sample))
            {
                return;
            }

            _lastLocalSourceKind = sample.SourceKind;

            if (sample.ShouldHide || !sample.HasPointer)
            {
                EmitLocalHideIfActive(sample.SourceKind);
                return;
            }

            if (!TrySampleToCoordinates(sample.ScreenPosition, _localCoordinateSpace, out Vector3 coords))
            {
                return;
            }

            bool hasAction = sample.PrimaryActionPressed || sample.SecondaryActionPressed;
            float minInterval = localSendRateHz > 0f ? 1f / localSendRateHz : 0f;
            bool rateReady = !_hasLastSentPose || (nowSeconds - _lastLocalSendSeconds) >= minInterval;
            bool movedEnough = !_hasLastSentPose ||
                               Vector3.SqrMagnitude(coords - _lastSentCoords) >= localDeadzoneNormalized * localDeadzoneNormalized;

            if (hasAction || (rateReady && movedEnough))
            {
                PointerWorldBounds bounds = _mirror.WorldBounds;
                if (PointerQuantizer.TryQuantizePosition(
                        _localCoordinateSpace,
                        coords.x,
                        coords.y,
                        coords.z,
                        in bounds,
                        out ushort qx,
                        out ushort qy,
                        out ushort qz,
                        clamp: true))
                {
                    _localPoseSequence = PointerPresenceConstants.NextSequence(_localPoseSequence);
                    PointerPoseSample pose = new PointerPoseSample(
                        _localPoseSequence,
                        _localSeatIndex,
                        _localOccupancyGeneration,
                        _mirror.GateGeneration,
                        _localCoordinateSpace,
                        sample.SourceKind,
                        qx,
                        qy,
                        qz,
                        sample.SemanticTargetId,
                        bounds.MapVersion);

                    _lastSentCoords = coords;
                    _hasLastSentPose = true;
                    _localPointerActive = true;
                    _lastLocalSendSeconds = nowSeconds;

                    LocalPoseSampled?.Invoke(pose);

                    if (hasAction)
                    {
                        _localActionSequence = PointerPresenceConstants.NextSequence(_localActionSequence);
                        PointerActionKind kind = sample.SecondaryActionPressed
                            ? PointerActionKind.Ping
                            : PointerActionKind.ClickPulse;
                        PointerActionEvent action = new PointerActionEvent(
                            _localActionSequence,
                            _localSeatIndex,
                            _localOccupancyGeneration,
                            _mirror.GateGeneration,
                            kind,
                            _localCoordinateSpace,
                            sample.SourceKind,
                            qx,
                            qy,
                            qz,
                            actionStyleId: 0,
                            effectivePoseSequence: _localPoseSequence,
                            semanticTargetId: sample.SemanticTargetId,
                            mapVersion: bounds.MapVersion);
                        LocalActionSampled?.Invoke(action);
                    }
                }
            }
        }

        /// <summary>
        /// Advances mirror smoothing/idle fade and updates all pooled remote cursor views in a single batched pass.
        /// </summary>
        public void StepRender(float deltaTime, double nowSeconds)
        {
            if (!_isBound || _mirror == null)
            {
                return;
            }

            float safeDt = IsFinite(deltaTime) && deltaTime > 0f ? deltaTime : 0f;
            _mirror.Tick(safeDt, nowSeconds);

            _visibleSeatsBuffer.Clear();
            _mirror.GetVisibleSeats(_visibleSeatsBuffer, excludeLocalSeat: !showLocalRemoteMirror);

            _seenSeatsBuffer.Clear();
            for (int i = 0; i < _visibleSeatsBuffer.Count; i++)
            {
                PointerMirrorSeatView view = _visibleSeatsBuffer[i];
                if (!TryResolveCursorLocalPosition(in view, out Vector2 localPos))
                {
                    continue;
                }

                _seenSeatsBuffer.Add(view.SeatIndex);
                CursorVisualInstance visual = GetOrAcquireVisual(in view);
                UpdateVisualFromSeat(visual, in view, localPos, safeDt);
            }

            _seatsToReleaseBuffer.Clear();
            foreach (KeyValuePair<int, CursorVisualInstance> kvp in _activeCursors)
            {
                if (!_seenSeatsBuffer.Contains(kvp.Key))
                {
                    _seatsToReleaseBuffer.Add(kvp.Key);
                }
            }

            for (int i = 0; i < _seatsToReleaseBuffer.Count; i++)
            {
                ReleaseActiveCursor(_seatsToReleaseBuffer[i]);
            }
        }

        public bool TryGetRenderedCursor(int seatIndex, out RenderedCursorSnapshot snapshot)
        {
            snapshot = default(RenderedCursorSnapshot);
            if (!_activeCursors.TryGetValue(seatIndex, out CursorVisualInstance visual) || visual == null)
            {
                return false;
            }

            PointerMirrorSeatView mirrorView = default(PointerMirrorSeatView);
            if (_mirror != null)
            {
                _mirror.TryGetSeatView(seatIndex, out mirrorView);
            }

            snapshot = new RenderedCursorSnapshot(
                seatIndex,
                visual.OccupancyGeneration,
                visual.RootRect != null ? visual.RootRect.anchoredPosition : Vector2.zero,
                visual.CanvasGroup != null ? visual.CanvasGroup.alpha : 1f,
                visual.BadgeLabel != null ? visual.BadgeLabel.text : string.Empty,
                visual.DisplayNameLabel != null ? visual.DisplayNameLabel.text : string.Empty,
                visual.DisplayNameLabel != null && visual.DisplayNameLabel.richText,
                visual.HasAnyRaycastTargetEnabled(),
                visual.IconImage != null ? visual.IconImage.sprite : null,
                visual.CurrentPulseScale,
                visual.LoadedStyleVersion,
                mirrorView.CoordinateSpace,
                mirrorView.InputSource);
            return true;
        }

        public bool TryGetCursorViewComponents(
            int seatIndex,
            out Graphic iconGraphic,
            out TMP_Text nameText,
            out TMP_Text badgeText)
        {
            iconGraphic = null;
            nameText = null;
            badgeText = null;
            if (!_activeCursors.TryGetValue(seatIndex, out CursorVisualInstance visual) || visual == null)
            {
                return false;
            }

            iconGraphic = visual.IconImage;
            nameText = visual.DisplayNameLabel;
            badgeText = visual.BadgeLabel;
            return true;
        }

        private void Update()
        {
            if (!_isBound)
            {
                return;
            }

            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            double now = ClockSecondsProvider != null ? ClockSecondsProvider() : Time.unscaledTimeAsDouble;
            StepLocalSampling(now);
            StepRender(dt, now);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            _inputSampler?.NotifyApplicationFocus(hasFocus);
            if (!hasFocus)
            {
                EmitLocalHideIfActive(_lastLocalSourceKind);
            }
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            _inputSampler?.NotifyApplicationPause(pauseStatus);
            if (pauseStatus)
            {
                EmitLocalHideIfActive(_lastLocalSourceKind);
            }
        }

        private void OnDisable()
        {
            EmitLocalHideIfActive(_lastLocalSourceKind);
            ReleaseAllActiveCursors();
            _hardwareCursorScope?.RestoreSystemCursor();
        }

        private void OnDestroy()
        {
            Unbind();
            _cursorPool?.Clear();
            _cursorPool = null;
            _semanticTargets.Clear();
        }

        private void EmitLocalHideIfActive(PointerInputSourceKind sourceKind)
        {
            if (!_localPointerActive || _mirror == null || _localOccupancyGeneration == 0ul)
            {
                return;
            }

            _localPointerActive = false;
            _localActionSequence = PointerPresenceConstants.NextSequence(_localActionSequence);
            PointerActionEvent hideEvent = new PointerActionEvent(
                _localActionSequence,
                _localSeatIndex,
                _localOccupancyGeneration,
                _mirror.GateGeneration,
                PointerActionKind.Hide,
                _localCoordinateSpace,
                sourceKind,
                0,
                0,
                0,
                actionStyleId: 0,
                effectivePoseSequence: _localPoseSequence,
                semanticTargetId: 0u,
                mapVersion: _mirror.WorldBounds.MapVersion);
            LocalActionSampled?.Invoke(hideEvent);
        }

        private void HandleMirrorActionAccepted(PointerActionEvent action)
        {
            if (action.ActionKind == PointerActionKind.Hide)
            {
                // Respect Mirror's Hide watermark: a late Hide(seq=100) after Pose(seq=101) keeps IsVisible == true.
                if (_mirror == null ||
                    !_mirror.TryGetSeatView(action.SeatIndex, out PointerMirrorSeatView seatView) ||
                    !seatView.IsVisible)
                {
                    ReleaseActiveCursor(action.SeatIndex);
                }

                return;
            }

            if (action.ActionKind != PointerActionKind.ClickPulse &&
                action.ActionKind != PointerActionKind.Ping)
            {
                return;
            }

            if (_activeCursors.TryGetValue(action.SeatIndex, out CursorVisualInstance visual) && visual != null)
            {
                float duration = actionPulseDurationSeconds > 0.01f ? actionPulseDurationSeconds : 0.35f;
                visual.PulseDurationSeconds = duration;
                visual.PulseRemainingSeconds = duration;
                if (visual.PulseRingImage != null)
                {
                    visual.PulseRingImage.gameObject.SetActive(true);
                }
            }
        }

        private void HandleMirrorStyleChanged(PointerStyleUpdate style)
        {
            if (_activeCursors.TryGetValue(style.SeatIndex, out CursorVisualInstance visual) &&
                visual != null &&
                visual.OccupancyGeneration == style.OccupancyGeneration)
            {
                BeginStyleSpriteLoadIfNeeded(visual, style.StyleVersion, style.StyleKey);
            }
        }

        private bool TrySampleToCoordinates(Vector2 screenPosition, PointerCoordinateSpace space, out Vector3 coords)
        {
            coords = Vector3.zero;
            if (!IsFinite(screenPosition.x) || !IsFinite(screenPosition.y))
            {
                return false;
            }

            if (space == PointerCoordinateSpace.NormalizedContentRect)
            {
                RectTransform rectTransform = contentRect != null ? contentRect : cursorLayer;
                if (rectTransform == null)
                {
                    return false;
                }

                Camera uiCam = ResolveCanvasCamera(rectTransform);
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                        rectTransform,
                        screenPosition,
                        uiCam,
                        out Vector2 localPoint))
                {
                    return false;
                }

                Rect r = rectTransform.rect;
                if (r.width <= 0.0001f || r.height <= 0.0001f)
                {
                    return false;
                }

                float nx = Mathf.Clamp01((localPoint.x - r.xMin) / r.width);
                float ny = Mathf.Clamp01((localPoint.y - r.yMin) / r.height);
                coords = new Vector3(nx, ny, 0f);
                return true;
            }

            Func<Vector2, PointerCoordinateSpace, Vector3?> worldResolver = LocalWorldPointResolver;
            if (worldResolver != null)
            {
                Vector3? resolved = worldResolver(screenPosition, space);
                if (resolved.HasValue &&
                    IsFinite(resolved.Value.x) &&
                    IsFinite(resolved.Value.y) &&
                    IsFinite(resolved.Value.z))
                {
                    coords = resolved.Value;
                    return true;
                }
            }

            return false;
        }

        private bool TryResolveCursorLocalPosition(in PointerMirrorSeatView view, out Vector2 localPosition)
        {
            localPosition = Vector2.zero;
            RectTransform layer = cursorLayer != null ? cursorLayer : contentRect;
            if (layer == null)
            {
                return false;
            }

            // 1. Semantic UI target anchor takes precedence when registered and active.
            if (view.SemanticTargetId != 0u &&
                _semanticTargets.TryGetValue(view.SemanticTargetId, out RectTransform semanticTarget))
            {
                if (semanticTarget != null && semanticTarget.gameObject.activeInHierarchy)
                {
                    Vector3 worldCenter = semanticTarget.TransformPoint(semanticTarget.rect.center);
                    Vector3 inLayer = layer.InverseTransformPoint(worldCenter);
                    if (IsFinite(inLayer.x) && IsFinite(inLayer.y))
                    {
                        localPosition = new Vector2(inLayer.x, inLayer.y);
                        return true;
                    }
                }
                else if (semanticTarget == null)
                {
                    _semanticTargets.Remove(view.SemanticTargetId);
                }
            }

            // 2. Shared logical content rect normalized mapping.
            if (view.CoordinateSpace == PointerCoordinateSpace.NormalizedContentRect)
            {
                RectTransform basis = contentRect != null ? contentRect : layer;
                Rect r = basis.rect;
                float localX = r.xMin + Mathf.Clamp01(view.CurrentX) * r.width;
                float localY = r.yMin + Mathf.Clamp01(view.CurrentY) * r.height;
                if (ReferenceEquals(basis, layer))
                {
                    localPosition = new Vector2(localX, localY);
                }
                else
                {
                    Vector3 worldPt = basis.TransformPoint(new Vector3(localX, localY, 0f));
                    Vector3 inLayer = layer.InverseTransformPoint(worldPt);
                    localPosition = new Vector2(inLayer.x, inLayer.y);
                }

                return IsFinite(localPosition.x) && IsFinite(localPosition.y);
            }

            // 3. World2D / World3D projection with strict behind-camera cull.
            Camera cam = worldCamera != null ? worldCamera : Camera.main;
            Vector3 worldPoint = new Vector3(view.CurrentX, view.CurrentY, view.CurrentZ);
            if (!TryProjectWorldPoint(cam, view.CoordinateSpace, worldPoint, out Vector2 screenPoint))
            {
                return false;
            }

            Camera uiCamera = ResolveCanvasCamera(layer);
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(layer, screenPoint, uiCamera, out localPosition))
            {
                return false;
            }

            return IsFinite(localPosition.x) && IsFinite(localPosition.y);
        }

        private CursorVisualInstance GetOrAcquireVisual(in PointerMirrorSeatView view)
        {
            if (_activeCursors.TryGetValue(view.SeatIndex, out CursorVisualInstance existing) && existing != null)
            {
                if (existing.OccupancyGeneration != view.OccupancyGeneration)
                {
                    existing.CancelStyleLoad();
                    existing.OccupancyGeneration = view.OccupancyGeneration;
                    existing.LoadedStyleVersion = 0u;
                    existing.LoadedStyleKey = string.Empty;
                    existing.PulseRemainingSeconds = 0f;
                    existing.CurrentPulseScale = 1f;
                    if (existing.IconImage != null)
                    {
                        existing.IconImage.sprite = defaultCursorSprite;
                    }
                }

                return existing;
            }

            EnsurePool();
            CursorVisualInstance visual = _cursorPool.Get();
            visual.SeatIndex = view.SeatIndex;
            visual.OccupancyGeneration = view.OccupancyGeneration;
            visual.RootObject.SetActive(true);
            visual.DisableAllRaycastTargets();
            ApplySeatPalette(visual, view.SeatIndex);
            _activeCursors[view.SeatIndex] = visual;
            return visual;
        }

        private void UpdateVisualFromSeat(
            CursorVisualInstance visual,
            in PointerMirrorSeatView view,
            Vector2 localPosition,
            float dt)
        {
            if (visual.RootRect != null)
            {
                visual.RootRect.anchoredPosition = localPosition;
            }

            if (visual.CanvasGroup != null)
            {
                visual.CanvasGroup.alpha = Mathf.Clamp01(view.Alpha);
                visual.CanvasGroup.blocksRaycasts = false;
                visual.CanvasGroup.interactable = false;
            }

            ApplySeatPalette(visual, view.SeatIndex);

            if (visual.DisplayNameLabel != null)
            {
                visual.DisplayNameLabel.richText = false;
                visual.DisplayNameLabel.raycastTarget = false;
                string resolvedName = showDisplayNames && SeatDisplayNameResolver != null
                    ? SeatDisplayNameResolver(view.SeatIndex) ?? string.Empty
                    : string.Empty;
                bool hasName = showDisplayNames && !string.IsNullOrEmpty(resolvedName);
                visual.DisplayNameLabel.gameObject.SetActive(hasName);
                if (hasName && !string.Equals(visual.DisplayNameLabel.text, resolvedName, StringComparison.Ordinal))
                {
                    visual.DisplayNameLabel.SetText(resolvedName);
                }
            }

            if (view.StyleVersion > visual.LoadedStyleVersion)
            {
                BeginStyleSpriteLoadIfNeeded(visual, view.StyleVersion, view.StyleKey);
            }

            // Advance click/ping pulse animation using unscaled dt (no DOTween).
            if (visual.PulseRemainingSeconds > 0f && visual.PulseDurationSeconds > 0f)
            {
                visual.PulseRemainingSeconds = Mathf.Max(0f, visual.PulseRemainingSeconds - dt);
                float progress = 1f - (visual.PulseRemainingSeconds / visual.PulseDurationSeconds);
                float pulseScale = progress < 0.5f
                    ? Mathf.Lerp(1f, Mathf.Max(1f, actionPulsePeakScale), progress * 2f)
                    : Mathf.Lerp(Mathf.Max(1f, actionPulsePeakScale), 1f, (progress - 0.5f) * 2f);
                visual.CurrentPulseScale = pulseScale;
                if (visual.RootRect != null)
                {
                    visual.RootRect.localScale = new Vector3(pulseScale, pulseScale, 1f);
                }

                if (visual.PulseRingImage != null)
                {
                    bool active = visual.PulseRemainingSeconds > 0f;
                    visual.PulseRingImage.gameObject.SetActive(active);
                    if (active)
                    {
                        Color ringColor = visual.PulseRingImage.color;
                        ringColor.a = 1f - progress;
                        visual.PulseRingImage.color = ringColor;
                    }
                }
            }
            else if (!Mathf.Approximately(visual.CurrentPulseScale, 1f))
            {
                visual.CurrentPulseScale = 1f;
                if (visual.RootRect != null)
                {
                    visual.RootRect.localScale = Vector3.one;
                }

                if (visual.PulseRingImage != null && visual.PulseRingImage.gameObject.activeSelf)
                {
                    visual.PulseRingImage.gameObject.SetActive(false);
                }
            }
        }

        private void ApplySeatPalette(CursorVisualInstance visual, int seatIndex)
        {
            SeatVisualStyle style = SeatVisualPalette.GetStyle(seatIndex);
            Color primary = new Color(
                style.PrimaryColor.FloatR,
                style.PrimaryColor.FloatG,
                style.PrimaryColor.FloatB,
                style.PrimaryColor.FloatA);
            Color accent = new Color(
                style.AccentColor.FloatR,
                style.AccentColor.FloatG,
                style.AccentColor.FloatB,
                style.AccentColor.FloatA);

            if (visual.IconImage != null)
            {
                visual.IconImage.color = primary;
                visual.IconImage.raycastTarget = false;
            }

            if (visual.PulseRingImage != null)
            {
                Color c = accent;
                c.a = visual.PulseRingImage.color.a;
                visual.PulseRingImage.color = c;
                visual.PulseRingImage.raycastTarget = false;
            }

            if (visual.BadgeLabel != null)
            {
                visual.BadgeLabel.richText = false;
                visual.BadgeLabel.raycastTarget = false;
                visual.BadgeLabel.gameObject.SetActive(showSeatBadges);
                if (showSeatBadges && !string.Equals(visual.BadgeLabel.text, style.ShortBadge, StringComparison.Ordinal))
                {
                    visual.BadgeLabel.SetText(style.ShortBadge);
                }

                visual.BadgeLabel.color = accent;
            }
        }

        private void BeginStyleSpriteLoadIfNeeded(CursorVisualInstance visual, uint styleVersion, string styleKey)
        {
            if (styleVersion == 0u || styleVersion <= visual.LoadedStyleVersion)
            {
                return;
            }

            visual.LoadedStyleVersion = styleVersion;
            visual.LoadedStyleKey = styleKey ?? string.Empty;
            visual.CancelStyleLoad();

            if (string.IsNullOrEmpty(styleKey) || StyleSpriteLoader == null)
            {
                if (visual.IconImage != null)
                {
                    visual.IconImage.sprite = defaultCursorSprite;
                }

                return;
            }

            CancellationTokenSource cts = new CancellationTokenSource();
            visual.StyleLoadCts = cts;
            int seatIndex = visual.SeatIndex;
            ulong occGen = visual.OccupancyGeneration;
            _ = LoadStyleSpriteAsync(visual, seatIndex, occGen, styleVersion, styleKey, cts);
        }

        private async Task LoadStyleSpriteAsync(
            CursorVisualInstance visual,
            int seatIndex,
            ulong occupancyGeneration,
            uint styleVersion,
            string styleKey,
            CancellationTokenSource cts)
        {
            // Capture value-type token before awaiting so CancelStyleLoad() disposing cts never causes ObjectDisposedException.
            CancellationToken token = cts.Token;
            Sprite loaded = null;
            try
            {
                Func<string, CancellationToken, Task<Sprite>> loader = StyleSpriteLoader;
                if (loader != null)
                {
                    loaded = await loader(styleKey, token);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(visual.StyleLoadCts, cts))
                {
                    visual.StyleLoadCts = null;
                    cts.Dispose();
                }
            }

            if (token.IsCancellationRequested || !_isBound)
            {
                return;
            }

            if (!_activeCursors.TryGetValue(seatIndex, out CursorVisualInstance current) ||
                !ReferenceEquals(current, visual) ||
                visual.OccupancyGeneration != occupancyGeneration ||
                visual.LoadedStyleVersion != styleVersion)
            {
                return;
            }

            if (visual.IconImage != null)
            {
                visual.IconImage.sprite = loaded != null ? loaded : defaultCursorSprite;
            }
        }

        private void EnsurePool()
        {
            if (_cursorPool != null)
            {
                return;
            }

            _cursorPool = new ObjectPool<CursorVisualInstance>(
                createFunc: CreateCursorVisual,
                actionOnGet: null,
                actionOnRelease: OnReleaseCursorVisual,
                actionOnDestroy: OnDestroyCursorVisual,
                collectionCheck: false,
                defaultCapacity: 8,
                maxSize: PointerPresenceConstants.MaxSeats);
        }

        private CursorVisualInstance CreateCursorVisual()
        {
            RectTransform parent = cursorLayer != null ? cursorLayer : (RectTransform)transform;
            GameObject root = new GameObject("RemotePointerCursor", typeof(RectTransform), typeof(CanvasGroup));
            root.transform.SetParent(parent, false);

            RectTransform rootRect = (RectTransform)root.transform;
            rootRect.sizeDelta = cursorVisualSize;
            rootRect.anchorMin = new Vector2(0.5f, 0.5f);
            rootRect.anchorMax = new Vector2(0.5f, 0.5f);
            rootRect.pivot = new Vector2(0.5f, 0.5f);

            CanvasGroup cg = root.GetComponent<CanvasGroup>();
            cg.blocksRaycasts = false;
            cg.interactable = false;

            GameObject iconObj = new GameObject("CursorIcon", typeof(RectTransform), typeof(Image));
            iconObj.transform.SetParent(rootRect, false);
            RectTransform iconRect = (RectTransform)iconObj.transform;
            iconRect.anchorMin = Vector2.zero;
            iconRect.anchorMax = Vector2.one;
            iconRect.offsetMin = Vector2.zero;
            iconRect.offsetMax = Vector2.zero;
            Image iconImage = iconObj.GetComponent<Image>();
            iconImage.sprite = defaultCursorSprite;
            iconImage.raycastTarget = false;

            GameObject ringObj = new GameObject("PulseRing", typeof(RectTransform), typeof(Image));
            ringObj.transform.SetParent(rootRect, false);
            RectTransform ringRect = (RectTransform)ringObj.transform;
            ringRect.sizeDelta = cursorVisualSize * 1.4f;
            Image ringImage = ringObj.GetComponent<Image>();
            ringImage.raycastTarget = false;
            ringObj.SetActive(false);

            GameObject badgeObj = new GameObject("SeatBadge", typeof(RectTransform), typeof(TextMeshProUGUI));
            badgeObj.transform.SetParent(rootRect, false);
            RectTransform badgeRect = (RectTransform)badgeObj.transform;
            badgeRect.anchoredPosition = new Vector2(cursorVisualSize.x * 0.7f, cursorVisualSize.y * 0.4f);
            badgeRect.sizeDelta = new Vector2(48f, 22f);
            TextMeshProUGUI badgeText = badgeObj.GetComponent<TextMeshProUGUI>();
            badgeText.fontSize = 14f;
            badgeText.richText = false;
            badgeText.raycastTarget = false;
            badgeText.textWrappingMode = TextWrappingModes.NoWrap;

            GameObject nameObj = new GameObject("DisplayName", typeof(RectTransform), typeof(TextMeshProUGUI));
            nameObj.transform.SetParent(rootRect, false);
            RectTransform nameRect = (RectTransform)nameObj.transform;
            nameRect.anchoredPosition = new Vector2(0f, -cursorVisualSize.y * 0.85f);
            nameRect.sizeDelta = new Vector2(180f, 24f);
            TextMeshProUGUI nameText = nameObj.GetComponent<TextMeshProUGUI>();
            nameText.fontSize = 14f;
            nameText.richText = false;
            nameText.raycastTarget = false;
            nameText.textWrappingMode = TextWrappingModes.NoWrap;
            nameText.alignment = TextAlignmentOptions.Center;

            CursorVisualInstance instance = new CursorVisualInstance
            {
                RootObject = root,
                RootRect = rootRect,
                CanvasGroup = cg,
                IconImage = iconImage,
                PulseRingImage = ringImage,
                BadgeLabel = badgeText,
                DisplayNameLabel = nameText,
                AllGraphics = root.GetComponentsInChildren<Graphic>(true)
            };
            instance.ResetForPool(defaultCursorSprite);
            return instance;
        }

        private void OnReleaseCursorVisual(CursorVisualInstance instance)
        {
            instance?.ResetForPool(defaultCursorSprite);
        }

        private static void OnDestroyCursorVisual(CursorVisualInstance instance)
        {
            if (instance == null)
            {
                return;
            }

            instance.CancelStyleLoad();
            if (instance.RootObject != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(instance.RootObject);
                }
                else
                {
                    DestroyImmediate(instance.RootObject);
                }

                instance.RootObject = null;
            }
        }

        private void ReleaseActiveCursor(int seatIndex)
        {
            if (_activeCursors.TryGetValue(seatIndex, out CursorVisualInstance visual))
            {
                _activeCursors.Remove(seatIndex);
                if (visual != null && _cursorPool != null)
                {
                    _cursorPool.Release(visual);
                }
            }
        }

        private void ReleaseAllActiveCursors()
        {
            if (_activeCursors.Count == 0)
            {
                return;
            }

            _seatsToReleaseBuffer.Clear();
            foreach (int seatIndex in _activeCursors.Keys)
            {
                _seatsToReleaseBuffer.Add(seatIndex);
            }

            for (int i = 0; i < _seatsToReleaseBuffer.Count; i++)
            {
                ReleaseActiveCursor(_seatsToReleaseBuffer[i]);
            }

            _activeCursors.Clear();
        }

        private static Camera ResolveCanvasCamera(RectTransform rectTransform)
        {
            if (rectTransform == null)
            {
                return null;
            }

            Canvas canvas = rectTransform.GetComponentInParent<Canvas>();
            if (canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                return null;
            }

            return canvas.worldCamera;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
#endif
