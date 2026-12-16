using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZGS.Analytics;
using Object = UnityEngine.Object;

namespace ZeroEngine.Feedback
{
    public static class FeedbackPanel
    {
        private static FeedbackUiConfiguration _configuration = new FeedbackUiConfiguration();
        private static FeedbackPanelSession _activeSession;
        private static GameObject _detailsCanvas;
        private static FeedbackSubmissionHistoryView _details;
        private static CaptureHost _captureHost;
        private static bool _isCapturingBeforeOpen;
        private static bool _isOpening;
        private static int _openGeneration;

        internal static FeedbackUiConfiguration CurrentConfiguration => _configuration;

        public static FeedbackPanelSession ActiveSession => _activeSession;

        public static DefaultFeedbackPanelView ActiveView => _activeSession?.View;

        public static bool IsOpen => _activeSession != null && _activeSession.IsOpen;

        internal static bool HasOpenDetails => _details != null && _details.gameObject.activeInHierarchy;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            _configuration = new FeedbackUiConfiguration();
            _activeSession = null;
            _detailsCanvas = null;
            _details = null;
            _captureHost = null;
            _isCapturingBeforeOpen = false;
            _isOpening = false;
            _openGeneration = 0;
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
                    hideFlags = HideFlags.HideAndDontSave
                };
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
                SafeInvokeSound(_configuration, FeedbackSoundEvent.Capture);

            OpenInternal(capturedPath, initialAttachmentOwned: !string.IsNullOrEmpty(capturedPath), skipAutoCapture: true);
        }

        private static void ReactivateExistingSession(
            FeedbackPanelSession session,
            string initialAttachmentPath,
            bool initialAttachmentOwned)
        {
            bool wasInactive = !session.View.gameObject.activeInHierarchy;
            session.View.gameObject.SetActive(true);
            if (!string.IsNullOrEmpty(initialAttachmentPath) &&
                !session.View.TryAddAttachment(initialAttachmentPath, initialAttachmentOwned, isInGameScreenshot: initialAttachmentOwned) &&
                initialAttachmentOwned)
            {
                FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
            }
            if (wasInactive)
            {
                session.Configuration = _configuration;
                session.View.RebindConfiguration(_configuration);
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
            try
            {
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

                if (skipAutoCapture)
                    createdView.SuppressAutoCaptureOnStart();

                if (!string.IsNullOrEmpty(initialAttachmentPath))
                {
                    if (config.BackdropMode == FeedbackBackdropMode.BlurredScreen)
                        createdView.TryApplyBlurredBackdropFromFile(initialAttachmentPath);
                    if (!createdView.TryAddAttachment(initialAttachmentPath, initialAttachmentOwned, isInGameScreenshot: initialAttachmentOwned) &&
                        initialAttachmentOwned)
                    {
                        FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                    }
                }

                var session = new FeedbackPanelSession(createdView, createdCanvas, config)
                {
                    NotifiedOpen = true
                };
                createdView.BindSession(session);
                _activeSession = session;
                createdCanvas = null;
                createdView = null;

                SafeInvokeSound(config, FeedbackSoundEvent.Open);
                SafeInvokeLifecycle(config.OnOpened, nameof(config.OnOpened));
                return session;
            }
            catch
            {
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
            CloseSessionInternal(_activeSession, force, playCloseSound: true);
        }

        public static void CloseSession(FeedbackPanelSession session, bool force = false)
        {
            if (session == null || _activeSession != session)
                return;

            CloseSessionInternal(session, force, playCloseSound: !force);
        }

        internal static void CloseAfterAccepted(DefaultFeedbackPanelView owner = null)
        {
            if (_activeSession == null)
                return;
            if (owner != null && _activeSession.View != owner)
                return;

            CloseSessionInternal(_activeSession, force: true, playCloseSound: false);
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

        private static void CloseSessionInternal(FeedbackPanelSession session, bool force, bool playCloseSound)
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

            if (view != null)
            {
                view.ReleaseSelection();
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
