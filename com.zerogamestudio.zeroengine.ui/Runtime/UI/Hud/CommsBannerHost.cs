using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.Toast;

namespace ZeroEngine.UI.Hud
{
    /// <summary>
    /// Optional portrait animation driver (for lip-sync, eye blinks, or custom shaders)
    /// without coupling ZeroEngine.UI to any specific portrait or dialogue package.
    /// </summary>
    public interface ICommsPortraitDriver : IDisposable
    {
        void Bind(Image portraitImage, Sprite sprite, string speakerKey, bool cutoutPortrait);
        void OnCharacterRevealed(char character, int index);
        void OnRevealCompleted();
        void Tick(float unscaledTime, float deltaTime, float elapsed, bool isSpeaking, bool isClosing);
        void Reset();
    }

    /// <summary>
    /// Immutable payload for showing a single live-radio comms line.
    /// </summary>
    public readonly struct CommsBannerRequest
    {
        public readonly string SpeakerName;
        public readonly string SpeakerKey;
        public readonly string Message;
        public readonly Sprite Portrait;
        public readonly Color AccentColor;
        public readonly float AutoDismissSeconds;
        public readonly float CharactersPerSecond;
        public readonly ICommsPortraitDriver PortraitDriver;

        public CommsBannerRequest(
            string speakerName,
            string message,
            Sprite portrait = null,
            Color accentColor = default,
            float autoDismissSeconds = 0f,
            float charactersPerSecond = 42f,
            string speakerKey = null,
            ICommsPortraitDriver portraitDriver = null)
        {
            SpeakerName = speakerName ?? string.Empty;
            SpeakerKey = string.IsNullOrEmpty(speakerKey) ? SpeakerName : speakerKey;
            Message = message ?? string.Empty;
            Portrait = portrait;
            AccentColor = accentColor;
            AutoDismissSeconds = autoDismissSeconds;
            CharactersPerSecond = charactersPerSecond;
            PortraitDriver = portraitDriver;
        }
    }

    /// <summary>
    /// Self-contained, dialogue-framework-free live-radio comms banner host.
    /// Manages its own UGUI hierarchy, fixed portrait aperture, typewriter reveal,
    /// Toast TopCenter hold arbitration, and bottom-edge reporting for piercing errors.
    /// </summary>
    public sealed class CommsBannerHost : MonoBehaviour
    {
        private const float EntryDuration = 0.22f;
        private const float MessageEntryDuration = 0.20f;
        private const float MessageEntryDelay = 0.04f;
        private const float PortraitEntryDelay = 0.02f;
        private const float ExitDuration = 0.18f;

        private sealed class LineHandle : IDisposable
        {
            private CommsBannerHost host;
            private readonly int token;
            private bool disposed;

            internal LineHandle(CommsBannerHost owner, int lineToken)
            {
                host = owner;
                token = lineToken;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                var owner = host;
                host = null;
                if (owner) owner.DismissToken(token, immediate: false);
            }
        }

        private readonly Vector3[] screenCorners = new Vector3[4];

        private EditorialHudTheme theme;
        private Canvas ownedCanvas;
        private RectTransform containerRoot;
        private RectTransform cardRect;
        private RectTransform maskRect;
        private RectTransform textRect;
        private RectTransform nameRect;
        private CanvasGroup cardOpacity;
        private CanvasGroup portraitOpacity;
        private CanvasGroup nameOpacity;
        private CanvasGroup bodyOpacity;
        private Image portraitImage;
        private TextMeshProUGUI nameLabel;
        private TextMeshProUGUI bodyLabel;
        private CommsBannerPlate plate;

        private ToastAnchorHold topCenterHold;
        private ICommsPortraitDriver activeDriver;
        private Sprite cachedSprite;
        private Rect cachedSpritePixels;
        private bool cachedSpriteCutout;

        private int activeToken;
        private bool hasActiveLine;
        private bool isClosing;
        private float lineStartedAt;
        private float closeStartedAt;
        private float autoDismissAfterReveal;
        private float charsPerSecond;
        private float revealedFloat;
        private int revealedCount;
        private int totalChars;
        private float revealCompletedAt = -1f;
        private string activeMessage = string.Empty;
        private bool initialized;

        public EditorialHudTheme Theme => theme ?? (theme = EditorialHudTheme.CreateDefault());
        public bool IsVisible => cardRect && cardRect.gameObject.activeInHierarchy && (hasActiveLine || isClosing);
        public bool HasActiveLine => hasActiveLine;
        public RectTransform CardRect => cardRect;
        public RectTransform PortraitMaskRect => maskRect;
        public TMP_Text SpeakerLabel => nameLabel;
        public TMP_Text BodyLabel => bodyLabel;

        /// <summary>
        /// Creates a standalone CommsBannerHost attached either to an existing canvas transform
        /// or to its own dedicated ScreenSpaceOverlay Canvas.
        /// </summary>
        public static CommsBannerHost Create(Transform parentCanvas = null, EditorialHudTheme hudTheme = null, string name = "ZeroEngine Comms Banner")
        {
            var resolvedTheme = hudTheme ?? EditorialHudTheme.CreateDefault();
            GameObject go;
            if (parentCanvas)
            {
                go = new GameObject(name, typeof(RectTransform));
                go.layer = parentCanvas.gameObject.layer;
                var rt = (RectTransform)go.transform;
                rt.SetParent(parentCanvas, false);
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
                rt.localScale = Vector3.one;
            }
            else
            {
                go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                var canvas = go.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = resolvedTheme.CommsSortingOrder;
                var scaler = go.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 1f;
                if (Application.isPlaying) DontDestroyOnLoad(go);
            }

            var host = go.AddComponent<CommsBannerHost>();
            host.Initialize(resolvedTheme, parentCanvas ? null : go.GetComponent<Canvas>());
            return host;
        }

        public void Initialize(EditorialHudTheme hudTheme = null, Canvas dedicatedCanvas = null)
        {
            theme = hudTheme ?? theme ?? EditorialHudTheme.CreateDefault();
            if (dedicatedCanvas) ownedCanvas = dedicatedCanvas;
            if (initialized) return;
            initialized = true;
            BuildHierarchy();
        }

        public void SetTheme(EditorialHudTheme hudTheme)
        {
            theme = hudTheme ?? EditorialHudTheme.CreateDefault();
            if (ownedCanvas) ownedCanvas.sortingOrder = theme.CommsSortingOrder;
            if (nameLabel) theme.ApplyFont?.Invoke(nameLabel);
            if (bodyLabel) theme.ApplyFont?.Invoke(bodyLabel);
        }

        /// <summary>
        /// Displays a comms line atomically, replacing any previous active line without visual flicker.
        /// Disposing the returned handle closes the line and releases TopCenter toast suppression.
        /// </summary>
        public IDisposable ShowLine(in CommsBannerRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Message)) return null;
            if (!initialized) Initialize(theme);

            var activeTheme = Theme;
            activeToken++;
            hasActiveLine = true;
            isClosing = false;
            lineStartedAt = Time.unscaledTime;
            closeStartedAt = 0f;
            autoDismissAfterReveal = request.AutoDismissSeconds;
            charsPerSecond = request.CharactersPerSecond;
            activeMessage = request.Message;
            revealCompletedAt = -1f;

            if (activeDriver != null && !ReferenceEquals(activeDriver, request.PortraitDriver))
                activeDriver.Reset();
            activeDriver = request.PortraitDriver;

            if (nameLabel)
            {
                activeTheme.ApplyFont?.Invoke(nameLabel);
                nameLabel.text = request.SpeakerName ?? string.Empty;
            }
            if (bodyLabel)
            {
                activeTheme.ApplyFont?.Invoke(bodyLabel);
                bodyLabel.text = activeMessage;
                totalChars = activeMessage.Length;
                if (charsPerSecond <= 0f)
                {
                    revealedFloat = totalChars;
                    revealedCount = totalChars;
                    bodyLabel.maxVisibleCharacters = int.MaxValue;
                    revealCompletedAt = lineStartedAt;
                }
                else
                {
                    revealedFloat = 0f;
                    revealedCount = 0;
                    bodyLabel.maxVisibleCharacters = 0;
                }
            }

            bool hasPortrait = request.Portrait != null;
            if (portraitImage)
            {
                portraitImage.sprite = request.Portrait;
                portraitImage.enabled = hasPortrait;
                portraitImage.color = Color.white;
            }

            if (hasPortrait)
            {
                EnsureSpriteMeasured(request.Portrait);
                activeDriver?.Bind(portraitImage, request.Portrait, request.SpeakerKey, cachedSpriteCutout);
            }
            else
            {
                cachedSprite = null;
                cachedSpriteCutout = false;
                plate?.RestorePortrait();
                activeDriver?.Reset();
            }

            plate?.SetActorAccent(request.AccentColor);
            topCenterHold ??= Toast.Toast.HoldAnchor(
                ToastAnchor.TopCenter,
                EditorialToastPresenter.CreateTopCenterHoldOptions(ToastPriority.Normal, activeTheme));

            if (cardRect && !cardRect.gameObject.activeSelf) cardRect.gameObject.SetActive(true);
            if (maskRect && maskRect.gameObject.activeSelf != hasPortrait) maskRect.gameObject.SetActive(hasPortrait);

            ApplyFrame(lineStartedAt, 0f);
            return new LineHandle(this, activeToken);
        }

        public void DismissActive(bool immediate = false)
        {
            if (!hasActiveLine && !isClosing) return;
            DismissToken(activeToken, immediate);
        }

        public void ClearImmediate()
        {
            activeToken++;
            hasActiveLine = false;
            isClosing = false;
            ReleaseTopCenterHold(replayDeferred: false);
            EditorialHudCoord.ReportActiveCommsBottomScreenY(null);
            plate?.RestorePortrait();
            activeDriver?.Reset();
            if (cardRect) cardRect.gameObject.SetActive(false);
            if (maskRect) maskRect.gameObject.SetActive(false);
        }

        public bool TryGetCardScreenRect(out Rect screenRect)
        {
            screenRect = default;
            if (!IsVisible || !cardRect) return false;
            screenRect = ScreenBounds(cardRect, ResolveCanvasCamera(cardRect));
            return screenRect.width > 1f && screenRect.height > 1f;
        }

        public bool TryGetPortraitMaskScreenRect(out Rect screenRect)
        {
            screenRect = default;
            if (!IsVisible || !maskRect || !maskRect.gameObject.activeInHierarchy) return false;
            screenRect = ScreenBounds(maskRect, ResolveCanvasCamera(maskRect));
            return screenRect.width > 1f && screenRect.height > 1f;
        }

        public void Tick(float unscaledTime, float deltaTime)
        {
            if (!initialized || (!hasActiveLine && !isClosing)) return;
            ApplyFrame(unscaledTime, Mathf.Max(0f, deltaTime));
        }

        private void LateUpdate()
        {
            if (!initialized || (!hasActiveLine && !isClosing)) return;
            ApplyFrame(Time.unscaledTime, Time.unscaledDeltaTime);
        }

        private void OnDisable() => ClearImmediate();

        private void OnDestroy()
        {
            ClearImmediate();
            plate?.Dispose();
            plate = null;
            if (ownedCanvas && ownedCanvas.gameObject != gameObject)
            {
                if (Application.isPlaying) Destroy(ownedCanvas.gameObject);
                else DestroyImmediate(ownedCanvas.gameObject);
            }
        }

        private void DismissToken(int token, bool immediate)
        {
            if (token != activeToken) return;
            hasActiveLine = false;
            // Release TopCenter hold immediately on dismiss so deferred normal toasts replay cleanly without delay.
            ReleaseTopCenterHold(replayDeferred: true);
            EditorialHudCoord.ReportActiveCommsBottomScreenY(null);

            if (immediate || !Application.isPlaying)
            {
                isClosing = false;
                plate?.RestorePortrait();
                activeDriver?.Reset();
                if (cardRect) cardRect.gameObject.SetActive(false);
                if (maskRect) maskRect.gameObject.SetActive(false);
                return;
            }

            isClosing = true;
            closeStartedAt = Time.unscaledTime;
        }

        private void ApplyFrame(float now, float dt)
        {
            float elapsed = Mathf.Max(0f, now - lineStartedAt);
            float exit = isClosing ? Mathf.Clamp01((now - closeStartedAt) / ExitDuration) : 0f;
            if (isClosing && exit >= 1f)
            {
                isClosing = false;
                plate?.RestorePortrait();
                activeDriver?.Reset();
                if (cardRect) cardRect.gameObject.SetActive(false);
                if (maskRect) maskRect.gameObject.SetActive(false);
                return;
            }

            if (hasActiveLine && charsPerSecond > 0f && revealedCount < totalChars)
            {
                revealedFloat = Mathf.Min(totalChars, revealedFloat + dt * charsPerSecond);
                int nextCount = Mathf.FloorToInt(revealedFloat);
                if (nextCount > revealedCount)
                {
                    for (int idx = revealedCount; idx < nextCount; idx++)
                        activeDriver?.OnCharacterRevealed(activeMessage[idx], idx);
                    revealedCount = nextCount;
                    if (bodyLabel) bodyLabel.maxVisibleCharacters = revealedCount;
                    if (revealedCount >= totalChars)
                    {
                        revealCompletedAt = now;
                        if (bodyLabel) bodyLabel.maxVisibleCharacters = int.MaxValue;
                        activeDriver?.OnRevealCompleted();
                    }
                }
            }
            else if (hasActiveLine && revealCompletedAt < 0f && revealedCount >= totalChars)
            {
                revealCompletedAt = now;
                activeDriver?.OnRevealCompleted();
            }

            if (hasActiveLine && autoDismissAfterReveal > 0f && revealCompletedAt >= 0f && now - revealCompletedAt >= autoDismissAfterReveal)
            {
                DismissToken(activeToken, immediate: false);
                return;
            }

            bool isSpeaking = hasActiveLine && !isClosing && revealedCount < totalChars;
            var activeTheme = Theme;
            bool mobile = activeTheme.EvaluateIsMobile();
            bool hasPortrait = portraitImage && portraitImage.enabled && portraitImage.sprite != null;

            float progress = Mathf.Clamp01(elapsed / EntryDuration);
            float entryEase = 1f - Mathf.Pow(1f - progress, 3f);
            float departure = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, 1f, exit));
            float entranceAlpha = entryEase * (1f - departure);
            float msgProgress = Mathf.Clamp01((elapsed - MessageEntryDelay) / MessageEntryDuration);
            float msgAlpha = (1f - Mathf.Pow(1f - msgProgress, 3f)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.55f, exit)));
            float portraitAlpha = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((elapsed - PortraitEntryDelay) / EntryDuration))
                * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 0.95f, exit)));

            if (cardOpacity) cardOpacity.alpha = entranceAlpha;
            if (nameOpacity) nameOpacity.alpha = msgAlpha;
            if (bodyOpacity) bodyOpacity.alpha = msgAlpha;
            if (portraitOpacity) portraitOpacity.alpha = portraitAlpha;

            plate.ConfigureBody(bodyLabel, mobile);

            float maxCardWidth = containerRoot && containerRoot.rect.width > 100f
                ? containerRoot.rect.width * (mobile ? .64f : .56f)
                : Mathf.Infinity;

            var metrics = plate.MeasureLayout(bodyLabel, hasPortrait, mobile, maxCardWidth);
            cardRect.anchorMin = cardRect.anchorMax = cardRect.pivot = new Vector2(0.5f, 1f);
            cardRect.sizeDelta = metrics.CardSize;
            cardRect.localScale = Vector3.one;

            float breakoutTop = CommsBannerPlate.ResolvePortraitBreakoutTop(hasPortrait, mobile);
            float slideY = hasPortrait ? 0f : -4f * (1f - entryEase) - 3f * departure;
            PlaceFixedCard(mobile, slideY, breakoutTop);

            var cardBounds = ScreenBounds(cardRect, ResolveCanvasCamera(cardRect));
            if (hasActiveLine && !isClosing)
                EditorialHudCoord.ReportActiveCommsBottomScreenY(cardBounds.yMin);

            float unitsPerPixel = metrics.CardSize.x / Mathf.Max(1f, cardBounds.width);
            float topPad = breakoutTop * Mathf.Min(1f, unitsPerPixel);

            if (bodyLabel)
                bodyLabel.alignment = metrics.SingleLine ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.TopLeft;

            PlaceTopLeft(textRect, metrics.TextX, metrics.TextY, metrics.TextWidth, metrics.BodyHeight);
            plate.Arrange(metrics, elapsed, entryEase, exit, isSpeaking ? 1f : 0f, mobile, topPad);

            if (maskRect && maskRect.gameObject.activeSelf != hasPortrait)
                maskRect.gameObject.SetActive(hasPortrait);

            if (hasPortrait)
            {
                EnsureSpriteMeasured(portraitImage.sprite);
                plate.ApplyPortraitFraming(maskRect, portraitImage, portraitImage.sprite, cachedSpritePixels, metrics, cachedSpriteCutout, topPad, unitsPerPixel);
                activeDriver?.Tick(now, dt, elapsed, isSpeaking, isClosing);
            }
            else
            {
                plate.RestorePortrait();
            }
        }

        private void PlaceFixedCard(bool mobile, float slideY, float breakoutTop)
        {
            var activeTheme = Theme;
            if (!containerRoot)
            {
                cardRect.anchoredPosition = new Vector2(0f, -(mobile ? activeTheme.DefaultTopMobile + breakoutTop : activeTheme.DefaultTopDesktop + breakoutTop) + slideY);
                return;
            }

            var cam = ResolveCanvasCamera(cardRect);
            var safe = cam && cam.pixelRect.width > 1f && cam.pixelRect.height > 1f
                ? cam.pixelRect
                : UnityEngine.Device.Screen.safeArea;
            if (safe.width <= 0f || safe.height <= 0f)
            {
                cardRect.anchoredPosition = new Vector2(0f, -(mobile ? activeTheme.DefaultTopMobile + breakoutTop : activeTheme.DefaultTopDesktop + breakoutTop) + slideY);
                return;
            }

            if (!mobile)
            {
                float screenY = safe.yMax - (activeTheme.DefaultTopDesktop + breakoutTop);
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(containerRoot, new Vector2(safe.center.x, screenY), cam, out var local))
                    cardRect.anchoredPosition = new Vector2(local.x - containerRoot.rect.center.x, (local.y - containerRoot.rect.yMax) + slideY);
                else
                    cardRect.anchoredPosition = new Vector2(0f, -(activeTheme.DefaultTopDesktop + breakoutTop) + slideY);
                return;
            }

            float fixedTopOffsetPx = Mathf.Max(activeTheme.DefaultTopMobile, Mathf.Round(safe.height * activeTheme.MobileTopRatio)) + breakoutTop;
            float targetScreenY = safe.yMax - fixedTopOffsetPx;
            float sideInset = Mathf.Max(220f, safe.width * 0.11f);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(containerRoot, new Vector2(safe.center.x, targetScreenY), cam, out var mobLocal))
                cardRect.anchoredPosition = new Vector2(mobLocal.x - containerRoot.rect.center.x, (mobLocal.y - containerRoot.rect.yMax) + slideY);
            else
                cardRect.anchoredPosition = new Vector2(0f, -fixedTopOffsetPx + slideY);

            var bounds = ScreenBounds(cardRect, cam);
            float maxScreenW = Mathf.Max(240f, safe.width - 2f * sideInset);
            if (bounds.width > maxScreenW)
            {
                float s = maxScreenW / bounds.width;
                cardRect.localScale = new Vector3(s, s, 1f);
                bounds = ScreenBounds(cardRect, cam);
            }
            if (bounds.yMax > targetScreenY)
            {
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(containerRoot, new Vector2(bounds.center.x, bounds.yMax), cam, out var fromPt)
                    && RectTransformUtility.ScreenPointToLocalPointInRectangle(containerRoot, new Vector2(bounds.center.x, targetScreenY), cam, out var toPt))
                    cardRect.anchoredPosition += new Vector2(0f, toPt.y - fromPt.y);
            }
        }

        private void BuildHierarchy()
        {
            containerRoot = (RectTransform)transform;
            int layer = gameObject.layer;

            var cardGo = new GameObject("EditorialCommsCard", typeof(RectTransform), typeof(CanvasGroup));
            cardGo.layer = layer;
            cardRect = (RectTransform)cardGo.transform;
            cardRect.SetParent(containerRoot, false);
            cardOpacity = cardGo.GetComponent<CanvasGroup>();
            cardOpacity.blocksRaycasts = cardOpacity.interactable = false;

            var maskGo = new GameObject("PortraitMask", typeof(RectTransform), typeof(CanvasGroup), typeof(RectMask2D));
            maskGo.layer = layer;
            maskRect = (RectTransform)maskGo.transform;
            maskRect.SetParent(containerRoot, false);
            portraitOpacity = maskGo.GetComponent<CanvasGroup>();
            portraitOpacity.blocksRaycasts = portraitOpacity.interactable = false;

            var portraitGo = new GameObject("PortraitImage", typeof(RectTransform), typeof(Image));
            portraitGo.layer = layer;
            portraitGo.transform.SetParent(maskRect, false);
            portraitImage = portraitGo.GetComponent<Image>();
            portraitImage.raycastTarget = false;
            portraitImage.preserveAspect = false;

            var nameGo = new GameObject("SpeakerName", typeof(RectTransform), typeof(CanvasGroup), typeof(TextMeshProUGUI));
            nameGo.layer = layer;
            nameRect = (RectTransform)nameGo.transform;
            nameRect.SetParent(cardRect, false);
            nameOpacity = nameGo.GetComponent<CanvasGroup>();
            nameOpacity.blocksRaycasts = nameOpacity.interactable = false;
            nameLabel = nameGo.GetComponent<TextMeshProUGUI>();
            nameLabel.raycastTarget = false;
            Theme.ApplyFont?.Invoke(nameLabel);

            var bodyGo = new GameObject("BodyText", typeof(RectTransform), typeof(CanvasGroup), typeof(TextMeshProUGUI));
            bodyGo.layer = layer;
            textRect = (RectTransform)bodyGo.transform;
            textRect.SetParent(cardRect, false);
            bodyOpacity = bodyGo.GetComponent<CanvasGroup>();
            bodyOpacity.blocksRaycasts = bodyOpacity.interactable = false;
            bodyLabel = bodyGo.GetComponent<TextMeshProUGUI>();
            bodyLabel.raycastTarget = false;
            Theme.ApplyFont?.Invoke(bodyLabel);

            plate = new CommsBannerPlate(cardRect, maskRect, portraitImage, nameRect, nameLabel, EditorialHudShader.Load(), Theme);

            cardGo.SetActive(false);
            maskGo.SetActive(false);
        }

        private void EnsureSpriteMeasured(Sprite sprite)
        {
            if (cachedSprite == sprite) return;
            cachedSprite = sprite;
            cachedSpritePixels = CommsBannerPlate.MeasureSpritePixels(sprite);
            cachedSpriteCutout = CommsBannerPlate.IsCutoutPortrait(sprite, cachedSpritePixels);
        }

        private void ReleaseTopCenterHold(bool replayDeferred)
        {
            var hold = topCenterHold;
            topCenterHold = null;
            if (hold == null) return;
            if (replayDeferred) hold.Dispose();
            else hold.Cancel();
        }

        private Rect ScreenBounds(RectTransform rect, Camera cam)
        {
            rect.GetWorldCorners(screenCorners);
            Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
            for (int i = 0; i < 4; i++)
            {
                var p = RectTransformUtility.WorldToScreenPoint(cam, screenCorners[i]);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static Camera ResolveCanvasCamera(RectTransform rect)
        {
            var canvas = rect ? rect.GetComponentInParent<Canvas>()?.rootCanvas : null;
            return canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        }

        private static void PlaceTopLeft(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.localScale = Vector3.one;
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
        }
    }
}
