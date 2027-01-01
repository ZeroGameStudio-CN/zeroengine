using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZGS.Analytics;
using Object = UnityEngine.Object;

namespace ZeroEngine.Feedback
{
    internal sealed class FeedbackDraftAttachment
    {
        internal string Path;
        internal bool OwnedByDraft;
        internal bool IsInGameScreenshot;
        internal bool IsAutoCapturedOnOpen;
        internal FeedbackScreenshotService.FeedbackPendingEncode PendingEncode;
        internal Texture2D PreviewTexture;
    }

    internal sealed class FeedbackDraftState
    {
        internal string Description;
        internal string Contact;
        internal FeedbackCategory Category;
        internal bool HasCategoryEdit;
        internal readonly List<FeedbackDraftAttachment> Attachments = new();

        internal bool HasContent =>
            !string.IsNullOrWhiteSpace(Description) ||
            !string.IsNullOrWhiteSpace(Contact) ||
            HasCategoryEdit ||
            Attachments.Count > 0;

        internal void DisposeOwnedResources()
        {
            for (int i = 0; i < Attachments.Count; i++)
            {
                FeedbackDraftAttachment entry = Attachments[i];
                if (entry == null)
                    continue;

                if (entry.OwnedByDraft)
                {
                    entry.PendingEncode?.CancelAndCleanup();
                    if (!string.IsNullOrEmpty(entry.Path))
                    {
                        FeedbackScreenshotService.UnregisterActiveManagedFile(entry.Path);
                        FeedbackScreenshotService.DeleteManagedCapture(entry.Path);
                    }
                }

                if (entry.PreviewTexture != null)
                {
                    FeedbackScreenshotService.DestroyTextureSafe(entry.PreviewTexture);
                    entry.PreviewTexture = null;
                }
            }

            Attachments.Clear();
        }
    }

    public static class FeedbackPanel
    {
        private static FeedbackUiConfiguration _configuration = new FeedbackUiConfiguration();
        private static FeedbackPanelSession _activeSession;
        private static GameObject _detailsCanvas;
        private static FeedbackSubmissionHistoryView _details;
        private static CaptureHost _captureHost;
        private static CaptureHost _snapshotHost;
        private static FeedbackScreenshotService.FeedbackGpuSnapshot _pendingSnapshot;
        private static FeedbackDraftState _savedDraft;
        private static int _draftRevision;
        private static bool _isCapturingBeforeOpen;
        private static bool _isCapturingPendingSnapshot;
        private static bool _isOpening;
        private static int _openGeneration;
        private static int _pendingSnapshotGeneration;
        private static bool _quittingHooked;
        private static bool _isQuitting;

        internal static FeedbackUiConfiguration CurrentConfiguration => _configuration;

        internal static bool IsApplicationQuitting => _isQuitting;

        public static FeedbackPanelSession ActiveSession => _activeSession;

        public static DefaultFeedbackPanelView ActiveView => _activeSession?.View;

        public static bool IsOpen => _activeSession != null && _activeSession.IsOpen;

        public static bool HasPendingSnapshot => _pendingSnapshot != null && _pendingSnapshot.IsValid;

        public static bool HasDraft => _savedDraft != null && _savedDraft.HasContent;

        internal static int DraftRevision => _draftRevision;

        internal static bool HasOpenDetails => _details != null && _details.gameObject.activeInHierarchy;

        /// <summary>
        /// Fired whenever a UI feedback form submission completes local packaging &amp; queueing
        /// (or fails locally), exposing the exact submission ID without requiring reflection.
        /// </summary>
        public static event Action<FeedbackSubmissionResult> LocalSubmissionCompleted;

        internal static void NotifyLocalSubmissionCompleted(FeedbackSubmissionResult result)
        {
            Action<FeedbackSubmissionResult> handlers = LocalSubmissionCompleted;
            if (handlers == null) return;
            foreach (Action<FeedbackSubmissionResult> handler in handlers.GetInvocationList())
            {
                try { handler(result); }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] LocalSubmissionCompleted threw {ex.GetType().Name}");
                }
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            if (_quittingHooked)
            {
                Application.quitting -= HandleApplicationQuitting;
                _quittingHooked = false;
            }
            DisposePendingSnapshotObject();
            _savedDraft?.DisposeOwnedResources();
            _savedDraft = null;
            _draftRevision = 0;
            _configuration = new FeedbackUiConfiguration();
            _activeSession = null;
            _detailsCanvas = null;
            _details = null;
            DestroyCaptureHost();
            DestroySnapshotHost();
            _isCapturingBeforeOpen = false;
            _isCapturingPendingSnapshot = false;
            _isOpening = false;
            _openGeneration = 0;
            _pendingSnapshotGeneration = 0;
            _isQuitting = false;
            LocalSubmissionCompleted = null;
        }

        private static void EnsureQuittingHook()
        {
            if (_quittingHooked)
                return;
            _quittingHooked = true;
            Application.quitting += HandleApplicationQuitting;
        }

        private static void HandleApplicationQuitting()
        {
            _isQuitting = true;
            ClearPendingSnapshotInternal(allowFallbackCapture: false);
            ClearDraft();
        }

        /// <summary>
        /// Captures the current rendered screen into a temporary GPU RenderTexture at the end of the
        /// current frame without CPU readback, JPEG encoding, or disk I/O. Host projects can call this
        /// right before a pause menu becomes visible so opening the feedback modal later reuses the
        /// clean gameplay frame with zero flicker and releases it via <see cref="ClearPendingSnapshot"/>.
        /// </summary>
        public static void CapturePendingSnapshot(Action onCaptured = null)
        {
            EnsureQuittingHook();
            if (!FeedbackScreenshotService.CanCaptureScreen())
            {
                ClearPendingSnapshot();
                SafeInvokeLifecycle(onCaptured, nameof(CapturePendingSnapshot));
                return;
            }

            int generation = ++_pendingSnapshotGeneration;
            DisposePendingSnapshotObject();
            _isCapturingPendingSnapshot = true;

            if (_snapshotHost == null)
            {
                var hostGo = new GameObject("ZeroEngine Feedback Snapshot Host")
                {
                    hideFlags = Application.isPlaying
                        ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                        : HideFlags.HideAndDontSave
                };
                if (Application.isPlaying)
                    Object.DontDestroyOnLoad(hostGo);
                _snapshotHost = hostGo.AddComponent<CaptureHost>();
            }
            else
            {
                _snapshotHost.StopAllCoroutines();
            }

            _snapshotHost.StartCoroutine(CapturePendingSnapshotRoutine(generation, onCaptured));
        }

        /// <summary>
        /// Cancels any in-flight pending snapshot capture and releases the cached GPU RenderTexture.
        /// </summary>
        public static void ClearPendingSnapshot()
        {
            ClearPendingSnapshotInternal(allowFallbackCapture: !_isQuitting);
        }

        private static void ClearPendingSnapshotInternal(bool allowFallbackCapture)
        {
            _pendingSnapshotGeneration++;
            _isCapturingPendingSnapshot = false;
            DestroySnapshotHost();
            DisposePendingSnapshotObject();

            if (_activeSession?.View != null && _activeSession.View.IsWaitingForPendingSnapshot)
                _activeSession.View.CompleteWaitingForPendingSnapshot(null, allowFallbackCapture);
        }

        /// <summary>
        /// Discards any preserved form draft and deletes managed temp files owned solely by that draft.
        /// </summary>
        public static void ClearDraft()
        {
            _draftRevision++;
            if (_savedDraft != null)
            {
                _savedDraft.DisposeOwnedResources();
                _savedDraft = null;
            }
        }

        internal static void ClearDraftIfRevisionMatches(int expectedRevision)
        {
            if (_draftRevision == expectedRevision)
                ClearDraft();
        }

        private static IEnumerator CapturePendingSnapshotRoutine(int generation, Action onCaptured)
        {
            yield return new WaitForEndOfFrame();

            if (generation != _pendingSnapshotGeneration)
                yield break;

            FeedbackScreenshotService.FeedbackGpuSnapshot snapshot = FeedbackScreenshotService.CaptureScreenToGpuSnapshot();
            if (generation != _pendingSnapshotGeneration)
            {
                snapshot?.Dispose();
                yield break;
            }

            _pendingSnapshot = snapshot;
            _isCapturingPendingSnapshot = false;
            DestroySnapshotHost();

            SafeInvokeLifecycle(onCaptured, nameof(CapturePendingSnapshot));

            if (generation != _pendingSnapshotGeneration || _isQuitting)
                yield break;

            if (_activeSession?.View != null && _activeSession.View.IsWaitingForPendingSnapshot)
                _activeSession.View.CompleteWaitingForPendingSnapshot(_pendingSnapshot, allowFallbackCapture: true);
        }

        public static void Configure(FeedbackUiConfiguration configuration)
        {
            _configuration = configuration ?? new FeedbackUiConfiguration();
            FeedbackStatusCoordinator.Configure(_configuration);
        }

        public static void MarkEscapeConsumedThisFrame()
        {
            FeedbackShortcutInput.MarkConsumedThisFrame();
        }

        public static void Open()
        {
            OpenSession();
        }

        public static FeedbackPanelSession OpenSession()
        {
            if (_isOpening || _isCapturingBeforeOpen)
                return _activeSession;

            if (_activeSession != null && _activeSession.View != null)
            {
                ReactivateExistingSession(_activeSession, initialAttachmentPath: null, initialAttachmentOwned: false);
                return _activeSession;
            }

            _openGeneration++;
            return OpenInternal(initialAttachmentPath: null, initialAttachmentOwned: false, skipAutoCapture: false);
        }

        /// <summary>
        /// Captures a clean screenshot of the current game frame before displaying the feedback panel,
        /// then opens the panel with that screenshot automatically attached and previewed.
        /// </summary>
        public static void CaptureAndOpen()
        {
            if (_isOpening)
                return;

            if (_activeSession != null && _activeSession.View != null)
            {
                ReactivateExistingSession(_activeSession, initialAttachmentPath: null, initialAttachmentOwned: false);
                return;
            }

            if (!_configuration.EnableInGameScreenshot || !FeedbackScreenshotService.CanCaptureScreen())
            {
                _openGeneration++;
                OpenInternal(initialAttachmentPath: null, initialAttachmentOwned: false, skipAutoCapture: true);
                return;
            }

            if (_isCapturingBeforeOpen)
                return;

            int generation = ++_openGeneration;
            _isCapturingBeforeOpen = true;
            if (_captureHost == null)
            {
                var hostGo = new GameObject("ZeroEngine Feedback Capture Host")
                {
                    hideFlags = Application.isPlaying
                        ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                        : HideFlags.HideAndDontSave
                };
                if (Application.isPlaying)
                    Object.DontDestroyOnLoad(hostGo);
                _captureHost = hostGo.AddComponent<CaptureHost>();
            }

            _captureHost.StartCoroutine(CaptureThenOpenRoutine(generation));
        }

        private static IEnumerator CaptureThenOpenRoutine(int generation)
        {
            string capturedPath = null;
            yield return FeedbackScreenshotService.CaptureToTempFile(
                canvasesToHide: null,
                onCompleted: path => capturedPath = path);

            if (generation != _openGeneration)
            {
                if (!string.IsNullOrEmpty(capturedPath))
                    FeedbackScreenshotService.DeleteManagedCapture(capturedPath);
                yield break;
            }

            _isCapturingBeforeOpen = false;
            DestroyCaptureHost();

            if (!string.IsNullOrEmpty(capturedPath))
            {
                SafeInvokeSound(_configuration, FeedbackSoundEvent.Capture);
                if (generation != _openGeneration || _isQuitting)
                {
                    FeedbackScreenshotService.DeleteManagedCapture(capturedPath);
                    yield break;
                }
            }

            OpenInternal(capturedPath, initialAttachmentOwned: !string.IsNullOrEmpty(capturedPath), skipAutoCapture: true);
        }

        internal static FeedbackScreenshotService.FeedbackGpuSnapshot CurrentValidPendingSnapshot =>
            _pendingSnapshot != null && _pendingSnapshot.IsValid ? _pendingSnapshot : null;

        private static void ReactivateExistingSession(
            FeedbackPanelSession session,
            string initialAttachmentPath,
            bool initialAttachmentOwned)
        {
            bool wasInactive = !session.View.gameObject.activeInHierarchy;
            if (wasInactive)
            {
                // Rebind BEFORE SetActive(true) so synchronous OnEnable() evaluates reactivation
                // capture/snapshot against the latest configuration instead of a stale prior one.
                session.Configuration = _configuration;
                session.View.RebindConfiguration(_configuration);
            }

            session.View.gameObject.SetActive(true);
            if (!string.IsNullOrEmpty(initialAttachmentPath))
            {
                bool shouldAttach = !initialAttachmentOwned || session.View.AttachmentCount == 0;
                if (!shouldAttach ||
                    !session.View.TryAddAttachment(
                        initialAttachmentPath,
                        initialAttachmentOwned,
                        isInGameScreenshot: initialAttachmentOwned,
                        isAutoCaptureOnOpen: initialAttachmentOwned))
                {
                    if (initialAttachmentOwned)
                        FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                }
            }
            if (wasInactive)
            {
                session.View.EnsureVisibleAfterReactivation();
                SafeInvokeLifecycle(session.Configuration?.OnOpened, nameof(FeedbackUiConfiguration.OnOpened));
            }
            session.View.FocusDescription();
        }

        private static FeedbackPanelSession OpenInternal(
            string initialAttachmentPath,
            bool initialAttachmentOwned,
            bool skipAutoCapture)
        {
            if (_isOpening)
            {
                if (initialAttachmentOwned && !string.IsNullOrEmpty(initialAttachmentPath))
                    FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                return _activeSession;
            }

            if (_activeSession != null && _activeSession.View != null)
            {
                ReactivateExistingSession(_activeSession, initialAttachmentPath, initialAttachmentOwned);
                return _activeSession;
            }

            _isOpening = true;
            GameObject createdCanvas = null;
            DefaultFeedbackPanelView createdView = null;
            FeedbackDraftState draftToRestore = null;
            FeedbackPanelSession createdSession = null;
            try
            {
                EnsureQuittingHook();
                FeedbackUiConfiguration config = _configuration;
                FeedbackStatusCoordinator.Configure(config);
                if (EventSystem.current == null)
                {
                    Debug.LogWarning(
                        "[ZeroEngine.Feedback] No EventSystem found. Add one using the input module selected by the project.");
                }

                RectTransform parent = config.Parent;
                if (parent == null)
                {
                    createdCanvas = new GameObject(
                        "ZeroEngine Feedback Canvas",
                        typeof(RectTransform),
                        typeof(Canvas),
                        typeof(CanvasScaler),
                        typeof(GraphicRaycaster));
                    if (Application.isPlaying)
                        Object.DontDestroyOnLoad(createdCanvas);

                    var canvas = createdCanvas.GetComponent<Canvas>();
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.sortingOrder = 32000;

                    var scaler = createdCanvas.GetComponent<CanvasScaler>();
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    scaler.referenceResolution = new Vector2(1920f, 1080f);
                    scaler.matchWidthOrHeight = 0.5f;
                    parent = createdCanvas.GetComponent<RectTransform>();
                }

                if (config.PanelPrefab == null)
                {
                    createdView = DefaultFeedbackPanelView.Create(parent, config);
                }
                else
                {
                    createdView = Object.Instantiate(config.PanelPrefab, parent, false);
                    createdView.Initialize(config);
                }

                bool restoredDraftHasAttachments = false;
                if (config.PreserveDraftOnClose && _savedDraft != null)
                {
                    draftToRestore = _savedDraft;
                    createdView.RestoreDraft(draftToRestore, deferOwnershipCommit: true);
                    restoredDraftHasAttachments = createdView.AttachmentCount > 0;
                }

                if (skipAutoCapture)
                    createdView.SuppressAutoCaptureOnStart();

                if (!string.IsNullOrEmpty(initialAttachmentPath))
                {
                    if (config.BackdropMode == FeedbackBackdropMode.BlurredScreen)
                        createdView.TryApplyBlurredBackdropFromFile(initialAttachmentPath);

                    bool shouldAttachInitial = !initialAttachmentOwned || !restoredDraftHasAttachments;
                    if (!shouldAttachInitial ||
                        !createdView.TryAddAttachment(
                            initialAttachmentPath,
                            initialAttachmentOwned,
                            isInGameScreenshot: initialAttachmentOwned,
                            isAutoCaptureOnOpen: initialAttachmentOwned))
                    {
                        if (initialAttachmentOwned)
                            FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                    }
                }
                else if (!skipAutoCapture && Application.isPlaying)
                {
                    if (_pendingSnapshot != null && _pendingSnapshot.IsValid)
                    {
                        createdView.ApplyPreCapturedSnapshot(_pendingSnapshot);
                    }
                    else if (_isCapturingPendingSnapshot)
                    {
                        createdView.BeginWaitingForPendingSnapshot();
                    }
                }

                createdSession = new FeedbackPanelSession(createdView, createdCanvas, config)
                {
                    NotifiedOpen = true
                };
                createdView.BindSession(createdSession);

                // Commit restored draft ownership atomically before publishing the live session.
                // CommitRestoredDraft updates in-memory ownership first and isolates discarded-entry I/O errors.
                if (draftToRestore != null)
                {
                    createdView.CommitRestoredDraft(draftToRestore);
                    if (ReferenceEquals(_savedDraft, draftToRestore))
                    {
                        _savedDraft = null;
                        _draftRevision++;
                    }
                    draftToRestore = null;
                }

                _activeSession = createdSession;
                createdCanvas = null;
                createdView = null;

                SafeInvokeSound(config, FeedbackSoundEvent.Open);
                SafeInvokeLifecycle(config.OnOpened, nameof(config.OnOpened));
                return createdSession;
            }
            catch
            {
                if (createdSession != null && ReferenceEquals(_activeSession, createdSession))
                {
                    _activeSession = null;
                    createdSession.Closed = true;
                    createdSession.View = null;
                    createdSession.OwnedCanvas = null;
                }
                if (draftToRestore != null && createdView != null)
                    createdView.RollbackRestoredDraft(draftToRestore);
                if (initialAttachmentOwned && !string.IsNullOrEmpty(initialAttachmentPath))
                    FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                if (createdView != null)
                    DestroyObjectSafe(createdView.gameObject);
                if (createdCanvas != null)
                    DestroyObjectSafe(createdCanvas);
                throw;
            }
            finally
            {
                _isOpening = false;
            }
        }

        public static FeedbackSubmissionHistoryView OpenSubmissionDetails(FeedbackSubmissionResult? localFailure = null)
        {
            CloseSubmissionDetails();
            GameObject createdCanvas = null;
            FeedbackSubmissionHistoryView created = null;
            try
            {
                RectTransform parent = _configuration.Parent;
                if (parent == null)
                {
                    createdCanvas = new GameObject("Feedback Details Canvas", typeof(RectTransform),
                        typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                    if (Application.isPlaying)
                        Object.DontDestroyOnLoad(createdCanvas);
                    var canvas = createdCanvas.GetComponent<Canvas>();
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.sortingOrder = 32001;
                    var scaler = createdCanvas.GetComponent<CanvasScaler>();
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                    scaler.referenceResolution = new Vector2(1920f, 1080f);
                    scaler.matchWidthOrHeight = 0.5f;
                    parent = (RectTransform)createdCanvas.transform;
                }

                created = FeedbackSubmissionHistoryView.Create(
                    parent,
                    _configuration,
                    localFailure,
                    () => CloseSubmissionDetails(created));

                _detailsCanvas = createdCanvas;
                _details = created;
                createdCanvas = null;
                return _details;
            }
            catch
            {
                if (created != null)
                    DestroyObjectSafe(created.gameObject);
                if (createdCanvas != null)
                    DestroyObjectSafe(createdCanvas);
                throw;
            }
        }

        public static void CloseSubmissionDetails(FeedbackSubmissionHistoryView owner)
        {
            if (owner != null && _details == owner)
                CloseSubmissionDetails();
        }

        public static void CloseSubmissionDetails()
        {
            if (_details != null)
            {
                _details.ReleaseSelection();
                _details.gameObject.SetActive(false);
                DestroyObjectSafe(_details.gameObject);
            }
            if (_detailsCanvas != null)
            {
                _detailsCanvas.SetActive(false);
                DestroyObjectSafe(_detailsCanvas);
            }
            _details = null;
            _detailsCanvas = null;
        }

        public static void Close() => Close(force: false);

        public static void Close(bool force)
        {
            CloseSessionInternal(_activeSession, force, playCloseSound: true, discardDraft: false);
        }

        public static void CloseSession(FeedbackPanelSession session, bool force = false)
        {
            if (session == null || _activeSession != session)
                return;

            CloseSessionInternal(session, force, playCloseSound: !force, discardDraft: false);
        }

        internal static void CloseAfterAccepted(DefaultFeedbackPanelView owner = null)
        {
            if (_activeSession == null)
                return;
            if (owner != null && _activeSession.View != owner)
                return;

            CloseSessionInternal(_activeSession, force: true, playCloseSound: false, discardDraft: true);
        }

        internal static void NotifyViewDestroyed(DefaultFeedbackPanelView view)
        {
            if (view == null || _activeSession == null || _activeSession.View != view)
                return;

            // Detach session BEFORE destroying canvas or firing callbacks so reentrant opens are isolated.
            FeedbackPanelSession session = _activeSession;
            _activeSession = null;
            session.Closed = true;
            session.View = null;

            GameObject canvas = session.OwnedCanvas;
            session.OwnedCanvas = null;
            if (canvas != null)
                DestroyObjectSafe(canvas);

            NotifySessionClosed(session);
        }

        private static void CloseSessionInternal(
            FeedbackPanelSession session,
            bool force,
            bool playCloseSound,
            bool discardDraft)
        {
            if (session != null && session.View != null && !force && session.View.IsSubmitting)
                return;

            _openGeneration++;
            _isCapturingBeforeOpen = false;
            DestroyCaptureHost();

            if (session == null)
                return;

            // Detach session synchronously BEFORE invoking sound/close callbacks so a callback that
            // immediately re-opens FeedbackPanel cannot be closed by this outgoing Close call.
            if (_activeSession == session)
                _activeSession = null;

            bool hadView = session.View != null;
            FeedbackUiConfiguration soundConfig = hadView ? session.View.BoundConfiguration : session.Configuration;
            session.Closed = true;

            DefaultFeedbackPanelView view = session.View;
            GameObject canvas = session.OwnedCanvas;
            session.View = null;
            session.OwnedCanvas = null;

            // Release input selection before extracting draft so TMP_InputField.OnDeselect commits any
            // pending IME composition text before the fields are read.
            if (view != null)
                view.ReleaseSelection();

            if (discardDraft)
            {
                if (view != null && view.HasAcceptedSubmission)
                    ClearDraftIfRevisionMatches(view.AcceptedSubmitDraftRevision);
                else
                    ClearDraft();
            }
            else if (view != null && view.HasAcceptedSubmission)
            {
                ClearDraftIfRevisionMatches(view.AcceptedSubmitDraftRevision);
            }
            else if (view != null && soundConfig != null && soundConfig.PreserveDraftOnClose && !view.IsSubmitting)
            {
                FeedbackDraftState extracted = view.ExtractDraftForPreservation();
                ClearDraft();
                if (extracted != null && extracted.HasContent)
                    _savedDraft = extracted;
            }

            if (view != null)
            {
                view.gameObject.SetActive(false);
                DestroyObjectSafe(view.gameObject);
            }
            if (canvas != null)
            {
                canvas.SetActive(false);
                DestroyObjectSafe(canvas);
            }

            if (playCloseSound && hadView)
                SafeInvokeSound(soundConfig, FeedbackSoundEvent.Close);

            NotifySessionClosed(session);
        }

        internal static void SafeInvokeSound(FeedbackUiConfiguration configuration, FeedbackSoundEvent soundEvent)
        {
            Action<FeedbackSoundEvent> callback = configuration?.OnInteractionSound;
            if (callback == null)
                return;
            try
            {
                callback(soundEvent);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.Feedback] OnInteractionSound({soundEvent}) threw {ex.GetType().Name}");
            }
        }

        private static void NotifySessionClosed(FeedbackPanelSession session)
        {
            if (session == null || !session.NotifiedOpen)
                return;

            session.NotifiedOpen = false;
            FeedbackUiConfiguration config = session.Configuration;
            session.Configuration = null;
            SafeInvokeLifecycle(config?.OnClosed, nameof(FeedbackUiConfiguration.OnClosed));
        }

        private static void SafeInvokeLifecycle(Action callback, string callbackName)
        {
            if (callback == null)
                return;
            try
            {
                callback();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.Feedback] {callbackName} threw {ex.GetType().Name}");
            }
        }

        private static void DestroyCaptureHost()
        {
            if (_captureHost != null)
            {
                _captureHost.StopAllCoroutines();
                DestroyObjectSafe(_captureHost.gameObject);
                _captureHost = null;
            }
        }

        private static void DestroySnapshotHost()
        {
            if (_snapshotHost != null)
            {
                _snapshotHost.StopAllCoroutines();
                DestroyObjectSafe(_snapshotHost.gameObject);
                _snapshotHost = null;
            }
        }

        private static void DisposePendingSnapshotObject()
        {
            if (_pendingSnapshot != null)
            {
                _pendingSnapshot.Dispose();
                _pendingSnapshot = null;
            }
        }

        private static void DestroyObjectSafe(Object target)
        {
            if (target == null)
                return;
            if (Application.isPlaying)
                Object.Destroy(target);
            else
                Object.DestroyImmediate(target);
        }

        private sealed class CaptureHost : MonoBehaviour
        {
        }
    }
}
