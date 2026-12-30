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
        private const float WorkspaceOriginBadgeGap = 4f;
        private const float StableScrollbarVisibilityEpsilon = 0.5f;
        private const float ContextDrawerWidth = 308f;

        private static readonly GUIContent[] PageNames =
        {
            new(DashboardText.Home, DashboardText.HomeTooltip),
            new(DashboardText.System, DashboardText.SystemTooltip)
        };

        private readonly Dictionary<string, DashboardDiagnostic> _runtimeDiagnostics = new(StringComparer.Ordinal);
        private readonly List<string> _workspaceModuleOrder = new();
        private readonly List<string> _workspacePanelOrder = new();
        private readonly List<string> _pinnedPanels = new();
        private readonly List<string> _recentPanels = new();
        private readonly HashSet<string> _collapsedWorkspaceModules = new(StringComparer.Ordinal);
        private int _sidebarScopeFilter;
        private readonly Dictionary<string, WorkspacePanelView> _workspacePanelsById = new(StringComparer.Ordinal);
        private readonly Dictionary<string, WorkspacePanelView[]> _workspacePanelsByModule = new(StringComparer.Ordinal);
        private readonly HashSet<string> _failedWorkspacePanels = new(StringComparer.Ordinal);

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
        private Vector2 _systemScroll, _workspaceNavigationScroll, _workspaceContentScroll, _contextScroll;
        private float _workspaceSidebarWidth = DashboardViewState.DefaultWorkspaceSidebarWidth;
        private bool _showContext, _showDeveloperInfo;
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
        private bool _catalogLoading, _catalogRefreshQueued, _hasDrawnShell, _deferRestoredPanelActivation;
        private AddAndRemoveRequest _packageOperation;
        private string _packageOperationLabel = string.Empty, _packageOperationMessage = string.Empty;
        private MessageType _packageOperationMessageType;
        private EditorWorkspaceRoute _pendingWorkspaceRoute;
        private EditorWorkspaceRouteSource _workspaceRouteSource;
        private string _workspaceRouteMessage = string.Empty;

        [MenuItem("ZGS/工作台")]
        public static void ShowWindow()
        {
            var window = GetWindow<ZeroEngineDashboard>(DashboardText.WindowTitle);
            window.titleContent = new GUIContent(DashboardText.WindowTitle, DashboardText.HomeTooltip);
            window.minSize = new Vector2(980f, 560f);
            window._focusSearch = true;
            window.Show();
            window.Focus();
        }

        public static void ShowWorkspace(string moduleId, string panelId)
        {
            ShowWindow();
            var window = GetWindow<ZeroEngineDashboard>(DashboardText.WindowTitle);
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
            if (DashboardCatalogSession.TryGet(out DashboardCatalog cached)) ApplyCatalog(cached);
            else QueueCatalogRefresh();
        }

        private void OnDisable()
        {
            UnityEditor.PackageManager.Events.registeredPackages -= OnRegisteredPackages;
            DashboardDescriptorAssetPostprocessor.DescriptorsChanged -= InvalidateAndQueueCatalogRefresh;
            EditorApplication.update -= OnEditorUpdate;
            _catalogRefreshQueued = _hostSyncQueued = false;
            SaveViewState();
            DeactivateWorkspacePanel();
            _actionRegistry = null;
        }

        private void OnRegisteredPackages(PackageRegistrationEventArgs _) => InvalidateAndQueueCatalogRefresh();

        private void InvalidateAndQueueCatalogRefresh()
        {
            DashboardCatalogSession.Invalidate();
            QueueCatalogRefresh();
        }

        private void QueueCatalogRefresh()
        {
            if (_catalogRefreshQueued) return;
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
            catch (Exception ex)
            {
                Debug.LogException(ex);
                catalog = new DashboardCatalog(Array.Empty<DashboardModule>(), Array.Empty<DashboardInstalledPackage>(),
                    new[] { new DashboardDiagnostic(DashboardDiagnosticSeverity.Error, "catalog-refresh-failed", ex.Message, string.Empty) });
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
            _sidebarRenderedKey = _renderedContextKey = _systemPageRenderedKey = string.Empty;
            _workspaceRegistry = DashboardWorkspaceRegistry.Build(_catalog);
            _actionRegistry = DashboardActionRegistry.Build(_catalog);
            foreach (var d in _workspaceRegistry.Diagnostics) _runtimeDiagnostics["workspace/" + d.ModuleId + "/" + d.EntryId + "/" + d.Code] = d;
            foreach (var d in _actionRegistry.Diagnostics) _runtimeDiagnostics["action/" + d.ModuleId + "/" + d.EntryId + "/" + d.Code] = d;
            if (_catalog.Diagnostics.Count > 0)
                Debug.LogWarning($"[ZeroEngine Dashboard] Catalog refreshed with {_catalog.Diagnostics.Count} diagnostic(s).");

            if (!string.IsNullOrEmpty(_selectedPanelFullId) &&
                !_catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).Any(p => string.Equals(p.FullId, _selectedPanelFullId, StringComparison.Ordinal)))
            {
                _selectedPanelFullId = string.Empty;
                DeactivateWorkspacePanel();
                SaveViewState();
            }
            if (_workspaceRouteSource != null)
            {
                string srcFull = _workspaceRouteSource.ModuleId + "/" + _workspaceRouteSource.PanelId;
                bool exists = _catalog.VisibleWorkspaceModules.SelectMany(m => m.Panels).Any(p => string.Equals(p.FullId, srcFull, StringComparison.Ordinal));
                if (!exists || string.Equals(_selectedPanelFullId, srcFull, StringComparison.Ordinal))
                    _workspaceRouteSource = null;
            }
            SyncDashboardHostState();
            Repaint();
        }

        private void OnEditorUpdate()
        {
            if (_packageOperation != null) PollPackageOperation();
            if (_catalogRefreshQueued && _hasDrawnShell) { RefreshCatalogNow(); return; }
            if (_page == 0 && _hasDrawnShell && SyncPendingWorkspacePanelActivation()) return;
            TickActiveWorkspacePanel();
        }

        private bool SyncPendingWorkspacePanelActivation()
        {
            if (_activePanelDescriptor != null && !IsAvailable(_activePanelDescriptor))
            {
                DeactivateWorkspacePanel();
                SyncDashboardHostState();
                return true;
            }
            if (_activePanel == null && !string.IsNullOrEmpty(_selectedPanelFullId) &&
                !_failedWorkspacePanels.Contains(_selectedPanelFullId) &&
                _workspacePanelsById.TryGetValue(_selectedPanelFullId, out var selectedView) &&
                CanNavigateToWorkspacePanel(selectedView.Panel))
            {
                SyncDashboardHostState();
            }
            return false;
        }

        private void TickActiveWorkspacePanel()
        {
            if (_page != 0 || _activePanel == null || _activePanelContext == null) return;
            float interval = _activePanel.RefreshInterval;
            if (interval <= 0f || EditorApplication.timeSinceStartup < _nextPanelTick) return;

            var tickedPanel = _activePanel;
            var tickedDescriptor = _activePanelDescriptor;
            int expectedGen = _panelActivationGeneration;
            try
            {
                tickedPanel.Tick(_activePanelContext, EditorApplication.timeSinceStartup);
                if (ReferenceEquals(_activePanel, tickedPanel) && _panelActivationGeneration == expectedGen)
                {
                    _nextPanelTick = EditorApplication.timeSinceStartup + interval;
                    if (_mountedNativeView == null) _legacyPanelContainer?.MarkDirtyRepaint();
                }
            }
            catch (Exception ex)
            {
                RethrowIfExitGui(ex);
                if (ReferenceEquals(_activePanel, tickedPanel) && _panelActivationGeneration == expectedGen)
                    RecordWorkspaceFailure("workspace-panel-tick-failed", ex);
                else
                    RecordWorkspaceFailureForDescriptor(tickedDescriptor, "workspace-panel-tick-failed", ex);
            }
        }

        // --- Preserved Static/Internal Layout & Origin Contracts (tested by ZE & POB) ---
        internal static DashboardWorkspaceSplitLayout CalculateWorkspaceSplitLayout(float windowWidth, float preferredSidebarWidth) =>
            DashboardWorkspaceLayout.CalculateSplitLayout(
                windowWidth, preferredSidebarWidth,
                DashboardPageHorizontalInset * 2f + WorkspaceSidebarSplitterWidth + EditorUiTokens.SpaceSm + 16f,
                WorkspaceSidebarMinWidth, WorkspaceSidebarMaxWidth, WorkspaceSidebarMaximumFraction);

        internal static bool UsesWorkspaceSearch(int page, string search) => page == 0 && !string.IsNullOrWhiteSpace(search);
        internal static bool ReservesWorkspaceNavigationScrollbar() => true;
        internal static bool ShouldShowStableVerticalScrollbar(float contentHeight, float viewportHeight) =>
            contentHeight > viewportHeight + StableScrollbarVisibilityEpsilon;
        internal static bool ShouldShowWorkspaceModuleOriginBadge(float buttonWidth, float titleWidth, float badgeWidth) =>
            buttonWidth >= titleWidth + badgeWidth + WorkspaceOriginBadgeGap + 12f;

        private bool HasWorkspaceSearch => UsesWorkspaceSearch(_page, _search);
        private static bool UsesFullWidthWorkspaceLayout(IEditorWorkspacePanel panel) => panel is IEditorWorkspaceFullWidthPanel;
        private static GUIContent SafetyStatusContent(DashboardEntrySafety safety) => MetadataStatusContent(SafetyLabel(safety), SafetyTooltip(safety));
        private static GUIContent MetadataStatusContent(string label, string tooltip) => new("● " + label, tooltip);

        private static string SafetyLabel(DashboardEntrySafety safety) => safety switch
        {
            DashboardEntrySafety.ReadOnly => DashboardText.ReadOnly,
            DashboardEntrySafety.ProjectWrite => DashboardText.ProjectWrite,
            DashboardEntrySafety.Destructive => DashboardText.Destructive,
            _ => DashboardText.Navigation
        };

        private static string SafetyTooltip(DashboardEntrySafety safety) => safety switch
        {
            DashboardEntrySafety.ReadOnly => DashboardText.ReadOnlyTooltip,
            DashboardEntrySafety.ProjectWrite => DashboardText.ProjectWriteTooltip,
            DashboardEntrySafety.Destructive => DashboardText.DestructiveTooltip,
            _ => DashboardText.NavigationTooltip
        };

        internal static DashboardWorkspaceOriginPresentation ResolveWorkspaceModuleOrigin(DashboardModule module, IReadOnlyList<DashboardInstalledPackage> installed)
        {
            if (module == null) return new DashboardWorkspaceOriginPresentation("EXT", "外部模块", "归属：外部模块");
            string pkg = module.Source.PackageName, project = ProjectOriginName(module);
            if (module.Source.Kind == DashboardSourceKind.Project)
                return new DashboardWorkspaceOriginPresentation(project, project, BuildModuleOriginTooltip(module, project));

            if (module.Scope == DashboardModuleScope.Project || IsPobProjectPackage(pkg))
            {
                var caps = ResolveZeroEngineCapabilityDeps(pkg, installed);
                return caps.Length > 0 ? BuildProjectAdapterOrigin(module, caps, installed)
                    : new DashboardWorkspaceOriginPresentation(project, project, BuildModuleOriginTooltip(module, project));
            }
            if (IsZeroEnginePackage(pkg)) return new DashboardWorkspaceOriginPresentation("ZE", "ZE", BuildModuleOriginTooltip(module, "ZE"));
            if (!string.IsNullOrEmpty(pkg) && pkg.StartsWith("com.zerogamestudio.", StringComparison.Ordinal))
                return new DashboardWorkspaceOriginPresentation("ZGS", "ZGS 模块", BuildModuleOriginTooltip(module, "ZGS 模块"));
            return new DashboardWorkspaceOriginPresentation("EXT", "外部模块", BuildModuleOriginTooltip(module, "外部模块"));
        }

        internal static DashboardWorkspaceOriginPresentation ResolveWorkspacePanelOrigin(DashboardModule module, DashboardPanel panel, IReadOnlyList<DashboardInstalledPackage> installed)
        {
            if (module == null) return ResolveWorkspaceModuleOrigin(null, installed);
            string[] caps = (panel?.ZeroEngineCapabilityPackages ?? Array.Empty<string>()).Where(IsZeroEngineCapabilityPackage).Distinct(StringComparer.Ordinal).ToArray();
            return caps.Length == 0 ? ResolveWorkspaceModuleOrigin(module, installed) : BuildProjectAdapterOrigin(module, caps, installed);
        }

        internal static string BuildWorkspacePanelTooltip(DashboardWorkspaceOriginPresentation origin, DashboardPanel panel) =>
            string.IsNullOrEmpty(panel?.Description) ? origin.Tooltip : panel.Description + "\n" + origin.Tooltip;

        private static DashboardWorkspaceOriginPresentation BuildProjectAdapterOrigin(DashboardModule module, IReadOnlyList<string> caps, IReadOnlyList<DashboardInstalledPackage> installed)
        {
            string project = ProjectOriginName(module);
            string capLabel = string.Join("、", caps.Select(c => CapabilitySourceLabel(c, installed)));
            string src = module.Source.Kind == DashboardSourceKind.Package ? "来源包：" + module.Source.PackageName : "来源模块：" + module.ModuleId;
            return new DashboardWorkspaceOriginPresentation("ZE", "ZE", $"归属：ZE\n能力来源：{capLabel}\n项目接入：{project} 适配\n{src}");
        }

        private static string BuildModuleOriginTooltip(DashboardModule module, string longLabel) =>
            $"归属：{longLabel}\n{(module.Source.Kind == DashboardSourceKind.Package ? "来源包：" + module.Source.PackageName : "来源模块：" + module.ModuleId)}";

        private static string ProjectOriginName(DashboardModule m) =>
            !string.IsNullOrEmpty(m.ProjectDisplayName) ? m.ProjectDisplayName : !string.IsNullOrEmpty(m.ProjectId) ? m.ProjectId : IsPobProjectPackage(m.Source.PackageName) ? "POB" : "项目";

        private static string[] ResolveZeroEngineCapabilityDeps(string pkg, IReadOnlyList<DashboardInstalledPackage> installed)
        {
            var owner = FindInstalledPackage(pkg, installed);
            return owner == null ? Array.Empty<string>() : owner.Dependencies.Where(IsZeroEngineCapabilityPackage).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        }

        private static string CapabilitySourceLabel(string pkg, IReadOnlyList<DashboardInstalledPackage> installed)
        {
            var p = FindInstalledPackage(pkg, installed);
            return p == null || string.IsNullOrEmpty(p.DisplayName) || p.DisplayName == pkg ? pkg : $"{p.DisplayName}（{pkg}）";
        }

        private static DashboardInstalledPackage FindInstalledPackage(string pkg, IReadOnlyList<DashboardInstalledPackage> installed) =>
            string.IsNullOrEmpty(pkg) || installed == null ? null : installed.FirstOrDefault(i => string.Equals(i.Name, pkg, StringComparison.Ordinal));

        private static bool IsZeroEnginePackage(string pkg) =>
            pkg == "com.zerogamestudio.zeroengine" || (!string.IsNullOrEmpty(pkg) && pkg.StartsWith("com.zerogamestudio.zeroengine.", StringComparison.Ordinal));

        private static bool IsZeroEngineCapabilityPackage(string pkg) => IsZeroEnginePackage(pkg) &&
            pkg != "com.zerogamestudio.zeroengine" && pkg != "com.zerogamestudio.zeroengine.core" &&
            pkg != "com.zerogamestudio.zeroengine.authoring" && pkg != "com.zerogamestudio.zeroengine.dashboard" && pkg != "com.zerogamestudio.zeroengine.editor-ui";

        private static bool IsPobProjectPackage(string pkg) => !string.IsNullOrEmpty(pkg) && pkg.StartsWith("com.zerogamestudio.pob.", StringComparison.Ordinal);

        private bool Matches(string value) => !HasWorkspaceSearch || (!string.IsNullOrEmpty(value) && value.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0);

        private static bool IsBelow(string candidate, string root)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(root)) return false;
            try
            {
                string fc = Path.GetFullPath(candidate);
                string fr = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return fc.StartsWith(fr, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private void OpenLocalDocumentation(DashboardModule module, string path, string keySuffix)
        {
            if (File.Exists(path) || Directory.Exists(path)) { EditorUtility.RevealInFinder(path); return; }
            _runtimeDiagnostics[module.ModuleId + "/documentation/" + (keySuffix ?? string.Empty)] =
                new DashboardDiagnostic(DashboardDiagnosticSeverity.Warning, "documentation-missing", DashboardText.DocumentationMissing(path), module.Source.SourcePath, module.ModuleId);
        }

        private sealed class WorkspacePanelView { internal WorkspacePanelView(DashboardModule m, DashboardPanel p) { Module = m; Panel = p; } internal DashboardModule Module { get; } internal DashboardPanel Panel { get; } }
        private sealed class WorkspaceModuleView { internal WorkspaceModuleView(DashboardModule m, WorkspacePanelView[] p) { Module = m; Panels = p ?? Array.Empty<WorkspacePanelView>(); } internal DashboardModule Module { get; } internal WorkspacePanelView[] Panels { get; } }
    }
}
