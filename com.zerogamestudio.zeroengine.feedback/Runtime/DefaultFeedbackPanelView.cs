using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZGS.Analytics;

namespace ZeroEngine.Feedback
{
    public sealed class DefaultFeedbackPanelView : MonoBehaviour
    {
        private const float DefaultPanelWidth = 740f;
        private const float DefaultPanelHeight = 688f;

        private FeedbackUiConfiguration _configuration;
        private FeedbackUiTheme _theme;
        private FeedbackSubmissionController _controller;

        [SerializeField] private TMP_InputField _descriptionInput;
        [SerializeField] private TMP_InputField _contactInput;
        [SerializeField] private RectTransform _attachmentArea;
        [SerializeField] private Button _attachmentButton;
        [SerializeField] private TMP_Text _attachmentSummary;
        [SerializeField] private Button _sendButton;
        [SerializeField] private Button _cancelButton;
        [SerializeField] private RectTransform _safeAreaRoot;
        [SerializeField] private bool _built;

        private RectTransform _panelRect;
        private TMP_Text _titleText;
        private Button _closeIconButton;
        private Button _formTabButton;
        private Button _historyTabButton;
        private TMP_Text _formTabLabel;
        private TMP_Text _historyTabLabel;
        private Image _formTabUnderline;
        private Image _historyTabUnderline;

        private RectTransform _formScrollRoot;
        private ScrollRect _formScroll;
        private RectTransform _historyScrollRoot;
        private ScrollRect _historyScroll;
        private RectTransform _historyContent;

        private RectTransform _categorySection;
        private readonly Button[] _categoryButtons = new Button[4];
        private readonly TMP_Text[] _categoryTexts = new TMP_Text[4];

        private TMP_Text _descriptionLabel;
        private TMP_Text _descriptionCounter;
        private TMP_Text _contactLabel;
        private TMP_Text _attachmentsLabel;
        private RectTransform _attachmentGrid;

        private readonly List<string> _attachments = new();
        private readonly HashSet<string> _ownedCaptures = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _previewCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _fileSizeCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Button> _removeButtons = new();
        private readonly Dictionary<string, Button> _historyCopyButtons = new();
        private readonly Dictionary<string, Button> _historyRetryButtons = new();

        private FeedbackCategory _selectedCategory = FeedbackCategory.Bug;
        private bool _showingHistory;
        private bool _isCapturing;
        private bool _isPicking;
        private bool _isSubmittingLocal;
        private bool _autoCaptureTriggered;
        private int _draftGeneration;
        private Rect _lastSafeArea;
        private Vector2 _lastParentSize;
        private FeedbackSubmissionResult? _lastLocalFailure;
        private FeedbackSubmissionHistoryView _ownedDetails;
        private bool _ownsTheme;
        private bool _isSubscribedStatus;
        private EventSystem _eventSystem;
        private GameObject _previousSelection;
        private RectTransform _shadowRect;
        private RectTransform _backdropRoot;
        private RawImage _backdropImage;
        private AspectRatioFitter _backdropAspectFitter;
        private Image _backdropTintImage;
        private Texture2D _backdropTexture;

        public bool IsSubmitting => _isSubmittingLocal || (_controller != null && _controller.IsSubmitting);

        private bool IsBusy => IsSubmitting || _isCapturing;

        public FeedbackCategory SelectedCategory => _selectedCategory;

        public bool IsShowingHistoryTab => _showingHistory;

        public int AttachmentCount => _attachments.Count;

        public bool HasBlurredBackdrop =>
            _backdropTexture != null && _backdropRoot != null && _backdropRoot.gameObject.activeSelf;

        internal FeedbackUiConfiguration BoundConfiguration => _configuration;

        private string Language =>
            _configuration?.LanguageCodeResolver?.Invoke() ?? CultureInfo.CurrentUICulture.Name;

        internal static DefaultFeedbackPanelView Create(
            RectTransform parent,
            FeedbackUiConfiguration configuration)
        {
            var root = new GameObject(
                "FeedbackPanel",
                typeof(RectTransform),
                typeof(CanvasGroup),
                typeof(Image),
                typeof(DefaultFeedbackPanelView));
            var rect = root.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            Stretch(rect);

            var view = root.GetComponent<DefaultFeedbackPanelView>();
            view.Initialize(configuration);
            return view;
        }

        internal void Initialize(FeedbackUiConfiguration configuration)
        {
            _configuration = configuration ?? new FeedbackUiConfiguration();
            _draftGeneration++;
            _isPicking = false;
            _isSubmittingLocal = false;

            if (_ownsTheme && _theme != null)
            {
                if (Application.isPlaying) Destroy(_theme);
                else DestroyImmediate(_theme);
            }

            ReleaseBackdropTexture();
            _theme = _configuration.Theme != null
                ? _configuration.Theme
                : FeedbackUiTheme.CreateRuntimeDefault();
            _ownsTheme = _configuration.Theme == null;

            if (Application.isPlaying)
            {
                _controller = new FeedbackSubmissionController(_configuration);
                _eventSystem = EventSystem.current;
                _previousSelection = _eventSystem != null ? _eventSystem.currentSelectedGameObject : null;
            }

            if (!_built || _panelRect == null)
            {
                ClearExistingChildren();
                BuildLayout();
            }

            BindEvents();
            if (Application.isPlaying)
                SubscribeStatusEvents();

            ApplyFeatureVisibility();
            ApplyTexts();
            UpdateCategoryVisuals();
            UpdateTabVisuals();
            UpdateDescriptionCounter();
            RebuildAttachmentPreviews();
            UpdateControlsInteractable();

            var animator = GetComponent<FeedbackPanelAnimator>();
            ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
            bool willAutoCaptureOnStart = Application.isPlaying &&
                                          !_autoCaptureTriggered &&
                                          (wantAutoAttach || wantBackdrop) &&
                                          FeedbackScreenshotService.CanCaptureScreen();
            if (willAutoCaptureOnStart)
            {
                animator?.CancelEnter();
                CanvasGroup cg = GetComponent<CanvasGroup>();
                if (cg != null)
                    cg.alpha = 0f;
            }
            else if (animator != null)
            {
                animator.PlayEnter();
            }
        }

        internal void SuppressAutoCaptureOnStart()
        {
            _autoCaptureTriggered = true;
            var animator = GetComponent<FeedbackPanelAnimator>();
            if (animator != null)
                animator.PlayEnter();
        }

        public bool TryAddAttachment(string path) => TryAddAttachment(path, ownedByDraft: false);

        internal bool TryAddAttachment(string path, bool ownedByDraft)
        {
            if (IsBusy || string.IsNullOrWhiteSpace(path) || _attachments.Count >= _configuration.AttachmentLimit)
                return false;
            if (_attachments.Contains(path, StringComparer.OrdinalIgnoreCase))
                return false;

            _attachments.Add(path);
            if (ownedByDraft)
                _ownedCaptures.Add(path);
            RebuildAttachmentPreviews();
            return true;
        }

        public void SetCategory(FeedbackCategory category)
        {
            _selectedCategory = category;
            UpdateCategoryVisuals();
        }

        public void SwitchTab(bool showHistory)
        {
            if (IsBusy || _showingHistory == showHistory)
                return;

            _showingHistory = showHistory;
            FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Click);
            UpdateTabVisuals();
            if (_showingHistory)
                RefreshInlineHistory();
        }

        internal static void ResolveOpenCaptureNeeds(
            FeedbackUiConfiguration configuration,
            int existingAttachmentCount,
            out bool attachScreenshot,
            out bool buildBackdrop)
        {
            if (configuration == null)
            {
                attachScreenshot = false;
                buildBackdrop = false;
                return;
            }

            attachScreenshot = configuration.AutoCaptureScreenshotOnOpen &&
                               configuration.EnableInGameScreenshot &&
                               existingAttachmentCount == 0;
            buildBackdrop = configuration.BackdropMode == FeedbackBackdropMode.BlurredScreen;
        }

        private void Start()
        {
            if (!Application.isPlaying)
                return;

            if (_configuration == null || !_built || _panelRect == null)
                Initialize(new FeedbackUiConfiguration());

            ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
            if (!_autoCaptureTriggered &&
                (wantAutoAttach || wantBackdrop) &&
                FeedbackScreenshotService.CanCaptureScreen())
            {
                _autoCaptureTriggered = true;
                StartCoroutine(AutoCaptureOnOpenRoutine());
                return;
            }

            FocusDescription();
        }

        private IEnumerator AutoCaptureOnOpenRoutine()
        {
            yield return CaptureScreenshotRoutine(isSilentAutoCapture: true);
            var animator = GetComponent<FeedbackPanelAnimator>();
            if (animator != null)
                animator.PlayEnter();
            bool alreadyFocusedInside = EventSystem.current != null &&
                                        EventSystem.current.currentSelectedGameObject != null &&
                                        EventSystem.current.currentSelectedGameObject.transform.IsChildOf(transform);
            if (!alreadyFocusedInside)
                FocusDescription();
        }

        private void Update()
        {
            if (!Application.isPlaying)
                return;

            if (_lastSafeArea != Screen.safeArea ||
                (_safeAreaRoot != null && _safeAreaRoot.rect.width > 1f &&
                 Vector2.SqrMagnitude(_safeAreaRoot.rect.size - _lastParentSize) > 4f))
            {
                ApplySafeArea();
            }

            if (_showingHistory)
            {
                foreach (Button btn in _historyRetryButtons.Values)
                {
                    if (btn != null)
                        btn.interactable = !FeedbackUploadQueue.IsProcessing;
                }
            }

            // Yield shortcuts if a standalone SubmissionDetails modal is on top or an operation is in flight.
            if (IsBusy || FeedbackPanel.HasOpenDetails)
                return;

            if (FeedbackShortcutInput.TryConsumeEscape())
            {
                if (_showingHistory)
                    SwitchTab(false);
                else
                    FeedbackPanel.Close();
                return;
            }

            if (!_showingHistory && FeedbackShortcutInput.WasQuickSubmitPressed())
                Submit();
        }

        public void FocusDescription()
        {
            if (isActiveAndEnabled && Application.isPlaying && !_showingHistory)
                StartCoroutine(FocusNextFrame());
        }

        private IEnumerator FocusNextFrame()
        {
            yield return null;
            if (!_showingHistory && _descriptionInput != null)
            {
                _descriptionInput.Select();
                // Do not slam the virtual keyboard open on phones/tablets before the player sees the modal.
                if (!Application.isMobilePlatform)
                    _descriptionInput.ActivateInputField();
            }
        }

        internal void ReleaseSelection()
        {
            if (_eventSystem != null && _eventSystem.currentSelectedGameObject != null &&
                _eventSystem.currentSelectedGameObject.transform.IsChildOf(transform))
            {
                _eventSystem.SetSelectedGameObject(
                    _previousSelection != null && _previousSelection.activeInHierarchy
                        ? _previousSelection
                        : null);
            }
        }

        private void ClearExistingChildren()
        {
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                GameObject child = transform.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }
        }

        private void BuildLayout()
        {
            _built = true;
            TMP_FontAsset font = FeedbackVisualResources.ResolveFont(_theme, Language);

            var overlay = GetComponent<Image>();
            if (overlay == null)
                overlay = gameObject.AddComponent<Image>();
            overlay.color = Color.clear;
            overlay.raycastTarget = true;

            BuildBackdropLayers();

            var canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
                canvasGroup = gameObject.AddComponent<CanvasGroup>();

            _safeAreaRoot = CreateRect("SafeArea", transform);
            Stretch(_safeAreaRoot);

            float panelLum = _theme.PanelColor.r * 0.299f + _theme.PanelColor.g * 0.587f + _theme.PanelColor.b * 0.114f;
            bool isLightPanel = panelLum > 0.65f;

            _shadowRect = CreateRect("PanelShadow", _safeAreaRoot);
            _shadowRect.anchorMin = _shadowRect.anchorMax = _shadowRect.pivot = new Vector2(0.5f, 0.5f);
            _shadowRect.sizeDelta = new Vector2(DefaultPanelWidth + 44f, DefaultPanelHeight + 44f);
            var shadowImage = _shadowRect.gameObject.AddComponent<Image>();
            shadowImage.sprite = FeedbackVisualResources.DropShadow;
            shadowImage.type = Image.Type.Sliced;
            shadowImage.color = new Color(1f, 1f, 1f, isLightPanel ? 0.62f : 1f);
            shadowImage.raycastTarget = false;

            _panelRect = CreateRect("Panel", _safeAreaRoot);
            _panelRect.anchorMin = _panelRect.anchorMax = _panelRect.pivot = new Vector2(0.5f, 0.5f);
            _panelRect.sizeDelta = new Vector2(DefaultPanelWidth, DefaultPanelHeight);

            var panelImage = _panelRect.gameObject.AddComponent<Image>();
            panelImage.sprite = _theme.PanelSprite != null ? _theme.PanelSprite : FeedbackVisualResources.RoundedFill10;
            panelImage.type = Image.Type.Sliced;
            panelImage.color = _theme.PanelColor;

            BuildHeader(_panelRect, font);
            AddDivider(_panelRect, -64f, topAnchored: true);

            BuildFormBody(_panelRect, font);
            BuildInlineHistoryBody(_panelRect);

            AddDivider(_panelRect, 66f, topAnchored: false);
            BuildFooter(_panelRect, font);

            FeedbackHistoryCardBuilder.AddBorderOverlay(
                _panelRect,
                _theme.PanelSprite != null ? FeedbackVisualResources.RoundedBorder4 : FeedbackVisualResources.RoundedBorder10,
                _theme.BorderColor);

            RectTransform topHighlight = CreateRect("TopHighlight", _panelRect);
            topHighlight.anchorMin = new Vector2(0f, 1f);
            topHighlight.anchorMax = Vector2.one;
            topHighlight.pivot = new Vector2(0.5f, 1f);
            topHighlight.offsetMin = new Vector2(10f, -1f);
            topHighlight.offsetMax = new Vector2(-10f, 0f);
            var topHighlightImg = topHighlight.gameObject.AddComponent<Image>();
            topHighlightImg.color = isLightPanel
                ? new Color(1f, 1f, 1f, 0.55f)
                : new Color(1f, 1f, 1f, 0.08f);
            topHighlightImg.raycastTarget = false;

            if (Application.isPlaying)
            {
                var animator = GetComponent<FeedbackPanelAnimator>();
                if (animator == null)
                    animator = gameObject.AddComponent<FeedbackPanelAnimator>();
                animator.Configure(canvasGroup, _panelRect);
            }

            ApplySafeArea();
        }

        internal bool TryApplyBlurredBackdropFromFile(string path)
        {
            if (_configuration == null || _configuration.BackdropMode != FeedbackBackdropMode.BlurredScreen)
                return false;

            Texture2D blurred = FeedbackScreenshotService.LoadBlurredBackdropTexture(
                path,
                _theme != null ? _theme.BackdropBlurStrength : 0.42f,
                _theme != null ? _theme.BackdropDesaturation : 0.62f);
            if (blurred == null)
                return false;

            ApplyBackdropTexture(blurred);
            return true;
        }

        internal void ApplyBackdropTexture(Texture2D texture)
        {
            if (texture == null || _configuration == null || _configuration.BackdropMode != FeedbackBackdropMode.BlurredScreen ||
                _backdropRoot == null || _backdropImage == null)
            {
                FeedbackScreenshotService.DestroyTextureSafe(texture);
                return;
            }

            ReleaseBackdropTexture();
            _backdropTexture = texture;
            _backdropImage.texture = texture;
            if (_backdropAspectFitter != null && texture.height > 0)
                _backdropAspectFitter.aspectRatio = texture.width / (float)texture.height;
            _backdropRoot.gameObject.SetActive(true);
            UpdateBackdropTint();
        }

        private void BuildBackdropLayers()
        {
            _backdropRoot = CreateRect("BlurredBackdrop", transform);
            Stretch(_backdropRoot);
            _backdropRoot.gameObject.AddComponent<RectMask2D>();
            _backdropRoot.gameObject.SetActive(false);

            RectTransform imageRect = CreateRect("Image", _backdropRoot);
            Stretch(imageRect);
            _backdropImage = imageRect.gameObject.AddComponent<RawImage>();
            _backdropImage.color = Color.white;
            _backdropImage.raycastTarget = false;
            _backdropAspectFitter = imageRect.gameObject.AddComponent<AspectRatioFitter>();
            _backdropAspectFitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            _backdropAspectFitter.aspectRatio = 16f / 9f;

            RectTransform tintRect = CreateRect("BackdropTint", transform);
            Stretch(tintRect);
            _backdropTintImage = tintRect.gameObject.AddComponent<Image>();
            _backdropTintImage.raycastTarget = false;
            UpdateBackdropTint();
        }

        private void UpdateBackdropTint()
        {
            if (_backdropTintImage == null || _theme == null)
                return;

            FeedbackBackdropMode mode = _configuration != null ? _configuration.BackdropMode : FeedbackBackdropMode.BlurredScreen;
            switch (mode)
            {
                case FeedbackBackdropMode.Transparent:
                    _backdropTintImage.color = Color.clear;
                    break;
                case FeedbackBackdropMode.BlurredScreen:
                    _backdropTintImage.color = HasBlurredBackdrop ? _theme.BlurredOverlayColor : _theme.OverlayColor;
                    break;
                case FeedbackBackdropMode.Dim:
                default:
                    _backdropTintImage.color = _theme.OverlayColor;
                    break;
            }
        }

        private void ReleaseBackdropTexture()
        {
            if (_backdropImage != null)
                _backdropImage.texture = null;
            if (_backdropRoot != null)
                _backdropRoot.gameObject.SetActive(false);
            if (_backdropTexture != null)
            {
                FeedbackScreenshotService.DestroyTextureSafe(_backdropTexture);
                _backdropTexture = null;
            }
            UpdateBackdropTint();
        }

        private void BuildHeader(RectTransform panel, TMP_FontAsset font)
        {
            RectTransform header = CreateRect("Header", panel);
            header.anchorMin = new Vector2(0f, 1f);
            header.anchorMax = Vector2.one;
            header.pivot = new Vector2(0.5f, 1f);
            header.offsetMin = new Vector2(0f, -64f);
            header.offsetMax = Vector2.zero;

            var hLayout = header.gameObject.AddComponent<HorizontalLayoutGroup>();
            hLayout.padding = new RectOffset(28, 18, 0, 0);
            hLayout.spacing = 14f;
            hLayout.childAlignment = TextAnchor.MiddleLeft;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = false;
            hLayout.childForceExpandHeight = false;

            Sprite brandLogo = _configuration.BrandLogo != null ? _configuration.BrandLogo : _theme.BrandLogo;
            if (brandLogo != null)
            {
                float aspect = brandLogo.rect.height > 0f ? brandLogo.rect.width / brandLogo.rect.height : 1f;
                float logoHeight = 24f;
                float logoWidth = Mathf.Clamp(logoHeight * aspect, 18f, 112f);

                RectTransform logoRect = CreateRect("BrandLogo", header);
                var logoImg = logoRect.gameObject.AddComponent<Image>();
                logoImg.sprite = brandLogo;
                logoImg.preserveAspect = true;
                logoImg.raycastTarget = false;
                var logoLe = logoRect.gameObject.AddComponent<LayoutElement>();
                logoLe.minWidth = logoWidth;
                logoLe.preferredWidth = logoWidth;
                logoLe.minHeight = logoHeight;
                logoLe.preferredHeight = logoHeight;
                logoLe.flexibleWidth = 0f;

                RectTransform vSep = CreateRect("BrandDivider", header);
                var vSepImg = vSep.gameObject.AddComponent<Image>();
                vSepImg.color = _theme.BorderColor;
                vSepImg.raycastTarget = false;
                var vSepLe = vSep.gameObject.AddComponent<LayoutElement>();
                vSepLe.minWidth = 1f;
                vSepLe.preferredWidth = 1f;
                vSepLe.minHeight = 16f;
                vSepLe.preferredHeight = 16f;
                vSepLe.flexibleWidth = 0f;
            }

            _titleText = CreateText("Title", header, font, 21f, _theme.TextColor, TextAlignmentOptions.MidlineLeft);
            _titleText.fontStyle = FontStyles.Bold;
            _titleText.textWrappingMode = TextWrappingModes.NoWrap;
            _titleText.overflowMode = TextOverflowModes.Ellipsis;
            var titleLe = _titleText.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;
            titleLe.minWidth = 100f;

            RectTransform nav = CreateRect("Tabs", header);
            var navLayout = nav.gameObject.AddComponent<HorizontalLayoutGroup>();
            navLayout.spacing = 20f;
            navLayout.childAlignment = TextAnchor.MiddleRight;
            navLayout.childControlWidth = true;
            navLayout.childControlHeight = true;
            navLayout.childForceExpandWidth = false;
            navLayout.childForceExpandHeight = false;
            nav.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;

            _formTabButton = CreateUnderlineTabButton("FormTab", nav, font, out _formTabLabel, out _formTabUnderline);
            _historyTabButton = CreateUnderlineTabButton("HistoryTab", nav, font, out _historyTabLabel, out _historyTabUnderline);

            // 36x36 comfortable hit target around crisp 12x12 visual × glyph
            RectTransform closeRect = CreateRect("CloseIcon", header);
            var closeBg = closeRect.gameObject.AddComponent<Image>();
            closeBg.sprite = FeedbackVisualResources.RoundedFill4;
            closeBg.type = Image.Type.Sliced;
            closeBg.color = Color.white;

            _closeIconButton = closeRect.gameObject.AddComponent<Button>();
            _closeIconButton.targetGraphic = closeBg;
            Color transparentPanel = new Color(_theme.SurfaceColor.r, _theme.SurfaceColor.g, _theme.SurfaceColor.b, 0f);
            _closeIconButton.colors = new ColorBlock
            {
                normalColor = transparentPanel,
                highlightedColor = _theme.SurfaceColor,
                pressedColor = Color.Lerp(_theme.SurfaceColor, Color.black, 0.12f),
                selectedColor = _theme.SurfaceColor,
                disabledColor = transparentPanel,
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            closeBg.CrossFadeColor(transparentPanel, 0f, ignoreTimeScale: true, useAlpha: true);
            _closeIconButton.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            var closeLe = closeRect.gameObject.AddComponent<LayoutElement>();
            closeLe.minWidth = 36f;
            closeLe.preferredWidth = 36f;
            closeLe.minHeight = 36f;
            closeLe.preferredHeight = 36f;

            RectTransform xRect = CreateRect("Icon", closeRect);
            xRect.anchorMin = xRect.anchorMax = new Vector2(0.5f, 0.5f);
            xRect.sizeDelta = new Vector2(12f, 12f);
            var xImg = xRect.gameObject.AddComponent<Image>();
            xImg.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Close);
            xImg.color = _theme.MutedTextColor;
            xImg.raycastTarget = false;
        }

        private Button CreateUnderlineTabButton(
            string name,
            RectTransform parent,
            TMP_FontAsset font,
            out TMP_Text label,
            out Image underline)
        {
            RectTransform rect = CreateRect(name, parent);
            var hitTarget = rect.gameObject.AddComponent<Image>();
            hitTarget.color = Color.clear;

            var vLayout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            vLayout.padding = new RectOffset(4, 4, 8, 6);
            vLayout.spacing = 4f;
            vLayout.childAlignment = TextAnchor.MiddleCenter;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;
            vLayout.childForceExpandHeight = false;
            rect.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;

            label = CreateText("Label", rect, font, 14f, Color.white, TextAlignmentOptions.Center);
            label.textWrappingMode = TextWrappingModes.NoWrap;

            var btn = rect.gameObject.AddComponent<Button>();
            btn.targetGraphic = label;
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            RectTransform lineRect = CreateRect("Underline", rect);
            underline = lineRect.gameObject.AddComponent<Image>();
            underline.color = _theme.AccentColor;
            underline.raycastTarget = false;
            var lineLe = lineRect.gameObject.AddComponent<LayoutElement>();
            lineLe.minHeight = 2f;
            lineLe.preferredHeight = 2f;

            return btn;
        }

        private void BuildFormBody(RectTransform panel, TMP_FontAsset font)
        {
            _formScrollRoot = CreateRect("FormScroll", panel);
            _formScrollRoot.anchorMin = Vector2.zero;
            _formScrollRoot.anchorMax = Vector2.one;
            _formScrollRoot.offsetMin = new Vector2(0f, 67f);
            _formScrollRoot.offsetMax = new Vector2(0f, -65f);

            _formScroll = _formScrollRoot.gameObject.AddComponent<ScrollRect>();
            _formScroll.horizontal = false;
            _formScroll.vertical = true;
            _formScroll.scrollSensitivity = 32f;
            _formScroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewport = CreateRect("Viewport", _formScrollRoot);
            Stretch(viewport);
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = Color.clear;
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            _formScroll.viewport = viewport;

            RectTransform content = CreateRect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = Vector2.zero;
            content.offsetMax = Vector2.zero;

            // 12px base spacing + 8px top padding on Contact/Attachments groups yields tight 8-10px
            // label-to-input proximity and calm 20px section separation while keeping a 12px raycast gap below Description.
            var contentLayout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            contentLayout.padding = new RectOffset(28, 28, 22, 22);
            contentLayout.spacing = 12f;
            contentLayout.childControlHeight = true;
            contentLayout.childControlWidth = true;
            contentLayout.childForceExpandHeight = false;
            contentLayout.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _formScroll.content = content;

            BuildCategorySegmentedBar(content, font);

            // 1. Description label + counter
            RectTransform descHeader = CreateRect("DescriptionHeader", content);
            var dhLayout = descHeader.gameObject.AddComponent<HorizontalLayoutGroup>();
            dhLayout.childAlignment = TextAnchor.LowerLeft;
            dhLayout.childControlWidth = true;
            dhLayout.childControlHeight = true;
            dhLayout.childForceExpandWidth = false;
            dhLayout.childForceExpandHeight = false;
            descHeader.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

            _descriptionLabel = CreateText("DescriptionLabel", descHeader, font, 14.5f, _theme.TextColor, TextAlignmentOptions.BottomLeft);
            _descriptionLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _descriptionCounter = CreateText("Counter", descHeader, font, 13f, _theme.MutedTextColor, TextAlignmentOptions.BottomRight);
            _descriptionCounter.textWrappingMode = TextWrappingModes.NoWrap;

            // 2. Description input — MUST remain a direct child of Content named "Description"
            _descriptionInput = CreateInput("Description", content, font, multiline: true, preferredHeight: 170f);

            // 3. Contact group (tight 7px label-to-input proximity, 8px top section breathing room)
            RectTransform contactGroup = CreateRect("ContactSection", content);
            var contactLayout = contactGroup.gameObject.AddComponent<VerticalLayoutGroup>();
            contactLayout.padding = new RectOffset(0, 0, 8, 0);
            contactLayout.spacing = 7f;
            contactLayout.childControlWidth = true;
            contactLayout.childForceExpandWidth = true;
            contactLayout.childControlHeight = true;
            contactLayout.childForceExpandHeight = false;

            _contactLabel = CreateText("ContactLabel", contactGroup, font, 14.5f, _theme.TextColor, TextAlignmentOptions.MidlineLeft);
            _contactLabel.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

            _contactInput = CreateInput("Contact", contactGroup, font, multiline: false, preferredHeight: 46f);

            // 4. Intuitive thumbnail + "+" add-slot section
            BuildAttachmentSection(content, font);
        }

        private void BuildCategorySegmentedBar(RectTransform content, TMP_FontAsset font)
        {
            _categorySection = CreateRect("CategorySection", content);
            var barBg = _categorySection.gameObject.AddComponent<Image>();
            barBg.sprite = FeedbackVisualResources.RoundedFill4;
            barBg.type = Image.Type.Sliced;
            barBg.color = _theme.InputColor;
            barBg.raycastTarget = false;
            _categorySection.gameObject.AddComponent<LayoutElement>().preferredHeight = 38f;

            var rowLayout = _categorySection.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(1, 1, 1, 1);
            rowLayout.spacing = 0f;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            for (int i = 0; i < 4; i++)
            {
                if (i > 0)
                {
                    RectTransform sep = CreateRect("Sep_" + i, _categorySection);
                    var sepImg = sep.gameObject.AddComponent<Image>();
                    sepImg.color = _theme.BorderColor;
                    sepImg.raycastTarget = false;
                    var sepLe = sep.gameObject.AddComponent<LayoutElement>();
                    sepLe.minWidth = 1f;
                    sepLe.preferredWidth = 1f;
                    sepLe.flexibleWidth = 0f;
                }

                FeedbackCategory cat = (FeedbackCategory)i;
                RectTransform cell = CreateRect("Category_" + cat, _categorySection);
                var bg = cell.gameObject.AddComponent<Image>();
                bg.color = Color.white;
                cell.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                var btn = cell.gameObject.AddComponent<Button>();
                btn.targetGraphic = bg;
                btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };
                FeedbackCategory captured = cat;
                btn.onClick.AddListener(() =>
                {
                    if (IsBusy)
                        return;
                    _selectedCategory = captured;
                    FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Click);
                    UpdateCategoryVisuals();
                });

                TMP_Text label = CreateText("Label", cell, font, 14f, _theme.MutedTextColor, TextAlignmentOptions.Center);
                Stretch(label.rectTransform, new Vector2(8f, 0f), new Vector2(-8f, 0f));
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.overflowMode = TextOverflowModes.Ellipsis;

                _categoryButtons[i] = btn;
                _categoryTexts[i] = label;
            }

            FeedbackHistoryCardBuilder.AddBorderOverlay(
                _categorySection,
                FeedbackVisualResources.RoundedBorder4,
                _theme.BorderColor);
        }

        private void BuildAttachmentSection(RectTransform content, TMP_FontAsset font)
        {
            _attachmentArea = CreateRect("Attachments", content);
            var attachmentLayout = _attachmentArea.gameObject.AddComponent<VerticalLayoutGroup>();
            attachmentLayout.padding = new RectOffset(0, 0, 8, 0);
            attachmentLayout.spacing = 8f;
            attachmentLayout.childControlWidth = true;
            attachmentLayout.childForceExpandWidth = true;
            attachmentLayout.childControlHeight = true;
            attachmentLayout.childForceExpandHeight = false;

            _attachmentsLabel = CreateText("AttachmentsLabel", _attachmentArea, font, 14.5f, _theme.TextColor, TextAlignmentOptions.MidlineLeft);
            _attachmentsLabel.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

            _attachmentGrid = CreateRect("AttachmentThumbnails", _attachmentArea);
            var gridLayout = _attachmentGrid.gameObject.AddComponent<HorizontalLayoutGroup>();
            gridLayout.spacing = 14f;
            gridLayout.childAlignment = TextAnchor.UpperLeft;
            gridLayout.childControlWidth = true;
            gridLayout.childControlHeight = true;
            gridLayout.childForceExpandWidth = false;
            gridLayout.childForceExpandHeight = false;
            _attachmentGrid.gameObject.AddComponent<LayoutElement>().preferredHeight = 150f;

            _attachmentSummary = CreateText("AttachmentSummary", _attachmentArea, font, 12f, _theme.MutedTextColor, TextAlignmentOptions.TopLeft);
            _attachmentSummary.gameObject.SetActive(false);
        }

        private void BuildInlineHistoryBody(RectTransform panel)
        {
            _historyScrollRoot = CreateRect("InlineHistoryScroll", panel);
            _historyScrollRoot.anchorMin = Vector2.zero;
            _historyScrollRoot.anchorMax = Vector2.one;
            _historyScrollRoot.offsetMin = new Vector2(0f, 67f);
            _historyScrollRoot.offsetMax = new Vector2(0f, -65f);

            _historyScroll = _historyScrollRoot.gameObject.AddComponent<ScrollRect>();
            _historyScroll.horizontal = false;
            _historyScroll.vertical = true;
            _historyScroll.scrollSensitivity = 32f;
            _historyScroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewport = CreateRect("Viewport", _historyScrollRoot);
            Stretch(viewport);
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = Color.clear;
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            _historyScroll.viewport = viewport;

            _historyContent = CreateRect("Content", viewport);
            _historyContent.anchorMin = new Vector2(0f, 1f);
            _historyContent.anchorMax = Vector2.one;
            _historyContent.pivot = new Vector2(0.5f, 1f);
            _historyContent.offsetMin = Vector2.zero;
            _historyContent.offsetMax = Vector2.zero;

            var layout = _historyContent.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 0f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            _historyContent.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _historyScroll.content = _historyContent;

            _historyScrollRoot.gameObject.SetActive(false);
        }

        private void BuildFooter(RectTransform panel, TMP_FontAsset font)
        {
            RectTransform footer = CreateRect("Footer", panel);
            footer.anchorMin = Vector2.zero;
            footer.anchorMax = new Vector2(1f, 0f);
            footer.pivot = new Vector2(0.5f, 0f);
            footer.offsetMin = new Vector2(28f, 0f);
            footer.offsetMax = new Vector2(-28f, 66f);

            var footerLayout = footer.gameObject.AddComponent<HorizontalLayoutGroup>();
            footerLayout.spacing = 10f;
            footerLayout.childAlignment = TextAnchor.MiddleRight;
            footerLayout.childControlWidth = true;
            footerLayout.childControlHeight = true;
            footerLayout.childForceExpandWidth = false;
            footerLayout.childForceExpandHeight = false;

            _cancelButton = CreateFooterButton(
                "Cancel",
                footer,
                font,
                fillColor: _theme.SecondaryColor,
                borderColor: _theme.BorderColor,
                textColor: _theme.TextColor,
                minWidth: 86f,
                isPrimary: false);

            Color primaryTextColor = FeedbackVisualResources.GetContrastTextColor(_theme.PrimaryColor);
            _sendButton = CreateFooterButton(
                "Send",
                footer,
                font,
                fillColor: _theme.PrimaryColor,
                borderColor: Color.clear,
                textColor: primaryTextColor,
                minWidth: 86f,
                isPrimary: true);
        }

        private Button CreateFooterButton(
            string name,
            RectTransform parent,
            TMP_FontAsset font,
            Color fillColor,
            Color borderColor,
            Color textColor,
            float minWidth,
            bool isPrimary)
        {
            RectTransform rect = CreateRect(name, parent);
            var bg = rect.gameObject.AddComponent<Image>();
            bg.sprite = _theme.ButtonSprite != null ? _theme.ButtonSprite : FeedbackVisualResources.RoundedFill4;
            bg.type = Image.Type.Sliced;
            bg.color = Color.white;
            if (borderColor.a > 0.01f)
                FeedbackHistoryCardBuilder.AddBorderOverlay(rect, FeedbackVisualResources.RoundedBorder4, borderColor);

            var btn = rect.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            FeedbackVisualResources.ApplyButtonColors(btn, fillColor, isPrimary);
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            var hLayout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            hLayout.padding = new RectOffset(20, 20, 0, 0);
            hLayout.childAlignment = TextAnchor.MiddleCenter;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = false;
            hLayout.childForceExpandHeight = false;

            var le = rect.gameObject.AddComponent<LayoutElement>();
            le.minWidth = minWidth;
            le.preferredHeight = 38f;

            TMP_Text label = CreateText("Label", rect, font, 14.5f, textColor, TextAlignmentOptions.Center);
            label.textWrappingMode = TextWrappingModes.NoWrap;
            return btn;
        }

        private TMP_InputField CreateInput(
            string name,
            Transform parent,
            TMP_FontAsset font,
            bool multiline,
            float preferredHeight)
        {
            RectTransform root = CreateRect(name, parent);
            // Keep inactive until textViewport/textComponent are wired so TMP_InputField.OnEnable()
            // creates its Caret (TMP_SelectionCaret / CanvasRenderer) and registers text dirty callbacks.
            root.gameObject.SetActive(false);
            var background = root.gameObject.AddComponent<Image>();
            background.sprite = FeedbackVisualResources.RoundedFill4;
            background.type = Image.Type.Sliced;
            background.color = _theme.InputColor;
            root.gameObject.AddComponent<LayoutElement>().preferredHeight = preferredHeight;

            Image border = FeedbackHistoryCardBuilder.AddBorderOverlay(
                root, FeedbackVisualResources.RoundedBorder4, _theme.BorderColor);
            FeedbackInputFocusRing focusRing = null;
            if (Application.isPlaying)
            {
                focusRing = root.gameObject.AddComponent<FeedbackInputFocusRing>();
                focusRing.Configure(border, _theme.BorderColor, _theme.FocusBorderColor);
            }

            RectTransform viewport = CreateRect("Text Area", root);
            Stretch(
                viewport,
                multiline ? new Vector2(16f, 14f) : new Vector2(16f, 8f),
                multiline ? new Vector2(-16f, -14f) : new Vector2(-16f, -8f));
            viewport.gameObject.AddComponent<RectMask2D>();

            TextAlignmentOptions align = multiline ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
            Color placeholderColor = new Color(_theme.MutedTextColor.r, _theme.MutedTextColor.g, _theme.MutedTextColor.b, 0.65f);

            TMP_Text placeholder = CreateText("Placeholder", viewport, font, 15.5f, placeholderColor, align);
            Stretch(placeholder.rectTransform);
            placeholder.textWrappingMode = multiline ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;

            TMP_Text text = CreateText("Text", viewport, font, 15.5f, _theme.TextColor, align);
            Stretch(text.rectTransform);
            text.lineSpacing = multiline ? 6f : 0f;
            text.textWrappingMode = multiline ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;

            var input = root.gameObject.AddComponent<TMP_InputField>();
            input.textViewport = viewport;
            input.textComponent = text;
            input.placeholder = placeholder;
            input.richText = false;
            input.caretColor = _theme.TextColor;
            input.customCaretColor = true;
            input.caretWidth = 2;
            input.onFocusSelectAll = false;
            input.restoreOriginalTextOnEscape = false;
            input.selectionColor = new Color(_theme.TextColor.r, _theme.TextColor.g, _theme.TextColor.b, 0.24f);
            input.lineType = multiline
                ? TMP_InputField.LineType.MultiLineNewline
                : TMP_InputField.LineType.SingleLine;
            input.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            if (focusRing != null)
            {
                input.onSelect.AddListener(_ => focusRing.SetFocused(true));
                input.onDeselect.AddListener(_ => focusRing.SetFocused(false));
            }
            input.onDeselect.AddListener(_ => CollapseSelection(input));
            root.gameObject.SetActive(true);
            return input;
        }

        private void AddDivider(RectTransform panel, float yOffset, bool topAnchored)
        {
            RectTransform line = CreateRect("Divider", panel);
            line.anchorMin = new Vector2(0f, topAnchored ? 1f : 0f);
            line.anchorMax = new Vector2(1f, topAnchored ? 1f : 0f);
            line.offsetMin = new Vector2(0f, topAnchored ? yOffset - 1f : yOffset);
            line.offsetMax = new Vector2(0f, topAnchored ? yOffset : yOffset + 1f);
            var img = line.gameObject.AddComponent<Image>();
            img.color = _theme.BorderColor;
            img.raycastTarget = false;
        }

        private static void CollapseSelection(TMP_InputField input)
        {
            if (input == null)
                return;
            if (input.selectionStringAnchorPosition != input.selectionStringFocusPosition)
                input.stringPosition = input.stringPosition;
        }

        private void BindEvents()
        {
            if (_descriptionInput != null)
            {
                _descriptionInput.characterLimit = _configuration.DescriptionLimit;
                _descriptionInput.onFocusSelectAll = false;
                _descriptionInput.restoreOriginalTextOnEscape = false;
                _descriptionInput.onValueChanged.RemoveListener(HandleDescriptionChanged);
                _descriptionInput.onValueChanged.AddListener(HandleDescriptionChanged);
            }

            if (_contactInput != null)
            {
                _contactInput.onFocusSelectAll = false;
                _contactInput.restoreOriginalTextOnEscape = false;
            }

            if (_cancelButton != null)
            {
                _cancelButton.onClick.RemoveListener(FeedbackPanel.Close);
                _cancelButton.onClick.AddListener(FeedbackPanel.Close);
            }

            if (_closeIconButton != null)
            {
                _closeIconButton.onClick.RemoveListener(FeedbackPanel.Close);
                _closeIconButton.onClick.AddListener(FeedbackPanel.Close);
            }

            if (_sendButton != null)
            {
                _sendButton.onClick.RemoveListener(Submit);
                _sendButton.onClick.AddListener(Submit);
            }

            if (_formTabButton != null)
            {
                _formTabButton.onClick.RemoveListener(OnFormTabClicked);
                _formTabButton.onClick.AddListener(OnFormTabClicked);
            }

            if (_historyTabButton != null)
            {
                _historyTabButton.onClick.RemoveListener(OnHistoryTabClicked);
                _historyTabButton.onClick.AddListener(OnHistoryTabClicked);
            }
        }

        private void SubscribeStatusEvents()
        {
            if (_isSubscribedStatus)
                return;
            _isSubscribedStatus = true;
            FeedbackSubmissionService.StatusChanged += OnSubmissionStatusChanged;
        }

        private void OnSubmissionStatusChanged(FeedbackSubmissionStatus _)
        {
            UpdateHistoryTabTitle();
            if (_showingHistory)
                RefreshInlineHistory();
        }

        private void OnFormTabClicked() => SwitchTab(false);

        private void OnHistoryTabClicked() => SwitchTab(true);

        private IFeedbackAttachmentPicker ResolveAttachmentPicker()
        {
            if (_configuration.AttachmentPicker != null)
                return _configuration.AttachmentPicker;
            if (_configuration.EnableNativeFilePicker && FeedbackNativeAttachmentPicker.IsAvailableOnCurrentPlatform())
                return FeedbackNativeAttachmentPicker.Default;
            return null;
        }

        private void ApplyFeatureVisibility()
        {
            if (_categorySection != null)
                _categorySection.gameObject.SetActive(_configuration.ShowCategorySelector);

            bool hasAttachmentSource = ResolveAttachmentPicker() != null ||
                                       _configuration.EnableInGameScreenshot ||
                                       _attachments.Count > 0;
            if (_attachmentArea != null)
                _attachmentArea.gameObject.SetActive(hasAttachmentSource);
        }

        private void ApplyTexts()
        {
            string lang = Language;
            string explicitLang = _configuration.LanguageCodeResolver?.Invoke();
            if (_titleText != null)
                _titleText.text = FeedbackTextCatalog.Resolve(FeedbackTextId.Title, _configuration.TextResolver, explicitLang);

            if (_formTabLabel != null)
                _formTabLabel.text = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.TabForm, lang);
            UpdateHistoryTabTitle();

            for (int i = 0; i < 4; i++)
            {
                if (_categoryTexts[i] != null)
                    _categoryTexts[i].text = FeedbackTextCatalog.ResolveCategoryLabel((FeedbackCategory)i, lang);
            }

            if (_descriptionLabel != null)
                _descriptionLabel.text = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.DescriptionLabel, lang);
            PlaceholderFor(_descriptionInput, FeedbackTextId.Description);

            if (_contactLabel != null)
                _contactLabel.text = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.ContactLabel, lang);
            if (_contactInput?.placeholder is TMP_Text contactPlaceholder)
            {
                string customContactPlaceholder = _configuration.TextResolver?.Resolve(FeedbackTextId.ContactOptional);
                contactPlaceholder.text = !string.IsNullOrWhiteSpace(customContactPlaceholder)
                    ? customContactPlaceholder
                    : FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.ContactPlaceholder, lang);
            }

            ButtonText(_sendButton, FeedbackTextId.Send);
            ButtonText(_cancelButton, FeedbackTextId.Cancel);
            UpdateAttachmentsHeaderText();
        }

        private void UpdateHistoryTabTitle()
        {
            if (_historyTabLabel == null)
                return;

            string baseText = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.TabHistory, Language);
            int count = Application.isPlaying ? FeedbackSubmissionService.GetRecentSubmissions().Count : 0;
            _historyTabLabel.text = count > 0 ? $"{baseText} {count}" : baseText;
        }

        private void UpdateCategoryVisuals()
        {
            Color inactiveBg = new Color(_theme.SurfaceColor.r, _theme.SurfaceColor.g, _theme.SurfaceColor.b, 0f);
            Color hoverBg = new Color(_theme.SurfaceColor.r, _theme.SurfaceColor.g, _theme.SurfaceColor.b, 0.55f);

            for (int i = 0; i < 4; i++)
            {
                bool active = (FeedbackCategory)i == _selectedCategory;
                if (_categoryButtons[i] != null)
                {
                    Color normal = active ? _theme.SurfaceColor : inactiveBg;
                    _categoryButtons[i].colors = new ColorBlock
                    {
                        normalColor = normal,
                        highlightedColor = active ? _theme.SurfaceColor : hoverBg,
                        pressedColor = _theme.SurfaceColor,
                        selectedColor = active ? _theme.SurfaceColor : hoverBg,
                        disabledColor = normal,
                        colorMultiplier = 1f,
                        fadeDuration = 0.08f
                    };
                    if (_categoryButtons[i].targetGraphic != null)
                        _categoryButtons[i].targetGraphic.CrossFadeColor(normal, 0f, ignoreTimeScale: true, useAlpha: true);
                }
                if (_categoryTexts[i] != null)
                    _categoryTexts[i].color = active ? _theme.TextColor : _theme.MutedTextColor;
            }
        }

        private void UpdateTabVisuals()
        {
            if (_formScrollRoot != null)
                _formScrollRoot.gameObject.SetActive(!_showingHistory);
            if (_historyScrollRoot != null)
                _historyScrollRoot.gameObject.SetActive(_showingHistory);

            ApplyTabButtonColors(_formTabButton, !_showingHistory);
            ApplyTabButtonColors(_historyTabButton, _showingHistory);

            Color clearLine = new Color(_theme.AccentColor.r, _theme.AccentColor.g, _theme.AccentColor.b, 0f);
            if (_formTabUnderline != null)
                _formTabUnderline.color = !_showingHistory ? _theme.AccentColor : clearLine;
            if (_historyTabUnderline != null)
                _historyTabUnderline.color = _showingHistory ? _theme.AccentColor : clearLine;

            if (_sendButton != null)
                _sendButton.gameObject.SetActive(!_showingHistory);
            if (_cancelButton != null)
            {
                TMP_Text cancelText = _cancelButton.GetComponentInChildren<TMP_Text>();
                if (cancelText != null)
                {
                    cancelText.text = _showingHistory
                        ? FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Close, Language)
                        : FeedbackTextCatalog.Resolve(
                            FeedbackTextId.Cancel,
                            _configuration.TextResolver,
                            _configuration.LanguageCodeResolver?.Invoke());
                }
            }
        }

        private void ApplyTabButtonColors(Button tabButton, bool isActive)
        {
            if (tabButton == null)
                return;
            Color normal = isActive ? _theme.TextColor : _theme.MutedTextColor;
            Color highlight = _theme.TextColor;
            tabButton.colors = new ColorBlock
            {
                normalColor = normal,
                highlightedColor = highlight,
                pressedColor = highlight,
                selectedColor = highlight,
                disabledColor = new Color(normal.r, normal.g, normal.b, 0.4f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            if (tabButton.targetGraphic != null)
                tabButton.targetGraphic.CrossFadeColor(normal, 0f, ignoreTimeScale: true, useAlpha: true);
        }

        private void RefreshInlineHistory()
        {
            if (_historyContent == null)
                return;

            GameObject selected = _eventSystem != null ? _eventSystem.currentSelectedGameObject : null;
            string selectedId = null;
            bool selectedRetry = false;
            foreach (var entry in _historyCopyButtons)
            {
                if (entry.Value != null && entry.Value.gameObject == selected)
                    selectedId = entry.Key;
            }
            foreach (var entry in _historyRetryButtons)
            {
                if (entry.Value != null && entry.Value.gameObject == selected)
                {
                    selectedId = entry.Key;
                    selectedRetry = true;
                }
            }

            bool hasExistingRows = _historyContent.childCount > 0;
            float scrollPosition = hasExistingRows && _historyScroll != null ? _historyScroll.verticalNormalizedPosition : 1f;
            _historyCopyButtons.Clear();
            _historyRetryButtons.Clear();

            for (int i = _historyContent.childCount - 1; i >= 0; i--)
            {
                GameObject child = _historyContent.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }

            FeedbackHistoryCardBuilder.Populate(
                this,
                _historyContent,
                _configuration,
                _theme,
                Language,
                _lastLocalFailure,
                _historyCopyButtons,
                _historyRetryButtons,
                RefreshInlineHistory);

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_historyContent);
            if (_historyScroll != null)
                _historyScroll.verticalNormalizedPosition = scrollPosition;

            if (selectedId != null && _eventSystem != null)
            {
                Button target = null;
                if (selectedRetry)
                    _historyRetryButtons.TryGetValue(selectedId, out target);
                if (target == null || !target.IsInteractable())
                    _historyCopyButtons.TryGetValue(selectedId, out target);
                if (target != null)
                    _eventSystem.SetSelectedGameObject(target.gameObject);
            }
        }

        private void HandleDescriptionChanged(string _)
        {
            UpdateDescriptionCounter();
            UpdateSendState();
        }

        private void UpdateDescriptionCounter()
        {
            if (_descriptionCounter == null || _descriptionInput == null)
                return;

            int len = _descriptionInput.text != null ? _descriptionInput.text.Length : 0;
            int limit = _configuration.DescriptionLimit;
            _descriptionCounter.text = $"{len} / {limit}";
            float ratio = limit > 0 ? len / (float)limit : 0f;
            _descriptionCounter.color = ratio >= 1f
                ? _theme.DangerColor
                : ratio >= 0.85f
                    ? _theme.WarningColor
                    : _theme.MutedTextColor;
        }

        private void UpdateAttachmentsHeaderText()
        {
            if (_attachmentsLabel == null)
                return;

            string baseText = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AttachmentsLabel, Language);
            _attachmentsLabel.text = $"{baseText} {_attachments.Count}/{_configuration.AttachmentLimit}";
        }

        private void HandleAddSlotClicked()
        {
            if (IsBusy || _isPicking || _attachments.Count >= _configuration.AttachmentLimit)
                return;

            if (ResolveAttachmentPicker() != null)
            {
                PickAttachments();
            }
            else if (_configuration.EnableInGameScreenshot && FeedbackScreenshotService.CanCaptureScreen())
            {
                StartCoroutine(CaptureScreenshotRoutine(isSilentAutoCapture: false));
            }
        }

        private IEnumerator CaptureScreenshotRoutine(bool isSilentAutoCapture)
        {
            // Keep inputs & raycasts immediately responsive on frame 0 during silent open auto-capture.
            if (!isSilentAutoCapture)
            {
                _isCapturing = true;
                UpdateControlsInteractable();
            }

            bool wantAttach;
            bool wantBackdrop;
            if (isSilentAutoCapture)
            {
                ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out wantAttach, out wantBackdrop);
            }
            else
            {
                wantAttach = _configuration.EnableInGameScreenshot && _attachments.Count < _configuration.AttachmentLimit;
                wantBackdrop = false;
            }

            if (!wantAttach && !wantBackdrop)
            {
                if (!isSilentAutoCapture)
                {
                    _isCapturing = false;
                    UpdateControlsInteractable();
                }
                yield break;
            }

            int captureGen = _draftGeneration;

            // Hide ONLY our own feedback CanvasGroup via alpha so shared host game HUD canvases are never disabled.
            CanvasGroup ownGroup = GetComponent<CanvasGroup>();
            string capturedPath = null;
            Texture2D blurredBackdrop = null;
            yield return FeedbackScreenshotService.CaptureHidingCanvasGroup(
                ownGroup,
                (path, backdrop) =>
                {
                    capturedPath = path;
                    blurredBackdrop = backdrop;
                },
                buildBlurredBackdrop: wantBackdrop,
                blurStrength: _theme != null ? _theme.BackdropBlurStrength : 0.42f,
                desaturate: _theme != null ? _theme.BackdropDesaturation : 0.62f,
                saveToFile: wantAttach);

            if (!isSilentAutoCapture)
                _isCapturing = false;

            if (!this || !gameObject || captureGen != _draftGeneration)
            {
                FeedbackScreenshotService.DestroyTextureSafe(blurredBackdrop);
                if (!string.IsNullOrEmpty(capturedPath))
                    FeedbackScreenshotService.DeleteManagedCapture(capturedPath);
                yield break;
            }

            if (blurredBackdrop != null)
                ApplyBackdropTexture(blurredBackdrop);

            if (!string.IsNullOrEmpty(capturedPath))
            {
                if (!isSilentAutoCapture)
                    FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Capture);
                if (!TryAddAttachment(capturedPath, ownedByDraft: true))
                    FeedbackScreenshotService.DeleteManagedCapture(capturedPath);
            }

            if (!isSilentAutoCapture)
                UpdateControlsInteractable();
        }

        private void PickAttachments()
        {
            IFeedbackAttachmentPicker picker = ResolveAttachmentPicker();
            if (IsBusy || _isPicking || picker == null)
                return;

            int remaining = _configuration.AttachmentLimit - _attachments.Count;
            if (remaining <= 0)
                return;

            _isPicking = true;
            int pickGeneration = _draftGeneration;
            bool completedOnce = false;
            UpdateControlsInteractable();

            try
            {
                picker.PickAttachments(remaining, selected =>
                {
                    if (completedOnce)
                        return;
                    completedOnce = true;

                    if (!this || !gameObject || pickGeneration != _draftGeneration)
                    {
                        DeleteUnmanagedOrRejectedStagingFiles(selected, keepExistingAttachments: false);
                        return;
                    }

                    _isPicking = false;
                    if (IsBusy || selected == null)
                    {
                        DeleteUnmanagedOrRejectedStagingFiles(selected, keepExistingAttachments: true);
                        UpdateControlsInteractable();
                        return;
                    }

                    foreach (string path in selected)
                    {
                        if (string.IsNullOrWhiteSpace(path))
                            continue;
                        bool isManaged = FeedbackScreenshotService.IsManagedCapturePath(path);
                        bool alreadyAttached = _attachments.Contains(path, StringComparer.OrdinalIgnoreCase);
                        if (_attachments.Count >= _configuration.AttachmentLimit || alreadyAttached)
                        {
                            if (isManaged && !alreadyAttached)
                                FeedbackScreenshotService.DeleteManagedCapture(path);
                            continue;
                        }

                        _attachments.Add(path);
                        if (isManaged)
                            _ownedCaptures.Add(path);
                    }

                    RebuildAttachmentPreviews();
                    UpdateControlsInteractable();
                });
            }
            catch (Exception ex)
            {
                _isPicking = false;
                Debug.LogWarning($"[ZeroEngine.Feedback] AttachmentPicker threw {ex.GetType().Name}");
                UpdateControlsInteractable();
            }
        }

        private void DeleteUnmanagedOrRejectedStagingFiles(string[] paths, bool keepExistingAttachments)
        {
            if (paths == null || paths.Length == 0)
                return;

            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (!FeedbackScreenshotService.IsManagedCapturePath(path))
                    continue;
                if (keepExistingAttachments && _attachments.Contains(path, StringComparer.OrdinalIgnoreCase))
                    continue;
                FeedbackScreenshotService.DeleteManagedCapture(path);
            }
        }

        private void RemoveAttachmentByPath(string path)
        {
            if (IsBusy || string.IsNullOrEmpty(path))
                return;

            int index = _attachments.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return;

            string removed = _attachments[index];
            _attachments.RemoveAt(index);

            if (_ownedCaptures.Remove(removed))
                FeedbackScreenshotService.DeleteManagedCapture(removed);

            ReleaseCachedPreview(removed);
            FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Click);
            RebuildAttachmentPreviews();
        }

        private float ComputeTileWidth()
        {
            float panelW = _panelRect != null && _panelRect.sizeDelta.x > 0f
                ? _panelRect.sizeDelta.x
                : DefaultPanelWidth;
            float contentW = Mathf.Max(260f, panelW - 56f);
            return Mathf.Clamp(Mathf.Floor((contentW - 28f) / 3f), 116f, 218f);
        }

        private void RebuildAttachmentPreviews()
        {
            UpdateAttachmentsHeaderText();
            _attachmentButton = null;
            _removeButtons.Clear();

            if (_attachmentSummary != null)
            {
                _attachmentSummary.text = _attachments.Count == 0
                    ? string.Empty
                    : string.Join(" · ", _attachments.Select(Path.GetFileName));
            }

            if (_attachmentGrid == null)
                return;

            for (int i = _attachmentGrid.childCount - 1; i >= 0; i--)
            {
                GameObject child = _attachmentGrid.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }

            float tileW = ComputeTileWidth();
            float tileH = Mathf.Round(tileW * 9f / 16f);
            var gridLe = _attachmentGrid.GetComponent<LayoutElement>();
            if (gridLe != null)
                gridLe.preferredHeight = tileH + 28f;

            TMP_FontAsset font = FeedbackVisualResources.ResolveFont(_theme, Language);
            for (int i = 0; i < _attachments.Count; i++)
                CreateThumbnailItem(_attachmentGrid, _attachments[i], i, tileW, tileH, font);

            bool canAddMore = _attachments.Count < _configuration.AttachmentLimit &&
                              (ResolveAttachmentPicker() != null || _configuration.EnableInGameScreenshot);
            if (canAddMore)
                _attachmentButton = CreateAddSlotTile(_attachmentGrid, tileW, tileH, font);

            UpdateControlsInteractable();
            ApplyFeatureVisibility();
        }

        private Button CreateAddSlotTile(RectTransform parent, float tileW, float tileH, TMP_FontAsset font)
        {
            RectTransform item = CreateRect("AddAttachmentSlot", parent);
            var itemLayout = item.gameObject.AddComponent<VerticalLayoutGroup>();
            itemLayout.spacing = 6f;
            itemLayout.childControlWidth = true;
            itemLayout.childControlHeight = true;
            itemLayout.childForceExpandWidth = true;
            itemLayout.childForceExpandHeight = false;

            var itemLe = item.gameObject.AddComponent<LayoutElement>();
            itemLe.minWidth = tileW;
            itemLe.preferredWidth = tileW;
            itemLe.flexibleWidth = 0f;

            RectTransform tile = CreateRect("AddAttachment", item);
            var tileBg = tile.gameObject.AddComponent<Image>();
            tileBg.sprite = FeedbackVisualResources.RoundedFill4;
            tileBg.type = Image.Type.Sliced;
            tileBg.color = Color.white;
            tile.gameObject.AddComponent<LayoutElement>().preferredHeight = tileH;

            FeedbackHistoryCardBuilder.AddBorderOverlay(tile, FeedbackVisualResources.RoundedBorder4, _theme.BorderColor);

            var btn = tile.gameObject.AddComponent<Button>();
            btn.targetGraphic = tileBg;
            Color tileNormal = Color.Lerp(_theme.InputColor, _theme.SurfaceColor, 0.48f);
            btn.colors = new ColorBlock
            {
                normalColor = tileNormal,
                highlightedColor = _theme.SurfaceColor,
                pressedColor = Color.Lerp(_theme.SurfaceColor, Color.black, 0.12f),
                selectedColor = _theme.SurfaceColor,
                disabledColor = new Color(tileNormal.r, tileNormal.g, tileNormal.b, 0.45f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            tileBg.CrossFadeColor(tileNormal, 0f, ignoreTimeScale: true, useAlpha: true);
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            btn.onClick.AddListener(HandleAddSlotClicked);

            RectTransform plusRect = CreateRect("PlusIcon", tile);
            plusRect.anchorMin = plusRect.anchorMax = new Vector2(0.5f, 0.5f);
            plusRect.sizeDelta = new Vector2(26f, 26f);
            var plusImg = plusRect.gameObject.AddComponent<Image>();
            plusImg.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Plus);
            plusImg.color = _theme.MutedTextColor;
            plusImg.raycastTarget = false;

            string caption = ResolveAttachmentPicker() != null
                ? FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AddImage, Language)
                : FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.CaptureScreenshot, Language);
            TMP_Text capText = CreateText("Caption", item, font, 12.5f, _theme.MutedTextColor, TextAlignmentOptions.MidlineLeft);
            capText.textWrappingMode = TextWrappingModes.NoWrap;
            capText.overflowMode = TextOverflowModes.Ellipsis;
            capText.text = caption;
            capText.gameObject.AddComponent<LayoutElement>().preferredHeight = 22f;

            return btn;
        }

        private void CreateThumbnailItem(
            RectTransform parent,
            string path,
            int index,
            float tileW,
            float tileH,
            TMP_FontAsset font)
        {
            RectTransform item = CreateRect("Thumbnail_" + index, parent);
            var itemLayout = item.gameObject.AddComponent<VerticalLayoutGroup>();
            itemLayout.spacing = 6f;
            itemLayout.childControlWidth = true;
            itemLayout.childControlHeight = true;
            itemLayout.childForceExpandWidth = true;
            itemLayout.childForceExpandHeight = false;

            var itemLe = item.gameObject.AddComponent<LayoutElement>();
            itemLe.minWidth = tileW;
            itemLe.preferredWidth = tileW;
            itemLe.flexibleWidth = 0f;

            RectTransform frame = CreateRect("Frame", item);
            var frameBg = frame.gameObject.AddComponent<Image>();
            frameBg.sprite = FeedbackVisualResources.RoundedFill4;
            frameBg.type = Image.Type.Sliced;
            frameBg.color = _theme.InputColor;
            frameBg.raycastTarget = false;
            frame.gameObject.AddComponent<LayoutElement>().preferredHeight = tileH;

            RectTransform maskRoot = CreateRect("PreviewMask", frame);
            Stretch(maskRoot, new Vector2(1f, 1f), new Vector2(-1f, -1f));
            maskRoot.gameObject.AddComponent<RectMask2D>();

            Texture2D preview = GetOrLoadPreviewTexture(path, out long byteSize);
            if (preview != null)
            {
                RectTransform rawRect = CreateRect("PreviewImage", maskRoot);
                Stretch(rawRect);
                var raw = rawRect.gameObject.AddComponent<RawImage>();
                raw.texture = preview;
                raw.raycastTarget = false;
                var fitter = rawRect.gameObject.AddComponent<AspectRatioFitter>();
                fitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
                fitter.aspectRatio = preview.height > 0 ? preview.width / (float)preview.height : 16f / 9f;
            }
            else
            {
                RectTransform fallbackIcon = CreateRect("FallbackIcon", maskRoot);
                fallbackIcon.anchorMin = fallbackIcon.anchorMax = new Vector2(0.5f, 0.5f);
                fallbackIcon.sizeDelta = new Vector2(24f, 24f);
                var img = fallbackIcon.gameObject.AddComponent<Image>();
                img.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Image);
                img.color = _theme.MutedTextColor;
                img.raycastTarget = false;
            }

            // 40x40 invisible touch hit area framing the crisp 22x22 visual × badge in the top-right corner
            RectTransform removeHit = CreateRect("RemoveButton", frame);
            removeHit.anchorMin = removeHit.anchorMax = new Vector2(1f, 1f);
            removeHit.pivot = new Vector2(1f, 1f);
            removeHit.sizeDelta = new Vector2(40f, 40f);
            removeHit.anchoredPosition = Vector2.zero;
            var hitImg = removeHit.gameObject.AddComponent<Image>();
            hitImg.color = Color.clear;

            RectTransform badgeRect = CreateRect("VisualBadge", removeHit);
            badgeRect.anchorMin = badgeRect.anchorMax = new Vector2(1f, 1f);
            badgeRect.pivot = new Vector2(1f, 1f);
            badgeRect.sizeDelta = new Vector2(22f, 22f);
            badgeRect.anchoredPosition = new Vector2(-6f, -6f);

            var remBg = badgeRect.gameObject.AddComponent<Image>();
            remBg.sprite = FeedbackVisualResources.RoundedFill4;
            remBg.type = Image.Type.Sliced;
            remBg.color = Color.white;
            remBg.raycastTarget = false;

            var remBtn = removeHit.gameObject.AddComponent<Button>();
            remBtn.targetGraphic = remBg;
            Color remBase = new Color(0.055f, 0.055f, 0.063f, 0.84f);
            remBtn.colors = new ColorBlock
            {
                normalColor = remBase,
                highlightedColor = new Color(0.14f, 0.14f, 0.16f, 0.96f),
                pressedColor = Color.black,
                selectedColor = new Color(0.14f, 0.14f, 0.16f, 0.96f),
                disabledColor = new Color(remBase.r, remBase.g, remBase.b, 0.35f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            remBg.CrossFadeColor(remBase, 0f, ignoreTimeScale: true, useAlpha: true);
            string capturedPath = path;
            remBtn.onClick.AddListener(() => RemoveAttachmentByPath(capturedPath));
            _removeButtons.Add(remBtn);

            RectTransform xRect = CreateRect("XIcon", badgeRect);
            xRect.anchorMin = xRect.anchorMax = new Vector2(0.5f, 0.5f);
            xRect.sizeDelta = new Vector2(9f, 9f);
            var xImg = xRect.gameObject.AddComponent<Image>();
            xImg.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Close);
            xImg.color = new Color(0.92f, 0.92f, 0.94f, 1f);
            xImg.raycastTarget = false;

            FeedbackHistoryCardBuilder.AddBorderOverlay(frame, FeedbackVisualResources.RoundedBorder4, _theme.BorderColor);

            string displayName = _ownedCaptures.Contains(path)
                ? FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.AutoCapturedScreenshot, Language)
                : Path.GetFileName(path);
            string infoText = byteSize > 0
                ? $"{displayName} · {FeedbackScreenshotService.FormatFileSize(byteSize)}"
                : displayName;
            TMP_Text capText = CreateText("Caption", item, font, 12.5f, _theme.MutedTextColor, TextAlignmentOptions.MidlineLeft);
            capText.textWrappingMode = TextWrappingModes.NoWrap;
            capText.overflowMode = TextOverflowModes.Ellipsis;
            capText.text = infoText;
            capText.gameObject.AddComponent<LayoutElement>().preferredHeight = 22f;
        }

        private Texture2D GetOrLoadPreviewTexture(string path, out long byteSize)
        {
            if (_previewCache.TryGetValue(path, out Texture2D cached))
            {
                _fileSizeCache.TryGetValue(path, out byteSize);
                if (cached != null)
                    return cached;
            }

            Texture2D loaded = FeedbackScreenshotService.LoadPreviewTexture(path, 384, out byteSize);
            if (loaded != null)
                _previewCache[path] = loaded;
            _fileSizeCache[path] = byteSize;
            return loaded;
        }

        private void ReleaseCachedPreview(string path)
        {
            if (_previewCache.TryGetValue(path, out Texture2D tex))
            {
                _previewCache.Remove(path);
                if (tex != null)
                {
                    if (Application.isPlaying) Destroy(tex);
                    else DestroyImmediate(tex);
                }
            }
            _fileSizeCache.Remove(path);
        }

        private void ReleaseAllPreviewTextures()
        {
            foreach (Texture2D tex in _previewCache.Values)
            {
                if (tex != null)
                {
                    if (Application.isPlaying) Destroy(tex);
                    else DestroyImmediate(tex);
                }
            }
            _previewCache.Clear();
            _fileSizeCache.Clear();
        }

        private void DeleteAllOwnedCaptures()
        {
            foreach (string ownedPath in _ownedCaptures)
                FeedbackScreenshotService.DeleteManagedCapture(ownedPath);
            _ownedCaptures.Clear();
        }

        private void Submit()
        {
            if (IsBusy || _descriptionInput == null || string.IsNullOrWhiteSpace(_descriptionInput.text))
                return;

            // Latch synchronously BEFORE coroutine execution so duplicate Submit/Close clicks are blocked immediately.
            _isSubmittingLocal = true;
            UpdateControlsInteractable();
            StartCoroutine(SubmitRoutine());
        }

        private IEnumerator SubmitRoutine()
        {
            var formData = new FeedbackFormData
            {
                Description = _descriptionInput.text,
                Contact = _contactInput != null ? _contactInput.text : string.Empty,
                Category = _configuration.ShowCategorySelector
                    ? FeedbackTextCatalog.ResolveCategoryKey(_selectedCategory)
                    : null,
                Attachments = _attachments.ToArray()
            };

            FeedbackSubmissionResult result = default;
            yield return _controller.Submit(formData, value => result = value);

            if (result.AcceptedLocally)
            {
                // Analytics has synchronously zipped attachments before returning local acceptance;
                // remove draft-owned temp captures so no orphan files stay on disk.
                DeleteAllOwnedCaptures();
                _isSubmittingLocal = false;
                FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.SubmitSuccess);
                FeedbackPanel.CloseAfterAccepted(this);
            }
            else
            {
                _lastLocalFailure = result;
                _isSubmittingLocal = false;
                FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.SubmitError);
                UpdateControlsInteractable();
                UpdateHistoryTabTitle();
            }
        }

        private void OnDestroy()
        {
            _draftGeneration++;
            if (_isSubscribedStatus)
            {
                FeedbackSubmissionService.StatusChanged -= OnSubmissionStatusChanged;
                _isSubscribedStatus = false;
            }

            ReleaseSelection();
            ReleaseAllPreviewTextures();
            DeleteAllOwnedCaptures();
            FeedbackPanel.CloseSubmissionDetails(_ownedDetails);
            FeedbackPanel.NotifyViewDestroyed(this);
            ReleaseBackdropTexture();
            if (_ownsTheme && _theme != null)
            {
                if (Application.isPlaying) Destroy(_theme);
                else DestroyImmediate(_theme);
            }
        }

        private void UpdateControlsInteractable()
        {
            bool busy = IsBusy;
            if (_descriptionInput != null) _descriptionInput.interactable = !busy;
            if (_contactInput != null) _contactInput.interactable = !busy;
            if (_cancelButton != null) _cancelButton.interactable = !busy;
            if (_closeIconButton != null) _closeIconButton.interactable = !busy;
            if (_formTabButton != null) _formTabButton.interactable = !busy;
            if (_historyTabButton != null) _historyTabButton.interactable = !busy;
            for (int i = 0; i < _categoryButtons.Length; i++)
            {
                if (_categoryButtons[i] != null)
                    _categoryButtons[i].interactable = !busy;
            }
            for (int i = 0; i < _removeButtons.Count; i++)
            {
                if (_removeButtons[i] != null)
                    _removeButtons[i].interactable = !busy;
            }
            if (_attachmentButton != null)
                _attachmentButton.interactable = !busy && !_isPicking && _attachments.Count < _configuration.AttachmentLimit;
            UpdateSendState();
        }

        private void UpdateSendState()
        {
            if (_sendButton == null)
                return;

            bool canSend = !IsBusy &&
                           _descriptionInput != null &&
                           !string.IsNullOrWhiteSpace(_descriptionInput.text);
            bool changed = _sendButton.interactable != canSend;
            _sendButton.interactable = canSend;
            if (changed && _sendButton.targetGraphic != null)
            {
                Color target = canSend ? _sendButton.colors.normalColor : _sendButton.colors.disabledColor;
                _sendButton.targetGraphic.CrossFadeColor(target, 0.06f, ignoreTimeScale: true, useAlpha: true);
            }
        }

        private void ApplySafeArea()
        {
            if (_safeAreaRoot == null || Screen.width <= 0 || Screen.height <= 0)
                return;

            _lastSafeArea = Screen.safeArea;
            _safeAreaRoot.anchorMin = new Vector2(
                _lastSafeArea.xMin / Screen.width,
                _lastSafeArea.yMin / Screen.height);
            _safeAreaRoot.anchorMax = new Vector2(
                _lastSafeArea.xMax / Screen.width,
                _lastSafeArea.yMax / Screen.height);
            _safeAreaRoot.offsetMin = Vector2.zero;
            _safeAreaRoot.offsetMax = Vector2.zero;

            var parentRect = _safeAreaRoot.parent as RectTransform;
            Vector2 available = _safeAreaRoot.rect.size;
            if (available.x <= 1f || available.y <= 1f)
            {
                float safeNormW = _lastSafeArea.width / Screen.width;
                float safeNormH = _lastSafeArea.height / Screen.height;
                if (parentRect != null && parentRect.rect.width > 1f && parentRect.rect.height > 1f)
                {
                    available = new Vector2(parentRect.rect.width * safeNormW, parentRect.rect.height * safeNormH);
                }
                else
                {
                    CanvasScaler scaler = GetComponentInParent<CanvasScaler>();
                    float refW = scaler != null && scaler.referenceResolution.x > 0f ? scaler.referenceResolution.x : 1920f;
                    float refH = scaler != null && scaler.referenceResolution.y > 0f ? scaler.referenceResolution.y : 1080f;
                    available = new Vector2(refW * safeNormW, refH * safeNormH);
                }
            }
            _lastParentSize = available;

            if (_panelRect != null && available.x > 64f && available.y > 64f)
            {
                float prevW = _panelRect.sizeDelta.x;
                float targetW = Mathf.Min(DefaultPanelWidth, available.x - 32f);
                float targetH = Mathf.Min(DefaultPanelHeight, available.y - 32f);
                _panelRect.sizeDelta = new Vector2(targetW, targetH);
                if (_shadowRect != null)
                    _shadowRect.sizeDelta = new Vector2(targetW + 44f, targetH + 44f);

                if (Mathf.Abs(targetW - prevW) > 12f && _attachmentGrid != null)
                    RebuildAttachmentPreviews();
            }
        }

        private void PlaceholderFor(TMP_InputField input, FeedbackTextId id)
        {
            if (input?.placeholder is TMP_Text placeholder)
                placeholder.text = FeedbackTextCatalog.Resolve(
                    id, _configuration.TextResolver, _configuration.LanguageCodeResolver?.Invoke());
        }

        private void ButtonText(Button button, FeedbackTextId id)
        {
            if (button != null)
            {
                TMP_Text text = button.GetComponentInChildren<TMP_Text>();
                if (text != null)
                    text.text = FeedbackTextCatalog.Resolve(
                        id, _configuration.TextResolver, _configuration.LanguageCodeResolver?.Invoke());
            }
        }

        private static TMP_Text CreateText(
            string name,
            Transform parent,
            TMP_FontAsset font,
            float fontSize,
            Color color,
            TextAlignmentOptions alignment)
        {
            RectTransform rect = CreateRect(name, parent);
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null)
                text.font = font;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = alignment;
            text.richText = false;
            text.raycastTarget = false;
            text.textWrappingMode = TextWrappingModes.Normal;
            return text;
        }

        private static RectTransform CreateRect(string name, Transform parent)
        {
            var child = new GameObject(name, typeof(RectTransform));
            var rect = child.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Stretch(
            RectTransform rect,
            Vector2? offsetMin = null,
            Vector2? offsetMax = null)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = offsetMin ?? Vector2.zero;
            rect.offsetMax = offsetMax ?? Vector2.zero;
        }
    }
}
