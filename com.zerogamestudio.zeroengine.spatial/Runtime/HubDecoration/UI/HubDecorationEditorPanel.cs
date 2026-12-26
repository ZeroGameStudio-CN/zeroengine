using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.UI
{
    /// <summary>
    /// Ready-to-use, themeable uGUI Hub Decoration Editor Panel supporting three built-in skeletons:
    /// <list type="bullet">
    /// <item><see cref="HubEditorLayoutStyle.BottomVisualDock"/> (default): flagship unobstructed workbench
    /// with top floating toolbar (load bar, presets, festival switch, undo/redo, save/exit),
    /// in-world clickable slot pins, floating contextual action bar next to the selected prop,
    /// horizontal bottom visual thumbnail card dock with live Ghost Preview on hover, and minimal
    /// top visitor banner in <see cref="HubAuthorityMode.RemoteReadOnly"/>.</item>
    /// <item><see cref="HubEditorLayoutStyle.EditorialLeftScrim"/>: full-height soft-feathered left scrim + flush-left list.</item>
    /// <item><see cref="HubEditorLayoutStyle.DockedCard"/>: compact translucent right-docked card drawer.</item>
    /// </list>
    /// All state and <see cref="HubAuthorityMode.RemoteReadOnly"/> gating live in the pure-C#
    /// <see cref="HubDecorationEditorViewModel"/>. Zero dependency on <c>Unity.InputSystem</c> or game assemblies.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public sealed partial class HubDecorationEditorPanel : MonoBehaviour
    {
        private sealed class HoverRelay : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler
        {
            public Action<bool> OnHoverChanged;
            public Action<bool> OnSelectChanged;

            public void OnPointerEnter(PointerEventData eventData) => OnHoverChanged?.Invoke(true);
            public void OnPointerExit(PointerEventData eventData) => OnHoverChanged?.Invoke(false);
            public void OnSelect(BaseEventData eventData) => OnSelectChanged?.Invoke(true);
            public void OnDeselect(BaseEventData eventData) => OnSelectChanged?.Invoke(false);

            public void ClearCallbacks()
            {
                OnHoverChanged = null;
                OnSelectChanged = null;
            }
        }

        private sealed class EditorialRowWidget
        {
            public Button Button;
            public RectTransform Root;
            public RawImage FocusWash;
            public Image LeftBar;
            public TMP_Text PrimaryLabel;
            public TMP_Text SecondaryLabel;
            public HoverRelay Relay;
            public Color AccentColor;
            public Color WashColor;
            public Color IdleTextColor;
            public float BaseLabelInset;
            public float MaxBarHeight;
            public float HoverBlend;
            public bool IsHovered;
            public bool IsSelected;
            public bool IsHighlightedState;
            public bool IsWarning;
            public bool IsInteractable = true;
        }

        private sealed class CategoryTabWidget
        {
            public Button Button;
            public TMP_Text Label;
            public Image Underline;
            public HoverRelay Relay;
            public bool IsActive;
        }

        private HubDecorationEditorTheme _theme;
        private bool _ownsTheme;
        private HubDecorationEditorViewModel _viewModel;
        private IHubRoomBinding _roomBinding;
        private IHubSlotHighlighter _highlighter;
        private bool _ownsHighlighter;
        private IHubGridVisualizer _gridVisualizer;
        private bool _ownsGridVisualizer;
        private IHubSelectionHighlighter _selectionHighlighter;
        private bool _ownsSelectionHighlighter;
        private Func<IReadOnlyDictionary<string, GameObject>> _mountedInstancesProvider;
        private Func<HubEditorShortcutAction> _shortcutPoller;
        private Func<Camera> _worldCameraProvider;
        private HubDecorationSession _boundDecorationSession;
        private IHubDecorationCameraController _cameraController;
        private bool _ownsCameraController;
        private IHubDecorationGhostPreview _ghostPreview;
        private bool _ownsGhostPreview;
        private IHubDecorationThumbnailProvider _thumbnailProvider;
        private bool _ownsThumbnailProvider;
        private int _thumbnailProviderGeneration;
        private int _uiLayer = -1;

        private Canvas _canvas;
        private RectTransform _canvasRoot;
        private GameObject _previousSelectedGo;
        private string _lastCameraFocusKey = string.Empty;

        // Legacy Editorial / DockedCard backdrop & surface roots
        private RawImage _baseScrimImage;
        private RawImage _dataStreamImage;
        private RectTransform _surfaceRoot;
        private Image _dockedCardBackground;
        private Image _dockedCardBorder;
        private CanvasGroup _surfaceCanvasGroup;

        // Procedural assets owned & destroyed on cleanup
        private readonly List<UnityEngine.Object> _ownedAssets = new List<UnityEngine.Object>();
        private Texture2D _leftScrimTexture;
        private Texture2D _leftStreamMaskTexture;
        private Texture2D _leftWashTexture;
        private Texture2D _leftHairlineTexture;
        private Texture2D _bottomVignetteTexture;
        private Sprite _pinCircleSprite;
        private Sprite _pinRingSprite;
        private Material _runtimeStreamMaterial;

        // Legacy Header & status widgets
        private TMP_Text _eyebrowLabel;
        private TMP_Text _titleLabel;
        private TMP_Text _telemetryLabel;
        private RectTransform _bannerRoot;
        private RawImage _bannerWash;
        private Image _bannerLeftBar;
        private TMP_Text _bannerLabel;

        // Legacy Slot selector widgets
        private TMP_Text _slotIndexLabel;
        private TMP_Text _slotTitleLabel;
        private TMP_Text _slotOccupantLabel;
        private Button _prevSlotButton;
        private Button _nextSlotButton;

        // Legacy Dynamic lists
        private RectTransform _categoryRowRoot;
        private RectTransform _catalogContentRoot;
        private RectTransform _quickActionRowRoot;
        private readonly List<CategoryTabWidget> _categoryTabs = new List<CategoryTabWidget>();
        private RectTransform _categoryTabsOwnerRow;
        private string _categoryTabsSignature = string.Empty;
        private readonly List<EditorialRowWidget> _catalogRows = new List<EditorialRowWidget>();
        private readonly List<EditorialRowWidget> _staticRows = new List<EditorialRowWidget>();
        private readonly List<EditorialRowWidget> _quickActionRows = new List<EditorialRowWidget>();

        // Legacy Contextual action widgets
        private EditorialRowWidget _flipWidget;
        private EditorialRowWidget _variantWidget;
        private EditorialRowWidget _removeWidget;
        private EditorialRowWidget _undoWidget;
        private EditorialRowWidget _redoWidget;
        private EditorialRowWidget _festivalModeWidget;
        private EditorialRowWidget _commitWidget;
        private EditorialRowWidget _cancelWidget;
        private TMP_Text _toastLabel;

        private float _enterElapsed = 1f;
        private bool _enterAnimating;
        private bool _isOpen;
        private bool _ownsViewModel;
        private bool _chromeBuilt;
        private bool _isDestroyed;

        public bool IsOpen => _isOpen;
        public HubDecorationEditorViewModel ViewModel => _viewModel;
        public HubDecorationEditorTheme Theme => _theme;
        public HubEditorLayoutStyle ActiveLayoutStyle => _theme != null ? _theme.layoutStyle : HubEditorLayoutStyle.BottomVisualDock;
        public RectTransform CanvasRoot => _canvasRoot;
        public int OwnedRuntimeAssetCount => _ownedAssets.Count;
        public bool IsVisitorBannerVisible => _visitorBannerRoot != null && _visitorBannerRoot.gameObject.activeSelf;
        public bool IsBottomDockVisible => _bottomDockRoot != null && _bottomDockRoot.gameObject.activeSelf;
        public int ActiveWorldPinCount => _worldPinWidgets.Count;
        public int ActiveCatalogCardCount => _catalogCards.Count;
        public bool IsGridVisible => _gridVisualizer is DefaultHubGridVisualizer g ? g.IsVisible : (_viewModel?.State?.GridVisible ?? false);
        public bool HasActiveSelectionHighlight => _selectionHighlighter is DefaultHubSelectionHighlighter s && s.IsHighlighting;
        public bool HasInvalidFootprintPreview => _gridVisualizer is DefaultHubGridVisualizer g && g.HasActiveInvalidTile;

        public int SelectedSlotIndex => _viewModel != null ? _viewModel.SelectedSlotIndex : 0;
        public string SelectedSlotId => _viewModel != null ? _viewModel.SelectedSlotId : string.Empty;
        public string SelectedZoneId => _viewModel != null ? _viewModel.SelectedZoneId : string.Empty;
        public string SelectedPlacementId => _viewModel != null ? _viewModel.SelectedPlacementId : string.Empty;

        public static HubDecorationEditorPanel CreateRuntimeInstance(
            HubDecorationEditorTheme theme = null,
            Transform parent = null,
            bool ownsTheme = false)
        {
            var rootGo = new GameObject("[HubDecoration] EditorPanel");
            if (parent != null)
                rootGo.transform.SetParent(parent, false);
            else
                DontDestroyOnLoadSafe(rootGo);

            var panel = rootGo.AddComponent<HubDecorationEditorPanel>();
            panel.InitializeTheme(theme, ownsTheme);
            rootGo.SetActive(false);
            return panel;
        }

        private static void DontDestroyOnLoadSafe(GameObject go)
        {
            if (Application.isPlaying && go != null)
                DontDestroyOnLoad(go);
        }

        private void InitializeTheme(HubDecorationEditorTheme theme, bool ownsTheme)
        {
            if (theme == null)
            {
                _theme = HubDecorationEditorTheme.CreateBottomDockPreset();
                _ownsTheme = true;
            }
            else
            {
                _theme = theme;
                _ownsTheme = ownsTheme;
            }
        }

        public void ApplyTheme(HubDecorationEditorTheme theme, bool ownsTheme = false)
        {
            if (_isDestroyed) return;
            if (_ownsTheme && _theme != null && !ReferenceEquals(_theme, theme))
                DestroyUnityObject(_theme);

            InitializeTheme(theme, ownsTheme);
            RebuildChrome();
            if (_viewModel != null)
                RenderState(_viewModel.State);
        }

        /// <summary>
        /// Opens the editor panel using a clean <see cref="HubDecorationEditorServices"/> DI container.
        /// Uses a distinct method name so legacy <c>Open(vm, binding, null)</c> callers never hit overload ambiguity (M08).
        /// </summary>
        public void OpenWithServices(
            HubDecorationEditorViewModel viewModel,
            IHubRoomBinding roomBinding,
            HubDecorationEditorServices services = null)
        {
            if (_isDestroyed) return;
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            services ??= new HubDecorationEditorServices();

            DetachViewModel();
            ReleaseSpatialHelpers();

            _viewModel = viewModel;
            _ownsViewModel = services.OwnsViewModel;
            _roomBinding = roomBinding;
            _shortcutPoller = services.ShortcutPoller ?? _theme?.ShortcutPoller ?? HubDecorationEditorServices.DefaultShortcutPoller;
            _worldCameraProvider = services.WorldCameraProvider ?? _theme?.WorldCameraProvider;
            _mountedInstancesProvider = services.MountedInstancesProvider ?? _theme?.MountedInstancesProvider;
            _lastCameraFocusKey = string.Empty;
            _viewModel.OnStateChanged += OnViewModelStateChanged;
            _viewModel.OnPlacementActionRejected += HandlePlacementActionRejected;

            // 1. Slot reticle highlighter
            if (services.SlotHighlighter != null)
            {
                _highlighter = services.SlotHighlighter;
                _ownsHighlighter = services.OwnsSlotHighlighter;
            }
            else if (_theme?.HighlighterFactory != null)
            {
                _highlighter = _theme.HighlighterFactory();
                _ownsHighlighter = true;
            }
            else
            {
                _highlighter = new DefaultHubSlotHighlighter(
                    normalColor: _theme != null ? _theme.accent : (Color?)null,
                    warningColor: _theme != null ? _theme.warningAccent : (Color?)null);
                _ownsHighlighter = true;
            }

            // 1b. Universal 2D/2.5D/3D placement grid & footprint visualizer
            if (services.GridVisualizer != null)
            {
                _gridVisualizer = services.GridVisualizer;
                _ownsGridVisualizer = services.OwnsGridVisualizer;
            }
            else if (_theme?.GridVisualizerFactory != null)
            {
                _gridVisualizer = _theme.GridVisualizerFactory();
                _ownsGridVisualizer = true;
            }
            else
            {
                _gridVisualizer = new DefaultHubGridVisualizer(
                    validColor: _theme != null ? _theme.validFootprintColor : (Color?)null,
                    invalidColor: _theme != null ? _theme.invalidFootprintColor : (Color?)null,
                    gridColor: _theme != null ? _theme.gridLineColor : (Color?)null);
                _ownsGridVisualizer = true;
            }

            // 1c. Live selected-prop non-destructive highlight & corner-bracket frame
            if (services.SelectionHighlighter != null)
            {
                _selectionHighlighter = services.SelectionHighlighter;
                _ownsSelectionHighlighter = services.OwnsSelectionHighlighter;
            }
            else if (_theme?.SelectionHighlighterFactory != null)
            {
                _selectionHighlighter = _theme.SelectionHighlighterFactory();
                _ownsSelectionHighlighter = true;
            }
            else
            {
                _selectionHighlighter = new DefaultHubSelectionHighlighter();
                _ownsSelectionHighlighter = true;
            }

            HubDecorationSession resolvedSession = services.ActiveSession ?? _theme?.ActiveSessionProvider?.Invoke();
            BindActiveDecorationSession(resolvedSession);
            if (_mountedInstancesProvider == null && resolvedSession != null)
                _mountedInstancesProvider = () => resolvedSession.MountedInstances;

            // 2. Camera framing controller (only engaged during writable local decoration, never hijacking visitor walkaround)
            if (!viewModel.State.IsReadOnly)
            {
                if (services.CameraController != null)
                {
                    _cameraController = services.CameraController;
                    _ownsCameraController = services.OwnsCameraController;
                }
                else if (_theme?.CameraControllerFactory != null)
                {
                    _cameraController = _theme.CameraControllerFactory();
                    _ownsCameraController = true;
                }
                _cameraController?.OnEnterEditMode(_roomBinding, _viewModel.Room);
            }

            // 3. Ghost preview
            if (services.GhostPreview != null)
            {
                _ghostPreview = services.GhostPreview;
                _ownsGhostPreview = services.OwnsGhostPreview;
            }
            else if (_theme?.GhostPreviewFactory != null)
            {
                _ghostPreview = _theme.GhostPreviewFactory();
                _ownsGhostPreview = true;
            }
            else
            {
                _ghostPreview = new DefaultHubDecorationGhostPreview();
                _ownsGhostPreview = true;
            }

            // 4. Thumbnail provider (supports async upgrade notifications, F3)
            if (services.ThumbnailProvider != null)
            {
                _thumbnailProvider = services.ThumbnailProvider;
                _ownsThumbnailProvider = services.OwnsThumbnailProvider;
            }
            else if (_theme?.ThumbnailProviderFactory != null)
            {
                _thumbnailProvider = _theme.ThumbnailProviderFactory();
                _ownsThumbnailProvider = true;
            }
            else
            {
                _thumbnailProvider = new DefaultHubDecorationThumbnailProvider();
                _ownsThumbnailProvider = true;
            }
            if (_thumbnailProvider is IHubDecorationAsyncThumbnailProvider asyncThumb)
                asyncThumb.OnThumbnailReady += HandleAsyncThumbnailReady;
            _thumbnailProviderGeneration++;

            if (EventSystem.current != null)
                _previousSelectedGo = EventSystem.current.currentSelectedGameObject;

            if (!_chromeBuilt)
                RebuildChrome();

            _isOpen = true;
            gameObject.SetActive(true);
            RenderState(_viewModel.State);
            PlayEnterMotion(snapIfNotPlaying: !Application.isPlaying);
        }

        public void Open(
            HubDecorationEditorViewModel viewModel,
            IHubRoomBinding roomBinding,
            IHubSlotHighlighter highlighter = null,
            bool ownsHighlighter = true,
            IHubDecorationCameraController cameraController = null,
            bool ownsCameraController = true,
            IHubDecorationGhostPreview ghostPreview = null,
            bool ownsGhostPreview = true,
            IHubDecorationThumbnailProvider thumbnailProvider = null,
            bool ownsThumbnailProvider = true,
            IHubGridVisualizer gridVisualizer = null,
            bool ownsGridVisualizer = true,
            IHubSelectionHighlighter selectionHighlighter = null,
            bool ownsSelectionHighlighter = true,
            Func<IReadOnlyDictionary<string, GameObject>> mountedInstancesProvider = null,
            bool ownsViewModel = false)
        {
            OpenWithServices(viewModel, roomBinding, new HubDecorationEditorServices
            {
                SlotHighlighter = highlighter,
                OwnsSlotHighlighter = ownsHighlighter,
                CameraController = cameraController,
                OwnsCameraController = ownsCameraController,
                GhostPreview = ghostPreview,
                OwnsGhostPreview = ownsGhostPreview,
                ThumbnailProvider = thumbnailProvider,
                OwnsThumbnailProvider = ownsThumbnailProvider,
                GridVisualizer = gridVisualizer,
                OwnsGridVisualizer = ownsGridVisualizer,
                SelectionHighlighter = selectionHighlighter,
                OwnsSelectionHighlighter = ownsSelectionHighlighter,
                MountedInstancesProvider = mountedInstancesProvider,
                OwnsViewModel = ownsViewModel
            });
        }

        public void Close(bool discard = false)
        {
            if (!_isOpen) return;
            _isOpen = false;
            CancelActivePointerDrag();

            if (discard && _viewModel != null && !_viewModel.EditSession.IsReadOnly)
                _viewModel.EditSession.Revert();

            DetachViewModel();
            ReleaseSpatialHelpers();
            _lastCameraFocusKey = string.Empty;

            if (EventSystem.current != null && _previousSelectedGo != null && _previousSelectedGo.activeInHierarchy)
                EventSystem.current.SetSelectedGameObject(_previousSelectedGo);
            _previousSelectedGo = null;

            if (gameObject != null)
                gameObject.SetActive(false);
        }

        public void SelectSlotByIndex(int index) => _viewModel?.SelectSlotByIndex(index);
        public bool SelectSlotById(string slotId) => _viewModel != null && _viewModel.SelectSlotById(slotId);
        public bool SelectZoneById(string zoneId, HubVec3? initialCursor = null) => _viewModel != null && _viewModel.SelectZoneById(zoneId, initialCursor);
        public bool SelectPlacementById(string placementId) => _viewModel != null && _viewModel.SelectPlacementById(placementId);
        public bool SetGridCursor(string zoneId, HubVec3 localPosition, bool clearSelectedPlacement = true) => _viewModel != null && _viewModel.SetGridCursor(zoneId, localPosition, clearSelectedPlacement);
        public void SelectCategory(int categoryIndex) => _viewModel?.SelectCategory(categoryIndex);
        public void PlaceDecorationInSelectedSlot(string decorationId) => _viewModel?.PlaceInSelectedSlot(decorationId);
        public PlacementValidationResult PlaceDecorationInActiveTarget(string decorationId) =>
            _viewModel != null ? _viewModel.PlaceInActiveTarget(decorationId) : PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);
        public PlacementValidationResult MoveSelectedByGridDelta(int stepPrimary, int stepSecondary, int stepVertical = 0) =>
            _viewModel != null ? _viewModel.MoveSelectedByGridDelta(stepPrimary, stepSecondary, stepVertical) : PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);
        public PlacementValidationResult RotateSelectedStep() =>
            _viewModel != null ? _viewModel.RotateSelectedStep() : PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);
        public void CycleFree3DRotationAxis() => _viewModel?.CycleFree3DRotationAxis();
        public void StartPlaceNewOnActiveTarget() => _viewModel?.StartPlaceNewOnActiveTarget();
        public void ToggleGridVisible() => _viewModel?.ToggleGridVisible();
        public void HoverDecoration(string decorationId) => _viewModel?.HoverDecoration(decorationId);
        public void ClearHoverDecoration() => _viewModel?.ClearHoverDecoration();
        public void SetOverviewCameraMode(bool overview) => _viewModel?.SetOverviewCameraMode(overview);
        public void RefreshExternalState(string toast = null) => _viewModel?.Refresh(toast);

        private void Update()
        {
            if (!_isOpen || !Application.isPlaying)
                return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            var poller = _shortcutPoller ?? _theme?.ShortcutPoller ?? HubDecorationEditorServices.DefaultShortcutPoller;
            if (poller != null && _viewModel != null)
            {
                switch (poller())
                {
                    case HubEditorShortcutAction.PrevSlot:
                        _viewModel.SelectPreviousSlot();
                        break;
                    case HubEditorShortcutAction.NextSlot:
                        _viewModel.SelectNextSlot();
                        break;
                    case HubEditorShortcutAction.MoveLeft:
                        _viewModel.MoveSelectedByGridDelta(-1, 0);
                        break;
                    case HubEditorShortcutAction.MoveRight:
                        _viewModel.MoveSelectedByGridDelta(+1, 0);
                        break;
                    case HubEditorShortcutAction.MoveForwardOrUp:
                        _viewModel.MoveSelectedByGridDelta(0, +1);
                        break;
                    case HubEditorShortcutAction.MoveBackOrDown:
                        _viewModel.MoveSelectedByGridDelta(0, -1);
                        break;
                    case HubEditorShortcutAction.MoveVertUp:
                        _viewModel.MoveSelectedByGridDelta(0, 0, +1);
                        break;
                    case HubEditorShortcutAction.MoveVertDown:
                        _viewModel.MoveSelectedByGridDelta(0, 0, -1);
                        break;
                    case HubEditorShortcutAction.Rotate:
                        _viewModel.RotateSelectedStep();
                        break;
                    case HubEditorShortcutAction.Flip:
                        _viewModel.FlipSelected();
                        break;
                    case HubEditorShortcutAction.CycleVariant:
                        _viewModel.CycleVariantSelected();
                        break;
                    case HubEditorShortcutAction.Remove:
                        _viewModel.RemoveSelected();
                        break;
                    case HubEditorShortcutAction.ToggleGrid:
                        _viewModel.ToggleGridVisible();
                        break;
                    case HubEditorShortcutAction.ToggleOverview:
                        _viewModel.ToggleOverviewCameraMode();
                        break;
                    case HubEditorShortcutAction.Undo:
                        _viewModel.Undo();
                        break;
                    case HubEditorShortcutAction.Redo:
                        _viewModel.Redo();
                        break;
                    case HubEditorShortcutAction.Cancel:
                        _viewModel.CancelAndClose();
                        return;
                }
            }

            // Re-sync selection highlight if an async prop mount completed on a subsequent frame
            if (_selectionHighlighter is DefaultHubSelectionHighlighter defaultSel &&
                defaultSel.CurrentTarget == null &&
                _viewModel?.State != null &&
                !_viewModel.State.IsReadOnly &&
                !_viewModel.State.IsOverviewCameraMode &&
                _viewModel.State.SelectedPlacement != null)
            {
                SyncSelectionHighlighter(_viewModel.State);
            }

            _highlighter?.Tick(dt);
            _gridVisualizer?.Tick(dt);
            _selectionHighlighter?.Tick(dt);
            _cameraController?.Tick(dt);
            _ghostPreview?.Tick(dt);

            if (_enterAnimating)
            {
                _enterElapsed += dt;
                float norm = Mathf.Clamp01(_enterElapsed / 0.20f);
                ApplyEnterPose(norm);
                if (norm >= 1f)
                    _enterAnimating = false;
            }

            if (ActiveLayoutStyle == HubEditorLayoutStyle.BottomVisualDock)
            {
                TickBottomDockVisuals(dt);
            }
            else
            {
                float blendStep = 1f - Mathf.Exp(-20f * dt);
                TickRowList(_catalogRows, blendStep);
                TickRowList(_staticRows, blendStep);
                TickRowList(_quickActionRows, blendStep);
            }
        }

        private void LateUpdate()
        {
            if (!_isOpen || ActiveLayoutStyle != HubEditorLayoutStyle.BottomVisualDock)
                return;

            UpdateWorldProjectedWidgets();
        }

        private void OnDestroy()
        {
            _isDestroyed = true;
            DetachViewModel();
            ReleaseSpatialHelpers();
            ReleaseOwnedChromeAssets();
            if (_ownsTheme && _theme != null)
            {
                DestroyUnityObject(_theme);
                _theme = null;
            }
        }

        private void DetachViewModel()
        {
            if (_viewModel != null)
            {
                _viewModel.OnStateChanged -= OnViewModelStateChanged;
                _viewModel.OnPlacementActionRejected -= HandlePlacementActionRejected;
                if (_ownsViewModel)
                    _viewModel.Dispose();
                _viewModel = null;
            }
            _ownsViewModel = false;
        }

        private void HandlePlacementActionRejected(string placementId, PlacementValidationResult _)
        {
            if (!string.IsNullOrEmpty(placementId))
                _boundDecorationSession?.TriggerRejectionShake(placementId);
        }

        private void BindActiveDecorationSession(HubDecorationSession session)
        {
            UnbindActiveDecorationSession();
            _boundDecorationSession = session;
            if (_boundDecorationSession != null)
            {
                _boundDecorationSession.OnBeforeInstanceVisualUpdate += HandleBeforeInstanceVisualUpdate;
                _boundDecorationSession.OnAfterInstanceVisualUpdate += HandleAfterInstanceVisualUpdate;
            }
        }

        private void UnbindActiveDecorationSession()
        {
            if (_boundDecorationSession != null)
            {
                _boundDecorationSession.OnBeforeInstanceVisualUpdate -= HandleBeforeInstanceVisualUpdate;
                _boundDecorationSession.OnAfterInstanceVisualUpdate -= HandleAfterInstanceVisualUpdate;
                _boundDecorationSession = null;
            }
        }

        private void HandleBeforeInstanceVisualUpdate(GameObject go)
        {
            if (_selectionHighlighter is IHubSelectionHighlighterRefreshable refreshable)
                refreshable.PrepareForExternalVisualChange(go);
        }

        private void HandleAfterInstanceVisualUpdate(GameObject go)
        {
            if (_selectionHighlighter is IHubSelectionHighlighterRefreshable refreshable)
                refreshable.RefreshTargetBaseline(go);
        }

        private void ReleaseSpatialHelpers()
        {
            UnbindActiveDecorationSession();
            if (_highlighter != null)
            {
                _highlighter.Hide();
                if (_ownsHighlighter) _highlighter.Dispose();
                _highlighter = null;
            }
            _ownsHighlighter = false;

            if (_gridVisualizer != null)
            {
                _gridVisualizer.Hide();
                if (_ownsGridVisualizer) _gridVisualizer.Dispose();
                _gridVisualizer = null;
            }
            _ownsGridVisualizer = false;

            if (_selectionHighlighter != null)
            {
                _selectionHighlighter.Clear();
                if (_ownsSelectionHighlighter) _selectionHighlighter.Dispose();
                _selectionHighlighter = null;
            }
            _ownsSelectionHighlighter = false;
            _mountedInstancesProvider = null;

            if (_cameraController != null)
            {
                _cameraController.OnExitEditMode();
                if (_ownsCameraController) _cameraController.Dispose();
                _cameraController = null;
            }
            _ownsCameraController = false;

            if (_ghostPreview != null)
            {
                _ghostPreview.Hide();
                if (_ownsGhostPreview) _ghostPreview.Dispose();
                _ghostPreview = null;
            }
            _ownsGhostPreview = false;

            if (_thumbnailProvider != null)
            {
                if (_thumbnailProvider is IHubDecorationAsyncThumbnailProvider asyncThumb)
                    asyncThumb.OnThumbnailReady -= HandleAsyncThumbnailReady;
                if (_ownsThumbnailProvider) _thumbnailProvider.Dispose();
                _thumbnailProvider = null;
                _thumbnailProviderGeneration++;
            }
            _ownsThumbnailProvider = false;
            _shortcutPoller = null;
            _worldCameraProvider = null;
        }

        private void ReleaseOwnedChromeAssets()
        {
            ClearHoverRelays(_catalogRows);
            ClearHoverRelays(_staticRows);
            ClearHoverRelays(_quickActionRows);
            _catalogRows.Clear();
            _staticRows.Clear();
            _quickActionRows.Clear();
            _categoryTabs.Clear();
            ClearBottomDockLists();

            for (int i = 0; i < _ownedAssets.Count; i++)
            {
                if (_ownedAssets[i] != null)
                    DestroyUnityObject(_ownedAssets[i]);
            }
            _ownedAssets.Clear();

            _leftScrimTexture = null;
            _leftStreamMaskTexture = null;
            _leftWashTexture = null;
            _leftHairlineTexture = null;
            _bottomVignetteTexture = null;
            _pinCircleSprite = null;
            _pinRingSprite = null;
            _runtimeStreamMaterial = null;
        }

        private static void ClearHoverRelays(List<EditorialRowWidget> rows)
        {
            for (int i = 0; i < rows.Count; i++)
                rows[i]?.Relay?.ClearCallbacks();
        }

        private void OnViewModelStateChanged(HubEditorViewState state)
        {
            if (_isOpen && !_isDestroyed)
                RenderState(state);
        }

        #region Chrome Construction

        private void RebuildChrome()
        {
            ReleaseOwnedChromeAssets();
            _categoryTabsOwnerRow = null;
            _categoryTabsSignature = string.Empty;
            _categoryTabs.Clear();

            for (int i = transform.childCount - 1; i >= 0; i--)
                DestroyUnityObject(transform.GetChild(i).gameObject);

            if (_theme == null)
                InitializeTheme(null, ownsTheme: true);

            BuildProceduralAssets();

            var canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.layer = gameObject.layer;
            canvasGo.transform.SetParent(transform, false);

            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = _theme.canvasSortingOrder;
            _canvas.pixelPerfect = false;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _canvasRoot = (RectTransform)canvasGo.transform;

            if (_theme.layoutStyle == HubEditorLayoutStyle.BottomVisualDock)
            {
                BuildBottomDockChrome(_canvasRoot);
            }
            else
            {
                bool isEditorial = _theme.layoutStyle == HubEditorLayoutStyle.EditorialLeftScrim;
                if (isEditorial)
                    BuildEditorialBackdrop(_canvasRoot);
                BuildSurfaceHierarchy(_canvasRoot, isEditorial);
            }

            _uiLayer = LayerMask.NameToLayer("UI");
            if (_uiLayer >= 0)
                SetLayerRecursive(canvasGo, _uiLayer);
            _chromeBuilt = true;
        }

        private void ApplyUiLayer(GameObject go)
        {
            if (_uiLayer >= 0 && go != null)
                SetLayerRecursive(go, _uiLayer);
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            if (go == null) return;
            go.layer = layer;
            Transform t = go.transform;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i).gameObject, layer);
        }

        private void BuildProceduralAssets()
        {
            _leftScrimTexture = TrackAsset(MakeLeftScrimTexture(
                "HubDecor_LeftScrim", 256, 8,
                _theme.scrimColor, _theme.scrimSolidStop, _theme.scrimFadeEnd,
                _theme.scrimMaxAlpha, _theme.scrimMinAlpha));

            _leftWashTexture = TrackAsset(MakeLeftWashTexture("HubDecor_LeftWash", 256, 16));
            _leftHairlineTexture = TrackAsset(MakeLeftHairlineTexture("HubDecor_LeftHairline", 256));
            _bottomVignetteTexture = TrackAsset(MakeBottomVignetteTexture("HubDecor_BottomVignette", 8, 128, _theme.scrimColor));

            var circleTex = TrackAsset(MakeCircleTexture("HubDecor_PinCircle", 64, hollow: false));
            _pinCircleSprite = TrackAsset(Sprite.Create(circleTex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f));

            var ringTex = TrackAsset(MakeCircleTexture("HubDecor_PinRing", 64, hollow: true));
            _pinRingSprite = TrackAsset(Sprite.Create(ringTex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f));

            if (_theme.streamMaterial != null)
            {
                _leftStreamMaskTexture = TrackAsset(MakeLeftDataStreamMaskTexture("HubDecor_StreamMask", 256, 64));
                _runtimeStreamMaterial = TrackAsset(new Material(_theme.streamMaterial)
                {
                    name = "HubDecor_StreamMaterial_Runtime",
                    hideFlags = HideFlags.DontSave
                });
                _theme.ConfigureStreamMaterial?.Invoke(_runtimeStreamMaterial);
            }
        }

        private void BuildEditorialBackdrop(RectTransform root)
        {
            var scrimGo = new GameObject("BaseScrim", typeof(RectTransform), typeof(RawImage));
            scrimGo.transform.SetParent(root, false);
            Stretch((RectTransform)scrimGo.transform);
            _baseScrimImage = scrimGo.GetComponent<RawImage>();
            _baseScrimImage.texture = _leftScrimTexture;
            _baseScrimImage.color = Color.white;
            _baseScrimImage.raycastTarget = false;

            if (_runtimeStreamMaterial != null && _leftStreamMaskTexture != null)
            {
                var streamGo = new GameObject("DataStreamBackdrop", typeof(RectTransform), typeof(RawImage));
                streamGo.transform.SetParent(root, false);
                var dsRt = (RectTransform)streamGo.transform;
                dsRt.anchorMin = Vector2.zero;
                dsRt.anchorMax = new Vector2(Mathf.Clamp(_theme.streamWidthRatio, 0.35f, 1f), 1f);
                dsRt.pivot = new Vector2(0f, 0.5f);
                dsRt.offsetMin = Vector2.zero;
                dsRt.offsetMax = Vector2.zero;
                _dataStreamImage = streamGo.GetComponent<RawImage>();
                _dataStreamImage.texture = _leftStreamMaskTexture;
                _dataStreamImage.material = _runtimeStreamMaterial;
                _dataStreamImage.color = new Color(1f, 1f, 1f, _theme.streamOpacity);
                _dataStreamImage.raycastTarget = false;
            }
        }

        private void BuildSurfaceHierarchy(RectTransform root, bool isEditorial)
        {
            float safeLeft = ResolveSafeLeftCanvasInset(root);
            float colW = Mathf.Clamp(_theme.panelWidth, 320f, 560f);

            var surfaceGo = new GameObject(isEditorial ? "EditorialSurface" : "DockedCardSurface", typeof(RectTransform), typeof(CanvasGroup));
            surfaceGo.transform.SetParent(root, false);
            _surfaceRoot = (RectTransform)surfaceGo.transform;
            _surfaceCanvasGroup = surfaceGo.GetComponent<CanvasGroup>();

            if (isEditorial)
            {
                _surfaceRoot.anchorMin = new Vector2(0f, 0f);
                _surfaceRoot.anchorMax = new Vector2(0f, 1f);
                _surfaceRoot.pivot = new Vector2(0f, 0.5f);
                float leftX = Mathf.Max(_theme.editorialLeftMargin, safeLeft + 44f);
                _surfaceRoot.anchoredPosition = new Vector2(leftX, 0f);
                _surfaceRoot.sizeDelta = new Vector2(colW, -104f);
            }
            else
            {
                _surfaceRoot.anchorMin = new Vector2(1f, 0.5f);
                _surfaceRoot.anchorMax = new Vector2(1f, 0.5f);
                _surfaceRoot.pivot = new Vector2(1f, 0.5f);
                _surfaceRoot.anchoredPosition = new Vector2(-_theme.dockedCardMargin, 0f);
                _surfaceRoot.sizeDelta = new Vector2(colW, 920f);

                _dockedCardBackground = surfaceGo.AddComponent<Image>();
                _dockedCardBackground.color = _theme.cardBackground;
                _dockedCardBackground.raycastTarget = true;

                var borderGo = new GameObject("AccentTopRule", typeof(RectTransform), typeof(Image));
                borderGo.transform.SetParent(_surfaceRoot, false);
                var bRt = (RectTransform)borderGo.transform;
                bRt.anchorMin = new Vector2(0f, 1f);
                bRt.anchorMax = new Vector2(1f, 1f);
                bRt.pivot = new Vector2(0.5f, 1f);
                bRt.anchoredPosition = Vector2.zero;
                bRt.sizeDelta = new Vector2(0f, 3f);
                _dockedCardBorder = borderGo.GetComponent<Image>();
                _dockedCardBorder.color = _theme.accent;
                _dockedCardBorder.raycastTarget = false;
            }

            var vlg = surfaceGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = isEditorial ? new RectOffset(0, 0, 8, 8) : new RectOffset(20, 20, 20, 18);
            vlg.spacing = 10f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            BuildHeaderBlock(_surfaceRoot);
            CreateHairline(_surfaceRoot, isEditorial ? 290f : colW - 40f);
            BuildBannerBlock(_surfaceRoot);
            BuildSlotBlock(_surfaceRoot);
            CreateHairline(_surfaceRoot, isEditorial ? 240f : colW - 40f);
            BuildCategoryStrip(_surfaceRoot);
            BuildCatalogList(_surfaceRoot);
            CreateHairline(_surfaceRoot, isEditorial ? 240f : colW - 40f);
            BuildActionSection(_surfaceRoot);
            CreateHairline(_surfaceRoot, isEditorial ? 210f : colW - 40f);
            BuildFooterSection(_surfaceRoot);
        }

        private void BuildHeaderBlock(RectTransform parent)
        {
            var block = CreateVerticalContainer("HeaderBlock", parent, spacing: 3f);
            _eyebrowLabel = CreateLabel("Eyebrow", block, _theme.eyebrowText, _theme.eyebrowFontSize, _theme.accent, FontStyles.Bold);
            _eyebrowLabel.characterSpacing = 5.5f;
            SetPreferredHeight(_eyebrowLabel.gameObject, 20f);

            _titleLabel = CreateLabel("Title", block, _theme.Localize(_theme.titleText), _theme.titleFontSize, _theme.inkFocused, FontStyles.Bold);
            _titleLabel.characterSpacing = _theme.characterSpacing;
            _titleLabel.overflowMode = TextOverflowModes.Overflow;
            SetPreferredHeight(_titleLabel.gameObject, 58f);

            _telemetryLabel = CreateLabel("Telemetry", block, string.Empty, _theme.metaFontSize, _theme.inkSecondary, FontStyles.Normal);
            SetPreferredHeight(_telemetryLabel.gameObject, 22f);
        }

        private void BuildBannerBlock(RectTransform parent)
        {
            var bannerGo = new GameObject("StatusBanner", typeof(RectTransform), typeof(LayoutElement));
            bannerGo.transform.SetParent(parent, false);
            _bannerRoot = (RectTransform)bannerGo.transform;
            bannerGo.GetComponent<LayoutElement>().preferredHeight = 44f;

            var washGo = new GameObject("BannerWash", typeof(RectTransform), typeof(RawImage));
            washGo.transform.SetParent(_bannerRoot, false);
            Stretch((RectTransform)washGo.transform);
            _bannerWash = washGo.GetComponent<RawImage>();
            _bannerWash.texture = _leftWashTexture;
            _bannerWash.color = _theme.warningWashColor;
            _bannerWash.raycastTarget = false;

            var barGo = new GameObject("BannerBar", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(_bannerRoot, false);
            var barRt = (RectTransform)barGo.transform;
            barRt.anchorMin = new Vector2(0f, 0.12f);
            barRt.anchorMax = new Vector2(0f, 0.88f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.anchoredPosition = Vector2.zero;
            barRt.sizeDelta = new Vector2(3f, 0f);
            _bannerLeftBar = barGo.GetComponent<Image>();
            _bannerLeftBar.color = _theme.warningAccent;
            _bannerLeftBar.raycastTarget = false;

            _bannerLabel = CreateLabel("BannerText", _bannerRoot, string.Empty, _theme.metaFontSize, _theme.inkFocused, FontStyles.Normal);
            _bannerLabel.textWrappingMode = TextWrappingModes.Normal;
            Stretch(_bannerLabel.rectTransform, left: 16f, right: 8f, top: 4f, bottom: 4f);
            bannerGo.SetActive(false);
        }

        private void BuildSlotBlock(RectTransform parent)
        {
            var block = CreateVerticalContainer("SlotBlock", parent, spacing: 4f);
            var topRow = CreateHorizontalContainer("SlotHeaderRow", block, spacing: 8f, height: 34f);
            topRow.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;

            var titleCol = CreateHorizontalContainer("SlotIdentity", topRow, spacing: 10f, height: 34f);
            titleCol.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            titleCol.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _slotIndexLabel = CreateLabel("SlotIndex", titleCol, "01/01", _theme.metaFontSize, _theme.accent, FontStyles.Bold);
            _slotIndexLabel.characterSpacing = 2f;
            _slotIndexLabel.gameObject.AddComponent<LayoutElement>().preferredWidth = 58f;

            _slotTitleLabel = CreateLabel("SlotTitle", titleCol, "未选槽位", _theme.slotTitleFontSize, _theme.inkFocused, FontStyles.Bold);
            _slotTitleLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _prevSlotButton = CreateCompactStepButton("PrevSlot", topRow, "< [Q]", () => _viewModel?.SelectPreviousSlot());
            _nextSlotButton = CreateCompactStepButton("NextSlot", topRow, "[E] >", () => _viewModel?.SelectNextSlot());

            _slotOccupantLabel = CreateLabel("SlotOccupant", block, string.Empty, _theme.metaFontSize, _theme.inkSecondary, FontStyles.Normal);
            SetPreferredHeight(_slotOccupantLabel.gameObject, 22f);
        }

        private void BuildCategoryStrip(RectTransform parent)
        {
            _categoryRowRoot = CreateHorizontalContainer("CategoryStrip", parent, spacing: 18f, height: 34f);
            var hlg = _categoryRowRoot.GetComponent<HorizontalLayoutGroup>();
            hlg.childForceExpandWidth = false;
            hlg.childControlWidth = true;
        }

        private void BuildCatalogList(RectTransform parent)
        {
            var scrollGo = new GameObject("CatalogScroll", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D), typeof(LayoutElement));
            scrollGo.transform.SetParent(parent, false);
            var le = scrollGo.GetComponent<LayoutElement>();
            le.flexibleHeight = 1f;
            le.minHeight = 200f;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            var viewportRt = (RectTransform)viewportGo.transform;
            Stretch(viewportRt);

            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportRt, false);
            _catalogContentRoot = (RectTransform)contentGo.transform;
            _catalogContentRoot.anchorMin = new Vector2(0f, 1f);
            _catalogContentRoot.anchorMax = new Vector2(1f, 1f);
            _catalogContentRoot.pivot = new Vector2(0.5f, 1f);
            _catalogContentRoot.anchoredPosition = Vector2.zero;
            _catalogContentRoot.sizeDelta = Vector2.zero;

            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 4f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.viewport = viewportRt;
            scroll.content = _catalogContentRoot;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 28f;
        }

        private void BuildActionSection(RectTransform parent)
        {
            var section = CreateVerticalContainer("ActionSection", parent, spacing: 6f);
            var editRow = CreateHorizontalContainer("EditOpsRow", section, spacing: 6f, height: 38f);
            _flipWidget = CreateEditorialRowWidget("FlipBtn", editRow, "翻转", string.Empty, 38f, _theme.actionFontSize, 12f, 20f, _theme.accent, _theme.focusWashColor, () => _viewModel?.FlipSelected());
            _variantWidget = CreateEditorialRowWidget("VariantBtn", editRow, "配色", string.Empty, 38f, _theme.actionFontSize, 12f, 20f, _theme.accent, _theme.focusWashColor, () => _viewModel?.CycleVariantSelected());
            _removeWidget = CreateEditorialRowWidget("RemoveBtn", editRow, "收起", string.Empty, 38f, _theme.actionFontSize, 12f, 20f, _theme.dangerAccent, _theme.focusWashColor, () => _viewModel?.RemoveSelected());
            _undoWidget = CreateEditorialRowWidget("UndoBtn", editRow, "撤销", string.Empty, 38f, _theme.actionFontSize, 12f, 20f, _theme.accent, _theme.focusWashColor, () => _viewModel?.Undo());
            _redoWidget = CreateEditorialRowWidget("RedoBtn", editRow, "重做", string.Empty, 38f, _theme.actionFontSize, 12f, 20f, _theme.accent, _theme.focusWashColor, () => _viewModel?.Redo());

            _staticRows.Add(_flipWidget);
            _staticRows.Add(_variantWidget);
            _staticRows.Add(_removeWidget);
            _staticRows.Add(_undoWidget);
            _staticRows.Add(_redoWidget);

            _festivalModeWidget = CreateEditorialRowWidget(
                "FestivalModeBtn", section, "节日装扮", string.Empty, 42f, _theme.actionFontSize + 1f, 16f, 22f,
                _theme.warningAccent, _theme.warningWashColor, () => _viewModel?.CycleFestivalOverlayMode(), isWarning: true);
            _staticRows.Add(_festivalModeWidget);

            _quickActionRowRoot = CreateHorizontalContainer("QuickActionsRow", section, spacing: 8f, height: 38f);
            _quickActionRowRoot.gameObject.SetActive(false);
        }

        private void BuildFooterSection(RectTransform parent)
        {
            var footer = CreateVerticalContainer("FooterSection", parent, spacing: 6f);
            var btnRow = CreateHorizontalContainer("FooterButtons", footer, spacing: 14f, height: 48f);
            _commitWidget = CreateEditorialRowWidget(
                "CommitBtn", btnRow, _theme.Localize(_theme.commitButtonText), string.Empty, 48f,
                _theme.footerFontSize, 18f, 28f, _theme.accent, _theme.focusWashColor, () => _viewModel?.CommitAndClose());
            _commitWidget.IsHighlightedState = true;

            _cancelWidget = CreateEditorialRowWidget(
                "CancelBtn", btnRow, _theme.Localize(_theme.cancelButtonText), "[ESC]", 48f,
                _theme.footerFontSize - 2f, 16f, 24f, _theme.inkFocused, _theme.focusWashColor, () => _viewModel?.CancelAndClose());

            _staticRows.Add(_commitWidget);
            _staticRows.Add(_cancelWidget);

            _toastLabel = CreateLabel("Toast", footer, string.Empty, _theme.metaFontSize, _theme.inkSubtle, FontStyles.Normal);
            SetPreferredHeight(_toastLabel.gameObject, 22f);
        }

        #endregion

        #region State Rendering

        private void RenderState(HubEditorViewState state)
        {
            if (state == null || !_chromeBuilt) return;

            UpdateSpatialControllers(state);

            if (ActiveLayoutStyle == HubEditorLayoutStyle.BottomVisualDock)
            {
                RenderBottomDockState(state);
            }
            else
            {
                RenderLegacySidePanelState(state);
            }
        }

        private void UpdateSpatialControllers(HubEditorViewState state)
        {
            if (state.IsReadOnly)
            {
                _highlighter?.Hide();
                _gridVisualizer?.Hide();
                _selectionHighlighter?.Clear();
                _ghostPreview?.Hide();
                return;
            }

            // 1. Universal 2D/2.5D/3D placement grid & green/red footprint tile overlay
            _gridVisualizer?.UpdateGrid(_roomBinding, _viewModel.Room, state);

            // 2. World slot reticle highlight (used in Slot mode; in Zone mode the footprint tile & selection bracket lead)
            if (state.TargetKind == HubEditorTargetKind.Slot && state.HasSelectedSlot && !state.IsOverviewCameraMode)
                _highlighter?.ShowSlot(_roomBinding, state.SelectedSlot);
            else
                _highlighter?.Hide();

            // 3. Real-time selected object visual highlight (non-destructive MPB pulse + 3D corner brackets)
            SyncSelectionHighlighter(state);

            // 4. Camera framing focus / overview sync (I09: Track mode frames target position, never unrelated Slot!)
            if (_cameraController != null)
            {
                string focusKey;
                if (state.IsOverviewCameraMode)
                {
                    focusKey = "__overview__";
                }
                else if (state.TargetKind == HubEditorTargetKind.Zone)
                {
                    focusKey = $"zone:{state.SelectedZone.ZoneId}";
                }
                else if (state.TargetKind == HubEditorTargetKind.Track && state.HasSelectedTrack)
                {
                    focusKey = $"track:{state.SelectedTrack.TrackId}:{state.GridCursorPosition.X:F1},{state.GridCursorPosition.Y:F1},{state.GridCursorPosition.Z:F1}";
                }
                else if (state.TargetKind == HubEditorTargetKind.AttachedSurface && state.HasSelectedSurfaceParent)
                {
                    focusKey = $"surface:{state.SelectedSurfaceParent.ParentPlacementId}";
                }
                else if (state.TargetKind == HubEditorTargetKind.Slot && state.HasSelectedSlot)
                {
                    focusKey = $"slot:{state.SelectedSlot.SlotId}";
                }
                else
                {
                    focusKey = "__overview__";
                }

                if (!string.Equals(_lastCameraFocusKey, focusKey, StringComparison.Ordinal))
                {
                    _lastCameraFocusKey = focusKey;
                    if (state.IsOverviewCameraMode || state.TargetKind == HubEditorTargetKind.Zone)
                    {
                        _cameraController.FocusOverview(_roomBinding, _viewModel.Room);
                    }
                    else if (state.TargetKind == HubEditorTargetKind.Track && state.HasSelectedTrack)
                    {
                        if (_cameraController is IHubDecorationTargetCameraController trackTargetCam && _roomBinding?.RootTransform != null)
                        {
                            Vector3 trackWorld = _roomBinding.RootTransform.TransformPoint(state.GridCursorPosition.ToUnity());
                            trackTargetCam.FocusWorldPosition(_roomBinding, trackWorld);
                        }
                        else
                        {
                            _cameraController.FocusOverview(_roomBinding, _viewModel.Room);
                        }
                    }
                    else if (state.TargetKind == HubEditorTargetKind.AttachedSurface && state.HasSelectedSurfaceParent)
                    {
                        if (_cameraController is IHubDecorationTargetCameraController surfaceTargetCam &&
                            _boundDecorationSession != null &&
                            _boundDecorationSession.TryResolveAttachedSurfaceMount(state.SelectedSurfaceParent.ParentPlacementId, out Transform parentTf, out Vector3 surfOff) &&
                            parentTf != null)
                        {
                            surfaceTargetCam.FocusWorldPosition(_roomBinding, parentTf.TransformPoint(surfOff));
                        }
                        else
                        {
                            _cameraController.FocusOverview(_roomBinding, _viewModel.Room);
                        }
                    }
                    else if (state.TargetKind == HubEditorTargetKind.Slot && state.HasSelectedSlot)
                    {
                        _cameraController.FocusSlot(_roomBinding, state.SelectedSlot);
                    }
                    else
                    {
                        _cameraController.FocusOverview(_roomBinding, _viewModel.Room);
                    }
                }
            }

            // 5. Live translucent Ghost Preview when hovering a card (works identically on Slots AND Grid Zones!)
            if (_ghostPreview != null)
            {
                if (!string.IsNullOrEmpty(state.HoveredDecorationId))
                {
                    bool canPlace = true;
                    for (int i = 0; i < state.VisibleItems.Count; i++)
                    {
                        if (string.Equals(state.VisibleItems[i].DecorationId, state.HoveredDecorationId, StringComparison.OrdinalIgnoreCase))
                        {
                            canPlace = state.VisibleItems[i].CanPlace;
                            break;
                        }
                    }

                    if (state.TargetKind == HubEditorTargetKind.Zone && state.HasSelectedZone)
                    {
                        bool zoneValid = canPlace && state.GridCursorValidation.IsValid;
                        _ghostPreview.ShowGhostAtPose(
                            _roomBinding,
                            HubPlacementKind.Zone,
                            state.SelectedZone.ZoneId,
                            new HubLocalPose(state.GridCursorPosition, state.GridCursorEuler, HubVec3.One, state.HoverPreviewFlipX),
                            state.SelectedZone.Orientation,
                            state.HoveredDecorationId,
                            zoneValid);
                    }
                    else if (state.TargetKind == HubEditorTargetKind.Track && state.HasSelectedTrack)
                    {
                        bool trackValid = canPlace && state.GridCursorValidation.IsValid;
                        HubLocalPose trackPose = state.SelectedPlacement != null && state.SelectedPlacement.Kind == HubPlacementKind.Track
                            ? new HubLocalPose(state.SelectedPlacement.LocalPose.Position, state.SelectedPlacement.LocalPose.EulerAngles, HubVec3.One, state.HoverPreviewFlipX)
                            : new HubLocalPose(state.GridCursorPosition, state.GridCursorEuler, HubVec3.One, false);
                        _ghostPreview.ShowGhostAtPose(
                            _roomBinding,
                            HubPlacementKind.Track,
                            state.SelectedTrack.TrackId,
                            trackPose,
                            HubZoneOrientation.FloorXZ,
                            state.HoveredDecorationId,
                            trackValid);
                    }
                    else if (state.TargetKind == HubEditorTargetKind.AttachedSurface && state.HasSelectedSurfaceParent)
                    {
                        // F4: Anchor tabletop ghost directly to the live mounted parent's surface transform!
                        HubLocalPose surfPose = state.SelectedPlacement != null && state.SelectedPlacement.Kind == HubPlacementKind.AttachedSurface
                            ? new HubLocalPose(state.SelectedPlacement.LocalPose.Position, state.SelectedPlacement.LocalPose.EulerAngles, HubVec3.One, state.HoverPreviewFlipX)
                            : new HubLocalPose(new HubVec3(state.GridCursorPosition.X, 0f, state.GridCursorPosition.Z), state.GridCursorEuler, HubVec3.One, false);

                        if (_boundDecorationSession != null &&
                            _ghostPreview is IHubDecorationTransformGhostPreview tfGhost &&
                            _boundDecorationSession.TryResolveAttachedSurfaceMount(
                                state.SelectedSurfaceParent.ParentPlacementId,
                                out Transform surfParent,
                                out Vector3 surfOffset))
                        {
                            tfGhost.ShowGhostOnTransform(
                                surfParent,
                                surfOffset,
                                state.SelectedSurfaceParent.ParentPlacementId,
                                surfPose,
                                HubZoneOrientation.FloorXZ,
                                state.HoveredDecorationId,
                                canPlace);
                        }
                        else
                        {
                            _ghostPreview.ShowGhostAtPose(
                                _roomBinding,
                                HubPlacementKind.AttachedSurface,
                                state.SelectedSurfaceParent.ParentPlacementId,
                                surfPose,
                                HubZoneOrientation.FloorXZ,
                                state.HoveredDecorationId,
                                canPlace);
                        }
                    }
                    else if (state.TargetKind == HubEditorTargetKind.Slot && state.HasSelectedSlot)
                    {
                        // PlaceInSelectedSlot always places at HubLocalPose.Identity (FlipX=false).
                        _ghostPreview.ShowGhost(_roomBinding, state.SelectedSlot, state.HoveredDecorationId, canPlace);
                    }
                    else
                    {
                        _ghostPreview.Hide();
                    }
                }
                else
                {
                    _ghostPreview.Hide();
                }
            }
        }

        private void SyncSelectionHighlighter(HubEditorViewState state)
        {
            if (_selectionHighlighter == null) return;
            if (state == null || state.IsReadOnly || state.IsOverviewCameraMode || state.SelectedPlacement == null)
            {
                _selectionHighlighter.Clear();
                return;
            }

            GameObject mounted = ResolveMountedInstanceForPlacement(state.SelectedPlacement.PlacementId);
            if (mounted == null)
            {
                _selectionHighlighter.Clear();
                return;
            }

            bool invalidPreview = (state.HasMovePreview && !state.MovePreviewValid) ||
                                  (state.TargetKind == HubEditorTargetKind.Zone && !state.GridCursorValidation.IsValid);
            Color highlightColor = _theme != null ? _theme.validFootprintColor : new Color(0.14f, 0.92f, 0.68f, 1f);
            _selectionHighlighter.HighlightTarget(mounted, highlightColor, invalidPreview);
        }

        private GameObject ResolveMountedInstanceForPlacement(string placementId)
        {
            if (string.IsNullOrEmpty(placementId) || _mountedInstancesProvider == null)
                return null;
            var map = _mountedInstancesProvider();
            if (map == null || map.Count == 0)
                return null;
            if (map.TryGetValue("personal:" + placementId, out GameObject go) && go != null)
                return go;
            if (map.TryGetValue(placementId, out go) && go != null)
                return go;
            return null;
        }

        private void RenderLegacySidePanelState(HubEditorViewState state)
        {
            bool ro = state.IsReadOnly;
            _eyebrowLabel.text = ro ? _theme.Localize(_theme.readOnlyEyebrowText) : _theme.Localize(_theme.eyebrowText);
            _eyebrowLabel.color = ro ? _theme.warningAccent : _theme.accent;
            _telemetryLabel.text = $"已摆放 {state.PlacedCount}/{state.MaxPlacementCount}  ·  负荷 {state.BudgetUsed}/{state.MaxComplexityBudget}";

            if (ro)
            {
                _bannerRoot.gameObject.SetActive(true);
                _bannerLeftBar.color = _theme.accent;
                _bannerWash.color = _theme.focusWashColor;
                _bannerLabel.text = _theme.Localize(_theme.readOnlyBannerText);
            }
            else if (state.HasSelectedSlot && state.SelectedSlot.IsSuspendedByFestival)
            {
                _bannerRoot.gameObject.SetActive(true);
                _bannerLeftBar.color = _theme.warningAccent;
                _bannerWash.color = _theme.warningWashColor;
                string festName = _viewModel != null
                    ? _viewModel.LocalizeFestivalLabel(state.SelectedSlot.BlockingFestivalId)
                    : HubDecorationEditorViewModel.TranslateFestivalLabel(state.SelectedSlot.BlockingFestivalId);
                if (string.IsNullOrEmpty(festName)) festName = "节日";
                _bannerLabel.text = $"{festName}主景暂代展示 · 个人装饰完好保留";
            }
            else
            {
                _bannerRoot.gameObject.SetActive(false);
            }

            if (state.TargetKind == HubEditorTargetKind.Zone && state.HasSelectedZone)
            {
                var z = state.SelectedZone;
                _slotIndexLabel.text = $"{z.Index + 1:00}/{z.TotalCount:00}";
                _slotIndexLabel.color = _theme.accent;
                _slotTitleLabel.text = string.IsNullOrEmpty(z.DisplayName) ? z.ZoneId : z.DisplayName;
                if (state.SelectedPlacement != null)
                {
                    string variantSuffix = string.IsNullOrEmpty(state.SelectedPlacement.VariantId)
                        ? string.Empty
                        : $" · {(_viewModel != null ? _viewModel.LocalizeVariantLabel(state.SelectedPlacement.VariantId) : HubDecorationEditorViewModel.TranslateVariantLabel(state.SelectedPlacement.VariantId))}";
                    string flipSuffix = state.SelectedPlacement.LocalPose.FlipX ? " · 翻转" : string.Empty;
                    _slotOccupantLabel.text = $"当前：{ResolveDisplayName(state, state.SelectedPlacement.DecorationId)}{variantSuffix}{flipSuffix} ({state.CoordinateReadout})";
                }
                else
                {
                    _slotOccupantLabel.text = $"当前网格：{state.CoordinateReadout}（点选下方装饰摆放）";
                }
            }
            else if (state.TargetKind == HubEditorTargetKind.Track && state.HasSelectedTrack)
            {
                var tr = state.SelectedTrack;
                _slotIndexLabel.text = $"{tr.Index + 1:00}/{tr.TotalCount:00}";
                _slotIndexLabel.color = _theme.accent;
                _slotTitleLabel.text = string.IsNullOrEmpty(tr.DisplayName) ? tr.TrackId : tr.DisplayName;
                _slotOccupantLabel.text = state.SelectedPlacement != null
                    ? $"当前：{ResolveDisplayName(state, state.SelectedPlacement.DecorationId)} ({state.CoordinateReadout})"
                    : $"轨道位置：{state.CoordinateReadout}（点选下方装饰摆放）";
            }
            else if (state.TargetKind == HubEditorTargetKind.AttachedSurface && state.HasSelectedSurfaceParent)
            {
                var sp = state.SelectedSurfaceParent;
                _slotIndexLabel.text = "台面";
                _slotIndexLabel.color = _theme.accent;
                _slotTitleLabel.text = $"叠放：{sp.DisplayName}";
                _slotOccupantLabel.text = state.SelectedPlacement != null
                    ? $"当前子件：{ResolveDisplayName(state, state.SelectedPlacement.DecorationId)} ({state.CoordinateReadout})"
                    : $"台面坐标：{state.CoordinateReadout}（点选下方摆件叠放）";
            }
            else if (state.HasSelectedSlot)
            {
                var slot = state.SelectedSlot;
                _slotIndexLabel.text = $"{slot.Index + 1:00}/{slot.TotalCount:00}";
                _slotIndexLabel.color = slot.IsSuspendedByFestival ? _theme.warningAccent : _theme.accent;
                _slotTitleLabel.text = string.IsNullOrEmpty(slot.DisplayName) ? slot.SlotId : slot.DisplayName;

                if (slot.Occupant != null)
                {
                    string variantSuffix = string.IsNullOrEmpty(slot.Occupant.VariantId)
                        ? string.Empty
                        : $" · {(_viewModel != null ? _viewModel.LocalizeVariantLabel(slot.Occupant.VariantId) : HubDecorationEditorViewModel.TranslateVariantLabel(slot.Occupant.VariantId))}";
                    string flipSuffix = slot.Occupant.LocalPose.FlipX ? " · 翻转" : string.Empty;
                    _slotOccupantLabel.text = $"当前：{ResolveDisplayName(state, slot.Occupant.DecorationId)}{variantSuffix}{flipSuffix}";
                }
                else
                {
                    _slotOccupantLabel.text = "当前：空槽位（点选下方装饰摆放）";
                }
            }
            else
            {
                _slotIndexLabel.text = "00/00";
                _slotTitleLabel.text = "无可用位置";
                _slotOccupantLabel.text = string.Empty;
            }

            RebuildCategories(_categoryRowRoot, state);
            RebuildCatalogRows(state);

            SetRowInteractable(_flipWidget, state.CanFlip);
            SetRowInteractable(_variantWidget, state.CanCycleVariant);
            SetRowInteractable(_removeWidget, state.CanRemove);
            SetRowInteractable(_undoWidget, state.CanUndo);
            SetRowInteractable(_redoWidget, state.CanRedo);

            _festivalModeWidget.PrimaryLabel.text = "节日装扮";
            _festivalModeWidget.SecondaryLabel.text = FormatFestivalModeShort(state.FestivalOverlayMode);
            SetRowInteractable(_festivalModeWidget, state.CanChangeFestivalMode);

            RebuildQuickActions(state);

            _commitWidget.Root.gameObject.SetActive(state.CanCommit);
            _cancelWidget.PrimaryLabel.text = ro
                ? _theme.Localize(_theme.closeReadOnlyButtonText)
                : _theme.Localize(_theme.cancelButtonText);
            _toastLabel.text = state.ToastMessage;

            WireKeyboardNavigation();
            SnapAllRowVisuals();
        }

        private static string FormatFestivalModeShort(HubFestivalOverlayMode mode) => mode switch
        {
            HubFestivalOverlayMode.AtmosphereOnly => "仅氛围",
            HubFestivalOverlayMode.Off => "关闭",
            _ => "开启"
        };

        private string ResolveDisplayName(HubEditorViewState state, string decorationId)
        {
            if (_viewModel?.Catalog != null &&
                _viewModel.Catalog.TryGet(decorationId, out DecorationSpec spec) &&
                !string.IsNullOrEmpty(spec.DisplayName))
            {
                return spec.DisplayName;
            }
            if (!string.IsNullOrEmpty(decorationId) && decorationId.StartsWith("festival:", StringComparison.OrdinalIgnoreCase))
            {
                int lastColon = decorationId.LastIndexOf(':');
                string shortName = lastColon >= 0 && lastColon + 1 < decorationId.Length
                    ? decorationId.Substring(lastColon + 1)
                    : decorationId;
                return $"节日景物 · {shortName}";
            }
            return decorationId ?? string.Empty;
        }

        private void RebuildCategories(RectTransform targetRow, HubEditorViewState state)
        {
            if (targetRow == null) return;

            var sigBuilder = new System.Text.StringBuilder(64);
            for (int i = 0; i < state.Categories.Count; i++)
            {
                if (i > 0) sigBuilder.Append('|');
                sigBuilder.Append(state.Categories[i]);
            }
            string sig = sigBuilder.ToString();

            // Fast in-place update when category tabs are structurally unchanged — eliminates
            // per-interaction destroy/rebuild layout jitter and preserves EventSystem hover state.
            if (ReferenceEquals(_categoryTabsOwnerRow, targetRow) &&
                string.Equals(_categoryTabsSignature, sig, StringComparison.Ordinal) &&
                _categoryTabs.Count == state.Categories.Count)
            {
                bool allAlive = true;
                for (int i = 0; i < _categoryTabs.Count; i++)
                {
                    if (_categoryTabs[i] == null || _categoryTabs[i].Label == null || _categoryTabs[i].Underline == null)
                    {
                        allAlive = false;
                        break;
                    }
                }
                if (allAlive)
                {
                    for (int i = 0; i < _categoryTabs.Count; i++)
                    {
                        bool active = i == state.SelectedCategoryIndex;
                        var tab = _categoryTabs[i];
                        tab.IsActive = active;
                        tab.Label.color = active ? _theme.inkFocused : _theme.inkSecondary;
                        tab.Label.fontStyle = active ? FontStyles.Bold : FontStyles.Normal;
                        tab.Underline.color = active ? _theme.accent : Color.clear;
                    }
                    return;
                }
            }

            for (int i = targetRow.childCount - 1; i >= 0; i--)
                DestroyUnityObject(targetRow.GetChild(i).gameObject);
            _categoryTabs.Clear();
            _categoryTabsOwnerRow = targetRow;
            _categoryTabsSignature = sig;

            for (int i = 0; i < state.Categories.Count; i++)
            {
                int idx = i;
                bool active = idx == state.SelectedCategoryIndex;
                var tabGo = new GameObject($"Cat_{idx}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
                tabGo.transform.SetParent(targetRow, false);

                tabGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
                var btn = tabGo.GetComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.onClick.AddListener(() => _viewModel?.SelectCategory(idx));

                var label = CreateLabel("Label", (RectTransform)tabGo.transform, state.Categories[idx], _theme.sectionFontSize, active ? _theme.inkFocused : _theme.inkSecondary, active ? FontStyles.Bold : FontStyles.Normal);
                label.alignment = TextAlignmentOptions.Center;
                label.overflowMode = TextOverflowModes.Overflow;
                Stretch(label.rectTransform, bottom: 4f);

                var le = tabGo.GetComponent<LayoutElement>();
                float tabWidth = Mathf.Max(52f, state.Categories[idx].Length * 18f + 16f);
                le.minWidth = tabWidth;
                le.preferredWidth = tabWidth;
                le.preferredHeight = 32f;

                var lineGo = new GameObject("Underline", typeof(RectTransform), typeof(Image));
                lineGo.transform.SetParent(tabGo.transform, false);
                var lrt = (RectTransform)lineGo.transform;
                lrt.anchorMin = new Vector2(0.08f, 0f);
                lrt.anchorMax = new Vector2(0.92f, 0f);
                lrt.pivot = new Vector2(0.5f, 0f);
                lrt.anchoredPosition = Vector2.zero;
                lrt.sizeDelta = new Vector2(0f, 2f);
                var underline = lineGo.GetComponent<Image>();
                underline.color = active ? _theme.accent : Color.clear;
                underline.raycastTarget = false;

                _categoryTabs.Add(new CategoryTabWidget
                {
                    Button = btn,
                    Label = label,
                    Underline = underline,
                    IsActive = active
                });
                ApplyUiLayer(tabGo);
            }
        }

        private void RebuildCatalogRows(HubEditorViewState state)
        {
            ClearHoverRelays(_catalogRows);
            for (int i = _catalogContentRoot.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_catalogContentRoot.GetChild(i).gameObject);
            _catalogRows.Clear();

            for (int i = 0; i < state.VisibleItems.Count; i++)
            {
                var item = state.VisibleItems[i];
                string decorationId = item.DecorationId;
                string badge = item.IsEquippedInSelectedSlot
                    ? "已摆放"
                    : (!item.IsUnlocked
                        ? "未解锁"
                        : (!item.IsTagCompatible
                            ? "位置不符"
                            : (item.IsInfiniteStock ? "∞" : $"×{item.RemainingCount}")));

                var row = CreateEditorialRowWidget(
                    $"Item_{i}",
                    _catalogContentRoot,
                    item.DisplayName,
                    badge,
                    height: 46f,
                    fontSize: _theme.itemFontSize,
                    baseLabelInset: 18f,
                    maxBarHeight: 26f,
                    accentColor: _theme.accent,
                    washColor: _theme.focusWashColor,
                    onClick: () => _viewModel?.PlaceInActiveTarget(decorationId));

                row.IsHighlightedState = item.IsEquippedInSelectedSlot;
                SetRowInteractable(row, item.CanPlace);
                _catalogRows.Add(row);
            }
        }

        private void RebuildQuickActions(HubEditorViewState state)
        {
            ClearHoverRelays(_quickActionRows);
            for (int i = _quickActionRowRoot.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_quickActionRowRoot.GetChild(i).gameObject);
            _quickActionRows.Clear();

            bool hasActions = state.QuickActions != null && state.QuickActions.Count > 0;
            _quickActionRowRoot.gameObject.SetActive(hasActions);
            if (!hasActions) return;

            for (int i = 0; i < state.QuickActions.Count; i++)
            {
                var act = state.QuickActions[i];
                string actionId = act.ActionId;
                var row = CreateEditorialRowWidget(
                    $"Quick_{i}",
                    _quickActionRowRoot,
                    act.Label,
                    string.Empty,
                    height: 38f,
                    fontSize: _theme.actionFontSize,
                    baseLabelInset: 12f,
                    maxBarHeight: 20f,
                    accentColor: _theme.accent,
                    washColor: _theme.focusWashColor,
                    onClick: () => _viewModel?.ExecuteQuickAction(actionId));

                bool canRun = !act.RequiresWriteAuthority || !state.IsReadOnly;
                SetRowInteractable(row, canRun);
                _quickActionRows.Add(row);
            }
        }

        private void WireKeyboardNavigation()
        {
            var chain = new List<Selectable>();
            for (int i = 0; i < _catalogRows.Count; i++)
                if (_catalogRows[i].Button != null && _catalogRows[i].Button.interactable)
                    chain.Add(_catalogRows[i].Button);
            if (_festivalModeWidget?.Button != null && _festivalModeWidget.Button.interactable)
                chain.Add(_festivalModeWidget.Button);
            if (_commitWidget?.Button != null && _commitWidget.Root.gameObject.activeSelf && _commitWidget.Button.interactable)
                chain.Add(_commitWidget.Button);
            if (_cancelWidget?.Button != null && _cancelWidget.Button.interactable)
                chain.Add(_cancelWidget.Button);

            for (int i = 0; i < chain.Count; i++)
            {
                var nav = new Navigation { mode = Navigation.Mode.Explicit };
                nav.selectOnUp = i > 0 ? chain[i - 1] : chain[chain.Count - 1];
                nav.selectOnDown = i + 1 < chain.Count ? chain[i + 1] : chain[0];
                nav.selectOnLeft = _prevSlotButton;
                nav.selectOnRight = _nextSlotButton;
                chain[i].navigation = nav;
            }
        }

        #endregion

        #region Editorial Motion & Visuals

        private void PlayEnterMotion(bool snapIfNotPlaying)
        {
            if (snapIfNotPlaying)
            {
                _enterElapsed = 1f;
                _enterAnimating = false;
                ApplyEnterPose(1f);
                return;
            }

            _enterElapsed = 0f;
            _enterAnimating = true;
            ApplyEnterPose(0f);
        }

        private void ApplyEnterPose(float norm)
        {
            float ease = 1f - Mathf.Pow(1f - Mathf.Clamp01(norm), 3f);
            if (_baseScrimImage != null)
            {
                Color c = _baseScrimImage.color;
                c.a = ease;
                _baseScrimImage.color = c;
            }
            if (_dataStreamImage != null)
            {
                Color c = _dataStreamImage.color;
                c.a = _theme.streamOpacity * ease;
                _dataStreamImage.color = c;
            }
            if (_surfaceCanvasGroup != null)
                _surfaceCanvasGroup.alpha = ease;
            if (_bottomDockCanvasGroup != null)
                _bottomDockCanvasGroup.alpha = ease;
        }

        private void TickRowList(List<EditorialRowWidget> rows, float step)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row == null || row.Root == null || !row.Root.gameObject.activeInHierarchy)
                    continue;
                float target = (row.IsHovered || row.IsSelected)
                    ? 1f
                    : (row.IsHighlightedState ? 0.55f : 0f);
                if (Mathf.Abs(row.HoverBlend - target) > 0.001f)
                {
                    row.HoverBlend = Mathf.Lerp(row.HoverBlend, target, step);
                    ApplyEditorialRowVisual(row);
                }
            }
        }

        private void SnapAllRowVisuals()
        {
            SnapRowList(_catalogRows);
            SnapRowList(_staticRows);
            SnapRowList(_quickActionRows);
        }

        private void SnapRowList(List<EditorialRowWidget> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row == null) continue;
                row.HoverBlend = (row.IsHovered || row.IsSelected) ? 1f : (row.IsHighlightedState ? 0.55f : 0f);
                ApplyEditorialRowVisual(row);
            }
        }

        private void SetRowInteractable(EditorialRowWidget row, bool interactable)
        {
            if (row == null) return;
            row.IsInteractable = interactable;
            if (row.Button != null)
                row.Button.interactable = interactable;
            if (!interactable)
            {
                row.IsHovered = false;
                row.IsSelected = false;
            }
            ApplyEditorialRowVisual(row);
        }

        private void ApplyEditorialRowVisual(EditorialRowWidget row)
        {
            if (row == null) return;
            float b = row.IsInteractable ? Mathf.Clamp01(row.HoverBlend) : (row.IsHighlightedState ? 0.35f : 0f);

            if (row.PrimaryLabel != null)
            {
                Color disabledColor = new Color(_theme.inkSecondary.r, _theme.inkSecondary.g, _theme.inkSecondary.b, 0.38f);
                row.PrimaryLabel.color = row.IsInteractable
                    ? Color.Lerp(row.IdleTextColor, _theme.inkFocused, b)
                    : disabledColor;
                row.PrimaryLabel.rectTransform.offsetMin = new Vector2(Mathf.Lerp(row.BaseLabelInset, row.BaseLabelInset + 7f, b), 0f);
            }

            if (row.SecondaryLabel != null)
            {
                Color secColor = row.IsHighlightedState
                    ? _theme.accent
                    : (row.IsWarning ? _theme.warningAccent : _theme.inkSecondary);
                if (!row.IsInteractable && !row.IsHighlightedState)
                    secColor.a *= 0.45f;
                row.SecondaryLabel.color = secColor;
            }

            if (row.FocusWash != null)
            {
                Color wash = row.WashColor;
                wash.a *= b;
                row.FocusWash.color = wash;
            }

            if (row.LeftBar != null)
            {
                Color bar = row.AccentColor;
                bar.a = b;
                row.LeftBar.color = bar;
                row.LeftBar.rectTransform.sizeDelta = new Vector2(3f, Mathf.Lerp(8f, row.MaxBarHeight, b));
            }
        }

        #endregion

        #region UI Primitive Builders & Procedural Textures

        private EditorialRowWidget CreateEditorialRowWidget(
            string name,
            RectTransform parent,
            string primaryText,
            string secondaryText,
            float height,
            float fontSize,
            float baseLabelInset,
            float maxBarHeight,
            Color accentColor,
            Color washColor,
            Action onClick,
            bool isWarning = false)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;

            var le = go.GetComponent<LayoutElement>();
            le.preferredHeight = height;
            le.flexibleWidth = 1f;

            var hit = go.GetComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            hit.raycastTarget = true;

            var btn = go.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            if (onClick != null)
                btn.onClick.AddListener(() => onClick());

            var washGo = new GameObject("FocusWash", typeof(RectTransform), typeof(RawImage));
            washGo.transform.SetParent(rt, false);
            Stretch((RectTransform)washGo.transform);
            var wash = washGo.GetComponent<RawImage>();
            wash.texture = _leftWashTexture;
            wash.color = Color.clear;
            wash.raycastTarget = false;

            var barGo = new GameObject("LeftBar", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(rt, false);
            var barRt = (RectTransform)barGo.transform;
            barRt.anchorMin = new Vector2(0f, 0.5f);
            barRt.anchorMax = new Vector2(0f, 0.5f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.anchoredPosition = Vector2.zero;
            barRt.sizeDelta = new Vector2(3f, 8f);
            var leftBar = barGo.GetComponent<Image>();
            leftBar.color = Color.clear;
            leftBar.raycastTarget = false;

            var primary = CreateLabel("Label", rt, primaryText, fontSize, _theme.inkIdle, FontStyles.Normal);
            primary.alignment = TextAlignmentOptions.MidlineLeft;
            primary.textWrappingMode = TextWrappingModes.NoWrap;
            primary.overflowMode = TextOverflowModes.Ellipsis;
            primary.enableAutoSizing = true;
            primary.fontSizeMin = Mathf.Max(12f, fontSize - 5f);
            primary.fontSizeMax = fontSize;
            Stretch(primary.rectTransform, left: baseLabelInset, right: (!string.IsNullOrEmpty(secondaryText) || isWarning) ? 86f : 8f);

            TMP_Text secondary = null;
            if (!string.IsNullOrEmpty(secondaryText) || isWarning)
            {
                secondary = CreateLabel("Meta", rt, secondaryText, _theme.metaFontSize, _theme.inkSecondary, FontStyles.Normal);
                secondary.alignment = TextAlignmentOptions.MidlineRight;
                secondary.textWrappingMode = TextWrappingModes.NoWrap;
                Stretch(secondary.rectTransform, left: 8f, right: 10f);
            }

            var widget = new EditorialRowWidget
            {
                Button = btn,
                Root = rt,
                FocusWash = wash,
                LeftBar = leftBar,
                PrimaryLabel = primary,
                SecondaryLabel = secondary,
                AccentColor = accentColor,
                WashColor = washColor,
                IdleTextColor = _theme.inkIdle,
                BaseLabelInset = baseLabelInset,
                MaxBarHeight = maxBarHeight,
                IsWarning = isWarning
            };

            var relay = go.AddComponent<HoverRelay>();
            relay.OnHoverChanged = h => { widget.IsHovered = h && widget.IsInteractable; };
            relay.OnSelectChanged = s => { widget.IsSelected = s && widget.IsInteractable; };
            widget.Relay = relay;

            ApplyEditorialRowVisual(widget);
            ApplyUiLayer(go);
            return widget;
        }

        private Button CreateCompactStepButton(string name, RectTransform parent, string text, Action onClick, float width = 58f, float height = 30f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var le = go.GetComponent<LayoutElement>();
            le.minWidth = width;
            le.preferredWidth = width;
            le.preferredHeight = height;

            var hit = go.GetComponent<Image>();
            hit.color = new Color(1f, 1f, 1f, 0.06f);

            var btn = go.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            if (onClick != null)
                btn.onClick.AddListener(() => onClick());

            var label = CreateLabel("Label", (RectTransform)go.transform, text, _theme.metaFontSize, _theme.inkIdle, FontStyles.Normal);
            label.alignment = TextAlignmentOptions.Center;
            label.overflowMode = TextOverflowModes.Overflow;
            Stretch(label.rectTransform);
            return btn;
        }

        private void CreateHairline(RectTransform parent, float width)
        {
            var go = new GameObject("Hairline", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var le = go.GetComponent<LayoutElement>();
            le.preferredHeight = 1f;
            le.preferredWidth = width;
            var img = go.GetComponent<RawImage>();
            img.texture = _leftHairlineTexture;
            img.color = _theme.hairlineColor;
            img.raycastTarget = false;
        }

        private TMP_Text CreateLabel(string name, RectTransform parent, string text, float fontSize, Color color, FontStyles style)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset font = _theme != null && _theme.font != null
                ? _theme.font
                : (TMP_Settings.instance != null ? TMP_Settings.defaultFontAsset : null);
            if (font != null)
                tmp.font = font;
            tmp.text = text ?? string.Empty;
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.fontStyle = style;
            tmp.alignment = TextAlignmentOptions.MidlineLeft;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static RectTransform CreateVerticalContainer(string name, RectTransform parent, float spacing)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup));
            go.transform.SetParent(parent, false);
            var vlg = go.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = spacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            return (RectTransform)go.transform;
        }

        private static RectTransform CreateHorizontalContainer(string name, RectTransform parent, float spacing, float height)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().preferredHeight = height;
            var hlg = go.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            return (RectTransform)go.transform;
        }

        private static void SetPreferredHeight(GameObject go, float height)
        {
            var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.preferredHeight = height;
        }

        private static void Stretch(RectTransform rt, float left = 0f, float right = 0f, float top = 0f, float bottom = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        private float ResolveSafeLeftCanvasInset(RectTransform canvasRt)
        {
            var parentRt = transform.parent as RectTransform;
            if (parentRt != null && parentRt.anchorMin.x > 0.001f)
                return 0f;
            if (Screen.width <= 0)
                return 0f;
            float ratio = Mathf.Clamp01(Screen.safeArea.xMin / Screen.width);
            float refWidth = canvasRt != null && canvasRt.rect.width > 1f ? canvasRt.rect.width : 1920f;
            return ratio * refWidth;
        }

        private Camera ResolveWorldCamera()
        {
            var provider = _worldCameraProvider ?? _theme?.WorldCameraProvider;
            Camera cam = provider != null ? provider() : null;
            return cam != null ? cam : Camera.main;
        }

        private T TrackAsset<T>(T asset) where T : UnityEngine.Object
        {
            if (asset != null)
            {
                asset.hideFlags = HideFlags.DontSave;
                _ownedAssets.Add(asset);
            }
            return asset;
        }

        private static void DestroyUnityObject(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying)
            {
                // Detach & deactivate GameObjects synchronously BEFORE deferred Destroy() so
                // HorizontalLayoutGroup/VerticalLayoutGroup/RectTransform never count old + new
                // children on the same frame (eliminates 1-frame layout explosion/jitter).
                if (obj is GameObject go)
                {
                    go.SetActive(false);
                    if (go.transform.parent != null)
                        go.transform.SetParent(null, false);
                }
                Destroy(obj);
            }
            else
            {
                DestroyImmediate(obj);
            }
        }

        private static float SmoothStepEdge(float edge0, float edge1, float x)
        {
            if (Mathf.Approximately(edge0, edge1)) return x >= edge1 ? 1f : 0f;
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Texture2D MakeLeftScrimTexture(string name, int w, int h, Color baseColor, float solidStop, float fadeEnd, float maxAlpha, float minAlpha)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Color32 rgb = baseColor;
            float span = Mathf.Max(0.05f, fadeEnd - solidStop);
            var px = new Color32[w * h];
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w;
                float t = Mathf.Clamp01((u - solidStop) / span);
                float smooth = t * t * (3f - 2f * t);
                float a = Mathf.Lerp(maxAlpha, minAlpha, smooth);
                var c = new Color32(rgb.r, rgb.g, rgb.b, (byte)Mathf.RoundToInt(a * 255f));
                for (int y = 0; y < h; y++)
                    px[y * w + x] = c;
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeBottomVignetteTexture(string name, int w, int h, Color baseColor)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Color32 rgb = baseColor;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h; // 0 = bottom, 1 = top
                float a = Mathf.Pow(1f - v, 1.75f) * 0.62f;
                var c = new Color32(rgb.r, rgb.g, rgb.b, (byte)Mathf.RoundToInt(a * 255f));
                for (int x = 0; x < w; x++)
                    px[y * w + x] = c;
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeCircleTexture(string name, int size, bool hollow)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var px = new Color32[size * size];
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - half) / half;
                    float dy = (y + 0.5f - half) / half;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = hollow
                        ? SmoothStepEdge(0.68f, 0.76f, dist) * (1f - SmoothStepEdge(0.88f, 0.96f, dist))
                        : (1f - SmoothStepEdge(0.84f, 0.96f, dist));
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeLeftDataStreamMaskTexture(string name, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;
                float vertEdge = SmoothStepEdge(0f, 0.10f, v) * SmoothStepEdge(1f, 0.90f, v);
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float leftEdge = SmoothStepEdge(0f, 0.02f, u);
                    float horiz;
                    if (u <= 0.07f)
                        horiz = 0.38f;
                    else if (u <= 0.28f)
                    {
                        float s = SmoothStepEdge(0.07f, 0.16f, u) * (1f - SmoothStepEdge(0.22f, 0.30f, u));
                        horiz = Mathf.Lerp(0.36f, 0.22f, s);
                    }
                    else if (u <= 0.68f)
                    {
                        float s = SmoothStepEdge(0.28f, 0.68f, u);
                        horiz = Mathf.Lerp(0.36f, 0.10f, s);
                    }
                    else
                    {
                        float s = SmoothStepEdge(0.68f, 1.00f, u);
                        horiz = Mathf.Lerp(0.10f, 0f, s);
                    }
                    float a = Mathf.Clamp01(horiz * leftEdge * vertEdge);
                    px[y * w + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeLeftWashTexture(string name, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var px = new Color32[w * h];
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w;
                float a = Mathf.Pow(1f - u, 1.85f);
                var c = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                for (int y = 0; y < h; y++)
                    px[y * w + x] = c;
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        private static Texture2D MakeLeftHairlineTexture(string name, int w)
        {
            var tex = new Texture2D(w, 2, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var px = new Color32[w * 2];
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w;
                float a = Mathf.Pow(1f - u, 1.35f);
                var c = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                px[x] = c;
                px[w + x] = c;
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        #endregion
    }
}
