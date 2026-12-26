using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.UI
{
    public sealed partial class HubDecorationEditorPanel
    {
        private sealed class WorldGridPointerCatcher : MonoBehaviour, IPointerDownHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerUpHandler
        {
            public Action<PointerEventData> OnDown;
            public Action<PointerEventData> OnDragBegin;
            public Action<PointerEventData> OnDragMove;
            public Action<PointerEventData> OnDragDone;
            public Action<PointerEventData> OnUp;

            public void OnPointerDown(PointerEventData eventData) => OnDown?.Invoke(eventData);
            public void OnBeginDrag(PointerEventData eventData) => OnDragBegin?.Invoke(eventData);
            public void OnDrag(PointerEventData eventData) => OnDragMove?.Invoke(eventData);
            public void OnEndDrag(PointerEventData eventData) => OnDragDone?.Invoke(eventData);
            public void OnPointerUp(PointerEventData eventData) => OnUp?.Invoke(eventData);

            public void ClearCallbacks()
            {
                OnDown = null;
                OnDragBegin = null;
                OnDragMove = null;
                OnDragDone = null;
                OnUp = null;
            }
        }

        private sealed class TopPillButton
        {
            public string Key;
            public Button Button;
            public Image Background;
            public Image AccentBar;
            public TMP_Text Label;
            public HoverRelay Relay;
            public bool IsActive;
            public bool IsHovered;
            public bool IsPrimary;
            public bool IsWarning;
            public bool IsInteractable = true;
        }

        private sealed class CatalogCardWidget
        {
            public string DecorationId;
            public Button Button;
            public RectTransform Root;
            public Image Background;
            public Image BorderTop;
            public Image BorderGlow;
            public Image ThumbnailImage;
            public TMP_Text TitleLabel;
            public TMP_Text BadgeLabel;
            public Image BadgeBg;
            public GameObject SeasonalTag;
            public HoverRelay Relay;
            public bool IsEquipped;
            public bool IsHovered;
            public bool IsInteractable;
            public bool IsUnlocked;
            public int BoundThumbnailGeneration;
        }

        private sealed class WorldSlotPinWidget
        {
            public string Key;
            public bool IsZonePlacement;
            public bool IsTrackPlacement;
            public bool IsSurfacePlacement;
            public string SlotId;
            public string PlacementId;
            public string ZoneId;
            public HubVec3 ZoneLocalPos;
            public HubZoneOrientation ZoneOrientation;
            public bool IsSelected;
            public bool IsDedicatedFestival;
            public bool IsOccupied;
            public bool IsHovered;
            public bool UseValidGreenAccent;
            public RectTransform Root;
            public Button Button;
            public Image OuterRing;
            public Image CoreCircle;
            public GameObject OccupiedDotRoot;
            public GameObject FestivalDiamondRoot;
            public TMP_Text GlyphLabel;
            public GameObject NameTagRoot;
            public TMP_Text NameTagLabel;
            public HoverRelay Relay;
            public Action OnClickAction;
        }

        // BottomVisualDock chrome roots
        private CanvasGroup _bottomDockCanvasGroup;
        private WorldGridPointerCatcher _worldGridCatcher;
        private RawImage _bottomVignetteImage;
        private RectTransform _worldPinsLayer;
        private RectTransform _worldContextBarRoot;
        private RectTransform _topBarRoot;
        private RectTransform _bottomDockRoot;
        private RectTransform _visitorBannerRoot;

        // Top floating bar widgets
        private TMP_Text _topTitleLabel;
        private TMP_Text _topLoadLabel;
        private Image _topLoadFillBar;
        private RectTransform _zonePillRow;
        private GameObject _zoneDivider;
        private TopPillButton _topGridPill;
        private RectTransform _presetPillRow;
        private TopPillButton _topFestivalPill;
        private TopPillButton _topUndoPill;
        private TopPillButton _topRedoPill;
        private TopPillButton _topCameraModePill;
        private TopPillButton _topCancelPill;
        private TopPillButton _topCommitPill;

        // Bottom dock widgets
        private RectTransform _dockCategoryRow;
        private TMP_Text _dockSlotCaption;
        private TMP_Text _dockToastLabel;
        private Button _dockPrevSlotBtn;
        private Button _dockNextSlotBtn;
        private TopPillButton _dockAddNewPill;
        private RectTransform _cardContentRoot;
        private GameObject _dockEmptyStateRoot;
        private TMP_Text _dockEmptyStateLabel;

        // Floating world context bar (near selected prop)
        private TMP_Text _ctxTitleLabel;
        private GameObject _ctxSuspendNoteRoot;
        private TMP_Text _ctxSuspendNoteLabel;
        private GameObject _ctxNudgeRowRoot;
        private TopPillButton _ctxMoveLeftPill;
        private TopPillButton _ctxMoveRightPill;
        private TopPillButton _ctxMoveSecNegPill;
        private TopPillButton _ctxMoveSecPosPill;
        private TopPillButton _ctxMoveVertDownPill;
        private TopPillButton _ctxMoveVertUpPill;
        private TopPillButton _ctxRotatePill;
        private TopPillButton _ctxRotateAxisPill;
        private TopPillButton _ctxFlipPill;
        private TopPillButton _ctxVariantPill;
        private TopPillButton _ctxStackPill;
        private TopPillButton _ctxRemovePill;

        // Active pointer drag transaction state (enforces pointer ownership, grab offset & single Undo)
        private bool _isDraggingPlacement;
        private int _dragPointerId = int.MinValue;
        private string _dragPlacementId = string.Empty;
        private string _dragZoneId = string.Empty;
        private HubEditSession _dragSession;
        private Vector3 _dragGrabOffsetLocal;
        private float _dragPlaneElevationY;
        private bool _dragMoved;
        private bool _dragLastTargetValid;

        // Visitor minimal banner (RemoteReadOnly)
        private TMP_Text _visitorTitleLabel;
        private GameObject _visitorFestivalChip;
        private TMP_Text _visitorFestivalLabel;
        private TMP_Text _visitorSubLabel;
        private TopPillButton _visitorCopyPill;
        private TopPillButton _visitorClosePill;

        // Dynamic lists
        private readonly List<TopPillButton> _zonePills = new List<TopPillButton>();
        private string _zonePillsSignature = string.Empty;
        private readonly List<TopPillButton> _presetPills = new List<TopPillButton>();
        private string _presetPillsSignature = string.Empty;
        private readonly List<TopPillButton> _staticTopPills = new List<TopPillButton>();
        private readonly List<CatalogCardWidget> _catalogCards = new List<CatalogCardWidget>();
        private readonly List<WorldSlotPinWidget> _worldPinWidgets = new List<WorldSlotPinWidget>();
        private readonly List<Renderer> _pinBoundsScratch = new List<Renderer>(8);
        private float _pinPulseTime;

        private void ClearBottomDockLists()
        {
            _worldGridCatcher?.ClearCallbacks();
            _worldGridCatcher = null;
            for (int i = 0; i < _zonePills.Count; i++) _zonePills[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _presetPills.Count; i++) _presetPills[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _staticTopPills.Count; i++) _staticTopPills[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _catalogCards.Count; i++) _catalogCards[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _worldPinWidgets.Count; i++) _worldPinWidgets[i]?.Relay?.ClearCallbacks();
            _zonePills.Clear();
            _zonePillsSignature = string.Empty;
            _presetPills.Clear();
            _presetPillsSignature = string.Empty;
            _staticTopPills.Clear();
            _catalogCards.Clear();
            _worldPinWidgets.Clear();
            _bottomDockCanvasGroup = null;
            _bottomVignetteImage = null;
            _worldPinsLayer = null;
            _worldContextBarRoot = null;
            _topBarRoot = null;
            _bottomDockRoot = null;
            _visitorBannerRoot = null;
        }

        private void BuildBottomDockChrome(RectTransform root)
        {
            var hostGo = new GameObject("BottomDockWorkbench", typeof(RectTransform), typeof(CanvasGroup));
            hostGo.transform.SetParent(root, false);
            var hostRt = (RectTransform)hostGo.transform;
            Stretch(hostRt);
            _bottomDockCanvasGroup = hostGo.GetComponent<CanvasGroup>();

            // -1. Full-viewport transparent plane-raycast catcher (BEHIND all UI chrome & pins)
            //     Enables zero-collider direct click & drag on any FloorXZ / WallXY / WallZY grid plane!
            var catcherGo = new GameObject("WorldGridPointerCatcher", typeof(RectTransform), typeof(Image), typeof(WorldGridPointerCatcher));
            catcherGo.transform.SetParent(hostRt, false);
            Stretch((RectTransform)catcherGo.transform);
            var catcherImg = catcherGo.GetComponent<Image>();
            catcherImg.color = new Color(0f, 0f, 0f, 0f);
            catcherImg.raycastTarget = true;
            _worldGridCatcher = catcherGo.GetComponent<WorldGridPointerCatcher>();
            _worldGridCatcher.OnDown = HandleWorldGridPointerDown;
            _worldGridCatcher.OnDragBegin = HandleWorldGridPointerDrag;
            _worldGridCatcher.OnDragMove = HandleWorldGridPointerDrag;
            _worldGridCatcher.OnDragDone = HandleWorldGridPointerEndDrag;
            _worldGridCatcher.OnUp = HandleWorldGridPointerUp;

            // 0. Subtle bottom-only floor vignette (leaves top 76% of the room bright and 100% unobstructed!)
            var vigGo = new GameObject("BottomVignette", typeof(RectTransform), typeof(RawImage));
            vigGo.transform.SetParent(hostRt, false);
            var vigRt = (RectTransform)vigGo.transform;
            vigRt.anchorMin = new Vector2(0f, 0f);
            vigRt.anchorMax = new Vector2(1f, 0f);
            vigRt.pivot = new Vector2(0.5f, 0f);
            vigRt.anchoredPosition = Vector2.zero;
            vigRt.sizeDelta = new Vector2(0f, _theme.bottomDockHeight + 76f);
            _bottomVignetteImage = vigGo.GetComponent<RawImage>();
            _bottomVignetteImage.texture = _bottomVignetteTexture;
            _bottomVignetteImage.color = Color.white;
            _bottomVignetteImage.raycastTarget = false;

            // 1. In-world clickable pins layer (Zone placements + Slots)
            var pinsGo = new GameObject("WorldSlotPinsLayer", typeof(RectTransform));
            pinsGo.transform.SetParent(hostRt, false);
            _worldPinsLayer = (RectTransform)pinsGo.transform;
            Stretch(_worldPinsLayer);

            // 2. Floating world-space contextual action bar (with X/Y/Z nudge, rotate, flip, variant, remove)
            BuildWorldContextBar(hostRt);

            // 3. Compact Top Floating Bar
            BuildTopFloatingBar(hostRt);

            // 4. Bottom Horizontal Visual Card Dock
            BuildBottomVisualDockBar(hostRt);

            // 5. Minimal Top Visitor Pill (used exclusively in RemoteReadOnly)
            BuildVisitorMinimalBanner(hostRt);
        }

        private void BuildTopFloatingBar(RectTransform parent)
        {
            var barGo = new GameObject("TopFloatingBar", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(parent, false);
            _topBarRoot = (RectTransform)barGo.transform;
            _topBarRoot.anchorMin = new Vector2(0f, 1f);
            _topBarRoot.anchorMax = new Vector2(1f, 1f);
            _topBarRoot.pivot = new Vector2(0.5f, 1f);
            _topBarRoot.offsetMin = new Vector2(36f, -16f - _theme.topBarHeight);
            _topBarRoot.offsetMax = new Vector2(-36f, -16f);

            var bg = barGo.GetComponent<Image>();
            bg.color = _theme.cardBackground;
            bg.raycastTarget = true;

            AddAccentEdge(_topBarRoot, top: true, height: 2f, _theme.accent);
            AddAccentEdge(_topBarRoot, top: false, height: 1f, _theme.hairlineColor);

            var hlg = barGo.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(12, 12, 7, 7);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            // Left: Title + crisp visual load meter (fixed minWidth so layout never crushes or jitters)
            var leftAccent = new GameObject("TitleBar", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            leftAccent.transform.SetParent(_topBarRoot, false);
            leftAccent.GetComponent<Image>().color = _theme.accent;
            var accentLe = leftAccent.GetComponent<LayoutElement>();
            accentLe.minWidth = 3f;
            accentLe.preferredWidth = 3f;

            _topTitleLabel = CreateLabel("Title", _topBarRoot, _theme.Localize(_theme.titleText), 20f, _theme.inkFocused, FontStyles.Bold);
            _topTitleLabel.overflowMode = TextOverflowModes.Overflow;
            var titleLe = _topTitleLabel.gameObject.AddComponent<LayoutElement>();
            titleLe.minWidth = 76f;
            titleLe.preferredWidth = 92f;

            var loadGroup = new GameObject("LoadMeter", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            loadGroup.transform.SetParent(_topBarRoot, false);
            var loadLe = loadGroup.GetComponent<LayoutElement>();
            loadLe.minWidth = 132f;
            loadLe.preferredWidth = 168f;
            var loadVlg = loadGroup.GetComponent<VerticalLayoutGroup>();
            loadVlg.spacing = 3f;
            loadVlg.childAlignment = TextAnchor.MiddleLeft;
            loadVlg.childControlWidth = true;
            loadVlg.childControlHeight = true;
            loadVlg.childForceExpandWidth = true;
            loadVlg.childForceExpandHeight = false;

            _topLoadLabel = CreateLabel("LoadText", (RectTransform)loadGroup.transform, "已摆 0/24 · 负荷 0/48", 13.5f, _theme.inkFocused, FontStyles.Normal);
            _topLoadLabel.overflowMode = TextOverflowModes.Overflow;
            SetPreferredHeight(_topLoadLabel.gameObject, 20f);

            var meterBgGo = new GameObject("MeterTrack", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            meterBgGo.transform.SetParent(loadGroup.transform, false);
            meterBgGo.GetComponent<LayoutElement>().preferredHeight = 4f;
            meterBgGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.16f);

            var fillGo = new GameObject("MeterFill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(meterBgGo.transform, false);
            var fillRt = (RectTransform)fillGo.transform;
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0.25f, 1f);
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            _topLoadFillBar = fillGo.GetComponent<Image>();
            _topLoadFillBar.color = _theme.accent;
            _topLoadFillBar.raycastTarget = false;

            AddFlexSpacer(_topBarRoot);

            // Zone plane quick-switchers + Grid toggle (shown automatically whenever the room declares Zones!)
            var zoneRowGo = new GameObject("ZoneRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            zoneRowGo.transform.SetParent(_topBarRoot, false);
            _zonePillRow = (RectTransform)zoneRowGo.transform;
            var zhlg = zoneRowGo.GetComponent<HorizontalLayoutGroup>();
            zhlg.spacing = 6f;
            zhlg.childAlignment = TextAnchor.MiddleCenter;
            zhlg.childControlWidth = true;
            zhlg.childControlHeight = true;
            zhlg.childForceExpandWidth = false;
            zhlg.childForceExpandHeight = true;
            zoneRowGo.GetComponent<LayoutElement>().preferredHeight = 36f;

            _topGridPill = CreateTopPillButton("GridTogglePill", _topBarRoot, "网格 · 开", 86f, () => _viewModel?.ToggleGridVisible());
            _staticTopPills.Add(_topGridPill);

            _zoneDivider = AddVerticalDivider(_topBarRoot);

            // Layout Preset slots (方案 1 / 方案 2 / 方案 3)
            var presetRowGo = new GameObject("PresetRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            presetRowGo.transform.SetParent(_topBarRoot, false);
            _presetPillRow = (RectTransform)presetRowGo.transform;
            var phlg = presetRowGo.GetComponent<HorizontalLayoutGroup>();
            phlg.spacing = 6f;
            phlg.childAlignment = TextAnchor.MiddleCenter;
            phlg.childControlWidth = true;
            phlg.childControlHeight = true;
            phlg.childForceExpandWidth = false;
            phlg.childForceExpandHeight = true;
            presetRowGo.GetComponent<LayoutElement>().preferredHeight = 36f;

            AddVerticalDivider(_topBarRoot);

            _topFestivalPill = CreateTopPillButton("FestivalPill", _topBarRoot, "节日装扮 · 开", 132f, () => _viewModel?.CycleFestivalOverlayMode(), isWarning: true);
            _staticTopPills.Add(_topFestivalPill);

            AddFlexSpacer(_topBarRoot);

            // Right: Undo / Redo / Camera Mode / Cancel / Save & Exit
            _topUndoPill = CreateTopPillButton("UndoPill", _topBarRoot, "撤销", 56f, () => _viewModel?.Undo());
            _topRedoPill = CreateTopPillButton("RedoPill", _topBarRoot, "重做", 56f, () => _viewModel?.Redo());
            _topCameraModePill = CreateTopPillButton("CameraPill", _topBarRoot, "全景视角", 92f, () => _viewModel?.ToggleOverviewCameraMode());
            AddVerticalDivider(_topBarRoot);
            _topCancelPill = CreateTopPillButton("CancelPill", _topBarRoot, _theme.Localize(_theme.cancelButtonText), 64f, () => _viewModel?.CancelAndClose());
            _topCommitPill = CreateTopPillButton("CommitPill", _topBarRoot, _theme.Localize(_theme.commitButtonText), 98f, () => _viewModel?.CommitAndClose(), isPrimary: true);

            _staticTopPills.Add(_topUndoPill);
            _staticTopPills.Add(_topRedoPill);
            _staticTopPills.Add(_topCameraModePill);
            _staticTopPills.Add(_topCancelPill);
            _staticTopPills.Add(_topCommitPill);
        }

        private void BuildBottomVisualDockBar(RectTransform parent)
        {
            var dockGo = new GameObject("BottomVisualDock", typeof(RectTransform), typeof(Image));
            dockGo.transform.SetParent(parent, false);
            _bottomDockRoot = (RectTransform)dockGo.transform;
            _bottomDockRoot.anchorMin = new Vector2(0f, 0f);
            _bottomDockRoot.anchorMax = new Vector2(1f, 0f);
            _bottomDockRoot.pivot = new Vector2(0.5f, 0f);
            _bottomDockRoot.offsetMin = new Vector2(36f, 14f);
            _bottomDockRoot.offsetMax = new Vector2(-36f, 14f + _theme.bottomDockHeight);

            var bg = dockGo.GetComponent<Image>();
            bg.color = _theme.cardBackground;
            bg.raycastTarget = true;

            AddAccentEdge(_bottomDockRoot, top: true, height: 2f, _theme.accent);
            AddAccentEdge(_bottomDockRoot, top: false, height: 1f, _theme.hairlineColor);

            var vlg = dockGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(16, 16, 8, 8);
            vlg.spacing = 6f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            // Dock Header Strip: Category Tabs (left) + Toast + Active Target/Coordinate Caption & Q/E Steppers (right)
            var headerGo = new GameObject("DockHeader", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            headerGo.transform.SetParent(_bottomDockRoot, false);
            headerGo.GetComponent<LayoutElement>().preferredHeight = 34f;
            var hhlg = headerGo.GetComponent<HorizontalLayoutGroup>();
            hhlg.spacing = 12f;
            hhlg.childAlignment = TextAnchor.MiddleLeft;
            hhlg.childControlWidth = true;
            hhlg.childControlHeight = true;
            hhlg.childForceExpandWidth = false;
            hhlg.childForceExpandHeight = true;

            var catRowGo = new GameObject("DockCategoryRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            catRowGo.transform.SetParent(headerGo.transform, false);
            _dockCategoryRow = (RectTransform)catRowGo.transform;
            var chlg = catRowGo.GetComponent<HorizontalLayoutGroup>();
            chlg.spacing = 14f;
            chlg.childAlignment = TextAnchor.MiddleLeft;
            chlg.childControlWidth = true;
            chlg.childControlHeight = true;
            chlg.childForceExpandWidth = false;
            chlg.childForceExpandHeight = true;

            AddFlexSpacer((RectTransform)headerGo.transform);

            _dockToastLabel = CreateLabel("DockToast", (RectTransform)headerGo.transform, string.Empty, 13.5f, _theme.warningAccent, FontStyles.Bold);
            _dockToastLabel.alignment = TextAlignmentOptions.MidlineRight;
            _dockToastLabel.overflowMode = TextOverflowModes.Ellipsis;
            var toastLe = _dockToastLabel.gameObject.AddComponent<LayoutElement>();
            toastLe.minWidth = 160f;
            toastLe.preferredWidth = 270f;

            _dockSlotCaption = CreateLabel("SlotCaption", (RectTransform)headerGo.transform, "摆放区域", 14f, _theme.inkFocused, FontStyles.Bold);
            _dockSlotCaption.alignment = TextAlignmentOptions.MidlineRight;
            _dockSlotCaption.overflowMode = TextOverflowModes.Ellipsis;
            var captionLe = _dockSlotCaption.gameObject.AddComponent<LayoutElement>();
            captionLe.minWidth = 200f;
            captionLe.preferredWidth = 280f;

            _dockPrevSlotBtn = CreateCompactStepButton("DockPrevSlot", (RectTransform)headerGo.transform, "< Q", () => _viewModel?.SelectPreviousSlot(), width: 46f, height: 26f);
            _dockNextSlotBtn = CreateCompactStepButton("DockNextSlot", (RectTransform)headerGo.transform, "E >", () => _viewModel?.SelectNextSlot(), width: 46f, height: 26f);
            _dockAddNewPill = CreateTopPillButton("DockAddNew", (RectTransform)headerGo.transform, "+ 新增", 64f, () => _viewModel?.StartPlaceNewOnActiveTarget());
            _staticTopPills.Add(_dockAddNewPill);
            _dockAddNewPill.Button.gameObject.SetActive(false);

            var divGo = new GameObject("DockDivider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            divGo.transform.SetParent(_bottomDockRoot, false);
            divGo.GetComponent<LayoutElement>().preferredHeight = 1f;
            var divImg = divGo.GetComponent<Image>();
            divImg.color = new Color(1f, 1f, 1f, 0.10f);
            divImg.raycastTarget = false;

            // Horizontal Scrollable Card Strip
            var scrollGo = new GameObject("CardCarousel", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D), typeof(LayoutElement));
            scrollGo.transform.SetParent(_bottomDockRoot, false);
            var sle = scrollGo.GetComponent<LayoutElement>();
            sle.flexibleHeight = 1f;
            sle.preferredHeight = _theme.cardHeight + 6f;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            var vpRt = (RectTransform)viewportGo.transform;
            Stretch(vpRt);

            var contentGo = new GameObject("CardContent", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(vpRt, false);
            _cardContentRoot = (RectTransform)contentGo.transform;
            _cardContentRoot.anchorMin = new Vector2(0f, 0f);
            _cardContentRoot.anchorMax = new Vector2(0f, 1f);
            _cardContentRoot.pivot = new Vector2(0f, 0.5f);
            _cardContentRoot.anchoredPosition = Vector2.zero;
            _cardContentRoot.sizeDelta = Vector2.zero;

            var cardHlg = contentGo.GetComponent<HorizontalLayoutGroup>();
            cardHlg.spacing = 12f;
            cardHlg.padding = new RectOffset(2, 16, 2, 2);
            cardHlg.childAlignment = TextAnchor.MiddleLeft;
            cardHlg.childControlWidth = false;
            cardHlg.childControlHeight = false;
            cardHlg.childForceExpandWidth = false;
            cardHlg.childForceExpandHeight = false;

            var csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.viewport = vpRt;
            scroll.content = _cardContentRoot;
            scroll.horizontal = true;
            scroll.vertical = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32f;

            _dockEmptyStateRoot = new GameObject("DockEmptyState", typeof(RectTransform));
            _dockEmptyStateRoot.transform.SetParent(scrollGo.transform, false);
            Stretch((RectTransform)_dockEmptyStateRoot.transform);
            _dockEmptyStateLabel = CreateLabel("EmptyText", (RectTransform)_dockEmptyStateRoot.transform, string.Empty, 16f, _theme.inkSecondary, FontStyles.Normal);
            _dockEmptyStateLabel.alignment = TextAlignmentOptions.Center;
            Stretch(_dockEmptyStateLabel.rectTransform);
            _dockEmptyStateRoot.SetActive(false);
        }

        private void BuildWorldContextBar(RectTransform parent)
        {
            var barGo = new GameObject("WorldContextActionBar", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            barGo.transform.SetParent(parent, false);
            _worldContextBarRoot = (RectTransform)barGo.transform;
            _worldContextBarRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _worldContextBarRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _worldContextBarRoot.pivot = new Vector2(0.5f, 0f);
            _worldContextBarRoot.sizeDelta = new Vector2(390f, 102f);

            var bg = barGo.GetComponent<Image>();
            bg.color = new Color(_theme.cardBackground.r, _theme.cardBackground.g, _theme.cardBackground.b, 0.94f);
            bg.raycastTarget = true;

            AddAccentEdge(_worldContextBarRoot, top: true, height: 2f, _theme.validFootprintColor);

            var vlg = barGo.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(12, 12, 8, 8);
            vlg.spacing = 6f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var csf = barGo.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _ctxTitleLabel = CreateLabel("CtxTitle", _worldContextBarRoot, string.Empty, 13.5f, _theme.inkFocused, FontStyles.Bold);
            _ctxTitleLabel.alignment = TextAlignmentOptions.Center;
            _ctxTitleLabel.overflowMode = TextOverflowModes.Ellipsis;
            _ctxTitleLabel.enableAutoSizing = true;
            _ctxTitleLabel.fontSizeMin = 11.5f;
            _ctxTitleLabel.fontSizeMax = 13.5f;
            var ctxTitleLe = _ctxTitleLabel.gameObject.AddComponent<LayoutElement>();
            ctxTitleLe.minWidth = 340f;
            ctxTitleLe.preferredWidth = 340f;
            ctxTitleLe.preferredHeight = 20f;

            _ctxSuspendNoteRoot = new GameObject("CtxSuspendNote", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            _ctxSuspendNoteRoot.transform.SetParent(_worldContextBarRoot, false);
            _ctxSuspendNoteRoot.GetComponent<LayoutElement>().preferredHeight = 22f;
            _ctxSuspendNoteRoot.GetComponent<Image>().color = _theme.warningWashColor;
            _ctxSuspendNoteLabel = CreateLabel("SuspendText", (RectTransform)_ctxSuspendNoteRoot.transform, string.Empty, 12f, _theme.warningAccent, FontStyles.Normal);
            _ctxSuspendNoteLabel.alignment = TextAlignmentOptions.Center;
            Stretch(_ctxSuspendNoteLabel.rectTransform, left: 6f, right: 6f);
            _ctxSuspendNoteRoot.SetActive(false);

            // Row 1 (Zone mode): Directional + Z-depth / Y-height grid nudge buttons
            _ctxNudgeRowRoot = new GameObject("CtxNudgeRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            _ctxNudgeRowRoot.transform.SetParent(_worldContextBarRoot, false);
            _ctxNudgeRowRoot.GetComponent<LayoutElement>().preferredHeight = 30f;
            var nhlg = _ctxNudgeRowRoot.GetComponent<HorizontalLayoutGroup>();
            nhlg.spacing = 6f;
            nhlg.childAlignment = TextAnchor.MiddleCenter;
            nhlg.childControlWidth = true;
            nhlg.childControlHeight = true;
            nhlg.childForceExpandWidth = false;
            nhlg.childForceExpandHeight = true;

            _ctxMoveLeftPill = CreateTopPillButton("CtxMoveLeft", (RectTransform)_ctxNudgeRowRoot.transform, "左 ←", 62f, () => _viewModel?.MoveSelectedByGridDelta(-1, 0));
            _ctxMoveRightPill = CreateTopPillButton("CtxMoveRight", (RectTransform)_ctxNudgeRowRoot.transform, "→ 右", 62f, () => _viewModel?.MoveSelectedByGridDelta(+1, 0));
            _ctxMoveSecNegPill = CreateTopPillButton("CtxMoveSecNeg", (RectTransform)_ctxNudgeRowRoot.transform, "前 Z-", 72f, () => _viewModel?.MoveSelectedByGridDelta(0, -1));
            _ctxMoveSecPosPill = CreateTopPillButton("CtxMoveSecPos", (RectTransform)_ctxNudgeRowRoot.transform, "后 Z+", 72f, () => _viewModel?.MoveSelectedByGridDelta(0, +1));
            _ctxMoveVertDownPill = CreateTopPillButton("CtxMoveVertDown", (RectTransform)_ctxNudgeRowRoot.transform, "降 Y-", 68f, () => _viewModel?.MoveSelectedByGridDelta(0, 0, -1));
            _ctxMoveVertUpPill = CreateTopPillButton("CtxMoveVertUp", (RectTransform)_ctxNudgeRowRoot.transform, "升 Y+", 68f, () => _viewModel?.MoveSelectedByGridDelta(0, 0, +1));

            _staticTopPills.Add(_ctxMoveLeftPill);
            _staticTopPills.Add(_ctxMoveRightPill);
            _staticTopPills.Add(_ctxMoveSecNegPill);
            _staticTopPills.Add(_ctxMoveSecPosPill);
            _staticTopPills.Add(_ctxMoveVertDownPill);
            _staticTopPills.Add(_ctxMoveVertUpPill);
            _ctxNudgeRowRoot.SetActive(false);

            // Row 2: Transform & style actions (Rotate / Flip / Variant / Remove)
            var btnRow = new GameObject("CtxButtons", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            btnRow.transform.SetParent(_worldContextBarRoot, false);
            btnRow.GetComponent<LayoutElement>().preferredHeight = 32f;
            var hlg = btnRow.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            _ctxRotatePill = CreateTopPillButton("CtxRotate", (RectTransform)btnRow.transform, "旋转", 66f, () => _viewModel?.RotateSelectedStep());
            _ctxRotateAxisPill = CreateTopPillButton("CtxRotateAxis", (RectTransform)btnRow.transform, "轴 Y", 54f, () => _viewModel?.CycleFree3DRotationAxis());
            _ctxFlipPill = CreateTopPillButton("CtxFlip", (RectTransform)btnRow.transform, "翻转", 66f, () => _viewModel?.FlipSelected());
            _ctxVariantPill = CreateTopPillButton("CtxVariant", (RectTransform)btnRow.transform, "配色", 110f, () => _viewModel?.CycleVariantSelected());
            _ctxStackPill = CreateTopPillButton("CtxStack", (RectTransform)btnRow.transform, "台面叠放", 84f, () =>
            {
                if (_viewModel?.State?.SelectedPlacement != null)
                    _viewModel.SelectSurfaceParentById(_viewModel.State.SelectedPlacement.PlacementId);
            });
            _ctxRemovePill = CreateTopPillButton("CtxRemove", (RectTransform)btnRow.transform, "收起", 66f, () => _viewModel?.RemoveSelected());

            _staticTopPills.Add(_ctxRotatePill);
            _staticTopPills.Add(_ctxRotateAxisPill);
            _staticTopPills.Add(_ctxFlipPill);
            _staticTopPills.Add(_ctxVariantPill);
            _staticTopPills.Add(_ctxStackPill);
            _staticTopPills.Add(_ctxRemovePill);

            barGo.SetActive(false);
        }

        private void BuildVisitorMinimalBanner(RectTransform parent)
        {
            var bannerGo = new GameObject("VisitorMinimalBanner", typeof(RectTransform), typeof(Image));
            bannerGo.transform.SetParent(parent, false);
            _visitorBannerRoot = (RectTransform)bannerGo.transform;
            _visitorBannerRoot.anchorMin = new Vector2(0.5f, 1f);
            _visitorBannerRoot.anchorMax = new Vector2(0.5f, 1f);
            _visitorBannerRoot.pivot = new Vector2(0.5f, 1f);
            _visitorBannerRoot.anchoredPosition = new Vector2(0f, -20f);
            _visitorBannerRoot.sizeDelta = new Vector2(860f, 54f);

            var bg = bannerGo.GetComponent<Image>();
            bg.color = _theme.cardBackground;
            bg.raycastTarget = true;

            AddAccentEdge(_visitorBannerRoot, top: true, height: 2f, _theme.warningAccent);

            var hlg = bannerGo.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(18, 14, 8, 8);
            hlg.spacing = 12f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            var dotGo = new GameObject("VisitorDot", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            dotGo.transform.SetParent(_visitorBannerRoot, false);
            var dotLe = dotGo.GetComponent<LayoutElement>();
            dotLe.preferredWidth = 10f;
            dotLe.preferredHeight = 10f;
            var dotImg = dotGo.GetComponent<Image>();
            dotImg.sprite = _pinCircleSprite;
            dotImg.color = _theme.warningAccent;

            _visitorTitleLabel = CreateLabel("VisitorTitle", _visitorBannerRoot, "正在参观 房主 的基地", 17f, _theme.inkFocused, FontStyles.Bold);
            _visitorTitleLabel.overflowMode = TextOverflowModes.Overflow;
            var visitorTitleLe = _visitorTitleLabel.gameObject.AddComponent<LayoutElement>();
            visitorTitleLe.minWidth = 258f;
            visitorTitleLe.preferredWidth = 258f;

            _visitorFestivalChip = new GameObject("VisitorFestChip", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            _visitorFestivalChip.transform.SetParent(_visitorBannerRoot, false);
            var festChipLe = _visitorFestivalChip.GetComponent<LayoutElement>();
            festChipLe.minWidth = 112f;
            festChipLe.preferredWidth = 112f;
            _visitorFestivalChip.GetComponent<Image>().color = _theme.warningWashColor;
            _visitorFestivalLabel = CreateLabel("FestLabel", (RectTransform)_visitorFestivalChip.transform, "节日装扮", 13f, _theme.warningAccent, FontStyles.Bold);
            _visitorFestivalLabel.alignment = TextAlignmentOptions.Center;
            Stretch(_visitorFestivalLabel.rectTransform, left: 6f, right: 6f);

            _visitorSubLabel = CreateLabel("VisitorSub", _visitorBannerRoot, "离队后自动还原个人布局", 13f, _theme.inkSecondary, FontStyles.Normal);
            _visitorSubLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _visitorCopyPill = CreateTopPillButton("VisitorCopy", _visitorBannerRoot, "复制布局", 92f, () => _viewModel?.ExecuteVisitorCopyLayout());
            _visitorClosePill = CreateTopPillButton("VisitorClose", _visitorBannerRoot, _theme.Localize(_theme.closeReadOnlyButtonText), 88f, () => _viewModel?.CancelAndClose());
            _staticTopPills.Add(_visitorCopyPill);
            _staticTopPills.Add(_visitorClosePill);

            bannerGo.SetActive(false);
        }

        private void RenderBottomDockState(HubEditorViewState state)
        {
            bool ro = state.IsReadOnly;

            if (_worldGridCatcher != null) _worldGridCatcher.gameObject.SetActive(!ro && state.AllZones.Count > 0);
            if (_bottomVignetteImage != null) _bottomVignetteImage.gameObject.SetActive(!ro);
            if (_topBarRoot != null) _topBarRoot.gameObject.SetActive(!ro);
            if (_bottomDockRoot != null) _bottomDockRoot.gameObject.SetActive(!ro);
            if (_worldPinsLayer != null) _worldPinsLayer.gameObject.SetActive(!ro);
            if (_worldContextBarRoot != null && ro) _worldContextBarRoot.gameObject.SetActive(false);
            if (_visitorBannerRoot != null) _visitorBannerRoot.gameObject.SetActive(ro);

            if (ro)
            {
                string host = string.IsNullOrWhiteSpace(state.HostDisplayName) ? "房主" : state.HostDisplayName;
                _visitorTitleLabel.text = $"正在参观 {host} 的基地";
                string festName = _viewModel != null
                    ? _viewModel.LocalizeFestivalLabel(state.ActiveFestivalId)
                    : HubDecorationEditorViewModel.TranslateFestivalLabel(state.ActiveFestivalId);
                bool hasFest = !string.IsNullOrEmpty(festName);
                _visitorFestivalChip.SetActive(hasFest);
                if (hasFest)
                    _visitorFestivalLabel.text = $"{festName}装扮";
                _visitorSubLabel.text = string.IsNullOrEmpty(state.ToastMessage) ? "离队后自动还原个人布局" : state.ToastMessage;
                _visitorCopyPill.Button.gameObject.SetActive(state.CanVisitorCopyLayout);
                ApplyPillVisual(_visitorCopyPill);
                ApplyPillVisual(_visitorClosePill);
                return;
            }

            // 1. Top Floating Bar
            _topLoadLabel.text = $"已摆 {state.PlacedCount}/{state.MaxPlacementCount}  ·  负荷 {state.BudgetUsed}/{state.MaxComplexityBudget}";
            float loadRatio = state.MaxComplexityBudget > 0
                ? Mathf.Clamp01((float)state.BudgetUsed / state.MaxComplexityBudget)
                : 0f;
            if (_topLoadFillBar != null)
            {
                var fillRt = _topLoadFillBar.rectTransform;
                fillRt.anchorMax = new Vector2(Mathf.Max(0.03f, loadRatio), 1f);
                _topLoadFillBar.color = loadRatio >= 0.85f ? _theme.warningAccent : _theme.accent;
            }

            RebuildZonePills(state);
            bool hasZones = state.AllZones != null && state.AllZones.Count > 0;
            if (_topGridPill?.Button != null)
            {
                _topGridPill.Button.gameObject.SetActive(hasZones);
                _topGridPill.Label.text = state.GridVisible ? "网格 · 开" : "网格 · 关";
                _topGridPill.IsActive = state.GridVisible;
                SetPillInteractable(_topGridPill, hasZones);
            }
            if (_zoneDivider != null)
                _zoneDivider.SetActive(hasZones);

            RebuildPresetPills(state);

            _topFestivalPill.Label.text = state.FestivalOverlayMode switch
            {
                HubFestivalOverlayMode.AtmosphereOnly => "节日 · 仅氛围",
                HubFestivalOverlayMode.Off => "节日装扮 · 关",
                _ => "节日装扮 · 开"
            };
            _topFestivalPill.IsActive = state.FestivalOverlayMode != HubFestivalOverlayMode.Off;
            SetPillInteractable(_topFestivalPill, state.CanChangeFestivalMode);

            SetPillInteractable(_topUndoPill, state.CanUndo);
            SetPillInteractable(_topRedoPill, state.CanRedo);
            _topCameraModePill.Label.text = state.IsOverviewCameraMode ? "聚焦编辑" : "全景视角";
            _topCameraModePill.IsActive = state.IsOverviewCameraMode;
            SetPillInteractable(_topCameraModePill, true);
            SetPillInteractable(_topCancelPill, true);
            SetPillInteractable(_topCommitPill, state.CanCommit);

            // 2. Bottom Visual Dock Header & Cards
            RebuildCategories(_dockCategoryRow, state);
            if (state.TargetKind == HubEditorTargetKind.Zone && state.HasSelectedZone)
            {
                string zoneLabel = string.IsNullOrEmpty(state.SelectedZone.DisplayName) ? state.SelectedZone.ZoneId : state.SelectedZone.DisplayName;
                _dockSlotCaption.text = string.IsNullOrEmpty(state.CoordinateReadout)
                    ? zoneLabel
                    : $"{zoneLabel} · {state.CoordinateReadout}";
            }
            else if (state.TargetKind == HubEditorTargetKind.Track && state.HasSelectedTrack)
            {
                string trLabel = string.IsNullOrEmpty(state.SelectedTrack.DisplayName) ? state.SelectedTrack.TrackId : state.SelectedTrack.DisplayName;
                _dockSlotCaption.text = $"{trLabel} · {state.CoordinateReadout}";
            }
            else if (state.TargetKind == HubEditorTargetKind.AttachedSurface && state.HasSelectedSurfaceParent)
            {
                _dockSlotCaption.text = $"台面叠放：{state.SelectedSurfaceParent.DisplayName} · {state.CoordinateReadout}";
            }
            else if (state.HasSelectedSlot)
            {
                string slotLabel = string.IsNullOrEmpty(state.SelectedSlot.DisplayName) ? state.SelectedSlot.SlotId : state.SelectedSlot.DisplayName;
                _dockSlotCaption.text = state.SelectedSlot.IsDedicatedFestivalSlot
                    ? $"景位：{slotLabel}"
                    : $"当前：{slotLabel}";
            }
            else
            {
                _dockSlotCaption.text = "点击网格或装饰进行编辑";
            }

            if (_dockAddNewPill?.Button != null)
            {
                bool showAddNew = (state.TargetKind == HubEditorTargetKind.Track && state.HasSelectedTrack) ||
                                  (state.TargetKind == HubEditorTargetKind.AttachedSurface && state.HasSelectedSurfaceParent);
                _dockAddNewPill.Button.gameObject.SetActive(showAddNew);
                _dockAddNewPill.IsActive = showAddNew && state.SelectedPlacement == null;
                SetPillInteractable(_dockAddNewPill, showAddNew);
            }

            _dockToastLabel.text = state.ToastMessage;
            bool isErrorToast = (state.HasMovePreview && !state.MovePreviewValid) ||
                                (state.TargetKind == HubEditorTargetKind.Zone && !state.GridCursorValidation.IsValid) ||
                                state.ToastSeverity == HubEditorToastSeverity.Error;
            _dockToastLabel.color = isErrorToast
                ? _theme.invalidFootprintColor
                : (state.ToastSeverity == HubEditorToastSeverity.Success ? _theme.validFootprintColor : _theme.warningAccent);

            RebuildCatalogCards(state);

            // 3. World-Space Pins (Zone placements + Slots)
            RebuildWorldSlotPins(state);

            // 4. Floating Contextual Action Bar above selected placed prop
            RenderWorldContextBar(state);

            // 5. Immediately position all world-projected elements so single-frame captures align cleanly
            UpdateWorldProjectedWidgets();
        }

        private void RebuildZonePills(HubEditorViewState state)
        {
            if (_zonePillRow == null) return;

            bool hasZones = state.AllZones != null && state.AllZones.Count > 0;
            bool hasTracks = state.AllTracks != null && state.AllTracks.Count > 0;
            bool showSlotReturnPill = state.HasEditablePersonalSlots && (hasZones || hasTracks);
            bool anyTargetPill = hasZones || hasTracks || showSlotReturnPill;
            _zonePillRow.gameObject.SetActive(anyTargetPill);

            if (!anyTargetPill)
            {
                if (_zonePills.Count > 0 || _zonePillRow.childCount > 0)
                {
                    for (int i = 0; i < _zonePills.Count; i++) _zonePills[i]?.Relay?.ClearCallbacks();
                    _zonePills.Clear();
                    _zonePillsSignature = string.Empty;
                    for (int i = _zonePillRow.childCount - 1; i >= 0; i--)
                        DestroyUnityObject(_zonePillRow.GetChild(i).gameObject);
                }
                return;
            }

            var sigBuilder = new System.Text.StringBuilder(128);
            int expectedCount = 0;
            if (hasZones)
            {
                for (int i = 0; i < state.AllZones.Count; i++)
                {
                    var z = state.AllZones[i];
                    sigBuilder.Append("Z:").Append(z.ZoneId).Append(':').Append(FormatZonePillLabel(z)).Append('|');
                    expectedCount++;
                }
            }
            if (hasTracks)
            {
                for (int i = 0; i < state.AllTracks.Count; i++)
                {
                    var tr = state.AllTracks[i];
                    sigBuilder.Append("T:").Append(tr.TrackId).Append(':').Append(tr.DisplayName).Append('|');
                    expectedCount++;
                }
            }
            if (showSlotReturnPill)
            {
                sigBuilder.Append("S:slot|");
                expectedCount++;
            }
            string sig = sigBuilder.ToString();

            // Fast in-place update: eliminates per-edit destroy/recreate layout jitter on TopFloatingBar!
            if (string.Equals(_zonePillsSignature, sig, StringComparison.Ordinal) && _zonePills.Count == expectedCount)
            {
                int idx = 0;
                bool allAlive = true;
                for (int i = 0; i < _zonePills.Count; i++)
                {
                    if (_zonePills[i] == null || _zonePills[i].Button == null) { allAlive = false; break; }
                }
                if (allAlive)
                {
                    if (hasZones)
                    {
                        for (int i = 0; i < state.AllZones.Count; i++)
                        {
                            var z = state.AllZones[i];
                            var pill = _zonePills[idx++];
                            pill.IsActive = state.TargetKind == HubEditorTargetKind.Zone &&
                                            state.HasSelectedZone &&
                                            string.Equals(state.SelectedZone.ZoneId, z.ZoneId, StringComparison.OrdinalIgnoreCase);
                            SetPillInteractable(pill, !state.IsReadOnly);
                        }
                    }
                    if (hasTracks)
                    {
                        for (int i = 0; i < state.AllTracks.Count; i++)
                        {
                            var tr = state.AllTracks[i];
                            var pill = _zonePills[idx++];
                            pill.IsActive = state.TargetKind == HubEditorTargetKind.Track &&
                                            state.HasSelectedTrack &&
                                            string.Equals(state.SelectedTrack.TrackId, tr.TrackId, StringComparison.OrdinalIgnoreCase);
                            SetPillInteractable(pill, !state.IsReadOnly);
                        }
                    }
                    if (showSlotReturnPill)
                    {
                        var slotPill = _zonePills[idx];
                        slotPill.IsActive = state.TargetKind == HubEditorTargetKind.Slot;
                        SetPillInteractable(slotPill, !state.IsReadOnly);
                    }
                    return;
                }
            }

            for (int i = 0; i < _zonePills.Count; i++) _zonePills[i]?.Relay?.ClearCallbacks();
            _zonePills.Clear();
            for (int i = _zonePillRow.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_zonePillRow.GetChild(i).gameObject);
            _zonePillsSignature = sig;

            if (hasZones)
            {
                for (int i = 0; i < state.AllZones.Count; i++)
                {
                    var z = state.AllZones[i];
                    string zoneId = z.ZoneId;
                    string shortLabel = FormatZonePillLabel(z);
                    float w = Mathf.Max(84f, shortLabel.Length * 13f + 22f);
                    var pill = CreateTopPillButton($"Zone_{i}", _zonePillRow, shortLabel, w, () => _viewModel?.SelectZoneById(zoneId));
                    pill.Key = "Z:" + zoneId;
                    pill.IsActive = state.TargetKind == HubEditorTargetKind.Zone &&
                                    state.HasSelectedZone &&
                                    string.Equals(state.SelectedZone.ZoneId, zoneId, StringComparison.OrdinalIgnoreCase);
                    SetPillInteractable(pill, !state.IsReadOnly);
                    _zonePills.Add(pill);
                }
            }

            if (hasTracks)
            {
                for (int i = 0; i < state.AllTracks.Count; i++)
                {
                    var tr = state.AllTracks[i];
                    string trackId = tr.TrackId;
                    string lbl = string.IsNullOrEmpty(tr.DisplayName) ? "导轨" : (tr.DisplayName.Length <= 6 ? tr.DisplayName : tr.DisplayName.Substring(0, 6));
                    float w = Mathf.Max(68f, lbl.Length * 13f + 22f);
                    var pill = CreateTopPillButton($"Track_{i}", _zonePillRow, lbl, w, () => _viewModel?.SelectTrackById(trackId));
                    pill.Key = "T:" + trackId;
                    pill.IsActive = state.TargetKind == HubEditorTargetKind.Track &&
                                    state.HasSelectedTrack &&
                                    string.Equals(state.SelectedTrack.TrackId, trackId, StringComparison.OrdinalIgnoreCase);
                    SetPillInteractable(pill, !state.IsReadOnly);
                    _zonePills.Add(pill);
                }
            }

            if (showSlotReturnPill)
            {
                var slotPill = CreateTopPillButton("SlotMode", _zonePillRow, "展位", 58f, () =>
                {
                    if (_viewModel == null) return;
                    if (_viewModel.State.HasSelectedSlot && !_viewModel.State.SelectedSlot.IsDedicatedFestivalSlot)
                        _viewModel.SelectSlotByIndex(_viewModel.SelectedSlotIndex);
                    else
                    {
                        for (int s = 0; s < _viewModel.State.AllSlots.Count; s++)
                        {
                            if (!_viewModel.State.AllSlots[s].IsDedicatedFestivalSlot)
                            {
                                _viewModel.SelectSlotByIndex(s);
                                break;
                            }
                        }
                    }
                });
                slotPill.Key = "S:slot";
                slotPill.IsActive = state.TargetKind == HubEditorTargetKind.Slot;
                SetPillInteractable(slotPill, !state.IsReadOnly);
                _zonePills.Add(slotPill);
            }
        }

        private static string FormatZonePillLabel(HubEditorZoneSummary z)
        {
            if (!string.IsNullOrEmpty(z.DisplayName) && z.DisplayName.Length <= 8)
                return z.DisplayName;
            string axisTag = z.Orientation switch
            {
                HubZoneOrientation.FloorXZ => "平面 XZ",
                HubZoneOrientation.WallXY => "墙面 XY",
                HubZoneOrientation.WallZY => "侧壁 ZY",
                _ => "立体 3D"
            };
            if (string.IsNullOrEmpty(z.DisplayName))
                return axisTag;
            int idx = z.DisplayName.IndexOf('(');
            string head = idx > 0 ? z.DisplayName.Substring(0, idx).Trim() : z.DisplayName;
            if (head.Length > 4) head = head.Substring(0, 4);
            return $"{head} {axisTag.Substring(axisTag.Length - 2)}";
        }

        private void RebuildPresetPills(HubEditorViewState state)
        {
            if (_presetPillRow == null) return;

            bool hasPresets = state.Presets != null && state.Presets.Count > 0;
            _presetPillRow.gameObject.SetActive(hasPresets);
            if (!hasPresets)
            {
                if (_presetPills.Count > 0 || _presetPillRow.childCount > 0)
                {
                    for (int i = 0; i < _presetPills.Count; i++) _presetPills[i]?.Relay?.ClearCallbacks();
                    _presetPills.Clear();
                    _presetPillsSignature = string.Empty;
                    for (int i = _presetPillRow.childCount - 1; i >= 0; i--)
                        DestroyUnityObject(_presetPillRow.GetChild(i).gameObject);
                }
                return;
            }

            var sigBuilder = new System.Text.StringBuilder(64);
            for (int i = 0; i < state.Presets.Count; i++)
                sigBuilder.Append(state.Presets[i].PresetId).Append(':').Append(state.Presets[i].DisplayName).Append('|');
            string sig = sigBuilder.ToString();

            if (string.Equals(_presetPillsSignature, sig, StringComparison.Ordinal) && _presetPills.Count == state.Presets.Count)
            {
                bool allAlive = true;
                for (int i = 0; i < _presetPills.Count; i++)
                {
                    if (_presetPills[i] == null || _presetPills[i].Button == null) { allAlive = false; break; }
                }
                if (allAlive)
                {
                    for (int i = 0; i < state.Presets.Count; i++)
                    {
                        var pill = _presetPills[i];
                        pill.IsActive = state.Presets[i].IsActive;
                        SetPillInteractable(pill, !state.IsReadOnly);
                    }
                    return;
                }
            }

            for (int i = 0; i < _presetPills.Count; i++) _presetPills[i]?.Relay?.ClearCallbacks();
            _presetPills.Clear();
            for (int i = _presetPillRow.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_presetPillRow.GetChild(i).gameObject);
            _presetPillsSignature = sig;

            for (int i = 0; i < state.Presets.Count; i++)
            {
                var preset = state.Presets[i];
                string presetId = preset.PresetId;
                float w = Mathf.Max(64f, preset.DisplayName.Length * 14f + 20f);
                var pill = CreateTopPillButton($"Preset_{i}", _presetPillRow, preset.DisplayName, w, () => _viewModel?.SelectPreset(presetId));
                pill.Key = presetId;
                pill.IsActive = preset.IsActive;
                SetPillInteractable(pill, !state.IsReadOnly);
                _presetPills.Add(pill);
            }
        }

        private void RebuildCatalogCards(HubEditorViewState state)
        {
            bool isDedicatedFest = state.TargetKind == HubEditorTargetKind.Slot &&
                                   state.HasSelectedSlot && state.SelectedSlot.IsDedicatedFestivalSlot;
            if (isDedicatedFest || state.VisibleItems.Count == 0)
            {
                for (int i = 0; i < _catalogCards.Count; i++) _catalogCards[i]?.Relay?.ClearCallbacks();
                _catalogCards.Clear();
                for (int i = _cardContentRoot.childCount - 1; i >= 0; i--)
                    DestroyUnityObject(_cardContentRoot.GetChild(i).gameObject);

                _dockEmptyStateRoot.SetActive(true);
                _dockEmptyStateLabel.text = isDedicatedFest
                    ? "当前为节日专属景位 · 可点击顶部「节日装扮」开关切换，或点击网格布置个人装饰"
                    : "当前分类暂无适用于此区域的装饰 · 请切换分类或切换平面/墙面网格";
                return;
            }

            _dockEmptyStateRoot.SetActive(false);

            // Fast in-place reuse when card membership & order are unchanged (preserves Button/EventSystem
            // pointerPress across frames during Hover, stock changes, and selection updates!).
            bool sameSequence = _catalogCards.Count == state.VisibleItems.Count;
            if (sameSequence)
            {
                for (int i = 0; i < state.VisibleItems.Count; i++)
                {
                    if (_catalogCards[i] == null || _catalogCards[i].Root == null ||
                        !string.Equals(_catalogCards[i].DecorationId, state.VisibleItems[i].DecorationId, StringComparison.OrdinalIgnoreCase))
                    {
                        sameSequence = false;
                        break;
                    }
                }
            }

            if (sameSequence)
            {
                for (int i = 0; i < state.VisibleItems.Count; i++)
                    UpdateCatalogCardWidget(_catalogCards[i], state.VisibleItems[i]);
                return;
            }

            // Structural diff: reuse surviving cards by DecorationId and destroy only removed cards.
            var reusable = new Dictionary<string, CatalogCardWidget>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _catalogCards.Count; i++)
            {
                var c = _catalogCards[i];
                if (c != null && c.Root != null && !string.IsNullOrEmpty(c.DecorationId))
                    reusable[c.DecorationId] = c;
            }

            var nextCards = new List<CatalogCardWidget>(state.VisibleItems.Count);
            for (int i = 0; i < state.VisibleItems.Count; i++)
            {
                var item = state.VisibleItems[i];
                if (reusable.TryGetValue(item.DecorationId, out var existing))
                {
                    reusable.Remove(item.DecorationId);
                    existing.Root.SetSiblingIndex(i);
                    UpdateCatalogCardWidget(existing, item);
                    nextCards.Add(existing);
                }
                else
                {
                    var created = CreateCatalogCardWidget(item, i);
                    created.Root.SetSiblingIndex(i);
                    nextCards.Add(created);
                }
            }

            foreach (var stale in reusable.Values)
            {
                stale.Relay?.ClearCallbacks();
                if (stale.Root != null)
                    DestroyUnityObject(stale.Root.gameObject);
            }

            _catalogCards.Clear();
            _catalogCards.AddRange(nextCards);
        }

        private void UpdateCatalogCardWidget(CatalogCardWidget card, HubEditorCatalogItemView item)
        {
            if (card == null) return;
            card.IsEquipped = item.IsEquippedInSelectedSlot;
            card.IsInteractable = item.CanPlace;
            card.IsUnlocked = item.IsUnlocked;
            if (card.Button != null)
                card.Button.interactable = item.CanPlace;

            string badgeText = item.IsEquippedInSelectedSlot
                ? "已选"
                : (!item.IsUnlocked
                    ? "未解锁"
                    : (item.IsInfiniteStock ? "∞" : $"×{item.RemainingCount}"));

            if (card.BadgeLabel != null)
            {
                card.BadgeLabel.text = badgeText;
                card.BadgeLabel.color = item.IsEquippedInSelectedSlot
                    ? _theme.inkFocused
                    : (item.IsUnlocked ? _theme.inkIdle : _theme.inkSecondary);
            }
            if (card.BadgeBg != null)
            {
                card.BadgeBg.color = item.IsEquippedInSelectedSlot
                    ? _theme.accent
                    : new Color(0.04f, 0.05f, 0.08f, 0.84f);
            }
            if (card.ThumbnailImage != null)
            {
                if (card.BoundThumbnailGeneration != _thumbnailProviderGeneration || card.ThumbnailImage.sprite == null)
                {
                    card.ThumbnailImage.sprite = _thumbnailProvider?.GetThumbnail(card.DecorationId);
                    card.BoundThumbnailGeneration = _thumbnailProviderGeneration;
                }
                card.ThumbnailImage.color = item.IsUnlocked ? Color.white : new Color(0.55f, 0.58f, 0.65f, 0.45f);
            }
            if (card.TitleLabel != null)
            {
                card.TitleLabel.text = item.DisplayName;
                card.TitleLabel.color = item.CanPlace || item.IsEquippedInSelectedSlot ? _theme.inkFocused : _theme.inkSecondary;
                card.TitleLabel.fontStyle = item.IsEquippedInSelectedSlot ? FontStyles.Bold : FontStyles.Normal;
            }
            ApplyCardVisual(card);
        }

        private CatalogCardWidget CreateCatalogCardWidget(HubEditorCatalogItemView item, int index)
        {
            string decoId = item.DecorationId;
            float cardW = _theme.cardWidth;
            float cardH = _theme.cardHeight;

            var cardGo = new GameObject($"Card_{index}_{decoId}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            cardGo.transform.SetParent(_cardContentRoot, false);
            var rt = (RectTransform)cardGo.transform;
            rt.sizeDelta = new Vector2(cardW, cardH);

            var le = cardGo.GetComponent<LayoutElement>();
            le.preferredWidth = cardW;
            le.preferredHeight = cardH;

            var bg = cardGo.GetComponent<Image>();
            bg.color = item.IsEquippedInSelectedSlot ? _theme.itemCardSelectedBackground : _theme.itemCardBackground;

            var btn = cardGo.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.interactable = item.CanPlace;
            btn.onClick.AddListener(() => _viewModel?.PlaceInActiveTarget(decoId));

            var topRuleGo = new GameObject("TopRule", typeof(RectTransform), typeof(Image));
            topRuleGo.transform.SetParent(rt, false);
            var trRt = (RectTransform)topRuleGo.transform;
            trRt.anchorMin = new Vector2(0f, 1f);
            trRt.anchorMax = new Vector2(1f, 1f);
            trRt.pivot = new Vector2(0.5f, 1f);
            trRt.anchoredPosition = Vector2.zero;
            trRt.sizeDelta = new Vector2(0f, 2f);
            var borderTop = topRuleGo.GetComponent<Image>();
            borderTop.raycastTarget = false;

            var glowGo = new GameObject("InnerShade", typeof(RectTransform), typeof(Image));
            glowGo.transform.SetParent(rt, false);
            Stretch((RectTransform)glowGo.transform, left: 1f, right: 1f, top: 2f, bottom: 1f);
            var borderGlow = glowGo.GetComponent<Image>();
            borderGlow.color = new Color(1f, 1f, 1f, 0.03f);
            borderGlow.raycastTarget = false;

            var thumbStageGo = new GameObject("ThumbStage", typeof(RectTransform), typeof(Image));
            thumbStageGo.transform.SetParent(rt, false);
            var tsRt = (RectTransform)thumbStageGo.transform;
            tsRt.anchorMin = new Vector2(0f, 1f);
            tsRt.anchorMax = new Vector2(1f, 1f);
            tsRt.pivot = new Vector2(0.5f, 1f);
            tsRt.anchoredPosition = new Vector2(0f, -6f);
            tsRt.sizeDelta = new Vector2(-12f, cardH - 42f);
            thumbStageGo.GetComponent<Image>().color = new Color(0.035f, 0.042f, 0.062f, 0.72f);
            thumbStageGo.GetComponent<Image>().raycastTarget = false;

            var thumbImgGo = new GameObject("ThumbIcon", typeof(RectTransform), typeof(Image));
            thumbImgGo.transform.SetParent(tsRt, false);
            Stretch((RectTransform)thumbImgGo.transform, left: 6f, right: 6f, top: 4f, bottom: 4f);
            var thumbImg = thumbImgGo.GetComponent<Image>();
            thumbImg.sprite = _thumbnailProvider?.GetThumbnail(decoId);
            thumbImg.preserveAspect = true;
            thumbImg.color = item.IsUnlocked ? Color.white : new Color(0.55f, 0.58f, 0.65f, 0.45f);
            thumbImg.raycastTarget = false;

            string badgeText = item.IsEquippedInSelectedSlot
                ? "已选"
                : (!item.IsUnlocked
                    ? "未解锁"
                    : (item.IsInfiniteStock ? "∞" : $"×{item.RemainingCount}"));

            var badgeGo = new GameObject("Badge", typeof(RectTransform), typeof(Image));
            badgeGo.transform.SetParent(tsRt, false);
            var bRt = (RectTransform)badgeGo.transform;
            bRt.anchorMin = new Vector2(1f, 1f);
            bRt.anchorMax = new Vector2(1f, 1f);
            bRt.pivot = new Vector2(1f, 1f);
            bRt.anchoredPosition = new Vector2(-4f, -4f);
            bRt.sizeDelta = new Vector2(item.IsUnlocked ? 40f : 50f, 20f);
            var badgeBg = badgeGo.GetComponent<Image>();
            badgeBg.color = item.IsEquippedInSelectedSlot
                ? _theme.accent
                : new Color(0.04f, 0.05f, 0.08f, 0.84f);
            badgeBg.raycastTarget = false;

            var badgeLabel = CreateLabel("BadgeText", bRt, badgeText, 11.5f,
                item.IsEquippedInSelectedSlot ? _theme.inkFocused : (item.IsUnlocked ? _theme.inkIdle : _theme.inkSecondary),
                FontStyles.Bold);
            badgeLabel.alignment = TextAlignmentOptions.Center;
            Stretch(badgeLabel.rectTransform);

            GameObject seasonalGo = null;
            if (item.IsSeasonalItem)
            {
                seasonalGo = new GameObject("SeasonalTag", typeof(RectTransform), typeof(Image));
                seasonalGo.transform.SetParent(tsRt, false);
                var sRt = (RectTransform)seasonalGo.transform;
                sRt.anchorMin = new Vector2(0f, 1f);
                sRt.anchorMax = new Vector2(0f, 1f);
                sRt.pivot = new Vector2(0f, 1f);
                sRt.anchoredPosition = new Vector2(4f, -4f);
                sRt.sizeDelta = new Vector2(24f, 20f);
                seasonalGo.GetComponent<Image>().color = _theme.warningWashColor;
                seasonalGo.GetComponent<Image>().raycastTarget = false;
                var sLbl = CreateLabel("SeasonalLbl", sRt, "节", 11.5f, _theme.warningAccent, FontStyles.Bold);
                sLbl.alignment = TextAlignmentOptions.Center;
                Stretch(sLbl.rectTransform);
            }

            var title = CreateLabel("CardTitle", rt, item.DisplayName, 13.5f,
                item.CanPlace || item.IsEquippedInSelectedSlot ? _theme.inkFocused : _theme.inkSecondary,
                item.IsEquippedInSelectedSlot ? FontStyles.Bold : FontStyles.Normal);
            title.alignment = TextAlignmentOptions.Center;
            title.enableAutoSizing = true;
            title.fontSizeMin = 11f;
            title.fontSizeMax = 13.5f;
            var tRt = title.rectTransform;
            tRt.anchorMin = new Vector2(0f, 0f);
            tRt.anchorMax = new Vector2(1f, 0f);
            tRt.pivot = new Vector2(0.5f, 0f);
            tRt.offsetMin = new Vector2(6f, 4f);
            tRt.offsetMax = new Vector2(-6f, 32f);

            var widget = new CatalogCardWidget
            {
                DecorationId = decoId,
                Button = btn,
                Root = rt,
                Background = bg,
                BorderTop = borderTop,
                BorderGlow = borderGlow,
                ThumbnailImage = thumbImg,
                TitleLabel = title,
                BadgeLabel = badgeLabel,
                BadgeBg = badgeBg,
                SeasonalTag = seasonalGo,
                IsEquipped = item.IsEquippedInSelectedSlot,
                IsInteractable = item.CanPlace,
                IsUnlocked = item.IsUnlocked,
                BoundThumbnailGeneration = _thumbnailProviderGeneration
            };

            var relay = cardGo.AddComponent<HoverRelay>();
            relay.OnHoverChanged = h =>
            {
                widget.IsHovered = h;
                ApplyCardVisual(widget);
                // M10: Allow unlocked cards blocked only by spatial collision/bounds to still preview a RED Ghost!
                if (h && (widget.IsInteractable || widget.IsUnlocked)) _viewModel?.HoverDecoration(decoId);
                else if (!h) _viewModel?.ClearHoverDecoration();
            };
            widget.Relay = relay;

            ApplyCardVisual(widget);
            ApplyUiLayer(cardGo);
            return widget;
        }

        private void HandleAsyncThumbnailReady(string decorationId, Sprite sprite)
        {
            if (_isDestroyed || sprite == null || string.IsNullOrEmpty(decorationId))
                return;

            for (int i = 0; i < _catalogCards.Count; i++)
            {
                var card = _catalogCards[i];
                if (card != null && card.ThumbnailImage != null &&
                    string.Equals(card.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                {
                    card.ThumbnailImage.sprite = sprite;
                    card.BoundThumbnailGeneration = _thumbnailProviderGeneration;
                }
            }
        }

        private void ApplyCardVisual(CatalogCardWidget card)
        {
            if (card == null) return;
            bool lit = card.IsEquipped || (card.IsHovered && card.IsInteractable);
            card.Background.color = card.IsEquipped
                ? _theme.itemCardSelectedBackground
                : (card.IsHovered && card.IsInteractable
                    ? Color.Lerp(_theme.itemCardBackground, _theme.itemCardSelectedBackground, 0.6f)
                    : _theme.itemCardBackground);
            card.BorderTop.color = lit ? _theme.accent : new Color(1f, 1f, 1f, 0.14f);
            card.BorderGlow.color = lit ? new Color(_theme.accent.r, _theme.accent.g, _theme.accent.b, 0.08f) : new Color(1f, 1f, 1f, 0.02f);
        }

        private void RebuildWorldSlotPins(HubEditorViewState state)
        {
            if (_worldPinsLayer == null) return;

            // F6: Pool & diff world pins by stable key instead of destroying/recreating every state update!
            var reusable = new Dictionary<string, WorldSlotPinWidget>(_worldPinWidgets.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _worldPinWidgets.Count; i++)
            {
                var w = _worldPinWidgets[i];
                if (w != null && w.Root != null && !string.IsNullOrEmpty(w.Key))
                    reusable[w.Key] = w;
            }

            var nextPins = new List<WorldSlotPinWidget>(16);

            WorldSlotPinWidget AcquirePin(
                string key,
                string goName,
                bool isSelected,
                bool isDedicatedFestival,
                bool isOccupied,
                string tagText,
                bool showTagByDefault,
                bool useValidGreenAccent,
                Action onClick)
            {
                if (reusable.TryGetValue(key, out var existing))
                {
                    reusable.Remove(key);
                    existing.IsZonePlacement = false;
                    existing.IsTrackPlacement = false;
                    existing.IsSurfacePlacement = false;
                    existing.SlotId = string.Empty;
                    existing.PlacementId = string.Empty;
                    existing.ZoneId = string.Empty;
                    existing.OnClickAction = onClick;
                    UpdateWorldPinWidgetVisual(existing, isSelected, isDedicatedFestival, isOccupied, tagText, showTagByDefault, useValidGreenAccent);
                    return existing;
                }

                var created = CreateWorldPinWidget(key, goName, isSelected, isDedicatedFestival, isOccupied, tagText, showTagByDefault, useValidGreenAccent, onClick);
                return created;
            }

            if (state.TargetKind == HubEditorTargetKind.Zone)
            {
                if (state.ZonePlacements != null)
                {
                    for (int i = 0; i < state.ZonePlacements.Count; i++)
                    {
                        var zp = state.ZonePlacements[i];
                        string pid = zp.PlacementId;
                        string tag = zp.IsSelected
                            ? $"{zp.DisplayName} · {HubDecorationEditorViewModel.FormatCoordinates(zp.Orientation, zp.LocalPose.Position)}"
                            : zp.DisplayName;
                        var widget = AcquirePin(
                            key: "Z:" + pid,
                            goName: $"ZonePin_{pid}",
                            isSelected: zp.IsSelected,
                            isDedicatedFestival: false,
                            isOccupied: true,
                            tagText: tag,
                            showTagByDefault: false,
                            useValidGreenAccent: zp.IsSelected,
                            onClick: () => _viewModel?.SelectPlacementById(pid));
                        widget.IsZonePlacement = true;
                        widget.PlacementId = pid;
                        widget.ZoneId = zp.ZoneId;
                        widget.ZoneLocalPos = zp.LocalPose.Position;
                        widget.ZoneOrientation = zp.Orientation;
                        nextPins.Add(widget);
                    }
                }

                if (state.AllSlots != null)
                {
                    for (int i = 0; i < state.AllSlots.Count; i++)
                    {
                        var slot = state.AllSlots[i];
                        if (!slot.IsDedicatedFestivalSlot || string.IsNullOrEmpty(slot.FestivalOccupantId))
                            continue;
                        string targetSlotId = slot.SlotId;
                        string tagText = string.IsNullOrEmpty(slot.DisplayName) ? slot.SlotId : slot.DisplayName;
                        var widget = AcquirePin(
                            key: "F:" + targetSlotId,
                            goName: $"FestPin_{slot.SlotId}",
                            isSelected: false,
                            isDedicatedFestival: true,
                            isOccupied: true,
                            tagText: tagText,
                            showTagByDefault: true,
                            useValidGreenAccent: false,
                            onClick: () => _viewModel?.SelectSlotById(targetSlotId));
                        widget.SlotId = slot.SlotId;
                        nextPins.Add(widget);
                    }
                }
            }
            else if (state.TargetKind == HubEditorTargetKind.Track)
            {
                if (state.TrackPlacements != null)
                {
                    for (int i = 0; i < state.TrackPlacements.Count; i++)
                    {
                        var tp = state.TrackPlacements[i];
                        string pid = tp.PlacementId;
                        var widget = AcquirePin(
                            key: "T:" + pid,
                            goName: $"TrackPin_{pid}",
                            isSelected: tp.IsSelected,
                            isDedicatedFestival: false,
                            isOccupied: true,
                            tagText: tp.DisplayName,
                            showTagByDefault: tp.IsSelected,
                            useValidGreenAccent: tp.IsSelected,
                            onClick: () => _viewModel?.SelectPlacementById(pid));
                        widget.IsTrackPlacement = true;
                        widget.PlacementId = pid;
                        widget.ZoneLocalPos = tp.LocalPose.Position;
                        nextPins.Add(widget);
                    }
                }
            }
            else if (state.TargetKind == HubEditorTargetKind.AttachedSurface)
            {
                if (state.SurfacePlacements != null)
                {
                    for (int i = 0; i < state.SurfacePlacements.Count; i++)
                    {
                        var sp = state.SurfacePlacements[i];
                        string pid = sp.PlacementId;
                        var widget = AcquirePin(
                            key: "A:" + pid,
                            goName: $"SurfacePin_{pid}",
                            isSelected: sp.IsSelected,
                            isDedicatedFestival: false,
                            isOccupied: true,
                            tagText: sp.DisplayName,
                            showTagByDefault: sp.IsSelected,
                            useValidGreenAccent: sp.IsSelected,
                            onClick: () => _viewModel?.SelectPlacementById(pid));
                        widget.IsSurfacePlacement = true;
                        widget.PlacementId = pid;
                        widget.ZoneLocalPos = sp.LocalPose.Position;
                        nextPins.Add(widget);
                    }
                }
            }
            else if (state.AllSlots != null && state.AllSlots.Count > 0)
            {
                for (int i = 0; i < state.AllSlots.Count; i++)
                {
                    var slot = state.AllSlots[i];
                    bool isSelected = state.HasSelectedSlot &&
                                      string.Equals(state.SelectedSlot.SlotId, slot.SlotId, StringComparison.OrdinalIgnoreCase);
                    string targetSlotId = slot.SlotId;
                    string tagText = string.IsNullOrEmpty(slot.DisplayName) ? slot.SlotId : slot.DisplayName;
                    bool showTag = isSelected || (slot.IsDedicatedFestivalSlot && !string.IsNullOrEmpty(slot.FestivalOccupantId));
                    var widget = AcquirePin(
                        key: "S:" + targetSlotId,
                        goName: $"SlotPin_{slot.SlotId}",
                        isSelected: isSelected,
                        isDedicatedFestival: slot.IsDedicatedFestivalSlot,
                        isOccupied: slot.HasAnyOccupant,
                        tagText: tagText,
                        showTagByDefault: showTag,
                        useValidGreenAccent: false,
                        onClick: () => _viewModel?.SelectSlotById(targetSlotId));
                    widget.SlotId = slot.SlotId;
                    nextPins.Add(widget);
                }
            }

            foreach (var stale in reusable.Values)
            {
                stale.Relay?.ClearCallbacks();
                if (stale.Root != null)
                    DestroyUnityObject(stale.Root.gameObject);
            }

            _worldPinWidgets.Clear();
            _worldPinWidgets.AddRange(nextPins);
        }

        private WorldSlotPinWidget CreateWorldPinWidget(
            string key,
            string name,
            bool isSelected,
            bool isDedicatedFestival,
            bool isOccupied,
            string tagText,
            bool showTagByDefault,
            bool useValidGreenAccent,
            Action onClick)
        {
            var pinGo = new GameObject(name, typeof(RectTransform), typeof(Button));
            pinGo.transform.SetParent(_worldPinsLayer, false);
            var rt = (RectTransform)pinGo.transform;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);

            var btn = pinGo.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;

            var coreGo = new GameObject("Core", typeof(RectTransform), typeof(Image));
            coreGo.transform.SetParent(rt, false);
            Stretch((RectTransform)coreGo.transform, left: 4f, right: 4f, top: 4f, bottom: 4f);
            var coreImg = coreGo.GetComponent<Image>();
            coreImg.sprite = _pinCircleSprite;
            btn.targetGraphic = coreImg;

            var ringGo = new GameObject("OuterRing", typeof(RectTransform), typeof(Image));
            ringGo.transform.SetParent(rt, false);
            Stretch((RectTransform)ringGo.transform);
            var ringImg = ringGo.GetComponent<Image>();
            ringImg.sprite = _pinRingSprite;
            ringImg.raycastTarget = false;

            var diaGo = new GameObject("FestivalDiamond", typeof(RectTransform), typeof(Image));
            diaGo.transform.SetParent(rt, false);
            var dRt = (RectTransform)diaGo.transform;
            dRt.anchorMin = new Vector2(0.5f, 0.5f);
            dRt.anchorMax = new Vector2(0.5f, 0.5f);
            dRt.sizeDelta = new Vector2(11f, 11f);
            dRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            diaGo.GetComponent<Image>().raycastTarget = false;

            var dotGo = new GameObject("OccupiedDot", typeof(RectTransform), typeof(Image));
            dotGo.transform.SetParent(rt, false);
            var dotRt = (RectTransform)dotGo.transform;
            dotRt.anchorMin = new Vector2(0.5f, 0.5f);
            dotRt.anchorMax = new Vector2(0.5f, 0.5f);
            dotRt.sizeDelta = new Vector2(9f, 9f);
            var dotImg = dotGo.GetComponent<Image>();
            dotImg.sprite = _pinCircleSprite;
            dotImg.color = _theme.inkFocused;
            dotImg.raycastTarget = false;

            var glyphLbl = CreateLabel("Glyph", rt, "+", 16f, _theme.inkFocused, FontStyles.Bold);
            glyphLbl.alignment = TextAlignmentOptions.Center;
            Stretch(glyphLbl.rectTransform);

            var tagGo = new GameObject("NameTag", typeof(RectTransform), typeof(Image));
            tagGo.transform.SetParent(rt, false);
            var tagRt = (RectTransform)tagGo.transform;
            tagRt.anchorMin = new Vector2(0.5f, 0f);
            tagRt.anchorMax = new Vector2(0.5f, 0f);
            tagRt.pivot = new Vector2(0.5f, 1f);
            tagRt.anchoredPosition = new Vector2(0f, -4f);
            var tagBg = tagGo.GetComponent<Image>();
            tagBg.color = new Color(0.045f, 0.052f, 0.075f, 0.90f);
            tagBg.raycastTarget = false;

            var tagLbl = CreateLabel("TagText", tagRt, tagText, 12f, _theme.inkFocused, FontStyles.Normal);
            tagLbl.alignment = TextAlignmentOptions.Center;
            Stretch(tagLbl.rectTransform, left: 6f, right: 6f);

            var widget = new WorldSlotPinWidget
            {
                Key = key,
                Root = rt,
                Button = btn,
                OuterRing = ringImg,
                CoreCircle = coreImg,
                OccupiedDotRoot = dotGo,
                FestivalDiamondRoot = diaGo,
                GlyphLabel = glyphLbl,
                NameTagRoot = tagGo,
                NameTagLabel = tagLbl,
                OnClickAction = onClick
            };

            btn.onClick.AddListener(() => widget.OnClickAction?.Invoke());

            var relay = pinGo.AddComponent<HoverRelay>();
            relay.OnHoverChanged = h =>
            {
                widget.IsHovered = h;
                if (widget.NameTagRoot != null)
                {
                    bool show = widget.IsSelected || widget.IsHovered || (widget.IsDedicatedFestival && widget.IsOccupied);
                    SetActiveIfChanged(widget.NameTagRoot, show);
                }
            };
            widget.Relay = relay;

            UpdateWorldPinWidgetVisual(widget, isSelected, isDedicatedFestival, isOccupied, tagText, showTagByDefault, useValidGreenAccent);
            ApplyUiLayer(pinGo);
            return widget;
        }

        private void UpdateWorldPinWidgetVisual(
            WorldSlotPinWidget widget,
            bool isSelected,
            bool isDedicatedFestival,
            bool isOccupied,
            string tagText,
            bool showTagByDefault,
            bool useValidGreenAccent)
        {
            widget.IsSelected = isSelected;
            widget.IsDedicatedFestival = isDedicatedFestival;
            widget.IsOccupied = isOccupied;
            widget.UseValidGreenAccent = useValidGreenAccent;

            float pinSize = isSelected ? 38f : (isDedicatedFestival ? 36f : 28f);
            widget.Root.sizeDelta = new Vector2(pinSize, pinSize);

            Color activeHighlight = useValidGreenAccent ? _theme.validFootprintColor : _theme.accent;
            widget.CoreCircle.color = isSelected
                ? activeHighlight
                : (isDedicatedFestival
                    ? new Color(0.18f, 0.12f, 0.05f, 0.88f)
                    : new Color(0.055f, 0.065f, 0.095f, 0.78f));

            widget.OuterRing.color = isSelected
                ? _theme.inkFocused
                : (isDedicatedFestival
                    ? _theme.warningAccent
                    : (isOccupied ? _theme.gridLineColor : new Color(1f, 1f, 1f, 0.55f)));

            SetActiveIfChanged(widget.FestivalDiamondRoot, isDedicatedFestival);
            if (isDedicatedFestival && widget.FestivalDiamondRoot != null)
                widget.FestivalDiamondRoot.GetComponent<Image>().color = isSelected ? _theme.inkFocused : _theme.warningAccent;

            SetActiveIfChanged(widget.OccupiedDotRoot, !isDedicatedFestival && isOccupied);
            if (!isDedicatedFestival && isOccupied && widget.OccupiedDotRoot != null)
                ((RectTransform)widget.OccupiedDotRoot.transform).sizeDelta = new Vector2(isSelected ? 10f : 8f, isSelected ? 10f : 8f);

            SetActiveIfChanged(widget.GlyphLabel.gameObject, !isDedicatedFestival && !isOccupied);
            if (!isDedicatedFestival && !isOccupied)
                widget.GlyphLabel.fontSize = isSelected ? 20f : 16f;

            string safeTag = tagText ?? string.Empty;
            widget.NameTagLabel.text = safeTag;
            widget.NameTagLabel.color = isDedicatedFestival ? _theme.warningAccent : _theme.inkFocused;
            widget.NameTagLabel.fontStyle = isSelected ? FontStyles.Bold : FontStyles.Normal;
            ((RectTransform)widget.NameTagRoot.transform).sizeDelta = new Vector2(Mathf.Max(94f, safeTag.Length * 11.5f + 22f), 22f);
            SetActiveIfChanged(widget.NameTagRoot, showTagByDefault || widget.IsHovered);
        }

        private void RenderWorldContextBar(HubEditorViewState state)
        {
            if (_worldContextBarRoot == null) return;

            DecorationPlacement sel = state.SelectedPlacement;
            bool showEmptyCursorControls = !state.IsReadOnly && !state.IsOverviewCameraMode && sel == null &&
                                           (state.CanNudgeVertical || state.CanNudgePrimary || state.CanNudgeSecondary);
            bool show = (!state.IsReadOnly && !state.IsOverviewCameraMode && sel != null) || showEmptyCursorControls;
            _worldContextBarRoot.gameObject.SetActive(show);
            if (!show) return;

            if (sel != null)
            {
                string itemName = ResolveDisplayName(state, sel.DecorationId);
                string coordSuffix = !string.IsNullOrEmpty(state.CoordinateReadout)
                    ? $"  ·  {state.CoordinateReadout}"
                    : string.Empty;
                string flipSuffix = sel.LocalPose.FlipX ? " · 翻转" : string.Empty;
                _ctxTitleLabel.text = $"{itemName}{coordSuffix}{flipSuffix}";
            }
            else if (state.CanNudgeVertical)
            {
                _ctxTitleLabel.text = $"高度层游标  ·  {state.CoordinateReadout}";
            }
            else
            {
                _ctxTitleLabel.text = $"放置游标  ·  {state.CoordinateReadout}";
            }

            bool suspended = false;
            string blockingFest = string.Empty;
            if (sel != null)
            {
                if (state.TargetKind == HubEditorTargetKind.Slot && state.HasSelectedSlot)
                {
                    suspended = state.SelectedSlot.IsSuspendedByFestival;
                    blockingFest = state.SelectedSlot.BlockingFestivalId;
                }
                else if (state.ZonePlacements != null)
                {
                    for (int i = 0; i < state.ZonePlacements.Count; i++)
                    {
                        if (state.ZonePlacements[i].IsSelected)
                        {
                            suspended = state.ZonePlacements[i].IsSuspendedByFestival;
                            blockingFest = state.ZonePlacements[i].BlockingFestivalId;
                            break;
                        }
                    }
                }
            }

            _ctxSuspendNoteRoot.SetActive(suspended);
            if (suspended)
            {
                string fest = _viewModel != null
                    ? _viewModel.LocalizeFestivalLabel(blockingFest)
                    : HubDecorationEditorViewModel.TranslateFestivalLabel(blockingFest);
                _ctxSuspendNoteLabel.text = $"{(string.IsNullOrEmpty(fest) ? "节日" : fest)}景物暂代此位 · 个人件完好保留";
            }

            bool showNudge = state.CanNudgePrimary || state.CanNudgeSecondary || state.CanNudgeVertical;
            if (_ctxNudgeRowRoot != null)
            {
                _ctxNudgeRowRoot.SetActive(showNudge);
                if (showNudge)
                {
                    _ctxMoveSecNegPill.Label.text = state.SecondaryAxisNegLabel;
                    _ctxMoveSecPosPill.Label.text = state.SecondaryAxisPosLabel;
                    _ctxMoveLeftPill.Button.gameObject.SetActive(state.CanNudgePrimary);
                    _ctxMoveRightPill.Button.gameObject.SetActive(state.CanNudgePrimary);
                    _ctxMoveSecNegPill.Button.gameObject.SetActive(state.CanNudgeSecondary);
                    _ctxMoveSecPosPill.Button.gameObject.SetActive(state.CanNudgeSecondary);
                    _ctxMoveVertDownPill.Button.gameObject.SetActive(state.CanNudgeVertical);
                    _ctxMoveVertUpPill.Button.gameObject.SetActive(state.CanNudgeVertical);
                    SetPillInteractable(_ctxMoveLeftPill, state.CanNudgePrimary);
                    SetPillInteractable(_ctxMoveRightPill, state.CanNudgePrimary);
                    SetPillInteractable(_ctxMoveSecNegPill, state.CanNudgeSecondary);
                    SetPillInteractable(_ctxMoveSecPosPill, state.CanNudgeSecondary);
                    SetPillInteractable(_ctxMoveVertDownPill, state.CanNudgeVertical);
                    SetPillInteractable(_ctxMoveVertUpPill, state.CanNudgeVertical);
                }
            }

            string axisName = state.SelectedFree3DAxis == 1 ? "X" : (state.SelectedFree3DAxis == 2 ? "Z" : "Y");
            if (_ctxRotatePill?.Button != null)
            {
                _ctxRotatePill.Button.gameObject.SetActive(state.CanRotate);
                _ctxRotatePill.Label.text = state.CanCycleRotationAxis ? $"旋转 {axisName}" : "旋转";
                SetPillInteractable(_ctxRotatePill, state.CanRotate);
            }

            if (_ctxRotateAxisPill?.Button != null)
            {
                _ctxRotateAxisPill.Button.gameObject.SetActive(state.CanCycleRotationAxis);
                _ctxRotateAxisPill.Label.text = $"轴 {axisName}";
                SetPillInteractable(_ctxRotateAxisPill, state.CanCycleRotationAxis);
            }

            if (_ctxStackPill?.Button != null)
            {
                _ctxStackPill.Button.gameObject.SetActive(state.CanStackOnSelectedPlacement);
                SetPillInteractable(_ctxStackPill, state.CanStackOnSelectedPlacement);
            }

            bool hasSelectedItem = sel != null;
            _ctxFlipPill.Button.gameObject.SetActive(hasSelectedItem);
            _ctxVariantPill.Button.gameObject.SetActive(hasSelectedItem);
            _ctxRemovePill.Button.gameObject.SetActive(hasSelectedItem);

            if (hasSelectedItem)
            {
                string localizedVariant = _viewModel != null
                    ? _viewModel.LocalizeVariantLabel(sel.VariantId)
                    : HubDecorationEditorViewModel.TranslateVariantLabel(sel.VariantId);
                string variantLabel = string.IsNullOrEmpty(sel.VariantId)
                    ? "配色"
                    : $"配色 · {localizedVariant}";
                _ctxVariantPill.Label.text = variantLabel;
            }

            SetPillInteractable(_ctxFlipPill, state.CanFlip);
            SetPillInteractable(_ctxVariantPill, state.CanCycleVariant);
            SetPillInteractable(_ctxRemovePill, state.CanRemove);
        }

        private void CancelActivePointerDrag()
        {
            if (!_isDraggingPlacement)
                return;
            _isDraggingPlacement = false;
            _dragPointerId = int.MinValue;
            _dragPlacementId = string.Empty;
            _dragZoneId = string.Empty;
            _dragSession = null;
            _dragMoved = false;
            _dragLastTargetValid = false;
            _viewModel?.CancelMovePreview();
        }

        private void HandleWorldGridPointerDown(PointerEventData eventData)
        {
            // Validate button and active pointer ownership BEFORE touching an in-progress drag
            // so right-clicks or secondary touch pointers never cancel an active drag transaction.
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left)
                return;
            if (_isDraggingPlacement)
            {
                if (eventData.pointerId != _dragPointerId)
                    return;
                CancelActivePointerDrag();
            }
            if (_viewModel == null || _viewModel.State == null || _viewModel.State.IsReadOnly)
                return;

            var state = _viewModel.State;
            if (!state.HasSelectedZone || !_viewModel.Room.TryGetZone(state.SelectedZone.ZoneId, out HubZoneDescriptor activeZone) || activeZone == null)
                return;

            // For Volume3D zones, perform true collider-free 3D ray-vs-AABB picking sorted by nearest distance,
            // then project the SAME pointer-down ray onto the drag elevation plane so frame-1 drag has zero jump.
            if (activeZone.Orientation == HubZoneOrientation.Volume3D &&
                TryPickVolumePlacementByRay(eventData.position, activeZone, out HubEditorZonePlacementSummary pickedVol, out Vector3 hitLocal3D))
            {
                _viewModel.SelectPlacementById(pickedVol.PlacementId);
                float dragPlaneY = pickedVol.LocalPose.Position.Y;
                // Intersect the UNCLAMPED support plane at dragPlaneY so edge picks whose plane projection
                // falls slightly past zone bounds still compute an exact zero-jump grab offset on that plane!
                if (!TryIntersectActiveZonePlaneUnclamped(eventData.position, dragPlaneY, out _, out Vector3 planeHitLocal))
                    return;
                ArmPointerDrag(eventData.pointerId, pickedVol.PlacementId, activeZone.ZoneId, pickedVol.LocalPose.Position.ToUnity(), planeHitLocal);
                return;
            }

            float sliceY = activeZone.Orientation == HubZoneOrientation.Volume3D
                ? state.GridCursorPosition.Y
                : activeZone.Bounds.Min.Y;

            if (!TryRaycastActiveZone(eventData.position, sliceY, out HubZoneDescriptor zone, out Vector3 roomLocal))
                return;

            // F12: Pick NEAREST overlapping placement by planar distance instead of first list match
            var placements = state.ZonePlacements;
            if (placements != null)
            {
                bool foundBest = false;
                float bestDistSq = float.MaxValue;
                HubEditorZonePlacementSummary bestZp = default;
                for (int i = 0; i < placements.Count; i++)
                {
                    var zp = placements[i];
                    if (!string.Equals(zp.ZoneId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    HubBounds3 box = HubBounds3.ComputeFootprint(zp.LocalPose, zp.FootprintSize, zone.Orientation, 0.22f);
                    bool hit = zone.Orientation switch
                    {
                        HubZoneOrientation.FloorXZ => roomLocal.x >= box.Min.X && roomLocal.x <= box.Max.X && roomLocal.z >= box.Min.Z && roomLocal.z <= box.Max.Z,
                        HubZoneOrientation.WallXY => roomLocal.x >= box.Min.X && roomLocal.x <= box.Max.X && roomLocal.y >= box.Min.Y && roomLocal.y <= box.Max.Y,
                        HubZoneOrientation.WallZY => roomLocal.z >= box.Min.Z && roomLocal.z <= box.Max.Z && roomLocal.y >= box.Min.Y && roomLocal.y <= box.Max.Y,
                        _ => box.ContainsPoint(roomLocal.ToHub(), 0.2f)
                    };
                    if (!hit) continue;

                    Vector3 center = zp.LocalPose.Position.ToUnity();
                    float distSq = zone.Orientation switch
                    {
                        HubZoneOrientation.FloorXZ => (roomLocal.x - center.x) * (roomLocal.x - center.x) + (roomLocal.z - center.z) * (roomLocal.z - center.z),
                        HubZoneOrientation.WallXY => (roomLocal.x - center.x) * (roomLocal.x - center.x) + (roomLocal.y - center.y) * (roomLocal.y - center.y),
                        HubZoneOrientation.WallZY => (roomLocal.z - center.z) * (roomLocal.z - center.z) + (roomLocal.y - center.y) * (roomLocal.y - center.y),
                        _ => (roomLocal - center).sqrMagnitude
                    };
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestZp = zp;
                        foundBest = true;
                    }
                }

                if (foundBest)
                {
                    _viewModel.SelectPlacementById(bestZp.PlacementId);
                    ArmPointerDrag(eventData.pointerId, bestZp.PlacementId, zone.ZoneId, bestZp.LocalPose.Position.ToUnity(), roomLocal);
                    return;
                }
            }

            // Otherwise move the active grid cursor directly to the clicked cell (do NOT arm placement drag!)
            _viewModel.SetGridCursor(zone.ZoneId, roomLocal.ToHub(), clearSelectedPlacement: true);
        }

        private void ArmPointerDrag(int pointerId, string placementId, string zoneId, Vector3 propLocalPos, Vector3 hitLocalPos)
        {
            _isDraggingPlacement = true;
            _dragPointerId = pointerId;
            _dragPlacementId = placementId;
            _dragZoneId = zoneId;
            _dragSession = _viewModel?.EditSession;
            _dragGrabOffsetLocal = propLocalPos - hitLocalPos;
            _dragPlaneElevationY = propLocalPos.y;
            _dragMoved = false;
            _dragLastTargetValid = false;
        }

        private void HandleWorldGridPointerDrag(PointerEventData eventData)
        {
            if (!_isDraggingPlacement || eventData == null || eventData.pointerId != _dragPointerId)
                return;
            if (_viewModel == null || _viewModel.State == null || _viewModel.State.IsReadOnly ||
                !ReferenceEquals(_viewModel.EditSession, _dragSession))
            {
                CancelActivePointerDrag();
                return;
            }
            if (_viewModel.State.SelectedPlacement == null ||
                !string.Equals(_viewModel.State.SelectedPlacement.PlacementId, _dragPlacementId, StringComparison.OrdinalIgnoreCase) ||
                !_viewModel.State.HasSelectedZone ||
                !string.Equals(_viewModel.State.SelectedZone.ZoneId, _dragZoneId, StringComparison.OrdinalIgnoreCase))
            {
                CancelActivePointerDrag();
                return;
            }

            if (!TryRaycastActiveZone(eventData.position, _dragPlaneElevationY, out HubZoneDescriptor zone, out Vector3 roomLocal))
            {
                _dragLastTargetValid = false;
                _viewModel.CancelMovePreview();
                return;
            }

            Vector3 targetPos = roomLocal + _dragGrabOffsetLocal;
            if (zone.Orientation == HubZoneOrientation.Volume3D)
                targetPos.y = _dragPlaneElevationY;

            _dragMoved = true;
            _dragLastTargetValid = true;
            _viewModel.PreviewMoveSelectedToZonePosition(zone.ZoneId, targetPos.ToHub());
        }

        private void HandleWorldGridPointerEndDrag(PointerEventData eventData)
        {
            if (!_isDraggingPlacement || eventData == null || eventData.pointerId != _dragPointerId)
                return;

            bool hadValidMove = _dragMoved && _dragLastTargetValid;
            string expectedPlacementId = _dragPlacementId;
            string expectedZoneId = _dragZoneId;
            HubEditSession expectedSession = _dragSession;
            float planeY = _dragPlaneElevationY;
            Vector3 grabOffset = _dragGrabOffsetLocal;
            _isDraggingPlacement = false;
            _dragPointerId = int.MinValue;
            _dragPlacementId = string.Empty;
            _dragZoneId = string.Empty;
            _dragSession = null;
            _dragMoved = false;
            _dragLastTargetValid = false;

            // Verify authority, session generation, active zone, and active placement identity BEFORE committing
            // so switching selection mid-drag (e.g. via Q/E hotkey) NEVER moves the newly selected item!
            bool identityIntact = _viewModel != null &&
                                  _viewModel.State != null &&
                                  !_viewModel.State.IsReadOnly &&
                                  ReferenceEquals(_viewModel.EditSession, expectedSession) &&
                                  _viewModel.State.SelectedPlacement != null &&
                                  string.Equals(_viewModel.State.SelectedPlacement.PlacementId, expectedPlacementId, StringComparison.OrdinalIgnoreCase) &&
                                  _viewModel.State.HasSelectedZone &&
                                  string.Equals(_viewModel.State.SelectedZone.ZoneId, expectedZoneId, StringComparison.OrdinalIgnoreCase);

            if (hadValidMove && identityIntact &&
                TryRaycastActiveZone(eventData.position, planeY, out HubZoneDescriptor releaseZone, out Vector3 releaseLocal) &&
                string.Equals(releaseZone.ZoneId, expectedZoneId, StringComparison.OrdinalIgnoreCase))
            {
                Vector3 releaseTarget = releaseLocal + grabOffset;
                if (releaseZone.Orientation == HubZoneOrientation.Volume3D)
                    releaseTarget.y = planeY;
                _viewModel.PreviewMoveSelectedToZonePosition(releaseZone.ZoneId, releaseTarget.ToHub());
                _viewModel.CommitMovePreview();
            }
            else
            {
                _viewModel?.CancelMovePreview();
            }
        }

        private void HandleWorldGridPointerUp(PointerEventData eventData)
        {
            if (!_isDraggingPlacement || eventData == null || eventData.pointerId != _dragPointerId)
                return;
            if (!_dragMoved)
                CancelActivePointerDrag();
        }

        private bool TryPickVolumePlacementByRay(
            Vector2 screenPosition,
            HubZoneDescriptor zone,
            out HubEditorZonePlacementSummary picked,
            out Vector3 hitLocal)
        {
            picked = default;
            hitLocal = Vector3.zero;
            if (_roomBinding == null || _roomBinding.RootTransform == null || _viewModel?.State?.ZonePlacements == null)
                return false;

            Camera worldCam = ResolveWorldCamera();
            if (worldCam == null)
                return false;

            Ray worldRay = worldCam.ScreenPointToRay(screenPosition);
            Transform root = _roomBinding.RootTransform;
            Matrix4x4 worldToLocal = root.worldToLocalMatrix;
            Vector3 localOrigin = worldToLocal.MultiplyPoint3x4(worldRay.origin);
            Vector3 localDir = worldToLocal.MultiplyVector(worldRay.direction);
            float dirMag = localDir.magnitude;
            if (dirMag < 1e-6f)
                return false;
            localDir /= dirMag;

            float bestT = float.MaxValue;
            bool found = false;
            var list = _viewModel.State.ZonePlacements;
            for (int i = 0; i < list.Count; i++)
            {
                var zp = list[i];
                if (!string.Equals(zp.ZoneId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                    continue;
                HubBounds3 box = HubBounds3.ComputeFootprint(zp.LocalPose, zp.FootprintSize, HubZoneOrientation.Volume3D, 0.12f);
                if (TryIntersectRayBox(localOrigin, localDir, box.Min.ToUnity(), box.Max.ToUnity(), out float t) && t < bestT)
                {
                    bestT = t;
                    picked = zp;
                    hitLocal = localOrigin + localDir * t;
                    found = true;
                }
            }
            return found;
        }

        private static bool TryIntersectRayBox(Vector3 origin, Vector3 dir, Vector3 min, Vector3 max, out float tHit)
        {
            tHit = 0f;
            float tMin = 0f;
            float tMax = float.MaxValue;

            for (int axis = 0; axis < 3; axis++)
            {
                float o = origin[axis];
                float d = dir[axis];
                if (Mathf.Abs(d) < 1e-6f)
                {
                    if (o < min[axis] || o > max[axis])
                        return false;
                }
                else
                {
                    float inv = 1f / d;
                    float t1 = (min[axis] - o) * inv;
                    float t2 = (max[axis] - o) * inv;
                    if (t1 > t2) (t1, t2) = (t2, t1);
                    if (t1 > tMin) tMin = t1;
                    if (t2 < tMax) tMax = t2;
                    if (tMin > tMax)
                        return false;
                }
            }

            tHit = tMin;
            return tMax >= 0f;
        }

        private bool TryIntersectActiveZonePlaneUnclamped(Vector2 screenPosition, float elevationSliceY, out HubZoneDescriptor zone, out Vector3 roomLocal)
        {
            zone = null;
            roomLocal = Vector3.zero;
            if (_roomBinding == null || _roomBinding.RootTransform == null || _viewModel == null)
                return false;

            var state = _viewModel.State;
            if (state == null || !state.HasSelectedZone || !_viewModel.Room.TryGetZone(state.SelectedZone.ZoneId, out zone) || zone == null)
                return false;

            Camera worldCam = ResolveWorldCamera();
            if (worldCam == null)
                return false;

            Transform root = _roomBinding.RootTransform;
            Vector3 planeOrigin;
            Vector3 planeNormal;
            switch (zone.Orientation)
            {
                case HubZoneOrientation.WallXY:
                    planeOrigin = root.TransformPoint(new Vector3(0f, 0f, zone.Bounds.Min.Z));
                    planeNormal = root.forward;
                    break;
                case HubZoneOrientation.WallZY:
                    planeOrigin = root.TransformPoint(new Vector3(zone.Bounds.Min.X, 0f, 0f));
                    planeNormal = root.right;
                    break;
                case HubZoneOrientation.Volume3D:
                    planeOrigin = root.TransformPoint(new Vector3(0f, Mathf.Clamp(elevationSliceY, zone.Bounds.Min.Y, zone.Bounds.Max.Y), 0f));
                    planeNormal = root.up;
                    break;
                default:
                    planeOrigin = root.TransformPoint(new Vector3(0f, zone.Bounds.Min.Y, 0f));
                    planeNormal = root.up;
                    break;
            }

            Plane mathPlane = new Plane(planeNormal, planeOrigin);
            Ray ray = worldCam.ScreenPointToRay(screenPosition);
            if (!mathPlane.Raycast(ray, out float enter) || enter < 0f)
                return false;

            Vector3 worldHit = ray.GetPoint(enter);
            roomLocal = root.InverseTransformPoint(worldHit);
            return true;
        }

        private bool TryRaycastActiveZone(Vector2 screenPosition, float elevationSliceY, out HubZoneDescriptor zone, out Vector3 roomLocal)
        {
            if (!TryIntersectActiveZonePlaneUnclamped(screenPosition, elevationSliceY, out zone, out roomLocal))
                return false;

            const float pad = 0.65f;
            bool nearBounds = zone.Orientation switch
            {
                HubZoneOrientation.FloorXZ or HubZoneOrientation.Volume3D =>
                    roomLocal.x >= zone.Bounds.Min.X - pad && roomLocal.x <= zone.Bounds.Max.X + pad &&
                    roomLocal.z >= zone.Bounds.Min.Z - pad && roomLocal.z <= zone.Bounds.Max.Z + pad,
                HubZoneOrientation.WallXY =>
                    roomLocal.x >= zone.Bounds.Min.X - pad && roomLocal.x <= zone.Bounds.Max.X + pad &&
                    roomLocal.y >= zone.Bounds.Min.Y - pad && roomLocal.y <= zone.Bounds.Max.Y + pad,
                HubZoneOrientation.WallZY =>
                    roomLocal.z >= zone.Bounds.Min.Z - pad && roomLocal.z <= zone.Bounds.Max.Z + pad &&
                    roomLocal.y >= zone.Bounds.Min.Y - pad && roomLocal.y <= zone.Bounds.Max.Y + pad,
                _ => true
            };
            return nearBounds;
        }

        private void TickBottomDockVisuals(float dt)
        {
            _pinPulseTime += dt * 3.5f;
            float pulse = 1f + 0.08f * Mathf.Sin(_pinPulseTime);
            for (int i = 0; i < _worldPinWidgets.Count; i++)
            {
                var pin = _worldPinWidgets[i];
                if (pin == null || pin.Root == null || !pin.Root.gameObject.activeSelf) continue;
                float targetScale = pin.IsSelected ? pulse : (pin.IsHovered ? 1.14f : 1f);
                pin.Root.localScale = Vector3.one * targetScale;
            }
        }

        private void UpdateWorldProjectedWidgets()
        {
            if (_roomBinding == null || _canvasRoot == null || _viewModel == null || _viewModel.State.IsReadOnly)
                return;

            Camera worldCam = ResolveWorldCamera();
            if (worldCam == null)
                return;

            Rect canvasRect = _canvasRoot.rect;
            if (canvasRect.width < 10f || canvasRect.height < 10f)
                return;

            float halfW = canvasRect.width * 0.5f;
            float halfH = canvasRect.height * 0.5f;
            float minPinY = -halfH + _theme.bottomDockHeight + 28f;
            float maxPinY = halfH - _theme.topBarHeight - 30f;
            float nearClip = Mathf.Max(0.05f, worldCam.nearClipPlane);

            Vector2 selectedPinCanvasPos = Vector2.zero;
            bool selectedPinVisible = false;

            for (int i = 0; i < _worldPinWidgets.Count; i++)
            {
                var pin = _worldPinWidgets[i];
                if (pin == null || pin.Root == null) continue;

                Vector3 worldPos;
                if (pin.IsZonePlacement || pin.IsTrackPlacement || pin.IsSurfacePlacement)
                {
                    if (TryGetMountedPinWorldPos(pin.PlacementId, out Vector3 boundsTopPos))
                    {
                        worldPos = boundsTopPos;
                    }
                    else if (pin.IsZonePlacement)
                    {
                        if (!_roomBinding.TryResolveTargetAnchor(HubPlacementKind.Zone, pin.ZoneId, out Transform parent, out Vector3 offset) || parent == null)
                        {
                            SetActiveIfChanged(pin.Root.gameObject, false);
                            continue;
                        }
                        float yOff = pin.ZoneOrientation == HubZoneOrientation.WallXY || pin.ZoneOrientation == HubZoneOrientation.WallZY ? 0.65f : 1.05f;
                        worldPos = parent.TransformPoint(offset + pin.ZoneLocalPos.ToUnity()) + new Vector3(0f, yOff, 0f);
                    }
                    else if (_roomBinding.RootTransform != null)
                    {
                        worldPos = _roomBinding.RootTransform.TransformPoint(pin.ZoneLocalPos.ToUnity()) + new Vector3(0f, 1.05f, 0f);
                    }
                    else
                    {
                        SetActiveIfChanged(pin.Root.gameObject, false);
                        continue;
                    }
                }
                else
                {
                    if (!_roomBinding.TryResolveTargetAnchor(HubPlacementKind.Slot, pin.SlotId, out Transform parent, out Vector3 offset) || parent == null)
                    {
                        SetActiveIfChanged(pin.Root.gameObject, false);
                        continue;
                    }

                    float pinHeightOffset = pin.IsDedicatedFestival
                        ? 2.20f
                        : (offset.y > 2.2f ? 0.15f : 1.05f);
                    worldPos = parent.TransformPoint(offset) + new Vector3(0f, pinHeightOffset, 0f);
                }

                // F7: Use Unity's exact WorldToViewportPoint (handles lens-shift, physical cameras, ortho & perspective cleanly)
                Vector3 vp = worldCam.WorldToViewportPoint(worldPos);
                bool inView = vp.z > nearClip && vp.x >= 0.02f && vp.x <= 0.98f && vp.y >= 0.02f && vp.y <= 0.98f;
                SetActiveIfChanged(pin.Root.gameObject, inView);
                if (!inView) continue;

                float lx = (vp.x - 0.5f) * canvasRect.width;
                float ly = Mathf.Clamp((vp.y - 0.5f) * canvasRect.height, minPinY, maxPinY);
                pin.Root.anchoredPosition = new Vector2(lx, ly);

                if (pin.IsSelected)
                {
                    selectedPinCanvasPos = new Vector2(lx, ly);
                    selectedPinVisible = true;
                }
            }

            // Position the floating contextual action bar neatly above the selected prop without overlapping top bar / bottom dock
            if (_worldContextBarRoot != null && _worldContextBarRoot.gameObject.activeSelf)
            {
                float barX = selectedPinVisible
                    ? Mathf.Clamp(selectedPinCanvasPos.x, -halfW + 250f, halfW - 250f)
                    : 0f;
                float barY = selectedPinVisible
                    ? Mathf.Clamp(selectedPinCanvasPos.y + 92f, -halfH + _theme.bottomDockHeight + 48f, halfH - _theme.topBarHeight - 138f)
                    : (-halfH + _theme.bottomDockHeight + 48f);
                _worldContextBarRoot.anchoredPosition = new Vector2(barX, barY);
            }
        }

        private bool TryGetMountedPinWorldPos(string placementId, out Vector3 topWorldPos)
        {
            topWorldPos = Vector3.zero;
            GameObject live = ResolveMountedInstanceForPlacement(placementId);
            if (live == null) return false;

            _pinBoundsScratch.Clear();
            live.GetComponentsInChildren(false, _pinBoundsScratch);
            Bounds b = default;
            bool hasBounds = false;
            for (int i = 0; i < _pinBoundsScratch.Count; i++)
            {
                var r = _pinBoundsScratch[i];
                if (r == null || !r.enabled) continue;
                if (!hasBounds) { b = r.bounds; hasBounds = true; }
                else b.Encapsulate(r.bounds);
            }
            if (!hasBounds) return false;

            topWorldPos = new Vector3(b.center.x, b.max.y + 0.28f, b.center.z);
            return true;
        }

        private static void SetActiveIfChanged(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active)
                go.SetActive(active);
        }

        private TopPillButton CreateTopPillButton(
            string name,
            RectTransform parent,
            string text,
            float preferredWidth,
            Action onClick,
            bool isPrimary = false,
            bool isWarning = false)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var le = go.GetComponent<LayoutElement>();
            // M15: Allow non-primary pills to flex down slightly on 4:3/narrow viewports so Commit/Cancel never clip!
            le.minWidth = isPrimary ? preferredWidth : Mathf.Min(preferredWidth, Mathf.Max(46f, preferredWidth * 0.72f));
            le.preferredWidth = preferredWidth;
            le.minHeight = 28f;

            var bg = go.GetComponent<Image>();
            var btn = go.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            if (onClick != null)
                btn.onClick.AddListener(() => onClick());

            var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(go.transform, false);
            var art = (RectTransform)accentGo.transform;
            art.anchorMin = new Vector2(0f, 0f);
            art.anchorMax = new Vector2(1f, 0f);
            art.pivot = new Vector2(0.5f, 0f);
            art.anchoredPosition = Vector2.zero;
            art.sizeDelta = new Vector2(0f, 2f);
            var accentBar = accentGo.GetComponent<Image>();
            accentBar.raycastTarget = false;

            var label = CreateLabel("Label", (RectTransform)go.transform, text, 13.5f, _theme.inkFocused, isPrimary ? FontStyles.Bold : FontStyles.Normal);
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 10.5f;
            label.fontSizeMax = 13.5f;
            label.overflowMode = TextOverflowModes.Ellipsis;
            Stretch(label.rectTransform, left: 4f, right: 4f);

            var pill = new TopPillButton
            {
                Button = btn,
                Background = bg,
                AccentBar = accentBar,
                Label = label,
                IsPrimary = isPrimary,
                IsWarning = isWarning
            };

            var relay = go.AddComponent<HoverRelay>();
            relay.OnHoverChanged = h =>
            {
                pill.IsHovered = h && pill.IsInteractable;
                ApplyPillVisual(pill);
            };
            pill.Relay = relay;

            ApplyPillVisual(pill);
            ApplyUiLayer(go);
            return pill;
        }

        private void SetPillInteractable(TopPillButton pill, bool interactable)
        {
            if (pill == null) return;
            pill.IsInteractable = interactable;
            if (pill.Button != null) pill.Button.interactable = interactable;
            if (!interactable) pill.IsHovered = false;
            ApplyPillVisual(pill);
        }

        private void ApplyPillVisual(TopPillButton pill)
        {
            if (pill == null || pill.Background == null) return;
            if (!pill.IsInteractable)
            {
                pill.Background.color = new Color(1f, 1f, 1f, 0.03f);
                pill.AccentBar.color = Color.clear;
                pill.Label.color = new Color(_theme.inkSecondary.r, _theme.inkSecondary.g, _theme.inkSecondary.b, 0.36f);
                return;
            }

            if (pill.IsPrimary)
            {
                pill.Background.color = pill.IsHovered
                    ? Color.Lerp(_theme.accent, Color.white, 0.14f)
                    : _theme.accent;
                pill.AccentBar.color = Color.clear;
                pill.Label.color = _theme.inkFocused;
                return;
            }

            Color activeAccent = pill.IsWarning ? _theme.warningAccent : _theme.accent;
            if (pill.IsActive)
            {
                pill.Background.color = pill.IsWarning ? _theme.warningWashColor : _theme.focusWashColor;
                pill.AccentBar.color = activeAccent;
                pill.Label.color = _theme.inkFocused;
            }
            else if (pill.IsHovered)
            {
                pill.Background.color = new Color(1f, 1f, 1f, 0.12f);
                pill.AccentBar.color = activeAccent;
                pill.Label.color = _theme.inkFocused;
            }
            else
            {
                pill.Background.color = new Color(1f, 1f, 1f, 0.055f);
                pill.AccentBar.color = Color.clear;
                pill.Label.color = _theme.inkIdle;
            }
        }

        private static void AddAccentEdge(RectTransform parent, bool top, float height, Color color)
        {
            var go = new GameObject(top ? "TopAccentEdge" : "BottomHairline", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = top ? new Vector2(0f, 1f) : new Vector2(0f, 0f);
            rt.anchorMax = top ? new Vector2(1f, 1f) : new Vector2(1f, 0f);
            rt.pivot = top ? new Vector2(0.5f, 1f) : new Vector2(0.5f, 0f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(0f, height);
            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
        }

        private static void AddFlexSpacer(RectTransform parent)
        {
            var go = new GameObject("FlexSpacer", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().flexibleWidth = 1f;
        }

        private GameObject AddVerticalDivider(RectTransform parent)
        {
            var go = new GameObject("VDivider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var le = go.GetComponent<LayoutElement>();
            le.minWidth = 1f;
            le.preferredWidth = 1f;
            var img = go.GetComponent<Image>();
            img.color = _theme.hairlineColor;
            img.raycastTarget = false;
            return go;
        }
    }
}
