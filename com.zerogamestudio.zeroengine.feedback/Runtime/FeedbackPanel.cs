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
        private static DefaultFeedbackPanelView _view;
        private static GameObject _ownedCanvas;
        private static GameObject _detailsCanvas;
        private static FeedbackSubmissionHistoryView _details;
        private static CaptureHost _captureHost;
        private static bool _isCapturingBeforeOpen;
        private static bool _isOpening;
        private static bool _isNotifiedOpen;
        private static FeedbackUiConfiguration _activeOpenConfiguration;
        private static int _openGeneration;

        internal static FeedbackUiConfiguration CurrentConfiguration => _configuration;

        public static bool IsOpen => _view != null && _view.gameObject.activeInHierarchy;

        internal static bool HasOpenDetails => _details != null && _details.gameObject.activeInHierarchy;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            _configuration = new FeedbackUiConfiguration();
            _view = null;
            _ownedCanvas = null;
            _detailsCanvas = null;
            _details = null;
            _captureHost = null;
            _isCapturingBeforeOpen = false;
            _isOpening = false;
            _isNotifiedOpen = false;
            _activeOpenConfiguration = null;
            _openGeneration = 0;
        }

        public static void Configure(FeedbackUiConfiguration configuration)
        {
            _configuration = configuration ?? new FeedbackUiConfiguration();
            FeedbackStatusCoordinator.Configure(_configuration);
        }

        public static void Open()
        {
            if (_isOpening)
                return;

            if (_isCapturingBeforeOpen)
                return;

            if (_view != null)
            {
                _view.gameObject.SetActive(true);
                _view.FocusDescription();
                return;
            }

            _openGeneration++;
            OpenInternal(initialAttachmentPath: null, initialAttachmentOwned: false, skipAutoCapture: false);
        }

        /// <summary>
        /// Captures a clean screenshot of the current game frame before displaying the feedback panel,
        /// then opens the panel with that screenshot automatically attached and previewed.
        /// </summary>
        public static void CaptureAndOpen()
        {
            if (_isOpening)
                return;

            if (_view != null)
            {
                _view.gameObject.SetActive(true);
                _view.FocusDescription();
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

        private static void OpenInternal(string initialAttachmentPath, bool initialAttachmentOwned, bool skipAutoCapture)
        {
            if (_isOpening)
            {
                if (initialAttachmentOwned && !string.IsNullOrEmpty(initialAttachmentPath))
                    FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                return;
            }

            if (_view != null)
            {
                _view.gameObject.SetActive(true);
                if (!string.IsNullOrEmpty(initialAttachmentPath) &&
                    !_view.TryAddAttachment(initialAttachmentPath, initialAttachmentOwned) &&
                    initialAttachmentOwned)
                {
                    FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                }
                _view.FocusDescription();
                return;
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
                    if (!createdView.TryAddAttachment(initialAttachmentPath, initialAttachmentOwned) &&
                        initialAttachmentOwned)
                    {
                        FeedbackScreenshotService.DeleteManagedCapture(initialAttachmentPath);
                    }
                }

                _ownedCanvas = createdCanvas;
                _view = createdView;
                createdCanvas = null;
                createdView = null;

                _activeOpenConfiguration = config;
                _isNotifiedOpen = true;
                SafeInvokeSound(config, FeedbackSoundEvent.Open);
                SafeInvokeLifecycle(config.OnOpened, nameof(config.OnOpened));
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
            RectTransform parent = _configuration.Parent;
            if (parent == null)
            {
                _detailsCanvas = new GameObject("Feedback Details Canvas", typeof(RectTransform),
                    typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                if (Application.isPlaying)
                    Object.DontDestroyOnLoad(_detailsCanvas);
                var canvas = _detailsCanvas.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 32001;
                var scaler = _detailsCanvas.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 0.5f;
                parent = (RectTransform)_detailsCanvas.transform;
            }

            FeedbackSubmissionHistoryView created = null;
            created = FeedbackSubmissionHistoryView.Create(
                parent,
                _configuration,
                localFailure,
                () => CloseSubmissionDetails(created));
            _details = created;
            return _details;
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

        public static void Close()
        {
            if (_view != null && _view.IsSubmitting)
                return;

            _openGeneration++;
            _isCapturingBeforeOpen = false;
            DestroyCaptureHost();

            bool hadView = _view != null;
            FeedbackUiConfiguration soundConfig = _view != null ? _view.BoundConfiguration : _configuration;
            DestroyView();
            if (hadView)
                SafeInvokeSound(soundConfig, FeedbackSoundEvent.Close);
            NotifyClosedIfOpen();
        }

        internal static void CloseAfterAccepted(DefaultFeedbackPanelView owner = null)
        {
            if (owner != null && _view != owner)
                return;

            _openGeneration++;
            _isCapturingBeforeOpen = false;
            DestroyCaptureHost();
            DestroyView();
            NotifyClosedIfOpen();
        }

        internal static void NotifyViewDestroyed(DefaultFeedbackPanelView view)
        {
            if (view == null || _view != view)
                return;

            _view = null;
            _ownedCanvas = null;
            NotifyClosedIfOpen();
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

        private static void NotifyClosedIfOpen()
        {
            if (!_isNotifiedOpen)
                return;

            _isNotifiedOpen = false;
            FeedbackUiConfiguration config = _activeOpenConfiguration;
            _activeOpenConfiguration = null;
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

        private static void DestroyView()
        {
            DefaultFeedbackPanelView view = _view;
            GameObject canvas = _ownedCanvas;
            _view = null;
            _ownedCanvas = null;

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
