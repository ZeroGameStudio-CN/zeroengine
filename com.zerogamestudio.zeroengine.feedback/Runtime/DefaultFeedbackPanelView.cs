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
        private readonly HashSet<string> _autoCapturedPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _inFlightSubmissionOwnedFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FeedbackScreenshotService.FeedbackPendingEncode> _pendingEncodes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TMP_Text> _attachmentCaptions = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _completedEncodeScratch = new();
        private readonly Dictionary<string, Texture2D> _previewCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _fileSizeCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Button> _removeButtons = new();
        private readonly FeedbackHistoryListController _historyList = new();

        private FeedbackCategory _selectedCategory = FeedbackCategory.Bug;
        private bool _showingHistory;
        private bool _isCapturing;
        private bool _isPicking;
        private bool _isSubmittingLocal;
        private bool _acceptedSubmission;
        private int _acceptedSubmitDraftRevision;
        private bool _autoCaptureTriggered;
        private bool _isAutoCaptureInFlight;
        private bool _waitingForPendingSnapshot;
        private bool _needsRevealOnEnable;
        private int _draftGeneration;
        private int _lastTabSwitchFrame = -1;
        private Rect _lastSafeArea;
        private Vector2 _lastParentSize;
        private FeedbackSubmissionResult? _lastLocalFailure;
        private FeedbackSubmissionResult? _lastSubmissionResult;
        private string _lastAcceptedSubmissionId;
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
        private FeedbackDraftState _pendingCommitDraft;
        private readonly List<FeedbackDraftAttachment> _pendingDiscardDraftEntries = new();
        private string _pendingDescriptionRestore;
        private string _pendingContactRestore;
        private bool _pendingDescriptionCaretEnd;
        private bool _pendingContactCaretEnd;

        public bool IsSubmitting => _isSubmittingLocal || (_controller != null && _controller.IsSubmitting);

        public bool IsPicking => _isPicking;

        private bool IsBusy => IsSubmitting || _isCapturing;

        public FeedbackCategory SelectedCategory => _selectedCategory;

        public bool IsShowingHistoryTab => _showingHistory;

        public int AttachmentCount => _attachments.Count;

        public bool HasBlurredBackdrop =>
            _backdropTexture != null && _backdropRoot != null && _backdropRoot.gameObject.activeSelf;

        internal bool IsWaitingForPendingSnapshot => _waitingForPendingSnapshot;

        internal bool HasAcceptedSubmission => _acceptedSubmission;

        internal int AcceptedSubmitDraftRevision => _acceptedSubmitDraftRevision;

        internal bool HasPendingAttachmentEncodes => _pendingEncodes.Count > 0;

        public bool IsCapturing => _isCapturing || _isAutoCaptureInFlight;

        public bool IsReadyToSubmit =>
            !IsBusy &&
            !_isPicking &&
            !_waitingForPendingSnapshot &&
            _pendingEncodes.Count == 0 &&
            _descriptionInput != null &&
            !string.IsNullOrWhiteSpace(_descriptionInput.text);

        public Button SendButton => _sendButton;

        public Button CancelButton => _cancelButton;

        public Button AttachmentButton => _attachmentButton;

        public Button CloseIconButton => _closeIconButton;

        public FeedbackSubmissionResult? LastSubmissionResult => _lastSubmissionResult;

        public string LastAcceptedSubmissionId => _lastAcceptedSubmissionId;

        public IReadOnlyList<string> GetAttachmentPathsSnapshot() => _attachments.ToArray();

        public bool TryTriggerSend()
        {
            if (IsBusy || _isPicking || _descriptionInput == null || string.IsNullOrWhiteSpace(_descriptionInput.text))
                return false;
            Submit();
            return true;
        }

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
            if (Application.isPlaying && (_controller == null || !_controller.IsSubmitting))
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
            _acceptedSubmission = false;
            _acceptedSubmitDraftRevision = 0;
            _isAutoCaptureInFlight = false;
            _needsRevealOnEnable = false;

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
            _waitingForPendingSnapshot = false;
            PlayEnterOrReveal();
        }

        private void PlayEnterOrReveal()
        {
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

        internal void BeginWaitingForPendingSnapshot()
        {
            _waitingForPendingSnapshot = true;
            _autoCaptureTriggered = true;
            _needsRevealOnEnable = false;
            var animator = GetComponent<FeedbackPanelAnimator>();
            animator?.CancelEnter();
            CanvasGroup cg = GetComponent<CanvasGroup>();
            if (cg != null)
                cg.alpha = 0f;
        }

        internal void CompleteWaitingForPendingSnapshot(
            FeedbackScreenshotService.FeedbackGpuSnapshot snapshot,
            bool allowFallbackCapture = true)
        {
            if (!_waitingForPendingSnapshot)
                return;
            _waitingForPendingSnapshot = false;

            if (!this || !gameObject || !allowFallbackCapture || FeedbackPanel.IsApplicationQuitting)
                return;

            if (!gameObject.activeInHierarchy)
            {
                _needsRevealOnEnable = true;
                return;
            }

            if (snapshot != null && snapshot.IsValid)
            {
                ApplyPreCapturedSnapshot(snapshot);
                if (!IsSelectionAlreadyInsidePanel())
                    FocusDescription();
                return;
            }

            ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
            if ((wantAutoAttach || wantBackdrop) && FeedbackScreenshotService.CanCaptureScreen())
            {
                StartCoroutine(AutoCaptureOnOpenRoutine());
                return;
            }

            PlayEnterOrReveal();
            if (!IsSelectionAlreadyInsidePanel())
                FocusDescription();
        }

        private void OnEnable()
        {
            if (Application.isPlaying && _needsRevealOnEnable)
                EnsureVisibleAfterReactivation();
        }

        private void OnDisable()
        {
            // Unity terminates MonoBehaviour coroutines on deactivation without executing C# finally blocks.
            if (_isAutoCaptureInFlight)
            {
                _isAutoCaptureInFlight = false;
                _needsRevealOnEnable = true;
            }
            if (_isCapturing)
            {
                _isCapturing = false;
                CanvasGroup cg = GetComponent<CanvasGroup>();
                if (cg != null && cg.alpha <= 0.001f)
                    cg.alpha = 1f;
                UpdateControlsInteractable();
            }
        }

        internal void EnsureVisibleAfterReactivation()
        {
            if (!this || !gameObject || !gameObject.activeInHierarchy || _waitingForPendingSnapshot || _isAutoCaptureInFlight || FeedbackPanel.IsApplicationQuitting)
                return;

            if (_needsRevealOnEnable)
            {
                _needsRevealOnEnable = false;
                FeedbackScreenshotService.FeedbackGpuSnapshot pendingSnapshot = FeedbackPanel.CurrentValidPendingSnapshot;
                if (pendingSnapshot != null)
                {
                    ApplyPreCapturedSnapshot(pendingSnapshot);
                    return;
                }

                ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
                if ((wantAutoAttach || wantBackdrop) && FeedbackScreenshotService.CanCaptureScreen())
                {
                    StartCoroutine(AutoCaptureOnOpenRoutine());
                    return;
                }
                PlayEnterOrReveal();
                return;
            }

            CanvasGroup cg = GetComponent<CanvasGroup>();
            var animator = GetComponent<FeedbackPanelAnimator>();
            if (cg != null && cg.alpha <= 0.001f && !_isCapturing && (animator == null || !animator.IsPlayingEnter))
                PlayEnterOrReveal();
        }

        internal void ApplyPreCapturedSnapshot(FeedbackScreenshotService.FeedbackGpuSnapshot snapshot)
        {
            _waitingForPendingSnapshot = false;
            if (snapshot == null || !snapshot.IsValid)
                return;

            ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
            if (wantAutoAttach || wantBackdrop)
            {
                FeedbackScreenshotService.FeedbackCapturedFrame frame = FeedbackScreenshotService.CaptureFromSnapshot(
                    snapshot,
                    captureAttachment: wantAutoAttach,
                    buildBlurredBackdrop: wantBackdrop,
                    blurStrength: _theme != null ? _theme.BackdropBlurStrength : 0.42f,
                    desaturate: _theme != null ? _theme.BackdropDesaturation : 0.62f);
                if (frame != null)
                {
                    if (frame.BlurredBackdrop != null)
                        ApplyBackdropTexture(frame.BlurredBackdrop);
                    if (wantAutoAttach && !string.IsNullOrEmpty(frame.FilePath))
                        AttachCapturedFrame(frame, isAutoCaptureOnOpen: true);
                    else if (frame.PreviewTexture != null)
                        FeedbackScreenshotService.DestroyTextureSafe(frame.PreviewTexture);
                }
            }

            SuppressAutoCaptureOnStart();
        }

        internal void RestoreDraft(FeedbackDraftState draft, bool deferOwnershipCommit = false)
        {
            if (draft == null)
                return;

            _pendingCommitDraft = deferOwnershipCommit ? draft : null;
            _pendingDiscardDraftEntries.Clear();

            RestoreInputText(_descriptionInput, draft.Description ?? string.Empty, ref _pendingDescriptionRestore, ref _pendingDescriptionCaretEnd);
            RestoreInputText(_contactInput, draft.Contact ?? string.Empty, ref _pendingContactRestore, ref _pendingContactCaretEnd);

            _selectedCategory = draft.Category;
            UpdateCategoryVisuals();

            for (int i = 0; i < draft.Attachments.Count; i++)
            {
                FeedbackDraftAttachment entry = draft.Attachments[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.Path))
                    continue;

                bool encodePending = entry.PendingEncode != null && !entry.PendingEncode.IsCancelled;
                if (encodePending && entry.PendingEncode.NeedsMainThreadFallback)
                    entry.PendingEncode.CompleteMainThreadFallbackIfNeeded();

                bool encodeStillRunning = encodePending && !entry.PendingEncode.IsCompleted;
                bool fileReady = !encodeStillRunning &&
                                 (!encodePending || entry.PendingEncode.Succeeded) &&
                                 System.IO.File.Exists(entry.Path);
                bool canKeep = (encodeStillRunning || fileReady) &&
                               _attachments.Count < _configuration.AttachmentLimit &&
                               !_attachments.Contains(entry.Path, StringComparer.OrdinalIgnoreCase);
                if (!canKeep)
                {
                    if (deferOwnershipCommit)
                    {
                        _pendingDiscardDraftEntries.Add(entry);
                    }
                    else
                    {
                        DisposeDraftAttachmentEntry(entry);
                    }
                    continue;
                }

                _attachments.Add(entry.Path);
                if (entry.OwnedByDraft)
                {
                    _ownedTempFiles.Add(entry.Path);
                    if (!deferOwnershipCommit)
                        entry.OwnedByDraft = false;
                }
                if (entry.IsInGameScreenshot)
                    _inGameCapturedPaths.Add(entry.Path);
                if (entry.IsAutoCapturedOnOpen)
                    _autoCapturedPaths.Add(entry.Path);

                if (encodeStillRunning)
                {
                    _pendingEncodes[entry.Path] = entry.PendingEncode;
                    if (!deferOwnershipCommit)
                        entry.PendingEncode = null;
                }
                else if (encodePending && entry.PendingEncode.ByteSize > 0)
                    _fileSizeCache[entry.Path] = entry.PendingEncode.ByteSize;

                if (entry.PreviewTexture != null)
                {
                    if (_previewCache.TryGetValue(entry.Path, out Texture2D existing) &&
                        existing != null &&
                        !ReferenceEquals(existing, entry.PreviewTexture))
                        FeedbackScreenshotService.DestroyTextureSafe(existing);
                    _previewCache[entry.Path] = entry.PreviewTexture;
                    if (!deferOwnershipCommit)
                        entry.PreviewTexture = null;
                }
            }

            if (!deferOwnershipCommit)
                draft.Attachments.Clear();

            UpdateDescriptionCounter();
            RebuildAttachmentPreviews();
            UpdateControlsInteractable();

            ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
            if (!wantAutoAttach && !wantBackdrop && !_waitingForPendingSnapshot)
                PlayEnterOrReveal();
        }

        internal void CommitRestoredDraft(FeedbackDraftState draft)
        {
            if (draft == null || !ReferenceEquals(_pendingCommitDraft, draft))
                return;

            // Snapshot discarded entries BEFORE clearing kept-entry ownership so discarded entries
            // retain OwnedByDraft/PendingEncode/PreviewTexture for DisposeDraftAttachmentEntry.
            _pendingCommitDraft = null;
            List<FeedbackDraftAttachment> discarded = _pendingDiscardDraftEntries.Count > 0
                ? new List<FeedbackDraftAttachment>(_pendingDiscardDraftEntries)
                : null;
            _pendingDiscardDraftEntries.Clear();

            for (int i = 0; i < draft.Attachments.Count; i++)
            {
                FeedbackDraftAttachment entry = draft.Attachments[i];
                if (entry == null || (discarded != null && discarded.Contains(entry)))
                    continue;
                entry.OwnedByDraft = false;
                entry.PendingEncode = null;
                entry.PreviewTexture = null;
            }
            draft.Attachments.Clear();

            if (discarded == null)
                return;

            for (int i = 0; i < discarded.Count; i++)
            {
                try { DisposeDraftAttachmentEntry(discarded[i]); }
                catch (Exception ex)
                {
                    try { Debug.LogException(ex); }
                    catch { /* Isolate throwing custom ILogHandler from post-commit cleanup. */ }
                }
            }
        }

        internal void RollbackRestoredDraft(FeedbackDraftState draft)
        {
            if (draft == null || !ReferenceEquals(_pendingCommitDraft, draft))
                return;

            _pendingCommitDraft = null;
            _pendingDiscardDraftEntries.Clear();
            for (int i = 0; i < draft.Attachments.Count; i++)
            {
                FeedbackDraftAttachment entry = draft.Attachments[i];
                if (entry == null || string.IsNullOrEmpty(entry.Path))
                    continue;
                if (entry.OwnedByDraft)
                    _ownedTempFiles.Remove(entry.Path);
                if (entry.PendingEncode != null &&
                    _pendingEncodes.TryGetValue(entry.Path, out var currentEncode) &&
                    ReferenceEquals(currentEncode, entry.PendingEncode))
                    _pendingEncodes.Remove(entry.Path);
                if (entry.PreviewTexture != null &&
                    _previewCache.TryGetValue(entry.Path, out var currentPreview) &&
                    ReferenceEquals(currentPreview, entry.PreviewTexture))
                    _previewCache.Remove(entry.Path);
            }
        }

        private static void DisposeDraftAttachmentEntry(FeedbackDraftAttachment entry)
        {
            if (entry == null)
                return;
            if (entry.OwnedByDraft)
            {
                entry.PendingEncode?.CancelAndCleanup();
                if (!string.IsNullOrEmpty(entry.Path))
                {
                    FeedbackScreenshotService.UnregisterActiveManagedFile(entry.Path);
                    FeedbackScreenshotService.DeleteManagedCapture(entry.Path);
                }
                entry.OwnedByDraft = false;
            }
            if (entry.PreviewTexture != null)
            {
                FeedbackScreenshotService.DestroyTextureSafe(entry.PreviewTexture);
                entry.PreviewTexture = null;
            }
            entry.PendingEncode = null;
        }

        internal FeedbackDraftState ExtractDraftForPreservation()
        {
            string description = _pendingDescriptionRestore ?? (_descriptionInput != null ? _descriptionInput.text : string.Empty);
            string contact = _pendingContactRestore ?? (_contactInput != null ? _contactInput.text : string.Empty);
            bool hasText = !string.IsNullOrWhiteSpace(description) || !string.IsNullOrWhiteSpace(contact);
            bool hasCategoryEdit = _configuration != null &&
                                   _configuration.ShowCategorySelector &&
                                   _selectedCategory != FeedbackCategory.Bug;
            bool hasManualAttachment = false;
            for (int i = 0; i < _attachments.Count; i++)
            {
                if (!_autoCapturedPaths.Contains(_attachments[i]))
                {
                    hasManualAttachment = true;
                    break;
                }
            }

            if (!hasText && !hasCategoryEdit && !hasManualAttachment)
                return null;

            var draft = new FeedbackDraftState
            {
                Description = description ?? string.Empty,
                Contact = contact ?? string.Empty,
                Category = _selectedCategory,
                HasCategoryEdit = hasCategoryEdit
            };

            for (int i = 0; i < _attachments.Count; i++)
            {
                string path = _attachments[i];
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                bool owned = _ownedTempFiles.Remove(path);
                bool inGame = _inGameCapturedPaths.Contains(path);
                bool autoCaptured = _autoCapturedPaths.Contains(path);

                _pendingEncodes.TryGetValue(path, out FeedbackScreenshotService.FeedbackPendingEncode pending);
                if (pending != null)
                    _pendingEncodes.Remove(path);

                Texture2D transferredPreview = null;
                if (pending != null && !pending.IsCompleted && _previewCache.TryGetValue(path, out Texture2D cached))
                {
                    transferredPreview = cached;
                    _previewCache.Remove(path);
                }

                draft.Attachments.Add(new FeedbackDraftAttachment
                {
                    Path = path,
                    OwnedByDraft = owned,
                    IsInGameScreenshot = inGame,
                    IsAutoCapturedOnOpen = autoCaptured,
                    PendingEncode = pending,
                    PreviewTexture = transferredPreview
                });
            }

            return draft;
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

            if (_waitingForPendingSnapshot || _isAutoCaptureInFlight)
                return;

            ResolveOpenCaptureNeeds(_configuration, _attachments.Count, out bool wantAutoAttach, out bool wantBackdrop);
            if (!_autoCaptureTriggered &&
                (wantAutoAttach || wantBackdrop) &&
                FeedbackScreenshotService.CanCaptureScreen())
            {
                _autoCaptureTriggered = true;
                StartCoroutine(AutoCaptureOnOpenRoutine());
                return;
            }

            CanvasGroup cg = GetComponent<CanvasGroup>();
            var animator = GetComponent<FeedbackPanelAnimator>();
            if (cg != null && cg.alpha <= 0.001f && (animator == null || !animator.IsPlayingEnter))
                PlayEnterOrReveal();

            FocusDescription();
        }

        private IEnumerator AutoCaptureOnOpenRoutine()
        {
            _isAutoCaptureInFlight = true;
            try
            {
                yield return CaptureScreenshotRoutine(isSilentAutoCapture: true);
            }
            finally
            {
                _isAutoCaptureInFlight = false;
            }

            if (!this || !gameObject)
                yield break;

            PlayEnterOrReveal();

            if (!IsSelectionAlreadyInsidePanel())
                FocusDescription();
        }

        private void Update()
        {
            if (!Application.isPlaying)
                return;

            PollPendingEncodes();
            FeedbackShortcutInput.TrackImeComposition();
            TryFlushPendingInputRestores();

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

            // Ensure focused inputs finish OnDeselect (committing any pending IME composition) even when
            // no EventSystem selection pointed at them (e.g. headless/programmatic focus).
            CommitFocusedInput(_descriptionInput);
            CommitFocusedInput(_contactInput);
        }

        private void CommitFocusedInput(TMP_InputField input)
        {
            if (input == null || !input.isFocused)
                return;
            input.OnDeselect(_eventSystem != null ? new BaseEventData(_eventSystem) : null);
        }

        private void CloseOwnedOrGlobal()
        {
            if (_session != null)
                FeedbackPanel.CloseSession(_session, force: false);
            else
                FeedbackPanel.Close();
        }

        private static bool HasActiveImeComposition()
        {
            BaseInput input = EventSystem.current != null && EventSystem.current.currentInputModule != null
                ? EventSystem.current.currentInputModule.input
                : null;
            string composition = input != null ? input.compositionString : Input.compositionString;
            return !string.IsNullOrEmpty(composition);
        }

        private static bool IsInputReadyForCaretPosition(TMP_InputField input)
        {
            if (input == null || !input.isActiveAndEnabled)
                return false;
            TMP_Text textComponent = input.textComponent;
            return textComponent != null && textComponent.font != null && textComponent.textInfo != null;
        }

        private static void RestoreInputText(
            TMP_InputField input,
            string value,
            ref string pendingText,
            ref bool pendingCaretEnd)
        {
            pendingText = null;
            pendingCaretEnd = false;
            if (input == null)
                return;

            string safe = value ?? string.Empty;
            if (HasActiveImeComposition())
            {
                // Defer text & caret restoration until IME composition ends so TMP_InputField.UpdateLabel()
                // cannot call Delete() against a stale selection while composing.
                pendingText = safe;
                pendingCaretEnd = true;
                return;
            }

            input.SetTextWithoutNotify(safe);
            if (IsInputReadyForCaretPosition(input))
            {
                input.ForceLabelUpdate();
                input.stringPosition = safe.Length;
            }
            else
            {
                pendingCaretEnd = true;
            }
        }

        private void TryFlushPendingInputRestores()
        {
            if (HasActiveImeComposition())
                return;

            bool descriptionChanged = TryFlushPendingInputRestore(
                _descriptionInput, ref _pendingDescriptionRestore, ref _pendingDescriptionCaretEnd);
            TryFlushPendingInputRestore(
                _contactInput, ref _pendingContactRestore, ref _pendingContactCaretEnd);

            if (descriptionChanged)
            {
                UpdateDescriptionCounter();
                UpdateSendState();
            }
        }

        private static bool TryFlushPendingInputRestore(
            TMP_InputField input,
            ref string pendingText,
            ref bool pendingCaretEnd)
        {
            if (pendingText == null && !pendingCaretEnd)
                return false;
            if (input == null)
            {
                pendingText = null;
                pendingCaretEnd = false;
                return false;
            }

            bool appliedText = false;
            if (pendingText != null)
            {
                string safe = pendingText;
                pendingText = null;
                input.SetTextWithoutNotify(safe);
                appliedText = true;
            }

            if (pendingCaretEnd && IsInputReadyForCaretPosition(input))
            {
                pendingCaretEnd = false;
                input.ForceLabelUpdate();
                input.stringPosition = input.text != null ? input.text.Length : 0;
            }

            return appliedText;
        }

        private static void SetInputTextSafely(TMP_InputField input, string value)
        {
            string pendingText = null;
            bool pendingCaretEnd = false;
            RestoreInputText(input, value, ref pendingText, ref pendingCaretEnd);
        }

        private static void CollapseSelection(TMP_InputField input)
        {
            if (input == null || HasActiveImeComposition())
                return;
            TMP_Text textComponent = input.textComponent;
            if (textComponent == null || textComponent.font == null || textComponent.textInfo == null)
                return;
            int max = input.text != null ? input.text.Length : 0;
            int clamped = Mathf.Clamp(input.stringPosition, 0, max);
            if (input.selectionStringAnchorPosition != input.selectionStringFocusPosition ||
                input.stringPosition != clamped)
            {
                input.stringPosition = clamped;
            }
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
                _contactInput.onValueChanged.RemoveListener(HandleContactChanged);
                _contactInput.onValueChanged.AddListener(HandleContactChanged);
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
            _pendingDescriptionRestore = null;
            _pendingDescriptionCaretEnd = false;
            UpdateDescriptionCounter();
            UpdateSendState();
        }

        private void HandleContactChanged(string _)
        {
            _pendingContactRestore = null;
            _pendingContactCaretEnd = false;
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

            FeedbackScreenshotService.FeedbackPendingEncode[] pendingEncodesSnapshot = _pendingEncodes.Count > 0
                ? _pendingEncodes.Values.ToArray()
                : Array.Empty<FeedbackScreenshotService.FeedbackPendingEncode>();
            int submitDraftRevision = FeedbackPanel.DraftRevision;

            FeedbackUiConfiguration capturedConfig = _configuration;
            FeedbackSubmissionController activeController =
                _controller != null && ReferenceEquals(_controller.Configuration, capturedConfig)
                    ? _controller
                    : new FeedbackSubmissionController(capturedConfig);
            _controller = activeController;

            FeedbackSubmissionRunner.Run(activeController, formData, result =>
            {
                bool viewAlive = this != null && gameObject != null;
                if (viewAlive)
                {
                    _lastSubmissionResult = result;
                    if (result.AcceptedLocally && !string.IsNullOrEmpty(result.SubmissionId))
                        _lastAcceptedSubmissionId = result.SubmissionId;
                    for (int i = 0; i < ownedFilesSnapshot.Length; i++)
                        _inFlightSubmissionOwnedFiles.Remove(ownedFilesSnapshot[i]);
                }

                FeedbackPanel.NotifyLocalSubmissionCompleted(result);

                if (result.AcceptedLocally)
                {
                    // Analytics has zipped attachments before returning local acceptance; remove temp captures.
                    if (viewAlive)
                    {
                        _acceptedSubmission = true;
                        _acceptedSubmitDraftRevision = submitDraftRevision;
                        FeedbackPanel.ClearDraftIfRevisionMatches(submitDraftRevision);
                        DeleteAllOwnedTempFiles();
                        _isSubmittingLocal = false;
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitSuccess);
                        FeedbackPanel.CloseAfterAccepted(this);
                    }
                    else
                    {
                        FeedbackPanel.ClearDraftIfRevisionMatches(submitDraftRevision);
                        ReleaseAndDeleteFiles(ownedFilesSnapshot, pendingEncodesSnapshot);
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitSuccess);
                    }
                }
                else
                {
                    if (viewAlive)
                    {
                        _lastLocalFailure = result;
                        _isSubmittingLocal = false;
                        if (_controller != null && !_controller.IsSubmitting && !ReferenceEquals(_controller.Configuration, _configuration))
                            _controller = new FeedbackSubmissionController(_configuration);
                        PollPendingEncodes();
                        PruneMissingSubmittedAttachments(pendingEncodesSnapshot);
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitError);
                        UpdateControlsInteractable();
                        UpdateHistoryTabTitle();
                    }
                    else
                    {
                        ReleaseAndDeleteFiles(ownedFilesSnapshot, pendingEncodesSnapshot);
                        FeedbackPanel.SafeInvokeSound(capturedConfig, FeedbackSoundEvent.SubmitError);
                    }
                }
            }, pendingEncodesSnapshot);
        }

        private static void ReleaseAndDeleteFiles(
            string[] paths,
            FeedbackScreenshotService.FeedbackPendingEncode[] pendingEncodes = null)
        {
            if (pendingEncodes != null)
            {
                for (int i = 0; i < pendingEncodes.Length; i++)
                    pendingEncodes[i]?.CancelAndCleanup();
            }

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

            if (_pendingCommitDraft != null)
                RollbackRestoredDraft(_pendingCommitDraft);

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
