using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    public enum DataToolkitRailMode
    {
        Types = 0,
        Favorites = 1,
        Recent = 2
    }

    /// <summary>
    /// Per-host workspace session managing selection, navigation history, pending cold-start routes,
    /// provider isolation, persistence, and bidirectional Favorites synchronization.
    /// </summary>
    public sealed class DataToolkitWorkspaceSession : IDisposable
    {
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

        private const double PendingRouteTimeoutSeconds = 5.0;
        private const int PendingRouteMaxAttempts = 3;

        private readonly DataToolkitHostKind hostKind;
        private readonly DataToolkitUserStateStore stateStore;
        private readonly HashSet<IDataToolkitCommandProvider> disabledCommandProviders = new();
        private readonly HashSet<IDataToolkitHeaderActionProvider> disabledHeaderActionProviders = new();
        private readonly HashSet<IDataToolkitToolbarProvider> disabledToolbarProviders = new();
        private readonly HashSet<string> loggedProviderExceptionKeys = new();
        private readonly List<(Type Type, string Guid, string Path)> history = new();

        private DataToolkitProjectProfile profile;
        private DataToolkitContext context;
        private DataToolkitAssetIndex index;
        private DataToolkitUserScopeState userState = new();
        private IDataToolkitFavoritesService subscribedFavoritesService;

        private DataToolkitRailMode railMode = DataToolkitRailMode.Types;
        private Type selectedType;
        private string selectedAssetGuid = string.Empty;
        private string selectedAssetPath = string.Empty;
        private Object selectedAsset;
        private bool allowFullInspectorForSelectedAsset;
        private int historyIndex = -1;
        private DataToolkitRouteTarget? pendingRoute;
        private double pendingRouteExpiresAt;
        private int pendingRouteRemainingAttempts;
        private bool disposed;

        public DataToolkitWorkspaceSession(
            DataToolkitProjectProfile initialProfile,
            DataToolkitHostKind hostKind,
            DataToolkitUserStateStore stateStoreOverride = null)
        {
            this.hostKind = hostKind;
            this.stateStore = stateStoreOverride ?? DataToolkitUserStateStore.Shared;

            DataToolkitFavoritesRegistry.ServiceChanged += OnFavoritesServiceChanged;
            BindFavoritesService(DataToolkitFavoritesRegistry.Current);
            Initialize(initialProfile ?? DataToolkitProjectRegistry.CreateDefaultProfile());
        }

        public event Action ProfileChanged;
        public event Action IndexUpdated;
        public event Action<IReadOnlyCollection<Type>> AffectedTypesChanged;
        public event Action CountsUpdated;
        public event Action SelectionChanged;
        public event Action FilterChanged;
        public event Action LayoutStateChanged;
        public event Action FavoritesChanged;
        public event Action<string> ToastRequested;

        public DataToolkitHostKind HostKind => hostKind;
        public DataToolkitProjectProfile Profile => profile;
        public DataToolkitContext Context => context;
        public DataToolkitAssetIndex Index => index;
        public DataToolkitRailMode RailMode => railMode;
        public Type SelectedType => selectedType;
        public string SelectedAssetGuid => selectedAssetGuid;
        public string SelectedAssetPath => selectedAssetPath;
        public Object SelectedAsset => selectedAsset;
        public bool AllowFullInspectorForSelectedAsset => allowFullInspectorForSelectedAsset;
        public bool HasFavoritesService => DataToolkitFavoritesRegistry.Current != null;
        public bool CanFavoriteSelectedAsset => HasFavoritesService && selectedAsset != null && AssetDatabase.IsMainAsset(selectedAsset);
        internal bool HasPendingRoute => pendingRoute.HasValue;
        public bool CanGoBack => historyIndex > 0;
        public bool CanGoForward => historyIndex >= 0 && historyIndex < history.Count - 1;

        public string TypeSearch => userState.typeSearch ?? string.Empty;
        public string AssetSearch => userState.assetSearch ?? string.Empty;
        public float TypeColumnWidth => Mathf.Clamp(userState.typeColumnWidth, 148f, 460f);
        public float AssetColumnWidth => Mathf.Clamp(userState.assetColumnWidth, 180f, 520f);
        public bool LeftRailCollapsed => userState.leftRailCollapsed;
        public DataToolkitListDensity Density => (DataToolkitListDensity)Mathf.Clamp(userState.density, 0, 1);
        public bool DiagnosticsDrawerOpen => userState.diagnosticsDrawerOpen;
        public IReadOnlyList<string> RecentAssetGuids => userState.recentAssetGuids;
        public Vector2 TypeColumnScroll { get; set; }
        public Vector2 AssetColumnScroll { get; set; }
        public Vector2 InspectorScroll { get; set; }
        public Vector2 BodyHorizontalScroll { get; set; }

        internal HashSet<IDataToolkitHeaderActionProvider> DisabledHeaderActionProviders => disabledHeaderActionProviders;
        internal HashSet<IDataToolkitToolbarProvider> DisabledToolbarProviders => disabledToolbarProviders;

        public void Initialize(DataToolkitProjectProfile nextProfile)
        {
            profile = nextProfile ?? DataToolkitProjectRegistry.CreateDefaultProfile();
            context = new DataToolkitContext(profile.Settings);

            disabledCommandProviders.Clear();
            disabledHeaderActionProviders.Clear();
            disabledToolbarProviders.Clear();
            loggedProviderExceptionKeys.Clear();

            if (index != null)
            {
                index.IndexUpdated -= OnIndexUpdated;
                index.AffectedTypesChanged -= OnAffectedTypesChanged;
                index.CountsUpdated -= OnCountsUpdated;
                index.Dispose();
            }

            index = new DataToolkitAssetIndex(profile.Settings);
            index.IndexUpdated += OnIndexUpdated;
            index.AffectedTypesChanged += OnAffectedTypesChanged;
            index.CountsUpdated += OnCountsUpdated;

            userState = stateStore.LoadOrMigrate(profile.Settings, hostKind);
            TypeColumnScroll = LoadLegacyScroll(profile.Settings, TypeScrollXPrefSuffix, TypeScrollYPrefSuffix);
            AssetColumnScroll = LoadLegacyScroll(profile.Settings, AssetScrollXPrefSuffix, AssetScrollYPrefSuffix);
            InspectorScroll = LoadLegacyScroll(profile.Settings, InspectorScrollXPrefSuffix, InspectorScrollYPrefSuffix);
            BodyHorizontalScroll = new Vector2(EditorPrefs.GetFloat(profile.Settings.PrefKey(BodyScrollXPrefSuffix), 0f), 0f);

            selectedType = null;
            selectedAssetGuid = string.Empty;
            selectedAssetPath = string.Empty;
            selectedAsset = null;
            allowFullInspectorForSelectedAsset = false;
            history.Clear();
            historyIndex = -1;
            CancelPendingRoute();

            if (!RestorePersistedSelection())
                EnsureDefaultTypeSelected();

            ProfileChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        public void SetRailMode(DataToolkitRailMode mode)
        {
            CancelPendingRoute();
            if (mode == DataToolkitRailMode.Favorites && !HasFavoritesService)
                mode = DataToolkitRailMode.Types;
            if (railMode == mode)
                return;

            railMode = mode;
            FilterChanged?.Invoke();
        }

        public void SetTypeSearch(string query)
        {
            string next = query ?? string.Empty;
            if (string.Equals(userState.typeSearch, next, StringComparison.Ordinal))
                return;

            userState.typeSearch = next;
            SaveState();
            FilterChanged?.Invoke();
        }

        public void SetAssetSearch(string query)
        {
            string next = query ?? string.Empty;
            if (string.Equals(userState.assetSearch, next, StringComparison.Ordinal))
                return;

            userState.assetSearch = next;
            SaveState();
            FilterChanged?.Invoke();
        }

        public void SetLeftRailCollapsed(bool collapsed)
        {
            if (userState.leftRailCollapsed == collapsed)
                return;
            userState.leftRailCollapsed = collapsed;
            SaveState();
            LayoutStateChanged?.Invoke();
        }

        public void SetDensity(DataToolkitListDensity density)
        {
            int next = (int)density;
            if (userState.density == next)
                return;
            userState.density = next;
            SaveState();
            LayoutStateChanged?.Invoke();
        }

        public void SetDiagnosticsDrawerOpen(bool open)
        {
            if (userState.diagnosticsDrawerOpen == open)
                return;
            userState.diagnosticsDrawerOpen = open;
            SaveState();
            LayoutStateChanged?.Invoke();
        }

        public void SetColumnWidths(float typeWidth, float assetWidth, bool persist = true)
        {
            userState.typeColumnWidth = Mathf.Clamp(typeWidth, 148f, 460f);
            userState.assetColumnWidth = Mathf.Clamp(assetWidth, 180f, 520f);
            if (persist)
            {
                SaveState();
                EditorPrefs.SetFloat(context.Settings.PrefKey("TypeColumnWidth"), userState.typeColumnWidth);
                EditorPrefs.SetFloat(context.Settings.PrefKey("AssetColumnWidth"), userState.assetColumnWidth);
            }
        }

        public void SelectType(Type type, bool clearAssetSelection = true)
        {
            CancelPendingRoute();
            bool changed = selectedType != type || railMode != DataToolkitRailMode.Types;
            railMode = DataToolkitRailMode.Types;
            selectedType = type;
            AssetColumnScroll = Vector2.zero;
            userState.assetSearch = string.Empty;

            if (clearAssetSelection)
                ClearSelectedAssetInternal(saveState: false);

            SaveState();
            if (changed || clearAssetSelection)
            {
                FilterChanged?.Invoke();
                SelectionChanged?.Invoke();
            }
        }

        public bool SelectAssetByPath(string assetPath, bool recordHistory = true)
        {
            CancelPendingRoute();
            if (string.IsNullOrEmpty(assetPath))
            {
                ClearSelectedAsset();
                return false;
            }

            string normalized = assetPath.Replace('\\', '/');
            if (!index.IsPathInScope(normalized))
                return false;

            string guid = AssetDatabase.AssetPathToGUID(normalized);
            if (!string.IsNullOrEmpty(guid) &&
                string.Equals(selectedAssetGuid, guid, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(selectedAssetPath, normalized, StringComparison.OrdinalIgnoreCase) &&
                selectedAsset != null)
            {
                return true;
            }

            Object loaded = selectedType != null
                ? AssetDiscoveryService.LoadFirstAssetOfType(normalized, selectedType)
                : AssetDatabase.LoadAssetAtPath<Object>(normalized);
            if (loaded == null)
                loaded = AssetDatabase.LoadAssetAtPath<Object>(normalized);

            if (loaded == null)
            {
                ClearSelectedAsset();
                return false;
            }

            // Determine a compatible manageable type BEFORE committing state so non-manageable assets
            // (e.g. Texture2D inside SearchRoots) can never bind under an unrelated selectedType.
            Type resolvedManageableType = ResolveManageableTypeForObject(loaded, selectedType, allowFallbackWhenPreferredInvalid: true);
            if (resolvedManageableType == null)
                return false;

            selectedType = resolvedManageableType;
            ApplySelectedAsset(loaded, normalized, guid, recordHistory);
            return true;
        }

        public bool SelectAssetEntry(DataToolkitAssetEntry entry, bool switchToTypeRail = false, bool recordHistory = true)
        {
            CancelPendingRoute();
            if (entry == null)
            {
                ClearSelectedAsset();
                return false;
            }

            // Enforce active profile manageability up front so stale entries from another profile
            // or non-manageable explicit types can never bypass the active index scope.
            if (entry.AssetType != null && index.FindType(entry.AssetType) == null)
                return false;

            // Resolve strictly by GUID when present so stale list entries never load a different occupant at the old path.
            string resolvedPath = !string.IsNullOrEmpty(entry.Guid)
                ? AssetDatabase.GUIDToAssetPath(entry.Guid)
                : entry.AssetPath;
            if (string.IsNullOrEmpty(resolvedPath))
                return false;
            resolvedPath = resolvedPath.Replace('\\', '/');
            if (!index.IsPathInScope(resolvedPath))
                return false;

            string resolvedGuid = !string.IsNullOrEmpty(entry.Guid)
                ? entry.Guid
                : AssetDatabase.AssetPathToGUID(resolvedPath);

            if (entry.AssetType != null && !CanRestorePersistedAssetPath(resolvedPath, entry.AssetType))
                return false;

            Object loaded = entry.AssetType != null
                ? AssetDiscoveryService.LoadFirstAssetOfType(resolvedPath, entry.AssetType)
                : AssetDatabase.LoadAssetAtPath<Object>(resolvedPath);
            if (loaded == null && entry.AssetType == null)
                loaded = AssetDatabase.LoadAssetAtPath<Object>(resolvedPath);
            if (loaded == null)
                return false;

            Type resolvedManageableType = ResolveManageableTypeForObject(
                loaded,
                entry.AssetType,
                allowFallbackWhenPreferredInvalid: false);
            if (resolvedManageableType == null)
                return false;

            if (selectedType != resolvedManageableType || switchToTypeRail)
            {
                selectedType = resolvedManageableType;
                if (switchToTypeRail)
                    railMode = DataToolkitRailMode.Types;
            }

            ApplySelectedAsset(loaded, resolvedPath, resolvedGuid, recordHistory);
            return true;
        }

        private Type ResolveManageableTypeForObject(
            Object asset,
            Type preferredType,
            bool allowFallbackWhenPreferredInvalid)
        {
            if (asset == null || index == null)
                return null;

            if (preferredType != null)
            {
                if (index.FindType(preferredType) != null && preferredType.IsInstanceOfType(asset))
                    return preferredType;
                if (!allowFallbackWhenPreferredInvalid)
                    return null;
            }

            var exactMatch = index.FindType(asset.GetType());
            if (exactMatch != null)
                return exactMatch.Type;

            for (int i = 0; i < index.Types.Count; i++)
            {
                if (index.Types[i].Type.IsInstanceOfType(asset))
                    return index.Types[i].Type;
            }

            return null;
        }

        public void ClearSelectedAsset()
        {
            CancelPendingRoute();
            ClearSelectedAssetInternal(saveState: true);
            SelectionChanged?.Invoke();
        }

        public void AllowFullInspectorForCurrentAsset()
        {
            if (allowFullInspectorForSelectedAsset)
                return;
            allowFullInspectorForSelectedAsset = true;
            SelectionChanged?.Invoke();
        }

        public bool GoBack()
        {
            CancelPendingRoute();
            if (!CanGoBack)
                return false;
            historyIndex--;
            RestoreHistoryEntry(history[historyIndex]);
            return true;
        }

        public bool GoForward()
        {
            CancelPendingRoute();
            if (!CanGoForward)
                return false;
            historyIndex++;
            RestoreHistoryEntry(history[historyIndex]);
            return true;
        }

        public bool TryApplyRoute(string subrouteId)
        {
            var status = TryApplyRouteWithStatus(subrouteId);
            return status == DataToolkitNavigationStatus.Resolved ||
                   status == DataToolkitNavigationStatus.Accepted;
        }

        public DataToolkitNavigationStatus TryApplyRouteWithStatus(string subrouteId)
        {
            CancelPendingRoute();
            if (!DataToolkitNavigation.TryParseRoute(subrouteId, out var target))
                return DataToolkitNavigationStatus.Failed;

            if (TryResolveRouteTarget(target, out bool permanentFailure))
                return DataToolkitNavigationStatus.Resolved;
            if (permanentFailure)
                return DataToolkitNavigationStatus.Failed;

            if (target.IsVersionedRoute && !string.IsNullOrEmpty(target.AssetGuid))
            {
                // Cold-start safety: refresh index once immediately; only queue if asset isn't imported yet.
                index.RefreshAll(clearDiscoveryCaches: true);
                if (TryResolveRouteTarget(target, out permanentFailure))
                    return DataToolkitNavigationStatus.Resolved;
                if (permanentFailure)
                    return DataToolkitNavigationStatus.Failed;

                pendingRoute = target;
                pendingRouteExpiresAt = EditorApplication.timeSinceStartup + PendingRouteTimeoutSeconds;
                pendingRouteRemainingAttempts = PendingRouteMaxAttempts;
                return DataToolkitNavigationStatus.Accepted;
            }

            return DataToolkitNavigationStatus.Failed;
        }

        public void RefreshCaches()
        {
            string prevTypeId = selectedType?.AssemblyQualifiedName;
            string prevGuid = selectedAssetGuid;
            string prevPath = selectedAssetPath;

            index.RefreshAll(clearDiscoveryCaches: true);

            Type nextType = !string.IsNullOrEmpty(prevTypeId)
                ? index.FindTypeById(prevTypeId)?.Type
                : null;
            if (nextType != selectedType)
            {
                AssetColumnScroll = Vector2.zero;
                userState.assetSearch = string.Empty;
            }

            selectedType = nextType;
            ClearSelectedAssetInternal(saveState: false);

            if (selectedType == null)
            {
                EnsureDefaultTypeSelected();
            }
            else
            {
                // Strictly resolve by GUID when present; never fall back to stale path after delete/reuse.
                string nextPath = !string.IsNullOrEmpty(prevGuid)
                    ? AssetDatabase.GUIDToAssetPath(prevGuid)
                    : prevPath;

                if (!string.IsNullOrEmpty(nextPath) &&
                    index.IsPathInScope(nextPath) &&
                    index.GetAssetsForType(selectedType).Any(e => string.Equals(e.AssetPath, nextPath, StringComparison.OrdinalIgnoreCase)))
                {
                    SelectAssetByPath(nextPath, recordHistory: false);
                }
            }

            SaveState();
            TryResolvePendingRoute();
            IndexUpdated?.Invoke();
            SelectionChanged?.Invoke();
            ToastRequested?.Invoke("已刷新数据索引");
        }

        public IReadOnlyList<DataToolkitTypeEntry> GetVisibleTypes()
        {
            string filter = (userState.typeSearch ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(filter))
                return index.Types;

            var list = new List<DataToolkitTypeEntry>();
            for (int i = 0; i < index.Types.Count; i++)
            {
                var entry = index.Types[i];
                if (entry.DisplayName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    entry.Category.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    list.Add(entry);
                }
            }
            return list;
        }

        public IReadOnlyList<DataToolkitAssetEntry> GetVisibleAssets()
        {
            IReadOnlyList<DataToolkitAssetEntry> source;
            switch (railMode)
            {
                case DataToolkitRailMode.Favorites:
                    var favService = DataToolkitFavoritesRegistry.Current;
                    source = favService != null
                        ? index.ResolveEntriesForGuids(favService.GetFavoritedGuids())
                        : Array.Empty<DataToolkitAssetEntry>();
                    break;
                case DataToolkitRailMode.Recent:
                    source = ResolveRecentEntries();
                    break;
                default:
                    source = selectedType != null
                        ? index.GetAssetsForType(selectedType)
                        : Array.Empty<DataToolkitAssetEntry>();
                    break;
            }

            string filter = (userState.assetSearch ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(filter))
                return source;

            var filtered = new List<DataToolkitAssetEntry>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                var item = source[i];
                if (item.FileName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.RelativeFolder.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.TypeName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    filtered.Add(item);
                }
            }
            return filtered;
        }

        public int GetFavoritedInScopeCount()
        {
            var favService = DataToolkitFavoritesRegistry.Current;
            if (favService == null)
                return 0;
            return index.ResolveEntriesForGuids(favService.GetFavoritedGuids()).Count;
        }

        public bool CanFavoriteEntry(DataToolkitAssetEntry entry)
        {
            if (!HasFavoritesService || entry == null)
                return false;

            string currentPath = ResolveEntryCurrentPath(entry);
            if (string.IsNullOrEmpty(currentPath))
                return false;
            if (entry.AssetType == null)
                return true;
            Type mainType = AssetDatabase.GetMainAssetTypeAtPath(currentPath);
            return mainType != null && (entry.AssetType == mainType || entry.AssetType.IsAssignableFrom(mainType));
        }

        public bool IsAssetFavorited(string assetGuid)
        {
            var favService = DataToolkitFavoritesRegistry.Current;
            return favService != null && !string.IsNullOrEmpty(assetGuid) && favService.IsFavorited(assetGuid);
        }

        public bool ToggleFavorite(DataToolkitAssetEntry entry)
        {
            var favService = DataToolkitFavoritesRegistry.Current;
            if (favService == null || !CanFavoriteEntry(entry))
                return false;

            string currentPath = ResolveEntryCurrentPath(entry);
            if (string.IsNullOrEmpty(currentPath))
                return false;

            if (favService.ToggleFavoriteByPath(currentPath, out bool isFav, out string status))
            {
                ToastRequested?.Invoke(string.IsNullOrEmpty(status)
                    ? (isFav ? $"已收藏：{entry.FileName}" : $"已取消收藏：{entry.FileName}")
                    : status);
                FavoritesChanged?.Invoke();
                return true;
            }

            if (!string.IsNullOrEmpty(status))
                ToastRequested?.Invoke(status);
            return false;
        }

        private string ResolveEntryCurrentPath(DataToolkitAssetEntry entry)
        {
            if (entry == null)
                return string.Empty;
            string path = !string.IsNullOrEmpty(entry.Guid)
                ? AssetDatabase.GUIDToAssetPath(entry.Guid)
                : entry.AssetPath;
            if (string.IsNullOrEmpty(path))
                return string.Empty;
            path = path.Replace('\\', '/');
            return index.IsPathInScope(path) ? path : string.Empty;
        }

        public bool ToggleFavoriteSelectedAsset()
        {
            var favService = DataToolkitFavoritesRegistry.Current;
            if (favService == null || !CanFavoriteSelectedAsset)
                return false;

            if (favService.ToggleFavorite(selectedAsset, out bool isFav, out string status))
            {
                ToastRequested?.Invoke(string.IsNullOrEmpty(status)
                    ? (isFav ? $"已收藏：{selectedAsset.name}" : $"已取消收藏：{selectedAsset.name}")
                    : status);
                FavoritesChanged?.Invoke();
                return true;
            }

            if (!string.IsNullOrEmpty(status))
                ToastRequested?.Invoke(status);
            return false;
        }

        public List<DataToolkitCommand> GetVisibleCommands()
        {
            var commands = new List<DataToolkitCommand>();
            var providers = profile?.CommandProviders;
            if (providers == null || providers.Count == 0)
                return commands;

            for (int i = 0; i < providers.Count; i++)
            {
                var provider = providers[i];
                if (provider == null || disabledCommandProviders.Contains(provider))
                    continue;

                try
                {
                    var provided = provider.GetCommands(context);
                    if (provided == null)
                        continue;

                    foreach (var cmd in provided)
                    {
                        if (cmd != null)
                            commands.Add(cmd);
                    }
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    DisableProvider(provider, disabledCommandProviders, nameof(IDataToolkitCommandProvider.GetCommands), exception);
                }
            }

            commands.Sort((a, b) => a.Order.CompareTo(b.Order));
            return commands;
        }

        public IReadOnlyList<IDataToolkitHeaderActionProvider> GetLegacyHeaderActionProviders(bool excludeCommandProviders = true)
        {
            var list = new List<IDataToolkitHeaderActionProvider>();
            var providers = profile?.HeaderActionProviders;
            if (providers == null)
                return list;

            for (int i = 0; i < providers.Count; i++)
            {
                var provider = providers[i];
                if (provider == null || disabledHeaderActionProviders.Contains(provider))
                    continue;
                if (excludeCommandProviders && provider is IDataToolkitCommandProvider)
                    continue;

                try
                {
                    if (provider.IsVisible(context))
                        list.Add(provider);
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    DisableProvider(provider, disabledHeaderActionProviders, nameof(IDataToolkitHeaderActionProvider.IsVisible), exception);
                }
            }

            return list;
        }

        public IReadOnlyList<IDataToolkitToolbarProvider> GetLegacyToolbarProviders(bool excludeCommandProviders = true)
        {
            var list = new List<IDataToolkitToolbarProvider>();
            var providers = profile?.ToolbarProviders;
            if (providers == null)
                return list;

            for (int i = 0; i < providers.Count; i++)
            {
                var provider = providers[i];
                if (provider == null || disabledToolbarProviders.Contains(provider))
                    continue;
                if (excludeCommandProviders && provider is IDataToolkitCommandProvider)
                    continue;

                try
                {
                    if (provider.IsVisible(context))
                        list.Add(provider);
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    DisableProvider(provider, disabledToolbarProviders, nameof(IDataToolkitToolbarProvider.IsVisible), exception);
                }
            }

            return list;
        }

        internal void ReportHeaderProviderException(IDataToolkitHeaderActionProvider provider, Exception exception)
        {
            DisableProvider(provider, disabledHeaderActionProviders, nameof(IDataToolkitHeaderActionProvider.DrawHeaderActions), exception);
        }

        internal void ReportToolbarProviderException(IDataToolkitToolbarProvider provider, Exception exception)
        {
            DisableProvider(provider, disabledToolbarProviders, nameof(IDataToolkitToolbarProvider.DrawToolbar), exception);
        }

        public string BuildSummaryText()
        {
            string suffix = index.IsWarmupComplete ? string.Empty : "+";
            return string.Format(
                context.Settings.UiText.AssetSummaryFormat,
                index.Types.Count,
                index.TotalCountedAssets,
                suffix);
        }

        public void SaveState()
        {
            if (context == null)
                return;

            string persistedGuid = selectedAssetGuid ?? string.Empty;
            string persistedPath = selectedAssetPath ?? string.Empty;
            if (!string.IsNullOrEmpty(persistedGuid))
            {
                string currentPathForGuid = AssetDatabase.GUIDToAssetPath(persistedGuid);
                if (!string.IsNullOrEmpty(currentPathForGuid))
                    persistedPath = currentPathForGuid;
            }
            else if (!string.IsNullOrEmpty(persistedPath))
            {
                persistedGuid = AssetDatabase.AssetPathToGUID(persistedPath);
            }
            else if (selectedAsset != null)
            {
                persistedPath = AssetDatabase.GetAssetPath(selectedAsset) ?? string.Empty;
                if (!string.IsNullOrEmpty(persistedPath))
                    persistedGuid = AssetDatabase.AssetPathToGUID(persistedPath);
            }

            userState.selectedTypeId = selectedType?.AssemblyQualifiedName ?? string.Empty;
            userState.selectedAssetGuid = persistedGuid;
            userState.selectedAssetPath = persistedPath;
            stateStore.Save(context.Settings, hostKind, userState);
            if (userState.isUnverifiedFallback)
                return;

            // Mirror legacy EditorPrefs keys for backward compatibility with existing tests & consumers.
            EditorPrefs.SetString(context.Settings.PrefKey(TypeSearchPrefSuffix), userState.typeSearch ?? string.Empty);
            EditorPrefs.SetString(context.Settings.PrefKey(AssetSearchPrefSuffix), userState.assetSearch ?? string.Empty);
            SaveLegacyScroll(context.Settings, TypeScrollXPrefSuffix, TypeScrollYPrefSuffix, TypeColumnScroll);
            SaveLegacyScroll(context.Settings, AssetScrollXPrefSuffix, AssetScrollYPrefSuffix, AssetColumnScroll);
            SaveLegacyScroll(context.Settings, InspectorScrollXPrefSuffix, InspectorScrollYPrefSuffix, InspectorScroll);
            EditorPrefs.SetFloat(context.Settings.PrefKey(BodyScrollXPrefSuffix), BodyHorizontalScroll.x);

            if (selectedType == null)
            {
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedTypePrefSuffix));
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix));
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetPathPrefSuffix));
                return;
            }

            EditorPrefs.SetString(context.Settings.PrefKey(SelectedTypePrefSuffix), selectedType.AssemblyQualifiedName);
            if (string.IsNullOrEmpty(persistedGuid) && string.IsNullOrEmpty(persistedPath))
            {
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix));
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetPathPrefSuffix));
                return;
            }

            EditorPrefs.SetString(context.Settings.PrefKey(SelectedAssetPathPrefSuffix), persistedPath);
            EditorPrefs.SetString(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix), persistedGuid);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            SaveState();
            DataToolkitFavoritesRegistry.ServiceChanged -= OnFavoritesServiceChanged;
            BindFavoritesService(null);
            if (index != null)
            {
                index.IndexUpdated -= OnIndexUpdated;
                index.AffectedTypesChanged -= OnAffectedTypesChanged;
                index.CountsUpdated -= OnCountsUpdated;
                index.Dispose();
            }
        }

        private void ApplySelectedAsset(Object asset, string path, string guid, bool recordHistory)
        {
            string normalizedPath = path ?? string.Empty;
            string resolvedGuid = !string.IsNullOrEmpty(guid)
                ? guid
                : string.IsNullOrEmpty(normalizedPath) ? string.Empty : AssetDatabase.AssetPathToGUID(normalizedPath);

            bool isSameTarget = ReferenceEquals(selectedAsset, asset) &&
                                string.Equals(selectedAssetGuid, resolvedGuid, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(selectedAssetPath, normalizedPath, StringComparison.OrdinalIgnoreCase);

            selectedAsset = asset;
            selectedAssetPath = normalizedPath;
            selectedAssetGuid = resolvedGuid;

            // Preserve inspector scroll and full-inspector promotion when re-selecting the exact same active asset.
            if (!isSameTarget)
            {
                allowFullInspectorForSelectedAsset = false;
                InspectorScroll = Vector2.zero;
            }

            Selection.activeObject = asset;

            if (!string.IsNullOrEmpty(selectedAssetGuid))
            {
                userState.recentAssetTypeIds ??= new List<string>();
                DataToolkitUserStateStore.PushRecent(
                    userState.recentAssetGuids,
                    userState.recentAssetTypeIds,
                    selectedAssetGuid,
                    selectedType?.AssemblyQualifiedName);
            }

            if (recordHistory)
                PushHistory(selectedType, selectedAssetGuid, selectedAssetPath);

            SaveState();
            SelectionChanged?.Invoke();
        }

        private void ClearSelectedAssetInternal(bool saveState)
        {
            selectedAssetGuid = string.Empty;
            selectedAssetPath = string.Empty;
            selectedAsset = null;
            allowFullInspectorForSelectedAsset = false;
            InspectorScroll = Vector2.zero;
            Selection.activeObject = null;
            if (saveState)
                SaveState();
        }

        private void PushHistory(Type type, string guid, string path)
        {
            if (historyIndex >= 0 && historyIndex < history.Count - 1)
                history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);

            if (history.Count > 0)
            {
                var last = history[history.Count - 1];
                if (last.Type == type &&
                    string.Equals(last.Guid, guid, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(last.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    historyIndex = history.Count - 1;
                    return;
                }
            }

            history.Add((type, guid, path));
            if (history.Count > 32)
                history.RemoveAt(0);
            historyIndex = history.Count - 1;
        }

        private void RestoreHistoryEntry((Type Type, string Guid, string Path) item)
        {
            string resolvedPath = !string.IsNullOrEmpty(item.Guid)
                ? AssetDatabase.GUIDToAssetPath(item.Guid)
                : item.Path;

            if (!string.IsNullOrEmpty(resolvedPath))
                resolvedPath = resolvedPath.Replace('\\', '/');

            bool validAsset = !string.IsNullOrEmpty(resolvedPath) &&
                              index.IsPathInScope(resolvedPath) &&
                              (item.Type == null || CanRestorePersistedAssetPath(resolvedPath, item.Type));

            if (validAsset)
            {
                Object loaded = item.Type != null
                    ? AssetDiscoveryService.LoadFirstAssetOfType(resolvedPath, item.Type)
                    : AssetDatabase.LoadAssetAtPath<Object>(resolvedPath);
                if (loaded == null)
                    loaded = AssetDatabase.LoadAssetAtPath<Object>(resolvedPath);

                if (loaded != null && (item.Type == null || item.Type.IsInstanceOfType(loaded)))
                {
                    if (item.Type != null)
                    {
                        selectedType = item.Type;
                        railMode = DataToolkitRailMode.Types;
                    }
                    string resolvedGuid = !string.IsNullOrEmpty(item.Guid)
                        ? item.Guid
                        : AssetDatabase.AssetPathToGUID(resolvedPath);
                    ApplySelectedAsset(loaded, resolvedPath, resolvedGuid, recordHistory: false);
                    return;
                }
            }

            // History target is deleted or out of scope: commit a consistent (type, null asset) state
            // rather than leaving a mismatched asset from the previous history entry selected.
            if (item.Type != null && index.FindType(item.Type) != null)
            {
                selectedType = item.Type;
                railMode = DataToolkitRailMode.Types;
            }
            ClearSelectedAssetInternal(saveState: true);
            FilterChanged?.Invoke();
            SelectionChanged?.Invoke();
        }

        private bool RestorePersistedSelection()
        {
            if (string.IsNullOrEmpty(userState.selectedTypeId))
                return false;

            var typeEntry = index.FindTypeById(userState.selectedTypeId);
            if (typeEntry == null)
                return false;

            selectedType = typeEntry.Type;

            string path = string.Empty;
            if (!string.IsNullOrEmpty(userState.selectedAssetGuid))
            {
                // Strictly resolve by GUID when present so path reuse after move/delete never steals selection.
                path = AssetDatabase.GUIDToAssetPath(userState.selectedAssetGuid);
            }
            else
            {
                path = userState.selectedAssetPath;
            }

            if (!string.IsNullOrEmpty(path) && CanRestorePersistedAssetPath(path, selectedType))
            {
                selectedAssetPath = path;
                selectedAssetGuid = !string.IsNullOrEmpty(userState.selectedAssetGuid)
                    ? userState.selectedAssetGuid
                    : AssetDatabase.AssetPathToGUID(path);
                selectedAsset = AssetDiscoveryService.LoadFirstAssetOfType(path, selectedType)
                                ?? AssetDatabase.LoadAssetAtPath<Object>(path);
                Selection.activeObject = selectedAsset;
            }

            return true;
        }

        private bool CanRestorePersistedAssetPath(string assetPath, Type type)
        {
            if (string.IsNullOrEmpty(assetPath) || type == null || !index.IsPathInScope(assetPath))
                return false;

            if (index.GetAssetsForType(type).Any(e => string.Equals(e.AssetPath, assetPath, StringComparison.OrdinalIgnoreCase)))
                return true;

            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                if (asset != null && type.IsInstanceOfType(asset))
                    return true;
            }

            return false;
        }

        private void EnsureDefaultTypeSelected()
        {
            if (selectedType == null && index.Types.Count > 0)
                SelectType(index.Types[0].Type, clearAssetSelection: true);
        }

        private void CancelPendingRoute()
        {
            pendingRoute = null;
            pendingRouteExpiresAt = 0d;
            pendingRouteRemainingAttempts = 0;
        }

        private bool TryResolveRouteTarget(DataToolkitRouteTarget target, out bool permanentFailure)
        {
            permanentFailure = false;

            if (!string.IsNullOrEmpty(target.AssetGuid))
            {
                string resolvedPath = AssetDatabase.GUIDToAssetPath(target.AssetGuid);
                if (!string.IsNullOrEmpty(resolvedPath) && !index.IsPathInScope(resolvedPath))
                {
                    // Asset exists in project but is explicitly outside this profile's search roots / excluded.
                    permanentFailure = true;
                    return false;
                }

                DataToolkitTypeEntry typeEntry = !string.IsNullOrEmpty(target.TypeId)
                    ? index.FindTypeById(target.TypeId)
                    : null;
                if (!string.IsNullOrEmpty(target.TypeId) && typeEntry == null)
                {
                    // Explicit TypeId was requested but is not a manageable type in this profile.
                    permanentFailure = true;
                    return false;
                }

                DataToolkitAssetEntry assetEntry = index.FindAssetByGuid(target.AssetGuid, typeEntry?.Type);

                if (typeEntry == null && assetEntry?.AssetType != null)
                    typeEntry = index.FindType(assetEntry.AssetType);

                if (typeEntry == null || assetEntry == null || assetEntry.AssetType != typeEntry.Type)
                {
                    if (!string.IsNullOrEmpty(resolvedPath))
                    {
                        // File already exists in AssetDatabase and is in scope, yet does not match requested manageable type.
                        permanentFailure = true;
                    }
                    return false;
                }

                // Always load from the live AssetDatabase GUID path (never a stale cached entry.AssetPath
                // that may now be occupied by another asset before this session processes invalidation).
                if (string.IsNullOrEmpty(resolvedPath))
                    return false;

                string livePath = resolvedPath.Replace('\\', '/');
                Object loaded = AssetDiscoveryService.LoadFirstAssetOfType(livePath, typeEntry.Type);
                if (loaded == null || !typeEntry.Type.IsInstanceOfType(loaded))
                {
                    permanentFailure = true;
                    return false;
                }

                string loadedAssetPath = AssetDatabase.GetAssetPath(loaded);
                string loadedGuid = string.IsNullOrEmpty(loadedAssetPath) ? string.Empty : AssetDatabase.AssetPathToGUID(loadedAssetPath);
                if (!string.Equals(loadedGuid, target.AssetGuid, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!string.IsNullOrWhiteSpace(userState.typeSearch) &&
                    typeEntry.DisplayName.IndexOf(userState.typeSearch.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                {
                    userState.typeSearch = string.Empty;
                }

                if (!string.IsNullOrWhiteSpace(userState.assetSearch) &&
                    assetEntry.FileName.IndexOf(userState.assetSearch.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                {
                    userState.assetSearch = string.Empty;
                }

                railMode = DataToolkitRailMode.Types;
                if (selectedType != typeEntry.Type)
                {
                    selectedType = typeEntry.Type;
                    AssetColumnScroll = Vector2.zero;
                }

                ApplySelectedAsset(loaded, livePath, target.AssetGuid, recordHistory: true);
                FilterChanged?.Invoke();
                return true;
            }

            // Type-only route (legacy AssemblyQualifiedName or dt1//<type>).
            DataToolkitTypeEntry onlyTypeEntry = !string.IsNullOrEmpty(target.TypeId)
                ? index.FindTypeById(target.TypeId)
                : null;
            if (onlyTypeEntry == null)
            {
                permanentFailure = true;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(userState.typeSearch) &&
                onlyTypeEntry.DisplayName.IndexOf(userState.typeSearch.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
            {
                userState.typeSearch = string.Empty;
            }

            railMode = DataToolkitRailMode.Types;
            if (selectedType != onlyTypeEntry.Type)
            {
                selectedType = onlyTypeEntry.Type;
                userState.assetSearch = string.Empty;
                AssetColumnScroll = Vector2.zero;
                ClearSelectedAssetInternal(saveState: false);
            }

            SaveState();
            FilterChanged?.Invoke();
            SelectionChanged?.Invoke();
            return true;
        }

        private void TryResolvePendingRoute()
        {
            if (!pendingRoute.HasValue)
                return;

            if (EditorApplication.timeSinceStartup > pendingRouteExpiresAt || pendingRouteRemainingAttempts <= 0)
            {
                CancelPendingRoute();
                return;
            }

            pendingRouteRemainingAttempts--;
            if (TryResolveRouteTarget(pendingRoute.Value, out bool permanentFailure) || permanentFailure)
            {
                CancelPendingRoute();
                return;
            }

            if (pendingRouteRemainingAttempts <= 0)
                CancelPendingRoute();
        }

        private bool RevalidateSelectedAssetAfterIndexChange()
        {
            if (string.IsNullOrEmpty(selectedAssetGuid) && string.IsNullOrEmpty(selectedAssetPath) && selectedAsset == null)
                return false;

            bool changed = false;
            if (!string.IsNullOrEmpty(selectedAssetGuid))
            {
                string resolvedPath = AssetDatabase.GUIDToAssetPath(selectedAssetGuid);
                bool pathValid = !string.IsNullOrEmpty(resolvedPath) &&
                                 index.IsPathInScope(resolvedPath) &&
                                 (selectedType == null || CanRestorePersistedAssetPath(resolvedPath, selectedType));
                if (!pathValid)
                {
                    ClearSelectedAssetInternal(saveState: true);
                    return true;
                }

                if (!string.Equals(selectedAssetPath, resolvedPath, StringComparison.OrdinalIgnoreCase))
                {
                    selectedAssetPath = resolvedPath;
                    changed = true;
                }

                bool assetIdentityMismatch = selectedAsset != null &&
                                             !string.Equals(
                                                 AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(selectedAsset)),
                                                 selectedAssetGuid,
                                                 StringComparison.OrdinalIgnoreCase);

                if (selectedAsset == null || assetIdentityMismatch)
                {
                    selectedAsset = selectedType != null
                        ? AssetDiscoveryService.LoadFirstAssetOfType(resolvedPath, selectedType)
                        : AssetDatabase.LoadAssetAtPath<Object>(resolvedPath);
                    if (selectedAsset == null)
                        selectedAsset = AssetDatabase.LoadAssetAtPath<Object>(resolvedPath);
                    if (selectedAsset == null)
                    {
                        ClearSelectedAssetInternal(saveState: true);
                        return true;
                    }
                    changed = true;
                }

                if (changed)
                    SaveState();
                return changed;
            }

            if (!string.IsNullOrEmpty(selectedAssetPath))
            {
                string guid = AssetDatabase.AssetPathToGUID(selectedAssetPath);
                if (string.IsNullOrEmpty(guid) || !index.IsPathInScope(selectedAssetPath))
                {
                    ClearSelectedAssetInternal(saveState: true);
                    return true;
                }

                selectedAssetGuid = guid;
                SaveState();
                return true;
            }

            return false;
        }

        internal IReadOnlyList<DataToolkitAssetEntry> GetRecentAssetEntries()
        {
            return ResolveRecentEntries();
        }

        private IReadOnlyList<DataToolkitAssetEntry> ResolveRecentEntries()
        {
            var guids = userState.recentAssetGuids;
            if (guids == null || guids.Count == 0)
                return Array.Empty<DataToolkitAssetEntry>();

            var typeIds = userState.recentAssetTypeIds;
            var result = new List<DataToolkitAssetEntry>(guids.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < guids.Count; i++)
            {
                string guid = guids[i];
                if (string.IsNullOrWhiteSpace(guid))
                    continue;

                string typeId = (typeIds != null && i < typeIds.Count) ? typeIds[i] : string.Empty;
                Type preferredType = !string.IsNullOrEmpty(typeId) ? index.FindTypeById(typeId)?.Type : null;
                string dedupKey = guid + "|" + (preferredType?.AssemblyQualifiedName ?? string.Empty);
                if (!seen.Add(dedupKey))
                    continue;

                var entry = index.FindAssetByGuid(guid, preferredType);
                if (entry == null && preferredType == null)
                    entry = index.FindAssetByGuid(guid);
                if (entry != null)
                    result.Add(entry);
            }

            return result;
        }

        private void OnAffectedTypesChanged(IReadOnlyCollection<Type> affectedTypes)
        {
            AffectedTypesChanged?.Invoke(affectedTypes);
        }

        private void OnIndexUpdated()
        {
            bool selectionAdjusted = RevalidateSelectedAssetAfterIndexChange();
            TryResolvePendingRoute();
            IndexUpdated?.Invoke();
            if (selectionAdjusted)
                SelectionChanged?.Invoke();
        }

        private void OnCountsUpdated()
        {
            TryResolvePendingRoute();
            CountsUpdated?.Invoke();
        }

        private void OnFavoritesServiceChanged()
        {
            BindFavoritesService(DataToolkitFavoritesRegistry.Current);
            if (!HasFavoritesService && railMode == DataToolkitRailMode.Favorites)
                railMode = DataToolkitRailMode.Types;
            FavoritesChanged?.Invoke();
        }

        private void BindFavoritesService(IDataToolkitFavoritesService next)
        {
            if (subscribedFavoritesService != null)
                subscribedFavoritesService.Changed -= OnFavoritesDataChanged;
            subscribedFavoritesService = next;
            if (subscribedFavoritesService != null)
                subscribedFavoritesService.Changed += OnFavoritesDataChanged;
        }

        private void OnFavoritesDataChanged()
        {
            FavoritesChanged?.Invoke();
        }

        private void DisableProvider<TProvider>(
            TProvider provider,
            HashSet<TProvider> disabledSet,
            string phase,
            Exception exception)
        {
            if (provider == null)
                return;
            disabledSet.Add(provider);
            string key = $"{provider.GetType().FullName}|{phase}";
            if (loggedProviderExceptionKeys.Add(key))
                Debug.LogException(exception);
        }

        private static Vector2 LoadLegacyScroll(DataToolkitProjectSettings settings, string xSuffix, string ySuffix)
        {
            return new Vector2(
                EditorPrefs.GetFloat(settings.PrefKey(xSuffix), 0f),
                EditorPrefs.GetFloat(settings.PrefKey(ySuffix), 0f));
        }

        private static void SaveLegacyScroll(DataToolkitProjectSettings settings, string xSuffix, string ySuffix, Vector2 value)
        {
            EditorPrefs.SetFloat(settings.PrefKey(xSuffix), value.x);
            EditorPrefs.SetFloat(settings.PrefKey(ySuffix), value.y);
        }
    }
}
