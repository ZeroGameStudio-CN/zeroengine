using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZGS.Analytics;

namespace ZeroEngine.Feedback
{
    public sealed partial class DefaultFeedbackPanelView : MonoBehaviour
    {
        private const float DefaultPanelWidth = 740f;
        private const float DefaultPanelHeight = 688f;

        private FeedbackUiConfiguration _configuration;
        private FeedbackUiTheme _theme;
        private FeedbackSubmissionController _controller;
        private FeedbackPanelSession _session;

        [SerializeField] private TMP_InputField _descriptionInput;
        [SerializeField] private TMP_InputField _contactInput;
        [SerializeField] private RectTransform _attachmentArea;
        [SerializeField] private Button _attachmentButton;
        [SerializeField] private TMP_Text _attachmentSummary;
        [SerializeField] private Button _sendButton;
        [SerializeField] private Button _cancelButton;
        [SerializeField] private RectTransform _safeAreaRoot;
        [SerializeField] private RectTransform _panelRect;
        [SerializeField] private bool _built;

        private TMP_Text _titleText;
        private Button _closeIconButton;
        private Button _formTabButton;
        private Button _historyTabButton;
        private TMP_Text _formTabLabel;
        private TMP_Text _historyTabLabel;
        private Image _formTabUnderline;
        private Image _historyTabUnderline;
        private TMP_Text _diagnosticNoticeText;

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
        private readonly HashSet<string> _ownedTempFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _inGameCapturedPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _inFlightSubmissionOwnedFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _previewCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _fileSizeCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Button> _removeButtons = new();
        private readonly FeedbackHistoryListController _historyList = new();

        private FeedbackCategory _selectedCategory = FeedbackCategory.Bug;
        private bool _showingHistory;
        private bool _isCapturing;
        private bool _isPicking;
        private bool _isSubmittingLocal;
        private bool _autoCaptureTriggered;
        private int _draftGeneration;
        private int _lastTabSwitchFrame = -1;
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

        public bool IsPicking => _isPicking;

        private bool IsBusy => IsSubmitting || _isCapturing;

        public FeedbackCategory SelectedCategory => _selectedCategory;

        public bool IsShowingHistoryTab => _showingHistory;

        public int AttachmentCount => _attachments.Count;

        public bool HasBlurredBackdrop =>
            _backdropTexture != null && _backdropRoot != null && _backdropRoot.gameObject.activeSelf;

        public TMP_InputField DescriptionInput => _descriptionInput;

        public TMP_InputField ContactInput => _contactInput;

        public TMP_InputField[] GetInputFields()
        {
            if (_descriptionInput != null && _contactInput != null)
                return new[] { _descriptionInput, _contactInput };
            if (_descriptionInput != null)
                return new[] { _descriptionInput };
            if (_contactInput != null)
                return new[] { _contactInput };
            return GetComponentsInChildren<TMP_InputField>(true);
        }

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

        internal void BindSession(FeedbackPanelSession session)
        {
            _session = session;
        }

        internal void RebindConfiguration(FeedbackUiConfiguration configuration)
        {
            _configuration = configuration ?? new FeedbackUiConfiguration();
            if (Application.isPlaying)
                _controller = new FeedbackSubmissionController(_configuration);

            ApplyFeatureVisibility();
            ApplyTexts();
            UpdateControlsInteractable();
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
            else
            {
                RebindSerializedPrefabRefs();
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
            else
            {
                CanvasGroup cg = GetComponent<CanvasGroup>();
                if (cg != null)
                    cg.alpha = 1f;
            }
        }

        internal void SuppressAutoCaptureOnStart()
        {
            _autoCaptureTriggered = true;
            var animator = GetComponent<FeedbackPanelAnimator>();
            if (animator != null)
            {
                animator.PlayEnter();
            }
            else
            {
                CanvasGroup cg = GetComponent<CanvasGroup>();
                if (cg != null)
                    cg.alpha = 1f;
            }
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
            _lastTabSwitchFrame = Time.frameCount;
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
            {
                animator.PlayEnter();
            }
            else
            {
                CanvasGroup cg = GetComponent<CanvasGroup>();
                if (cg != null)
                    cg.alpha = 1f;
            }

            if (!IsSelectionAlreadyInsidePanel())
                FocusDescription();
        }

        private void Update()
        {
            if (!Application.isPlaying)
                return;

            FeedbackShortcutInput.TrackImeComposition();

            if (FeedbackPanelLayoutUtilities.NeedsSafeAreaRefresh(_safeAreaRoot, _lastSafeArea, _lastParentSize))
                ApplySafeArea();

            if (_showingHistory)
                _historyList.UpdateRetryInteractable();

            // Yield shortcuts if a standalone SubmissionDetails modal is on top or an operation is in flight.
            if (IsBusy || FeedbackPanel.HasOpenDetails)
                return;

            if (_configuration != null &&
                _configuration.HandleEscapeInput &&
                Time.frameCount != _lastTabSwitchFrame &&
                FeedbackShortcutInput.TryConsumeEscape())
            {
                if (_showingHistory)
                    SwitchTab(false);
                else
                    CloseOwnedOrGlobal();
                return;
            }

            if (!_showingHistory && !_isPicking && FeedbackShortcutInput.WasQuickSubmitPressed())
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
            if (!this || !isActiveAndEnabled || _showingHistory || FeedbackPanel.HasOpenDetails || _descriptionInput == null)
                yield break;

            // Do not yank focus back if the player already selected another control inside this panel.
            if (IsSelectionAlreadyInsidePanel() &&
                EventSystem.current.currentSelectedGameObject != _descriptionInput.gameObject)
            {
                yield break;
            }

            _descriptionInput.Select();
            // Do not slam the virtual keyboard open on phones/tablets before the player sees the modal.
            if (!Application.isMobilePlatform)
                _descriptionInput.ActivateInputField();
        }

        private bool IsSelectionAlreadyInsidePanel()
        {
            return EventSystem.current != null &&
                   EventSystem.current.currentSelectedGameObject != null &&
                   EventSystem.current.currentSelectedGameObject.transform.IsChildOf(transform);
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

        private void CloseOwnedOrGlobal()
        {
            if (_session != null)
                FeedbackPanel.CloseSession(_session, force: false);
            else
                FeedbackPanel.Close();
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
                _descriptionInput.onDeselect.RemoveListener(HandleDescriptionDeselect);
                _descriptionInput.onDeselect.AddListener(HandleDescriptionDeselect);
            }

            if (_contactInput != null)
            {
                _contactInput.onFocusSelectAll = false;
                _contactInput.restoreOriginalTextOnEscape = false;
                _contactInput.onDeselect.RemoveListener(HandleContactDeselect);
                _contactInput.onDeselect.AddListener(HandleContactDeselect);
            }

            if (_cancelButton != null)
            {
                _cancelButton.onClick.RemoveListener(CloseOwnedOrGlobal);
                _cancelButton.onClick.AddListener(CloseOwnedOrGlobal);
            }

            if (_closeIconButton != null)
            {
                _closeIconButton.onClick.RemoveListener(CloseOwnedOrGlobal);
                _closeIconButton.onClick.AddListener(CloseOwnedOrGlobal);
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

        private void HandleDescriptionDeselect(string _) => CollapseSelection(_descriptionInput);

        private void HandleContactDeselect(string _) => CollapseSelection(_contactInput);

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

        private void ApplyFeatureVisibility()
        {
            if (_categorySection != null)
                _categorySection.gameObject.SetActive(_configuration.ShowCategorySelector);

            bool hasAttachmentSource = ResolveAttachmentPicker() != null ||
                                       _configuration.EnableInGameScreenshot ||
                                       _attachments.Count > 0;
            if (_attachmentArea != null)
                _attachmentArea.gameObject.SetActive(hasAttachmentSource);

            if (_diagnosticNoticeText != null)
                _diagnosticNoticeText.gameObject.SetActive(_configuration.ShowDiagnosticNotice && !_showingHistory);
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

            if (_diagnosticNoticeText != null)
            {
                string customNotice = _configuration.DiagnosticNoticeResolver?.Invoke(lang);
                _diagnosticNoticeText.text = !string.IsNullOrWhiteSpace(customNotice)
                    ? customNotice
                    : FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.Subtitle, lang);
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
            if (_diagnosticNoticeText != null)
                _diagnosticNoticeText.gameObject.SetActive(_configuration != null && _configuration.ShowDiagnosticNotice && !_showingHistory);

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
            _historyList.Refresh(
                this,
                _historyContent,
                _historyScroll,
                _eventSystem,
                _configuration,
                _theme,
                Language,
                _lastLocalFailure,
                RefreshInlineHistory);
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

        private void Submit()
        {
            if (IsBusy || _isPicking || _descriptionInput == null || string.IsNullOrWhiteSpace(_descriptionInput.text))
                return;

            // Latch synchronously BEFORE coroutine execution so duplicate Submit/Close clicks are blocked immediately.
            _isSubmittingLocal = true;
            UpdateControlsInteractable();

            var formData = new FeedbackFormData
            {
                Description = _descriptionInput.text,
                Contact = _contactInput != null ? _contactInput.text : string.Empty,
                Category = _configuration.ShowCategorySelector
                    ? FeedbackTextCatalog.ResolveCategoryKey(_selectedCategory)
                    : null,
                Attachments = _attachments.ToArray()
            };

            string[] ownedFilesSnapshot = _ownedTempFiles.ToArray();
            for (int i = 0; i < ownedFilesSnapshot.Length; i++)
                _inFlightSubmissionOwnedFiles.Add(ownedFilesSnapshot[i]);

            FeedbackUiConfiguration capturedConfig = _configuration;
            FeedbackSubmissionController activeController = _controller ?? new FeedbackSubmissionController(capturedConfig);
            _controller = activeController;

            FeedbackSubmissionRunner.Run(activeController, formData, result =>
            {
                bool viewAlive = this != null && gameObject != null;
                if (viewAlive)
                {
                    for (int i = 0; i < ownedFilesSnapshot.Length; i++)
                        _inFlightSubmissionOwnedFiles.Remove(ownedFilesSnapshot[i]);
                }

                if (result.AcceptedLocally)
                {
                    // Analytics has zipped attachments before returning local acceptance; remove temp captures.
                    if (viewAlive)
                    {
                        DeleteAllOwnedTempFiles();
                        _isSubmittingLocal = false;
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitSuccess);
                        FeedbackPanel.CloseAfterAccepted(this);
                    }
                    else
                    {
                        ReleaseAndDeleteFiles(ownedFilesSnapshot);
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitSuccess);
                    }
                }
                else
                {
                    if (viewAlive)
                    {
                        _lastLocalFailure = result;
                        _isSubmittingLocal = false;
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitError);
                        UpdateControlsInteractable();
                        UpdateHistoryTabTitle();
                    }
                    else
                    {
                        ReleaseAndDeleteFiles(ownedFilesSnapshot);
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitError);
                    }
                }
            });
        }

        private static void ReleaseAndDeleteFiles(string[] paths)
        {
            if (paths == null)
                return;

            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (string.IsNullOrEmpty(path))
                    continue;
                FeedbackScreenshotService.UnregisterActiveManagedFile(path);
                FeedbackScreenshotService.DeleteManagedCapture(path);
            }
        }

        private void OnDestroy()
        {
            _draftGeneration++;
            _isSubmittingLocal = false;
            _isPicking = false;
            FeedbackNativeAttachmentPicker.CancelActivePendingPicks();

            if (_isSubscribedStatus)
            {
                FeedbackSubmissionService.StatusChanged -= OnSubmissionStatusChanged;
                _isSubscribedStatus = false;
            }

            ReleaseSelection();
            ReleaseAllPreviewTextures();
            // Do not delete temp files currently being packaged by an active background submission;
            // FeedbackSubmissionRunner's completion callback owns their cleanup once packaging ends.
            DeleteUnsubmittedOwnedTempFiles();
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
                    _removeButtons[i].interactable = !busy && !_isPicking;
            }
            if (_attachmentButton != null)
            {
                bool hasLiveAction = ResolveAttachmentPicker() != null ||
                                     (_configuration.EnableInGameScreenshot && FeedbackScreenshotService.CanCaptureScreen());
                _attachmentButton.interactable = !busy && !_isPicking && _attachments.Count < _configuration.AttachmentLimit && hasLiveAction;
            }
            UpdateSendState();
        }

        private void UpdateSendState()
        {
            if (_sendButton == null)
                return;

            bool canSend = !IsBusy &&
                           !_isPicking &&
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
    }
}
