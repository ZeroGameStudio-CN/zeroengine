using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private void DrawWorkspaceContent(IReadOnlyList<DashboardModule> modules)
        {
            DashboardPanel descriptor = modules.SelectMany(module => module.Panels)
                .FirstOrDefault(panel => string.Equals(panel.FullId, _selectedPanelFullId, StringComparison.Ordinal));
            if (descriptor == null)
                return;
            DashboardModule module = modules.First(item => string.Equals(item.ModuleId, descriptor.ModuleId, StringComparison.Ordinal));

            _workspaceContentScroll = BeginStableVerticalScrollView(_workspaceContentScroll);
            DrawWorkspaceRouteContext();
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandWidth(true)))
            {
                GUILayout.Label(descriptor.DisplayName, EditorUiStyles.SectionTitle);
                GUILayout.FlexibleSpace();
                bool compact = EditorUiGUILayout.ResponsiveMode(position.width) == EditorUiResponsiveMode.Compact;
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
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandWidth(true)))
            {
                DashboardWorkspaceOriginPresentation origin = ResolveWorkspacePanelOrigin(
                    module,
                    descriptor,
                    _catalog.InstalledPackages);
                GUILayout.FlexibleSpace();
                DrawMetadataStatus(
                    MetadataStatusContent(origin.LongLabel, origin.Tooltip),
                    AccentColor);
                if (descriptor.Safety != DashboardEntrySafety.Navigation)
                    DrawSafetyStatus(descriptor.Safety);
            }
            EditorGUILayout.Space(EditorUiTokens.SpaceSm);

            if (!string.IsNullOrEmpty(_workspaceRouteMessage))
                EditorGUILayout.HelpBox(_workspaceRouteMessage, MessageType.Warning);

            if (!IsAvailable(descriptor))
            {
                DeactivateWorkspacePanel();
                EditorGUILayout.HelpBox(
                    descriptor.Availability == DashboardEntryAvailability.EditMode
                        ? DashboardText.EditModeOnly(descriptor.DisplayName)
                        : DashboardText.PlayModeOnly(descriptor.DisplayName),
                    MessageType.Info);
                EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                return;
            }

            if (_failedWorkspacePanels.Contains(descriptor.FullId))
            {
                EditorGUILayout.HelpBox(DashboardText.PanelLoadFailed, MessageType.Error);
                if (GUILayout.Button(new GUIContent(DashboardText.GoToDiagnostics, DashboardText.GoToDiagnosticsTooltip)))
                {
                    _page = 1;
                    _showContext = false;
                    SaveViewState();
                    QueueHostStateSync();
                }
                if (GUILayout.Button(new GUIContent(DashboardText.Retry, DashboardText.RetryTooltip)))
                {
                    _failedWorkspacePanels.Remove(descriptor.FullId);
                    RemoveWorkspaceDiagnostics(descriptor.FullId);
                    QueueHostStateSync();
                }
                EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                return;
            }

            if (_deferRestoredPanelActivation && !_hasDrawnShell)
            {
                EditorGUILayout.HelpBox(DashboardText.LoadingPanel, MessageType.Info);
                EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                return;
            }

            bool needsActivation = _activePanel == null ||
                                   _activePanelDescriptor == null ||
                                   !string.Equals(
                                       _activePanelDescriptor.FullId,
                                       descriptor.FullId,
                                       StringComparison.Ordinal);
            if (needsActivation && Event.current.type != EventType.Layout)
            {
                EditorGUILayout.HelpBox(DashboardText.LoadingPanel, MessageType.Info);
                Repaint();
                EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                return;
            }

            if (EnsureActiveWorkspacePanel(descriptor))
            {
                if (_activePanel is IEditorWorkspaceVisualElementPanel nativePanel &&
                    _hostInitialized &&
                    EnsureNativeWorkspaceViewMounted(nativePanel, _activePanelContext))
                {
                    ApplyPendingWorkspaceRoute();
                    QueueHostStateSync();
                    EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                    return;
                }

                if (_activePanel == null || _activePanelContext == null)
                {
                    EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                    return;
                }

                ApplyPendingWorkspaceRoute();
                if (_activePanel == null || _activePanelContext == null)
                {
                    EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
                    return;
                }

                float availableWidth = _legacyPanelContainer != null && _legacyPanelContainer.layout.width > 1f
                    ? _legacyPanelContainer.layout.width
                    : CalculateWorkspaceSplitLayout(GetHostWindowWidth(), _workspaceSidebarWidth).ContentWidth -
                      (UsesSideContextDrawer() ? ContextDrawerWidth + EditorUiTokens.SpaceSm : 0f);
                _activePanelContext.AvailableWidth = Mathf.Max(1f, availableWidth);
                try
                {
                    // Every embedded panel owns its internal grouping and list widths.
                    // Keeping the host content full width prevents fixed-form panels from
                    // leaving a large dead column and lets their responsive controls react
                    // to the actual splitter width.
                    _activePanel.OnGUI(_activePanelContext);
                }
                catch (Exception exception)
                {
                    RethrowIfExitGui(exception);
                    RecordWorkspaceFailure("workspace-panel-draw-failed", exception);
                }
            }
            EndStableVerticalScrollView(ref _workspaceContentScrollHasVerticalOverflow);
        }

        private void DrawWorkspaceRouteContext()
        {
            if (_workspaceRouteSource == null)
                return;

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("来源：" + _workspaceRouteSource.DisplayName, EditorStyles.wordWrappedMiniLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("返回项目功能", EditorStyles.miniButton, GUILayout.Width(92f)))
                {
                    var returnRoute = new EditorWorkspaceRoute(
                        _workspaceRouteSource.ModuleId,
                        _workspaceRouteSource.PanelId,
                        _workspaceRouteSource.SubrouteId);
                    _workspaceRouteSource = null;
                    _workspaceRouteMessage = string.Empty;
                    TryShowWorkspaceRouteInternal(returnRoute);
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.Space(EditorUiTokens.SpaceXs);
        }

        private void ApplyPendingWorkspaceRoute()
        {
            EditorWorkspaceRoute route = _pendingWorkspaceRoute;
            if (route == null || _activePanelDescriptor == null ||
                !string.Equals(route.FullId, _activePanelDescriptor.FullId, StringComparison.Ordinal))
            {
                return;
            }

            _pendingWorkspaceRoute = null;
            _workspaceRouteMessage = string.Empty;
            if (string.IsNullOrWhiteSpace(route.SubrouteId))
                return;
            if (_activePanel is IEditorWorkspaceRouteReceiver receiver)
            {
                try
                {
                    if (receiver.TryApplyWorkspaceRoute(route.SubrouteId))
                        return;
                }
                catch (Exception exception)
                {
                    RethrowIfExitGui(exception);
                    RecordWorkspaceFailure("workspace-panel-route-failed", exception);
                    return;
                }
            }

            _workspaceRouteMessage = "已打开配置工具，但未能定位到具体分类。";
        }

        private static void RethrowIfExitGui(Exception exception)
        {
            for (Exception cursor = exception; cursor != null; cursor = cursor.InnerException)
            {
                if (cursor is UnityEngine.ExitGUIException)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cursor).Throw();
                }
            }
        }

        private static bool UsesFullWidthWorkspaceLayout(IEditorWorkspacePanel panel)
        {
            return panel is IEditorWorkspaceFullWidthPanel;
        }

        private bool EnsureActiveWorkspacePanel(DashboardPanel descriptor)
        {
            if (_activePanel != null && _activePanelDescriptor != null &&
                string.Equals(_activePanelDescriptor.FullId, descriptor.FullId, StringComparison.Ordinal))
            {
                return true;
            }

            DeactivateWorkspacePanel();
            IEditorWorkspacePanel panel = null;
            DashboardDiagnostic diagnostic = null;
            if (_workspaceRegistry == null ||
                !_workspaceRegistry.TryCreate(descriptor, out panel, out diagnostic))
            {
                if (diagnostic != null)
                    RecordWorkspaceDiagnostic(descriptor, diagnostic);
                _failedWorkspacePanels.Add(descriptor.FullId);
                return false;
            }

            _activePanelDescriptor = descriptor;
            _activePanel = panel;
            _activePanelContext = new EditorWorkspacePanelContext(
                this,
                descriptor.ModuleId,
                descriptor.Id,
                DrawWorkspaceAction,
                ExecuteWorkspaceAction);
            try
            {
                _activePanel.Activate(_activePanelContext);
                _nextPanelTick = EditorApplication.timeSinceStartup + Math.Max(0f, _activePanel.RefreshInterval);
                return true;
            }
            catch (Exception exception)
            {
                RecordWorkspaceFailure("workspace-panel-activate-failed", exception);
                return false;
            }
        }

        private void DeactivateWorkspacePanel()
        {
            UnmountNativeWorkspaceView();
            IEditorWorkspacePanel panel = _activePanel;
            _activePanel = null;
            _activePanelContext = null;
            _activePanelDescriptor = null;
            if (panel == null)
                return;
            try
            {
                panel.Deactivate();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }

            try
            {
                panel.Dispose();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        private bool ExecuteWorkspaceAction(EditorWorkspaceAction action)
        {
            return EditorWorkspaceActionExecutor.Execute(
                action,
                DashboardText.ConfirmAction,
                DashboardText.Continue,
                DashboardText.Cancel);
        }

        private bool DrawWorkspaceAction(EditorWorkspaceAction action, GUILayoutOption[] options)
        {
            bool clicked;
            using (new EditorGUI.DisabledScope(!action.Enabled))
            {
                switch (action.Style)
                {
                    case EditorWorkspaceActionStyle.Primary:
                        clicked = EditorUiGUILayout.PrimaryButton(action.Content, options);
                        break;
                    case EditorWorkspaceActionStyle.Destructive:
                        clicked = EditorUiGUILayout.DestructiveButton(action.Content, options);
                        break;
                    default:
                        clicked = GUILayout.Button(action.Content, options);
                        break;
                }
            }

            if (!clicked)
                return false;
            return ExecuteWorkspaceAction(action);
        }

        private void SelectWorkspacePanel(string fullId, bool preserveRouteContext = false, bool syncHost = true)
        {
            _deferRestoredPanelActivation = false;
            if (!preserveRouteContext)
            {
                _pendingWorkspaceRoute = null;
                _workspaceRouteSource = null;
                _workspaceRouteMessage = string.Empty;
            }
            if (string.Equals(_selectedPanelFullId, fullId, StringComparison.Ordinal))
            {
                SaveViewState();
                if (syncHost)
                    QueueHostStateSync();
                return;
            }
            _selectedPanelFullId = fullId ?? string.Empty;
            _workspaceContentScroll = Vector2.zero;
            DeactivateWorkspacePanel();
            DashboardPanel panel = _catalog.VisibleWorkspaceModules
                .SelectMany(module => module.Panels)
                .FirstOrDefault(item => string.Equals(item.FullId, _selectedPanelFullId, StringComparison.Ordinal));
            DashboardModule module = panel == null
                ? null
                : _catalog.Modules.FirstOrDefault(item => string.Equals(item.ModuleId, panel.ModuleId, StringComparison.Ordinal));
            if (panel == null || module == null)
            {
                if (_helpPanel != null)
                    ClearContext();
                SaveViewState();
                if (syncHost)
                    QueueHostStateSync();
                return;
            }
            SelectContext(module, null, panel, showDrawer: false);
            SaveViewState();
            if (syncHost)
                QueueHostStateSync();
        }

        bool IEditorWorkspaceNavigator.TryShowWorkspace(string moduleId, string panelId)
        {
            return TryShowWorkspaceInternal(moduleId, panelId);
        }

        bool IEditorWorkspaceRouteNavigator.TryShowWorkspace(EditorWorkspaceRoute route)
        {
            return TryShowWorkspaceRouteInternal(route);
        }

        private bool TryShowWorkspaceInternal(string moduleId, string panelId)
        {
            if (_catalogRefreshQueued && _catalog.Modules.Count == 0)
                RefreshCatalogNow();
            string fullId = (moduleId ?? string.Empty) + "/" + (panelId ?? string.Empty);
            DashboardPanel target = _catalog.VisibleWorkspaceModules
                .SelectMany(module => module.Panels)
                .FirstOrDefault(panel => string.Equals(panel.FullId, fullId, StringComparison.Ordinal));
            if (!CanNavigateToWorkspacePanel(target))
                return false;

            _page = 0;
            SelectWorkspacePanel(fullId);
            SaveViewState();
            Repaint();
            return true;
        }

        private bool TryShowWorkspaceRouteInternal(EditorWorkspaceRoute route)
        {
            if (route == null)
                return false;
            if (_catalogRefreshQueued && _catalog.Modules.Count == 0)
                RefreshCatalogNow();
            DashboardPanel target = _catalog.VisibleWorkspaceModules
                .SelectMany(module => module.Panels)
                .FirstOrDefault(panel => string.Equals(panel.FullId, route.FullId, StringComparison.Ordinal));
            if (!CanNavigateToWorkspacePanel(target))
                return false;

            _page = 0;
            _pendingWorkspaceRoute = route;
            _workspaceRouteSource = route.Source;
            _workspaceRouteMessage = string.Empty;
            SelectWorkspacePanel(route.FullId, preserveRouteContext: true);
            SaveViewState();
            Repaint();
            return true;
        }

        private bool CanNavigateToWorkspacePanel(DashboardPanel panel)
        {
            if (panel == null)
                return false;
            if (!IsAvailable(panel) || _failedWorkspacePanels.Contains(panel.FullId))
                return false;
            if (_workspaceRegistry != null && !_workspaceRegistry.IsAvailable(panel))
                return false;
            return true;
        }

        private void RestoreViewState()
        {
            DashboardViewState state = DashboardViewStateStore.Load();
            _page = Mathf.Clamp(state.Page, 0, PageNames.Length - 1);
            _search = state.Search;
            _selectedPanelFullId = state.SelectedPanelFullId;
            _workspaceModuleOrder.Clear();
            _workspaceModuleOrder.AddRange(state.WorkspaceModuleOrder);
            _workspacePanelOrder.Clear();
            _workspacePanelOrder.AddRange(state.WorkspacePanelOrder);
            _collapsedWorkspaceModules.Clear();
            _collapsedWorkspaceModules.UnionWith(state.CollapsedWorkspaceModuleIds);
            _workspaceSidebarWidth = Mathf.Clamp(
                state.WorkspaceSidebarWidth,
                WorkspaceSidebarMinWidth,
                WorkspaceSidebarMaxWidth);
            _systemScroll = state.SystemScroll;
            _workspaceNavigationScroll = state.WorkspaceNavigationScroll;
            _workspaceContentScroll = state.WorkspaceContentScroll;
            _contextScroll = state.ContextScroll;
            if (!string.IsNullOrEmpty(state.RouteSourceModuleId) &&
                !string.IsNullOrEmpty(state.RouteSourcePanelId) &&
                !string.IsNullOrEmpty(state.RouteSourceDisplayName))
            {
                _workspaceRouteSource = new EditorWorkspaceRouteSource(
                    state.RouteSourceModuleId,
                    state.RouteSourcePanelId,
                    state.RouteSourceSubrouteId,
                    state.RouteSourceDisplayName);
            }
        }

        private void SaveViewState()
        {
            DashboardViewStateStore.Save(new DashboardViewState
            {
                Page = _page,
                Search = _search,
                SelectedPanelFullId = _selectedPanelFullId,
                WorkspaceModuleOrder = _workspaceModuleOrder.ToArray(),
                WorkspacePanelOrder = _workspacePanelOrder.ToArray(),
                CollapsedWorkspaceModuleIds = _collapsedWorkspaceModules
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray(),
                WorkspaceSidebarWidth = _workspaceSidebarWidth,
                SystemScroll = _systemScroll,
                WorkspaceNavigationScroll = _workspaceNavigationScroll,
                WorkspaceContentScroll = _workspaceContentScroll,
                ContextScroll = _contextScroll,
                RouteSourceModuleId = _workspaceRouteSource?.ModuleId ?? string.Empty,
                RouteSourcePanelId = _workspaceRouteSource?.PanelId ?? string.Empty,
                RouteSourceSubrouteId = _workspaceRouteSource?.SubrouteId ?? string.Empty,
                RouteSourceDisplayName = _workspaceRouteSource?.DisplayName ?? string.Empty
            });
        }

        private bool ModulePanelMatchesSearch(DashboardModule module)
        {
            return !HasWorkspaceSearch ||
                   Matches(module.DisplayName) ||
                   Matches(module.Description) ||
                   Matches(module.ModuleId) ||
                   module.Panels.Any(PanelMatchesSearch);
        }

        private bool PanelMatchesSearch(DashboardPanel panel)
        {
            return Matches(panel.DisplayName) ||
                   Matches(panel.Description) ||
                   Matches(panel.Usage) ||
                   Matches(panel.Section) ||
                   Matches(panel.ProviderId) ||
                   Matches(panel.FullId);
        }

        private static bool IsAvailable(DashboardPanel panel)
        {
            return panel.Availability == DashboardEntryAvailability.Always ||
                   (panel.Availability == DashboardEntryAvailability.EditMode && !EditorApplication.isPlaying) ||
                   (panel.Availability == DashboardEntryAvailability.PlayMode && EditorApplication.isPlaying);
        }

        private void RecordWorkspaceFailure(string code, Exception exception)
        {
            DashboardPanel descriptor = _activePanelDescriptor;
            if (descriptor == null)
            {
                Debug.LogException(exception);
                return;
            }
            RecordWorkspaceFailureForDescriptor(descriptor, code, exception);
            DeactivateWorkspacePanel();
            QueueHostStateSync();
            Repaint();
        }

        private void RecordWorkspaceFailureForDescriptor(DashboardPanel descriptor, string code, Exception exception)
        {
            if (descriptor == null)
            {
                Debug.LogException(exception);
                return;
            }
            var diagnostic = new DashboardDiagnostic(
                DashboardDiagnosticSeverity.Error,
                code,
                exception.GetBaseException().Message,
                descriptor.SourcePath,
                descriptor.ModuleId,
                descriptor.Id);
            _failedWorkspacePanels.Add(descriptor.FullId);
            RecordWorkspaceDiagnostic(descriptor, diagnostic);
        }

        private void RecordWorkspaceDiagnostic(DashboardPanel descriptor, DashboardDiagnostic diagnostic)
        {
            _runtimeDiagnostics["workspace/" + descriptor.FullId + "/" + diagnostic.Code] = diagnostic;
        }

        private void RemoveWorkspaceDiagnostics(string fullId)
        {
            string prefix = "workspace/" + fullId + "/";
            foreach (string key in _runtimeDiagnostics.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                _runtimeDiagnostics.Remove(key);
        }
    }
}
