using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private bool _hostInitialized;
        private bool _hostSyncQueued;
        private bool _isSyncingHost;
        private bool _resyncRequested;
        private int _panelActivationGeneration;
        private IMGUIContainer _topChromeContainer;
        private VisualElement _bodyHost;
        private IMGUIContainer _loadingContainer;
        private IMGUIContainer _systemContainer;
        private VisualElement _homeHost;
        private IMGUIContainer _sidebarContainer;
        private IMGUIContainer _sidebarSplitter;
        private VisualElement _contentColumn;
        private IMGUIContainer _topContextDrawer;
        private VisualElement _contentAndSideDrawerRow;
        private VisualElement _panelColumn;
        private IMGUIContainer _emptyHomeContainer;
        private IMGUIContainer _legacyPanelContainer;
        private VisualElement _nativePanelShell;
        private IMGUIContainer _nativePanelHeaderContainer;
        private VisualElement _nativePanelViewport;
        private IMGUIContainer _sideContextDrawer;

        private IEditorWorkspaceVisualElementPanel _mountedNativePanel;
        private VisualElement _mountedNativeView;
        private bool _isDraggingSidebarSplitter;
        private float _splitterDragStartScreenX;
        private float _splitterDragStartWidth;

        private void CreateGUI()
        {
            BuildDashboardHostView();
            SyncDashboardHostState();
        }

        private void BuildDashboardHostView()
        {
            VisualElement root = rootVisualElement;
            if (root == null)
                return;

            UnmountNativeWorkspaceView();
            root.Clear();
            root.style.flexDirection = FlexDirection.Column;
            root.style.flexGrow = 1f;
            root.style.minHeight = 0f;
            root.style.minWidth = 0f;

            _topChromeContainer = new IMGUIContainer(OnTopChromeGUI);
            _topChromeContainer.name = "ze-dashboard-top-chrome";
            _topChromeContainer.style.flexShrink = 0f;
            root.Add(_topChromeContainer);

            _bodyHost = new VisualElement { name = "ze-dashboard-body" };
            _bodyHost.style.flexGrow = 1f;
            _bodyHost.style.flexDirection = FlexDirection.Row;
            _bodyHost.style.minHeight = 0f;
            _bodyHost.style.minWidth = 0f;
            _bodyHost.style.paddingLeft = DashboardPageHorizontalInset;
            _bodyHost.style.paddingRight = DashboardPageHorizontalInset;
            _bodyHost.style.paddingBottom = 6f;
            root.Add(_bodyHost);

            _loadingContainer = new IMGUIContainer(OnLoadingGUI);
            _loadingContainer.name = "ze-dashboard-loading";
            _loadingContainer.style.flexGrow = 1f;
            _loadingContainer.style.minHeight = 0f;
            _bodyHost.Add(_loadingContainer);

            _systemContainer = new IMGUIContainer(OnSystemGUI);
            _systemContainer.name = "ze-dashboard-system";
            _systemContainer.style.flexGrow = 1f;
            _systemContainer.style.minHeight = 0f;
            _bodyHost.Add(_systemContainer);

            _homeHost = new VisualElement { name = "ze-dashboard-home" };
            _homeHost.style.flexGrow = 1f;
            _homeHost.style.flexDirection = FlexDirection.Row;
            _homeHost.style.minHeight = 0f;
            _homeHost.style.minWidth = 0f;
            _bodyHost.Add(_homeHost);

            _sidebarContainer = new IMGUIContainer(OnSidebarGUI);
            _sidebarContainer.name = "ze-dashboard-sidebar";
            _sidebarContainer.style.flexShrink = 0f;
            _sidebarContainer.style.flexGrow = 0f;
            _sidebarContainer.style.minHeight = 0f;
            _homeHost.Add(_sidebarContainer);

            _sidebarSplitter = new IMGUIContainer(OnSidebarSplitterGUI);
            _sidebarSplitter.name = "ze-dashboard-sidebar-splitter";
            _sidebarSplitter.tooltip = DashboardText.ResizeWorkspaceNavigationTooltip;
            _sidebarSplitter.style.width = WorkspaceSidebarSplitterWidth;
            _sidebarSplitter.style.flexShrink = 0f;
            _sidebarSplitter.style.flexGrow = 0f;
            _sidebarSplitter.style.marginRight = EditorUiTokens.SpaceSm;
            _sidebarSplitter.RegisterCallback<PointerDownEvent>(OnSidebarSplitterPointerDown);
            _sidebarSplitter.RegisterCallback<PointerMoveEvent>(OnSidebarSplitterPointerMove);
            _sidebarSplitter.RegisterCallback<PointerUpEvent>(OnSidebarSplitterPointerUp);
            _sidebarSplitter.RegisterCallback<PointerCaptureOutEvent>(OnSidebarSplitterPointerCaptureOut);
            _homeHost.Add(_sidebarSplitter);

            _contentColumn = new VisualElement { name = "ze-dashboard-content-column" };
            _contentColumn.style.flexGrow = 1f;
            _contentColumn.style.flexDirection = FlexDirection.Column;
            _contentColumn.style.minWidth = 0f;
            _contentColumn.style.minHeight = 0f;
            _homeHost.Add(_contentColumn);

            _topContextDrawer = new IMGUIContainer(OnTopContextDrawerGUI);
            _topContextDrawer.name = "ze-dashboard-top-context";
            _topContextDrawer.style.flexShrink = 0f;
            _topContextDrawer.style.maxHeight = CompactContextDrawerMaxHeight;
            _topContextDrawer.style.marginBottom = EditorUiTokens.SpaceSm;
            _contentColumn.Add(_topContextDrawer);

            _contentAndSideDrawerRow = new VisualElement { name = "ze-dashboard-content-row" };
            _contentAndSideDrawerRow.style.flexGrow = 1f;
            _contentAndSideDrawerRow.style.flexDirection = FlexDirection.Row;
            _contentAndSideDrawerRow.style.minWidth = 0f;
            _contentAndSideDrawerRow.style.minHeight = 0f;
            _contentColumn.Add(_contentAndSideDrawerRow);

            _panelColumn = new VisualElement { name = "ze-dashboard-panel-column" };
            _panelColumn.style.flexGrow = 1f;
            _panelColumn.style.flexDirection = FlexDirection.Column;
            _panelColumn.style.minWidth = 0f;
            _panelColumn.style.minHeight = 0f;
            _contentAndSideDrawerRow.Add(_panelColumn);

            _emptyHomeContainer = new IMGUIContainer(OnEmptyHomeGUI);
            _emptyHomeContainer.name = "ze-dashboard-empty-home";
            _emptyHomeContainer.style.flexGrow = 1f;
            _emptyHomeContainer.style.minHeight = 0f;
            _panelColumn.Add(_emptyHomeContainer);

            _legacyPanelContainer = new IMGUIContainer(OnLegacyPanelGUI);
            _legacyPanelContainer.name = "ze-dashboard-legacy-panel";
            _legacyPanelContainer.style.flexGrow = 1f;
            _legacyPanelContainer.style.minHeight = 0f;
            _legacyPanelContainer.style.minWidth = 0f;
            _panelColumn.Add(_legacyPanelContainer);

            _nativePanelShell = new VisualElement { name = "ze-dashboard-native-shell" };
            _nativePanelShell.style.flexGrow = 1f;
            _nativePanelShell.style.flexDirection = FlexDirection.Column;
            _nativePanelShell.style.minHeight = 0f;
            _nativePanelShell.style.minWidth = 0f;
            _panelColumn.Add(_nativePanelShell);

            _nativePanelHeaderContainer = new IMGUIContainer(OnNativePanelHeaderGUI);
            _nativePanelHeaderContainer.name = "ze-dashboard-native-header";
            _nativePanelHeaderContainer.style.flexShrink = 0f;
            _nativePanelShell.Add(_nativePanelHeaderContainer);

            _nativePanelViewport = new VisualElement { name = "ze-dashboard-native-viewport" };
            _nativePanelViewport.style.flexGrow = 1f;
            _nativePanelViewport.style.flexDirection = FlexDirection.Column;
            _nativePanelViewport.style.minHeight = 0f;
            _nativePanelViewport.style.minWidth = 0f;
            _nativePanelViewport.style.overflow = Overflow.Hidden;
            _nativePanelViewport.RegisterCallback<GeometryChangedEvent>(OnNativeViewportGeometryChanged);
            _nativePanelShell.Add(_nativePanelViewport);

            _sideContextDrawer = new IMGUIContainer(OnSideContextDrawerGUI);
            _sideContextDrawer.name = "ze-dashboard-side-context";
            _sideContextDrawer.style.width = ContextDrawerWidth;
            _sideContextDrawer.style.flexShrink = 0f;
            _sideContextDrawer.style.flexGrow = 0f;
            _sideContextDrawer.style.marginLeft = EditorUiTokens.SpaceSm;
            _contentAndSideDrawerRow.Add(_sideContextDrawer);

            root.RegisterCallback<GeometryChangedEvent>(_ => UpdateHostResponsiveLayout());
            _hostInitialized = true;
        }

        private void OnTopChromeGUI()
        {
            EditorUiStyles.EnsureCurrent();
            DrawHeader();
            DrawNavigation();

            if (!_hasDrawnShell)
            {
                _hasDrawnShell = true;
                if (_deferRestoredPanelActivation || _catalogRefreshQueued)
                    QueueHostStateSync();
            }
        }

        private void OnLoadingGUI()
        {
            EditorUiStyles.EnsureCurrent();
            EditorGUILayout.HelpBox(DashboardText.LoadingCatalog, MessageType.Info);
        }

        private void OnSystemGUI()
        {
            EditorUiStyles.EnsureCurrent();
            DrawSystem();
        }

        private void OnSidebarGUI()
        {
            EditorUiStyles.EnsureCurrent();
            EnsureWorkspaceViewCache();
            string previousSearch = _search;
            string previousSelected = _selectedPanelFullId;
            DashboardWorkspaceSplitLayout splitLayout = CalculateWorkspaceSplitLayout(
                GetHostWindowWidth(),
                _workspaceSidebarWidth);
            DrawWorkspaceNavigation(_visibleWorkspaceModuleViews, splitLayout.SidebarWidth);
            if (!string.Equals(previousSearch, _search, StringComparison.Ordinal) ||
                !string.Equals(previousSelected, _selectedPanelFullId, StringComparison.Ordinal))
            {
                QueueHostStateSync();
            }
        }

        private void OnSidebarSplitterGUI()
        {
            Rect rect = new Rect(0f, 0f, _sidebarSplitter.layout.width, _sidebarSplitter.layout.height);
            if (rect.width <= 0f || rect.height <= 0f)
                rect = new Rect(0f, 0f, WorkspaceSidebarSplitterWidth, Mathf.Max(20f, position.height - 80f));
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(
                    new Rect(Mathf.Floor(rect.width * 0.5f), rect.y, 1f, rect.height),
                    EditorUiPalette.Current.Border);
            }
        }

        private void OnSidebarSplitterPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0)
                return;
            if (evt.clickCount >= 2)
            {
                _workspaceSidebarWidth = DashboardViewState.DefaultWorkspaceSidebarWidth;
                SaveViewState();
                UpdateHostResponsiveLayout();
                evt.StopPropagation();
                return;
            }

            _isDraggingSidebarSplitter = true;
            _splitterDragStartScreenX = evt.position.x;
            _splitterDragStartWidth = CalculateWorkspaceSplitLayout(
                GetHostWindowWidth(),
                _workspaceSidebarWidth).SidebarWidth;
            _sidebarSplitter.CapturePointer(evt.pointerId);
            evt.StopPropagation();
        }

        private void OnSidebarSplitterPointerMove(PointerMoveEvent evt)
        {
            if (!_isDraggingSidebarSplitter)
                return;
            float delta = evt.position.x - _splitterDragStartScreenX;
            _workspaceSidebarWidth = Mathf.Clamp(
                _splitterDragStartWidth + delta,
                WorkspaceSidebarMinWidth,
                WorkspaceSidebarMaxWidth);
            UpdateHostResponsiveLayout();
            evt.StopPropagation();
        }

        private void OnSidebarSplitterPointerUp(PointerUpEvent evt)
        {
            if (!_isDraggingSidebarSplitter)
                return;
            _isDraggingSidebarSplitter = false;
            if (_sidebarSplitter.HasPointerCapture(evt.pointerId))
                _sidebarSplitter.ReleasePointer(evt.pointerId);
            SaveViewState();
            UpdateHostResponsiveLayout();
            evt.StopPropagation();
        }

        private void OnSidebarSplitterPointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (!_isDraggingSidebarSplitter)
                return;
            _isDraggingSidebarSplitter = false;
            SaveViewState();
        }

        private void OnEmptyHomeGUI()
        {
            EditorUiStyles.EnsureCurrent();
            EditorGUILayout.HelpBox(
                HasWorkspaceSearch ? DashboardText.NoWorkspaceSearchResults : DashboardText.NoWorkspacePanels,
                MessageType.Info);
        }

        private void OnTopContextDrawerGUI()
        {
            EditorUiStyles.EnsureCurrent();
            bool wasShown = _showContext;
            DrawContextDrawer(GUILayout.ExpandWidth(true), GUILayout.MaxHeight(CompactContextDrawerMaxHeight));
            if (wasShown != _showContext)
                QueueHostStateSync();
        }

        private void OnSideContextDrawerGUI()
        {
            EditorUiStyles.EnsureCurrent();
            bool wasShown = _showContext;
            DrawContextDrawer(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (wasShown != _showContext)
                QueueHostStateSync();
        }

        private void OnLegacyPanelGUI()
        {
            EditorUiStyles.EnsureCurrent();
            DrawWorkspaceContent(_catalog.VisibleWorkspaceModules);
        }

        private void OnNativePanelHeaderGUI()
        {
            EditorUiStyles.EnsureCurrent();
            DashboardPanel descriptor = _activePanelDescriptor;
            if (descriptor == null)
                return;
            DashboardModule module = _catalog.VisibleWorkspaceModules
                .FirstOrDefault(item => string.Equals(item.ModuleId, descriptor.ModuleId, StringComparison.Ordinal));
            if (module == null)
                return;

            DrawWorkspaceRouteContext();
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandWidth(true)))
            {
                GUILayout.Label(descriptor.DisplayName, EditorUiStyles.SectionTitle);
                GUILayout.FlexibleSpace();
                DashboardWorkspaceOriginPresentation origin = ResolveWorkspacePanelOrigin(
                    module,
                    descriptor,
                    _catalog.InstalledPackages);
                DrawMetadataStatus(
                    MetadataStatusContent(origin.LongLabel, origin.Tooltip),
                    AccentColor);
                if (descriptor.Safety != DashboardEntrySafety.Navigation)
                    DrawSafetyStatus(descriptor.Safety);
                GUILayout.Space(4f);
                bool compact = EditorUiGUILayout.ResponsiveMode(GetHostWindowWidth()) == EditorUiResponsiveMode.Compact;
                if (GUILayout.Button(
                        compact
                            ? new GUIContent("?", DashboardText.ContextTooltip)
                            : new GUIContent(DashboardText.Context, DashboardText.ContextTooltip),
                        EditorStyles.miniButton,
                        GUILayout.Width(compact ? 24f : 48f)))
                {
                    OpenContext(module, null, descriptor);
                }
            }

            if (!string.IsNullOrEmpty(_workspaceRouteMessage))
                EditorGUILayout.HelpBox(_workspaceRouteMessage, MessageType.Warning);
            EditorGUILayout.Space(2f);
        }

        private void OnNativeViewportGeometryChanged(GeometryChangedEvent evt)
        {
            if (_activePanelContext != null && evt.newRect.width > 0.5f)
                _activePanelContext.AvailableWidth = evt.newRect.width;
        }

        private void QueueHostStateSync()
        {
            if (!_hostInitialized)
                return;

            if (_isSyncingHost)
            {
                _resyncRequested = true;
                return;
            }

            if (Event.current == null)
            {
                SyncDashboardHostState();
                return;
            }

            if (_hostSyncQueued)
                return;
            _hostSyncQueued = true;
            if (rootVisualElement != null)
            {
                rootVisualElement.schedule.Execute(() =>
                {
                    _hostSyncQueued = false;
                    if (this != null)
                        SyncDashboardHostState();
                });
            }
            else
            {
                EditorApplication.delayCall += () =>
                {
                    _hostSyncQueued = false;
                    if (this != null)
                        SyncDashboardHostState();
                };
            }
        }

        internal void SyncDashboardHostState()
        {
            if (!_hostInitialized)
                return;

            if (_isSyncingHost)
            {
                _resyncRequested = true;
                return;
            }

            _isSyncingHost = true;
            try
            {
                var visitedRedirectKeys = new HashSet<string>(StringComparer.Ordinal);
                int iterations = 0;
                do
                {
                    string beforeFullId = _selectedPanelFullId ?? string.Empty;
                    string beforeSubroute = _pendingWorkspaceRoute?.SubrouteId ?? string.Empty;
                    string beforeKey = beforeFullId + "#" + beforeSubroute;
                    _resyncRequested = false;
                    SyncDashboardHostStateOnce();
                    iterations++;

                    if (_resyncRequested)
                    {
                        string afterFullId = _selectedPanelFullId ?? string.Empty;
                        // Normal failure-state redraw resyncs (already quarantined) are not redirect loops.
                        if (!string.IsNullOrEmpty(afterFullId) && _failedWorkspacePanels.Contains(afterFullId))
                            continue;

                        string afterSubroute = _pendingWorkspaceRoute?.SubrouteId ?? string.Empty;
                        string afterKey = afterFullId + "#" + afterSubroute;
                        if (!string.IsNullOrEmpty(beforeFullId))
                            visitedRedirectKeys.Add(beforeKey);

                        bool loopDetected = (!string.IsNullOrEmpty(afterFullId) && visitedRedirectKeys.Contains(afterKey)) ||
                                            iterations >= 8;
                        if (loopDetected)
                        {
                            var loopError = new InvalidOperationException(
                                $"Workspace panel redirect loop detected ({beforeKey} -> {afterKey}).");
                            DashboardPanel loopDescriptor = _catalog.VisibleWorkspaceModules
                                .SelectMany(module => module.Panels)
                                .FirstOrDefault(panel => string.Equals(panel.FullId, afterFullId, StringComparison.Ordinal))
                                ?? _activePanelDescriptor;
                            if (!string.IsNullOrEmpty(beforeFullId))
                                _failedWorkspacePanels.Add(beforeFullId);
                            RecordWorkspaceFailureForDescriptor(loopDescriptor, "workspace-panel-redirect-loop", loopError);
                            DeactivateWorkspacePanel();
                            SetDisplay(_nativePanelShell, false);
                            SetDisplay(_legacyPanelContainer, true);
                            _legacyPanelContainer.MarkDirtyRepaint();
                            MarkChromeDirty();
                            _resyncRequested = false;
                            break;
                        }
                    }
                }
                while (_resyncRequested && iterations < 8);
            }
            finally
            {
                _isSyncingHost = false;
            }
        }

        private void SyncDashboardHostStateOnce()
        {

            bool isColdLoading = _catalogLoading &&
                                 _catalog.Modules.Count == 0 &&
                                 _catalog.InstalledPackages.Count == 0;
            SetDisplay(_loadingContainer, isColdLoading);
            SetDisplay(_systemContainer, !isColdLoading && _page != 0);
            SetDisplay(_homeHost, !isColdLoading && _page == 0);

            if (isColdLoading)
            {
                DeactivateWorkspacePanel();
                MarkChromeDirty();
                return;
            }

            if (_page != 0)
            {
                DeactivateWorkspacePanel();
                _systemContainer.MarkDirtyRepaint();
                MarkChromeDirty();
                return;
            }

            EnsureWorkspaceViewCache();
            ResolveWorkspaceSelection();
            UpdateHostResponsiveLayout();

            if (string.IsNullOrEmpty(_selectedPanelFullId))
            {
                DeactivateWorkspacePanel();
                SetDisplay(_emptyHomeContainer, true);
                SetDisplay(_legacyPanelContainer, false);
                SetDisplay(_nativePanelShell, false);
                _emptyHomeContainer.MarkDirtyRepaint();
                MarkChromeDirty();
                return;
            }

            SetDisplay(_emptyHomeContainer, false);
            DashboardPanel descriptor = _catalog.VisibleWorkspaceModules
                .SelectMany(module => module.Panels)
                .FirstOrDefault(panel => string.Equals(panel.FullId, _selectedPanelFullId, StringComparison.Ordinal));
            if (descriptor == null)
            {
                DeactivateWorkspacePanel();
                SetDisplay(_emptyHomeContainer, true);
                SetDisplay(_legacyPanelContainer, false);
                SetDisplay(_nativePanelShell, false);
                MarkChromeDirty();
                return;
            }

            bool blocked = !IsAvailable(descriptor) ||
                           _failedWorkspacePanels.Contains(descriptor.FullId) ||
                           (_deferRestoredPanelActivation && !_hasDrawnShell);
            if (blocked)
            {
                if (!IsAvailable(descriptor) || _failedWorkspacePanels.Contains(descriptor.FullId))
                    DeactivateWorkspacePanel();
                SetDisplay(_nativePanelShell, false);
                SetDisplay(_legacyPanelContainer, true);
                _legacyPanelContainer.MarkDirtyRepaint();
                MarkChromeDirty();
                return;
            }

            if (EnsureActiveWorkspacePanel(descriptor))
            {
                bool mountedNative = false;
                if (_activePanel is IEditorWorkspaceVisualElementPanel nativePanel)
                {
                    mountedNative = EnsureNativeWorkspaceViewMounted(nativePanel, _activePanelContext);
                }
                else
                {
                    UnmountNativeWorkspaceView();
                }

                // Apply pending route after mounting so UITK views can react immediately.
                if (_activePanel != null)
                    ApplyPendingWorkspaceRoute();

                if (mountedNative && _activePanel != null && _mountedNativeView != null)
                {
                    SetDisplay(_legacyPanelContainer, false);
                    SetDisplay(_nativePanelShell, true);
                    _nativePanelHeaderContainer.MarkDirtyRepaint();
                }
                else
                {
                    SetDisplay(_nativePanelShell, false);
                    SetDisplay(_legacyPanelContainer, true);
                    _legacyPanelContainer.MarkDirtyRepaint();
                }
            }
            else
            {
                UnmountNativeWorkspaceView();
                SetDisplay(_nativePanelShell, false);
                SetDisplay(_legacyPanelContainer, true);
                _legacyPanelContainer.MarkDirtyRepaint();
            }

            MarkChromeDirty();
        }

        private void ResolveWorkspaceSelection()
        {
            if (!string.IsNullOrEmpty(_selectedPanelFullId) &&
                !IsWorkspacePanelAvailable(_selectedPanelFullId))
            {
                SelectWorkspacePanel(string.Empty, syncHost: false);
            }

            if (string.IsNullOrEmpty(_selectedPanelFullId) && _visibleWorkspacePanels.Length > 0)
            {
                SelectWorkspacePanel(_visibleWorkspacePanels[0].Panel.FullId, syncHost: false);
            }
            else if (!string.IsNullOrEmpty(_selectedPanelFullId) &&
                     (_helpPanel == null || !string.Equals(_helpPanel.FullId, _selectedPanelFullId, StringComparison.Ordinal)) &&
                     _workspacePanelsById.TryGetValue(_selectedPanelFullId, out WorkspacePanelView view))
            {
                SelectContext(view.Module, null, view.Panel, showDrawer: false);
            }
        }

        private void UpdateHostResponsiveLayout()
        {
            if (!_hostInitialized)
                return;

            bool hasModules = _orderedWorkspaceModules.Length > 0;
            SetDisplay(_sidebarContainer, hasModules);
            SetDisplay(_sidebarSplitter, hasModules);

            float hostWidth = GetHostWindowWidth();
            DashboardWorkspaceSplitLayout splitLayout = CalculateWorkspaceSplitLayout(hostWidth, _workspaceSidebarWidth);
            if (hasModules)
                _sidebarContainer.style.width = splitLayout.SidebarWidth;

            bool showContext = ShouldShowContextDrawer();
            bool sideDrawer = UsesSideContextDrawer();
            SetDisplay(_sideContextDrawer, showContext && sideDrawer);
            SetDisplay(_topContextDrawer, showContext && !sideDrawer);

            if (_activePanelContext != null)
            {
                float viewportWidth = _nativePanelViewport != null && _nativePanelViewport.layout.width > 0.5f
                    ? _nativePanelViewport.layout.width
                    : splitLayout.ContentWidth - (showContext && sideDrawer ? ContextDrawerWidth + EditorUiTokens.SpaceSm : 0f);
                _activePanelContext.AvailableWidth = Mathf.Max(1f, viewportWidth);
            }

            _sidebarContainer.MarkDirtyRepaint();
            if (showContext)
            {
                _sideContextDrawer.MarkDirtyRepaint();
                _topContextDrawer.MarkDirtyRepaint();
            }
        }

        private bool EnsureNativeWorkspaceViewMounted(
            IEditorWorkspaceVisualElementPanel nativePanel,
            EditorWorkspacePanelContext context)
        {
            if (nativePanel == null || _nativePanelViewport == null)
                return false;

            if (ReferenceEquals(_mountedNativePanel, nativePanel))
                return _mountedNativeView != null;

            UnmountNativeWorkspaceView();
            _mountedNativePanel = nativePanel;
            int expectedGeneration = ++_panelActivationGeneration;
            IEditorWorkspacePanel expectedPanel = _activePanel;

            VisualElement createdView;
            try
            {
                createdView = nativePanel.CreateWorkspaceView(context);
            }
            catch (Exception exception)
            {
                RethrowIfExitGui(exception);
                RecordWorkspaceFailure("workspace-panel-view-failed", exception);
                return false;
            }

            // Ownership guard: if panel changed or deactivated during CreateWorkspaceView, discard stale view.
            if (!ReferenceEquals(_activePanel, expectedPanel) || _panelActivationGeneration != expectedGeneration)
            {
                if (createdView is IDisposable disposable)
                {
                    try { disposable.Dispose(); }
                    catch (Exception ex) { Debug.LogException(ex); }
                }
                return false;
            }

            if (createdView == null)
                return false;

            createdView.style.flexGrow = 1f;
            createdView.style.minHeight = 0f;
            createdView.style.minWidth = 0f;
            _mountedNativeView = createdView;
            _nativePanelViewport.Add(createdView);
            return true;
        }

        private void UnmountNativeWorkspaceView()
        {
            _panelActivationGeneration++;
            _mountedNativePanel = null;
            _mountedNativeView = null;
            _nativePanelViewport?.Clear();
        }

        private float GetHostWindowWidth()
        {
            if (rootVisualElement != null && !float.IsNaN(rootVisualElement.layout.width) && rootVisualElement.layout.width > 1f)
                return rootVisualElement.layout.width;
            return position.width > 1f ? position.width : 980f;
        }

        private void MarkChromeDirty()
        {
            _topChromeContainer?.MarkDirtyRepaint();
            _sidebarContainer?.MarkDirtyRepaint();
            _sidebarSplitter?.MarkDirtyRepaint();
            _nativePanelHeaderContainer?.MarkDirtyRepaint();
        }

        private static void SetDisplay(VisualElement element, bool visible)
        {
            if (element != null)
                element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
