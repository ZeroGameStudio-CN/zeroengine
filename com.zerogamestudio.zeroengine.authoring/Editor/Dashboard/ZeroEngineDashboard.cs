using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    [EditorUiSurface]
    public sealed partial class ZeroEngineDashboard : EditorWindow, IEditorWorkspaceNavigator, IEditorWorkspaceRouteNavigator
    {
        private const string WorkspaceModuleDragDataKey = "ZGS.Workbench.WorkspaceModule";
        private const string WorkspacePanelDragDataKey = "ZGS.Workbench.WorkspacePanel";
        private const float WorkspaceSidebarMinWidth = 148f;
        private const float WorkspaceSidebarMaxWidth = 360f;
        private const float WorkspaceSidebarMaximumFraction = 0.42f;
        private const float WorkspaceSidebarSplitterWidth = 6f;
        private const float DashboardPageHorizontalInset = 12f;
        private const float WorkspaceNavigationRightInset = 8f;
        private const float WorkspacePanelHandleInset = 12f;
        private const float WorkspacePanelHandleWidth = 14f;
        private const float WorkspacePanelGap = 2f;
        private const float WorkspacePanelVerticalInset = 4f;
        private const float WorkspaceSelectionBarWidth = 3f;
        private const float WorkspaceOriginBadgeGap = 4f;
        private const float WorkspaceOriginBadgeHorizontalPadding = 8f;
        private const float StableScrollbarVisibilityEpsilon = 0.5f;
        private const float ContextDrawerWidth = 320f;
        private const float CompactContextDrawerMaxHeight = 240f;

        private static readonly GUIContent[] PageNames =
        {
            new GUIContent(DashboardText.Home, DashboardText.HomeTooltip),
            new GUIContent(DashboardText.System, DashboardText.SystemTooltip)
        };

        private readonly Dictionary<string, DashboardDiagnostic> _runtimeDiagnostics =
            new Dictionary<string, DashboardDiagnostic>(StringComparer.Ordinal);
        private readonly List<string> _workspaceModuleOrder = new List<string>();
        private readonly List<string> _workspacePanelOrder = new List<string>();
        private readonly HashSet<string> _collapsedWorkspaceModules = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, WorkspacePanelView> _workspacePanelsById =
            new Dictionary<string, WorkspacePanelView>(StringComparer.Ordinal);
        private readonly Dictionary<string, WorkspacePanelView[]> _workspacePanelsByModule =
            new Dictionary<string, WorkspacePanelView[]>(StringComparer.Ordinal);
        private DashboardModule[] _orderedWorkspaceModules = Array.Empty<DashboardModule>();
        private WorkspacePanelView[] _orderedWorkspacePanels = Array.Empty<WorkspacePanelView>();
        private DashboardModule[] _visibleWorkspaceModules = Array.Empty<DashboardModule>();
        private WorkspaceModuleView[] _visibleWorkspaceModuleViews = Array.Empty<WorkspaceModuleView>();
        private WorkspacePanelView[] _visibleWorkspacePanels = Array.Empty<WorkspacePanelView>();
        private SystemPackageView[] _systemPackageViews = Array.Empty<SystemPackageView>();
        private DashboardCatalog _workspaceViewCatalog;
        private DashboardWorkspaceRegistry _workspaceViewRegistry;
        private string _workspaceViewSearch;
        private bool _workspaceViewDirty = true;

        private DashboardCatalog _catalog = DashboardCatalog.Empty;
        private int _page;
        private string _search = string.Empty;
        private bool _focusSearch;
        private Vector2 _systemScroll;
        private Vector2 _workspaceNavigationScroll;
        private Vector2 _workspaceContentScroll;
        private Vector2 _contextScroll;
        private bool _systemScrollHasVerticalOverflow;
        private bool _workspaceNavigationScrollHasVerticalOverflow;
        private bool _workspaceContentScrollHasVerticalOverflow;
        private bool _contextScrollHasVerticalOverflow;
        private float _workspaceSidebarWidth = DashboardViewState.DefaultWorkspaceSidebarWidth;
        private bool _showInstalledPackages = true;
        private bool _showConnectedPackages = true;
        private bool _showPackageIssues = true;
        private bool _showPackagesWithoutWorkspaceEntry = true;
        private bool _showAvailablePackages = true;
        private bool _showProjectAdapters;
        private bool _showContext;
        private bool _showDeveloperInfo;
        private string _selectedPanelFullId = string.Empty;
        private DashboardModule _helpModule;
        private DashboardSurface _helpSurface;
        private DashboardPanel _helpPanel;
        private DashboardWorkspaceRegistry _workspaceRegistry;
        private DashboardActionRegistry _actionRegistry;
        private DashboardPanel _activePanelDescriptor;
        private IEditorWorkspacePanel _activePanel;
        private EditorWorkspacePanelContext _activePanelContext;
        private double _nextPanelTick;
        private bool _catalogLoading;
        private bool _catalogRefreshQueued;
        private bool _hasDrawnShell;
        private bool _deferRestoredPanelActivation;
        private AddAndRemoveRequest _packageOperation;
        private string _packageOperationLabel = string.Empty;
        private string _packageOperationMessage = string.Empty;
        private MessageType _packageOperationMessageType;
        private string _pressedWorkspaceModuleId = string.Empty;
        private string _pressedWorkspacePanelId = string.Empty;
        private string _workspaceModuleDropTargetId = string.Empty;
        private bool _workspaceModuleDropBefore;
        private string _workspaceDropTargetId = string.Empty;
        private bool _workspaceDropBefore;
        private readonly HashSet<string> _failedWorkspacePanels = new HashSet<string>(StringComparer.Ordinal);
        private EditorWorkspaceRoute _pendingWorkspaceRoute;
        private EditorWorkspaceRouteSource _workspaceRouteSource;
        private string _workspaceRouteMessage = string.Empty;

        [MenuItem("ZGS/工作台")]
        public static void ShowWindow()
        {
            ZeroEngineDashboard window = GetWindow<ZeroEngineDashboard>(DashboardText.WindowTitle);
            window.titleContent = new GUIContent(DashboardText.WindowTitle, DashboardText.HomeTooltip);
            window.minSize = new Vector2(980f, 560f);
            window._focusSearch = true;
            window.Show();
            window.Focus();
        }

        public static void ShowWorkspace(string moduleId, string panelId)
        {
            ShowWindow();
            ZeroEngineDashboard window = GetWindow<ZeroEngineDashboard>(DashboardText.WindowTitle);
            window.TryShowWorkspaceInternal(moduleId, panelId);
            window.Show();
            window.Focus();
            window.Repaint();
        }

        private void OnEnable()
        {
            UnityEditor.PackageManager.Events.registeredPackages += OnRegisteredPackages;
            DashboardDescriptorAssetPostprocessor.DescriptorsChanged += InvalidateAndQueueCatalogRefresh;
            EditorApplication.update += OnEditorUpdate;
            minSize = new Vector2(980f, 560f);
            RestoreViewState();
            _hasDrawnShell = false;
            _deferRestoredPanelActivation = !string.IsNullOrEmpty(_selectedPanelFullId);
            if (DashboardCatalogSession.TryGet(out DashboardCatalog cachedCatalog))
                ApplyCatalog(cachedCatalog);
            else
                QueueCatalogRefresh();
        }

        private void OnDisable()
        {
            UnityEditor.PackageManager.Events.registeredPackages -= OnRegisteredPackages;
            DashboardDescriptorAssetPostprocessor.DescriptorsChanged -= InvalidateAndQueueCatalogRefresh;
            EditorApplication.update -= OnEditorUpdate;
            _catalogRefreshQueued = false;
            _hostSyncQueued = false;
            SaveViewState();
            DeactivateWorkspacePanel();
            _actionRegistry = null;
        }

        private void OnRegisteredPackages(PackageRegistrationEventArgs eventArgs)
        {
            InvalidateAndQueueCatalogRefresh();
        }

        private void InvalidateAndQueueCatalogRefresh()
        {
            DashboardCatalogSession.Invalidate();
            QueueCatalogRefresh();
        }

        private void QueueCatalogRefresh()
        {
            if (_catalogRefreshQueued)
                return;
            _catalogLoading = true;
            _catalogRefreshQueued = true;
            Repaint();
        }

        private void RefreshCatalogNow()
        {
            _catalogRefreshQueued = false;
            DashboardCatalog catalog;
            try
            {
                catalog = DashboardCatalogDiscovery.Discover();
                DashboardCatalogSession.Store(catalog);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                catalog = new DashboardCatalog(
                    Array.Empty<DashboardModule>(),
                    Array.Empty<DashboardInstalledPackage>(),
                    new[]
                    {
                        new DashboardDiagnostic(
                            DashboardDiagnosticSeverity.Error,
                            "catalog-refresh-failed",
                            exception.Message,
                            string.Empty)
                    });
            }

            ApplyCatalog(catalog);
        }

        private void ApplyCatalog(DashboardCatalog catalog)
        {
            DeactivateWorkspacePanel();
            _catalog = catalog ?? DashboardCatalog.Empty;
            _systemPackageViews = BuildSystemPackageViews(_catalog);
            _catalogLoading = false;
            RebuildWorkspacePanelOrder();

            _runtimeDiagnostics.Clear();
            _failedWorkspacePanels.Clear();
            _workspaceRegistry = DashboardWorkspaceRegistry.Build(_catalog);
            _actionRegistry = DashboardActionRegistry.Build(_catalog);
            foreach (DashboardDiagnostic diagnostic in _workspaceRegistry.Diagnostics)
                _runtimeDiagnostics["workspace/" + diagnostic.ModuleId + "/" + diagnostic.EntryId + "/" + diagnostic.Code] = diagnostic;
            foreach (DashboardDiagnostic diagnostic in _actionRegistry.Diagnostics)
                _runtimeDiagnostics["action/" + diagnostic.ModuleId + "/" + diagnostic.EntryId + "/" + diagnostic.Code] = diagnostic;
            if (_catalog.Diagnostics.Count > 0)
            {
                Debug.LogWarning(
                    "[ZeroEngine Dashboard] Catalog refreshed with " +
                    _catalog.Diagnostics.Count +
                    " diagnostic(s). Open the Diagnostics page for details.");
            }

            if (!string.IsNullOrEmpty(_selectedPanelFullId) &&
                !_catalog.VisibleWorkspaceModules.SelectMany(module => module.Panels)
                    .Any(panel => string.Equals(panel.FullId, _selectedPanelFullId, StringComparison.Ordinal)))
            {
                _selectedPanelFullId = string.Empty;
                DeactivateWorkspacePanel();
                SaveViewState();
            }
            if (_workspaceRouteSource != null)
            {
                string sourceFullId = _workspaceRouteSource.ModuleId + "/" + _workspaceRouteSource.PanelId;
                bool sourceExists = _catalog.VisibleWorkspaceModules.SelectMany(module => module.Panels)
                    .Any(panel => string.Equals(panel.FullId, sourceFullId, StringComparison.Ordinal));
                if (!sourceExists || string.Equals(_selectedPanelFullId, sourceFullId, StringComparison.Ordinal))
                    _workspaceRouteSource = null;
            }
            SyncDashboardHostState();
            Repaint();
        }

        private void OnEditorUpdate()
        {
            PollPackageOperation();
            if (_catalogRefreshQueued && _hasDrawnShell)
            {
                RefreshCatalogNow();
                return;
            }
            if (_page == 0 && _hasDrawnShell)
            {
                if (_activePanelDescriptor != null && !IsAvailable(_activePanelDescriptor))
                {
                    DeactivateWorkspacePanel();
                    SyncDashboardHostState();
                    return;
                }

                if (_activePanel == null &&
                    !string.IsNullOrEmpty(_selectedPanelFullId) &&
                    !_failedWorkspacePanels.Contains(_selectedPanelFullId) &&
                    _workspacePanelsById.TryGetValue(_selectedPanelFullId, out WorkspacePanelView selectedView) &&
                    CanNavigateToWorkspacePanel(selectedView.Panel))
                {
                    SyncDashboardHostState();
                }
            }
            if (_page != 0 || _activePanel == null || _activePanelContext == null)
                return;
            float interval = _activePanel.RefreshInterval;
            if (interval <= 0f || EditorApplication.timeSinceStartup < _nextPanelTick)
                return;

            IEditorWorkspacePanel tickedPanel = _activePanel;
            DashboardPanel tickedDescriptor = _activePanelDescriptor;
            int expectedGeneration = _panelActivationGeneration;
            try
            {
                tickedPanel.Tick(_activePanelContext, EditorApplication.timeSinceStartup);
                if (ReferenceEquals(_activePanel, tickedPanel) && _panelActivationGeneration == expectedGeneration)
                {
                    _nextPanelTick = EditorApplication.timeSinceStartup + interval;
                    Repaint();
                }
            }
            catch (Exception exception)
            {
                RethrowIfExitGui(exception);
                if (ReferenceEquals(_activePanel, tickedPanel) && _panelActivationGeneration == expectedGeneration)
                {
                    RecordWorkspaceFailure("workspace-panel-tick-failed", exception);
                }
                else
                {
                    RecordWorkspaceFailureForDescriptor(tickedDescriptor, "workspace-panel-tick-failed", exception);
                }
            }
        }

        private void DrawHeader()
        {
            bool compact = EditorUiGUILayout.ResponsiveMode(position.width) == EditorUiResponsiveMode.Compact;
            EditorUiGUILayout.CompactHeader(
                DashboardText.WindowTitle,
                compact ? string.Empty : DashboardText.HeaderSubtitle,
                drawTrailing: () =>
                {
                    int diagnosticCount = _catalog.Diagnostics.Count + _runtimeDiagnostics.Count;
                    DrawInlineMetric(DashboardText.IssueCount(diagnosticCount), diagnosticCount == 0 ? SuccessColor : WarningColor);
                    if (GUILayout.Button(
                            EditorGUIUtility.IconContent("Refresh", DashboardText.RefreshTooltip),
                            GUILayout.Width(30f),
                            GUILayout.Height(24f)))
                    {
                        InvalidateAndQueueCatalogRefresh();
                    }
                });
        }

        private void DrawNavigation()
        {
            EditorGUILayout.Space(4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(DashboardPageHorizontalInset);
                DrawPageNavigation(GUILayout.ExpandWidth(true), GUILayout.Height(24f));
                GUILayout.Space(DashboardPageHorizontalInset);
            }
            EditorGUILayout.Space(6f);
        }

        private void DrawPageNavigation(params GUILayoutOption[] options)
        {
            int nextPage = GUILayout.Toolbar(_page, PageNames, options);
            if (nextPage == _page)
                return;

            _page = nextPage;
            _showContext = false;
            SaveViewState();
            QueueHostStateSync();
        }

        private void DrawWorkspaceSearchControls(float sidebarWidth)
        {
            GUIStyle searchStyle = GUI.skin.FindStyle("ToolbarSearchTextField") ??
                                   GUI.skin.FindStyle("ToolbarSeachTextField") ??
                                   EditorStyles.textField;
            bool compact = sidebarWidth < 196f;
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawSearchField(searchStyle);
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_search)))
                {
                    if (GUILayout.Button(
                            compact
                                ? new GUIContent("×", DashboardText.ClearTooltip)
                                : new GUIContent(DashboardText.Clear, DashboardText.ClearTooltip),
                            GUILayout.Width(compact ? 24f : 48f),
                            GUILayout.Height(22f)))
                    {
                        _search = string.Empty;
                    }
                }
            }
        }

        private bool HasWorkspaceSearch => UsesWorkspaceSearch(_page, _search);

        private void DrawSearchField(GUIStyle searchStyle)
        {
            GUI.SetNextControlName("ZGS.Workbench.Search");
            Rect rect = GUILayoutUtility.GetRect(
                140f,
                22f,
                searchStyle,
                GUILayout.MinWidth(80f),
                GUILayout.ExpandWidth(true),
                GUILayout.Height(22f));
            _search = GUI.TextField(rect, _search ?? string.Empty, searchStyle);
            GUIContent overlay = string.IsNullOrEmpty(_search)
                ? new GUIContent(DashboardText.SearchPlaceholder, DashboardText.SearchTooltip)
                : new GUIContent(string.Empty, DashboardText.SearchTooltip);
            GUI.Label(rect, overlay, EditorStyles.centeredGreyMiniLabel);
            if (_focusSearch)
            {
                EditorGUI.FocusTextInControl("ZGS.Workbench.Search");
                _focusSearch = false;
            }
        }

        private IEnumerable<SurfaceView> BuildSurfaceViews(
            IEnumerable<DashboardModule> modules,
            bool primaryOnly)
        {
            bool hasSearch = !string.IsNullOrEmpty(_search);
            foreach (DashboardModule module in modules)
            {
                foreach (DashboardSurface surface in module.VisibleSurfaces)
                {
                    DashboardEntry[] entries = surface.Entries
                        .Where(entry => entry.ContentType == DashboardEntryContentType.Action)
                        .Where(entry => !IsWorkspaceNavigationDuplicate(entry))
                        .Where(entry => !primaryOnly || entry.Visibility == DashboardEntryVisibility.Primary)
                        .ToArray();
                    if (entries.Length == 0)
                        continue;

                    if (hasSearch)
                    {
                        bool surfaceOrModuleMatches = SurfaceMatchesSearch(surface) || ModuleTextMatchesSearch(module);
                        DashboardEntry[] matchingEntries = entries.Where(EntryMatchesSearch).ToArray();
                        if (!surfaceOrModuleMatches && matchingEntries.Length == 0)
                            continue;
                        if (matchingEntries.Length > 0)
                            entries = matchingEntries;
                    }

                    DashboardEntry defaultEntry = entries.Contains(surface.DefaultEntry)
                        ? surface.DefaultEntry
                        : entries[0];
                    yield return new SurfaceView(module, surface, entries, defaultEntry);
                }
            }
        }

        private void DrawSurfaceRow(SurfaceView view)
        {
            ActionUiState defaultState = EvaluateAction(view.DefaultEntry);
            using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(view.Surface.DisplayName, EditorStyles.boldLabel);
                            GUILayout.FlexibleSpace();
                            if (GUILayout.Button(
                                    new GUIContent(DashboardText.Context, DashboardText.ContextTooltip),
                                    EditorStyles.miniButton,
                                    GUILayout.Width(48f)))
                            {
                                OpenContext(view.Module, view.Surface, null);
                            }
                        }
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            DrawMetadataStatus(
                                MetadataStatusContent(view.Module.DisplayName, view.Module.Description),
                                AccentColor);
                            string owner = SurfaceContextLabel(view.Surface);
                            if (!string.IsNullOrEmpty(owner))
                                DrawMetadataStatus(
                                    MetadataStatusContent(owner, view.Surface.Description),
                                    EditorUiPalette.Current.MutedText);
                            if (view.Entries.Any(entry => entry.IsLegacy))
                                DrawMetadataStatus(
                                    MetadataStatusContent(DashboardText.LegacyEntry, DashboardText.LegacyEntryTooltip),
                                    WarningColor);
                            if (view.DefaultEntry.Safety != DashboardEntrySafety.Navigation)
                                DrawSafetyStatus(view.DefaultEntry.Safety);
                        }
                    }

                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(view.Entries.Count > 1 ? 190f : 112f)))
                    {
                        DrawPrimaryAction(view.DefaultEntry, defaultState);
                        if (view.Entries.Count > 1)
                            DrawMoreActions(view);
                    }
                }

                if (!defaultState.Enabled && !string.IsNullOrWhiteSpace(defaultState.DisabledReason))
                    GUILayout.Label(defaultState.DisabledReason, EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void DrawPrimaryAction(DashboardEntry entry, ActionUiState state)
        {
            string label = state.IsChecked ? "✓ " + ActionLabel(entry) : ActionLabel(entry);
            string tooltip = string.IsNullOrWhiteSpace(state.DisabledReason)
                ? entry.Description
                : entry.Description + "\n" + state.DisabledReason;
            using (new EditorGUI.DisabledScope(!state.Enabled))
            {
                if (EditorUiGUILayout.PrimaryButton(
                        new GUIContent(label, tooltip),
                        GUILayout.ExpandWidth(true),
                        GUILayout.Height(EditorUiTokens.PrimaryButtonHeight)))
                {
                    ExecuteEntry(entry);
                }
            }
        }

        private void DrawMoreActions(SurfaceView view)
        {
            if (!GUILayout.Button(
                    new GUIContent(DashboardText.More, DashboardText.MoreTooltip),
                    GUILayout.ExpandWidth(true),
                    GUILayout.Height(EditorUiTokens.PrimaryButtonHeight)))
            {
                return;
            }

            var menu = new GenericMenu();
            foreach (DashboardEntry entry in view.Entries.Where(entry => entry != view.DefaultEntry))
            {
                DashboardEntry captured = entry;
                ActionUiState state = EvaluateAction(captured);
                string label = ActionLabel(captured) + " · " + SafetyLabel(captured.Safety);
                GUIContent content = new GUIContent(label);
                if (state.Enabled)
                    menu.AddItem(content, state.IsChecked, () => ExecuteEntry(captured));
                else
                    menu.AddDisabledItem(content, state.IsChecked);
            }
            menu.ShowAsContext();
        }

        private ActionUiState EvaluateAction(DashboardEntry entry)
        {
            bool enabled = IsAvailable(entry);
            bool isChecked = false;
            string disabledReason = enabled
                ? string.Empty
                : entry.Availability == DashboardEntryAvailability.EditMode
                    ? DashboardText.EditModeOnly(entry.DisplayName)
                    : DashboardText.PlayModeOnly(entry.DisplayName);

            DashboardDiagnostic existing = FindActionDiagnostic(entry);
            if (existing != null)
                return new ActionUiState(false, false, existing.Message);

            if (entry.ExecutionKind == DashboardEntryExecutionKind.Provider && _actionRegistry != null)
            {
                if (_actionRegistry.TryGetState(entry, out EditorToolActionState state, out DashboardDiagnostic diagnostic))
                {
                    enabled &= state.Enabled;
                    isChecked = state.IsChecked;
                    if (!state.Enabled)
                        disabledReason = string.IsNullOrWhiteSpace(state.DisabledReason)
                            ? DashboardText.Unavailable
                            : state.DisabledReason;
                }
                else
                {
                    RecordActionDiagnostic(entry, diagnostic);
                    enabled = false;
                    disabledReason = diagnostic?.Message ?? DashboardText.Unavailable;
                }
            }
            return new ActionUiState(enabled, isChecked, disabledReason);
        }

        private void DrawReferenceSearchResults(IEnumerable<DashboardModule> modules)
        {
            if (string.IsNullOrEmpty(_search))
                return;
            var matches = modules
                .SelectMany(module => module.VisibleReferences
                    .Where(EntryMatchesSearch)
                    .Select(entry => new ReferenceView(module, entry)))
                .ToArray();
            if (matches.Length == 0)
                return;

            EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            GUILayout.Label(new GUIContent(DashboardText.ReferenceResults, DashboardText.ReferenceResultsTooltip), EditorUiStyles.SectionTitle);
            foreach (ReferenceView match in matches)
            {
                using (new EditorGUILayout.HorizontalScope(EditorUiStyles.Card))
                {
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(match.Entry.DisplayName, EditorStyles.boldLabel);
                        GUILayout.Label(match.Entry.Description, EditorStyles.wordWrappedMiniLabel);
                        GUILayout.Label(match.Module.DisplayName, EditorStyles.miniLabel);
                    }
                    GUILayout.FlexibleSpace();
                    DrawReferenceAction(match.Entry);
                }
            }
        }

        private void DrawReferenceAction(DashboardEntry entry)
        {
            ActionUiState state = EvaluateAction(entry);
            string tooltip = string.IsNullOrWhiteSpace(state.DisabledReason)
                ? DashboardText.OpenReferenceTooltip
                : DashboardText.OpenReferenceTooltip + "\n" + state.DisabledReason;
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(120f)))
            {
                using (new EditorGUI.DisabledScope(!state.Enabled))
                {
                    if (GUILayout.Button(
                            new GUIContent(DashboardText.OpenReference, tooltip),
                            GUILayout.ExpandWidth(true),
                            GUILayout.Height(EditorUiTokens.PrimaryButtonHeight)))
                    {
                        ExecuteEntry(entry);
                    }
                }
                if (!state.Enabled && !string.IsNullOrWhiteSpace(state.DisabledReason))
                    GUILayout.Label(state.DisabledReason, EditorStyles.wordWrappedMiniLabel);
            }
        }

        private void ExecuteEntry(DashboardEntry entry)
        {
            DashboardExecutionResult result = entry.ExecutionKind == DashboardEntryExecutionKind.Provider
                ? DashboardEntryExecutor.Execute(entry, _actionRegistry, this)
                : DashboardEntryExecutor.Execute(entry);
            if (result.Status != DashboardExecutionStatus.MenuMissing &&
                result.Status != DashboardExecutionStatus.Failed)
            {
                return;
            }

            RecordActionDiagnostic(
                entry,
                result.Diagnostic ?? new DashboardDiagnostic(
                    DashboardDiagnosticSeverity.Error,
                    result.Status == DashboardExecutionStatus.MenuMissing ? "menu-execution-failed" : "action-execution-failed",
                    result.Message,
                    entry.SourcePath,
                    entry.ModuleId,
                    entry.Id,
                    entry.MenuPath));
            Repaint();
        }

        private static string ActionLabel(DashboardEntry entry)
        {
            return string.IsNullOrEmpty(entry.SurfaceActionLabel)
                ? entry.Kind == DashboardEntryKind.Window ? DashboardText.Open : DashboardText.Run
                : entry.SurfaceActionLabel;
        }

        private static string EntryTechnicalRoute(DashboardEntry entry)
        {
            return entry.IsLegacy
                ? entry.FullId + "  ·  " + entry.MenuPath
                : entry.FullId + "  ·  " + entry.ProviderId + "/" + entry.ActionId;
        }

        private DashboardDiagnostic FindActionDiagnostic(DashboardEntry entry)
        {
            return _runtimeDiagnostics.Values.FirstOrDefault(item =>
                item.Severity == DashboardDiagnosticSeverity.Error &&
                string.Equals(item.ModuleId, entry.ModuleId, StringComparison.Ordinal) &&
                string.Equals(item.EntryId, entry.Id, StringComparison.Ordinal));
        }

        private void RecordActionDiagnostic(DashboardEntry entry, DashboardDiagnostic diagnostic)
        {
            if (diagnostic == null)
                return;
            _runtimeDiagnostics["action/" + entry.FullId + "/" + diagnostic.Code] = diagnostic;
        }

        private void OpenLocalDocumentation(DashboardModule module, string documentationPath, string keySuffix)
        {
            if (File.Exists(documentationPath) || Directory.Exists(documentationPath))
            {
                EditorUtility.RevealInFinder(documentationPath);
                return;
            }

            string key = module.ModuleId + "/documentation/" + (keySuffix ?? string.Empty);
            _runtimeDiagnostics[key] = new DashboardDiagnostic(
                DashboardDiagnosticSeverity.Warning,
                "documentation-missing",
                DashboardText.DocumentationMissing(documentationPath),
                module.Source.SourcePath,
                module.ModuleId);
        }
    }
}
