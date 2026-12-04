using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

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

        private readonly CompositeAssetInspector inspector = new();
        private readonly SafeSerializedAssetInspector safeInspector = new();
        private readonly LazyPreviewAssetInspector lazyPreviewInspector = new();
        private readonly Dictionary<Type, int> assetCountCache = new();
        private readonly Queue<Type> pendingCountTypes = new();
        private readonly HashSet<IDataToolkitToolbarProvider> disabledToolbarProviders = new();
        private readonly HashSet<IDataToolkitHeaderActionProvider> disabledHeaderActionProviders = new();
        private readonly HashSet<string> loggedProviderExceptionKeys = new();

        [SerializeField] private string serializedProjectId;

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
        private float typeColumnWidth = DefaultTypeColumnWidth;
        private float assetColumnWidth = DefaultAssetColumnWidth;
        private string activeResizeKey;
        private bool isWarmingAssetCounts;
        private bool allowFullInspectorForSelectedAsset;
        private bool compactHeaderLayout = true;
        private bool embeddedHost;
        private Action repaintRequested;

        private readonly struct SelectionSnapshot
        {
            public SelectionSnapshot(Type selectedType, string selectedTypeId, string assetPath, string assetGuid)
            {
                SelectedType = selectedType;
                SelectedTypeId = selectedTypeId;
                AssetPath = assetPath;
                AssetGuid = assetGuid;
            }

            public Type SelectedType { get; }
            public string SelectedTypeId { get; }
            public string AssetPath { get; }
            public string AssetGuid { get; }
        }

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

        internal static DataToolkitWindow CreateEmbedded(DataToolkitProjectProfile profile, Action repaint)
        {
            var view = CreateInstance<DataToolkitWindow>();
            view.embeddedHost = true;
            view.hideFlags = HideFlags.HideAndDontSave;
            view.repaintRequested = repaint;
            view.Initialize(profile);
            return view;
        }

        private void Initialize(DataToolkitProjectProfile profile, string serializedProjectIdOverride = null)
        {
            profile ??= DataToolkitProjectRegistry.CreateDefaultProfile();
            var settings = profile.Settings;
            serializedProjectId = string.IsNullOrWhiteSpace(serializedProjectIdOverride)
                ? settings.ProjectId
                : serializedProjectIdOverride.Trim();
            context = new DataToolkitContext(settings);
            toolbarProviders = profile.ToolbarProviders;
            headerActionProviders = profile.HeaderActionProviders;
            assetInspectorProviders = profile.AssetInspectorProviders;
            disabledToolbarProviders.Clear();
            disabledHeaderActionProviders.Clear();
            loggedProviderExceptionKeys.Clear();
            inspector.SetCustomInspectors(context, assetInspectorProviders);
            titleContent = new GUIContent(settings.WindowTitle);
            minSize = new Vector2(980f, 560f);
            typeColumnWidth = Mathf.Clamp(EditorPrefs.GetFloat(settings.PrefKey("TypeColumnWidth"), DefaultTypeColumnWidth), MinColumnWidth, MaxColumnWidth);
            assetColumnWidth = Mathf.Clamp(EditorPrefs.GetFloat(settings.PrefKey("AssetColumnWidth"), DefaultAssetColumnWidth), MinColumnWidth, MaxColumnWidth);
            typeSearch = EditorPrefs.GetString(settings.PrefKey(TypeSearchPrefSuffix), string.Empty);
            assetSearch = EditorPrefs.GetString(settings.PrefKey(AssetSearchPrefSuffix), string.Empty);
            typeColumnScroll = LoadScroll(settings, TypeScrollXPrefSuffix, TypeScrollYPrefSuffix);
            assetColumnScroll = LoadScroll(settings, AssetScrollXPrefSuffix, AssetScrollYPrefSuffix);
            inspectorScroll = LoadScroll(settings, InspectorScrollXPrefSuffix, InspectorScrollYPrefSuffix);
            bodyHorizontalScroll = new Vector2(
                EditorPrefs.GetFloat(settings.PrefKey(BodyScrollXPrefSuffix), 0f),
                0f);
            typesToDisplay = ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(settings).ToArray();
            if (!RestorePersistedSelection())
            {
                EnsureSelectedType();
            }

            StartAssetCountWarmup();
        }

        private void OnEnable()
        {
            DataToolkitProjectRegistry.ProfilesChanged += RestoreRegisteredProfileForSerializedProjectId;
            DataToolkitProjectRegistry.DefaultProfileRegistered += RestoreDefaultProfileIfUsingGenericFallback;

            if (context == null)
            {
                InitializeFromSerializedProjectId();
            }
        }

        private void OnDisable()
        {
            if (context != null)
            {
                SavePersistentState();
                EditorPrefs.SetFloat(context.Settings.PrefKey("TypeColumnWidth"), Mathf.Clamp(typeColumnWidth, MinColumnWidth, MaxColumnWidth));
                EditorPrefs.SetFloat(context.Settings.PrefKey("AssetColumnWidth"), Mathf.Clamp(assetColumnWidth, MinColumnWidth, MaxColumnWidth));
            }

            inspector.Dispose();
            safeInspector.Dispose();
            lazyPreviewInspector.Dispose();
            StopAssetCountWarmup();
            DataToolkitProjectRegistry.ProfilesChanged -= RestoreRegisteredProfileForSerializedProjectId;
            DataToolkitProjectRegistry.DefaultProfileRegistered -= RestoreDefaultProfileIfUsingGenericFallback;
            repaintRequested = null;
        }

        private void OnProjectChange()
        {
            RefreshCaches();
        }

        private void OnGUI()
        {
            EnsureContext();
            ZeroEngine.EditorUI.EditorUiGUILayout.Header(
                "Data Toolkit",
                "Browse project data types, assets, and inspectors");
            var sharedHeaderAnchor = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true));
            var visibleToolbarProviders = GetVisibleToolbarProviders();
            var visibleHeaderActionProviders = GetVisibleHeaderActionProviders();
            var contentWidth = Mathf.Max(0f, position.width - WindowPadding * 2f);
            var headerHeight = CalculateHeaderHeight(visibleToolbarProviders.Count, contentWidth);
            var sharedHeaderBottom = sharedHeaderAnchor.yMax + HeaderBodySpacing;
            var headerRect = new Rect(WindowPadding, sharedHeaderBottom, contentWidth, headerHeight);
            var bodyRect = new Rect(
                WindowPadding,
                headerRect.yMax + HeaderBodySpacing,
                contentWidth,
                Mathf.Max(0f, position.height - headerRect.yMax - HeaderBodySpacing - WindowPadding));

            DrawHeaderToolbar(headerRect, visibleToolbarProviders, visibleHeaderActionProviders);
            DrawBodyLayout(bodyRect);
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

        private void EnsureContext()
        {
            if (context == null)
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
            // A resize can change the resolved width after Layout. Keep the same
            // control tree until the next Layout, including during Repaint.
            if (Event.current.type == EventType.Layout)
                compactHeaderLayout = availableWidth < CompactHeaderWidth;
            float baseHeight = compactHeaderLayout ? CompactHeaderHeight : HeaderRowHeight;
            return baseHeight + visibleToolbarCount * ProjectToolbarRowHeight;
        }

        private IReadOnlyList<IDataToolkitToolbarProvider> GetVisibleToolbarProviders()
        {
            var visibleProviders = new List<IDataToolkitToolbarProvider>();

            foreach (var toolbarProvider in toolbarProviders)
            {
                if (toolbarProvider == null || disabledToolbarProviders.Contains(toolbarProvider))
                {
                    continue;
                }

                try
                {
                    if (toolbarProvider.IsVisible(context))
                    {
                        visibleProviders.Add(toolbarProvider);
                    }
                }
                catch (Exception exception)
                {
                    DisableProvider(toolbarProvider, disabledToolbarProviders, nameof(IDataToolkitToolbarProvider.IsVisible), exception);
                }
            }

            return visibleProviders;
        }

        private IReadOnlyList<IDataToolkitHeaderActionProvider> GetVisibleHeaderActionProviders()
        {
            var visibleProviders = new List<IDataToolkitHeaderActionProvider>();

            foreach (var headerActionProvider in headerActionProviders)
            {
                if (headerActionProvider == null || disabledHeaderActionProviders.Contains(headerActionProvider))
                {
                    continue;
                }

                try
                {
                    if (headerActionProvider.IsVisible(context))
                    {
                        visibleProviders.Add(headerActionProvider);
                    }
                }
                catch (Exception exception)
                {
                    DisableProvider(headerActionProvider, disabledHeaderActionProviders, nameof(IDataToolkitHeaderActionProvider.IsVisible), exception);
                }
            }

            return visibleProviders;
        }

        private void DrawHeaderToolbar(
            Rect rect,
            IReadOnlyList<IDataToolkitToolbarProvider> visibleToolbarProviders,
            IReadOnlyList<IDataToolkitHeaderActionProvider> visibleHeaderActionProviders)
        {
            GUILayout.BeginArea(rect);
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
            GUILayout.EndArea();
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
                    DisableProvider(headerActionProvider, disabledHeaderActionProviders, nameof(IDataToolkitHeaderActionProvider.DrawHeaderActions), exception);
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
                    DisableProvider(toolbarProvider, disabledToolbarProviders, nameof(IDataToolkitToolbarProvider.DrawToolbar), exception);
                }
            }
        }
    }
}
