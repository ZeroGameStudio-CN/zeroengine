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
        private void DrawHome()
        {
            EnsureWorkspaceViewCache();
            DashboardModule[] modules = _catalog.VisibleWorkspaceModules.ToArray();

            if (!string.IsNullOrEmpty(_selectedPanelFullId) &&
                !IsWorkspacePanelAvailable(_selectedPanelFullId))
            {
                SelectWorkspacePanel(string.Empty);
            }
            if (string.IsNullOrEmpty(_selectedPanelFullId) && _visibleWorkspacePanels.Length > 0)
                SelectWorkspacePanel(_visibleWorkspacePanels[0].Panel.FullId);
            else if (!string.IsNullOrEmpty(_selectedPanelFullId) &&
                      (_helpPanel == null || !string.Equals(_helpPanel.FullId, _selectedPanelFullId, StringComparison.Ordinal)))
            {
                WorkspacePanelView view = _workspacePanelsById[_selectedPanelFullId];
                SelectContext(view.Module, null, view.Panel, showDrawer: false);
            }

            DashboardWorkspaceSplitLayout splitLayout = CalculateWorkspaceSplitLayout(
                position.width,
                _workspaceSidebarWidth);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (_orderedWorkspaceModules.Length > 0)
                {
                    DrawWorkspaceNavigation(_visibleWorkspaceModuleViews, splitLayout.SidebarWidth);
                    DrawWorkspaceSidebarSplitter(splitLayout.SidebarWidth);
                    EditorGUILayout.Space(EditorUiTokens.SpaceSm);
                }
                using (new EditorGUILayout.VerticalScope(
                           GUILayout.Width(splitLayout.ContentWidth),
                           GUILayout.ExpandHeight(true)))
                    DrawHomeContent(modules);
            }
        }

        private void DrawHomeContent(IReadOnlyList<DashboardModule> modules)
        {
            if (!string.IsNullOrEmpty(_selectedPanelFullId))
            {
                DrawSelectedWorkspaceContent(modules);
                return;
            }

            DeactivateWorkspacePanel();
            if (ShouldShowContextDrawer())
            {
                DrawContextDrawer(
                    GUILayout.ExpandWidth(true),
                    GUILayout.MaxHeight(CompactContextDrawerMaxHeight));
                EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            }
            EditorGUILayout.HelpBox(
                HasWorkspaceSearch ? DashboardText.NoWorkspaceSearchResults : DashboardText.NoWorkspacePanels,
                MessageType.Info);
        }

        private void DrawSelectedWorkspaceContent(IReadOnlyList<DashboardModule> modules)
        {
            if (UsesSideContextDrawer())
            {
                using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                        DrawWorkspaceContent(modules);
                    EditorGUILayout.Space(EditorUiTokens.SpaceSm);
                    DrawContextDrawer(GUILayout.Width(ContextDrawerWidth), GUILayout.ExpandHeight(true));
                }
                return;
            }

            if (ShouldShowContextDrawer())
            {
                DrawContextDrawer(
                    GUILayout.ExpandWidth(true),
                    GUILayout.MaxHeight(CompactContextDrawerMaxHeight));
                EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            }
            DrawWorkspaceContent(modules);
        }

        private void DrawWorkspaceNavigation(
            IReadOnlyList<WorkspaceModuleView> moduleViews,
            float sidebarWidth)
        {
            if (Event.current.type == EventType.DragExited)
            {
                _workspaceModuleDropTargetId = string.Empty;
                _workspaceDropTargetId = string.Empty;
                Repaint();
            }
            using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card, GUILayout.Width(sidebarWidth)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool compactHeader = sidebarWidth < 132f;
                    if (!compactHeader)
                        GUILayout.Label(DashboardText.WorkspaceNavigation, EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    bool searchActive = HasWorkspaceSearch;
                    using (new EditorGUI.DisabledScope(searchActive || _orderedWorkspaceModules.Length == 0))
                    {
                        if (GUILayout.Button(
                                new GUIContent(
                                    DashboardText.ExpandAllGroups,
                                    DashboardText.ExpandAllGroupsTooltip),
                                EditorStyles.miniButtonLeft,
                                GUILayout.Width(26f)))
                        {
                            DashboardWorkspaceFoldout.SetAll(
                                _collapsedWorkspaceModules,
                                _orderedWorkspaceModules.Select(module => module.ModuleId),
                                expanded: true);
                            SaveViewState();
                        }
                        if (GUILayout.Button(
                                new GUIContent(
                                    DashboardText.CollapseAllGroups,
                                    DashboardText.CollapseAllGroupsTooltip),
                                EditorStyles.miniButtonRight,
                                GUILayout.Width(26f)))
                        {
                            DashboardWorkspaceFoldout.SetAll(
                                _collapsedWorkspaceModules,
                                _orderedWorkspaceModules.Select(module => module.ModuleId),
                                expanded: false);
                            SaveViewState();
                        }
                    }
                    using (new EditorGUI.DisabledScope(
                               _workspaceModuleOrder.Count == 0 && _workspacePanelOrder.Count == 0))
                    {
                        if (GUILayout.Button(
                                compactHeader
                                    ? new GUIContent("↺", DashboardText.ResetOrderTooltip)
                                    : new GUIContent(DashboardText.ResetOrder, DashboardText.ResetOrderTooltip),
                                EditorStyles.miniButton,
                                GUILayout.Width(compactHeader ? 26f : 44f)))
                        {
                            _workspaceModuleOrder.Clear();
                            _workspacePanelOrder.Clear();
                            RebuildWorkspacePanelOrder();
                            SaveViewState();
                        }
                    }
                }
                EditorGUILayout.Space(2f);
                DrawWorkspaceSearchControls(sidebarWidth);
                EditorGUILayout.Space(4f);
                _workspaceNavigationScroll = BeginStableVerticalScrollView(_workspaceNavigationScroll);
                foreach (WorkspaceModuleView moduleView in moduleViews)
                {
                    if (!DrawWorkspaceModuleHeader(moduleView.Module, moduleView.Panels.Length))
                        continue;
                    foreach (WorkspacePanelView item in moduleView.Panels)
                    {
                        if (DrawWorkspacePanelTab(moduleView.Module, item.Panel))
                            SelectWorkspacePanel(item.Panel.FullId);
                    }
                    EditorGUILayout.Space(2f);
                }
                EndStableVerticalScrollView(ref _workspaceNavigationScrollHasVerticalOverflow);
            }
        }

        private void RebuildWorkspacePanelOrder()
        {
            var modules = new Dictionary<string, DashboardModule>(StringComparer.Ordinal);
            var defaultModuleOrder = new List<string>();
            var items = new Dictionary<string, WorkspacePanelView>(StringComparer.Ordinal);
            var defaultPanelOrder = new List<string>();
            foreach (DashboardModule module in _catalog.VisibleWorkspaceModules)
            {
                if (!modules.ContainsKey(module.ModuleId))
                {
                    modules.Add(module.ModuleId, module);
                    defaultModuleOrder.Add(module.ModuleId);
                }
                foreach (DashboardPanel panel in module.Panels)
                {
                    if (items.ContainsKey(panel.FullId))
                        continue;
                    items[panel.FullId] = new WorkspacePanelView(module, panel);
                    defaultPanelOrder.Add(panel.FullId);
                }
            }

            _orderedWorkspaceModules = DashboardWorkspaceOrder.Visible(_workspaceModuleOrder, defaultModuleOrder)
                .Where(modules.ContainsKey)
                .Select(id => modules[id])
                .ToArray();
            string[] orderedPanelIds = DashboardWorkspaceOrder.Visible(_workspacePanelOrder, defaultPanelOrder);
            _workspacePanelsById.Clear();
            foreach (KeyValuePair<string, WorkspacePanelView> item in items)
                _workspacePanelsById.Add(item.Key, item.Value);
            _workspacePanelsByModule.Clear();
            foreach (DashboardModule module in _orderedWorkspaceModules)
            {
                _workspacePanelsByModule[module.ModuleId] = orderedPanelIds
                    .Where(items.ContainsKey)
                    .Select(id => items[id])
                    .Where(item => string.Equals(item.Module.ModuleId, module.ModuleId, StringComparison.Ordinal))
                    .ToArray();
            }
            _orderedWorkspacePanels = _orderedWorkspaceModules
                .SelectMany(module => _workspacePanelsByModule[module.ModuleId])
                .ToArray();
            _workspaceViewDirty = true;
        }

        private void EnsureWorkspaceViewCache()
        {
            string search = _search ?? string.Empty;
            if (!HasWorkspaceSearch)
                search = string.Empty;
            if (!_workspaceViewDirty &&
                ReferenceEquals(_workspaceViewCatalog, _catalog) &&
                ReferenceEquals(_workspaceViewRegistry, _workspaceRegistry) &&
                string.Equals(_workspaceViewSearch, search, StringComparison.Ordinal))
            {
                return;
            }

            _visibleWorkspaceModules = _catalog.VisibleWorkspaceModules
                .Where(module => ModulePanelMatchesSearch(module))
                .Select(module => new DashboardModule(
                    module.ModuleId,
                    module.DisplayName,
                    module.Description,
                    module.Order,
                    module.DocumentationPath,
                    module.DocumentationUrl,
                    module.Source,
                    module.Entries,
                    panels: module.Panels.Where(panel =>
                            (_workspaceRegistry?.IsAvailable(panel) ?? false) && PanelMatchesSearch(panel))
                        .ToArray(),
                    schemaVersion: module.SchemaVersion,
                    scope: module.Scope,
                    projectId: module.ProjectId,
                    projectDisplayName: module.ProjectDisplayName))
                .Where(module => module.Panels.Count > 0)
                .ToArray();

            var visibleModules = _visibleWorkspaceModules.ToDictionary(
                module => module.ModuleId,
                StringComparer.Ordinal);
            var moduleViews = new List<WorkspaceModuleView>();
            var visiblePanels = new List<WorkspacePanelView>();
            foreach (DashboardModule orderedModule in _orderedWorkspaceModules)
            {
                if (!visibleModules.TryGetValue(orderedModule.ModuleId, out DashboardModule visibleModule) ||
                    !_workspacePanelsByModule.TryGetValue(orderedModule.ModuleId, out WorkspacePanelView[] orderedPanels))
                {
                    continue;
                }

                var visiblePanelIds = new HashSet<string>(
                    visibleModule.Panels.Select(panel => panel.FullId),
                    StringComparer.Ordinal);
                WorkspacePanelView[] panels = orderedPanels
                    .Where(item => visiblePanelIds.Contains(item.Panel.FullId))
                    .ToArray();
                moduleViews.Add(new WorkspaceModuleView(visibleModule, panels));
                visiblePanels.AddRange(panels);
            }

            _visibleWorkspaceModuleViews = moduleViews.ToArray();
            _visibleWorkspacePanels = visiblePanels.ToArray();
            _workspaceViewCatalog = _catalog;
            _workspaceViewRegistry = _workspaceRegistry;
            _workspaceViewSearch = search;
            _workspaceViewDirty = false;
        }

        private bool DrawWorkspaceModuleHeader(DashboardModule module, int panelCount)
        {
            Rect rowRect = GUILayoutUtility.GetRect(1f, 26f, GUILayout.ExpandWidth(true));
            Rect handleRect = new Rect(rowRect.x + 2f, rowRect.y, 18f, rowRect.height);
            Rect countRect = new Rect(
                rowRect.xMax - WorkspaceNavigationRightInset - 28f,
                rowRect.y,
                28f,
                rowRect.height);
            Rect foldoutRect = new Rect(
                handleRect.xMax + 2f,
                rowRect.y,
                Mathf.Max(1f, countRect.x - handleRect.xMax - 4f),
                rowRect.height);
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(rowRect, EditorUiPalette.Current.RaisedSurface);
            EditorGUIUtility.AddCursorRect(handleRect, MouseCursor.Pan);
            GUI.Label(
                handleRect,
                new GUIContent("≡", DashboardText.ReorderWorkspaceModulesTooltip),
                EditorStyles.centeredGreyMiniLabel);
            GUI.Label(
                countRect,
                new GUIContent(panelCount.ToString(), DashboardText.WorkspaceNavigationTooltip),
                EditorStyles.centeredGreyMiniLabel);

            bool searchActive = HasWorkspaceSearch;
            bool expanded = DashboardWorkspaceFoldout.IsExpanded(
                _collapsedWorkspaceModules,
                module.ModuleId,
                searchActive);
            bool nextExpanded = EditorGUI.Foldout(
                foldoutRect,
                expanded,
                new GUIContent(
                    module.DisplayName,
                    DashboardText.WorkspaceGroupTooltip(module.Description, searchActive)),
                toggleOnLabelClick: true);
            if (!searchActive && nextExpanded != expanded)
            {
                if (nextExpanded)
                    _collapsedWorkspaceModules.Remove(module.ModuleId);
                else
                    _collapsedWorkspaceModules.Add(module.ModuleId);
                expanded = nextExpanded;
                SaveViewState();
            }

            HandleWorkspaceModuleDrag(handleRect, rowRect, module.ModuleId);
            if (Event.current.type == EventType.Repaint &&
                string.Equals(_workspaceModuleDropTargetId, module.ModuleId, StringComparison.Ordinal))
            {
                float y = _workspaceModuleDropBefore ? rowRect.y : rowRect.yMax - 2f;
                EditorGUI.DrawRect(new Rect(rowRect.x, y, rowRect.width, 2f), AccentColor);
            }
            return expanded;
        }

        private void DrawWorkspaceSidebarSplitter(float sidebarWidth)
        {
            Rect splitterRect = GUILayoutUtility.GetRect(
                WorkspaceSidebarSplitterWidth,
                WorkspaceSidebarSplitterWidth,
                GUILayout.Width(WorkspaceSidebarSplitterWidth),
                GUILayout.ExpandHeight(true));
            GUI.Label(
                splitterRect,
                new GUIContent(string.Empty, DashboardText.ResizeWorkspaceNavigationTooltip));
            EditorGUIUtility.AddCursorRect(splitterRect, MouseCursor.ResizeHorizontal);
            int controlId = GUIUtility.GetControlID(FocusType.Passive, splitterRect);
            Event current = Event.current;
            switch (current.GetTypeForControl(controlId))
            {
                case EventType.MouseDown when current.button == 0 && splitterRect.Contains(current.mousePosition):
                    GUIUtility.hotControl = controlId;
                    current.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == controlId:
                    _workspaceSidebarWidth = Mathf.Clamp(
                        sidebarWidth + current.delta.x,
                        WorkspaceSidebarMinWidth,
                        WorkspaceSidebarMaxWidth);
                    current.Use();
                    Repaint();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == controlId:
                    GUIUtility.hotControl = 0;
                    SaveViewState();
                    current.Use();
                    break;
                case EventType.Repaint:
                    EditorGUI.DrawRect(
                        new Rect(splitterRect.center.x, splitterRect.y, 1f, splitterRect.height),
                        EditorUiPalette.Current.Border);
                    break;
            }
        }

        private bool IsWorkspaceNavigationDuplicate(DashboardEntry entry)
        {
            if (entry == null || entry.Safety != DashboardEntrySafety.Navigation || _workspaceRegistry == null)
                return false;
            return _workspacePanelsById.TryGetValue(entry.FullId, out WorkspacePanelView view) &&
                   _workspaceRegistry.IsAvailable(view.Panel);
        }

        internal static DashboardWorkspaceSplitLayout CalculateWorkspaceSplitLayout(
            float windowWidth,
            float preferredSidebarWidth)
        {
            return DashboardWorkspaceLayout.CalculateSplitLayout(
                windowWidth,
                preferredSidebarWidth,
                DashboardPageHorizontalInset * 2f + WorkspaceSidebarSplitterWidth +
                EditorUiTokens.SpaceSm + 16f,
                WorkspaceSidebarMinWidth,
                WorkspaceSidebarMaxWidth,
                WorkspaceSidebarMaximumFraction);
        }

        internal static bool UsesWorkspaceSearch(int page, string search)
        {
            return page == 0 && !string.IsNullOrWhiteSpace(search);
        }

        internal static bool ReservesWorkspaceNavigationScrollbar()
        {
            return true;
        }

        internal static bool ShouldShowStableVerticalScrollbar(float contentHeight, float viewportHeight)
        {
            return contentHeight > viewportHeight + StableScrollbarVisibilityEpsilon;
        }

        private static Vector2 BeginStableVerticalScrollView(Vector2 scrollPosition)
        {
            return GUILayout.BeginScrollView(
                scrollPosition,
                false,
                true,
                GUI.skin.horizontalScrollbar,
                GUI.skin.verticalScrollbar);
        }

        private void EndStableVerticalScrollView(ref bool hasVerticalOverflow)
        {
            Rect contentRect = GUILayoutUtility.GetLastRect();
            Color originalColor = GUI.color;
            try
            {
                if (!hasVerticalOverflow)
                    GUI.color = new Color(originalColor.r, originalColor.g, originalColor.b, 0f);
                EditorGUILayout.EndScrollView();
            }
            finally
            {
                GUI.color = originalColor;
            }

            if (Event.current == null || Event.current.type != EventType.Repaint)
                return;

            Rect viewportRect = GUILayoutUtility.GetLastRect();
            bool nextHasVerticalOverflow = ShouldShowStableVerticalScrollbar(
                Mathf.Max(0f, contentRect.yMax),
                Mathf.Max(0f, viewportRect.height));
            if (nextHasVerticalOverflow == hasVerticalOverflow)
                return;

            hasVerticalOverflow = nextHasVerticalOverflow;
            Repaint();
        }

        private bool IsWorkspacePanelAvailable(string fullId)
        {
            return _workspacePanelsById.TryGetValue(fullId, out WorkspacePanelView view) &&
                   (_workspaceRegistry?.IsAvailable(view.Panel) ?? false);
        }

        private void HandleWorkspaceModuleDrag(Rect handleRect, Rect rowRect, string moduleId)
        {
            Event current = Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && handleRect.Contains(current.mousePosition))
            {
                _pressedWorkspaceModuleId = moduleId;
                current.Use();
                return;
            }
            if (current.type == EventType.MouseDrag &&
                string.Equals(_pressedWorkspaceModuleId, moduleId, StringComparison.Ordinal))
            {
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.SetGenericData(WorkspaceModuleDragDataKey, moduleId);
                DragAndDrop.StartDrag(DashboardText.ReorderWorkspaceModules);
                _pressedWorkspaceModuleId = string.Empty;
                current.Use();
                return;
            }
            if (current.type == EventType.MouseUp)
                _pressedWorkspaceModuleId = string.Empty;

            string draggedModuleId = DragAndDrop.GetGenericData(WorkspaceModuleDragDataKey) as string;
            if (string.IsNullOrEmpty(draggedModuleId) ||
                string.Equals(draggedModuleId, moduleId, StringComparison.Ordinal) ||
                !rowRect.Contains(current.mousePosition))
            {
                return;
            }
            if (current.type != EventType.DragUpdated && current.type != EventType.DragPerform)
                return;

            _workspaceModuleDropTargetId = moduleId;
            _workspaceModuleDropBefore = current.mousePosition.y < rowRect.center.y;
            DragAndDrop.visualMode = DragAndDropVisualMode.Move;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                ReorderWorkspaceModule(draggedModuleId, moduleId, _workspaceModuleDropBefore);
                _workspaceModuleDropTargetId = string.Empty;
            }
            current.Use();
            Repaint();
        }

        private void ReorderWorkspaceModule(string draggedModuleId, string targetModuleId, bool before)
        {
            string[] defaultOrder = _catalog.VisibleWorkspaceModules
                .Select(module => module.ModuleId)
                .ToArray();
            string[] next = DashboardWorkspaceOrder.Move(
                _workspaceModuleOrder,
                defaultOrder,
                draggedModuleId,
                targetModuleId,
                before);
            _workspaceModuleOrder.Clear();
            _workspaceModuleOrder.AddRange(next);
            RebuildWorkspacePanelOrder();
            SaveViewState();
        }

        private bool DrawWorkspacePanelTab(DashboardModule module, DashboardPanel panel)
        {
            Rect rowRect = GUILayoutUtility.GetRect(1f, 28f, GUILayout.ExpandWidth(true));
            DashboardWorkspacePanelLayout layout = DashboardWorkspaceLayout.CalculatePanelLayout(
                rowRect,
                WorkspacePanelHandleInset,
                WorkspacePanelHandleWidth,
                WorkspacePanelGap,
                WorkspaceNavigationRightInset,
                WorkspacePanelVerticalInset,
                WorkspaceSelectionBarWidth);
            Rect handleRect = layout.HandleRect;
            Rect buttonRect = layout.ButtonRect;
            EditorGUIUtility.AddCursorRect(handleRect, MouseCursor.Pan);
            bool showHandle = handleRect.Contains(Event.current.mousePosition) ||
                              string.Equals(_pressedWorkspacePanelId, panel.FullId, StringComparison.Ordinal) ||
                              string.Equals(
                                  DragAndDrop.GetGenericData(WorkspacePanelDragDataKey) as string,
                                  panel.FullId,
                                  StringComparison.Ordinal);
            Color previousGuiColor = GUI.color;
            Color handleColor = previousGuiColor;
            handleColor.a *= showHandle ? 1f : 0.2f;
            GUI.color = handleColor;
            GUI.Label(
                handleRect,
                new GUIContent("⋮", DashboardText.ReorderWorkspacePanelsTooltip),
                EditorStyles.centeredGreyMiniLabel);
            GUI.color = previousGuiColor;

            bool selected = string.Equals(_selectedPanelFullId, panel.FullId, StringComparison.Ordinal);
            Color previous = GUI.backgroundColor;
            if (selected)
                GUI.backgroundColor = EditorUiPalette.Current.Selection;

            GUIStyle baseButtonStyle = selected ? EditorStyles.miniButtonMid : EditorStyles.miniButton;
            DashboardWorkspaceOriginPresentation origin = ResolveWorkspacePanelOrigin(
                module,
                panel,
                _catalog.InstalledPackages);
            var originContent = new GUIContent(origin.ShortLabel);
            float originWidth = EditorStyles.miniBoldLabel.CalcSize(originContent).x +
                                WorkspaceOriginBadgeHorizontalPadding;
            float titleWidth = baseButtonStyle.CalcSize(new GUIContent(panel.DisplayName)).x;
            bool showOrigin = ShouldShowWorkspaceModuleOriginBadge(buttonRect.width, titleWidth, originWidth);
            GUIStyle buttonStyle = baseButtonStyle;
            if (showOrigin)
            {
                buttonStyle = new GUIStyle(baseButtonStyle);
                buttonStyle.padding.right += Mathf.CeilToInt(originWidth + WorkspaceOriginBadgeGap);
            }

            bool clicked = GUI.Button(
                buttonRect,
                new GUIContent(panel.DisplayName, BuildWorkspacePanelTooltip(origin, panel)),
                buttonStyle);
            GUI.backgroundColor = previous;
            if (showOrigin && Event.current.type == EventType.Repaint)
            {
                Rect originRect = new Rect(
                    buttonRect.xMax - originWidth - WorkspaceOriginBadgeGap,
                    buttonRect.y,
                    originWidth,
                    buttonRect.height);
                var originStyle = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip
                };
                originStyle.normal.textColor = selected ? Color.white : AccentColor;
                GUI.Label(originRect, originContent, originStyle);
            }
            if (Event.current.type == EventType.Repaint && selected)
                EditorGUI.DrawRect(layout.SelectionRect, AccentColor);

            HandleWorkspacePanelDrag(handleRect, rowRect, panel.FullId);
            if (Event.current.type == EventType.Repaint &&
                string.Equals(_workspaceDropTargetId, panel.FullId, StringComparison.Ordinal))
            {
                float y = _workspaceDropBefore ? rowRect.y : rowRect.yMax - 2f;
                EditorGUI.DrawRect(new Rect(rowRect.x, y, rowRect.width, 2f), AccentColor);
            }
            return clicked;
        }

        private void HandleWorkspacePanelDrag(Rect handleRect, Rect rowRect, string panelFullId)
        {
            Event current = Event.current;
            if (current.type == EventType.MouseDown && current.button == 0 && handleRect.Contains(current.mousePosition))
            {
                _pressedWorkspacePanelId = panelFullId;
                current.Use();
                return;
            }
            if (current.type == EventType.MouseDrag &&
                string.Equals(_pressedWorkspacePanelId, panelFullId, StringComparison.Ordinal))
            {
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.SetGenericData(WorkspacePanelDragDataKey, panelFullId);
                DragAndDrop.StartDrag(DashboardText.ReorderWorkspacePanels);
                _pressedWorkspacePanelId = string.Empty;
                current.Use();
                return;
            }
            if (current.type == EventType.MouseUp)
                _pressedWorkspacePanelId = string.Empty;

            string draggedPanelId = DragAndDrop.GetGenericData(WorkspacePanelDragDataKey) as string;
            if (string.IsNullOrEmpty(draggedPanelId) ||
                string.Equals(draggedPanelId, panelFullId, StringComparison.Ordinal) ||
                !PanelsShareWorkspaceModule(draggedPanelId, panelFullId) ||
                !rowRect.Contains(current.mousePosition))
            {
                return;
            }

            if (current.type != EventType.DragUpdated && current.type != EventType.DragPerform)
                return;
            _workspaceDropTargetId = panelFullId;
            _workspaceDropBefore = current.mousePosition.y < rowRect.center.y;
            DragAndDrop.visualMode = DragAndDropVisualMode.Move;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                ReorderWorkspacePanel(draggedPanelId, panelFullId, _workspaceDropBefore);
                _workspaceDropTargetId = string.Empty;
            }
            current.Use();
            Repaint();
        }

        private void ReorderWorkspacePanel(string draggedPanelId, string targetPanelId, bool before)
        {
            if (!PanelsShareWorkspaceModule(draggedPanelId, targetPanelId))
                return;
            string[] defaultOrder = _catalog.VisibleWorkspaceModules
                .SelectMany(module => module.Panels)
                .Select(panel => panel.FullId)
                .ToArray();
            string[] next = DashboardWorkspaceOrder.Move(
                _workspacePanelOrder,
                defaultOrder,
                draggedPanelId,
                targetPanelId,
                before);
            _workspacePanelOrder.Clear();
            _workspacePanelOrder.AddRange(next);
            RebuildWorkspacePanelOrder();
            SaveViewState();
        }

        private bool PanelsShareWorkspaceModule(string firstPanelId, string secondPanelId)
        {
            return _workspacePanelsById.TryGetValue(firstPanelId, out WorkspacePanelView first) &&
                   _workspacePanelsById.TryGetValue(secondPanelId, out WorkspacePanelView second) &&
                   string.Equals(first.Module.ModuleId, second.Module.ModuleId, StringComparison.Ordinal);
        }
    }
}
