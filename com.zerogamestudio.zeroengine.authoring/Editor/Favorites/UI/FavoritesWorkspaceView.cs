using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Favorites.Editor
{
    internal sealed class FavoritesWorkspaceView : VisualElement, IDisposable
    {
        private const int MaxPreviewRetries = 8, RebindPickerControlId = 482917;
        private readonly bool _isEmbedded;
        private readonly IEditorWorkspaceRouteNavigator _routeNavigator;
        private readonly Action _onPopOutStandalone;

        private Label _totalBadge, _footerStatus;
        private Button _densityButton, _sortButton;
        private ZeSegmentedControl _tabControl;
        private ZeSearchBar _searchBar;
        private VisualElement _bannerHost, _selectedRowElement;
        private ScrollView _scroll;
        private IMGUIContainer _pickerListener;

        private string _query = string.Empty, _selectedKey = string.Empty, _toastText = string.Empty, _pendingRebindEntryId;
        private FavoriteAssetKind? _kindFilter;
        private FavoriteDensity _density;
        private FavoriteSortMode _sortMode;
        private int _activeTab, _previewGeneration, _previewRetryCount, _pendingMainThreadRebuild, _lifecycleGeneration;
        private double _toastExpiresAt;
        private readonly List<(string Key, VisualElement Row, ResolvedFavoriteAsset Resolved, FavoriteEntry Entry)> _navRows = new();
        private readonly List<(Image Thumb, UnityEngine.Object Asset, string Path)> _pendingThumbs = new();
        private IVisualElementScheduledItem _previewRetrySchedule, _toastClearSchedule, _searchDebounceSchedule;
        private bool _rebuildScheduled;
        private volatile bool _isActive;

        internal bool HasPendingMainThreadRebuild => Volatile.Read(ref _pendingMainThreadRebuild) != 0;

        public FavoritesWorkspaceView(bool isEmbedded, IEditorWorkspaceRouteNavigator routeNavigator = null, Action onPopOutStandalone = null)
        {
            _isEmbedded = isEmbedded; _routeNavigator = routeNavigator; _onPopOutStandalone = onPopOutStandalone;
            _isActive = true; _density = FavoritesViewPrefs.Density; _sortMode = FavoritesViewPrefs.SortMode; _activeTab = FavoritesViewPrefs.ActiveTab;
            FavoritesUiResources.AttachStyles(this);
            AddToClassList("ze-fav-shell");
            BuildTree(); Subscribe(); SyncFilterChips(); RebuildNow();
        }

        public void SetActiveTab(int tabIndex) { _activeTab = Mathf.Clamp(tabIndex, 0, 1); FavoritesViewPrefs.ActiveTab = _activeTab; _tabControl?.SetSelectedIndex(_activeTab, false); RebuildNow(); }
        public void SetSearchQuery(string query) { _query = query ?? string.Empty; _searchBar?.SetValueWithoutNotify(_query); RebuildNow(); }
        public void SetDensity(FavoriteDensity d) { _density = d; FavoritesViewPrefs.Density = d; UpdateDensityLabel(); RebuildNow(); }
        public void SetKindFilter(FavoriteAssetKind? k) { _kindFilter = k; SyncFilterChips(); RebuildNow(); }
        internal void SimulateStoreChangedForTest() => OnDataChanged();
        internal void PumpMainThreadRefreshForTest() => PumpMainThreadRebuild();

        public void ShowToast(string message)
        {
            if (!_isActive) return;
            _toastText = message ?? string.Empty; _toastExpiresAt = EditorApplication.timeSinceStartup + 2.8;
            UpdateFooterStatus(FavoritesStore.Shared);
            _toastClearSchedule?.Pause();
            _toastClearSchedule = schedule.Execute(() => { _toastText = string.Empty; UpdateFooterStatus(FavoritesStore.Shared); }).StartingIn(2900);
        }

        public void Dispose()
        {
            if (!_isActive) return;
            _isActive = false; _lifecycleGeneration++; _rebuildScheduled = false;
            Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
            EditorApplication.update -= PumpMainThreadRebuild;
            FavoritesStore.Shared.Changed -= OnDataChanged; FavoritesStore.Shared.StateRefreshed -= OnDataChanged;
            PrefabHistoryStore.Shared.Changed -= OnDataChanged; PrefabHistoryStore.Shared.StateRefreshed -= OnDataChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            _previewGeneration++; _previewRetrySchedule?.Pause(); _searchDebounceSchedule?.Pause(); _toastClearSchedule?.Pause();
            _pendingThumbs.Clear(); _navRows.Clear();
        }

        private void Subscribe()
        {
            FavoritesStore.Shared.Changed += OnDataChanged; FavoritesStore.Shared.StateRefreshed += OnDataChanged;
            PrefabHistoryStore.Shared.Changed += OnDataChanged; PrefabHistoryStore.Shared.StateRefreshed += OnDataChanged;
            EditorApplication.projectChanged += OnProjectChanged; EditorApplication.update += PumpMainThreadRebuild;
        }

        private void BuildTree()
        {
            if (!_isEmbedded) Add(BuildStandaloneHeader());
            Add(BuildControls());
            _bannerHost = El("ze-fav-banner-host"); _bannerHost.style.display = DisplayStyle.None; Add(_bannerHost);
            _scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            _scroll.AddToClassList("ze-fav-scroll");
            RegisterDropZone(_scroll, null, "ze-fav-scroll--drag-over", false);
            Add(_scroll); Add(BuildFooter());

            _pickerListener = new IMGUIContainer(HandleObjectPickerEvents) { style = { height = 0, width = 0, position = Position.Absolute, display = DisplayStyle.None } };
            Add(_pickerListener);
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            _searchBar.BindShortcut(this); _searchBar.SetValueWithoutNotify(_query);
        }

        private VisualElement BuildStandaloneHeader()
        {
            var h = El("ze-fav-header"); var lead = El("ze-fav-header__lead");
            var iw = El("ze-fav-header__icon"); iw.Add(new ZeIcon(ZeIconType.Layers, 13f)); lead.Add(iw);
            lead.Add(Lbl("常用收藏", "ze-fav-header__title"));
            _totalBadge = ZeTheme.CreateBadge("0", ZeTone.Accent); _totalBadge.AddToClassList("ze-fav-header__count"); lead.Add(_totalBadge);
            h.Add(lead); h.Add(BuildActionStrip()); return h;
        }

        private VisualElement BuildActionStrip()
        {
            var a = El("ze-fav-header__actions");
            a.Add(Btn("+ 选中", "将 Project 中当前选中的资产/目录加入收藏", PinSelectedAssets, "ze-fav-icon-btn", "ze-fav-icon-btn--accent"));
            a.Add(Btn("+ 分组", "新建任务收藏分组", PromptCreateGroup, "ze-fav-icon-btn"));
            _densityButton = Btn(string.Empty, string.Empty, () => SetDensity(_density == FavoriteDensity.Compact ? FavoriteDensity.Cozy : FavoriteDensity.Compact), "ze-fav-icon-btn");
            UpdateDensityLabel(); a.Add(_densityButton);
            if (_isEmbedded && _onPopOutStandalone != null)
            { var pop = new Button(() => _onPopOutStandalone()) { tooltip = "弹出独立停靠窗" }; pop.AddToClassList("ze-fav-icon-btn"); pop.Add(new ZeIcon(ZeIconType.ExternalLink, 12f)); a.Add(pop); }
            a.Add(Btn("···", "更多操作（快捷浮窗、导入分组、展开/折叠、存储位置）", ShowOverflowMenu, "ze-fav-icon-btn"));
            return a;
        }

        private VisualElement BuildControls()
        {
            var c = El("ze-fav-controls"); var row = El("ze-fav-toolbar-row"); var left = El("ze-fav-header__lead");
            _tabControl = new ZeSegmentedControl(new[] { "收藏夹", "最近 Prefab" }, _activeTab, minWidthPerOption: 84f);
            _tabControl.style.flexGrow = _isEmbedded ? 0 : 1; _tabControl.style.minWidth = 188; _tabControl.style.flexShrink = 0;
            _tabControl.SelectionChanged += i => { _activeTab = i; FavoritesViewPrefs.ActiveTab = i; RebuildNow(); };
            left.Add(_tabControl);
            if (_isEmbedded) { _totalBadge = ZeTheme.CreateBadge("0", ZeTone.Accent); _totalBadge.AddToClassList("ze-fav-header__count"); left.Add(_totalBadge); }
            row.Add(left); if (_isEmbedded) row.Add(BuildActionStrip()); c.Add(row);

            var sr = El("ze-fav-search-row");
            _searchBar = new ZeSearchBar("搜索名称、别名、路径、分组… (Ctrl+F)");
            _searchBar.QueryChanged += q => { _query = q ?? string.Empty; _searchDebounceSchedule?.Pause(); _searchDebounceSchedule = schedule.Execute(RebuildNow).StartingIn(string.IsNullOrEmpty(_query) ? 0 : 60); };
            _searchBar.AddFilterChip("all", "全部", true); _searchBar.AddFilterChip("prefab", "Prefab"); _searchBar.AddFilterChip("so", "配置");
            _searchBar.AddFilterChip("scene", "场景"); _searchBar.AddFilterChip("material", "材质"); _searchBar.AddFilterChip("folder", "文件夹");
            _searchBar.FilterChipToggled += (k, on) =>
            {
                _kindFilter = (k == "all" || !on) ? null : k switch { "prefab" => FavoriteAssetKind.Prefab, "so" => FavoriteAssetKind.ScriptableObject, "scene" => FavoriteAssetKind.Scene, "material" => FavoriteAssetKind.Material, "folder" => FavoriteAssetKind.Folder, _ => null };
                SyncFilterChips(); RebuildNow();
            };
            sr.Add(_searchBar); c.Add(sr); return c;
        }

        private VisualElement BuildFooter()
        {
            var f = El("ze-fav-footer"); _footerStatus = Lbl(string.Empty, "ze-fav-footer__status"); f.Add(_footerStatus);
            var r = El("ze-fav-footer__right");
            _sortButton = Btn("排序: " + FavoritesViewPrefs.GetSortLabel(_sortMode), "切换组内资产排序方式", ShowSortMenu, "ze-fav-row__quick-btn");
            r.Add(_sortButton); r.Add(Lbl("Alt+Shift+F", "ze-fav-footer__hint", "快捷键打开快捷收藏浮窗")); f.Add(r); return f;
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (_navRows.Count == 0 || evt.target is TextField) return;
            if (evt.keyCode is KeyCode.DownArrow or KeyCode.UpArrow)
            {
                int cur = _navRows.FindIndex(r => r.Key == _selectedKey);
                int next = evt.keyCode == KeyCode.DownArrow ? (cur + 1) % _navRows.Count : (cur <= 0 ? _navRows.Count - 1 : cur - 1);
                SelectRow(_navRows[next].Key, _navRows[next].Row); _scroll.ScrollTo(_navRows[next].Row); evt.StopPropagation();
            }
            else if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
            {
                int cur = _navRows.FindIndex(r => r.Key == _selectedKey); if (cur < 0) return;
                var it = _navRows[cur];
                if (evt.ctrlKey || evt.commandKey) AssetIdentityUtility.PingAsset(it.Resolved);
                else if (it.Resolved.IsAvailable) ExecutePrimaryWithFeedback(it.Resolved);
                else if (it.Entry != null) StartRebindPicker(it.Entry);
                evt.StopPropagation();
            }
        }

        private void HandleObjectPickerEvents()
        {
            if (string.IsNullOrEmpty(_pendingRebindEntryId) || Event.current is not { type: EventType.ExecuteCommand, commandName: "ObjectSelectorClosed" }) return;
            if (EditorGUIUtility.GetObjectPickerControlID() != RebindPickerControlId) return;
            var picked = EditorGUIUtility.GetObjectPickerObject(); string id = _pendingRebindEntryId;
            _pendingRebindEntryId = null; _pickerListener.style.display = DisplayStyle.None;
            if (picked != null && FavoritesStore.Shared.RebindEntry(id, picked)) ShowToast($"已重新绑定：{picked.name}");
        }

        private void SyncFilterChips()
        {
            if (_searchBar == null) return;
            _searchBar.SetFilterChipActive("all", !_kindFilter.HasValue, false);
            _searchBar.SetFilterChipActive("prefab", _kindFilter == FavoriteAssetKind.Prefab, false);
            _searchBar.SetFilterChipActive("so", _kindFilter == FavoriteAssetKind.ScriptableObject, false);
            _searchBar.SetFilterChipActive("scene", _kindFilter == FavoriteAssetKind.Scene, false);
            _searchBar.SetFilterChipActive("material", _kindFilter == FavoriteAssetKind.Material, false);
            _searchBar.SetFilterChipActive("folder", _kindFilter == FavoriteAssetKind.Folder, false);
        }

        private void UpdateDensityLabel()
        {
            if (_densityButton == null) return;
            _densityButton.text = _density == FavoriteDensity.Compact ? "紧凑" : "舒适";
            _densityButton.tooltip = _density == FavoriteDensity.Compact ? "切换为舒适模式（显示路径与缩略图）" : "切换为紧凑行高模式";
        }

        private void ShowSortMenu()
        {
            var m = new GenericMenu();
            foreach (FavoriteSortMode mode in Enum.GetValues(typeof(FavoriteSortMode)))
            {
                var c = mode;
                m.AddItem(new GUIContent(FavoritesViewPrefs.GetSortLabel(c)), _sortMode == c, () => { _sortMode = c; FavoritesViewPrefs.SortMode = c; if (_sortButton != null) _sortButton.text = "排序: " + FavoritesViewPrefs.GetSortLabel(c); RebuildNow(); });
            }
            m.ShowAsContext();
        }

        private void ShowOverflowMenu()
        {
            var store = FavoritesStore.Shared; var m = new GenericMenu();
            if (_isEmbedded && _onPopOutStandalone != null) m.AddItem(new GUIContent("弹出独立停靠窗"), false, () => _onPopOutStandalone());
            m.AddItem(new GUIContent("打开快捷浮窗 (Alt+Shift+F)"), false, FavoritesQuickPopup.Open);
            m.AddSeparator(string.Empty);
            m.AddItem(new GUIContent("展开全部分组"), false, () => store.SetAllGroupsCollapsed(false));
            m.AddItem(new GUIContent("折叠全部分组"), false, () => store.SetAllGroupsCollapsed(true));
            m.AddSeparator(string.Empty);
            m.AddItem(new GUIContent("导入分组 JSON…"), false, ImportGroupFromFile);
            m.AddItem(new GUIContent("在资源管理器中显示收藏文件"), false, () => EditorUtility.RevealInFinder(File.Exists(store.StoragePath) ? store.StoragePath : Path.GetDirectoryName(store.StoragePath)));
            m.AddSeparator(string.Empty);
            int miss = store.Entries.Count(e => !FavoritesUiResources.ResolveCached(e).IsAvailable);
            if (miss > 0) m.AddItem(new GUIContent($"清理失效收藏 ({miss})…"), false, () => { if (EditorUtility.DisplayDialog("清理失效收藏", $"确认移除 {miss} 项不可用收藏？", "移除", "取消")) ShowToast($"已清理 {store.RemoveMissingEntries()} 项失效收藏"); });
            else m.AddDisabledItem(new GUIContent("清理失效收藏 (0)"));
            if (_activeTab == 1)
            {
                m.AddSeparator(string.Empty);
                m.AddItem(new GUIContent("清空最近 Prefab 历史"), false, () =>
                {
                    if (!EditorUtility.DisplayDialog("清空历史", "确认清空全部最近 Prefab 记录？", "清空", "取消")) return;
                    var h = PrefabHistoryStore.Shared; ShowToast(h.TryClear() ? "已清空最近 Prefab 历史" : (string.IsNullOrEmpty(h.Health.WarningMessage) ? "清空失败" : h.Health.WarningMessage));
                });
            }
            m.ShowAsContext();
        }

        private void PinSelectedAssets()
        {
            if (Selection.objects is not { Length: > 0 } sel) { ShowToast("请先在 Project 窗口选中要收藏的资产或目录"); return; }
            ShowBatchToast(FavoritesStore.Shared, FavoritesStore.Shared.AddObjects(sel), null);
        }

        private void ShowBatchToast(FavoritesStore store, FavoritesBatchAddResult r, string gName)
        {
            if (!r.Saved) ShowToast(!string.IsNullOrEmpty(store.Health.WarningMessage) ? store.Health.WarningMessage : !string.IsNullOrEmpty(gName) ? $"目标分组「{gName}」保存失败" : "保存收藏失败");
            else if (r.EffectiveCount > 0) ShowToast(!string.IsNullOrEmpty(gName) ? $"已加入「{gName}」（{r.EffectiveCount} 项）" : $"已加入收藏（{r.EffectiveCount} 项）");
            else if (r.ExistingCount > 0) ShowToast(!string.IsNullOrEmpty(gName) ? $"选中的资产已在「{gName}」中" : "选中的资产已在收藏夹中");
            else ShowToast("选中的对象不可收藏");
        }

        private void PromptCreateGroup() => FavoritesPromptWindow.OpenGroupEditor("新建收藏分组", string.Empty, FavoriteColorTag.Blue, (n, c) =>
        { if (!string.IsNullOrWhiteSpace(n) && FavoritesStore.Shared.CreateGroup(n, c) is { } g) ShowToast($"已创建分组「{g.name}」"); });

        private void ImportGroupFromFile()
        {
            string f = EditorUtility.OpenFilePanel("导入收藏分组 JSON", string.Empty, "json");
            if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
            if (FavoritesStore.Shared.TryImportGroupJson(File.ReadAllText(f), out var g, out int c, out var err)) ShowToast($"已导入分组「{g.name}」（{c} 项）");
            else EditorUtility.DisplayDialog("导入失败", err, "确定");
        }

        private void ExportGroupToFile(FavoriteGroup g)
        {
            string f = EditorUtility.SaveFilePanel("导出分组 JSON", string.Empty, $"ZE_Favorites_{string.Join("_", g.name.Split(Path.GetInvalidFileNameChars()))}.json", "json");
            if (string.IsNullOrEmpty(f)) return;
            string json = FavoritesStore.Shared.ExportGroupJson(g.id);
            if (!string.IsNullOrEmpty(json)) { File.WriteAllText(f, json); ShowToast($"已导出「{g.name}」"); }
        }

        private void OnDataChanged() { if (_isActive) Interlocked.Exchange(ref _pendingMainThreadRebuild, 1); }
        private void PumpMainThreadRebuild()
        {
            if (Volatile.Read(ref _pendingMainThreadRebuild) == 0) return;
            if (!_isActive) { Interlocked.Exchange(ref _pendingMainThreadRebuild, 0); return; }
            if (Interlocked.Exchange(ref _pendingMainThreadRebuild, 0) != 0) ScheduleRebuild();
        }
        private void OnProjectChanged() => ScheduleRebuild();
        private void ScheduleRebuild()
        {
            if (!_isActive || _rebuildScheduled) return;
            _rebuildScheduled = true; int gen = _lifecycleGeneration;
            schedule.Execute(() => { _rebuildScheduled = false; if (_isActive && gen == _lifecycleGeneration) RebuildNow(); });
        }

        private void RebuildNow()
        {
            if (_scroll == null) return;
            _previewGeneration++; _previewRetrySchedule?.Pause(); _previewRetrySchedule = null; _previewRetryCount = 0;
            _pendingThumbs.Clear(); _navRows.Clear(); _selectedRowElement = null;

            var store = FavoritesStore.Shared;
            if (_totalBadge != null) _totalBadge.text = store.Entries.Count.ToString();
            UpdateHealthBanner(store);
            _scroll.Clear();
            if (_searchBar?.Q(className: "ze-search__chips") is { } chips) chips.style.display = _activeTab == 0 ? DisplayStyle.Flex : DisplayStyle.None;

            int matched, total;
            if (_activeTab == 0) RebuildFavoritesTab(store, out matched, out total);
            else RebuildHistoryTab(store, out matched, out total);

            bool hasFilter = _activeTab == 0 ? (!string.IsNullOrWhiteSpace(_query) || _kindFilter.HasValue) : !string.IsNullOrWhiteSpace(_query);
            if (!hasFilter) _searchBar.ClearMatchCount(); else _searchBar.SetMatchCount(matched, total);
            UpdateFooterStatus(store);
            if (_pendingThumbs.Count > 0) SchedulePreviewRetry(_previewGeneration);
        }

        private void ClearFilters() { _kindFilter = null; _query = string.Empty; SyncFilterChips(); _searchBar?.SetValueWithoutNotify(string.Empty); RebuildNow(); }

        private void UpdateHealthBanner(FavoritesStore store)
        {
            _bannerHost.Clear();
            var hist = PrefabHistoryStore.Shared; bool isHist = _activeTab == 1 && hist.Health.HasWarning;
            var h = isHist ? hist.Health : store.Health;
            if (!h.HasWarning) { _bannerHost.style.display = DisplayStyle.None; return; }
            Action act = h.CanReset ? () =>
            {
                if (!EditorUtility.DisplayDialog("备份并重置", "原文件将被备份留存，并重建空白本地文件。是否继续？", "确认", "取消")) return;
                bool ok = isHist ? hist.ResetCorruptedStorage() : store.ResetCorruptedStorage();
                if (ok) ShowToast("已备份原文件并重置存储");
                else { UpdateHealthBanner(store); string w = isHist ? hist.Health.WarningMessage : store.Health.WarningMessage; ShowToast(string.IsNullOrEmpty(w) ? "重置失败" : w); }
            } : !h.CanWrite ? () =>
            {
                if (isHist) { hist.Reload(); ShowToast(hist.Health.CanWrite ? "已重新读取最近 Prefab 历史" : hist.Health.WarningMessage); }
                else { store.Reload(); ShowToast(store.Health.CanWrite ? "已重新读取收藏文件" : store.Health.WarningMessage); }
            } : null;
            _bannerHost.Add(new ZeNoticeBanner(isHist ? "Prefab 历史存储保护" : "本地收藏存储保护", h.WarningMessage, ZeTone.Warning, h.CanReset ? "备份并重置" : !h.CanWrite ? "重新加载" : null, act));
            _bannerHost.style.display = DisplayStyle.Flex;
        }

        private void RebuildFavoritesTab(FavoritesStore store, out int matchedCount, out int totalCount)
        {
            matchedCount = 0; totalCount = store.Entries.Count;
            if (store.Entries.Count == 0 && store.Groups.Count == 0)
            { _scroll.Add(new ZeEmptyState("把常用 Prefab 和配置表拖到这里", "支持跨目录分组、同一资产归属多组、中文别名与原位拖入 Scene / Inspector。", ZeIconType.Layers, "新建第一个分组", PromptCreateGroup)); return; }

            bool filtering = !string.IsNullOrWhiteSpace(_query) || _kindFilter.HasValue;
            var matched = new HashSet<string>(StringComparer.Ordinal);
            var ungrouped = FilterAndSort(store, store.GetEntriesInGroup(null), matched);
            if (ungrouped.Count > 0)
            {
                _scroll.Add(Lbl($"未分组 ({ungrouped.Count})", "ze-fav-section-label"));
                foreach (var it in ungrouped) _scroll.Add(BuildFavoriteRow(store, null, it.Entry, it.Resolved));
            }
            var groups = store.Groups;
            for (int i = 0; i < groups.Count; i++)
            {
                var entries = FilterAndSort(store, store.GetEntriesInGroup(groups[i].id), matched);
                if (!filtering || entries.Count > 0) _scroll.Add(BuildGroupCard(store, groups[i], i, entries, filtering));
            }
            matchedCount = matched.Count;
            if (filtering && matchedCount == 0) _scroll.Add(new ZeEmptyState("没有匹配的收藏项", "请检查搜索关键词或类型筛选条件。", ZeIconType.Search, "清除筛选", ClearFilters));
        }

        private List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)> FilterAndSort(FavoritesStore store, IReadOnlyList<FavoriteEntry> entries, HashSet<string> matched)
        {
            var list = new List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)>(entries.Count);
            foreach (var e in entries)
            {
                var r = FavoritesUiResources.ResolveCached(e);
                if (!AssetIdentityUtility.MatchesQuery(e, r, _query, _kindFilter, store.GetGroupNamesForEntry(e))) continue;
                matched.Add(e.id); list.Add((e, r));
            }
            if (_sortMode == FavoriteSortMode.Name) list.Sort((a, b) => string.Compare(a.Resolved.DisplayName, b.Resolved.DisplayName, StringComparison.OrdinalIgnoreCase));
            else if (_sortMode == FavoriteSortMode.Type) list.Sort((a, b) => { int c = a.Resolved.Kind.CompareTo(b.Resolved.Kind); return c != 0 ? c : string.Compare(a.Resolved.DisplayName, b.Resolved.DisplayName, StringComparison.OrdinalIgnoreCase); });
            else if (_sortMode == FavoriteSortMode.DateAdded) list.Sort((a, b) => b.Entry.addedUtcTicks.CompareTo(a.Entry.addedUtcTicks));
            return list;
        }

        private VisualElement BuildGroupCard(FavoritesStore store, FavoriteGroup group, int idx, List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)> entries, bool forceExpanded)
        {
            bool collapsed = group.collapsed && !forceExpanded;
            var card = El("ze-fav-group", FavoritesUiResources.GetGroupColorClass(group.color));
            if (collapsed) card.AddToClassList("ze-fav-group--collapsed");
            var header = El("ze-fav-group__header");
            var chev = new ZeIcon(collapsed ? ZeIconType.ChevronRight : ZeIconType.ChevronDown, 12f); chev.AddToClassList("ze-fav-group__chevron");
            header.Add(chev); header.Add(Lbl(group.name, "ze-fav-group__title")); header.Add(Lbl(entries.Count.ToString(), "ze-fav-group__count"));
            var actions = El("ze-fav-group__actions"); string gid = group.id;
            actions.Add(Btn("+", $"将当前选中的资产加入「{group.name}」", () =>
            {
                if (store.GetGroup(gid) is not { } g) { ShowToast("目标分组已不存在，已刷新"); ScheduleRebuild(); return; }
                if (Selection.objects is not { Length: > 0 } sel) { ShowToast("请先在 Project 中选中要加入该组的资产"); return; }
                ShowBatchToast(store, store.AddObjects(sel, g.id), g.name);
            }, "ze-fav-group__action-btn"));
            actions.Add(Btn("···", "分组操作", () => ShowGroupMenu(store, group, idx), "ze-fav-group__action-btn"));
            header.Add(actions);

            header.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (IsInsideButton(evt.target as VisualElement)) return;
                if (evt.button == 0) { if (evt.clickCount == 2) PromptEditGroup(store, group); else if (!forceExpanded) store.SetGroupCollapsed(group.id, !group.collapsed); evt.StopPropagation(); }
                else if (evt.button == 1) { ShowGroupMenu(store, group, idx); evt.StopPropagation(); }
            });
            RegisterDropZone(card, group.id, "ze-fav-group--drag-over", true);
            card.Add(header);
            if (!collapsed)
            {
                var body = El("ze-fav-group__body");
                if (entries.Count == 0) body.Add(Lbl("将 Project 中的 Prefab、配置或目录拖到此处", "ze-fav-group__empty"));
                else foreach (var it in entries) body.Add(BuildFavoriteRow(store, group.id, it.Entry, it.Resolved));
                card.Add(body);
            }
            return card;
        }

        private VisualElement BuildFavoriteRow(FavoritesStore store, string groupId, FavoriteEntry entry, ResolvedFavoriteAsset resolved)
        {
            string key = (groupId ?? string.Empty) + "|" + entry.id; bool cozy = _density == FavoriteDensity.Cozy;
            bool isData = resolved.IsAvailable && FavoritesUiResources.CanOpenInDataToolkitCached(resolved.Asset);
            string sub = (!cozy && resolved.IsAvailable && string.IsNullOrEmpty(entry.note)) ? null
                : !resolved.IsAvailable ? (resolved.Status == FavoriteItemStatus.SubAssetMissing ? $"子资产缺失 · {resolved.CurrentPath}" : $"暂不可用 · {entry.lastKnownPath}")
                : (!string.IsNullOrEmpty(entry.note) ? entry.note : resolved.CurrentPath);
            string badge = !resolved.IsAvailable ? "缺失" : isData ? "数据表" : AssetIdentityUtility.GetKindDisplayLabel(resolved.Kind);

            var row = FavoritesUiResources.CreateRowShell(resolved, cozy, entry.color, sub, badge, isData, out var thumb, out var meta, out bool pending);
            if (pending && resolved.IsAvailable) _pendingThumbs.Add((thumb, resolved.Asset, resolved.CurrentPath));
            if (_selectedKey == key) { row.AddToClassList("ze-fav-row--selected"); _selectedRowElement = row; }
            row.tooltip = BuildTooltip(store, entry, resolved);

            var hover = El("ze-fav-row__hover-actions");
            if (resolved.IsAvailable)
            {
                hover.Add(Btn("定位", "在 Project 高亮定位", () => AssetIdentityUtility.PingAsset(resolved), "ze-fav-row__quick-btn"));
                hover.Add(Btn("复制", "复制资产路径", () => { EditorGUIUtility.systemCopyBuffer = resolved.CurrentPath; ShowToast("已复制路径"); }, "ze-fav-row__quick-btn"));
            }
            meta.Insert(0, hover);

            var drag = new FavoritesDragManipulator(() => (resolved.IsAvailable ? resolved.Asset : null, resolved.IsAvailable ? resolved.CurrentPath : null, resolved.DisplayName, entry.id, groupId));
            row.AddManipulator(drag);
            row.RegisterCallback<PointerDownEvent>(e => { if (e.button == 0 && !IsInsideButton(e.target as VisualElement)) SelectRow(key, row); });
            row.RegisterCallback<MouseDownEvent>(e => { if (!IsInsideButton(e.target as VisualElement) && e.button == 1) { ShowEntryMenu(store, groupId, entry, resolved); e.StopPropagation(); } });
            row.RegisterCallback<ClickEvent>(e =>
            {
                if (e.button != 0 || IsInsideButton(e.target as VisualElement) || drag.ConsumeDragOccurred()) return;
                SelectRow(key, row);
                if (e.clickCount == 2) { if (resolved.IsAvailable) ExecutePrimaryWithFeedback(resolved); else StartRebindPicker(entry); }
                else if (e.clickCount == 1 && resolved.IsAvailable) AssetIdentityUtility.PingAsset(resolved);
            });
            _navRows.Add((key, row, resolved, entry));
            return row;
        }

        private void SelectRow(string key, VisualElement row)
        {
            _selectedKey = key;
            if (_selectedRowElement != row) { _selectedRowElement?.RemoveFromClassList("ze-fav-row--selected"); _selectedRowElement = row; _selectedRowElement?.AddToClassList("ze-fav-row--selected"); }
        }

        private void RebuildHistoryTab(FavoritesStore store, out int matched, out int total)
        {
            var hist = PrefabHistoryStore.Shared.Entries; total = hist.Count; matched = 0;
            if (hist.Count == 0) { _scroll.Add(new ZeEmptyState("暂无最近打开的 Prefab", "在 Project 中双击任意 Prefab 进入编辑模式后自动记录。", ZeIconType.Sparkles)); return; }
            _scroll.Add(Lbl($"最近编辑的 Prefab（共 {hist.Count} 项）", "ze-fav-section-label"));
            bool cozy = _density == FavoriteDensity.Cozy;
            foreach (var h in hist)
            {
                var tmp = new FavoriteEntry { guid = h.guid, lastKnownPath = h.lastKnownPath, lastKnownName = h.lastKnownName, assetTypeName = "GameObject", kind = FavoriteAssetKind.Prefab };
                var r = FavoritesUiResources.ResolveCached(tmp);
                if (!AssetIdentityUtility.MatchesQuery(tmp, r, _query, null)) continue;
                matched++;
                string sub = (cozy || !r.IsAvailable) ? (r.IsAvailable ? r.CurrentPath : $"暂不可用 · {h.lastKnownPath}") : null;
                var row = FavoritesUiResources.CreateRowShell(r, cozy, FavoriteColorTag.Slate, sub, null, false, out var thumb, out var meta, out bool pending);
                if (pending && r.IsAvailable) _pendingThumbs.Add((thumb, r.Asset, r.CurrentPath));
                row.tooltip = r.IsAvailable ? r.CurrentPath : $"暂不可用：{h.lastKnownPath}";
                meta.Add(Lbl(AssetIdentityUtility.FormatRelativeTime(h.lastOpenedUtcTicks), "ze-fav-row__time"));
                string guid = h.guid; bool isFav = store.FindMainEntryByGuid(guid) != null;
                var star = Btn(isFav ? "★" : "☆", isFav ? "点击移除收藏" : "一键加入收藏", () =>
                {
                    var cur = store.FindMainEntryByGuid(guid);
                    if (cur == null && r.IsAvailable) ShowToast(store.AddObject(r.Asset) != null ? $"已收藏：{r.OriginalName}" : store.Health.WarningMessage);
                    else if (cur != null) ShowToast(store.RemoveEntry(cur.id) ? $"已取消收藏：{r.OriginalName}" : store.Health.WarningMessage);
                }, isFav ? new[] { "ze-fav-row__star", "ze-fav-row__star--active" } : new[] { "ze-fav-row__star" });
                meta.Add(star);
                FavoritesDragManipulator drag = r.IsAvailable ? new(() => (r.Asset, r.CurrentPath, r.OriginalName, null, null)) : null;
                if (drag != null) row.AddManipulator(drag);
                row.RegisterCallback<ClickEvent>(e =>
                {
                    if (e.button != 0 || !r.IsAvailable || IsInsideButton(e.target as VisualElement) || (drag != null && drag.ConsumeDragOccurred())) return;
                    if (e.clickCount == 2) AssetIdentityUtility.ExecutePrimaryAction(r, _routeNavigator); else if (e.clickCount == 1) AssetIdentityUtility.PingAsset(r);
                });
                _navRows.Add(("hist|" + guid, row, r, null)); _scroll.Add(row);
            }
            if (!string.IsNullOrWhiteSpace(_query) && matched == 0) _scroll.Add(new ZeEmptyState("没有匹配的最近 Prefab", "请检查搜索关键词。", ZeIconType.Search, "清除搜索", ClearFilters));
        }

        private void ShowGroupMenu(FavoritesStore store, FavoriteGroup g, int idx)
        {
            var m = new GenericMenu();
            m.AddItem(new GUIContent("重命名 / 换色…"), false, () => PromptEditGroup(store, g));
            m.AddItem(new GUIContent("导出分组 JSON…"), false, () => ExportGroupToFile(g));
            m.AddSeparator(string.Empty);
            if (idx > 0) m.AddItem(new GUIContent("上移分组"), false, () => store.MoveGroup(g.id, idx - 1)); else m.AddDisabledItem(new GUIContent("上移分组"));
            if (idx < store.Groups.Count - 1) m.AddItem(new GUIContent("下移分组"), false, () => store.MoveGroup(g.id, idx + 1)); else m.AddDisabledItem(new GUIContent("下移分组"));
            m.AddSeparator(string.Empty);
            m.AddItem(new GUIContent("删除分组（保留组内资产）"), false, () =>
            {
                if (EditorUtility.DisplayDialog("删除分组", $"删除分组「{g.name}」？组内资产将移至未分组或保留在其他分组中。", "删除", "取消"))
                    ShowToast(store.DeleteGroup(g.id) ? $"已删除分组「{g.name}」" : (string.IsNullOrEmpty(store.Health.WarningMessage) ? "删除失败" : store.Health.WarningMessage));
            });
            m.ShowAsContext();
        }

        private void PromptEditGroup(FavoritesStore store, FavoriteGroup g)
        {
            string gid = g.id, on = g.name; var oc = g.color;
            FavoritesPromptWindow.OpenGroupEditor("编辑分组", on, oc, (n, c) =>
            {
                if (string.IsNullOrWhiteSpace(n) || (n.Trim() == on && c == oc)) return;
                if (!store.TryPatchGroup(gid, on, oc, n.Trim(), c)) ShowToast(string.IsNullOrEmpty(store.Health.WarningMessage) ? "分组已被其他操作更新，请重试" : store.Health.WarningMessage);
            });
        }

        private void ExecutePrimaryWithFeedback(ResolvedFavoriteAsset r)
        {
            if (r.IsAvailable && FavoritesUiResources.CanOpenInDataToolkitCached(r.Asset))
            {
                if (DataToolkitBridge.TryOpenInDataToolkit(r.Asset, _routeNavigator)) return;
                Selection.activeObject = r.Asset; AssetIdentityUtility.PingAsset(r); ShowToast("无法在 Data Manager 中打开，已在 Inspector 中选中"); return;
            }
            AssetIdentityUtility.ExecutePrimaryAction(r, _routeNavigator);
        }

        private void ShowEntryMenu(FavoritesStore store, string currentGroupId, FavoriteEntry e, ResolvedFavoriteAsset r)
        {
            var m = new GenericMenu();
            if (r.IsAvailable)
            {
                if (FavoritesUiResources.CanOpenInDataToolkitCached(r.Asset)) m.AddItem(new GUIContent("在 Data Manager 中打开"), false, () => { if (!DataToolkitBridge.TryOpenInDataToolkit(r.Asset, _routeNavigator)) ShowToast("无法在 Data Manager 中打开"); });
                else m.AddItem(new GUIContent(AssetIdentityUtility.GetPrimaryActionLabel(r)), false, () => AssetIdentityUtility.ExecutePrimaryAction(r, _routeNavigator));
                m.AddItem(new GUIContent("在 Project 窗口定位 (Ping)"), false, () => AssetIdentityUtility.PingAsset(r));
                m.AddItem(new GUIContent("选中并打开 Inspector"), false, () => { Selection.activeObject = r.Asset; EditorGUIUtility.PingObject(r.Asset); });
                m.AddItem(new GUIContent("复制资产路径"), false, () => { EditorGUIUtility.systemCopyBuffer = r.CurrentPath; ShowToast("已复制路径"); });
            }
            else
            {
                m.AddItem(new GUIContent("重新绑定缺失资产…"), false, () => StartRebindPicker(e));
                if (!string.IsNullOrEmpty(e.lastKnownPath)) m.AddItem(new GUIContent("复制最后已知路径"), false, () => { EditorGUIUtility.systemCopyBuffer = e.lastKnownPath; ShowToast("已复制原路径"); });
            }
            m.AddSeparator(string.Empty);
            m.AddItem(new GUIContent("设置个人别名 / 备注 / 色标…"), false, () =>
            {
                string eid = e.id, oa = e.alias ?? string.Empty, on = e.note ?? string.Empty; var oc = e.color;
                FavoritesPromptWindow.OpenAliasEditor(r.OriginalName, oa, on, oc, (a, n, c) =>
                {
                    string na = a?.Trim() ?? string.Empty, nn = n ?? string.Empty;
                    if (na == oa && nn == on && c == oc) return;
                    if (!store.TryPatchEntryMetadata(eid, oa, on, oc, na, nn, c)) ShowToast(string.IsNullOrEmpty(store.Health.WarningMessage) ? "收藏信息已被其他操作更新，请重试" : store.Health.WarningMessage);
                });
            });
            foreach (var g in store.Groups)
            {
                string gid = g.id; bool mem = e.groupIds != null && e.groupIds.Contains(gid);
                m.AddItem(new GUIContent($"所属分组/{g.name}"), mem, () => { if (mem) store.RemoveEntryFromGroup(e.id, gid); else store.AddEntryToGroup(e.id, gid); });
            }
            m.AddSeparator(string.Empty);
            if (!string.IsNullOrEmpty(currentGroupId)) m.AddItem(new GUIContent("从本组移出"), false, () => store.RemoveEntryFromGroup(e.id, currentGroupId));
            m.AddItem(new GUIContent("永久移出收藏"), false, () => store.RemoveEntry(e.id));
            m.ShowAsContext();
        }

        private void StartRebindPicker(FavoriteEntry e) { _pendingRebindEntryId = e.id; _pickerListener.style.display = DisplayStyle.Flex; EditorGUIUtility.ShowObjectPicker<UnityEngine.Object>(null, false, string.Empty, RebindPickerControlId); }

        private void RegisterDropZone(VisualElement t, string groupId, string hoverClass, bool stopProp)
        {
            t.RegisterCallback<DragUpdatedEvent>(e => { if (!CanAcceptDrag()) return; DragAndDrop.visualMode = IsInternalDrag() ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Copy; t.AddToClassList(hoverClass); if (stopProp) e.StopPropagation(); });
            t.RegisterCallback<DragPerformEvent>(e => { t.RemoveFromClassList(hoverClass); if (!CanAcceptDrag()) return; DragAndDrop.AcceptDrag(); ApplyDrop(groupId); if (stopProp) e.StopPropagation(); });
            t.RegisterCallback<DragLeaveEvent>(_ => t.RemoveFromClassList(hoverClass));
            t.RegisterCallback<DragExitedEvent>(_ => t.RemoveFromClassList(hoverClass));
        }

        private static bool IsInternalDrag() => DragAndDrop.GetGenericData(FavoritesDragManipulator.InternalEntryIdKey) is string id && !string.IsNullOrEmpty(id);
        private static bool IsInsideButton(VisualElement el) => el is Button || el?.GetFirstAncestorOfType<Button>() != null;
        private bool CanAcceptDrag() => _activeTab == 0 && (IsInternalDrag() || FavoritesWindow.TryExtractExternalDropPayload(DragAndDrop.objectReferences, DragAndDrop.paths, out _, out _));

        private void ApplyDrop(string targetGroupId)
        {
            var store = FavoritesStore.Shared;
            if (IsInternalDrag())
            {
                string eid = DragAndDrop.GetGenericData(FavoritesDragManipulator.InternalEntryIdKey) as string;
                string fromGid = DragAndDrop.GetGenericData(FavoritesDragManipulator.InternalSourceGroupKey) as string;
                string fromName = store.GetGroup(fromGid)?.name;
                DragAndDrop.SetGenericData(FavoritesDragManipulator.InternalEntryIdKey, null);
                DragAndDrop.SetGenericData(FavoritesDragManipulator.InternalSourceGroupKey, null);
                if (!store.MoveEntryToGroup(eid, fromGid, targetGroupId)) return;
                if (store.GetGroup(targetGroupId) is { } dst) ShowToast($"已移入「{dst.name}」");
                else { var rem = store.GetGroupNamesForEntry(store.GetEntry(eid)); ShowToast(rem.Count == 0 ? "已移至未分组" : !string.IsNullOrEmpty(fromName) ? $"已从「{fromName}」移出（仍保留于 {rem.Count} 个分组）" : "已更新分组归属"); }
                return;
            }
            if (!FavoritesWindow.TryExtractExternalDropPayload(DragAndDrop.objectReferences, DragAndDrop.paths, out var objs, out var paths)) { ShowToast("拖入的内容不包含可收藏的项目资产"); return; }
            ShowBatchToast(store, objs is { Count: > 0 } ? store.AddObjects(objs, targetGroupId) : store.AddPaths(paths, targetGroupId), store.GetGroup(targetGroupId)?.name);
        }

        private void SchedulePreviewRetry(int gen)
        {
            if (!_isActive || gen != _previewGeneration || _pendingThumbs.Count == 0 || _previewRetryCount >= MaxPreviewRetries) return;
            _previewRetryCount++; _previewRetrySchedule?.Pause();
            _previewRetrySchedule = schedule.Execute(() => RetryPendingPreviews(gen)).StartingIn(160);
        }

        private void RetryPendingPreviews(int gen)
        {
            if (!_isActive || gen != _previewGeneration || _pendingThumbs.Count == 0) return;
            bool cozy = _density == FavoriteDensity.Cozy;
            for (int i = _pendingThumbs.Count - 1; i >= 0; i--)
            {
                var it = _pendingThumbs[i];
                if (it.Thumb?.panel == null || it.Asset == null) { _pendingThumbs.RemoveAt(i); continue; }
                var tex = FavoritesUiResources.GetThumbnail(it.Asset, it.Path, cozy, out bool pending);
                if (tex != null) it.Thumb.image = tex;
                if (!pending) _pendingThumbs.RemoveAt(i);
            }
            if (_pendingThumbs.Count > 0) SchedulePreviewRetry(gen);
        }

        private void UpdateFooterStatus(FavoritesStore store)
        {
            if (_footerStatus == null) return;
            if (!string.IsNullOrEmpty(_toastText) && EditorApplication.timeSinceStartup < _toastExpiresAt) { _footerStatus.text = _toastText; return; }
            _footerStatus.text = _activeTab == 0 ? $"{store.Groups.Count} 个分组 · {store.Entries.Count} 项收藏 · 本地隔离"
                : $"{PrefabHistoryStore.Shared.Entries.Count} 条 Prefab 记录 · {(PrefabHistoryStore.Shared.Health.CanWrite ? "自动追踪" : "只读保护")}";
        }

        private static string BuildTooltip(FavoritesStore store, FavoriteEntry e, ResolvedFavoriteAsset r)
        {
            var lines = new List<string> { r.DisplayName };
            if (r.HasAlias) lines.Add($"原名：{r.OriginalName}");
            lines.Add(r.IsAvailable ? $"路径：{r.CurrentPath}" : $"原路径（当前不可用）：{e.lastKnownPath}");
            if (!string.IsNullOrEmpty(e.note)) lines.Add($"备注：{e.note}");
            var g = store.GetGroupNamesForEntry(e); if (g.Count > 0) lines.Add($"分组：{string.Join("、", g)}");
            lines.Add("左键拖出可复用至 Scene / Hierarchy / Inspector；双击执行默认打开。");
            return string.Join("\n", lines);
        }

        private static VisualElement El(params string[] cls) { var e = new VisualElement(); foreach (string c in cls) e.AddToClassList(c); return e; }
        private static Label Lbl(string text, string cls, string tip = null) { var l = new Label(text) { enableRichText = false, tooltip = tip ?? string.Empty }; l.AddToClassList(cls); return l; }
        private static Button Btn(string text, string tip, Action click, params string[] cls) { var b = new Button(click) { text = text, tooltip = tip ?? string.Empty, enableRichText = false }; foreach (string c in cls) b.AddToClassList(c); return b; }
    }
}
