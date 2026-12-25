using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    public enum DataToolkitResponsiveTier
    {
        Wide = 0,
        Medium = 1,
        Narrow = 2
    }

    /// <summary>
    /// Single unified Precision Studio UI Toolkit view for ZeroEngine Data Manager 3.0.
    /// Hosted identically inside both <see cref="DataToolkitWindow"/> and <see cref="DataToolkitWorkspacePanel"/>.
    /// </summary>
    internal sealed class DataToolkitWorkspaceView : VisualElement, IDisposable
    {
        public const float WideBreakpointWidth = 700f;
        public const float MediumBreakpointWidth = 520f;
        public const float MinTypeColumnWidth = 148f;
        public const float MaxTypeColumnWidth = 420f;
        public const float MinAssetColumnWidth = 180f;
        public const float MaxAssetColumnWidth = 480f;
        public const float MinInspectorPaneWidth = 320f;
        private const float SplitterElementWidth = 5f;
        private const float DefaultTypeColumnWidth = 216f;
        private const float DefaultAssetColumnWidth = 264f;
        private const float CompactAssetRowHeight = 28f;
        private const float CozyAssetRowHeight = 42f;

        private readonly DataToolkitWorkspaceSession session;
        private readonly bool isEmbedded;
        private readonly EditorWorkspacePanelContext workspaceContext;
        private readonly Action onPopOutStandalone;

        private readonly List<DataToolkitTypeEntry> visibleTypes = new();
        private readonly List<DataToolkitAssetEntry> visibleAssets = new();
        private readonly List<DataToolkitGlobalSearchResult> paletteResults = new();

        private Button railToggleButton;
        private ZeIcon railToggleIcon;
        private Label topTitleLabel;
        private Label topSummaryBadge;
        private VisualElement topCommandsSlot;
        private Button overflowCommandsButton;
        private Button topDiagnosticsButton;
        private IMGUIContainer legacyStripContainer;

        private VisualElement mediumTypeBar;
        private Button mediumTypePickerButton;
        private Label mediumTypePickerLabel;
        private Label mediumTypePickerCount;
        private Button mediumExpandRailButton;
        private Button mediumFavoritesChip;
        private Button mediumRecentChip;
        private VisualElement narrowBreadcrumbBar;
        private Button narrowTypesTab;
        private Button narrowAssetsTab;
        private Button narrowInspectorTab;

        private VisualElement bodyRow;
        private VisualElement typeRailPane;
        private VisualElement quickViewsHost;
        private Button quickFavoritesButton;
        private Label quickFavoritesCount;
        private Button quickRecentButton;
        private Label quickRecentCount;
        private ZeSearchBar typeSearchBar;
        private ListView typeListView;
        private Label typeEmptyLabel;

        private VisualElement typeSplitter;
        private VisualElement assetPane;
        private Label assetPaneTitle;
        private Label assetPaneCount;
        private Button densityToggleButton;
        private ZeSearchBar assetSearchBar;
        private ListView assetListView;
        private Label assetEmptyLabel;

        private VisualElement assetSplitter;
        private VisualElement inspectorPane;
        private VisualElement inspectorHeader;
        private Button backButton;
        private Button forwardButton;
        private Label inspectorCrumbLabel;
        private Label inspectorNameLabel;
        private Label inspectorModeBadge;
        private VisualElement inspectorExtraCommandsSlot;
        private Button inspectorStarButton;
        private ZeIcon inspectorStarIcon;
        private Button inspectorPingButton;
        private Button inspectorCopyPathButton;
        private DataToolkitInspectorHost inspectorHost;

        private VisualElement diagnosticsDrawer;
        private DataToolkitDiagnosticsView diagnosticsView;

        private Label footerStatusLabel;
        private Button footerDiagnosticsButton;
        private Button footerPopOutButton;

        private VisualElement paletteBackdrop;
        private ZeSearchBar paletteSearchBar;
        private ListView paletteListView;
        private Label paletteCountLabel;
        private int paletteSelectedIndex;
        private bool paletteSelectionLostOnCurrentQuery;
        private int paletteSearchGeneration;
        private string lastExecutedPaletteQuery = string.Empty;
        private bool paletteQueryDirty;
        private bool isPaletteOpen;

        private DataToolkitResponsiveTier responsiveTier = DataToolkitResponsiveTier.Wide;
        private int narrowStep; // 0 = Types, 1 = Assets, 2 = Inspector
        private float currentWorkspaceWidth = 1120f;
        private float? lockedWidth;
        private string toastText = string.Empty;
        private double toastExpiresAt;
        private IVisualElementScheduledItem toastClearSchedule;
        private IVisualElementScheduledItem paletteDebounceSchedule;
        private IVisualElementScheduledItem diagnosticsRefreshSchedule;
        private readonly HashSet<Type> pendingDiagnosticsTypes = new();
        private bool pendingDiagnosticsFullRefresh;
        private bool diagnosticsRefreshQueued;

        private bool isDraggingTypeSplitter;
        private bool isDraggingAssetSplitter;
        private float splitterDragStartX;
        private float splitterDragStartWidth;
        private bool suppressScrollCallbacks;
        private bool disposed;

        public DataToolkitWorkspaceView(
            DataToolkitWorkspaceSession session,
            bool isEmbedded,
            EditorWorkspacePanelContext workspaceContext = null,
            Action onPopOutStandalone = null)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            this.isEmbedded = isEmbedded;
            this.workspaceContext = workspaceContext;
            this.onPopOutStandalone = onPopOutStandalone;

            DataToolkitUiResources.AttachStyles(this);
            AddToClassList("ze-dt-root");
            focusable = true;

            BuildTopBar();
            BuildLegacyStrip();
            BuildResponsiveBars();
            BuildMultiPaneBody();
            BuildDiagnosticsDrawer();
            BuildFooter();
            BuildCommandPaletteOverlay();

            RegisterCallback<GeometryChangedEvent>(OnWorkspaceGeometryChanged);
            RegisterCallback<KeyDownEvent>(OnWorkspaceKeyDown, TrickleDown.TrickleDown);

            SubscribeSession();
            SyncAllFromSession(rebuildCommands: true);
        }

        public DataToolkitResponsiveTier ResponsiveTier => responsiveTier;
        public bool IsPaletteOpen => isPaletteOpen;
        internal bool IsDiagnosticsRefreshQueued => diagnosticsRefreshQueued;
        internal DataToolkitDiagnosticsView DiagnosticsView => diagnosticsView;
        internal DataToolkitInspectorHost InspectorHost => inspectorHost;
        internal ListView TypeListView => typeListView;
        internal ListView AssetListView => assetListView;
        internal ZeSearchBar PaletteSearchBar => paletteSearchBar;
        internal IReadOnlyList<DataToolkitGlobalSearchResult> PaletteResults => paletteResults;
        internal int PaletteSelectedIndex => paletteSelectedIndex;

        internal static void ComputeClampedPaneWidths(
            float workspaceWidth,
            DataToolkitResponsiveTier tier,
            bool leftRailCollapsed,
            float preferredTypeWidth,
            float preferredAssetWidth,
            out float resolvedTypeWidth,
            out float resolvedAssetWidth)
        {
            resolvedTypeWidth = Mathf.Clamp(preferredTypeWidth, MinTypeColumnWidth, MaxTypeColumnWidth);
            resolvedAssetWidth = Mathf.Clamp(preferredAssetWidth, MinAssetColumnWidth, MaxAssetColumnWidth);

            if (tier == DataToolkitResponsiveTier.Narrow || float.IsNaN(workspaceWidth) || workspaceWidth <= 0f)
                return;

            if (tier == DataToolkitResponsiveTier.Medium || leftRailCollapsed)
            {
                float maxAsset = Mathf.Max(
                    MinAssetColumnWidth,
                    workspaceWidth - SplitterElementWidth - MinInspectorPaneWidth);
                resolvedAssetWidth = Mathf.Clamp(resolvedAssetWidth, MinAssetColumnWidth, Mathf.Min(MaxAssetColumnWidth, maxAsset));
                return;
            }

            // Wide 3-pane: jointly clamp Type + Asset rails so Inspector always retains >= MinInspectorPaneWidth.
            float availableForSidebars = Mathf.Max(
                MinTypeColumnWidth + MinAssetColumnWidth,
                workspaceWidth - SplitterElementWidth * 2f - MinInspectorPaneWidth);

            if (resolvedTypeWidth + resolvedAssetWidth > availableForSidebars)
            {
                float excess = resolvedTypeWidth + resolvedAssetWidth - availableForSidebars;
                float typeSlack = Mathf.Max(0f, resolvedTypeWidth - MinTypeColumnWidth);
                float assetSlack = Mathf.Max(0f, resolvedAssetWidth - MinAssetColumnWidth);
                float totalSlack = typeSlack + assetSlack;
                if (totalSlack > 0.001f)
                {
                    float reduceType = Mathf.Min(typeSlack, excess * (typeSlack / totalSlack));
                    float reduceAsset = Mathf.Min(assetSlack, excess - reduceType);
                    resolvedTypeWidth -= reduceType;
                    resolvedAssetWidth -= reduceAsset;

                    float remaining = (resolvedTypeWidth + resolvedAssetWidth) - availableForSidebars;
                    if (remaining > 0.01f)
                    {
                        float extraType = Mathf.Min(Mathf.Max(0f, resolvedTypeWidth - MinTypeColumnWidth), remaining);
                        resolvedTypeWidth -= extraType;
                        remaining -= extraType;
                        if (remaining > 0.01f)
                            resolvedAssetWidth = Mathf.Max(MinAssetColumnWidth, resolvedAssetWidth - remaining);
                    }
                }
                else
                {
                    resolvedTypeWidth = MinTypeColumnWidth;
                    resolvedAssetWidth = MinAssetColumnWidth;
                }
            }
        }

        public void SetThemeOverride(bool? isDark)
        {
            ZeTheme.SetThemeOverride(this, isDark);
        }

        public void ApplyWorkspaceWidth(float width, bool lockWidth = false)
        {
            if (lockWidth)
                lockedWidth = width;
            if (float.IsNaN(width) || width <= 0f)
                return;

            currentWorkspaceWidth = width;
            DataToolkitResponsiveTier nextTier = width >= WideBreakpointWidth
                ? DataToolkitResponsiveTier.Wide
                : width >= MediumBreakpointWidth
                    ? DataToolkitResponsiveTier.Medium
                    : DataToolkitResponsiveTier.Narrow;

            if (responsiveTier != nextTier)
            {
                responsiveTier = nextTier;
                if (nextTier == DataToolkitResponsiveTier.Narrow)
                {
                    narrowStep = session.SelectedAsset != null ? 2 : (session.SelectedType != null ? 1 : 0);
                }
            }

            UpdateLayoutVisibility();
        }

        public void OpenCommandPalette()
        {
            if (disposed)
                return;
            isPaletteOpen = true;
            paletteQueryDirty = false;
            lastExecutedPaletteQuery = string.Empty;
            paletteBackdrop.style.display = DisplayStyle.Flex;
            paletteSearchBar.SetValueWithoutNotify(string.Empty);
            paletteSelectionLostOnCurrentQuery = false;
            RefreshPaletteResults(string.Empty);
            paletteSearchBar.FocusInput();
        }

        public void CloseCommandPalette()
        {
            if (!isPaletteOpen)
                return;
            isPaletteOpen = false;
            paletteQueryDirty = false;
            paletteSelectionLostOnCurrentQuery = false;
            paletteDebounceSchedule?.Pause();
            paletteBackdrop.style.display = DisplayStyle.None;
        }

        internal void FlushPendingPaletteQueryIfNeeded()
        {
            string currentQuery = paletteSearchBar?.Value ?? string.Empty;
            if (paletteQueryDirty || !string.Equals(currentQuery, lastExecutedPaletteQuery, StringComparison.Ordinal))
                RefreshPaletteResults(currentQuery);
        }

        internal void ConfirmPaletteSelectionForTests()
        {
            if (!isPaletteOpen)
                return;
            FlushPendingPaletteQueryIfNeeded();
            if (paletteSelectedIndex >= 0 && paletteSelectedIndex < paletteResults.Count)
                ActivatePaletteIndex(paletteSelectedIndex);
        }

        public void ShowToast(string message)
        {
            if (disposed || string.IsNullOrEmpty(message))
                return;

            toastText = message;
            toastExpiresAt = EditorApplication.timeSinceStartup + 2.8;
            UpdateFooterStatus();
            toastClearSchedule?.Pause();
            toastClearSchedule = schedule.Execute(() =>
            {
                toastText = string.Empty;
                UpdateFooterStatus();
            }).StartingIn(2900);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            UnsubscribeSession();
            if (inspectorHost != null)
                inspectorHost.TargetCommitted -= OnInspectorHostTargetCommitted;
            toastClearSchedule?.Pause();
            paletteDebounceSchedule?.Pause();
            CancelPendingDiagnosticsRefresh();
            inspectorHost?.Dispose();
        }

        private void BuildTopBar()
        {
            var bar = new VisualElement();
            bar.AddToClassList("ze-dt-topbar");

            var left = new VisualElement();
            left.AddToClassList("ze-dt-topbar__left");

            railToggleIcon = new ZeIcon(ZeIconType.SidebarCollapse, 14f);
            railToggleButton = new Button(() => session.SetLeftRailCollapsed(!session.LeftRailCollapsed))
            {
                tooltip = "折叠/展开左侧类型栏（为宽检查器提供更大编辑空间）"
            };
            railToggleButton.AddToClassList("ze-dt-icon-btn");
            railToggleButton.style.marginLeft = 0;
            railToggleButton.style.marginRight = 6;
            railToggleButton.Add(railToggleIcon);
            left.Add(railToggleButton);

            if (!isEmbedded)
            {
                var iconWrap = new VisualElement();
                iconWrap.AddToClassList("ze-dt-topbar__icon");
                iconWrap.Add(new ZeIcon(ZeIconType.Database, 14f));
                left.Add(iconWrap);

                topTitleLabel = new Label { enableRichText = false };
                topTitleLabel.AddToClassList("ze-dt-topbar__title");
                left.Add(topTitleLabel);
            }

            topSummaryBadge = ZeTheme.CreateBadge(string.Empty, ZeTone.Accent);
            topSummaryBadge.AddToClassList("ze-dt-topbar__summary");
            left.Add(topSummaryBadge);
            bar.Add(left);

            var right = new VisualElement();
            right.AddToClassList("ze-dt-topbar__right");

            var paletteTrigger = new Button(OpenCommandPalette)
            {
                tooltip = "跨类型全局搜索数据类型与资产 (Ctrl+K)"
            };
            paletteTrigger.AddToClassList("ze-dt-cmd-trigger");
            paletteTrigger.Add(new ZeIcon(ZeIconType.Search, 12f));
            var triggerText = new Label("全局搜索") { enableRichText = false };
            triggerText.AddToClassList("ze-dt-cmd-trigger__text");
            paletteTrigger.Add(triggerText);
            var triggerKbd = new Label("Ctrl+K") { enableRichText = false };
            triggerKbd.AddToClassList("ze-dt-cmd-trigger__kbd");
            paletteTrigger.Add(triggerKbd);
            right.Add(paletteTrigger);

            topCommandsSlot = new VisualElement();
            topCommandsSlot.AddToClassList("ze-dt-commands-slot");
            right.Add(topCommandsSlot);

            overflowCommandsButton = new Button(ShowOverflowCommandsMenu)
            {
                text = "⋯",
                tooltip = "更多项目命令",
                enableRichText = false
            };
            overflowCommandsButton.AddToClassList("ze-dt-icon-btn");
            overflowCommandsButton.style.display = DisplayStyle.None;
            right.Add(overflowCommandsButton);

            var refreshBtn = new Button(() => session.RefreshCaches())
            {
                tooltip = "刷新数据类型与资产索引"
            };
            refreshBtn.AddToClassList("ze-dt-icon-btn");
            refreshBtn.Add(new ZeIcon(ZeIconType.Refresh, 13f));
            right.Add(refreshBtn);

            topDiagnosticsButton = new Button(() => session.SetDiagnosticsDrawerOpen(!session.DiagnosticsDrawerOpen))
            {
                tooltip = "展开/收起检查器覆盖率诊断抽屉"
            };
            topDiagnosticsButton.AddToClassList("ze-dt-icon-btn");
            topDiagnosticsButton.Add(new ZeIcon(ZeIconType.Activity, 13f));
            right.Add(topDiagnosticsButton);

            if (isEmbedded && onPopOutStandalone != null)
            {
                var popBtn = new Button(() => onPopOutStandalone.Invoke())
                {
                    tooltip = "弹出为独立可停靠 Data Manager 窗口"
                };
                popBtn.AddToClassList("ze-dt-icon-btn");
                popBtn.Add(new ZeIcon(ZeIconType.ExternalLink, 13f));
                right.Add(popBtn);
            }

            bar.Add(right);
            Add(bar);
        }

        private void BuildLegacyStrip()
        {
            legacyStripContainer = new IMGUIContainer(OnLegacyStripImGui);
            legacyStripContainer.AddToClassList("ze-dt-legacy-strip");
            legacyStripContainer.style.display = DisplayStyle.None;
            Add(legacyStripContainer);
        }

        private void BuildResponsiveBars()
        {
            mediumTypeBar = new VisualElement { name = "ze-dt-medium-type-bar" };
            mediumTypeBar.AddToClassList("ze-dt-responsive-bar");
            mediumTypeBar.style.display = DisplayStyle.None;

            mediumExpandRailButton = ZeTheme.CreateButton(
                "展开类型栏",
                () => session.SetLeftRailCollapsed(false),
                ZeButtonVariant.Tonal,
                small: true,
                tooltip: "展开左侧可搜索数据类型栏");
            mediumExpandRailButton.name = "ze-dt-expand-rail-btn";
            mediumExpandRailButton.style.marginRight = 8;
            mediumTypeBar.Add(mediumExpandRailButton);

            var label = new Label("当前类型") { enableRichText = false };
            label.AddToClassList("ze-dt-responsive-bar__label");
            mediumTypeBar.Add(label);

            mediumTypePickerButton = new Button(OpenMediumTypePicker)
            {
                name = "ze-dt-medium-type-picker",
                tooltip = "点击模糊搜索并切换数据类型（支持中文名、类名、缩写）"
            };
            mediumTypePickerButton.AddToClassList("ze-dt-responsive-bar__picker");

            var pickerSearchIcon = new ZeIcon(ZeIconType.Search, 11f);
            pickerSearchIcon.AddToClassList("ze-dt-responsive-bar__picker-icon");
            mediumTypePickerButton.Add(pickerSearchIcon);

            mediumTypePickerLabel = new Label("(无数据类型)") { enableRichText = false };
            mediumTypePickerLabel.AddToClassList("ze-dt-responsive-bar__picker-label");
            mediumTypePickerButton.Add(mediumTypePickerLabel);

            mediumTypePickerCount = new Label { enableRichText = false };
            mediumTypePickerCount.AddToClassList("ze-dt-responsive-bar__picker-count");
            mediumTypePickerCount.style.display = DisplayStyle.None;
            mediumTypePickerButton.Add(mediumTypePickerCount);

            var pickerChevron = new Label("▾") { enableRichText = false };
            pickerChevron.AddToClassList("ze-dt-responsive-bar__picker-chevron");
            mediumTypePickerButton.Add(pickerChevron);
            mediumTypeBar.Add(mediumTypePickerButton);

            mediumFavoritesChip = ZeTheme.CreateButton(
                "收藏",
                () => session.SetRailMode(DataToolkitRailMode.Favorites),
                ZeButtonVariant.Ghost,
                small: true,
                tooltip: "查看个人收藏夹中的数据资产");
            mediumFavoritesChip.style.marginLeft = 6;
            mediumTypeBar.Add(mediumFavoritesChip);

            mediumRecentChip = ZeTheme.CreateButton(
                "最近",
                () => session.SetRailMode(DataToolkitRailMode.Recent),
                ZeButtonVariant.Ghost,
                small: true,
                tooltip: "查看最近使用的数据资产");
            mediumRecentChip.style.marginLeft = 4;
            mediumTypeBar.Add(mediumRecentChip);
            Add(mediumTypeBar);

            narrowBreadcrumbBar = new VisualElement();
            narrowBreadcrumbBar.AddToClassList("ze-dt-responsive-bar");
            narrowBreadcrumbBar.style.display = DisplayStyle.None;

            narrowTypesTab = ZeTheme.CreateButton("1. 类型", () => SetNarrowStep(0), ZeButtonVariant.Ghost, small: true);
            narrowAssetsTab = ZeTheme.CreateButton("2. 资产", () => SetNarrowStep(1), ZeButtonVariant.Ghost, small: true);
            narrowInspectorTab = ZeTheme.CreateButton("3. 详情", () => SetNarrowStep(2), ZeButtonVariant.Ghost, small: true);
            narrowBreadcrumbBar.Add(narrowTypesTab);
            narrowBreadcrumbBar.Add(new Label("›") { style = { marginLeft = 2, marginRight = 2 } });
            narrowBreadcrumbBar.Add(narrowAssetsTab);
            narrowBreadcrumbBar.Add(new Label("›") { style = { marginLeft = 2, marginRight = 2 } });
            narrowBreadcrumbBar.Add(narrowInspectorTab);
            Add(narrowBreadcrumbBar);
        }

        private void BuildMultiPaneBody()
        {
            bodyRow = new VisualElement();
            bodyRow.AddToClassList("ze-dt-body");

            BuildTypeRailPane();
            BuildTypeSplitter();
            BuildAssetPane();
            BuildAssetSplitter();
            BuildInspectorPane();

            bodyRow.Add(typeRailPane);
            bodyRow.Add(typeSplitter);
            bodyRow.Add(assetPane);
            bodyRow.Add(assetSplitter);
            bodyRow.Add(inspectorPane);
            Add(bodyRow);
        }

        private void BuildTypeRailPane()
        {
            typeRailPane = new VisualElement { name = "ze-dt-type-rail" };
            typeRailPane.AddToClassList("ze-dt-pane");
            typeRailPane.AddToClassList("ze-dt-type-rail");
            typeRailPane.style.width = session.TypeColumnWidth;

            quickViewsHost = new VisualElement();
            quickViewsHost.AddToClassList("ze-dt-quick-views");

            quickFavoritesButton = new Button(() => session.SetRailMode(DataToolkitRailMode.Favorites))
            {
                tooltip = "浏览所有已加入 ZeroEngine Favorites 收藏夹的数据资产"
            };
            quickFavoritesButton.AddToClassList("ze-dt-quick-item");
            var favIcon = new ZeIcon(ZeIconType.StarFilled, 12f);
            favIcon.AddToClassList("ze-dt-quick-item__icon");
            quickFavoritesButton.Add(favIcon);
            var favLbl = new Label("已收藏") { enableRichText = false };
            favLbl.AddToClassList("ze-dt-quick-item__label");
            quickFavoritesButton.Add(favLbl);
            quickFavoritesCount = new Label("0") { enableRichText = false };
            quickFavoritesCount.AddToClassList("ze-dt-quick-item__count");
            quickFavoritesButton.Add(quickFavoritesCount);
            quickViewsHost.Add(quickFavoritesButton);

            quickRecentButton = new Button(() => session.SetRailMode(DataToolkitRailMode.Recent))
            {
                tooltip = "最近查看与编辑过的数据资产"
            };
            quickRecentButton.AddToClassList("ze-dt-quick-item");
            var recIcon = new ZeIcon(ZeIconType.Clock, 12f);
            recIcon.AddToClassList("ze-dt-quick-item__icon");
            quickRecentButton.Add(recIcon);
            var recLbl = new Label("最近使用") { enableRichText = false };
            recLbl.AddToClassList("ze-dt-quick-item__label");
            quickRecentButton.Add(recLbl);
            quickRecentCount = new Label("0") { enableRichText = false };
            quickRecentCount.AddToClassList("ze-dt-quick-item__count");
            quickRecentButton.Add(quickRecentCount);
            quickViewsHost.Add(quickRecentButton);

            typeRailPane.Add(quickViewsHost);

            var searchWrap = new VisualElement();
            searchWrap.AddToClassList("ze-dt-pane__search");
            typeSearchBar = new ZeSearchBar("筛选数据类型…");
            typeSearchBar.QueryChanged += q => session.SetTypeSearch(q);
            searchWrap.Add(typeSearchBar);
            typeRailPane.Add(searchWrap);

            typeListView = new ListView
            {
                itemsSource = visibleTypes,
                fixedItemHeight = 28f,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
                makeItem = MakeTypeRow,
                bindItem = BindTypeRow
            };
            typeListView.AddToClassList("ze-dt-list");
            var typeScroll = typeListView.Q<ScrollView>();
            if (typeScroll != null)
            {
                typeScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
                typeScroll.verticalScroller.valueChanged += y =>
                {
                    if (!suppressScrollCallbacks)
                        session.TypeColumnScroll = new Vector2(0f, y);
                };
            }
            typeRailPane.Add(typeListView);

            typeEmptyLabel = new Label("没有匹配的数据类型") { enableRichText = false };
            typeEmptyLabel.AddToClassList("ze-dt-pane-empty");
            typeEmptyLabel.style.display = DisplayStyle.None;
            typeRailPane.Add(typeEmptyLabel);
        }

        private void BuildTypeSplitter()
        {
            typeSplitter = new VisualElement { name = "ze-dt-type-splitter" };
            typeSplitter.AddToClassList("ze-dt-splitter");
            typeSplitter.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.clickCount >= 2)
                {
                    session.SetColumnWidths(DefaultTypeColumnWidth, session.AssetColumnWidth, persist: true);
                    UpdateLayoutVisibility();
                    evt.StopPropagation();
                    return;
                }

                isDraggingTypeSplitter = true;
                splitterDragStartX = evt.position.x;
                splitterDragStartWidth = typeRailPane.layout.width > 1f ? typeRailPane.layout.width : session.TypeColumnWidth;
                typeSplitter.AddToClassList("ze-dt-splitter--dragging");
                typeSplitter.CapturePointer(evt.pointerId);
                evt.StopPropagation();
            });
            typeSplitter.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!isDraggingTypeSplitter) return;
                float currentAssetW = assetPane.layout.width > 1f ? assetPane.layout.width : session.AssetColumnWidth;
                float maxAllowed = ResolveMaxDragTypeWidth(currentAssetW);
                float next = Mathf.Clamp(splitterDragStartWidth + (evt.position.x - splitterDragStartX), MinTypeColumnWidth, maxAllowed);
                typeRailPane.style.width = next;
                session.SetColumnWidths(next, session.AssetColumnWidth, persist: false);
                evt.StopPropagation();
            });
            typeSplitter.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (!isDraggingTypeSplitter) return;
                isDraggingTypeSplitter = false;
                typeSplitter.RemoveFromClassList("ze-dt-splitter--dragging");
                if (typeSplitter.HasPointerCapture(evt.pointerId))
                    typeSplitter.ReleasePointer(evt.pointerId);
                float persistedW = typeRailPane.layout.width > 1f ? typeRailPane.layout.width : session.TypeColumnWidth;
                session.SetColumnWidths(persistedW, session.AssetColumnWidth, persist: true);
                UpdateLayoutVisibility();
                evt.StopPropagation();
            });
            typeSplitter.RegisterCallback<PointerCaptureOutEvent>(_ =>
            {
                if (!isDraggingTypeSplitter) return;
                isDraggingTypeSplitter = false;
                typeSplitter.RemoveFromClassList("ze-dt-splitter--dragging");
                float persistedW = typeRailPane.layout.width > 1f ? typeRailPane.layout.width : session.TypeColumnWidth;
                session.SetColumnWidths(persistedW, session.AssetColumnWidth, persist: true);
                UpdateLayoutVisibility();
            });
        }

        private void BuildAssetPane()
        {
            assetPane = new VisualElement { name = "ze-dt-asset-pane" };
            assetPane.AddToClassList("ze-dt-pane");
            assetPane.AddToClassList("ze-dt-asset-pane");
            assetPane.style.width = session.AssetColumnWidth;

            var header = new VisualElement();
            header.AddToClassList("ze-dt-pane__header");

            var titleWrap = new VisualElement();
            titleWrap.style.flexDirection = FlexDirection.Row;
            titleWrap.style.alignItems = Align.Center;
            titleWrap.style.minWidth = 0;
            titleWrap.style.flexShrink = 1;

            assetPaneTitle = new Label("资产列表") { enableRichText = false };
            assetPaneTitle.AddToClassList("ze-dt-pane__title");
            titleWrap.Add(assetPaneTitle);

            assetPaneCount = ZeTheme.CreateBadge("0", ZeTone.Neutral);
            assetPaneCount.style.marginLeft = 6;
            titleWrap.Add(assetPaneCount);
            header.Add(titleWrap);

            var headerActions = new VisualElement();
            headerActions.AddToClassList("ze-dt-pane__header-actions");

            densityToggleButton = new Button(() =>
            {
                var next = session.Density == DataToolkitListDensity.Compact
                    ? DataToolkitListDensity.Cozy
                    : DataToolkitListDensity.Compact;
                session.SetDensity(next);
            })
            {
                text = "紧凑",
                tooltip = "切换资产列表密度（紧凑 / 舒适）",
                enableRichText = false
            };
            densityToggleButton.AddToClassList("ze-dt-footer__btn");
            headerActions.Add(densityToggleButton);
            header.Add(headerActions);
            assetPane.Add(header);

            var searchWrap = new VisualElement();
            searchWrap.AddToClassList("ze-dt-pane__search");
            assetSearchBar = new ZeSearchBar("筛选当前列表…");
            assetSearchBar.QueryChanged += q => session.SetAssetSearch(q);
            searchWrap.Add(assetSearchBar);
            assetPane.Add(searchWrap);

            assetListView = new ListView
            {
                itemsSource = visibleAssets,
                fixedItemHeight = session.Density == DataToolkitListDensity.Cozy ? CozyAssetRowHeight : CompactAssetRowHeight,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
                makeItem = MakeAssetRow,
                bindItem = BindAssetRow
            };
            assetListView.AddToClassList("ze-dt-list");
            var assetScroll = assetListView.Q<ScrollView>();
            if (assetScroll != null)
            {
                assetScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
                assetScroll.verticalScroller.valueChanged += y =>
                {
                    if (!suppressScrollCallbacks)
                        session.AssetColumnScroll = new Vector2(0f, y);
                };
            }
            assetPane.Add(assetListView);

            assetEmptyLabel = new Label("当前列表暂无资产") { enableRichText = false };
            assetEmptyLabel.AddToClassList("ze-dt-pane-empty");
            assetEmptyLabel.style.display = DisplayStyle.None;
            assetPane.Add(assetEmptyLabel);
        }

        private void BuildAssetSplitter()
        {
            assetSplitter = new VisualElement { name = "ze-dt-asset-splitter" };
            assetSplitter.AddToClassList("ze-dt-splitter");
            assetSplitter.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.clickCount >= 2)
                {
                    session.SetColumnWidths(session.TypeColumnWidth, DefaultAssetColumnWidth, persist: true);
                    UpdateLayoutVisibility();
                    evt.StopPropagation();
                    return;
                }

                isDraggingAssetSplitter = true;
                splitterDragStartX = evt.position.x;
                splitterDragStartWidth = assetPane.layout.width > 1f ? assetPane.layout.width : session.AssetColumnWidth;
                assetSplitter.AddToClassList("ze-dt-splitter--dragging");
                assetSplitter.CapturePointer(evt.pointerId);
                evt.StopPropagation();
            });
            assetSplitter.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!isDraggingAssetSplitter) return;
                float currentTypeW = (responsiveTier == DataToolkitResponsiveTier.Wide && !session.LeftRailCollapsed)
                    ? (typeRailPane.layout.width > 1f ? typeRailPane.layout.width : session.TypeColumnWidth)
                    : 0f;
                float maxAllowed = ResolveMaxDragAssetWidth(currentTypeW);
                float next = Mathf.Clamp(splitterDragStartWidth + (evt.position.x - splitterDragStartX), MinAssetColumnWidth, maxAllowed);
                assetPane.style.width = next;
                session.SetColumnWidths(session.TypeColumnWidth, next, persist: false);
                evt.StopPropagation();
            });
            assetSplitter.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (!isDraggingAssetSplitter) return;
                isDraggingAssetSplitter = false;
                assetSplitter.RemoveFromClassList("ze-dt-splitter--dragging");
                if (assetSplitter.HasPointerCapture(evt.pointerId))
                    assetSplitter.ReleasePointer(evt.pointerId);
                float persistedW = assetPane.layout.width > 1f ? assetPane.layout.width : session.AssetColumnWidth;
                session.SetColumnWidths(session.TypeColumnWidth, persistedW, persist: true);
                UpdateLayoutVisibility();
                evt.StopPropagation();
            });
            assetSplitter.RegisterCallback<PointerCaptureOutEvent>(_ =>
            {
                if (!isDraggingAssetSplitter) return;
                isDraggingAssetSplitter = false;
                assetSplitter.RemoveFromClassList("ze-dt-splitter--dragging");
                float persistedW = assetPane.layout.width > 1f ? assetPane.layout.width : session.AssetColumnWidth;
                session.SetColumnWidths(session.TypeColumnWidth, persistedW, persist: true);
                UpdateLayoutVisibility();
            });
        }

        private void BuildInspectorPane()
        {
            inspectorPane = new VisualElement { name = "ze-dt-inspector-pane" };
            inspectorPane.AddToClassList("ze-dt-pane");
            inspectorPane.AddToClassList("ze-dt-inspector-pane");

            inspectorHeader = new VisualElement();
            inspectorHeader.AddToClassList("ze-dt-inspector-header");

            var lead = new VisualElement();
            lead.AddToClassList("ze-dt-inspector-header__lead");

            backButton = new Button(() => session.GoBack()) { text = "‹", tooltip = "返回上一项", enableRichText = false };
            backButton.AddToClassList("ze-dt-icon-btn");
            backButton.style.marginLeft = 0;
            backButton.style.marginRight = 2;
            backButton.style.minWidth = 22;
            lead.Add(backButton);

            forwardButton = new Button(() => session.GoForward()) { text = "›", tooltip = "前进到下一项", enableRichText = false };
            forwardButton.AddToClassList("ze-dt-icon-btn");
            forwardButton.style.marginLeft = 0;
            forwardButton.style.marginRight = 8;
            forwardButton.style.minWidth = 22;
            lead.Add(forwardButton);

            var copy = new VisualElement();
            copy.AddToClassList("ze-dt-inspector-header__copy");
            inspectorCrumbLabel = new Label { enableRichText = false };
            inspectorCrumbLabel.AddToClassList("ze-dt-inspector-header__crumb");
            copy.Add(inspectorCrumbLabel);
            inspectorNameLabel = new Label("未选中资产") { enableRichText = false };
            inspectorNameLabel.AddToClassList("ze-dt-inspector-header__name");
            copy.Add(inspectorNameLabel);
            lead.Add(copy);
            inspectorHeader.Add(lead);

            var actions = new VisualElement();
            actions.AddToClassList("ze-dt-inspector-header__actions");

            inspectorModeBadge = ZeTheme.CreateBadge(string.Empty, ZeTone.Info);
            inspectorModeBadge.style.marginRight = 6;
            inspectorModeBadge.style.display = DisplayStyle.None;
            actions.Add(inspectorModeBadge);

            inspectorExtraCommandsSlot = new VisualElement();
            inspectorExtraCommandsSlot.style.flexDirection = FlexDirection.Row;
            inspectorExtraCommandsSlot.style.alignItems = Align.Center;
            actions.Add(inspectorExtraCommandsSlot);

            inspectorStarIcon = new ZeIcon(ZeIconType.Star, 13f);
            inspectorStarButton = new Button(() => session.ToggleFavoriteSelectedAsset())
            {
                tooltip = "加入/移出 ZeroEngine Favorites 个人收藏"
            };
            inspectorStarButton.AddToClassList("ze-dt-star-btn");
            inspectorStarButton.Add(inspectorStarIcon);
            actions.Add(inspectorStarButton);

            inspectorPingButton = ZeTheme.CreateButton("定位", () =>
            {
                if (session.SelectedAsset != null)
                {
                    EditorGUIUtility.PingObject(session.SelectedAsset);
                    ShowToast($"已定位：{session.SelectedAsset.name}");
                }
            }, ZeButtonVariant.Secondary, small: true, tooltip: "在 Project 窗口高亮定位");
            actions.Add(inspectorPingButton);

            inspectorCopyPathButton = ZeTheme.CreateButton("复制路径", () =>
            {
                if (!string.IsNullOrEmpty(session.SelectedAssetPath))
                {
                    EditorGUIUtility.systemCopyBuffer = session.SelectedAssetPath;
                    ShowToast("已复制资产路径");
                }
            }, ZeButtonVariant.Ghost, small: true, tooltip: "复制当前资产路径");
            actions.Add(inspectorCopyPathButton);

            inspectorHeader.Add(actions);
            inspectorPane.Add(inspectorHeader);

            inspectorHost = new DataToolkitInspectorHost();
            inspectorHost.FullInspectorRequested += () => session.AllowFullInspectorForCurrentAsset();
            inspectorHost.ScrollChanged += pos => session.InspectorScroll = pos;
            inspectorHost.TargetCommitted += OnInspectorHostTargetCommitted;
            inspectorPane.Add(inspectorHost);
        }

        private void BuildDiagnosticsDrawer()
        {
            diagnosticsDrawer = new VisualElement { name = "ze-dt-diagnostics-drawer" };
            diagnosticsDrawer.AddToClassList("ze-dt-diagnostics-drawer");
            diagnosticsDrawer.style.display = DisplayStyle.None;
            Add(diagnosticsDrawer);
        }

        private void BuildFooter()
        {
            var footer = new VisualElement();
            footer.AddToClassList("ze-dt-footer");

            footerStatusLabel = new Label { enableRichText = false };
            footerStatusLabel.AddToClassList("ze-dt-footer__status");
            footer.Add(footerStatusLabel);

            var right = new VisualElement();
            right.AddToClassList("ze-dt-footer__right");

            footerDiagnosticsButton = new Button(() => session.SetDiagnosticsDrawerOpen(!session.DiagnosticsDrawerOpen))
            {
                text = "诊断与覆盖",
                tooltip = "展开/收起检查器覆盖率诊断抽屉",
                enableRichText = false
            };
            footerDiagnosticsButton.AddToClassList("ze-dt-footer__btn");
            right.Add(footerDiagnosticsButton);

            if (isEmbedded && onPopOutStandalone != null)
            {
                footerPopOutButton = new Button(() => onPopOutStandalone.Invoke())
                {
                    text = "↗ 独立窗",
                    tooltip = "在独立可停靠窗口中打开 Data Manager",
                    enableRichText = false
                };
                footerPopOutButton.AddToClassList("ze-dt-footer__btn");
                right.Add(footerPopOutButton);
            }

            footer.Add(right);
            Add(footer);
        }

        private void BuildCommandPaletteOverlay()
        {
            paletteBackdrop = new VisualElement { name = "ze-dt-command-palette" };
            paletteBackdrop.AddToClassList("ze-dt-palette-backdrop");
            paletteBackdrop.style.display = DisplayStyle.None;
            paletteBackdrop.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (evt.target == paletteBackdrop)
                {
                    CloseCommandPalette();
                    evt.StopPropagation();
                }
            });

            var card = new VisualElement();
            card.AddToClassList("ze-dt-palette-card");

            var top = new VisualElement();
            top.AddToClassList("ze-dt-palette-top");
            paletteSearchBar = new ZeSearchBar("输入类型名或资产名快速跳转… (↑↓ 选择 · Enter 确认 · Esc 关闭)");
            paletteSearchBar.QueryChanged += OnPaletteQueryChanged;
            paletteSearchBar.RegisterCallback<KeyDownEvent>(OnPaletteKeyDown, TrickleDown.TrickleDown);
            top.Add(paletteSearchBar);
            card.Add(top);

            paletteListView = new ListView
            {
                itemsSource = paletteResults,
                fixedItemHeight = 36f,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
                makeItem = MakePaletteRow,
                bindItem = BindPaletteRow
            };
            paletteListView.AddToClassList("ze-dt-palette-list");
            var palScroll = paletteListView.Q<ScrollView>();
            if (palScroll != null)
                palScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            card.Add(paletteListView);

            var footer = new VisualElement();
            footer.AddToClassList("ze-dt-palette-footer");
            paletteCountLabel = new Label("0 项结果") { enableRichText = false };
            paletteCountLabel.AddToClassList("ze-dt-palette-footer__hint");
            footer.Add(paletteCountLabel);
            var hint = new Label("↑/↓ 切换 · Enter 跳转 · Esc 关闭") { enableRichText = false };
            hint.AddToClassList("ze-dt-palette-footer__hint");
            footer.Add(hint);
            card.Add(footer);

            paletteBackdrop.Add(card);
            Add(paletteBackdrop);
        }

        private VisualElement MakeTypeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("ze-dt-type-row");

            var nameLabel = new Label { enableRichText = false };
            nameLabel.AddToClassList("ze-dt-type-row__name");
            row.Add(nameLabel);

            var countLabel = new Label { enableRichText = false };
            countLabel.AddToClassList("ze-dt-type-row__count");
            row.Add(countLabel);

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (row.userData is DataToolkitTypeEntry entry)
                {
                    session.SelectType(entry.Type);
                    if (responsiveTier == DataToolkitResponsiveTier.Narrow)
                        SetNarrowStep(1);
                }
            });

            return row;
        }

        private void BindTypeRow(VisualElement element, int index)
        {
            if (index < 0 || index >= visibleTypes.Count)
                return;

            var entry = visibleTypes[index];
            element.userData = entry;

            bool isSelected = session.RailMode == DataToolkitRailMode.Types && session.SelectedType == entry.Type;
            element.EnableInClassList("ze-dt-type-row--selected", isSelected);

            string countText = entry.AssetCount.HasValue ? entry.AssetCount.Value.ToString() : "…";
            var nameLabel = element.Q<Label>(className: "ze-dt-type-row__name");
            var countLabel = element.Q<Label>(className: "ze-dt-type-row__count");
            if (nameLabel != null) nameLabel.text = entry.DisplayName;
            if (countLabel != null) countLabel.text = countText;
            element.tooltip = $"{entry.DisplayName} · {countText} 项\n{entry.Type.FullName}";
        }

        private VisualElement MakeAssetRow()
        {
            var row = new VisualElement();
            row.AddToClassList("ze-dt-asset-row");

            var icon = new Image { scaleMode = ScaleMode.ScaleToFit };
            icon.AddToClassList("ze-dt-asset-row__icon");
            row.Add(icon);

            var copy = new VisualElement();
            copy.AddToClassList("ze-dt-asset-row__copy");

            var nameLabel = new Label { enableRichText = false };
            nameLabel.AddToClassList("ze-dt-asset-row__name");
            copy.Add(nameLabel);

            var subLabel = new Label { enableRichText = false };
            subLabel.AddToClassList("ze-dt-asset-row__sub");
            copy.Add(subLabel);
            row.Add(copy);

            var starIcon = new ZeIcon(ZeIconType.Star, 12f);
            var starBtn = new Button { focusable = false, tooltip = "收藏/取消收藏" };
            starBtn.AddToClassList("ze-dt-star-btn");
            starBtn.Add(starIcon);
            starBtn.clicked += () =>
            {
                if (row.userData is DataToolkitAssetEntry entry)
                    session.ToggleFavorite(entry);
            };
            row.Add(starBtn);

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (IsInsideButton(evt.target as VisualElement))
                    return;

                if (evt.button == 1 && row.userData is DataToolkitAssetEntry entry)
                {
                    ShowAssetContextMenu(entry);
                    evt.StopPropagation();
                }
            });

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0 || IsInsideButton(evt.target as VisualElement))
                    return;

                if (row.userData is DataToolkitAssetEntry entry)
                {
                    session.SelectAssetEntry(entry, switchToTypeRail: false);
                    if (responsiveTier == DataToolkitResponsiveTier.Narrow)
                        SetNarrowStep(2);
                }
            });

            return row;
        }

        private void BindAssetRow(VisualElement element, int index)
        {
            if (index < 0 || index >= visibleAssets.Count)
                return;

            var entry = visibleAssets[index];
            element.userData = entry;

            bool isSelected = IsEntrySelected(entry);
            element.EnableInClassList("ze-dt-asset-row--selected", isSelected);
            element.tooltip = $"{entry.FileName}\n类型：{entry.TypeName}\n路径：{entry.AssetPath}";

            var icon = element.Q<Image>(className: "ze-dt-asset-row__icon");
            if (icon != null)
            {
                // Cached icon only — zero AssetDatabase.LoadAssetAtPath in virtualized scroll path.
                Texture cached = AssetDatabase.GetCachedIcon(entry.AssetPath);
                icon.image = cached != null ? cached : EditorGUIUtility.IconContent("d_ScriptableObject Icon")?.image;
            }

            var nameLabel = element.Q<Label>(className: "ze-dt-asset-row__name");
            if (nameLabel != null)
                nameLabel.text = entry.FileName;

            var subLabel = element.Q<Label>(className: "ze-dt-asset-row__sub");
            if (subLabel != null)
            {
                bool showSub = session.Density == DataToolkitListDensity.Cozy ||
                               session.RailMode != DataToolkitRailMode.Types;
                subLabel.style.display = showSub ? DisplayStyle.Flex : DisplayStyle.None;
                if (showSub)
                {
                    subLabel.text = session.RailMode == DataToolkitRailMode.Types
                        ? (string.IsNullOrEmpty(entry.RelativeFolder) ? entry.AssetPath : entry.RelativeFolder)
                        : (string.IsNullOrEmpty(entry.RelativeFolder) ? entry.TypeName : $"{entry.TypeName} · {entry.RelativeFolder}");
                }
            }

            var starBtn = element.Q<Button>(className: "ze-dt-star-btn");
            if (starBtn != null)
            {
                bool canFav = session.CanFavoriteEntry(entry);
                starBtn.style.display = canFav ? DisplayStyle.Flex : DisplayStyle.None;
                if (canFav)
                {
                    bool fav = session.IsAssetFavorited(entry.Guid);
                    starBtn.EnableInClassList("ze-dt-star-btn--active", fav);
                    var starIcon = starBtn.Q<ZeIcon>();
                    if (starIcon != null)
                        starIcon.Icon = fav ? ZeIconType.StarFilled : ZeIconType.Star;
                    starBtn.tooltip = fav ? "已在收藏夹中（点击移除）" : "加入 ZeroEngine Favorites 收藏夹";
                }
            }
        }

        private VisualElement MakePaletteRow()
        {
            var row = new VisualElement();
            row.AddToClassList("ze-dt-palette-row");

            var icon = new ZeIcon(ZeIconType.Database, 14f);
            row.Add(icon);

            var copy = new VisualElement();
            copy.AddToClassList("ze-dt-palette-row__copy");
            var title = new Label { enableRichText = false };
            title.AddToClassList("ze-dt-palette-row__title");
            copy.Add(title);
            var sub = new Label { enableRichText = false };
            sub.AddToClassList("ze-dt-palette-row__sub");
            copy.Add(sub);
            row.Add(copy);

            var badge = ZeTheme.CreateBadge(string.Empty, ZeTone.Neutral);
            row.Add(badge);

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button == 0 && row.userData is int idx)
                    ActivatePaletteIndex(idx);
            });

            return row;
        }

        private void BindPaletteRow(VisualElement element, int index)
        {
            if (index < 0 || index >= paletteResults.Count)
                return;

            var item = paletteResults[index];
            element.userData = index;
            element.EnableInClassList("ze-dt-palette-row--selected", index == paletteSelectedIndex);

            var icon = element.Q<ZeIcon>();
            var title = element.Q<Label>(className: "ze-dt-palette-row__title");
            var sub = element.Q<Label>(className: "ze-dt-palette-row__sub");
            var badge = element.Q<Label>(className: "ze-badge");

            if (item.Kind == DataToolkitGlobalSearchKind.Type)
            {
                if (icon != null) icon.Icon = ZeIconType.Folder;
                if (title != null) title.text = item.TypeEntry.DisplayName;
                if (sub != null) sub.text = item.TypeEntry.Type.FullName ?? item.TypeEntry.Category;
                if (badge != null)
                {
                    badge.text = item.TypeEntry.AssetCount.HasValue ? $"类型 · {item.TypeEntry.AssetCount}" : "类型";
                    ApplyBadgeTone(badge, ZeTone.Accent);
                }
            }
            else
            {
                if (icon != null) icon.Icon = item.IsFavorited ? ZeIconType.StarFilled : (item.IsRecent ? ZeIconType.Clock : ZeIconType.Database);
                if (title != null) title.text = item.AssetEntry.FileName;
                if (sub != null) sub.text = item.AssetEntry.AssetPath;
                if (badge != null)
                {
                    badge.text = item.AssetEntry.TypeName;
                    ApplyBadgeTone(badge, item.IsFavorited ? ZeTone.Warning : ZeTone.Info);
                }
            }
        }

        private void SubscribeSession()
        {
            session.ProfileChanged += OnProfileChanged;
            session.IndexUpdated += OnIndexOrCountsUpdated;
            session.AffectedTypesChanged += OnAffectedTypesChanged;
            session.CountsUpdated += OnCountsUpdated;
            session.SelectionChanged += OnSelectionChanged;
            session.FilterChanged += OnFilterChanged;
            session.LayoutStateChanged += OnLayoutStateChanged;
            session.FavoritesChanged += OnFavoritesChanged;
            session.ToastRequested += ShowToast;
        }

        private void UnsubscribeSession()
        {
            session.ProfileChanged -= OnProfileChanged;
            session.IndexUpdated -= OnIndexOrCountsUpdated;
            session.AffectedTypesChanged -= OnAffectedTypesChanged;
            session.CountsUpdated -= OnCountsUpdated;
            session.SelectionChanged -= OnSelectionChanged;
            session.FilterChanged -= OnFilterChanged;
            session.LayoutStateChanged -= OnLayoutStateChanged;
            session.FavoritesChanged -= OnFavoritesChanged;
            session.ToastRequested -= ShowToast;
        }

        private void OnProfileChanged()
        {
            SyncAllFromSession(rebuildCommands: true);
        }

        private void OnAffectedTypesChanged(IReadOnlyCollection<Type> affectedTypes)
        {
            if (!session.DiagnosticsDrawerOpen || diagnosticsView == null)
                return;

            if (affectedTypes == null)
            {
                pendingDiagnosticsFullRefresh = true;
            }
            else if (affectedTypes.Count == 0)
            {
                // Empty incremental set has nothing to refresh; never arm an empty scheduled job.
                return;
            }
            else if (!pendingDiagnosticsFullRefresh)
            {
                foreach (var type in affectedTypes)
                {
                    if (type != null)
                        pendingDiagnosticsTypes.Add(type);
                }
            }

            if (pendingDiagnosticsFullRefresh || pendingDiagnosticsTypes.Count > 0)
                ScheduleDiagnosticsDrawerRefresh();
        }

        private void OnIndexOrCountsUpdated()
        {
            RefreshTypeList();
            RefreshAssetList();
            UpdateSummaryAndQuickViews();
            if (isPaletteOpen)
                RefreshPaletteResults(paletteSearchBar?.Value ?? string.Empty, preserveSelection: true);
        }

        private void OnCountsUpdated()
        {
            // Fast path: update visible type counts in place without rebuilding ListView item pool.
            typeListView?.RefreshItems();
            SyncMediumTypePickerLabel();
            UpdateSummaryAndQuickViews();
            if (isPaletteOpen)
                RefreshPaletteResults(paletteSearchBar?.Value ?? string.Empty, preserveSelection: true);
        }

        private void OnSelectionChanged()
        {
            typeListView?.RefreshItems();
            RefreshAssetList();
            SyncInspectorHeaderAndHost();
            SyncMediumTypePickerLabel();
            UpdateQuickViewActiveStates();
            UpdateFooterStatus();
        }

        private void OnFilterChanged()
        {
            typeSearchBar?.SetValueWithoutNotify(session.TypeSearch);
            assetSearchBar?.SetValueWithoutNotify(session.AssetSearch);
            RefreshTypeList();
            RefreshAssetList();
            SyncMediumTypePickerLabel();
            UpdateQuickViewActiveStates();
        }

        private void OnLayoutStateChanged()
        {
            float targetRowHeight = session.Density == DataToolkitListDensity.Cozy ? CozyAssetRowHeight : CompactAssetRowHeight;
            if (!Mathf.Approximately(assetListView.fixedItemHeight, targetRowHeight))
            {
                assetListView.fixedItemHeight = targetRowHeight;
                assetListView.Rebuild();
            }

            densityToggleButton.text = session.Density == DataToolkitListDensity.Compact ? "紧凑" : "舒适";
            UpdateLayoutVisibility();
            SyncDiagnosticsDrawerVisibility();
        }

        private void OnFavoritesChanged()
        {
            UpdateSummaryAndQuickViews();
            if (session.RailMode == DataToolkitRailMode.Favorites)
                RefreshAssetList();
            else
                assetListView?.RefreshItems();
            SyncMediumTypePickerLabel();
            SyncInspectorStarState();
        }

        private void SyncAllFromSession(bool rebuildCommands)
        {
            if (topTitleLabel != null)
                topTitleLabel.text = session.Context.Settings.WindowTitle;

            typeSearchBar.SetValueWithoutNotify(session.TypeSearch);
            assetSearchBar.SetValueWithoutNotify(session.AssetSearch);
            typeRailPane.style.width = session.TypeColumnWidth;
            assetPane.style.width = session.AssetColumnWidth;
            densityToggleButton.text = session.Density == DataToolkitListDensity.Compact ? "紧凑" : "舒适";
            assetListView.fixedItemHeight = session.Density == DataToolkitListDensity.Cozy ? CozyAssetRowHeight : CompactAssetRowHeight;

            inspectorHost.Configure(session.Context, session.Profile.AssetInspectorProviders);

            if (rebuildCommands)
            {
                RebuildCommandButtons();
                UpdateLegacyStripVisibility();
            }

            RefreshTypeList();
            RefreshAssetList();
            RestoreListScrollPositions();
            SyncInspectorHeaderAndHost(resetScroll: false);
            UpdateSummaryAndQuickViews();
            UpdateLayoutVisibility();
            SyncDiagnosticsDrawerVisibility();
        }

        private void RestoreListScrollPositions()
        {
            suppressScrollCallbacks = true;
            try
            {
                var typeScroll = typeListView?.Q<ScrollView>();
                if (typeScroll != null)
                    typeScroll.scrollOffset = session.TypeColumnScroll;

                var assetScroll = assetListView?.Q<ScrollView>();
                if (assetScroll != null)
                    assetScroll.scrollOffset = session.AssetColumnScroll;
            }
            finally
            {
                suppressScrollCallbacks = false;
            }
        }

        private void RefreshTypeList()
        {
            visibleTypes.Clear();
            visibleTypes.AddRange(session.GetVisibleTypes());
            typeListView.Rebuild();

            bool hasTypes = visibleTypes.Count > 0;
            typeListView.style.display = hasTypes ? DisplayStyle.Flex : DisplayStyle.None;
            typeEmptyLabel.style.display = hasTypes ? DisplayStyle.None : DisplayStyle.Flex;

            SyncMediumTypePickerLabel();
        }

        private void RefreshAssetList()
        {
            visibleAssets.Clear();
            visibleAssets.AddRange(session.GetVisibleAssets());
            assetListView.Rebuild();

            bool hasAssets = visibleAssets.Count > 0;
            assetListView.style.display = hasAssets ? DisplayStyle.Flex : DisplayStyle.None;
            assetEmptyLabel.style.display = hasAssets ? DisplayStyle.None : DisplayStyle.Flex;

            assetPaneTitle.text = session.RailMode switch
            {
                DataToolkitRailMode.Favorites => "★ 已收藏",
                DataToolkitRailMode.Recent => "◷ 最近使用",
                _ => session.SelectedType != null ? session.SelectedType.Name : session.Context.Settings.UiText.Assets
            };
            assetPaneCount.text = visibleAssets.Count.ToString();
            assetEmptyLabel.text = session.RailMode switch
            {
                DataToolkitRailMode.Favorites => "暂无收藏的数据资产，点击任意资产行右侧星标即可加入收藏。",
                DataToolkitRailMode.Recent => "暂无最近使用记录，点选任意数据资产后会自动记录。",
                _ => string.IsNullOrWhiteSpace(session.AssetSearch) ? "该类型下暂无数据资产" : "没有匹配的资产"
            };

            // Scroll active selected asset into view if present.
            if (!string.IsNullOrEmpty(session.SelectedAssetGuid) || !string.IsNullOrEmpty(session.SelectedAssetPath))
            {
                for (int i = 0; i < visibleAssets.Count; i++)
                {
                    if (IsEntrySelected(visibleAssets[i]))
                    {
                        assetListView.ScrollToItem(i);
                        break;
                    }
                }
            }
        }

        private bool IsEntrySelected(DataToolkitAssetEntry entry)
        {
            if (entry == null)
                return false;
            if (entry.AssetType != null && session.SelectedType != null && entry.AssetType != session.SelectedType)
                return false;
            if (!string.IsNullOrEmpty(session.SelectedAssetGuid))
            {
                return !string.IsNullOrEmpty(entry.Guid) &&
                       string.Equals(entry.Guid, session.SelectedAssetGuid, StringComparison.OrdinalIgnoreCase);
            }

            return !string.IsNullOrEmpty(session.SelectedAssetPath) &&
                   string.Equals(entry.AssetPath, session.SelectedAssetPath, StringComparison.OrdinalIgnoreCase);
        }

        private void OnInspectorHostTargetCommitted()
        {
            if (disposed)
                return;
            SyncInspectorHeaderMetadata();
            SyncInspectorModeBadge();
        }

        private void SyncInspectorHeaderAndHost(bool resetScroll = true)
        {
            // Update header metadata, buttons, and star BEFORE SetTarget so an ExitGUIException
            // during provider resolution/binding can never leave the header stuck on the previous asset.
            SyncInspectorHeaderMetadata();

            inspectorHost.SetTarget(
                session.SelectedAsset,
                session.SelectedAssetPath,
                session.AllowFullInspectorForSelectedAsset,
                resetScroll: resetScroll);
            if (!resetScroll)
                inspectorHost.ScrollPosition = session.InspectorScroll;

            SyncInspectorModeBadge();
        }

        private void SyncInspectorHeaderMetadata()
        {
            backButton.SetEnabled(session.CanGoBack);
            forwardButton.SetEnabled(session.CanGoForward);

            Object asset = session.SelectedAsset;
            bool hasAsset = asset != null;
            inspectorPingButton.SetEnabled(hasAsset);
            inspectorCopyPathButton.SetEnabled(hasAsset && !string.IsNullOrEmpty(session.SelectedAssetPath));

            if (!hasAsset)
            {
                inspectorCrumbLabel.text = session.SelectedType != null ? session.SelectedType.Name : "Data Manager";
                inspectorNameLabel.text = "未选中资产";
                inspectorNameLabel.tooltip = string.Empty;
                inspectorModeBadge.style.display = DisplayStyle.None;
            }
            else
            {
                string typeName = asset.GetType().Name;
                inspectorCrumbLabel.text = string.IsNullOrEmpty(session.SelectedAssetPath)
                    ? typeName
                    : $"{typeName}  ·  {Path.GetDirectoryName(session.SelectedAssetPath)?.Replace('\\', '/')}";
                inspectorNameLabel.text = asset.name;
                inspectorNameLabel.tooltip = session.SelectedAssetPath;
            }

            SyncInspectorStarState();
        }

        private void SyncInspectorModeBadge()
        {
            if (session.SelectedAsset == null)
            {
                inspectorModeBadge.style.display = DisplayStyle.None;
                return;
            }

            var res = inspectorHost.CurrentResolution;
            inspectorModeBadge.text = res.ModeLabel;
            inspectorModeBadge.tooltip = res.Reason;
            inspectorModeBadge.style.display = DisplayStyle.Flex;
            ApplyBadgeTone(inspectorModeBadge, res.Kind switch
            {
                DataToolkitInspectorKind.Custom => ZeTone.Success,
                DataToolkitInspectorKind.SafeSerialized or DataToolkitInspectorKind.LazyPreview or DataToolkitInspectorKind.SafeSummary => ZeTone.Info,
                DataToolkitInspectorKind.LargeAssetDeferred => ZeTone.Warning,
                _ => ZeTone.Accent
            });
        }

        private void SyncInspectorStarState()
        {
            bool showStar = session.CanFavoriteSelectedAsset;
            inspectorStarButton.style.display = showStar ? DisplayStyle.Flex : DisplayStyle.None;
            if (!showStar)
                return;

            bool isFav = session.IsAssetFavorited(session.SelectedAssetGuid);
            inspectorStarButton.EnableInClassList("ze-dt-star-btn--active", isFav);
            inspectorStarIcon.Icon = isFav ? ZeIconType.StarFilled : ZeIconType.Star;
            inspectorStarButton.tooltip = isFav ? "已在个人收藏夹中（点击移除）" : "加入个人收藏夹";
        }

        private void UpdateSummaryAndQuickViews()
        {
            topSummaryBadge.text = session.BuildSummaryText();
            quickFavoritesButton.style.display = session.HasFavoritesService ? DisplayStyle.Flex : DisplayStyle.None;
            if (mediumFavoritesChip != null)
                mediumFavoritesChip.style.display = session.HasFavoritesService ? DisplayStyle.Flex : DisplayStyle.None;
            if (session.HasFavoritesService)
                quickFavoritesCount.text = session.GetFavoritedInScopeCount().ToString();
            quickRecentCount.text = session.RecentAssetGuids.Count.ToString();
            UpdateQuickViewActiveStates();
            UpdateFooterStatus();
        }

        private void UpdateQuickViewActiveStates()
        {
            bool favActive = session.RailMode == DataToolkitRailMode.Favorites;
            bool recentActive = session.RailMode == DataToolkitRailMode.Recent;
            quickFavoritesButton.EnableInClassList("ze-dt-quick-item--active", favActive);
            quickRecentButton.EnableInClassList("ze-dt-quick-item--active", recentActive);
            mediumFavoritesChip?.EnableInClassList("ze-btn--tonal", favActive);
            mediumRecentChip?.EnableInClassList("ze-btn--tonal", recentActive);
        }

        private void UpdateFooterStatus()
        {
            if (footerStatusLabel == null)
                return;
            if (!string.IsNullOrEmpty(toastText) && EditorApplication.timeSinceStartup < toastExpiresAt)
            {
                footerStatusLabel.text = toastText;
                return;
            }

            string warmState = session.Index.IsWarmupComplete
                ? $"已索引 {session.Index.Types.Count}/{session.Index.Types.Count} 类型 · {session.Index.TotalCountedAssets} 项资产"
                : $"索引预热中 {session.Index.WarmedTypeCount}/{session.Index.Types.Count} 类型…";
            footerStatusLabel.text = warmState;
        }

        private void RebuildCommandButtons()
        {
            topCommandsSlot.Clear();
            inspectorExtraCommandsSlot.Clear();

            var commands = session.GetVisibleCommands();
            bool hasOverflow = false;
            for (int i = 0; i < commands.Count; i++)
            {
                var cmd = commands[i];
                if (cmd.Slot == DataToolkitCommandSlot.Overflow)
                {
                    hasOverflow = true;
                    continue;
                }

                var variant = cmd.Action.Style switch
                {
                    EditorWorkspaceActionStyle.Primary => ZeButtonVariant.Primary,
                    EditorWorkspaceActionStyle.Destructive => ZeButtonVariant.Danger,
                    _ => cmd.Slot == DataToolkitCommandSlot.HeaderPrimary ? ZeButtonVariant.Primary : ZeButtonVariant.Secondary
                };

                var btn = ZeTheme.CreateButton(
                    cmd.Action.Content.text,
                    () => ExecuteCommand(cmd),
                    variant,
                    small: true,
                    tooltip: cmd.Action.Content.tooltip);
                btn.SetEnabled(cmd.Action.Enabled);

                if (cmd.Slot == DataToolkitCommandSlot.InspectorHeader)
                    inspectorExtraCommandsSlot.Add(btn);
                else
                    topCommandsSlot.Add(btn);
            }

            overflowCommandsButton.style.display = hasOverflow ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void ExecuteCommand(DataToolkitCommand command)
        {
            if (command?.Action == null)
                return;

            try
            {
                if (workspaceContext != null)
                    workspaceContext.ExecuteAction(command.Action);
                else
                    EditorWorkspaceActionExecutor.Execute(command.Action);
                RebuildCommandButtons();
            }
            catch (Exception exception)
            {
                DataToolkitGuiUtility.RethrowIfExitGui(exception);
                Debug.LogException(exception);
                ShowToast($"命令执行失败：{exception.Message}");
            }
        }

        private void ShowOverflowCommandsMenu()
        {
            var menu = new GenericMenu();
            var commands = session.GetVisibleCommands();
            int count = 0;
            for (int i = 0; i < commands.Count; i++)
            {
                var cmd = commands[i];
                if (cmd.Slot != DataToolkitCommandSlot.Overflow)
                    continue;
                count++;
                var content = new GUIContent(cmd.Action.Content.text, cmd.Action.Content.tooltip);
                if (cmd.Action.Enabled)
                    menu.AddItem(content, false, () => ExecuteCommand(cmd));
                else
                    menu.AddDisabledItem(content);
            }

            if (count > 0)
                menu.ShowAsContext();
        }

        private void UpdateLegacyStripVisibility()
        {
            bool hasLegacy = false;
            var headers = session.Profile?.HeaderActionProviders;
            if (headers != null)
            {
                for (int i = 0; i < headers.Count; i++)
                {
                    if (headers[i] != null && !(headers[i] is IDataToolkitCommandProvider))
                    {
                        hasLegacy = true;
                        break;
                    }
                }
            }

            if (!hasLegacy)
            {
                var toolbars = session.Profile?.ToolbarProviders;
                if (toolbars != null)
                {
                    for (int i = 0; i < toolbars.Count; i++)
                    {
                        if (toolbars[i] != null && !(toolbars[i] is IDataToolkitCommandProvider))
                        {
                            hasLegacy = true;
                            break;
                        }
                    }
                }
            }

            legacyStripContainer.style.display = hasLegacy ? DisplayStyle.Flex : DisplayStyle.None;
            if (hasLegacy)
                legacyStripContainer.MarkDirtyRepaint();
        }

        private void OnLegacyStripImGui()
        {
            var legacyHeaders = session.GetLegacyHeaderActionProviders(excludeCommandProviders: true);
            var legacyToolbars = session.GetLegacyToolbarProviders(excludeCommandProviders: true);
            if (legacyHeaders.Count == 0 && legacyToolbars.Count == 0)
                return;

            if (legacyHeaders.Count > 0)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = 0; i < legacyHeaders.Count; i++)
                    {
                        var provider = legacyHeaders[i];
                        try
                        {
                            provider.DrawHeaderActions(session.Context);
                        }
                        catch (Exception exception)
                        {
                            DataToolkitGuiUtility.RethrowIfExitGui(exception);
                            session.ReportHeaderProviderException(provider, exception);
                        }
                    }
                    GUILayout.FlexibleSpace();
                }
            }

            for (int i = 0; i < legacyToolbars.Count; i++)
            {
                var provider = legacyToolbars[i];
                try
                {
                    provider.DrawToolbar(session.Context);
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    session.ReportToolbarProviderException(provider, exception);
                }
            }
        }

        internal List<ZePickerOption> BuildMediumTypePickerOptions()
        {
            var all = session.Index.Types;
            var options = new List<ZePickerOption>(all.Count);
            bool warmupDone = session.Index.IsWarmupComplete;
            for (int i = 0; i < all.Count; i++)
            {
                var item = all[i];
                if (item?.Type == null)
                    continue;

                string countText = item.AssetCount.HasValue ? $"{item.AssetCount.Value} 项" : "索引中…";
                string secondary = string.Equals(item.DisplayName, item.Type.Name, StringComparison.OrdinalIgnoreCase)
                    ? countText
                    : $"{item.Type.Name} · {countText}";
                bool isEmpty = warmupDone && item.AssetCount.HasValue && item.AssetCount.Value == 0;
                string category = warmupDone ? (isEmpty ? "空类型" : "有资产") : null;
                ZeTone tone = isEmpty ? ZeTone.Neutral : ZeTone.Info;
                string description = $"{countText} · {item.Type.FullName}";
                string keywords = string.Join(" ", item.DisplayName, item.Type.Name, item.Type.FullName, item.NormalizedSearchText);

                options.Add(new ZePickerOption(
                    id: item.TypeId,
                    displayName: item.DisplayName,
                    secondaryText: secondary,
                    category: category,
                    keywords: keywords,
                    categoryTone: tone,
                    payload: item.Type,
                    description: description));
            }

            return options;
        }

        private void OpenMediumTypePicker()
        {
            var options = BuildMediumTypePickerOptions();
            if (options.Count == 0)
                return;

            float popupWidth = Mathf.Clamp(
                Mathf.Max(380f, mediumTypePickerButton.worldBound.width + 80f),
                360f,
                520f);
            ZeTypePickerPopup.OpenBelow(
                mediumTypePickerButton,
                options,
                selected =>
                {
                    if (selected?.Payload is Type type)
                        session.SelectType(type);
                },
                placeholder: "搜索数据类型、类名或缩写…",
                width: popupWidth,
                height: 440f);
        }

        private void SyncMediumTypePickerLabel()
        {
            if (mediumTypePickerButton == null || mediumTypePickerLabel == null || mediumTypePickerCount == null)
                return;

            int totalTypes = session.Index.Types.Count;
            mediumTypePickerButton.SetEnabled(totalTypes > 0);

            string title;
            string countText = string.Empty;
            if (session.RailMode == DataToolkitRailMode.Favorites)
            {
                title = "★ 已收藏";
                countText = session.GetFavoritedInScopeCount().ToString();
            }
            else if (session.RailMode == DataToolkitRailMode.Recent)
            {
                title = "◷ 最近使用";
                countText = session.RecentAssetGuids.Count.ToString();
            }
            else if (session.SelectedType != null)
            {
                var entry = session.Index.FindType(session.SelectedType);
                title = entry != null ? entry.DisplayName : session.SelectedType.Name;
                if (entry?.AssetCount.HasValue == true)
                    countText = entry.AssetCount.Value.ToString();
            }
            else
            {
                title = totalTypes > 0 ? "选择数据类型…" : "(无数据类型)";
            }

            mediumTypePickerLabel.text = title;
            mediumTypePickerCount.text = countText;
            mediumTypePickerCount.style.display = string.IsNullOrEmpty(countText) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void SetNarrowStep(int step)
        {
            narrowStep = Mathf.Clamp(step, 0, 2);
            UpdateLayoutVisibility();
        }

        private float ResolveEffectiveWorkspaceWidth()
        {
            if (lockedWidth.HasValue && lockedWidth.Value > 0f)
                return lockedWidth.Value;
            if (!float.IsNaN(layout.width) && layout.width > 1f)
                return layout.width;
            return currentWorkspaceWidth;
        }

        private float ResolveMaxDragTypeWidth(float currentAssetWidth)
        {
            float width = ResolveEffectiveWorkspaceWidth();
            float maxByLayout = width - currentAssetWidth - SplitterElementWidth * 2f - MinInspectorPaneWidth;
            return Mathf.Clamp(maxByLayout, MinTypeColumnWidth, MaxTypeColumnWidth);
        }

        private float ResolveMaxDragAssetWidth(float currentTypeWidth)
        {
            float width = ResolveEffectiveWorkspaceWidth();
            float splitterSpace = currentTypeWidth > 0f ? SplitterElementWidth * 2f : SplitterElementWidth;
            float maxByLayout = width - currentTypeWidth - splitterSpace - MinInspectorPaneWidth;
            return Mathf.Clamp(maxByLayout, MinAssetColumnWidth, MaxAssetColumnWidth);
        }

        private void UpdateLayoutVisibility()
        {
            bool collapsedRail = session.LeftRailCollapsed;
            railToggleIcon.Icon = collapsedRail ? ZeIconType.SidebarExpand : ZeIconType.SidebarCollapse;
            railToggleButton.EnableInClassList("ze-dt-icon-btn--active", collapsedRail);
            railToggleButton.style.display = responsiveTier == DataToolkitResponsiveTier.Wide ? DisplayStyle.Flex : DisplayStyle.None;

            float effectiveWidth = ResolveEffectiveWorkspaceWidth();
            ComputeClampedPaneWidths(
                effectiveWidth,
                responsiveTier,
                collapsedRail,
                session.TypeColumnWidth,
                session.AssetColumnWidth,
                out float clampedTypeWidth,
                out float clampedAssetWidth);

            if (responsiveTier == DataToolkitResponsiveTier.Wide)
            {
                mediumTypeBar.style.display = collapsedRail ? DisplayStyle.Flex : DisplayStyle.None;
                if (mediumExpandRailButton != null)
                    mediumExpandRailButton.style.display = collapsedRail ? DisplayStyle.Flex : DisplayStyle.None;
                narrowBreadcrumbBar.style.display = DisplayStyle.None;

                typeRailPane.style.display = collapsedRail ? DisplayStyle.None : DisplayStyle.Flex;
                typeRailPane.style.width = clampedTypeWidth;
                typeRailPane.style.flexGrow = 0f;
                typeSplitter.style.display = collapsedRail ? DisplayStyle.None : DisplayStyle.Flex;

                assetPane.style.display = DisplayStyle.Flex;
                assetPane.style.width = clampedAssetWidth;
                assetPane.style.flexGrow = 0f;
                assetSplitter.style.display = DisplayStyle.Flex;

                inspectorPane.style.display = DisplayStyle.Flex;
            }
            else if (responsiveTier == DataToolkitResponsiveTier.Medium)
            {
                mediumTypeBar.style.display = DisplayStyle.Flex;
                if (mediumExpandRailButton != null)
                    mediumExpandRailButton.style.display = DisplayStyle.None;
                narrowBreadcrumbBar.style.display = DisplayStyle.None;

                typeRailPane.style.display = DisplayStyle.None;
                typeSplitter.style.display = DisplayStyle.None;

                assetPane.style.display = DisplayStyle.Flex;
                assetPane.style.width = Mathf.Min(clampedAssetWidth, 240f);
                assetPane.style.flexGrow = 0f;
                assetSplitter.style.display = DisplayStyle.Flex;

                inspectorPane.style.display = DisplayStyle.Flex;
            }
            else
            {
                mediumTypeBar.style.display = DisplayStyle.None;
                narrowBreadcrumbBar.style.display = DisplayStyle.Flex;

                typeRailPane.style.display = narrowStep == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                typeRailPane.style.width = StyleKeyword.Auto;
                typeRailPane.style.flexGrow = 1f;
                typeSplitter.style.display = DisplayStyle.None;

                assetPane.style.display = narrowStep == 1 ? DisplayStyle.Flex : DisplayStyle.None;
                assetPane.style.width = StyleKeyword.Auto;
                assetPane.style.flexGrow = 1f;
                assetSplitter.style.display = DisplayStyle.None;

                inspectorPane.style.display = narrowStep == 2 ? DisplayStyle.Flex : DisplayStyle.None;

                narrowTypesTab.EnableInClassList("ze-btn--tonal", narrowStep == 0);
                narrowAssetsTab.EnableInClassList("ze-btn--tonal", narrowStep == 1);
                narrowInspectorTab.EnableInClassList("ze-btn--tonal", narrowStep == 2);
            }
        }

        private void SyncDiagnosticsDrawerVisibility()
        {
            bool open = session.DiagnosticsDrawerOpen;
            topDiagnosticsButton.EnableInClassList("ze-dt-icon-btn--active", open);
            footerDiagnosticsButton.EnableInClassList("ze-dt-footer__btn--active", open);
            diagnosticsDrawer.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;

            if (open)
            {
                if (diagnosticsView == null)
                {
                    diagnosticsView = new DataToolkitDiagnosticsView(showCloseButton: true);
                    diagnosticsView.CloseRequested += () => session.SetDiagnosticsDrawerOpen(false);
                    diagnosticsView.TypeSelected += type =>
                    {
                        session.SelectType(type);
                        if (responsiveTier == DataToolkitResponsiveTier.Narrow)
                            SetNarrowStep(1);
                    };
                    diagnosticsDrawer.Add(diagnosticsView);
                }

                diagnosticsView.Bind(session.Context, session.Profile.AssetInspectorProviders, refreshImmediately: true);
            }
            else
            {
                CancelPendingDiagnosticsRefresh();
            }
        }

        private void ScheduleDiagnosticsDrawerRefresh()
        {
            if (disposed || !session.DiagnosticsDrawerOpen || diagnosticsView == null)
                return;

            diagnosticsRefreshQueued = true;
            diagnosticsRefreshSchedule?.Pause();
            diagnosticsRefreshSchedule = schedule.Execute(ExecutePendingDiagnosticsRefresh).StartingIn(250);
        }

        internal void FlushPendingDiagnosticsRefreshForTests()
        {
            if (!diagnosticsRefreshQueued)
                return;
            diagnosticsRefreshSchedule?.Pause();
            ExecutePendingDiagnosticsRefresh();
        }

        private void ExecutePendingDiagnosticsRefresh()
        {
            if (disposed || !session.DiagnosticsDrawerOpen || diagnosticsView == null)
            {
                CancelPendingDiagnosticsRefresh();
                return;
            }

            bool full = pendingDiagnosticsFullRefresh;
            Type[] typesToUpdate = pendingDiagnosticsTypes.Count > 0
                ? pendingDiagnosticsTypes.ToArray()
                : Array.Empty<Type>();
            pendingDiagnosticsFullRefresh = false;
            pendingDiagnosticsTypes.Clear();
            diagnosticsRefreshQueued = false;

            diagnosticsView.Bind(session.Context, session.Profile.AssetInspectorProviders, refreshImmediately: false);
            if (full)
                diagnosticsView.Refresh(clearCaches: false);
            else if (typesToUpdate.Length > 0)
                diagnosticsView.RefreshAffectedTypes(typesToUpdate);
        }

        private void CancelPendingDiagnosticsRefresh()
        {
            diagnosticsRefreshSchedule?.Pause();
            diagnosticsRefreshQueued = false;
            pendingDiagnosticsFullRefresh = false;
            pendingDiagnosticsTypes.Clear();
        }

        private void OnWorkspaceGeometryChanged(GeometryChangedEvent evt)
        {
            if (evt.target != this)
                return;
            if (lockedWidth.HasValue)
                return;
            ApplyWorkspaceWidth(evt.newRect.width);
        }

        private void OnWorkspaceKeyDown(KeyDownEvent evt)
        {
            if (evt == null)
                return;

            // Never intercept shortcuts during active IME composition or IMGUI text editing.
            if (!string.IsNullOrEmpty(Input.compositionString))
                return;
            if (!isPaletteOpen && EditorGUIUtility.editingTextField)
                return;

            if (evt.keyCode == KeyCode.K && evt.actionKey)
            {
                if (isPaletteOpen)
                    CloseCommandPalette();
                else
                    OpenCommandPalette();
                evt.StopPropagation();
                return;
            }

            if (isPaletteOpen && evt.keyCode == KeyCode.Escape)
            {
                CloseCommandPalette();
                evt.StopPropagation();
            }
        }

        private void OnPaletteQueryChanged(string nextQuery)
        {
            paletteQueryDirty = true;
            int gen = ++paletteSearchGeneration;
            paletteDebounceSchedule?.Pause();
            paletteDebounceSchedule = schedule.Execute(() =>
            {
                if (disposed || !isPaletteOpen || gen != paletteSearchGeneration)
                    return;
                RefreshPaletteResults(nextQuery);
            }).StartingIn(45);
        }

        private void RefreshPaletteResults(string query, bool preserveSelection = false)
        {
            paletteDebounceSchedule?.Pause();
            string normalizedQuery = query ?? string.Empty;
            bool sameQuery = string.Equals(normalizedQuery, lastExecutedPaletteQuery, StringComparison.Ordinal);
            if (!sameQuery)
                paletteSelectionLostOnCurrentQuery = false;

            DataToolkitGlobalSearchResult prevSelectedItem = null;
            bool hadPreviousSelection = preserveSelection &&
                                        sameQuery &&
                                        paletteSelectedIndex >= 0 &&
                                        paletteSelectedIndex < paletteResults.Count;
            if (hadPreviousSelection)
            {
                prevSelectedItem = paletteResults[paletteSelectedIndex];
            }

            lastExecutedPaletteQuery = normalizedQuery;
            paletteQueryDirty = false;

            var favService = DataToolkitFavoritesRegistry.Current;
            IReadOnlyCollection<string> favGuids = favService?.GetFavoritedGuids();
            var recentEntries = session.GetRecentAssetEntries();
            var matched = session.Index.SearchGlobal(normalizedQuery, favGuids, session.RecentAssetGuids, maxResults: 60, warmMissingTypes: true, recentEntries: recentEntries);

            paletteResults.Clear();
            paletteResults.AddRange(matched);

            int nextSelected = paletteResults.Count > 0 ? 0 : -1;
            if (preserveSelection && sameQuery && paletteSelectionLostOnCurrentQuery)
            {
                // Explicit user selection disappeared on an earlier refresh for this same query;
                // keep unselected across subsequent refreshes until user moves selection or edits query.
                nextSelected = -1;
            }
            else if (hadPreviousSelection && prevSelectedItem != null)
            {
                string prevTypeId = prevSelectedItem.TypeEntry?.TypeId ?? prevSelectedItem.AssetEntry?.TypeId;
                string prevGuid = prevSelectedItem.AssetEntry?.Guid;
                int foundIndex = -1;
                for (int i = 0; i < paletteResults.Count; i++)
                {
                    var candidate = paletteResults[i];
                    if (candidate.Kind != prevSelectedItem.Kind)
                        continue;

                    bool match = prevSelectedItem.Kind == DataToolkitGlobalSearchKind.Asset
                        ? string.Equals(candidate.AssetEntry?.Guid, prevGuid, StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(candidate.AssetEntry?.TypeId, prevTypeId, StringComparison.Ordinal)
                        : string.Equals(candidate.TypeEntry?.TypeId, prevTypeId, StringComparison.Ordinal);
                    if (match)
                    {
                        foundIndex = i;
                        break;
                    }
                }

                if (foundIndex >= 0)
                {
                    nextSelected = foundIndex;
                }
                else if (IsPaletteItemStillValidForQuery(prevSelectedItem, normalizedQuery))
                {
                    // Keep the user's explicit selection pinned even if >60 higher-ranked results arrived mid-warmup.
                    paletteResults.Add(prevSelectedItem);
                    nextSelected = paletteResults.Count - 1;
                }
                else
                {
                    // Never silently hijack selection to index 0 behind the user's back during an async warmup refresh.
                    nextSelected = -1;
                    paletteSelectionLostOnCurrentQuery = true;
                }
            }

            paletteSelectedIndex = nextSelected;
            paletteListView.Rebuild();
            paletteCountLabel.text = $"{paletteResults.Count} 项结果" +
                                     (session.Index.IsWarmupComplete ? string.Empty : $" · 索引 {session.Index.WarmedTypeCount}/{session.Index.Types.Count}");
        }

        private bool IsPaletteItemStillValidForQuery(DataToolkitGlobalSearchResult item, string normalizedQuery)
        {
            if (item == null)
                return false;

            string haystack;
            if (item.Kind == DataToolkitGlobalSearchKind.Type)
            {
                if (item.TypeEntry == null || session.Index.FindType(item.TypeEntry.Type) == null)
                    return false;
                haystack = item.TypeEntry.NormalizedSearchText;
            }
            else
            {
                if (item.AssetEntry == null)
                    return false;
                var liveEntry = session.Index.FindAssetByGuid(item.AssetEntry.Guid, item.AssetEntry.AssetType);
                if (liveEntry == null)
                    return false;
                haystack = liveEntry.NormalizedSearchText;
            }

            string trimmed = (normalizedQuery ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(trimmed))
                return true;

            string[] tokens = trimmed.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                if (haystack.IndexOf(tokens[i], StringComparison.Ordinal) < 0)
                    return false;
            }
            return true;
        }

        internal void HandlePaletteKeyDownForTests(KeyDownEvent evt)
        {
            OnPaletteKeyDown(evt);
        }

        private void OnPaletteKeyDown(KeyDownEvent evt)
        {
            if (!isPaletteOpen || evt == null)
                return;

            // Never intercept Enter/navigation keys while IME composition is active.
            if (!string.IsNullOrEmpty(Input.compositionString))
                return;

            switch (evt.keyCode)
            {
                case KeyCode.Escape:
                    CloseCommandPalette();
                    evt.StopPropagation();
                    break;
                case KeyCode.DownArrow:
                    FlushPendingPaletteQueryIfNeeded();
                    if (paletteResults.Count > 0)
                    {
                        paletteSelectionLostOnCurrentQuery = false;
                        paletteSelectedIndex = paletteSelectedIndex < 0
                            ? 0
                            : (paletteSelectedIndex + 1) % paletteResults.Count;
                        paletteListView.RefreshItems();
                        paletteListView.ScrollToItem(paletteSelectedIndex);
                    }
                    evt.StopPropagation();
                    break;
                case KeyCode.UpArrow:
                    FlushPendingPaletteQueryIfNeeded();
                    if (paletteResults.Count > 0)
                    {
                        paletteSelectionLostOnCurrentQuery = false;
                        paletteSelectedIndex = paletteSelectedIndex < 0
                            ? paletteResults.Count - 1
                            : (paletteSelectedIndex - 1 + paletteResults.Count) % paletteResults.Count;
                        paletteListView.RefreshItems();
                        paletteListView.ScrollToItem(paletteSelectedIndex);
                    }
                    evt.StopPropagation();
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    FlushPendingPaletteQueryIfNeeded();
                    if (paletteSelectedIndex >= 0 && paletteSelectedIndex < paletteResults.Count)
                        ActivatePaletteIndex(paletteSelectedIndex);
                    evt.StopPropagation();
                    break;
            }
        }

        private void ActivatePaletteIndex(int index)
        {
            if (index < 0 || index >= paletteResults.Count)
                return;

            var chosen = paletteResults[index];
            CloseCommandPalette();

            if (chosen.Kind == DataToolkitGlobalSearchKind.Type && chosen.TypeEntry != null)
            {
                session.SelectType(chosen.TypeEntry.Type);
                if (responsiveTier == DataToolkitResponsiveTier.Narrow)
                    SetNarrowStep(1);
            }
            else if (chosen.AssetEntry != null)
            {
                session.SelectAssetEntry(chosen.AssetEntry, switchToTypeRail: true);
                if (responsiveTier == DataToolkitResponsiveTier.Narrow)
                    SetNarrowStep(2);
            }
        }

        private Object LoadAssetEntryObject(DataToolkitAssetEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.AssetPath))
                return null;

            string path = !string.IsNullOrEmpty(entry.Guid)
                ? AssetDatabase.GUIDToAssetPath(entry.Guid)
                : entry.AssetPath;
            if (string.IsNullOrEmpty(path))
                path = entry.AssetPath;

            if (entry.AssetType != null)
            {
                var typed = AssetDiscoveryService.LoadFirstAssetOfType(path, entry.AssetType);
                if (typed != null)
                    return typed;
            }

            return AssetDatabase.LoadMainAssetAtPath(path);
        }

        internal string DuplicateAssetEntry(DataToolkitAssetEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.AssetPath))
                return null;

            string sourcePath = !string.IsNullOrEmpty(entry.Guid)
                ? AssetDatabase.GUIDToAssetPath(entry.Guid)
                : entry.AssetPath;
            if (string.IsNullOrEmpty(sourcePath))
                sourcePath = entry.AssetPath;

            var mainObj = AssetDatabase.LoadMainAssetAtPath(sourcePath);
            if (mainObj == null || (entry.AssetType != null && !entry.AssetType.IsInstanceOfType(mainObj)))
                return null;

            string destPath = AssetDatabase.GenerateUniqueAssetPath(sourcePath);
            if (string.IsNullOrEmpty(destPath) || !AssetDatabase.CopyAsset(sourcePath, destPath))
                return null;

            session.RefreshCaches();
            session.SelectAssetByPath(destPath);
            ShowToast($"已创建副本：{Path.GetFileNameWithoutExtension(destPath)}");
            return destPath;
        }

        private void ShowAssetContextMenu(DataToolkitAssetEntry entry)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("在 Project 窗口定位 (Ping)"), false, () =>
            {
                var obj = LoadAssetEntryObject(entry);
                if (obj != null)
                    EditorGUIUtility.PingObject(obj);
            });
            menu.AddItem(new GUIContent("在独立 Inspector 窗口打开"), false, () =>
            {
                var obj = LoadAssetEntryObject(entry);
                if (obj != null)
                    EditorUtility.OpenPropertyEditor(obj);
            });

            var mainObj = !string.IsNullOrEmpty(entry.AssetPath)
                ? AssetDatabase.LoadMainAssetAtPath(entry.AssetPath)
                : null;
            bool canDuplicate = mainObj != null && (entry.AssetType == null || entry.AssetType.IsInstanceOfType(mainObj));
            if (canDuplicate)
                menu.AddItem(new GUIContent("创建资产副本 (Duplicate)"), false, () => DuplicateAssetEntry(entry));
            else
                menu.AddDisabledItem(new GUIContent("创建资产副本 (Duplicate)"));

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("复制资产路径"), false, () =>
            {
                EditorGUIUtility.systemCopyBuffer = entry.AssetPath;
                ShowToast("已复制路径");
            });
            if (!string.IsNullOrEmpty(entry.Guid))
            {
                menu.AddItem(new GUIContent("复制 GUID"), false, () =>
                {
                    EditorGUIUtility.systemCopyBuffer = entry.Guid;
                    ShowToast("已复制 GUID");
                });
            }
            menu.AddItem(new GUIContent("在资源管理器中显示"), false, () =>
            {
                if (!string.IsNullOrEmpty(entry.AssetPath))
                    EditorUtility.RevealInFinder(entry.AssetPath);
            });
            if (session.CanFavoriteEntry(entry))
            {
                bool fav = session.IsAssetFavorited(entry.Guid);
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent(fav ? "移出个人收藏夹" : "加入个人收藏夹"), fav, () => session.ToggleFavorite(entry));
            }
            menu.ShowAsContext();
        }

        private static bool IsInsideButton(VisualElement element)
        {
            return element is Button || element?.GetFirstAncestorOfType<Button>() != null;
        }

        private static void ApplyBadgeTone(Label badge, ZeTone tone)
        {
            badge.EnableInClassList("ze-badge--accent", tone == ZeTone.Accent);
            badge.EnableInClassList("ze-badge--info", tone == ZeTone.Info);
            badge.EnableInClassList("ze-badge--success", tone == ZeTone.Success);
            badge.EnableInClassList("ze-badge--warning", tone == ZeTone.Warning);
            badge.EnableInClassList("ze-badge--danger", tone == ZeTone.Danger);
        }
    }
}
