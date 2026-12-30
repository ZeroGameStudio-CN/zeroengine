using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private void RebuildWorkspacePanelOrder()
        {
            var modules = new Dictionary<string, DashboardModule>(StringComparer.Ordinal);
            var defaultModules = new List<string>();
            var items = new Dictionary<string, WorkspacePanelView>(StringComparer.Ordinal);
            var defaultPanels = new List<string>();
            foreach (var module in _catalog.VisibleWorkspaceModules)
            {
                if (modules.TryAdd(module.ModuleId, module)) defaultModules.Add(module.ModuleId);
                foreach (var panel in module.Panels)
                {
                    if (items.TryAdd(panel.FullId, new WorkspacePanelView(module, panel))) defaultPanels.Add(panel.FullId);
                }
            }
            _orderedWorkspaceModules = DashboardWorkspaceOrder.Visible(_workspaceModuleOrder, defaultModules).Where(modules.ContainsKey).Select(id => modules[id]).ToArray();
            string[] orderedIds = DashboardWorkspaceOrder.Visible(_workspacePanelOrder, defaultPanels);
            _workspacePanelsById.Clear();
            foreach (var kv in items) _workspacePanelsById[kv.Key] = kv.Value;
            _workspacePanelsByModule.Clear();
            foreach (var m in _orderedWorkspaceModules)
                _workspacePanelsByModule[m.ModuleId] = orderedIds.Where(items.ContainsKey).Select(id => items[id]).Where(v => v.Module.ModuleId == m.ModuleId).ToArray();
            _orderedWorkspacePanels = _orderedWorkspaceModules.SelectMany(m => _workspacePanelsByModule[m.ModuleId]).ToArray();
            _workspaceViewDirty = true;
        }

        private void EnsureWorkspaceViewCache()
        {
            string search = HasWorkspaceSearch ? (_search ?? string.Empty) : string.Empty;
            if (!_workspaceViewDirty && ReferenceEquals(_workspaceViewCatalog, _catalog) &&
                ReferenceEquals(_workspaceViewRegistry, _workspaceRegistry) && _workspaceViewSearch == search)
                return;

            _visibleWorkspaceModules = _catalog.VisibleWorkspaceModules
                .Where(m => !HasWorkspaceSearch || Matches(m.DisplayName) || Matches(m.Description) || Matches(m.ModuleId) || m.Panels.Any(PanelMatchesSearch))
                .Select(m => new DashboardModule(
                    m.ModuleId, m.DisplayName, m.Description, m.Order, m.DocumentationPath, m.DocumentationUrl, m.Source, m.Entries,
                    panels: m.Panels.Where(p => (_workspaceRegistry?.IsAvailable(p) ?? false) && PanelMatchesSearch(p)).ToArray(),
                    schemaVersion: m.SchemaVersion, scope: m.Scope, projectId: m.ProjectId, projectDisplayName: m.ProjectDisplayName))
                .Where(m => m.Panels.Count > 0)
                .ToArray();

            var visByMod = _visibleWorkspaceModules.ToDictionary(m => m.ModuleId, StringComparer.Ordinal);
            var modViews = new List<WorkspaceModuleView>();
            var visPanels = new List<WorkspacePanelView>();
            foreach (var mod in _orderedWorkspaceModules)
            {
                if (!visByMod.TryGetValue(mod.ModuleId, out var vm) || !_workspacePanelsByModule.TryGetValue(mod.ModuleId, out var ordered)) continue;
                var allowed = new HashSet<string>(vm.Panels.Select(p => p.FullId), StringComparer.Ordinal);
                var panels = ordered.Where(v => allowed.Contains(v.Panel.FullId)).ToArray();
                modViews.Add(new WorkspaceModuleView(vm, panels));
                visPanels.AddRange(panels);
            }
            _visibleWorkspaceModuleViews = modViews.ToArray();
            _visibleWorkspacePanels = visPanels.ToArray();
            _workspaceViewCatalog = _catalog;
            _workspaceViewRegistry = _workspaceRegistry;
            _workspaceViewSearch = search;
            _workspaceViewDirty = false;
        }

        private void ResolveWorkspaceSelection()
        {
            if (!string.IsNullOrEmpty(_selectedPanelFullId) && !IsWorkspacePanelAvailable(_selectedPanelFullId))
                SelectWorkspacePanel(string.Empty, syncHost: false);

            if (string.IsNullOrEmpty(_selectedPanelFullId) && _visibleWorkspacePanels.Length > 0)
                SelectWorkspacePanel(_visibleWorkspacePanels[0].Panel.FullId, syncHost: false);
            else if (!string.IsNullOrEmpty(_selectedPanelFullId) && (_helpPanel == null || _helpPanel.FullId != _selectedPanelFullId) &&
                     _workspacePanelsById.TryGetValue(_selectedPanelFullId, out var view))
                SelectContext(view.Module, null, view.Panel, showDrawer: false);
        }

        private bool IsWorkspacePanelAvailable(string fullId) =>
            _workspacePanelsById.TryGetValue(fullId, out var v) && (_workspaceRegistry?.IsAvailable(v.Panel) ?? false);

        private void ReorderWorkspaceModule(string draggedId, string targetId, bool before)
        {
            var next = DashboardWorkspaceOrder.Move(_workspaceModuleOrder, _catalog.VisibleWorkspaceModules.Select(m => m.ModuleId).ToArray(), draggedId, targetId, before);
            _workspaceModuleOrder.Clear(); _workspaceModuleOrder.AddRange(next);
            RebuildWorkspacePanelOrder(); SaveViewState(); RebuildSidebarItems(force: true);
        }

        private void ReorderWorkspacePanel(string draggedId, string targetId, bool before)
        {
            if (!PanelsShareWorkspaceModule(draggedId, targetId)) return;
            var next = DashboardWorkspaceOrder.Move(_workspacePanelOrder, _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).Select(p => p.FullId).ToArray(), draggedId, targetId, before);
            _workspacePanelOrder.Clear(); _workspacePanelOrder.AddRange(next);
            RebuildWorkspacePanelOrder(); SaveViewState(); RebuildSidebarItems(force: true);
        }

        private bool PanelsShareWorkspaceModule(string a, string b) =>
            _workspacePanelsById.TryGetValue(a, out var va) && _workspacePanelsById.TryGetValue(b, out var vb) && va.Module.ModuleId == vb.Module.ModuleId;

        private void DrawLegacyWorkspaceContent(IReadOnlyList<DashboardModule> modules)
        {
            var descriptor = modules.SelectMany(m => m.Panels).FirstOrDefault(p => string.Equals(p.FullId, _selectedPanelFullId, StringComparison.Ordinal));
            if (descriptor == null) return;

            _workspaceContentScroll = EditorGUILayout.BeginScrollView(_workspaceContentScroll);
            if (!IsAvailable(descriptor))
            {
                DeactivateWorkspacePanel();
                EditorGUILayout.HelpBox(descriptor.Availability == DashboardEntryAvailability.EditMode ? DashboardText.EditModeOnly(descriptor.DisplayName) : DashboardText.PlayModeOnly(descriptor.DisplayName), MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }
            if (_failedWorkspacePanels.Contains(descriptor.FullId))
            {
                EditorGUILayout.HelpBox(DashboardText.PanelLoadFailed, MessageType.Error);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(DashboardText.GoToDiagnostics)) { _page = 1; _showContext = false; SaveViewState(); QueueHostStateSync(); }
                    if (GUILayout.Button(DashboardText.Retry)) { _failedWorkspacePanels.Remove(descriptor.FullId); RemoveWorkspaceDiagnostics(descriptor.FullId); QueueHostStateSync(); }
                }
                EditorGUILayout.EndScrollView();
                return;
            }
            if (_deferRestoredPanelActivation && !_hasDrawnShell) { EditorGUILayout.HelpBox(DashboardText.LoadingPanel, MessageType.Info); EditorGUILayout.EndScrollView(); return; }

            if (EnsureActiveWorkspacePanel(descriptor))
            {
                if (_activePanel is IEditorWorkspaceVisualElementPanel nativePanel && _hostInitialized && EnsureNativeWorkspaceViewMounted(nativePanel, _activePanelContext))
                { ApplyPendingWorkspaceRoute(); QueueHostStateSync(); EditorGUILayout.EndScrollView(); return; }
                if (_activePanel == null || _activePanelContext == null) { EditorGUILayout.EndScrollView(); return; }
                ApplyPendingWorkspaceRoute();
                if (_activePanel == null || _activePanelContext == null) { EditorGUILayout.EndScrollView(); return; }

                float availW = _legacyPanelContainer != null && _legacyPanelContainer.layout.width > 1f ? _legacyPanelContainer.layout.width - 24f : 640f;
                _activePanelContext.AvailableWidth = Mathf.Max(1f, availW);
                try { _activePanel.OnGUI(_activePanelContext); }
                catch (Exception ex) { RethrowIfExitGui(ex); RecordWorkspaceFailure("workspace-panel-draw-failed", ex); }
            }
            EditorGUILayout.EndScrollView();
        }

        private void ApplyPendingWorkspaceRoute()
        {
            var route = _pendingWorkspaceRoute;
            if (route == null || _activePanelDescriptor == null || route.FullId != _activePanelDescriptor.FullId) return;
            _pendingWorkspaceRoute = null;
            _workspaceRouteMessage = string.Empty;
            if (string.IsNullOrWhiteSpace(route.SubrouteId)) return;
            if (_activePanel is IEditorWorkspaceRouteReceiver receiver)
            {
                try { if (receiver.TryApplyWorkspaceRoute(route.SubrouteId)) return; }
                catch (Exception ex) { RethrowIfExitGui(ex); RecordWorkspaceFailure("workspace-panel-route-failed", ex); return; }
            }
            _workspaceRouteMessage = "已打开配置工具，但未能定位到具体分类。";
        }

        private static void RethrowIfExitGui(Exception ex)
        {
            for (var c = ex; c != null; c = c.InnerException)
                if (c is ExitGUIException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(c).Throw();
        }

        private bool EnsureActiveWorkspacePanel(DashboardPanel descriptor)
        {
            if (_activePanel != null && _activePanelDescriptor != null && _activePanelDescriptor.FullId == descriptor.FullId) return true;
            DeactivateWorkspacePanel();
            DashboardDiagnostic diag = null;
            IEditorWorkspacePanel panel = null;
            if (_workspaceRegistry == null || !_workspaceRegistry.TryCreate(descriptor, out panel, out diag))
            {
                if (diag != null) RecordWorkspaceDiagnostic(descriptor, diag);
                _failedWorkspacePanels.Add(descriptor.FullId);
                return false;
            }
            _activePanelDescriptor = descriptor;
            _activePanel = panel;
            _activePanelContext = new EditorWorkspacePanelContext(this, descriptor.ModuleId, descriptor.Id, DrawWorkspaceAction, ExecuteWorkspaceAction);
            try
            {
                _activePanel.Activate(_activePanelContext);
                _nextPanelTick = EditorApplication.timeSinceStartup + Math.Max(0f, _activePanel.RefreshInterval);
                return true;
            }
            catch (Exception ex) { RecordWorkspaceFailure("workspace-panel-activate-failed", ex); return false; }
        }

        private void DeactivateWorkspacePanel()
        {
            UnmountNativeWorkspaceView();
            var panel = _activePanel;
            _activePanel = null; _activePanelContext = null; _activePanelDescriptor = null;
            if (panel == null) return;
            try { panel.Deactivate(); } catch (Exception ex) { Debug.LogException(ex); }
            try { panel.Dispose(); } catch (Exception ex) { Debug.LogException(ex); }
        }

        private bool ExecuteWorkspaceAction(EditorWorkspaceAction action) =>
            EditorWorkspaceActionExecutor.Execute(action, DashboardText.ConfirmAction, DashboardText.Continue, DashboardText.Cancel);

        private bool DrawWorkspaceAction(EditorWorkspaceAction action, GUILayoutOption[] options)
        {
            bool clicked;
            using (new EditorGUI.DisabledScope(!action.Enabled))
            {
                clicked = action.Style switch
                {
                    EditorWorkspaceActionStyle.Primary => EditorUiGUILayout.PrimaryButton(action.Content, options),
                    EditorWorkspaceActionStyle.Destructive => EditorUiGUILayout.DestructiveButton(action.Content, options),
                    _ => GUILayout.Button(action.Content, options)
                };
            }
            return clicked && ExecuteWorkspaceAction(action);
        }

        private void SelectWorkspacePanel(string fullId, bool preserveRouteContext = false, bool syncHost = true)
        {
            _deferRestoredPanelActivation = false;
            if (!preserveRouteContext) { _pendingWorkspaceRoute = null; _workspaceRouteSource = null; _workspaceRouteMessage = string.Empty; }
            if (string.Equals(_selectedPanelFullId, fullId, StringComparison.Ordinal))
            { SaveViewState(); if (syncHost) QueueHostStateSync(); return; }

            _selectedPanelFullId = fullId ?? string.Empty;
            _workspaceContentScroll = Vector2.zero;
            DeactivateWorkspacePanel();
            var panel = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).FirstOrDefault(p => p.FullId == _selectedPanelFullId);
            var module = panel == null ? null : _catalog.Modules.FirstOrDefault(m => m.ModuleId == panel.ModuleId);
            if (panel == null || module == null) { if (_helpPanel != null) ClearContext(); }
            else { RecordRecentWorkspacePanel(panel.FullId); SelectContext(module, null, panel, showDrawer: false); }
            SaveViewState();
            if (syncHost) QueueHostStateSync();
        }

        internal bool IsPanelPinned(string fullId) => !string.IsNullOrEmpty(fullId) && _pinnedPanels.Contains(fullId);

        internal void TogglePinWorkspacePanel(string fullId)
        {
            if (string.IsNullOrEmpty(fullId)) return;
            int idx = _pinnedPanels.IndexOf(fullId);
            if (idx >= 0) _pinnedPanels.RemoveAt(idx);
            else _pinnedPanels.Insert(0, fullId);
            SaveViewState();
            if (_activePanelDescriptor != null) UpdatePanelHeader(_activePanelDescriptor);
            RebuildSidebarItems(force: true);
        }

        private void RecordRecentWorkspacePanel(string fullId)
        {
            if (string.IsNullOrEmpty(fullId)) return;
            _recentPanels.RemoveAll(id => string.Equals(id, fullId, StringComparison.Ordinal));
            _recentPanels.Insert(0, fullId);
            if (_recentPanels.Count > 6) _recentPanels.RemoveRange(6, _recentPanels.Count - 6);
        }

        private void SelectContext(DashboardModule module, DashboardSurface surface, DashboardPanel panel, bool showDrawer)
        { _helpModule = module; _helpSurface = surface; _helpPanel = panel; _showContext = showDrawer; _showDeveloperInfo = false; }

        private void OpenContext(DashboardModule module, DashboardSurface surface, DashboardPanel panel)
        { SelectContext(module, surface, panel, showDrawer: true); SaveViewState(); QueueHostStateSync(); }

        private void ClearContext() { _helpModule = null; _helpSurface = null; _helpPanel = null; _showContext = _showDeveloperInfo = false; }

        bool IEditorWorkspaceNavigator.TryShowWorkspace(string moduleId, string panelId) => TryShowWorkspaceInternal(moduleId, panelId);
        bool IEditorWorkspaceRouteNavigator.TryShowWorkspace(EditorWorkspaceRoute route) => TryShowWorkspaceRouteInternal(route);

        private bool TryShowWorkspaceInternal(string moduleId, string panelId)
        {
            if (_catalogRefreshQueued && _catalog.Modules.Count == 0) RefreshCatalogNow();
            string fullId = (moduleId ?? string.Empty) + "/" + (panelId ?? string.Empty);
            var target = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).FirstOrDefault(p => p.FullId == fullId);
            if (!CanNavigateToWorkspacePanel(target)) return false;
            _page = 0; SelectWorkspacePanel(fullId); SaveViewState(); Repaint(); return true;
        }

        private bool TryShowWorkspaceRouteInternal(EditorWorkspaceRoute route)
        {
            if (route == null) return false;
            if (_catalogRefreshQueued && _catalog.Modules.Count == 0) RefreshCatalogNow();
            var target = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).FirstOrDefault(p => p.FullId == route.FullId);
            if (!CanNavigateToWorkspacePanel(target)) return false;
            _page = 0; _pendingWorkspaceRoute = route; _workspaceRouteSource = route.Source; _workspaceRouteMessage = string.Empty;
            SelectWorkspacePanel(route.FullId, preserveRouteContext: true); SaveViewState(); Repaint(); return true;
        }

        private bool CanNavigateToWorkspacePanel(DashboardPanel p) =>
            p != null && IsAvailable(p) && !_failedWorkspacePanels.Contains(p.FullId) && (_workspaceRegistry == null || _workspaceRegistry.IsAvailable(p));

        private void RestoreViewState()
        {
            var s = DashboardViewStateStore.Load();
            _page = Mathf.Clamp(s.Page, 0, PageNames.Length - 1);
            _search = s.Search; _selectedPanelFullId = s.SelectedPanelFullId;
            _workspaceModuleOrder.Clear(); _workspaceModuleOrder.AddRange(s.WorkspaceModuleOrder);
            _workspacePanelOrder.Clear(); _workspacePanelOrder.AddRange(s.WorkspacePanelOrder);
            _pinnedPanels.Clear(); _pinnedPanels.AddRange(s.PinnedPanelIds ?? Array.Empty<string>());
            _recentPanels.Clear(); _recentPanels.AddRange(s.RecentPanelIds ?? Array.Empty<string>());
            _sidebarScopeFilter = Mathf.Clamp(s.SidebarScopeFilter, 0, 3);
            _collapsedWorkspaceModules.Clear(); _collapsedWorkspaceModules.UnionWith(s.CollapsedWorkspaceModuleIds);
            _workspaceSidebarWidth = Mathf.Clamp(s.WorkspaceSidebarWidth, WorkspaceSidebarMinWidth, WorkspaceSidebarMaxWidth);
            _systemScroll = s.SystemScroll; _workspaceNavigationScroll = s.WorkspaceNavigationScroll;
            _workspaceContentScroll = s.WorkspaceContentScroll; _contextScroll = s.ContextScroll;
            if (!string.IsNullOrEmpty(s.RouteSourceModuleId) && !string.IsNullOrEmpty(s.RouteSourcePanelId) && !string.IsNullOrEmpty(s.RouteSourceDisplayName))
                _workspaceRouteSource = new EditorWorkspaceRouteSource(s.RouteSourceModuleId, s.RouteSourcePanelId, s.RouteSourceSubrouteId, s.RouteSourceDisplayName);
        }

        private void SaveViewState() => DashboardViewStateStore.Save(new DashboardViewState
        {
            Page = _page, Search = _search, SelectedPanelFullId = _selectedPanelFullId,
            WorkspaceModuleOrder = _workspaceModuleOrder.ToArray(), WorkspacePanelOrder = _workspacePanelOrder.ToArray(),
            PinnedPanelIds = _pinnedPanels.ToArray(), RecentPanelIds = _recentPanels.ToArray(), SidebarScopeFilter = _sidebarScopeFilter,
            CollapsedWorkspaceModuleIds = _collapsedWorkspaceModules.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            WorkspaceSidebarWidth = _workspaceSidebarWidth, SystemScroll = _systemScroll,
            WorkspaceNavigationScroll = _workspaceNavigationScroll, WorkspaceContentScroll = _workspaceContentScroll, ContextScroll = _contextScroll,
            RouteSourceModuleId = _workspaceRouteSource?.ModuleId ?? string.Empty, RouteSourcePanelId = _workspaceRouteSource?.PanelId ?? string.Empty,
            RouteSourceSubrouteId = _workspaceRouteSource?.SubrouteId ?? string.Empty, RouteSourceDisplayName = _workspaceRouteSource?.DisplayName ?? string.Empty
        });

        private bool PanelMatchesSearch(DashboardPanel p) =>
            Matches(p.DisplayName) || Matches(p.Description) || Matches(p.Usage) || Matches(p.Section) || Matches(p.ProviderId) || Matches(p.FullId);

        private static bool IsAvailable(DashboardPanel p) =>
            p.Availability == DashboardEntryAvailability.Always ||
            (p.Availability == DashboardEntryAvailability.EditMode && !EditorApplication.isPlaying) ||
            (p.Availability == DashboardEntryAvailability.PlayMode && EditorApplication.isPlaying);

        private void RecordWorkspaceFailure(string code, Exception ex)
        {
            if (_activePanelDescriptor == null) { Debug.LogException(ex); return; }
            RecordWorkspaceFailureForDescriptor(_activePanelDescriptor, code, ex);
            DeactivateWorkspacePanel(); QueueHostStateSync(); Repaint();
        }

        private void RecordWorkspaceFailureForDescriptor(DashboardPanel desc, string code, Exception ex)
        {
            if (desc == null) { Debug.LogException(ex); return; }
            _failedWorkspacePanels.Add(desc.FullId);
            RecordWorkspaceDiagnostic(desc, new DashboardDiagnostic(DashboardDiagnosticSeverity.Error, code, ex.GetBaseException().Message, desc.SourcePath, desc.ModuleId, desc.Id));
        }

        private void RecordWorkspaceDiagnostic(DashboardPanel desc, DashboardDiagnostic diag) =>
            _runtimeDiagnostics["workspace/" + desc.FullId + "/" + diag.Code] = diag;

        private void RemoveWorkspaceDiagnostics(string fullId)
        {
            string prefix = "workspace/" + fullId + "/";
            foreach (var k in _runtimeDiagnostics.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                _runtimeDiagnostics.Remove(k);
        }
    }
}
