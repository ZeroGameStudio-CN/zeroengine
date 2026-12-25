using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;

namespace ZGS.DataToolkit.Editor
{
    [ZeroEngine.EditorUI.EditorUiSurface]
    public sealed partial class DataToolkitWindow : EditorWindow
    {
        private const float DefaultTypeColumnWidth = 190f;
        private const float DefaultAssetColumnWidth = 240f;
        private const float MinColumnWidth = 64f;
        private const float MaxColumnWidth = 520f;
        private const float MinInspectorWidth = 240f;
        private const float WindowPadding = 4f;
        private const float HeaderRowHeight = 38f;
        private const float CompactHeaderHeight = 64f;
        private const float CompactHeaderWidth = 820f;
        private const float ProjectToolbarRowHeight = 64f;
        private const float HeaderBodySpacing = 4f;
        private const float HeaderActionSpacing = 6f;
        private const float SplitterWidth = 5f;
        private const float ThreeColumnMinContentWidth = MinColumnWidth * 2f + MinInspectorWidth + SplitterWidth * 2f;
        private const float RowHeight = 24f;
        private const long LargeAssetInspectorThresholdBytes = 512 * 1024;
        private const string SelectedTypePrefSuffix = "SelectedType";
        private const string SelectedAssetGuidPrefSuffix = "SelectedAssetGuid";
        private const string SelectedAssetPathPrefSuffix = "SelectedAssetPath";
        private const string TypeSearchPrefSuffix = "TypeSearch";
        private const string AssetSearchPrefSuffix = "AssetSearch";
        private const string TypeScrollXPrefSuffix = "TypeScrollX";
        private const string TypeScrollYPrefSuffix = "TypeScrollY";
        private const string AssetScrollXPrefSuffix = "AssetScrollX";
        private const string AssetScrollYPrefSuffix = "AssetScrollY";
        private const string InspectorScrollXPrefSuffix = "InspectorScrollX";
        private const string InspectorScrollYPrefSuffix = "InspectorScrollY";
        private const string BodyScrollXPrefSuffix = "BodyScrollX";

        // Legacy IMGUI fallback state preserved for DataToolkitWorkspacePanel.OnGUI & existing layout tests.
        private readonly CompositeAssetInspector inspector = new();
        private readonly SafeSerializedAssetInspector safeInspector = new();
        private readonly LazyPreviewAssetInspector lazyPreviewInspector = new();
        private HashSet<IDataToolkitToolbarProvider> disabledToolbarProviders = new();
        private HashSet<IDataToolkitHeaderActionProvider> disabledHeaderActionProviders = new();

        private static bool creatingEmbeddedInstance;
        private static bool suppressDefaultEnableInit;

        [SerializeField] private string serializedProjectId;

        private DataToolkitWorkspaceSession session;
        private DataToolkitWorkspaceView workspaceView;
        private DataToolkitContext context;
        private IReadOnlyList<IDataToolkitToolbarProvider> toolbarProviders = Array.Empty<IDataToolkitToolbarProvider>();
        private IReadOnlyList<IDataToolkitHeaderActionProvider> headerActionProviders = Array.Empty<IDataToolkitHeaderActionProvider>();
        private IReadOnlyList<IDataToolkitAssetInspectorProvider> assetInspectorProviders = Array.Empty<IDataToolkitAssetInspectorProvider>();
        private Type[] typesToDisplay = Array.Empty<Type>();
        private Type selectedType;
        private string selectedAssetPath;
        private UnityEngine.Object selectedAsset;
        private string typeSearch = string.Empty;
        private string assetSearch = string.Empty;
        private Vector2 typeColumnScroll;
        private Vector2 assetColumnScroll;
        private Vector2 inspectorScroll;
        private Vector2 bodyHorizontalScroll;
        private Vector2 lastSyncedTypeColumnScroll;
        private Vector2 lastSyncedAssetColumnScroll;
        private Vector2 lastSyncedInspectorScroll;
        private Vector2 lastSyncedBodyHorizontalScroll;
        private float typeColumnWidth = DefaultTypeColumnWidth;
        private float assetColumnWidth = DefaultAssetColumnWidth;
        private float lastSyncedTypeColumnWidth = DefaultTypeColumnWidth;
        private float lastSyncedAssetColumnWidth = DefaultAssetColumnWidth;
        private string activeResizeKey;
        private bool allowFullInspectorForSelectedAsset;
        private bool compactHeaderLayout = true;
        private bool embeddedHost;
        private Action repaintRequested;

        internal DataToolkitWorkspaceSession Session
        {
            get
            {
                EnsureContext();
                return session;
            }
        }

        internal DataToolkitWorkspaceView WorkspaceView => workspaceView;

        private readonly struct BodyLayoutRects
        {
            public BodyLayoutRects(Rect typeColumn, Rect typeSplitter, Rect assetColumn, Rect assetSplitter, Rect inspectorColumn)
            {
                TypeColumn = typeColumn;
                TypeSplitter = typeSplitter;
                AssetColumn = assetColumn;
                AssetSplitter = assetSplitter;
                InspectorColumn = inspectorColumn;
            }

            public Rect TypeColumn { get; }
            public Rect TypeSplitter { get; }
            public Rect AssetColumn { get; }
            public Rect AssetSplitter { get; }
            public Rect InspectorColumn { get; }
        }

        public static DataToolkitWindow Open(DataToolkitProjectSettings settings)
        {
            return Open(new DataToolkitProjectProfile(settings));
        }

        public static DataToolkitWindow Open(
            DataToolkitProjectSettings settings,
            params IDataToolkitToolbarProvider[] toolbarProviders)
        {
            return Open(new DataToolkitProjectProfile(settings, toolbarProviders));
        }

        public static DataToolkitWindow Open(DataToolkitProjectProfile profile)
        {
            var window = Resources.FindObjectsOfTypeAll<DataToolkitWindow>()
                .FirstOrDefault(candidate => candidate != null && !candidate.embeddedHost);
            if (window == null)
            {
                window = CreateWindow<DataToolkitWindow>();
            }
            window.Initialize(profile);
            window.Show();
            return window;
        }

        internal static DataToolkitWindow OpenIsolatedForTests(DataToolkitProjectProfile profile)
        {
            DataToolkitWindow window;
            suppressDefaultEnableInit = true;
            try
            {
                window = CreateInstance<DataToolkitWindow>();
            }
            finally
            {
                suppressDefaultEnableInit = false;
            }

            window.Initialize(profile);
            return window;
        }

        internal static DataToolkitWindow CreateUninitializedForTests()
        {
            suppressDefaultEnableInit = true;
            try
            {
                return CreateInstance<DataToolkitWindow>();
            }
            finally
            {
                suppressDefaultEnableInit = false;
            }
        }

        internal static DataToolkitWindow CreateEmbedded(DataToolkitProjectProfile profile, Action repaint)
        {
            DataToolkitWindow view;
            creatingEmbeddedInstance = true;
            try
            {
                view = CreateInstance<DataToolkitWindow>();
                view.embeddedHost = true;
            }
            finally
            {
                creatingEmbeddedInstance = false;
            }

            view.hideFlags = HideFlags.HideAndDontSave;
            view.repaintRequested = repaint;
            view.Initialize(profile);
            return view;
        }

        internal void PopOutStandalone()
        {
            EnsureContext();
            var standalone = Open(session.Profile);
            if (standalone != null && !string.IsNullOrEmpty(session.SelectedAssetGuid))
            {
                standalone.TryApplyWorkspaceRoute(
                    DataToolkitNavigation.FormatAssetRoute(session.SelectedAssetGuid, session.SelectedType));
            }
            else if (standalone != null && session.SelectedType != null)
            {
                standalone.TrySelectWorkspaceType(session.SelectedType.AssemblyQualifiedName);
            }
        }

        private void Initialize(DataToolkitProjectProfile profile, string serializedProjectIdOverride = null)
        {
            profile ??= DataToolkitProjectRegistry.CreateDefaultProfile();
            var settings = profile.Settings;
            serializedProjectId = string.IsNullOrWhiteSpace(serializedProjectIdOverride)
                ? settings.ProjectId
                : serializedProjectIdOverride.Trim();

            var hostKind = embeddedHost ? DataToolkitHostKind.Embedded : DataToolkitHostKind.Standalone;
            if (session != null && session.HostKind != hostKind)
            {
                session.SelectionChanged -= SyncCompatFieldsFromSession;
                session.IndexUpdated -= SyncCompatFieldsFromSession;
                session.FilterChanged -= SyncCompatFieldsFromSession;
                session.ProfileChanged -= SyncCompatFieldsFromSession;
                session.Dispose();
                session = null;
            }

            if (session == null)
            {
                session = new DataToolkitWorkspaceSession(profile, hostKind);
                session.SelectionChanged += SyncCompatFieldsFromSession;
                session.IndexUpdated += SyncCompatFieldsFromSession;
                session.FilterChanged += SyncCompatFieldsFromSession;
                session.ProfileChanged += SyncCompatFieldsFromSession;
            }
            else
            {
                session.Initialize(profile);
            }

            toolbarProviders = profile.ToolbarProviders;
            headerActionProviders = profile.HeaderActionProviders;
            assetInspectorProviders = profile.AssetInspectorProviders;
            disabledToolbarProviders = session.DisabledToolbarProviders;
            disabledHeaderActionProviders = session.DisabledHeaderActionProviders;
            inspector.SetCustomInspectors(session.Context, assetInspectorProviders);
            titleContent = new GUIContent(settings.WindowTitle);
            minSize = new Vector2(540f, 420f);
            typeColumnWidth = Mathf.Clamp(EditorPrefs.GetFloat(settings.PrefKey("TypeColumnWidth"), DefaultTypeColumnWidth), MinColumnWidth, MaxColumnWidth);
            assetColumnWidth = Mathf.Clamp(EditorPrefs.GetFloat(settings.PrefKey("AssetColumnWidth"), DefaultAssetColumnWidth), MinColumnWidth, MaxColumnWidth);
            lastSyncedTypeColumnWidth = typeColumnWidth;
            lastSyncedAssetColumnWidth = assetColumnWidth;

            SyncCompatFieldsFromSession();
        }

        private void OnEnable()
        {
            DataToolkitProjectRegistry.ProfilesChanged += RestoreRegisteredProfileForSerializedProjectId;
            DataToolkitProjectRegistry.DefaultProfileRegistered += RestoreDefaultProfileIfUsingGenericFallback;

            if (creatingEmbeddedInstance)
            {
                embeddedHost = true;
                return;
            }

            if (suppressDefaultEnableInit)
                return;

            if (context == null)
            {
                InitializeFromSerializedProjectId();
            }
        }

        private void CreateGUI()
        {
            if (embeddedHost)
                return;

            EnsureContext();
            MountStandaloneWorkspaceView();
        }

        private void MountStandaloneWorkspaceView()
        {
            if (rootVisualElement == null)
                return;

            workspaceView?.Dispose();
            workspaceView = null;
            rootVisualElement.Clear();

            DataToolkitUiResources.AttachStyles(rootVisualElement);
            var shell = new ZeWindowShell(context.Settings.WindowTitle, icon: ZeIconType.Database);
            shell.SetHeaderVisible(false);
            var viewport = shell.EnableViewportBody();

            workspaceView = new DataToolkitWorkspaceView(session, isEmbedded: false);
            viewport.Add(workspaceView);
            rootVisualElement.Add(shell);
        }

        private void OnDisable()
        {
            if (context != null)
            {
                SyncCompatScrollFieldsToSession();
                SavePersistentState();
                if (!Mathf.Approximately(typeColumnWidth, lastSyncedTypeColumnWidth))
                {
                    EditorPrefs.SetFloat(context.Settings.PrefKey("TypeColumnWidth"), Mathf.Clamp(typeColumnWidth, MinColumnWidth, MaxColumnWidth));
                    lastSyncedTypeColumnWidth = typeColumnWidth;
                }
                if (!Mathf.Approximately(assetColumnWidth, lastSyncedAssetColumnWidth))
                {
                    EditorPrefs.SetFloat(context.Settings.PrefKey("AssetColumnWidth"), Mathf.Clamp(assetColumnWidth, MinColumnWidth, MaxColumnWidth));
                    lastSyncedAssetColumnWidth = assetColumnWidth;
                }
            }

            workspaceView?.Dispose();
            workspaceView = null;

            if (session != null)
            {
                session.SelectionChanged -= SyncCompatFieldsFromSession;
                session.IndexUpdated -= SyncCompatFieldsFromSession;
                session.FilterChanged -= SyncCompatFieldsFromSession;
                session.ProfileChanged -= SyncCompatFieldsFromSession;
                session.Dispose();
                session = null;
            }

            inspector.Dispose();
            safeInspector.Dispose();
            lazyPreviewInspector.Dispose();
            DataToolkitProjectRegistry.ProfilesChanged -= RestoreRegisteredProfileForSerializedProjectId;
            DataToolkitProjectRegistry.DefaultProfileRegistered -= RestoreDefaultProfileIfUsingGenericFallback;
            repaintRequested = null;
        }

        internal void DrawEmbedded(Rect rect)
        {
            EnsureContext();
            GUI.BeginGroup(rect);
            try
            {
                var visibleToolbarProviders = GetVisibleToolbarProviders();
                var visibleHeaderActionProviders = GetVisibleHeaderActionProviders();
                var contentWidth = Mathf.Max(0f, rect.width - WindowPadding * 2f);
                var headerHeight = CalculateHeaderHeight(visibleToolbarProviders.Count, contentWidth);
                var contentHeight = Mathf.Max(0f, rect.height - WindowPadding * 2f);
                var headerRect = new Rect(WindowPadding, WindowPadding, contentWidth, headerHeight);
                var bodyRect = new Rect(
                    WindowPadding,
                    headerRect.yMax + HeaderBodySpacing,
                    contentWidth,
                    Mathf.Max(0f, contentHeight - headerHeight - HeaderBodySpacing));

                DrawHeaderToolbar(headerRect, visibleToolbarProviders, visibleHeaderActionProviders);
                DrawBodyLayout(bodyRect);
            }
            finally
            {
                GUI.EndGroup();
            }
        }

        private void SyncCompatFieldsFromSession()
        {
            if (session == null)
                return;

            context = session.Context;
            typesToDisplay = session.Index.Types.Select(t => t.Type).ToArray();
            selectedType = session.SelectedType;
            selectedAssetPath = string.IsNullOrEmpty(session.SelectedAssetPath) ? null : session.SelectedAssetPath;
            selectedAsset = session.SelectedAsset;
            typeSearch = session.TypeSearch;
            assetSearch = session.AssetSearch;
            typeColumnScroll = session.TypeColumnScroll;
            assetColumnScroll = session.AssetColumnScroll;
            inspectorScroll = session.InspectorScroll;
            bodyHorizontalScroll = session.BodyHorizontalScroll;
            lastSyncedTypeColumnScroll = typeColumnScroll;
            lastSyncedAssetColumnScroll = assetColumnScroll;
            lastSyncedInspectorScroll = inspectorScroll;
            lastSyncedBodyHorizontalScroll = bodyHorizontalScroll;
            allowFullInspectorForSelectedAsset = session.AllowFullInspectorForSelectedAsset;
        }

        private void SyncCompatScrollFieldsToSession()
        {
            if (session == null)
                return;

            // Only push legacy/compat scroll fields when they were actually mutated outside the UITK view
            // (e.g. legacy IMGUI fallback or reflection-based persistence tests), preserving live UITK scroll state.
            if (typeColumnScroll != lastSyncedTypeColumnScroll)
            {
                session.TypeColumnScroll = typeColumnScroll;
                lastSyncedTypeColumnScroll = typeColumnScroll;
            }
            if (assetColumnScroll != lastSyncedAssetColumnScroll)
            {
                session.AssetColumnScroll = assetColumnScroll;
                lastSyncedAssetColumnScroll = assetColumnScroll;
            }
            if (inspectorScroll != lastSyncedInspectorScroll)
            {
                session.InspectorScroll = inspectorScroll;
                lastSyncedInspectorScroll = inspectorScroll;
            }
            if (bodyHorizontalScroll != lastSyncedBodyHorizontalScroll)
            {
                session.BodyHorizontalScroll = bodyHorizontalScroll;
                lastSyncedBodyHorizontalScroll = bodyHorizontalScroll;
            }
        }

        private void EnsureContext()
        {
            if (context == null || session == null)
            {
                InitializeFromSerializedProjectId();
            }
        }

        private void RequestRepaint()
        {
            if (embeddedHost)
                repaintRequested?.Invoke();
            else
                Repaint();
        }

        private void RestoreDefaultProfileIfUsingGenericFallback()
        {
            if (TryRestoreRegisteredProfileForSerializedProjectId())
            {
                return;
            }

            if (context != null && context.Settings.ProjectId != "ZGS")
            {
                return;
            }

            Initialize(DataToolkitProjectRegistry.CreateDefaultProfile());
            RequestRepaint();
        }

        private void InitializeFromSerializedProjectId()
        {
            var requestedProjectId = serializedProjectId;
            var profile = ResolveSerializedOrDefaultProfile(requestedProjectId);
            Initialize(profile, requestedProjectId);
        }

        private static DataToolkitProjectProfile ResolveSerializedOrDefaultProfile(string projectId)
        {
            return DataToolkitProjectRegistry.TryCreateProfile(projectId, out var profile)
                ? profile
                : DataToolkitProjectRegistry.CreateDefaultProfile();
        }

        private void RestoreRegisteredProfileForSerializedProjectId()
        {
            TryRestoreRegisteredProfileForSerializedProjectId();
        }

        private bool TryRestoreRegisteredProfileForSerializedProjectId()
        {
            if (string.IsNullOrWhiteSpace(serializedProjectId))
            {
                return false;
            }

            if (context != null && context.Settings.ProjectId == serializedProjectId)
            {
                return true;
            }

            if (!DataToolkitProjectRegistry.TryCreateProfile(serializedProjectId, out var profile))
            {
                return false;
            }

            Initialize(profile);
            RequestRepaint();
            return true;
        }

        private float CalculateHeaderHeight(int visibleToolbarCount, float availableWidth)
        {
            if (Event.current.type == EventType.Layout)
                compactHeaderLayout = availableWidth < CompactHeaderWidth;
            float baseHeight = compactHeaderLayout ? CompactHeaderHeight : HeaderRowHeight;
            return baseHeight + visibleToolbarCount * ProjectToolbarRowHeight;
        }

        private IReadOnlyList<IDataToolkitToolbarProvider> GetVisibleToolbarProviders()
        {
            EnsureContext();
            return session.GetLegacyToolbarProviders(excludeCommandProviders: false);
        }

        private IReadOnlyList<IDataToolkitHeaderActionProvider> GetVisibleHeaderActionProviders()
        {
            EnsureContext();
            return session.GetLegacyHeaderActionProviders(excludeCommandProviders: false);
        }

        private void DrawHeaderToolbar(
            Rect rect,
            IReadOnlyList<IDataToolkitToolbarProvider> visibleToolbarProviders,
            IReadOnlyList<IDataToolkitHeaderActionProvider> visibleHeaderActionProviders)
        {
            GUILayout.BeginArea(rect);
            try
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                {
                    if (compactHeaderLayout)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(context.Settings.WindowTitle, EditorStyles.boldLabel, GUILayout.MinWidth(160f));
                            GUILayout.Space(HeaderActionSpacing);
                            GUILayout.Label(BuildAssetSummaryText(), EditorStyles.miniLabel, GUILayout.Width(220f));
                        }

                        using (new EditorGUILayout.HorizontalScope())
                        {
                            DrawHeaderActionsAndButtons(visibleHeaderActionProviders);
                        }
                    }
                    else
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(context.Settings.WindowTitle, EditorStyles.boldLabel, GUILayout.MinWidth(160f));
                            GUILayout.Label(BuildAssetSummaryText(), EditorStyles.miniLabel, GUILayout.Width(220f));
                            GUILayout.FlexibleSpace();
                            DrawHeaderActionsAndButtons(visibleHeaderActionProviders);
                        }
                    }

                    DrawProjectToolbars(visibleToolbarProviders);
                }
            }
            finally
            {
                GUILayout.EndArea();
            }
        }

        private void DrawHeaderActionsAndButtons(
            IReadOnlyList<IDataToolkitHeaderActionProvider> visibleHeaderActionProviders)
        {
            DrawProjectHeaderActions(visibleHeaderActionProviders);
            if (visibleHeaderActionProviders.Count > 0)
            {
                GUILayout.Space(HeaderActionSpacing);
            }

            if (GUILayout.Button(context.Settings.UiText.Refresh, GUILayout.Width(82f), GUILayout.Height(24f)))
            {
                RefreshCaches();
            }

            if (GUILayout.Button(context.Settings.UiText.Diagnostics, GUILayout.Width(96f), GUILayout.Height(24f)))
            {
                DataToolkitDiagnosticsWindow.Open(context, assetInspectorProviders);
            }
        }

        private void DrawProjectHeaderActions(IReadOnlyList<IDataToolkitHeaderActionProvider> visibleHeaderActionProviders)
        {
            foreach (var headerActionProvider in visibleHeaderActionProviders)
            {
                if (disabledHeaderActionProviders.Contains(headerActionProvider))
                {
                    continue;
                }

                try
                {
                    headerActionProvider.DrawHeaderActions(context);
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    session.ReportHeaderProviderException(headerActionProvider, exception);
                }
            }
        }

        private void DrawProjectToolbars(IReadOnlyList<IDataToolkitToolbarProvider> visibleToolbarProviders)
        {
            foreach (var toolbarProvider in visibleToolbarProviders)
            {
                if (disabledToolbarProviders.Contains(toolbarProvider))
                {
                    continue;
                }

                try
                {
                    toolbarProvider.DrawToolbar(context);
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    session.ReportToolbarProviderException(toolbarProvider, exception);
                }
            }
        }
    }
}
