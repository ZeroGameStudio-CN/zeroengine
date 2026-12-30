using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private const string DashboardStylePath = "Packages/com.zerogamestudio.zeroengine.authoring/Editor/Dashboard/ZeDashboard.uss";
        private static StyleSheet _dashboardSheet;
        private static bool _dashboardSheetResolved;

        private bool _hostInitialized, _hostSyncQueued, _isSyncingHost, _resyncRequested;
        private int _panelActivationGeneration;
        private bool _isDraggingSidebarSplitter;
        private float _splitterDragStartScreenX, _splitterDragStartWidth;

        // Native UITK Shell Elements (zero IMGUIContainer chrome; single lazy fallback for IMGUI panels)
        private ZeSegmentedControl _pageSwitch;
        private Button _favQuickBtn, _healthPillBtn, _pinToggleBtn, _contextToggleBtn;
        private Button _expandAllBtn, _collapseAllBtn, _resetOrderBtn;
        private VisualElement _bodyHost, _loadingHost, _homeHost, _sidebarHost, _sidebarSplitter, _sidebarScopeBar;
        private VisualElement _contentColumn, _contentAndSideDrawerRow, _panelColumn;
        private VisualElement _topContextDrawer, _sideContextDrawer, _emptyHomeHost;
        private VisualElement _panelHeaderBar, _routeBannerBar, _routeWarningHost, _panelMetaBadges;
        private VisualElement _nativePanelShell, _nativePanelViewport;
        private ScrollView _systemScrollView, _sidebarScrollView;
        private ZeSearchBar _sidebarSearchBar;
        private Label _panelTitleLabel, _routeSourceLabel;
        private IMGUIContainer _legacyPanelContainer;

        private IEditorWorkspaceVisualElementPanel _mountedNativePanel;
        private VisualElement _mountedNativeView;
        private string _sidebarRenderedKey = string.Empty, _renderedContextKey = string.Empty, _systemPageRenderedKey = string.Empty;

        private void CreateGUI()
        {
            BuildDashboardHostView();
            SyncDashboardHostState();
            rootVisualElement?.schedule.Execute(() =>
            {
                if (this == null) return;
                if (!_hasDrawnShell)
                {
                    _hasDrawnShell = true;
                    if (_deferRestoredPanelActivation || _catalogRefreshQueued) QueueHostStateSync();
                }
                if (_focusSearch) { _sidebarSearchBar?.FocusInput(); _focusSearch = false; }
            });
        }

        private static void AttachDashboardStyles(VisualElement root)
        {
            ZeTheme.Attach(root);
            if (!_dashboardSheetResolved)
            {
                _dashboardSheetResolved = true;
                _dashboardSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(DashboardStylePath);
                if (_dashboardSheet == null)
                    foreach (var g in AssetDatabase.FindAssets("ZeDashboard t:StyleSheet"))
                    {
                        var p = AssetDatabase.GUIDToAssetPath(g);
                        if (!string.IsNullOrEmpty(p) && p.EndsWith("ZeDashboard.uss", StringComparison.OrdinalIgnoreCase) &&
                            (_dashboardSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(p)) != null) break;
                    }
            }
            if (_dashboardSheet != null && !root.styleSheets.Contains(_dashboardSheet)) root.styleSheets.Add(_dashboardSheet);
        }

        private void BuildDashboardHostView()
        {
            VisualElement root = rootVisualElement;
            if (root == null) return;

            UnmountNativeWorkspaceView();
            root.Clear();
            AttachDashboardStyles(root);
            root.AddToClassList("ze-dash-root");
            root.Add(BuildTopBar());

            _bodyHost = MakeEl("ze-dashboard-body", "ze-dash-body");
            root.Add(_bodyHost);

            _loadingHost = new VisualElement { name = "ze-dashboard-loading", style = { flexGrow = 1f, paddingLeft = 16, paddingRight = 16, paddingTop = 16 } };
            _loadingHost.Add(new ZeNoticeBanner("载入中", DashboardText.LoadingCatalog, ZeTone.Info));
            _bodyHost.Add(_loadingHost);

            _systemScrollView = new ScrollView(ScrollViewMode.Vertical) { name = "ze-dashboard-system", horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            _systemScrollView.AddToClassList("ze-dash-system");
            _bodyHost.Add(_systemScrollView);

            _homeHost = MakeEl("ze-dashboard-home", "ze-dash-home");
            _homeHost.Add(BuildSidebar());
            _homeHost.Add(BuildSplitter());
            _homeHost.Add(BuildContentColumn());
            _bodyHost.Add(_homeHost);

            _sidebarSearchBar?.BindShortcut(root);
            root.RegisterCallback<GeometryChangedEvent>(_ => UpdateHostResponsiveLayout());
            _hostInitialized = true;
            _sidebarRenderedKey = _renderedContextKey = _systemPageRenderedKey = string.Empty;
        }

        private VisualElement BuildTopBar()
        {
            var bar = MakeEl("ze-dashboard-top-chrome", "ze-dash-topbar");
            var left = MakeEl(null, "ze-dash-topbar__left");
            var icon = MakeEl(null, "ze-dash-brand-icon"); icon.Add(new ZeIcon(ZeIconType.Layers, 13f));
            left.Add(icon); left.Add(MakeLbl(DashboardText.WindowTitle, "ze-dash-brand-title"));

            var center = MakeEl(null, "ze-dash-topbar__center");
            _pageSwitch = new ZeSegmentedControl(new[] { DashboardText.Home, DashboardText.System }, _page);
            _pageSwitch.SelectionChanged += idx => { if (idx == _page) return; _page = idx; _showContext = false; SaveViewState(); QueueHostStateSync(); };
            center.Add(_pageSwitch);

            var right = MakeEl(null, "ze-dash-topbar__right");
            _favQuickBtn = MakePillBtn("★ 收藏", "快速切换到常用收藏面板（Alt+Shift+F 可呼出快捷浮窗）", JumpToFavoritesPanel);
            _healthPillBtn = MakePillBtn(string.Empty, string.Empty, () => { _page = 1; _pageSwitch?.SetSelectedIndex(1, false); _showContext = false; SaveViewState(); QueueHostStateSync(); });
            right.Add(_favQuickBtn); right.Add(_healthPillBtn); right.Add(MakeIconBtn(ZeIconType.Refresh, DashboardText.RefreshTooltip, InvalidateAndQueueCatalogRefresh));
            bar.Add(left); bar.Add(center); bar.Add(right);
            return bar;
        }

        private VisualElement BuildSidebar()
        {
            _sidebarHost = MakeEl("ze-dashboard-sidebar", "ze-dash-sidebar");
            var hdr = MakeEl(null, "ze-dash-sidebar__hdr");
            hdr.Add(MakeLbl(DashboardText.WorkspaceNavigation, "ze-dash-sidebar__title"));
            var tools = MakeEl(null, "ze-dash-sidebar__tools");
            _expandAllBtn = MakeIconBtn(ZeIconType.ChevronDown, DashboardText.ExpandAllGroupsTooltip, () =>
            { DashboardWorkspaceFoldout.SetAll(_collapsedWorkspaceModules, _orderedWorkspaceModules.Select(m => m.ModuleId), true); SaveViewState(); RebuildSidebarItems(force: true); });
            _collapseAllBtn = MakeIconBtn(ZeIconType.ChevronRight, DashboardText.CollapseAllGroupsTooltip, () =>
            { DashboardWorkspaceFoldout.SetAll(_collapsedWorkspaceModules, _orderedWorkspaceModules.Select(m => m.ModuleId), false); SaveViewState(); RebuildSidebarItems(force: true); });
            _resetOrderBtn = MakeIconBtn(ZeIconType.Undo, DashboardText.ResetOrderTooltip, () =>
            { _workspaceModuleOrder.Clear(); _workspacePanelOrder.Clear(); RebuildWorkspacePanelOrder(); SaveViewState(); RebuildSidebarItems(force: true); });
            tools.Add(_expandAllBtn); tools.Add(_collapseAllBtn); tools.Add(_resetOrderBtn);
            hdr.Add(tools);
            _sidebarHost.Add(hdr);

            var searchWrap = MakeEl(null, "ze-dash-sidebar__search");
            _sidebarSearchBar = new ZeSearchBar(DashboardText.SearchPlaceholder);
            _sidebarSearchBar.SetValueWithoutNotify(_search ?? string.Empty);
            _sidebarSearchBar.QueryChanged += q =>
            {
                string next = q ?? string.Empty;
                if (string.Equals(_search, next, StringComparison.Ordinal)) return;
                _search = next; _workspaceViewDirty = true; QueueHostStateSync();
            };
            searchWrap.Add(_sidebarSearchBar);
            _sidebarHost.Add(searchWrap);

            _sidebarScopeBar = MakeEl(null, "ze-dash-scope-bar");
            _sidebarHost.Add(_sidebarScopeBar);

            _sidebarScrollView = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            _sidebarScrollView.AddToClassList("ze-dash-sidebar__scroll");
            _sidebarHost.Add(_sidebarScrollView);
            return _sidebarHost;
        }

        private VisualElement BuildSplitter()
        {
            _sidebarSplitter = new VisualElement { name = "ze-dashboard-sidebar-splitter", tooltip = DashboardText.ResizeWorkspaceNavigationTooltip };
            _sidebarSplitter.AddToClassList("ze-dash-splitter");
            _sidebarSplitter.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.clickCount >= 2) { _workspaceSidebarWidth = DashboardViewState.DefaultWorkspaceSidebarWidth; SaveViewState(); UpdateHostResponsiveLayout(); evt.StopPropagation(); return; }
                _isDraggingSidebarSplitter = true; _splitterDragStartScreenX = evt.position.x;
                _splitterDragStartWidth = CalculateWorkspaceSplitLayout(GetHostWindowWidth(), _workspaceSidebarWidth).SidebarWidth;
                _sidebarSplitter.AddToClassList("ze-dash-splitter--active"); _sidebarSplitter.CapturePointer(evt.pointerId); evt.StopPropagation();
            });
            _sidebarSplitter.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!_isDraggingSidebarSplitter) return;
                _workspaceSidebarWidth = Mathf.Clamp(_splitterDragStartWidth + (evt.position.x - _splitterDragStartScreenX), WorkspaceSidebarMinWidth, WorkspaceSidebarMaxWidth);
                UpdateHostResponsiveLayout(); evt.StopPropagation();
            });
            Action endDrag = () => { if (!_isDraggingSidebarSplitter) return; _isDraggingSidebarSplitter = false; _sidebarSplitter.RemoveFromClassList("ze-dash-splitter--active"); SaveViewState(); UpdateHostResponsiveLayout(); };
            _sidebarSplitter.RegisterCallback<PointerUpEvent>(evt => { if (_sidebarSplitter.HasPointerCapture(evt.pointerId)) _sidebarSplitter.ReleasePointer(evt.pointerId); endDrag(); evt.StopPropagation(); });
            _sidebarSplitter.RegisterCallback<PointerCaptureOutEvent>(_ => endDrag());
            return _sidebarSplitter;
        }

        private VisualElement BuildContentColumn()
        {
            _contentColumn = MakeEl("ze-dashboard-content-column", "ze-dash-content-col");
            _topContextDrawer = MakeEl("ze-dashboard-top-context", "ze-dash-context"); _topContextDrawer.AddToClassList("ze-dash-context--top");
            _contentColumn.Add(_topContextDrawer);

            _contentAndSideDrawerRow = MakeEl("ze-dashboard-content-row", "ze-dash-content-row");
            _panelColumn = MakeEl("ze-dashboard-panel-column", "ze-dash-panel-col");
            _contentAndSideDrawerRow.Add(_panelColumn);
            _contentColumn.Add(_contentAndSideDrawerRow);

            _routeBannerBar = MakeEl(null, "ze-dash-route-bar");
            _routeSourceLabel = MakeLbl(string.Empty, "ze-dash-route-text");
            _routeBannerBar.Add(_routeSourceLabel); _routeBannerBar.Add(ZeTheme.CreateButton("← 返回项目功能", ReturnToRouteSource, ZeButtonVariant.Secondary, small: true));
            _panelColumn.Add(_routeBannerBar);

            _panelHeaderBar = MakeEl("ze-dashboard-native-header", "ze-dash-panel-hdr");
            var hdrLeft = MakeEl(null, "ze-dash-panel-hdr__left");
            _panelTitleLabel = MakeLbl(string.Empty, "ze-dash-panel-hdr__title"); hdrLeft.Add(_panelTitleLabel);
            _panelMetaBadges = MakeEl(null, "ze-dash-panel-hdr__right");
            _pinToggleBtn = MakePillBtn("☆ " + DashboardText.PinPanel, DashboardText.PinPanelTooltip, () => { if (!string.IsNullOrEmpty(_selectedPanelFullId)) TogglePinWorkspacePanel(_selectedPanelFullId); });
            _contextToggleBtn = MakePillBtn(DashboardText.Context, DashboardText.ContextTooltip, ToggleContextDrawer);
            var hdrRight = MakeEl(null, "ze-dash-panel-hdr__right");
            hdrRight.Add(_panelMetaBadges); hdrRight.Add(_pinToggleBtn); hdrRight.Add(_contextToggleBtn);
            _panelHeaderBar.Add(hdrLeft); _panelHeaderBar.Add(hdrRight);
            _panelColumn.Add(_panelHeaderBar);

            _routeWarningHost = new VisualElement { style = { paddingLeft = 12, paddingRight = 12, paddingTop = 6 } };
            _panelColumn.Add(_routeWarningHost);

            _emptyHomeHost = new VisualElement { name = "ze-dashboard-empty-home", style = { flexGrow = 1f, paddingLeft = 16, paddingRight = 16, paddingTop = 16 } };
            _panelColumn.Add(_emptyHomeHost);

            _legacyPanelContainer = new IMGUIContainer(OnLegacyPanelGUI) { name = "ze-dashboard-legacy-panel" };
            _legacyPanelContainer.AddToClassList("ze-dash-legacy-host");
            _panelColumn.Add(_legacyPanelContainer);

            _nativePanelShell = MakeEl("ze-dashboard-native-shell", "ze-dash-native-shell");
            _nativePanelViewport = MakeEl("ze-dashboard-native-viewport", "ze-dash-native-viewport");
            _nativePanelViewport.RegisterCallback<GeometryChangedEvent>(evt => { if (_activePanelContext != null && evt.newRect.width > 0.5f) _activePanelContext.AvailableWidth = evt.newRect.width; });
            _nativePanelShell.Add(_nativePanelViewport);
            _panelColumn.Add(_nativePanelShell);

            _sideContextDrawer = MakeEl("ze-dashboard-side-context", "ze-dash-context"); _sideContextDrawer.style.width = ContextDrawerWidth;
            _contentAndSideDrawerRow.Add(_sideContextDrawer);
            return _contentColumn;
        }

        private void JumpToFavoritesPanel()
        {
            var fav = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).FirstOrDefault(p => p.Id == "favorites");
            if (fav != null) { _page = 0; SelectWorkspacePanel(fav.FullId); }
        }

        private void ReturnToRouteSource()
        {
            if (_workspaceRouteSource == null) return;
            var ret = new EditorWorkspaceRoute(_workspaceRouteSource.ModuleId, _workspaceRouteSource.PanelId, _workspaceRouteSource.SubrouteId);
            _workspaceRouteSource = null; _workspaceRouteMessage = string.Empty;
            TryShowWorkspaceRouteInternal(ret);
        }

        private void ToggleContextDrawer()
        {
            if (_showContext) { _showContext = false; SaveViewState(); UpdateHostResponsiveLayout(); return; }
            if (_activePanelDescriptor != null && _workspacePanelsById.TryGetValue(_activePanelDescriptor.FullId, out var v)) OpenContext(v.Module, null, v.Panel);
        }

        private void OnLegacyPanelGUI() { EditorUiStyles.EnsureCurrent(); DrawLegacyWorkspaceContent(_catalog.VisibleWorkspaceModules); }

        private void QueueHostStateSync()
        {
            if (!_hostInitialized) return;
            if (_isSyncingHost) { _resyncRequested = true; return; }
            if (Event.current == null) { SyncDashboardHostState(); return; }
            if (_hostSyncQueued) return;
            _hostSyncQueued = true;
            Action run = () => { _hostSyncQueued = false; if (this != null) SyncDashboardHostState(); };
            if (rootVisualElement != null) rootVisualElement.schedule.Execute(run);
            else EditorApplication.delayCall += () => run();
        }

        internal void SyncDashboardHostState()
        {
            if (!_hostInitialized) return;
            if (_isSyncingHost) { _resyncRequested = true; return; }
            _isSyncingHost = true;
            try
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                int iterations = 0;
                do
                {
                    string beforeFull = _selectedPanelFullId ?? string.Empty;
                    string beforeKey = beforeFull + "#" + (_pendingWorkspaceRoute?.SubrouteId ?? string.Empty);
                    _resyncRequested = false;
                    SyncDashboardHostStateOnce();
                    iterations++;
                    if (_resyncRequested)
                    {
                        string afterFull = _selectedPanelFullId ?? string.Empty;
                        if (!string.IsNullOrEmpty(afterFull) && _failedWorkspacePanels.Contains(afterFull)) continue;
                        string afterKey = afterFull + "#" + (_pendingWorkspaceRoute?.SubrouteId ?? string.Empty);
                        if (!string.IsNullOrEmpty(beforeFull)) visited.Add(beforeKey);
                        if ((!string.IsNullOrEmpty(afterFull) && visited.Contains(afterKey)) || iterations >= 8)
                        {
                            var loopDesc = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).FirstOrDefault(p => p.FullId == afterFull) ?? _activePanelDescriptor;
                            if (!string.IsNullOrEmpty(beforeFull)) _failedWorkspacePanels.Add(beforeFull);
                            RecordWorkspaceFailureForDescriptor(loopDesc, "workspace-panel-redirect-loop", new InvalidOperationException($"Workspace panel redirect loop detected ({beforeKey} -> {afterKey})."));
                            DeactivateWorkspacePanel();
                            SetDisplay(_nativePanelShell, false); SetDisplay(_legacyPanelContainer, true); _legacyPanelContainer.MarkDirtyRepaint();
                            _resyncRequested = false; break;
                        }
                    }
                }
                while (_resyncRequested && iterations < 8);
            }
            finally { _isSyncingHost = false; }
        }

        private void SyncDashboardHostStateOnce()
        {
            UpdateTopBarState();
            bool coldLoading = _catalogLoading && _catalog.Modules.Count == 0 && _catalog.InstalledPackages.Count == 0;
            SetDisplay(_loadingHost, coldLoading);
            SetDisplay(_systemScrollView, !coldLoading && _page != 0);
            SetDisplay(_homeHost, !coldLoading && _page == 0);

            if (coldLoading) { DeactivateWorkspacePanel(); return; }
            if (_page != 0) { DeactivateWorkspacePanel(); RebuildSystemPageIfDirty(); return; }

            EnsureWorkspaceViewCache();
            ResolveWorkspaceSelection();
            RebuildSidebarItems(force: false);
            UpdateHostResponsiveLayout();

            if (string.IsNullOrEmpty(_selectedPanelFullId)) { DeactivateWorkspacePanel(); ShowEmptyHomeState(); return; }
            SetDisplay(_emptyHomeHost, false);

            var descriptor = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).FirstOrDefault(p => string.Equals(p.FullId, _selectedPanelFullId, StringComparison.Ordinal));
            if (descriptor == null) { DeactivateWorkspacePanel(); ShowEmptyHomeState(); return; }

            UpdatePanelHeader(descriptor);
            bool blocked = !IsAvailable(descriptor) || _failedWorkspacePanels.Contains(descriptor.FullId) || (_deferRestoredPanelActivation && !_hasDrawnShell);
            if (blocked)
            {
                if (!IsAvailable(descriptor) || _failedWorkspacePanels.Contains(descriptor.FullId)) DeactivateWorkspacePanel();
                SetDisplay(_nativePanelShell, false); SetDisplay(_legacyPanelContainer, true); _legacyPanelContainer.MarkDirtyRepaint();
                return;
            }

            if (EnsureActiveWorkspacePanel(descriptor))
            {
                bool mountedNative = _activePanel is IEditorWorkspaceVisualElementPanel nativePanel
                    ? EnsureNativeWorkspaceViewMounted(nativePanel, _activePanelContext) : UnmountAndReturnFalse();
                if (_activePanel != null) ApplyPendingWorkspaceRoute();
                UpdatePanelHeader(descriptor);
                bool showNative = mountedNative && _activePanel != null && _mountedNativeView != null;
                SetDisplay(_nativePanelShell, showNative); SetDisplay(_legacyPanelContainer, !showNative);
                if (!showNative) _legacyPanelContainer.MarkDirtyRepaint();
            }
            else { UnmountNativeWorkspaceView(); SetDisplay(_nativePanelShell, false); SetDisplay(_legacyPanelContainer, true); _legacyPanelContainer.MarkDirtyRepaint(); }
        }

        private bool UnmountAndReturnFalse() { UnmountNativeWorkspaceView(); return false; }

        private void ShowEmptyHomeState()
        {
            SetDisplay(_panelHeaderBar, false); SetDisplay(_routeBannerBar, false); SetDisplay(_routeWarningHost, false);
            SetDisplay(_emptyHomeHost, true); SetDisplay(_legacyPanelContainer, false); SetDisplay(_nativePanelShell, false);
            _emptyHomeHost.Clear();
            _emptyHomeHost.Add(new ZeEmptyState(HasWorkspaceSearch ? "没有匹配的工作区面板" : "暂无工作区面板",
                HasWorkspaceSearch ? DashboardText.NoWorkspaceSearchResults : DashboardText.NoWorkspacePanels, ZeIconType.Search));
        }

        private void UpdateTopBarState()
        {
            _pageSwitch?.SetSelectedIndex(_page, notify: false);
            int issues = _catalog.Diagnostics.Count + _runtimeDiagnostics.Count;
            if (_healthPillBtn != null)
            {
                _healthPillBtn.text = issues == 0 ? "● 正常" : $"● {issues} 项问题";
                _healthPillBtn.tooltip = issues == 0 ? DashboardText.HealthyDescription : DashboardText.GoToDiagnosticsTooltip;
                _healthPillBtn.EnableInClassList("ze-dash-pill-btn--ok", issues == 0);
                _healthPillBtn.EnableInClassList("ze-dash-pill-btn--warn", issues > 0);
            }
            if (_favQuickBtn != null)
            {
                bool hasFav = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).Any(p => p.Id == "favorites");
                SetDisplay(_favQuickBtn, hasFav);
                _favQuickBtn.EnableInClassList("ze-dash-pill-btn--active", _page == 0 && _selectedPanelFullId.EndsWith("/favorites", StringComparison.Ordinal));
            }
        }

        private void UpdatePanelHeader(DashboardPanel descriptor)
        {
            bool hasRouteSrc = _workspaceRouteSource != null;
            SetDisplay(_routeBannerBar, hasRouteSrc);
            if (hasRouteSrc) _routeSourceLabel.text = "来源：" + _workspaceRouteSource.DisplayName;

            SetDisplay(_panelHeaderBar, descriptor != null);
            if (descriptor == null) return;
            _panelTitleLabel.text = descriptor.DisplayName;
            _panelMetaBadges.Clear();
            var module = _catalog.VisibleWorkspaceModules.FirstOrDefault(m => string.Equals(m.ModuleId, descriptor.ModuleId, StringComparison.Ordinal));
            if (module != null)
            {
                var origin = ResolveWorkspacePanelOrigin(module, descriptor, _catalog.InstalledPackages);
                _panelMetaBadges.Add(MakeOriginTag(origin.LongLabel, origin.Tooltip, origin.ShortLabel == "ZE"));
            }
            if (descriptor.Safety != DashboardEntrySafety.Navigation)
            {
                var safetyBadge = new Label(SafetyLabel(descriptor.Safety)) { tooltip = SafetyTooltip(descriptor.Safety), enableRichText = false };
                safetyBadge.AddToClassList("ze-dash-safety-pill");
                safetyBadge.AddToClassList(descriptor.Safety == DashboardEntrySafety.Destructive ? "ze-dash-safety--danger" :
                    descriptor.Safety == DashboardEntrySafety.ProjectWrite ? "ze-dash-safety--write" : "ze-dash-safety--ro");
                _panelMetaBadges.Add(safetyBadge);
            }
            if (_pinToggleBtn != null)
            {
                bool pinned = IsPanelPinned(descriptor.FullId);
                _pinToggleBtn.text = pinned ? "★ " + DashboardText.UnpinPanel : "☆ " + DashboardText.PinPanel;
                _pinToggleBtn.tooltip = pinned ? DashboardText.UnpinPanelTooltip : DashboardText.PinPanelTooltip;
                _pinToggleBtn.EnableInClassList("ze-dash-pill-btn--pin", pinned);
            }
            _contextToggleBtn?.EnableInClassList("ze-dash-pill-btn--active", _showContext);

            _routeWarningHost.Clear();
            bool hasWarn = !string.IsNullOrEmpty(_workspaceRouteMessage);
            SetDisplay(_routeWarningHost, hasWarn);
            if (hasWarn) _routeWarningHost.Add(new ZeNoticeBanner("路由提示", _workspaceRouteMessage, ZeTone.Warning));
        }

        private void RebuildScopeBar(int pinnedCount, string projectScopeLabel, bool hasZe)
        {
            if (_sidebarScopeBar == null) return;
            _sidebarScopeBar.Clear();
            bool hasProj = !string.IsNullOrEmpty(projectScopeLabel);
            if ((_sidebarScopeFilter == 2 && !hasProj) || (_sidebarScopeFilter == 3 && !(hasProj && hasZe))) _sidebarScopeFilter = 0;

            AddScopeChip(DashboardText.ScopeAll, 0, isPin: false);
            AddScopeChip(pinnedCount > 0 ? $"{DashboardText.ScopePinned} {pinnedCount}" : DashboardText.ScopePinned, 1, isPin: true);
            if (hasProj && hasZe) { AddScopeChip(projectScopeLabel, 2, isPin: false); AddScopeChip(DashboardText.ScopeZeroEngine, 3, isPin: false); }
        }

        private void AddScopeChip(string label, int scopeVal, bool isPin)
        {
            var btn = new Button(() =>
            {
                if (_sidebarScopeFilter == scopeVal) return;
                _sidebarScopeFilter = scopeVal; SaveViewState(); RebuildSidebarItems(force: true);
            }) { text = label, enableRichText = false };
            btn.AddToClassList("ze-dash-scope-chip");
            if (isPin) btn.AddToClassList("ze-dash-scope-chip--pin");
            if (_sidebarScopeFilter == scopeVal) btn.AddToClassList("ze-dash-scope-chip--active");
            _sidebarScopeBar.Add(btn);
        }

        private void RebuildSidebarItems(bool force)
        {
            if (_sidebarScrollView == null) return;
            bool searchActive = HasWorkspaceSearch;
            _expandAllBtn?.SetEnabled(!searchActive && _orderedWorkspaceModules.Length > 0);
            _collapseAllBtn?.SetEnabled(!searchActive && _orderedWorkspaceModules.Length > 0);
            _resetOrderBtn?.SetEnabled(_workspaceModuleOrder.Count > 0 || _workspacePanelOrder.Count > 0);

            string key = $"{_selectedPanelFullId}|{searchActive}|{_search}|{_sidebarScopeFilter}|{_orderedWorkspacePanels.Length}|{string.Join(",", _pinnedPanels)}|{string.Join(",", _recentPanels)}|{string.Join(",", _collapsedWorkspaceModules)}|{string.Join(",", _workspaceModuleOrder)}|{string.Join(",", _workspacePanelOrder)}";
            if (!force && key == _sidebarRenderedKey) return;
            _sidebarRenderedKey = key;

            var visById = _visibleWorkspacePanels.ToDictionary(v => v.Panel.FullId, StringComparer.Ordinal);
            var pinnedViews = _pinnedPanels.Where(visById.ContainsKey).Select(id => visById[id]).ToArray();
            DetectSidebarOriginScopes(out string projLabel, out bool hasZe);
            RebuildScopeBar(pinnedViews.Length, projLabel, hasZe);
            _sidebarScrollView.Clear();

            if (AddQuickSections(visById, pinnedViews, searchActive)) return;

            int groupIdx = 0;
            foreach (var mv in _visibleWorkspaceModuleViews)
                if (AddSidebarModuleGroup(mv, groupIdx, searchActive)) groupIdx++;
        }

        private void DetectSidebarOriginScopes(out string projLabel, out bool hasZe)
        {
            projLabel = null; hasZe = false;
            foreach (var v in _orderedWorkspacePanels)
            {
                var o = ResolveWorkspacePanelOrigin(v.Module, v.Panel, _catalog.InstalledPackages);
                if (o.ShortLabel == "ZE") hasZe = true;
                else if (projLabel == null && !string.IsNullOrEmpty(o.ShortLabel)) projLabel = o.ShortLabel;
            }
        }

        private bool AddQuickSections(Dictionary<string, WorkspacePanelView> visById, WorkspacePanelView[] pinnedViews, bool searchActive)
        {
            if (_sidebarScopeFilter == 0 || _sidebarScopeFilter == 1)
            {
                if (pinnedViews.Length > 0)
                    _sidebarScrollView.Add(BuildQuickSection(DashboardText.PinnedSection, ZeIconType.StarFilled, pinnedViews, isPinnedSection: true));
                else if (_sidebarScopeFilter == 1)
                    _sidebarScrollView.Add(MakeLbl(DashboardText.EmptyPinnedHint, "ze-dash-empty-pin"));
                if (_sidebarScopeFilter == 1) return true;
            }
            if (_sidebarScopeFilter == 0 && !searchActive)
            {
                var recentViews = _recentPanels.Where(id => !IsPanelPinned(id) && visById.ContainsKey(id)).Take(4).Select(id => visById[id]).ToArray();
                if (recentViews.Length > 0)
                    _sidebarScrollView.Add(BuildQuickSection(DashboardText.RecentSection, ZeIconType.Clock, recentViews, isPinnedSection: false));
            }
            return false;
        }

        private bool AddSidebarModuleGroup(WorkspaceModuleView mv, int groupIdx, bool searchActive)
        {
            var modOrigin = ResolveWorkspaceModuleOrigin(mv.Module, _catalog.InstalledPackages);
            var panels = mv.Panels.Where(pv => MatchesScope(ResolveWorkspacePanelOrigin(mv.Module, pv.Panel, _catalog.InstalledPackages))).ToArray();
            if (panels.Length == 0) return false;

            bool expanded = DashboardWorkspaceFoldout.IsExpanded(_collapsedWorkspaceModules, mv.Module.ModuleId, searchActive);
            var hdr = new VisualElement { tooltip = DashboardText.WorkspaceGroupTooltip(mv.Module.Description, searchActive) };
            hdr.AddToClassList("ze-dash-mod-hdr");
            if (groupIdx == 0 && _sidebarScrollView.childCount == 0) hdr.AddToClassList("ze-dash-mod-hdr--first");

            var dragHandle = MakeLbl("≡", "ze-dash-drag-handle"); dragHandle.tooltip = DashboardText.ReorderWorkspaceModulesTooltip;
            var chev = new ZeIcon(expanded ? ZeIconType.ChevronDown : ZeIconType.ChevronRight, 11f); chev.AddToClassList("ze-dash-mod-chev");
            var dot = MakeEl(null, "ze-dash-mod-dot");
            int colorSlot = groupIdx % 6;
            if (colorSlot > 0) dot.AddToClassList("ze-dash-mod-dot--" + colorSlot);
            hdr.Add(dragHandle); hdr.Add(chev); hdr.Add(dot);
            hdr.Add(MakeLbl(mv.Module.DisplayName, "ze-dash-mod-name"));
            hdr.Add(MakeOriginTag(modOrigin.ShortLabel, modOrigin.Tooltip, modOrigin.ShortLabel == "ZE"));
            hdr.Add(MakeLbl(panels.Length.ToString(), "ze-dash-mod-cnt"));

            string mid = mv.Module.ModuleId;
            hdr.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0 || searchActive) return;
                if (_collapsedWorkspaceModules.Contains(mid)) _collapsedWorkspaceModules.Remove(mid); else _collapsedWorkspaceModules.Add(mid);
                SaveViewState(); RebuildSidebarItems(force: true);
            });
            BindSidebarDrag(dragHandle, hdr, WorkspaceModuleDragDataKey, mid, ReorderWorkspaceModule);
            _sidebarScrollView.Add(hdr);

            if (expanded)
                foreach (var pv in panels) _sidebarScrollView.Add(BuildPanelRow(pv, modOrigin, isQuickRow: false));
            return true;
        }

        private VisualElement BuildQuickSection(string title, ZeIconType icon, WorkspacePanelView[] views, bool isPinnedSection)
        {
            var box = MakeEl(null, "ze-dash-quick-sec");
            if (isPinnedSection) box.AddToClassList("ze-dash-quick-sec--pin");
            var hdr = MakeEl(null, "ze-dash-quick-hdr");
            var ic = new ZeIcon(icon, 11f); ic.AddToClassList("ze-dash-quick-icon");
            if (!isPinnedSection) ic.AddToClassList("ze-dash-quick-icon--muted");
            hdr.Add(ic); hdr.Add(MakeLbl(title, "ze-dash-quick-title")); hdr.Add(MakeLbl(views.Length.ToString(), "ze-dash-mod-cnt"));
            box.Add(hdr);
            foreach (var pv in views) box.Add(BuildPanelRow(pv, null, isQuickRow: true));
            return box;
        }

        private VisualElement BuildPanelRow(WorkspacePanelView pv, DashboardWorkspaceOriginPresentation? moduleOrigin, bool isQuickRow)
        {
            var panel = pv.Panel;
            var origin = ResolveWorkspacePanelOrigin(pv.Module, panel, _catalog.InstalledPackages);
            bool selected = string.Equals(_selectedPanelFullId, panel.FullId, StringComparison.Ordinal);
            bool pinned = IsPanelPinned(panel.FullId);
            string fullId = panel.FullId;

            var row = new VisualElement { tooltip = BuildWorkspacePanelTooltip(origin, panel) };
            row.AddToClassList("ze-dash-panel-row");
            if (isQuickRow) row.AddToClassList("ze-dash-panel-row--quick");
            if (selected) row.AddToClassList("ze-dash-panel-row--selected");

            if (!isQuickRow)
            {
                var pHandle = MakeLbl("⋮", "ze-dash-drag-handle"); pHandle.tooltip = DashboardText.ReorderWorkspacePanelsTooltip;
                row.Add(pHandle);
                BindSidebarDrag(pHandle, row, WorkspacePanelDragDataKey, fullId, ReorderWorkspacePanel);
            }
            row.Add(MakeLbl(panel.DisplayName, "ze-dash-panel-name"));

            if (isQuickRow) row.Add(MakeLbl(pv.Module.DisplayName, "ze-dash-quick-sub"));
            else if (moduleOrigin.HasValue && !string.Equals(origin.ShortLabel, moduleOrigin.Value.ShortLabel, StringComparison.Ordinal))
                row.Add(MakeOriginTag(origin.ShortLabel, origin.Tooltip, origin.ShortLabel == "ZE"));

            var star = new Button(() => TogglePinWorkspacePanel(fullId))
            {
                text = pinned ? "★" : "☆",
                tooltip = pinned ? DashboardText.UnpinPanelTooltip : DashboardText.PinPanelTooltip,
                enableRichText = false
            };
            star.AddToClassList("ze-dash-star-btn");
            if (pinned) star.AddToClassList("ze-dash-star-btn--pinned");
            star.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            row.Add(star);

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.target is Button || (evt.target as VisualElement)?.GetFirstAncestorOfType<Button>() != null) return;
                SelectWorkspacePanel(fullId);
            });
            return row;
        }

        private bool MatchesScope(DashboardWorkspaceOriginPresentation origin) => _sidebarScopeFilter switch
        {
            2 => origin.ShortLabel != "ZE",
            3 => origin.ShortLabel == "ZE",
            _ => true
        };

        private void BindSidebarDrag(VisualElement handle, VisualElement row, string dragKey, string id, Action<string, string, bool> onDrop)
        {
            bool pressed = false;
            handle.RegisterCallback<PointerDownEvent>(evt => { if (evt.button == 0) { pressed = true; evt.StopPropagation(); } });
            handle.RegisterCallback<PointerUpEvent>(_ => pressed = false);
            handle.RegisterCallback<PointerLeaveEvent>(_ => pressed = false);
            handle.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!pressed) return;
                pressed = false;
                DragAndDrop.PrepareStartDrag(); DragAndDrop.SetGenericData(dragKey, id); DragAndDrop.StartDrag(id); evt.StopPropagation();
            });
            Action clearCls = () =>
            {
                row.RemoveFromClassList("ze-dash-mod-hdr--drop-before"); row.RemoveFromClassList("ze-dash-mod-hdr--drop-after");
                row.RemoveFromClassList("ze-dash-panel-row--drop-before"); row.RemoveFromClassList("ze-dash-panel-row--drop-after");
            };
            row.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (DragAndDrop.GetGenericData(dragKey) is not string dragged || dragged == id) return;
                if (dragKey == WorkspacePanelDragDataKey && !PanelsShareWorkspaceModule(dragged, id)) return;
                bool before = evt.localMousePosition.y < row.layout.height * 0.5f;
                row.EnableInClassList(dragKey == WorkspaceModuleDragDataKey ? "ze-dash-mod-hdr--drop-before" : "ze-dash-panel-row--drop-before", before);
                row.EnableInClassList(dragKey == WorkspaceModuleDragDataKey ? "ze-dash-mod-hdr--drop-after" : "ze-dash-panel-row--drop-after", !before);
                DragAndDrop.visualMode = DragAndDropVisualMode.Move; evt.StopPropagation();
            });
            row.RegisterCallback<DragLeaveEvent>(_ => clearCls());
            row.RegisterCallback<DragExitedEvent>(_ => clearCls());
            row.RegisterCallback<DragPerformEvent>(evt =>
            {
                clearCls();
                if (DragAndDrop.GetGenericData(dragKey) is not string dragged || dragged == id) return;
                if (dragKey == WorkspacePanelDragDataKey && !PanelsShareWorkspaceModule(dragged, id)) return;
                DragAndDrop.AcceptDrag(); onDrop(dragged, id, evt.localMousePosition.y < row.layout.height * 0.5f); evt.StopPropagation();
            });
        }

        private void UpdateHostResponsiveLayout()
        {
            if (!_hostInitialized) return;
            bool hasModules = _orderedWorkspaceModules.Length > 0;
            SetDisplay(_sidebarHost, hasModules); SetDisplay(_sidebarSplitter, hasModules);

            float hostWidth = GetHostWindowWidth();
            var split = CalculateWorkspaceSplitLayout(hostWidth, _workspaceSidebarWidth);
            if (hasModules) _sidebarHost.style.width = split.SidebarWidth;

            bool showCtx = _showContext && _helpModule != null && (_helpPanel != null || _helpSurface != null);
            bool sideDrawer = showCtx && EditorUiGUILayout.ResponsiveMode(hostWidth) == EditorUiResponsiveMode.Wide;
            SetDisplay(_sideContextDrawer, sideDrawer); SetDisplay(_topContextDrawer, showCtx && !sideDrawer);
            if (showCtx)
            {
                string ctxKey = $"{sideDrawer}|{_helpModule.ModuleId}|{_helpPanel?.FullId}|{_helpSurface?.SurfaceId}|{_showDeveloperInfo}|{_failedWorkspacePanels.Contains(_helpPanel?.FullId ?? string.Empty)}";
                if (ctxKey != _renderedContextKey) { _renderedContextKey = ctxKey; RebuildContextDrawer(sideDrawer ? _sideContextDrawer : _topContextDrawer); }
            }
            else _renderedContextKey = string.Empty;

            if (_activePanelContext != null)
            {
                float vw = _nativePanelViewport != null && _nativePanelViewport.layout.width > 0.5f
                    ? _nativePanelViewport.layout.width : split.ContentWidth - (sideDrawer ? ContextDrawerWidth : 0f);
                _activePanelContext.AvailableWidth = Mathf.Max(1f, vw);
            }
            _contextToggleBtn?.EnableInClassList("ze-dash-pill-btn--active", _showContext);
        }

        private void RebuildContextDrawer(VisualElement container)
        {
            container.Clear();
            var top = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween, alignItems = Align.Center } };
            top.Add(MakeLbl(DashboardText.Context, "ze-dash-panel-hdr__title"));
            top.Add(ZeTheme.CreateButton(DashboardText.Close, () => { _showContext = false; SaveViewState(); UpdateHostResponsiveLayout(); }, ZeButtonVariant.Secondary, small: true));
            container.Add(top);

            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden, style = { flexGrow = 1f, marginTop = 6 } };
            string desc = _helpPanel?.Description ?? _helpSurface?.Description ?? _helpModule.Description;
            AddCtxField(scroll, DashboardText.Purpose, string.IsNullOrWhiteSpace(desc) ? DashboardText.HeaderSubtitle : desc);
            string state = _helpPanel == null ? DashboardText.Ready
                : !IsAvailable(_helpPanel) ? (_helpPanel.Availability == DashboardEntryAvailability.EditMode ? DashboardText.EditModeOnly(_helpPanel.DisplayName) : DashboardText.PlayModeOnly(_helpPanel.DisplayName))
                : _failedWorkspacePanels.Contains(_helpPanel.FullId) ? DashboardText.PanelLoadFailed : DashboardText.Ready;
            AddCtxField(scroll, DashboardText.CurrentState, state);
            string usage = _helpPanel?.Usage ?? _helpSurface?.Usage;
            if (!string.IsNullOrWhiteSpace(usage)) AddCtxField(scroll, DashboardText.Usage, usage);
            var safety = _helpPanel?.Safety ?? _helpSurface?.DefaultEntry.Safety ?? DashboardEntrySafety.Navigation;
            AddCtxField(scroll, DashboardText.SafetyAndImpact, $"{SafetyLabel(safety)} — {SafetyTooltip(safety)}");

            if (!string.IsNullOrEmpty(_helpModule.DocumentationPath) || !string.IsNullOrEmpty(_helpModule.DocumentationUrl))
            {
                var docRow = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 8 } };
                if (!string.IsNullOrEmpty(_helpModule.DocumentationPath))
                    docRow.Add(ZeTheme.CreateButton(DashboardText.Documentation, () => OpenLocalDocumentation(_helpModule, _helpModule.DocumentationPath, "module"), ZeButtonVariant.Secondary, small: true));
                if (!string.IsNullOrEmpty(_helpModule.DocumentationUrl))
                    docRow.Add(ZeTheme.CreateButton(DashboardText.Website, () => Application.OpenURL(_helpModule.DocumentationUrl), ZeButtonVariant.Secondary, small: true));
                scroll.Add(docRow);
            }

            var devFold = new Foldout { text = DashboardText.DeveloperInfo, value = _showDeveloperInfo, style = { marginTop = 8 } };
            devFold.RegisterValueChangedCallback(evt => _showDeveloperInfo = evt.newValue);
            devFold.Add(MakeLbl(_helpModule.ModuleId, "ze-dash-ctx-tech"));
            if (_helpPanel != null) { devFold.Add(MakeLbl(_helpPanel.FullId, "ze-dash-ctx-tech")); devFold.Add(MakeLbl(_helpPanel.ProviderId, "ze-dash-ctx-tech")); devFold.Add(MakeLbl(_helpPanel.SourcePath, "ze-dash-ctx-tech")); }
            scroll.Add(devFold);
            container.Add(scroll);
        }

        private bool EnsureNativeWorkspaceViewMounted(IEditorWorkspaceVisualElementPanel nativePanel, EditorWorkspacePanelContext context)
        {
            if (nativePanel == null || _nativePanelViewport == null) return false;
            if (ReferenceEquals(_mountedNativePanel, nativePanel)) return _mountedNativeView != null;

            UnmountNativeWorkspaceView();
            _mountedNativePanel = nativePanel;
            int expectedGen = ++_panelActivationGeneration;
            var expectedPanel = _activePanel;
            VisualElement createdView;
            try { createdView = nativePanel.CreateWorkspaceView(context); }
            catch (Exception ex) { RethrowIfExitGui(ex); RecordWorkspaceFailure("workspace-panel-view-failed", ex); return false; }

            if (!ReferenceEquals(_activePanel, expectedPanel) || _panelActivationGeneration != expectedGen)
            {
                if (createdView is IDisposable d) { try { d.Dispose(); } catch (Exception ex) { Debug.LogException(ex); } }
                return false;
            }
            if (createdView == null) return false;
            createdView.style.flexGrow = 1f; createdView.style.minHeight = 0f; createdView.style.minWidth = 0f;
            _mountedNativeView = createdView; _nativePanelViewport.Add(createdView);
            return true;
        }

        private void UnmountNativeWorkspaceView() { _panelActivationGeneration++; _mountedNativePanel = null; _mountedNativeView = null; _nativePanelViewport?.Clear(); }

        private float GetHostWindowWidth() =>
            rootVisualElement != null && !float.IsNaN(rootVisualElement.layout.width) && rootVisualElement.layout.width > 1f
                ? rootVisualElement.layout.width : (position.width > 1f ? position.width : 980f);

        private static VisualElement MakeEl(string name, string cls) { var e = new VisualElement { name = name }; if (!string.IsNullOrEmpty(cls)) e.AddToClassList(cls); return e; }
        private static Label MakeLbl(string text, string cls) { var l = new Label(text ?? string.Empty) { enableRichText = false }; if (!string.IsNullOrEmpty(cls)) l.AddToClassList(cls); return l; }
        private static Button MakePillBtn(string text, string tip, Action onClick) { var b = new Button(onClick) { text = text, tooltip = tip, enableRichText = false }; b.AddToClassList("ze-dash-pill-btn"); return b; }
        private static Button MakeIconBtn(ZeIconType icon, string tip, Action onClick) { var b = new Button(onClick) { tooltip = tip }; b.AddToClassList("ze-dash-icon-btn"); b.Add(new ZeIcon(icon, 12f)); return b; }
        private static Label MakeOriginTag(string text, string tip, bool isZe) { var l = new Label(text) { tooltip = tip, enableRichText = false }; l.AddToClassList("ze-dash-origin-tag"); l.AddToClassList(isZe ? "ze-dash-origin-tag--ze" : "ze-dash-origin-tag--pob"); return l; }
        private static void AddCtxField(VisualElement p, string l, string v) { p.Add(MakeLbl(l, "ze-dash-ctx-lbl")); p.Add(MakeLbl(v, "ze-dash-ctx-val")); }
        private static void SetDisplay(VisualElement el, bool visible) { if (el != null) el.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None; }
    }
}
