using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.UI
{
    public sealed partial class HubDecorationEditorPanel
    {
        private sealed class TopPillButton
        {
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
        }

        private sealed class WorldSlotPinWidget
        {
            public string SlotId;
            public bool IsSelected;
            public bool IsDedicatedFestival;
            public bool IsOccupied;
            public bool IsHovered;
            public RectTransform Root;
            public Button Button;
            public Image OuterRing;
            public Image CoreCircle;
            public TMP_Text GlyphLabel;
            public GameObject NameTagRoot;
            public TMP_Text NameTagLabel;
            public HoverRelay Relay;
        }

        // BottomVisualDock chrome roots
        private CanvasGroup _bottomDockCanvasGroup;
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
        private RectTransform _cardContentRoot;
        private GameObject _dockEmptyStateRoot;
        private TMP_Text _dockEmptyStateLabel;

        // Floating world context bar (near selected prop)
        private TMP_Text _ctxTitleLabel;
        private GameObject _ctxSuspendNoteRoot;
        private TMP_Text _ctxSuspendNoteLabel;
        private TopPillButton _ctxFlipPill;
        private TopPillButton _ctxVariantPill;
        private TopPillButton _ctxRemovePill;

        // Visitor minimal banner (RemoteReadOnly)
        private TMP_Text _visitorTitleLabel;
        private GameObject _visitorFestivalChip;
        private TMP_Text _visitorFestivalLabel;
        private TMP_Text _visitorSubLabel;
        private TopPillButton _visitorCopyPill;
        private TopPillButton _visitorClosePill;

        // Dynamic lists
        private readonly List<TopPillButton> _presetPills = new List<TopPillButton>();
        private readonly List<TopPillButton> _staticTopPills = new List<TopPillButton>();
        private readonly List<CatalogCardWidget> _catalogCards = new List<CatalogCardWidget>();
        private readonly List<WorldSlotPinWidget> _worldPinWidgets = new List<WorldSlotPinWidget>();
        private float _pinPulseTime;

        private void ClearBottomDockLists()
        {
            for (int i = 0; i < _presetPills.Count; i++) _presetPills[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _staticTopPills.Count; i++) _staticTopPills[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _catalogCards.Count; i++) _catalogCards[i]?.Relay?.ClearCallbacks();
            for (int i = 0; i < _worldPinWidgets.Count; i++) _worldPinWidgets[i]?.Relay?.ClearCallbacks();
            _presetPills.Clear();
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

            // 1. In-world clickable slot pins layer
            var pinsGo = new GameObject("WorldSlotPinsLayer", typeof(RectTransform));
            pinsGo.transform.SetParent(hostRt, false);
            _worldPinsLayer = (RectTransform)pinsGo.transform;
            Stretch(_worldPinsLayer);

            // 2. Floating world-space contextual action bar (appears right above the selected placed prop)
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
            hlg.padding = new RectOffset(18, 14, 7, 7);
            hlg.spacing = 12f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            // Left: Title + visual load meter
            var leftAccent = new GameObject("TitleBar", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            leftAccent.transform.SetParent(_topBarRoot, false);
            leftAccent.GetComponent<Image>().color = _theme.accent;
            leftAccent.GetComponent<LayoutElement>().preferredWidth = 3f;

            _topTitleLabel = CreateLabel("Title", _topBarRoot, _theme.Localize(_theme.titleText), 20f, _theme.inkFocused, FontStyles.Bold);
            _topTitleLabel.overflowMode = TextOverflowModes.Overflow;
            _topTitleLabel.gameObject.AddComponent<LayoutElement>().preferredWidth = 98f;

            var loadGroup = new GameObject("LoadMeter", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            loadGroup.transform.SetParent(_topBarRoot, false);
            loadGroup.GetComponent<LayoutElement>().preferredWidth = 178f;
            var loadVlg = loadGroup.GetComponent<VerticalLayoutGroup>();
            loadVlg.spacing = 4f;
            loadVlg.childAlignment = TextAnchor.MiddleLeft;
            loadVlg.childControlWidth = true;
            loadVlg.childControlHeight = true;
            loadVlg.childForceExpandWidth = true;
            loadVlg.childForceExpandHeight = false;

            _topLoadLabel = CreateLabel("LoadText", (RectTransform)loadGroup.transform, "已摆 0/24 · 负荷 0/48", 13.5f, _theme.inkIdle, FontStyles.Normal);
            SetPreferredHeight(_topLoadLabel.gameObject, 18f);

            var meterBgGo = new GameObject("MeterTrack", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            meterBgGo.transform.SetParent(loadGroup.transform, false);
            meterBgGo.GetComponent<LayoutElement>().preferredHeight = 4f;
            meterBgGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.14f);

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

            // Flexible spacer
            AddFlexSpacer(_topBarRoot);

            // Center: Layout Preset slots (方案 1 / 方案 2 / 方案 3) + Festival Decoration toggle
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

            _topFestivalPill = CreateTopPillButton("FestivalPill", _topBarRoot, "节日装扮 · 开", 134f, () => _viewModel?.CycleFestivalOverlayMode(), isWarning: true);
            _staticTopPills.Add(_topFestivalPill);

            // Flexible spacer
            AddFlexSpacer(_topBarRoot);

            // Right: Undo / Redo / Camera Mode / Cancel / Save & Exit
            _topUndoPill = CreateTopPillButton("UndoPill", _topBarRoot, "撤销", 64f, () => _viewModel?.Undo());
            _topRedoPill = CreateTopPillButton("RedoPill", _topBarRoot, "重做", 64f, () => _viewModel?.Redo());
            _topCameraModePill = CreateTopPillButton("CameraPill", _topBarRoot, "全景视角", 94f, () => _viewModel?.ToggleOverviewCameraMode());
            AddVerticalDivider(_topBarRoot);
            _topCancelPill = CreateTopPillButton("CancelPill", _topBarRoot, _theme.Localize(_theme.cancelButtonText), 72f, () => _viewModel?.CancelAndClose());
            _topCommitPill = CreateTopPillButton("CommitPill", _topBarRoot, _theme.Localize(_theme.commitButtonText), 108f, () => _viewModel?.CommitAndClose(), isPrimary: true);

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

            // Dock Header Strip: Category Tabs (left) + Selected Slot Caption & Q/E Steppers + Toast (right)
            var headerGo = new GameObject("DockHeader", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            headerGo.transform.SetParent(_bottomDockRoot, false);
            headerGo.GetComponent<LayoutElement>().preferredHeight = 34f;
            var hhlg = headerGo.GetComponent<HorizontalLayoutGroup>();
            hhlg.spacing = 14f;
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

            _dockToastLabel = CreateLabel("DockToast", (RectTransform)headerGo.transform, string.Empty, 13f, _theme.warningAccent, FontStyles.Normal);
            _dockToastLabel.alignment = TextAlignmentOptions.MidlineRight;
            _dockToastLabel.overflowMode = TextOverflowModes.Overflow;
            _dockToastLabel.gameObject.AddComponent<LayoutElement>().preferredWidth = 220f;

            _dockSlotCaption = CreateLabel("SlotCaption", (RectTransform)headerGo.transform, "位置：主甲板左展位", 14f, _theme.inkFocused, FontStyles.Bold);
            _dockSlotCaption.alignment = TextAlignmentOptions.MidlineRight;
            _dockSlotCaption.overflowMode = TextOverflowModes.Overflow;
            _dockSlotCaption.gameObject.AddComponent<LayoutElement>().preferredWidth = 230f;

            _dockPrevSlotBtn = CreateCompactStepButton("DockPrevSlot", (RectTransform)headerGo.transform, "< Q", () => _viewModel?.SelectPreviousSlot(), width: 46f, height: 26f);
            _dockNextSlotBtn = CreateCompactStepButton("DockNextSlot", (RectTransform)headerGo.transform, "E >", () => _viewModel?.SelectNextSlot(), width: 46f, height: 26f);

            // Subtle divider between header strip & card carousel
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

            // Clean friendly empty-state overlay (e.g. when selecting a dedicated festival scenic spot)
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
            _worldContextBarRoot.sizeDelta = new Vector2(360f, 68f);

            var bg = barGo.GetComponent<Image>();
            bg.color = new Color(_theme.cardBackground.r, _theme.cardBackground.g, _theme.cardBackground.b, 0.94f);
            bg.raycastTarget = true;

            AddAccentEdge(_worldContextBarRoot, top: true, height: 2f, _theme.accent);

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

            _ctxTitleLabel = CreateLabel("CtxTitle", _worldContextBarRoot, string.Empty, 13f, _theme.inkFocused, FontStyles.Bold);
            _ctxTitleLabel.alignment = TextAlignmentOptions.Center;
            _ctxTitleLabel.overflowMode = TextOverflowModes.Overflow;
            SetPreferredHeight(_ctxTitleLabel.gameObject, 20f);

            _ctxSuspendNoteRoot = new GameObject("CtxSuspendNote", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            _ctxSuspendNoteRoot.transform.SetParent(_worldContextBarRoot, false);
            _ctxSuspendNoteRoot.GetComponent<LayoutElement>().preferredHeight = 22f;
            _ctxSuspendNoteRoot.GetComponent<Image>().color = _theme.warningWashColor;
            _ctxSuspendNoteLabel = CreateLabel("SuspendText", (RectTransform)_ctxSuspendNoteRoot.transform, string.Empty, 12f, _theme.warningAccent, FontStyles.Normal);
            _ctxSuspendNoteLabel.alignment = TextAlignmentOptions.Center;
            Stretch(_ctxSuspendNoteLabel.rectTransform, left: 6f, right: 6f);
            _ctxSuspendNoteRoot.SetActive(false);

            var btnRow = new GameObject("CtxButtons", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            btnRow.transform.SetParent(_worldContextBarRoot, false);
            btnRow.GetComponent<LayoutElement>().preferredHeight = 32f;
            var hlg = btnRow.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = true;

            _ctxFlipPill = CreateTopPillButton("CtxFlip", (RectTransform)btnRow.transform, "翻转", 74f, () => _viewModel?.FlipSelected());
            _ctxVariantPill = CreateTopPillButton("CtxVariant", (RectTransform)btnRow.transform, "配色", 116f, () => _viewModel?.CycleVariantSelected());
            _ctxRemovePill = CreateTopPillButton("CtxRemove", (RectTransform)btnRow.transform, "收起", 74f, () => _viewModel?.RemoveSelected(), isPrimary: false, isWarning: false);

            _staticTopPills.Add(_ctxFlipPill);
            _staticTopPills.Add(_ctxVariantPill);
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
            _visitorTitleLabel.gameObject.AddComponent<LayoutElement>().preferredWidth = 258f;

            _visitorFestivalChip = new GameObject("VisitorFestChip", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            _visitorFestivalChip.transform.SetParent(_visitorBannerRoot, false);
            _visitorFestivalChip.GetComponent<LayoutElement>().preferredWidth = 112f;
            _visitorFestivalChip.GetComponent<Image>().color = _theme.warningWashColor;
            _visitorFestivalLabel = CreateLabel("FestLabel", (RectTransform)_visitorFestivalChip.transform, "圣诞节装扮", 13f, _theme.warningAccent, FontStyles.Bold);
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

            // In RemoteReadOnly visitor mode, hide ALL editor chrome and leave 96%+ of the room completely open!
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
                string festName = HubDecorationEditorViewModel.TranslateFestivalLabel(state.ActiveFestivalId);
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
            _topCameraModePill.Label.text = state.IsOverviewCameraMode ? "聚焦位置" : "全景视角";
            _topCameraModePill.IsActive = state.IsOverviewCameraMode;
            SetPillInteractable(_topCameraModePill, true);
            SetPillInteractable(_topCancelPill, true);
            SetPillInteractable(_topCommitPill, state.CanCommit);

            // 2. Bottom Visual Dock Header & Cards
            RebuildCategories(_dockCategoryRow, state);
            if (state.HasSelectedSlot)
            {
                string slotLabel = string.IsNullOrEmpty(state.SelectedSlot.DisplayName) ? state.SelectedSlot.SlotId : state.SelectedSlot.DisplayName;
                _dockSlotCaption.text = state.SelectedSlot.IsDedicatedFestivalSlot
                    ? $"景位：{slotLabel}"
                    : $"当前：{slotLabel}";
            }
            else
            {
                _dockSlotCaption.text = "点击场景中任意光点选择位置";
            }
            _dockToastLabel.text = state.ToastMessage;

            RebuildCatalogCards(state);

            // 3. World-Space Slot Pins
            RebuildWorldSlotPins(state);

            // 4. Floating Contextual Action Bar above selected placed prop
            RenderWorldContextBar(state);

            // 5. Immediately position all world-projected elements so even single-frame headless captures align!
            UpdateWorldProjectedWidgets();
        }

        private void RebuildPresetPills(HubEditorViewState state)
        {
            for (int i = 0; i < _presetPills.Count; i++) _presetPills[i]?.Relay?.ClearCallbacks();
            _presetPills.Clear();
            for (int i = _presetPillRow.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_presetPillRow.GetChild(i).gameObject);

            bool hasPresets = state.Presets != null && state.Presets.Count > 0;
            _presetPillRow.gameObject.SetActive(hasPresets);
            if (!hasPresets) return;

            for (int i = 0; i < state.Presets.Count; i++)
            {
                var preset = state.Presets[i];
                string presetId = preset.PresetId;
                float w = Mathf.Max(68f, preset.DisplayName.Length * 15f + 22f);
                var pill = CreateTopPillButton($"Preset_{i}", _presetPillRow, preset.DisplayName, w, () => _viewModel?.SelectPreset(presetId));
                pill.IsActive = preset.IsActive;
                SetPillInteractable(pill, !state.IsReadOnly);
                _presetPills.Add(pill);
            }
        }

        private void RebuildCatalogCards(HubEditorViewState state)
        {
            for (int i = 0; i < _catalogCards.Count; i++) _catalogCards[i]?.Relay?.ClearCallbacks();
            _catalogCards.Clear();
            for (int i = _cardContentRoot.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_cardContentRoot.GetChild(i).gameObject);

            bool isDedicatedFest = state.HasSelectedSlot && state.SelectedSlot.IsDedicatedFestivalSlot;
            if (isDedicatedFest)
            {
                _dockEmptyStateRoot.SetActive(true);
                _dockEmptyStateLabel.text = "当前为节日专属景位 · 可点击顶部「节日装扮」开关切换，或点击场景其他光点布置个人装饰";
                return;
            }

            if (state.VisibleItems.Count == 0)
            {
                _dockEmptyStateRoot.SetActive(true);
                _dockEmptyStateLabel.text = "当前分类暂无适用于此位置的装饰 · 请切换分类或点击场景中其他光点";
                return;
            }

            _dockEmptyStateRoot.SetActive(false);

            for (int i = 0; i < state.VisibleItems.Count; i++)
            {
                var item = state.VisibleItems[i];
                var card = CreateCatalogCardWidget(item, i);
                _catalogCards.Add(card);
            }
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
            btn.onClick.AddListener(() => _viewModel?.PlaceInSelectedSlot(decoId));

            // Top accent highlight rule (glows when equipped or hovered)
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

            // Soft full-card border outline tint
            var glowGo = new GameObject("InnerShade", typeof(RectTransform), typeof(Image));
            glowGo.transform.SetParent(rt, false);
            Stretch((RectTransform)glowGo.transform, left: 1f, right: 1f, top: 2f, bottom: 1f);
            var borderGlow = glowGo.GetComponent<Image>();
            borderGlow.color = new Color(1f, 1f, 1f, 0.03f);
            borderGlow.raycastTarget = false;

            // Visual Thumbnail stage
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

            // Top-right stock / equipped badge
            string badgeText = item.IsEquippedInSelectedSlot
                ? "已摆"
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

            // Optional top-left seasonal badge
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

            // Bottom centered title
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
                IsInteractable = item.CanPlace
            };

            var relay = cardGo.AddComponent<HoverRelay>();
            relay.OnHoverChanged = h =>
            {
                widget.IsHovered = h;
                ApplyCardVisual(widget);
                if (h && widget.IsInteractable) _viewModel?.HoverDecoration(decoId);
                else if (!h) _viewModel?.ClearHoverDecoration();
            };
            widget.Relay = relay;

            ApplyCardVisual(widget);
            return widget;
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
            for (int i = 0; i < _worldPinWidgets.Count; i++) _worldPinWidgets[i]?.Relay?.ClearCallbacks();
            _worldPinWidgets.Clear();
            if (_worldPinsLayer == null) return;
            for (int i = _worldPinsLayer.childCount - 1; i >= 0; i--)
                DestroyUnityObject(_worldPinsLayer.GetChild(i).gameObject);

            if (state.AllSlots == null || state.AllSlots.Count == 0)
                return;

            for (int i = 0; i < state.AllSlots.Count; i++)
            {
                var slot = state.AllSlots[i];
                bool isSelected = state.HasSelectedSlot &&
                                  string.Equals(state.SelectedSlot.SlotId, slot.SlotId, StringComparison.OrdinalIgnoreCase);

                var pinGo = new GameObject($"SlotPin_{slot.SlotId}", typeof(RectTransform), typeof(Button));
                pinGo.transform.SetParent(_worldPinsLayer, false);
                var rt = (RectTransform)pinGo.transform;
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                float pinSize = isSelected ? 42f : (slot.IsDedicatedFestivalSlot ? 38f : 32f);
                rt.sizeDelta = new Vector2(pinSize, pinSize);

                string targetSlotId = slot.SlotId;
                var btn = pinGo.GetComponent<Button>();
                btn.transition = Selectable.Transition.None;
                btn.onClick.AddListener(() => _viewModel?.SelectSlotById(targetSlotId));

                // Core frosted obsidian circle
                var coreGo = new GameObject("Core", typeof(RectTransform), typeof(Image));
                coreGo.transform.SetParent(rt, false);
                Stretch((RectTransform)coreGo.transform, left: 4f, right: 4f, top: 4f, bottom: 4f);
                var coreImg = coreGo.GetComponent<Image>();
                coreImg.sprite = _pinCircleSprite;
                coreImg.color = isSelected
                    ? _theme.accent
                    : (slot.IsDedicatedFestivalSlot
                        ? new Color(0.18f, 0.12f, 0.05f, 0.88f)
                        : new Color(0.055f, 0.065f, 0.095f, 0.82f));
                btn.targetGraphic = coreImg;

                // Crisp glowing outer ring
                var ringGo = new GameObject("OuterRing", typeof(RectTransform), typeof(Image));
                ringGo.transform.SetParent(rt, false);
                Stretch((RectTransform)ringGo.transform);
                var ringImg = ringGo.GetComponent<Image>();
                ringImg.sprite = _pinRingSprite;
                ringImg.color = isSelected
                    ? _theme.inkFocused
                    : (slot.IsDedicatedFestivalSlot
                        ? _theme.warningAccent
                        : (slot.HasAnyOccupant ? _theme.accent : new Color(1f, 1f, 1f, 0.55f)));
                ringImg.raycastTarget = false;

                // Center indicator (font-safe: ASCII '+' for empty, crisp inner circle dot for occupied, rotated diamond for festival scenic)
                TMP_Text glyphLbl = null;
                if (slot.IsDedicatedFestivalSlot)
                {
                    var diaGo = new GameObject("FestivalDiamond", typeof(RectTransform), typeof(Image));
                    diaGo.transform.SetParent(rt, false);
                    var dRt = (RectTransform)diaGo.transform;
                    dRt.anchorMin = new Vector2(0.5f, 0.5f);
                    dRt.anchorMax = new Vector2(0.5f, 0.5f);
                    dRt.sizeDelta = new Vector2(11f, 11f);
                    dRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
                    var dImg = diaGo.GetComponent<Image>();
                    dImg.color = isSelected ? _theme.inkFocused : _theme.warningAccent;
                    dImg.raycastTarget = false;
                }
                else if (slot.HasAnyOccupant)
                {
                    var dotGo = new GameObject("OccupiedDot", typeof(RectTransform), typeof(Image));
                    dotGo.transform.SetParent(rt, false);
                    var dRt = (RectTransform)dotGo.transform;
                    dRt.anchorMin = new Vector2(0.5f, 0.5f);
                    dRt.anchorMax = new Vector2(0.5f, 0.5f);
                    dRt.sizeDelta = new Vector2(10f, 10f);
                    var dImg = dotGo.GetComponent<Image>();
                    dImg.sprite = _pinCircleSprite;
                    dImg.color = _theme.inkFocused;
                    dImg.raycastTarget = false;
                }
                else
                {
                    glyphLbl = CreateLabel("Glyph", rt, "+", isSelected ? 20f : 17f, _theme.inkFocused, FontStyles.Bold);
                    glyphLbl.alignment = TextAlignmentOptions.Center;
                    Stretch(glyphLbl.rectTransform);
                }

                // Floating concise slot name tag (visible on selected pin, hovered pin, or active festival scenic pin)
                var tagGo = new GameObject("NameTag", typeof(RectTransform), typeof(Image));
                tagGo.transform.SetParent(rt, false);
                var tagRt = (RectTransform)tagGo.transform;
                tagRt.anchorMin = new Vector2(0.5f, 0f);
                tagRt.anchorMax = new Vector2(0.5f, 0f);
                tagRt.pivot = new Vector2(0.5f, 1f);
                tagRt.anchoredPosition = new Vector2(0f, -4f);
                string tagText = string.IsNullOrEmpty(slot.DisplayName) ? slot.SlotId : slot.DisplayName;
                tagRt.sizeDelta = new Vector2(Mathf.Max(92f, tagText.Length * 13.5f + 18f), 22f);
                var tagBg = tagGo.GetComponent<Image>();
                tagBg.color = new Color(0.045f, 0.052f, 0.075f, 0.88f);
                tagBg.raycastTarget = false;

                var tagLbl = CreateLabel("TagText", tagRt, tagText, 12f,
                    slot.IsDedicatedFestivalSlot ? _theme.warningAccent : _theme.inkFocused,
                    FontStyles.Normal);
                tagLbl.alignment = TextAlignmentOptions.Center;
                Stretch(tagLbl.rectTransform, left: 4f, right: 4f);

                bool showTag = isSelected || (slot.IsDedicatedFestivalSlot && !string.IsNullOrEmpty(slot.FestivalOccupantId));
                tagGo.SetActive(showTag);

                var widget = new WorldSlotPinWidget
                {
                    SlotId = slot.SlotId,
                    IsSelected = isSelected,
                    IsDedicatedFestival = slot.IsDedicatedFestivalSlot,
                    IsOccupied = slot.HasAnyOccupant,
                    Root = rt,
                    Button = btn,
                    OuterRing = ringImg,
                    CoreCircle = coreImg,
                    GlyphLabel = glyphLbl,
                    NameTagRoot = tagGo,
                    NameTagLabel = tagLbl
                };

                var relay = pinGo.AddComponent<HoverRelay>();
                relay.OnHoverChanged = h =>
                {
                    widget.IsHovered = h;
                    if (widget.NameTagRoot != null)
                        widget.NameTagRoot.SetActive(widget.IsSelected || widget.IsHovered || (widget.IsDedicatedFestival && widget.IsOccupied));
                };
                widget.Relay = relay;

                _worldPinWidgets.Add(widget);
            }
        }

        private void RenderWorldContextBar(HubEditorViewState state)
        {
            if (_worldContextBarRoot == null) return;

            bool show = !state.IsReadOnly &&
                        !state.IsOverviewCameraMode &&
                        state.HasSelectedSlot &&
                        state.SelectedSlot.Occupant != null;
            _worldContextBarRoot.gameObject.SetActive(show);
            if (!show) return;

            var slot = state.SelectedSlot;
            var occ = slot.Occupant;
            string itemName = ResolveDisplayName(state, occ.DecorationId);
            _ctxTitleLabel.text = occ.LocalPose.FlipX ? $"{itemName} · 已翻转" : itemName;

            bool suspended = slot.IsSuspendedByFestival;
            _ctxSuspendNoteRoot.SetActive(suspended);
            if (suspended)
            {
                string fest = HubDecorationEditorViewModel.TranslateFestivalLabel(slot.BlockingFestivalId);
                _ctxSuspendNoteLabel.text = $"{(string.IsNullOrEmpty(fest) ? "节日" : fest)}景物暂代此位 · 个人件完好保留";
            }

            string variantLabel = string.IsNullOrEmpty(occ.VariantId)
                ? "配色"
                : $"配色 · {HubDecorationEditorViewModel.TranslateVariantLabel(occ.VariantId)}";
            _ctxVariantPill.Label.text = variantLabel;

            SetPillInteractable(_ctxFlipPill, state.CanFlip);
            SetPillInteractable(_ctxVariantPill, state.CanCycleVariant);
            SetPillInteractable(_ctxRemovePill, state.CanRemove);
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
            float canvasAspect = canvasRect.width / Mathf.Max(1f, canvasRect.height);
            float minPinY = -halfH + _theme.bottomDockHeight + 28f;
            float maxPinY = halfH - _theme.topBarHeight - 30f;

            Matrix4x4 worldToCam = worldCam.worldToCameraMatrix;
            bool isOrtho = worldCam.orthographic;
            float orthoHalfH = worldCam.orthographicSize;
            float tanHalfFov = Mathf.Tan(worldCam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float nearClip = Mathf.Max(0.05f, worldCam.nearClipPlane);

            Vector2 selectedPinCanvasPos = Vector2.zero;
            bool selectedPinVisible = false;

            for (int i = 0; i < _worldPinWidgets.Count; i++)
            {
                var pin = _worldPinWidgets[i];
                if (pin == null || pin.Root == null) continue;

                if (!_roomBinding.TryResolveTargetAnchor(HubPlacementKind.Slot, pin.SlotId, out Transform parent, out Vector3 offset) || parent == null)
                {
                    pin.Root.gameObject.SetActive(false);
                    continue;
                }

                float pinHeightOffset = pin.IsDedicatedFestival
                    ? 2.20f
                    : (offset.y > 2.2f ? 0.15f : 1.05f);
                Vector3 worldPos = parent.TransformPoint(offset) + new Vector3(0f, pinHeightOffset, 0f);
                Vector3 viewPos = worldToCam.MultiplyPoint3x4(worldPos);
                float depth = -viewPos.z;
                if (depth <= nearClip)
                {
                    pin.Root.gameObject.SetActive(false);
                    continue;
                }

                float frustumHalfH = isOrtho ? orthoHalfH : (depth * tanHalfFov);
                float frustumHalfW = frustumHalfH * canvasAspect;
                if (frustumHalfH <= 1e-4f || frustumHalfW <= 1e-4f)
                {
                    pin.Root.gameObject.SetActive(false);
                    continue;
                }

                float ndcX = viewPos.x / frustumHalfW;
                float ndcY = viewPos.y / frustumHalfH;
                bool inView = ndcX >= -0.96f && ndcX <= 0.96f && ndcY >= -0.96f && ndcY <= 0.96f;
                pin.Root.gameObject.SetActive(inView);
                if (!inView) continue;

                float lx = ndcX * halfW;
                float ly = Mathf.Clamp(ndcY * halfH, minPinY, maxPinY);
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
                    ? Mathf.Clamp(selectedPinCanvasPos.x, -halfW + 220f, halfW - 220f)
                    : 0f;
                float barY = selectedPinVisible
                    ? Mathf.Clamp(selectedPinCanvasPos.y + 92f, -halfH + _theme.bottomDockHeight + 44f, halfH - _theme.topBarHeight - 96f)
                    : (-halfH + _theme.bottomDockHeight + 44f);
                _worldContextBarRoot.anchoredPosition = new Vector2(barX, barY);
            }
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
            le.preferredWidth = preferredWidth;
            le.minHeight = 30f;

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

            var label = CreateLabel("Label", (RectTransform)go.transform, text, 14f, _theme.inkFocused, isPrimary ? FontStyles.Bold : FontStyles.Normal);
            label.alignment = TextAlignmentOptions.Center;
            label.overflowMode = TextOverflowModes.Overflow;
            Stretch(label.rectTransform, left: 6f, right: 6f);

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

        private void AddVerticalDivider(RectTransform parent)
        {
            var go = new GameObject("VDivider", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().preferredWidth = 1f;
            var img = go.GetComponent<Image>();
            img.color = _theme.hairlineColor;
            img.raycastTarget = false;
        }
    }
}
