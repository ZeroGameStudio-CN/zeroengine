using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Favorites.Editor
{
    /// <summary>
    /// Flagship dockable UI Toolkit window for ZeroEngine Favorites.
    /// Built on the ZeroEngine Editor UI 2.0 Precision Studio Design System.
    /// </summary>
    public sealed class FavoritesWindow : EditorWindow
    {
        private const int MaxPreviewRetries = 8;
        private const int RebindPickerControlId = 482917;

        private Label _totalBadge;
        private Button _densityButton;
        private ZeSegmentedControl _tabControl;
        private ZeSearchBar _searchBar;
        private VisualElement _bannerHost;
        private ScrollView _scroll;
        private Label _footerStatus;
        private Button _sortButton;

        private string _query = string.Empty;
        private FavoriteAssetKind? _kindFilter;
        private FavoriteDensity _density;
        private FavoriteSortMode _sortMode;
        private int _activeTab;
        private string _selectedKey = string.Empty;
        private VisualElement _selectedRowElement;
        private string _toastText = string.Empty;
        private double _toastExpiresAt;
        private string _pendingRebindEntryId;
        private readonly List<(Image Thumb, UnityEngine.Object Asset, string Path)> _pendingThumbs = new();
        private int _previewGeneration;
        private int _previewRetryCount;
        private IVisualElementScheduledItem _previewRetrySchedule;
        private IVisualElementScheduledItem _toastClearSchedule;
        private bool _rebuildScheduled;
        private int _pendingMainThreadRebuild;
        private int _lifecycleGeneration;
        private volatile bool _isEnabled;

        internal bool HasPendingMainThreadRebuild => Volatile.Read(ref _pendingMainThreadRebuild) != 0;
        internal void SimulateStoreChangedForTest() => OnDataChanged();
        internal void PumpMainThreadRefreshForTest() => PumpMainThreadRebuild();
        internal void SimulateDisableForTest() => OnDisable();

        [MenuItem("ZGS/常用收藏", false, 240)]
        [MenuItem("Window/ZeroEngine/Favorites", false, 240)]
        public static FavoritesWindow Open()
        {
            var window = GetWindow<FavoritesWindow>();
            window.titleContent = new GUIContent("常用收藏", EditorGUIUtility.FindTexture("Favorite"));
            window.minSize = new Vector2(260f, 240f);
            window.Show();
            return window;
        }

        internal static void NotifyAction(string message, EditorWindow preferredHost = null)
        {
            if (string.IsNullOrEmpty(message))
                return;

            bool shownVisibly = false;
            if (preferredHost != null)
            {
                preferredHost.ShowNotification(new GUIContent(message), 2.5);
                shownVisibly = true;
            }

            foreach (var win in Resources.FindObjectsOfTypeAll<FavoritesWindow>())
            {
                if (win != null)
                {
                    win.ShowToast(message);
                    if (win.hasFocus || EditorWindow.focusedWindow == win)
                        shownVisibly = true;
                }
            }

            if (!shownVisibly)
            {
                var host = EditorWindow.focusedWindow ?? (EditorWindow)SceneView.lastActiveSceneView;
                if (host != null)
                    host.ShowNotification(new GUIContent(message), 2.5);
                else
                    Debug.Log($"[ZE Favorites] {message}");
            }
        }

        private void OnEnable()
        {
            _isEnabled = true;
            titleContent = new GUIContent("常用收藏", EditorGUIUtility.FindTexture("Favorite"));
            minSize = new Vector2(260f, 240f);
            _density = FavoritesViewPrefs.Density;
            _sortMode = FavoritesViewPrefs.SortMode;
            _activeTab = FavoritesViewPrefs.ActiveTab;

            FavoritesStore.Shared.Changed -= OnDataChanged;
            FavoritesStore.Shared.Changed += OnDataChanged;
            FavoritesStore.Shared.StateRefreshed -= OnDataChanged;
            FavoritesStore.Shared.StateRefreshed += OnDataChanged;
            PrefabHistoryStore.Shared.Changed -= OnDataChanged;
            PrefabHistoryStore.Shared.Changed += OnDataChanged;
            PrefabHistoryStore.Shared.StateRefreshed -= OnDataChanged;
            PrefabHistoryStore.Shared.StateRefreshed += OnDataChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorApplication.update -= PumpMainThreadRebuild;
            EditorApplication.update += PumpMainThreadRebuild;
        }

        private void OnDisable()
        {
            _isEnabled = false;
            _lifecycleGeneration++;
            _rebuildScheduled = false;
            Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
            EditorApplication.update -= PumpMainThreadRebuild;
            FavoritesStore.Shared.Changed -= OnDataChanged;
            FavoritesStore.Shared.StateRefreshed -= OnDataChanged;
            PrefabHistoryStore.Shared.Changed -= OnDataChanged;
            PrefabHistoryStore.Shared.StateRefreshed -= OnDataChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            _previewGeneration++;
            _previewRetrySchedule?.Pause();
            _previewRetrySchedule = null;
            _pendingThumbs.Clear();
            _toastClearSchedule?.Pause();
        }

        private void OnGUI()
        {
            // Handle Unity ObjectPicker callback for missing-asset rebinding.
            if (string.IsNullOrEmpty(_pendingRebindEntryId))
                return;

            var evt = Event.current;
            if (evt == null || evt.type != EventType.ExecuteCommand)
                return;

            if (evt.commandName == "ObjectSelectorClosed" &&
                EditorGUIUtility.GetObjectPickerControlID() == RebindPickerControlId)
            {
                var picked = EditorGUIUtility.GetObjectPickerObject();
                string entryId = _pendingRebindEntryId;
                _pendingRebindEntryId = null;
                if (picked != null && FavoritesStore.Shared.RebindEntry(entryId, picked))
                    ShowToast($"已重新绑定：{picked.name}");
            }
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            FavoritesUiResources.AttachStyles(root);

            var shell = new VisualElement();
            shell.AddToClassList("ze-fav-shell");

            shell.Add(BuildHeader());
            shell.Add(BuildControls());

            _bannerHost = new VisualElement();
            _bannerHost.AddToClassList("ze-fav-banner-host");
            _bannerHost.style.display = DisplayStyle.None;
            shell.Add(_bannerHost);

            _scroll = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden
            };
            _scroll.AddToClassList("ze-fav-scroll");
            RegisterRootDropZone(_scroll);
            shell.Add(_scroll);

            shell.Add(BuildFooter());
            root.Add(shell);

            _searchBar.BindShortcut(shell);
            _searchBar.SetValueWithoutNotify(_query);
            SyncFilterChips();
            RebuildNow();
        }

        public void SetActiveTab(int tabIndex)
        {
            _activeTab = Mathf.Clamp(tabIndex, 0, 1);
            FavoritesViewPrefs.ActiveTab = _activeTab;
            _tabControl?.SetSelectedIndex(_activeTab, notify: false);
            RebuildNow();
        }

        public void SetSearchQuery(string query)
        {
            _query = query ?? string.Empty;
            _searchBar?.SetValueWithoutNotify(_query);
            RebuildNow();
        }

        public void SetDensity(FavoriteDensity density)
        {
            _density = density;
            FavoritesViewPrefs.Density = density;
            UpdateDensityButtonLabel();
            RebuildNow();
        }

        public void SetKindFilter(FavoriteAssetKind? kind)
        {
            _kindFilter = kind;
            SyncFilterChips();
            RebuildNow();
        }

        private VisualElement BuildHeader()
        {
            var header = new VisualElement();
            header.AddToClassList("ze-fav-header");

            var lead = new VisualElement();
            lead.AddToClassList("ze-fav-header__lead");

            var iconWrap = new VisualElement();
            iconWrap.AddToClassList("ze-fav-header__icon");
            iconWrap.Add(new ZeIcon(ZeIconType.Layers, 13f));
            lead.Add(iconWrap);

            var title = new Label("常用收藏") { enableRichText = false };
            title.AddToClassList("ze-fav-header__title");
            lead.Add(title);

            _totalBadge = ZeTheme.CreateBadge("0", ZeTone.Accent);
            _totalBadge.AddToClassList("ze-fav-header__count");
            lead.Add(_totalBadge);
            header.Add(lead);

            var actions = new VisualElement();
            actions.AddToClassList("ze-fav-header__actions");

            var pinBtn = new Button(PinSelectedAssets)
            {
                text = "+ 选中",
                tooltip = "将 Project 中当前选中的资产/目录加入收藏",
                enableRichText = false
            };
            pinBtn.AddToClassList("ze-fav-icon-btn");
            pinBtn.AddToClassList("ze-fav-icon-btn--accent");
            actions.Add(pinBtn);

            var newGroupBtn = new Button(PromptCreateGroup)
            {
                text = "+ 分组",
                tooltip = "新建任务收藏分组",
                enableRichText = false
            };
            newGroupBtn.AddToClassList("ze-fav-icon-btn");
            actions.Add(newGroupBtn);

            _densityButton = new Button(ToggleDensity) { enableRichText = false };
            _densityButton.AddToClassList("ze-fav-icon-btn");
            UpdateDensityButtonLabel();
            actions.Add(_densityButton);

            var moreBtn = new Button(ShowOverflowMenu)
            {
                text = "⋯",
                tooltip = "更多操作（快捷浮窗、导入分组、展开/折叠、存储位置）",
                enableRichText = false
            };
            moreBtn.AddToClassList("ze-fav-icon-btn");
            actions.Add(moreBtn);

            header.Add(actions);
            return header;
        }

        private VisualElement BuildControls()
        {
            var controls = new VisualElement();
            controls.AddToClassList("ze-fav-controls");

            var tabsRow = new VisualElement();
            tabsRow.AddToClassList("ze-fav-tabs-row");
            _tabControl = new ZeSegmentedControl(new[] { "收藏夹", "最近 Prefab" }, _activeTab);
            _tabControl.SelectionChanged += idx =>
            {
                _activeTab = idx;
                FavoritesViewPrefs.ActiveTab = idx;
                RebuildNow();
            };
            tabsRow.Add(_tabControl);
            controls.Add(tabsRow);

            var searchRow = new VisualElement();
            searchRow.AddToClassList("ze-fav-search-row");
            _searchBar = new ZeSearchBar("搜索名称、别名、路径、分组… (Ctrl+F)");
            _searchBar.QueryChanged += q =>
            {
                _query = q ?? string.Empty;
                RebuildNow();
            };
            _searchBar.AddFilterChip("all", "全部", initialActive: true);
            _searchBar.AddFilterChip("prefab", "Prefab");
            _searchBar.AddFilterChip("so", "配置");
            _searchBar.AddFilterChip("scene", "场景");
            _searchBar.AddFilterChip("material", "材质");
            _searchBar.AddFilterChip("folder", "文件夹");
            _searchBar.FilterChipToggled += OnFilterChipToggled;
            searchRow.Add(_searchBar);
            controls.Add(searchRow);

            return controls;
        }

        private VisualElement BuildFooter()
        {
            var footer = new VisualElement();
            footer.AddToClassList("ze-fav-footer");

            _footerStatus = new Label { enableRichText = false };
            _footerStatus.AddToClassList("ze-fav-footer__status");
            footer.Add(_footerStatus);

            var right = new VisualElement();
            right.AddToClassList("ze-fav-footer__right");

            _sortButton = new Button(ShowSortMenu)
            {
                text = "排序: " + FavoritesViewPrefs.GetSortLabel(_sortMode),
                tooltip = "切换组内资产排序方式",
                enableRichText = false
            };
            _sortButton.AddToClassList("ze-fav-row__quick-btn");
            right.Add(_sortButton);

            var shortcutHint = new Label("Alt+Shift+F")
            {
                tooltip = "快捷键打开快捷收藏浮窗",
                enableRichText = false
            };
            shortcutHint.AddToClassList("ze-fav-footer__hint");
            right.Add(shortcutHint);

            footer.Add(right);
            return footer;
        }

        private void OnFilterChipToggled(string key, bool active)
        {
            if (key == "all" || !active)
            {
                _kindFilter = null;
            }
            else
            {
                _kindFilter = key switch
                {
                    "prefab" => FavoriteAssetKind.Prefab,
                    "so" => FavoriteAssetKind.ScriptableObject,
                    "scene" => FavoriteAssetKind.Scene,
                    "material" => FavoriteAssetKind.Material,
                    "folder" => FavoriteAssetKind.Folder,
                    _ => null
                };
            }

            SyncFilterChips();
            RebuildNow();
        }

        private void SyncFilterChips()
        {
            if (_searchBar == null) return;
            _searchBar.SetFilterChipActive("all", !_kindFilter.HasValue, notify: false);
            _searchBar.SetFilterChipActive("prefab", _kindFilter == FavoriteAssetKind.Prefab, notify: false);
            _searchBar.SetFilterChipActive("so", _kindFilter == FavoriteAssetKind.ScriptableObject, notify: false);
            _searchBar.SetFilterChipActive("scene", _kindFilter == FavoriteAssetKind.Scene, notify: false);
            _searchBar.SetFilterChipActive("material", _kindFilter == FavoriteAssetKind.Material, notify: false);
            _searchBar.SetFilterChipActive("folder", _kindFilter == FavoriteAssetKind.Folder, notify: false);
        }

        private void UpdateDensityButtonLabel()
        {
            if (_densityButton == null) return;
            _densityButton.text = _density == FavoriteDensity.Compact ? "紧凑" : "舒适";
            _densityButton.tooltip = _density == FavoriteDensity.Compact
                ? "当前：紧凑行高（点击切换为舒适模式，显示路径与缩略图）"
                : "当前：舒适行高（点击切换为紧凑模式）";
        }

        private void ToggleDensity()
        {
            SetDensity(_density == FavoriteDensity.Compact ? FavoriteDensity.Cozy : FavoriteDensity.Compact);
        }

        private void ShowSortMenu()
        {
            var menu = new GenericMenu();
            foreach (FavoriteSortMode mode in Enum.GetValues(typeof(FavoriteSortMode)))
            {
                var captured = mode;
                menu.AddItem(new GUIContent(FavoritesViewPrefs.GetSortLabel(captured)), _sortMode == captured, () =>
                {
                    _sortMode = captured;
                    FavoritesViewPrefs.SortMode = captured;
                    if (_sortButton != null)
                        _sortButton.text = "排序: " + FavoritesViewPrefs.GetSortLabel(captured);
                    RebuildNow();
                });
            }
            menu.ShowAsContext();
        }

        private void ShowOverflowMenu()
        {
            var store = FavoritesStore.Shared;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("打开快捷浮窗 (Alt+Shift+F)"), false, FavoritesQuickPopup.Open);
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("展开全部分组"), false, () => store.SetAllGroupsCollapsed(false));
            menu.AddItem(new GUIContent("折叠全部分组"), false, () => store.SetAllGroupsCollapsed(true));
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("导入分组 JSON…"), false, ImportGroupFromFile);
            menu.AddItem(new GUIContent("在资源管理器中显示收藏文件"), false, () =>
            {
                if (File.Exists(store.StoragePath))
                    EditorUtility.RevealInFinder(store.StoragePath);
                else
                    EditorUtility.RevealInFinder(Path.GetDirectoryName(store.StoragePath));
            });
            menu.AddSeparator(string.Empty);

            int missingCount = store.Entries.Count(e => !AssetIdentityUtility.Resolve(e).IsAvailable);
            if (missingCount > 0)
            {
                menu.AddItem(new GUIContent($"清理失效收藏 ({missingCount})…"), false, () =>
                {
                    if (EditorUtility.DisplayDialog("清理失效收藏", $"当前有 {missingCount} 项在当前分支不可用的收藏，确认移除？", "移除", "取消"))
                    {
                        int removed = store.RemoveMissingEntries();
                        ShowToast($"已清理 {removed} 项失效收藏");
                    }
                });
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("清理失效收藏 (0)"));
            }

            if (_activeTab == 1)
            {
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("清空最近 Prefab 历史"), false, () =>
                {
                    if (EditorUtility.DisplayDialog("清空历史", "确认清空全部最近 Prefab 记录？", "清空", "取消"))
                    {
                        var history = PrefabHistoryStore.Shared;
                        if (history.TryClear())
                            ShowToast("已清空最近 Prefab 历史");
                        else
                            ShowToast(string.IsNullOrEmpty(history.Health.WarningMessage)
                                ? "清空最近 Prefab 历史失败，已同步最新状态"
                                : history.Health.WarningMessage);
                    }
                });
            }

            menu.ShowAsContext();
        }

        private void PinSelectedAssets()
        {
            var targets = Selection.objects;
            if (targets == null || targets.Length == 0)
            {
                ShowToast("请先在 Project 窗口选中要收藏的资产或目录");
                return;
            }

            var store = FavoritesStore.Shared;
            var result = store.AddObjects(targets);
            ShowBatchAddToast(store, result, null);
        }

        private void ShowBatchAddToast(FavoritesStore store, FavoritesBatchAddResult result, string targetGroupName)
        {
            if (!result.Saved)
            {
                ShowToast(string.IsNullOrEmpty(store.Health.WarningMessage)
                    ? (!string.IsNullOrEmpty(targetGroupName) ? $"目标分组「{targetGroupName}」已失效或保存失败" : "保存收藏失败")
                    : store.Health.WarningMessage);
                return;
            }

            if (result.EffectiveCount > 0)
            {
                ShowToast(!string.IsNullOrEmpty(targetGroupName)
                    ? $"已加入「{targetGroupName}」（{result.EffectiveCount} 项）"
                    : $"已加入收藏（{result.EffectiveCount} 项）");
            }
            else if (result.ExistingCount > 0)
            {
                ShowToast(!string.IsNullOrEmpty(targetGroupName)
                    ? $"选中的资产已在「{targetGroupName}」中"
                    : "选中的资产已在收藏夹中");
            }
            else
            {
                ShowToast("选中的对象不可收藏");
            }
        }

        private void PromptCreateGroup()
        {
            FavoritesPromptWindow.OpenGroupEditor("新建收藏分组", string.Empty, FavoriteColorTag.Blue, (name, color) =>
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                var group = FavoritesStore.Shared.CreateGroup(name, color);
                if (group != null)
                    ShowToast($"已创建分组「{group.name}」");
            });
        }

        private void ImportGroupFromFile()
        {
            string file = EditorUtility.OpenFilePanel("导入收藏分组 JSON", string.Empty, "json");
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return;

            string json = File.ReadAllText(file);
            if (FavoritesStore.Shared.TryImportGroupJson(json, out var group, out int count, out var error))
                ShowToast($"已导入分组「{group.name}」（{count} 项）");
            else
                EditorUtility.DisplayDialog("导入失败", error, "确定");
        }

        private void ExportGroupToFile(FavoriteGroup group)
        {
            string safeName = string.Join("_", group.name.Split(Path.GetInvalidFileNameChars()));
            string file = EditorUtility.SaveFilePanel("导出分组 JSON", string.Empty, $"ZE_Favorites_{safeName}.json", "json");
            if (string.IsNullOrEmpty(file)) return;

            string json = FavoritesStore.Shared.ExportGroupJson(group.id);
            if (!string.IsNullOrEmpty(json))
            {
                File.WriteAllText(file, json);
                ShowToast($"已导出「{group.name}」");
            }
        }

        private void OnDataChanged()
        {
            if (!_isEnabled)
                return;

            // Worker-thread safe: set atomic flag only; EditorApplication.update (registered on main thread)
            // drains it without racing Unity's static EditorApplication.delayCall delegate.
            Interlocked.Exchange(ref _pendingMainThreadRebuild, 1);
        }

        private void PumpMainThreadRebuild()
        {
            if (!_isEnabled || this == null)
            {
                Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
                return;
            }

            if (Interlocked.Exchange(ref _pendingMainThreadRebuild, 0) != 0)
                ScheduleRebuild();
        }

        private void OnProjectChanged()
        {
            ScheduleRebuild();
        }

        private void ScheduleRebuild()
        {
            if (!_isEnabled || _rebuildScheduled || rootVisualElement == null) return;
            _rebuildScheduled = true;
            int generation = _lifecycleGeneration;
            rootVisualElement.schedule.Execute(() =>
            {
                _rebuildScheduled = false;
                if (!_isEnabled || this == null || generation != _lifecycleGeneration)
                    return;
                RebuildNow();
            });
        }

        private void RebuildNow()
        {
            if (_scroll == null) return;
            _previewGeneration++;
            _previewRetrySchedule?.Pause();
            _previewRetrySchedule = null;
            _previewRetryCount = 0;
            _pendingThumbs.Clear();
            _selectedRowElement = null;

            var store = FavoritesStore.Shared;
            _totalBadge.text = store.Entries.Count.ToString();

            UpdateHealthBanner(store);
            _scroll.Clear();

            int matchedCount;
            int totalCount;

            var chips = _searchBar?.Q(className: "ze-search__chips");
            if (chips != null)
                chips.style.display = _activeTab == 0 ? DisplayStyle.Flex : DisplayStyle.None;

            if (_activeTab == 0)
            {
                RebuildFavoritesTab(store, out matchedCount, out totalCount);
            }
            else
            {
                RebuildHistoryTab(store, out matchedCount, out totalCount);
            }

            bool hasActiveFilter = _activeTab == 0
                ? (!string.IsNullOrWhiteSpace(_query) || _kindFilter.HasValue)
                : !string.IsNullOrWhiteSpace(_query);
            if (!hasActiveFilter)
                _searchBar.ClearMatchCount();
            else
                _searchBar.SetMatchCount(matchedCount, totalCount);

            UpdateFooterStatus(store);

            if (_pendingThumbs.Count > 0)
                SchedulePreviewRetry(_previewGeneration);
        }

        private void ClearFiltersAndRebuild()
        {
            _kindFilter = null;
            _query = string.Empty;
            SyncFilterChips();
            _searchBar?.SetValueWithoutNotify(string.Empty);
            RebuildNow();
        }

        private void UpdateHealthBanner(FavoritesStore store)
        {
            _bannerHost.Clear();

            var history = PrefabHistoryStore.Shared;
            bool showHistoryWarning = _activeTab == 1 && history.Health.HasWarning;
            var activeHealth = showHistoryWarning ? history.Health : store.Health;
            if (!activeHealth.HasWarning)
            {
                _bannerHost.style.display = DisplayStyle.None;
                return;
            }

            string bannerTitle = showHistoryWarning ? "Prefab 历史存储保护" : "本地收藏存储保护";
            bool canReset = activeHealth.CanReset;
            string actionLabel = canReset
                ? "备份并重置"
                : !activeHealth.CanWrite ? "重新加载" : null;
            Action onAction = null;
            if (canReset)
            {
                onAction = () =>
                {
                    if (EditorUtility.DisplayDialog("备份并重置", "原文件将被备份留存，并重建空白本地文件。是否继续？", "确认", "取消"))
                    {
                        bool resetOk = showHistoryWarning
                            ? history.ResetCorruptedStorage()
                            : store.ResetCorruptedStorage();
                        if (resetOk)
                        {
                            ShowToast("已备份原文件并重置存储");
                        }
                        else
                        {
                            UpdateHealthBanner(store);
                            var currentWarning = showHistoryWarning ? history.Health.WarningMessage : store.Health.WarningMessage;
                            ShowToast(string.IsNullOrEmpty(currentWarning)
                                ? "重置失败，原文件保持未修改"
                                : "重置未执行：" + currentWarning);
                        }
                    }
                };
            }
            else if (!activeHealth.CanWrite)
            {
                onAction = () =>
                {
                    if (showHistoryWarning)
                    {
                        history.Reload();
                        ShowToast(history.Health.CanWrite
                            ? "已重新读取最近 Prefab 历史文件"
                            : (string.IsNullOrEmpty(history.Health.WarningMessage) ? "仍无法写入历史文件" : history.Health.WarningMessage));
                    }
                    else
                    {
                        store.Reload();
                        ShowToast(store.Health.CanWrite
                            ? "已重新读取收藏文件"
                            : (string.IsNullOrEmpty(store.Health.WarningMessage) ? "仍无法写入收藏文件" : store.Health.WarningMessage));
                    }
                };
            }

            var banner = new ZeNoticeBanner(
                bannerTitle,
                activeHealth.WarningMessage,
                ZeTone.Warning,
                actionLabel: actionLabel,
                onAction: onAction);
            _bannerHost.Add(banner);
            _bannerHost.style.display = DisplayStyle.Flex;
        }

        private void RebuildFavoritesTab(
            FavoritesStore store,
            out int matchedCount,
            out int totalCount)
        {
            matchedCount = 0;
            totalCount = store.Entries.Count;

            if (store.Entries.Count == 0 && store.Groups.Count == 0)
            {
                _scroll.Add(new ZeEmptyState(
                    "把常用 Prefab 和配置表拖到这里",
                    "支持跨目录分组、同一资产归属多组、中文别名、原位拖入 Scene / Inspector，且数据独立保存在 UserSettings 中。",
                    ZeIconType.Layers,
                    actionLabel: "新建第一个分组",
                    onAction: PromptCreateGroup));
                return;
            }

            bool isFiltering = !string.IsNullOrWhiteSpace(_query) || _kindFilter.HasValue;
            var matchedUnique = new HashSet<string>(StringComparer.Ordinal);

            // 1. Ungrouped entries
            var ungrouped = FilterAndSortEntries(store, store.GetEntriesInGroup(null), matchedUnique);
            if (ungrouped.Count > 0)
            {
                var label = new Label($"未分组 ({ungrouped.Count})") { enableRichText = false };
                label.AddToClassList("ze-fav-section-label");
                _scroll.Add(label);

                foreach (var item in ungrouped)
                    _scroll.Add(BuildFavoriteRow(store, null, item.Entry, item.Resolved));
            }

            // 2. Named collapsible groups (use one consistent snapshot across the loop).
            var groups = store.Groups;
            for (int gIdx = 0; gIdx < groups.Count; gIdx++)
            {
                var group = groups[gIdx];
                var entries = FilterAndSortEntries(store, store.GetEntriesInGroup(group.id), matchedUnique);
                if (isFiltering && entries.Count == 0)
                    continue;

                _scroll.Add(BuildGroupCard(store, group, gIdx, entries, isFiltering));
            }

            matchedCount = matchedUnique.Count;

            if (isFiltering && matchedCount == 0)
            {
                _scroll.Add(new ZeEmptyState(
                    "没有匹配的收藏项",
                    "请检查搜索关键词或类型筛选条件。",
                    ZeIconType.Search,
                    actionLabel: "清除筛选",
                    onAction: ClearFiltersAndRebuild));
            }
        }

        private List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)> FilterAndSortEntries(
            FavoritesStore store,
            IReadOnlyList<FavoriteEntry> entries,
            HashSet<string> matchedUnique)
        {
            var list = new List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)>();
            foreach (var entry in entries)
            {
                var resolved = AssetIdentityUtility.Resolve(entry);
                var groupNames = store.GetGroupNamesForEntry(entry);
                if (!AssetIdentityUtility.MatchesQuery(entry, resolved, _query, _kindFilter, groupNames))
                    continue;

                matchedUnique.Add(entry.id);
                list.Add((entry, resolved));
            }

            switch (_sortMode)
            {
                case FavoriteSortMode.Name:
                    list.Sort((a, b) => string.Compare(a.Resolved.DisplayName, b.Resolved.DisplayName, StringComparison.OrdinalIgnoreCase));
                    break;
                case FavoriteSortMode.Type:
                    list.Sort((a, b) =>
                    {
                        int cmp = a.Resolved.Kind.CompareTo(b.Resolved.Kind);
                        return cmp != 0 ? cmp : string.Compare(a.Resolved.DisplayName, b.Resolved.DisplayName, StringComparison.OrdinalIgnoreCase);
                    });
                    break;
                case FavoriteSortMode.DateAdded:
                    list.Sort((a, b) => b.Entry.addedUtcTicks.CompareTo(a.Entry.addedUtcTicks));
                    break;
            }

            return list;
        }

        private VisualElement BuildGroupCard(
            FavoritesStore store,
            FavoriteGroup group,
            int groupIndex,
            List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)> entries,
            bool forceExpanded)
        {
            bool isCollapsed = group.collapsed && !forceExpanded;

            var card = new VisualElement();
            card.AddToClassList("ze-fav-group");
            card.AddToClassList(FavoritesUiResources.GetGroupColorClass(group.color));
            if (isCollapsed) card.AddToClassList("ze-fav-group--collapsed");

            var header = new VisualElement();
            header.AddToClassList("ze-fav-group__header");

            var chevron = new ZeIcon(isCollapsed ? ZeIconType.ChevronRight : ZeIconType.ChevronDown, 12f);
            chevron.AddToClassList("ze-fav-group__chevron");
            header.Add(chevron);

            var title = new Label(group.name) { enableRichText = false };
            title.AddToClassList("ze-fav-group__title");
            header.Add(title);

            var count = new Label(entries.Count.ToString()) { enableRichText = false };
            count.AddToClassList("ze-fav-group__count");
            header.Add(count);

            var actions = new VisualElement();
            actions.AddToClassList("ze-fav-group__actions");

            string capturedGroupId = group.id;
            var addHere = new Button(() =>
            {
                var currentGroup = store.GetGroup(capturedGroupId);
                if (currentGroup == null)
                {
                    ShowToast("目标分组已不存在，已刷新列表");
                    ScheduleRebuild();
                    return;
                }

                var targets = Selection.objects;
                if (targets == null || targets.Length == 0)
                {
                    ShowToast("请先在 Project 中选中要加入该组的资产");
                    return;
                }
                var result = store.AddObjects(targets, currentGroup.id);
                ShowBatchAddToast(store, result, currentGroup.name);
            })
            {
                text = "+",
                tooltip = $"将当前选中的资产加入「{group.name}」",
                enableRichText = false
            };
            addHere.AddToClassList("ze-fav-group__action-btn");
            actions.Add(addHere);

            var menuBtn = new Button(() => ShowGroupContextMenu(store, group, groupIndex))
            {
                text = "⋯",
                tooltip = "分组操作",
                enableRichText = false
            };
            menuBtn.AddToClassList("ze-fav-group__action-btn");
            actions.Add(menuBtn);

            header.Add(actions);

            header.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (IsInsideButton(evt.target as VisualElement)) return;
                if (evt.button == 0)
                {
                    if (evt.clickCount == 2)
                    {
                        PromptEditGroup(store, group);
                    }
                    else if (!forceExpanded)
                    {
                        store.SetGroupCollapsed(group.id, !group.collapsed);
                    }
                    evt.StopPropagation();
                }
                else if (evt.button == 1)
                {
                    ShowGroupContextMenu(store, group, groupIndex);
                    evt.StopPropagation();
                }
            });

            RegisterGroupDropZone(card, group.id);
            card.Add(header);

            if (!isCollapsed)
            {
                var body = new VisualElement();
                body.AddToClassList("ze-fav-group__body");
                if (entries.Count == 0)
                {
                    var empty = new Label("将 Project 中的 Prefab、配置或目录拖到此处") { enableRichText = false };
                    empty.AddToClassList("ze-fav-group__empty");
                    body.Add(empty);
                }
                else
                {
                    foreach (var item in entries)
                        body.Add(BuildFavoriteRow(store, group.id, item.Entry, item.Resolved));
                }
                card.Add(body);
            }

            return card;
        }

        private VisualElement BuildFavoriteRow(
            FavoritesStore store,
            string groupId,
            FavoriteEntry entry,
            ResolvedFavoriteAsset resolved)
        {
            string rowKey = (groupId ?? string.Empty) + "|" + entry.id;
            bool isCozy = _density == FavoriteDensity.Cozy;

            var row = new VisualElement();
            row.AddToClassList("ze-fav-row");
            if (isCozy) row.AddToClassList("ze-fav-row--cozy");
            if (!resolved.IsAvailable) row.AddToClassList("ze-fav-row--missing");
            if (resolved.HasAlias) row.AddToClassList("ze-fav-row--aliased");
            if (_selectedKey == rowKey)
            {
                row.AddToClassList("ze-fav-row--selected");
                _selectedRowElement = row;
            }
            row.AddToClassList(FavoritesUiResources.GetRowAccentClass(entry.color));
            row.tooltip = BuildEntryTooltip(store, entry, resolved);

            var thumb = new Image
            {
                image = FavoritesUiResources.GetThumbnail(resolved.Asset, resolved.CurrentPath, isCozy, out bool previewPending),
                scaleMode = ScaleMode.ScaleToFit
            };
            if (previewPending && resolved.IsAvailable)
                _pendingThumbs.Add((thumb, resolved.Asset, resolved.CurrentPath));
            thumb.AddToClassList("ze-fav-row__thumb");
            row.Add(thumb);

            var copy = new VisualElement();
            copy.AddToClassList("ze-fav-row__copy");

            var titleLine = new VisualElement();
            titleLine.AddToClassList("ze-fav-row__title-line");
            var titleLabel = new Label(resolved.DisplayName) { enableRichText = false };
            titleLabel.AddToClassList("ze-fav-row__title");
            titleLine.Add(titleLabel);

            if (resolved.HasAlias)
            {
                var origin = new Label(resolved.OriginalName) { enableRichText = false };
                origin.AddToClassList("ze-fav-row__origin");
                titleLine.Add(origin);
            }
            copy.Add(titleLine);

            if (isCozy || !resolved.IsAvailable || !string.IsNullOrEmpty(entry.note))
            {
                string subText;
                if (!resolved.IsAvailable)
                {
                    subText = resolved.Status == FavoriteItemStatus.SubAssetMissing
                        ? $"子资产缺失 · {resolved.CurrentPath}"
                        : $"暂不可用 · {entry.lastKnownPath}";
                }
                else if (!string.IsNullOrEmpty(entry.note))
                {
                    subText = entry.note;
                }
                else
                {
                    subText = resolved.CurrentPath;
                }

                var sub = new Label(subText) { enableRichText = false };
                sub.AddToClassList("ze-fav-row__sub");
                if (!resolved.IsAvailable) sub.AddToClassList("ze-fav-row__sub--missing");
                copy.Add(sub);
            }

            row.Add(copy);

            var meta = new VisualElement();
            meta.AddToClassList("ze-fav-row__meta");

            bool isDataAsset = resolved.IsAvailable && DataToolkitBridge.CanOpenInDataToolkit(resolved.Asset);
            string kindText = !resolved.IsAvailable
                ? "缺失"
                : isDataAsset ? "数据表" : AssetIdentityUtility.GetKindDisplayLabel(resolved.Kind);
            var kindPill = new Label(kindText) { enableRichText = false };
            kindPill.AddToClassList("ze-fav-row__kind");
            if (!resolved.IsAvailable) kindPill.AddToClassList("ze-fav-row__kind--missing");
            else if (isDataAsset) kindPill.AddToClassList("ze-fav-row__kind--data");
            else if (resolved.Kind == FavoriteAssetKind.Prefab) kindPill.AddToClassList("ze-fav-row__kind--prefab");
            else if (resolved.Kind == FavoriteAssetKind.Scene) kindPill.AddToClassList("ze-fav-row__kind--scene");
            meta.Add(kindPill);

            if (resolved.IsAvailable)
            {
                var pingBtn = new Button(() => AssetIdentityUtility.PingAsset(resolved))
                {
                    text = "定位",
                    tooltip = "在 Project 窗口高亮定位（不改变当前 Inspector 选择）",
                    enableRichText = false
                };
                pingBtn.AddToClassList("ze-fav-row__quick-btn");
                meta.Add(pingBtn);
            }

            row.Add(meta);

            var dragManipulator = new FavoritesDragManipulator(() =>
                (resolved.IsAvailable ? resolved.Asset : null,
                 resolved.IsAvailable ? resolved.CurrentPath : null,
                 resolved.DisplayName,
                 entry.id,
                 groupId));
            row.AddManipulator(dragManipulator);

            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0 && !IsInsideButton(evt.target as VisualElement))
                    SelectRow(rowKey, row);
            });

            row.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (IsInsideButton(evt.target as VisualElement)) return;
                if (evt.button == 1)
                {
                    ShowEntryContextMenu(store, groupId, entry, resolved);
                    evt.StopPropagation();
                }
            });

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0 || IsInsideButton(evt.target as VisualElement)) return;
                if (dragManipulator.ConsumeDragOccurred()) return;

                SelectRow(rowKey, row);
                if (evt.clickCount == 2)
                {
                    if (resolved.IsAvailable)
                        ExecutePrimaryActionWithFeedback(resolved);
                    else
                        StartRebindPicker(entry);
                }
                else if (evt.clickCount == 1 && resolved.IsAvailable)
                {
                    AssetIdentityUtility.PingAsset(resolved);
                }
            });

            return row;
        }

        private void SelectRow(string rowKey, VisualElement row)
        {
            _selectedKey = rowKey;
            if (_selectedRowElement != row)
            {
                _selectedRowElement?.RemoveFromClassList("ze-fav-row--selected");
                _selectedRowElement = row;
                _selectedRowElement?.AddToClassList("ze-fav-row--selected");
            }
        }

        private void RebuildHistoryTab(
            FavoritesStore store,
            out int matchedCount,
            out int totalCount)
        {
            var history = PrefabHistoryStore.Shared.Entries;
            totalCount = history.Count;
            matchedCount = 0;

            if (history.Count == 0)
            {
                _scroll.Add(new ZeEmptyState(
                    "暂无最近打开的 Prefab",
                    "在 Project 中双击任意 Prefab 进入 Prefab 编辑模式后，此处会自动按时间倒序记录。",
                    ZeIconType.Sparkles));
                return;
            }

            var header = new Label($"最近编辑的 Prefab（共 {history.Count} 项，按最近访问排序）") { enableRichText = false };
            header.AddToClassList("ze-fav-section-label");
            _scroll.Add(header);

            bool isCozy = _density == FavoriteDensity.Cozy;

            foreach (var hist in history)
            {
                var tempEntry = new FavoriteEntry
                {
                    guid = hist.guid,
                    lastKnownPath = hist.lastKnownPath,
                    lastKnownName = hist.lastKnownName,
                    assetTypeName = "GameObject",
                    kind = FavoriteAssetKind.Prefab
                };
                var resolved = AssetIdentityUtility.Resolve(tempEntry);
                // Ignore the hidden Favorites kind-filter chips on the Prefab History tab.
                if (!AssetIdentityUtility.MatchesQuery(tempEntry, resolved, _query, null))
                    continue;

                matchedCount++;

                var row = new VisualElement();
                row.AddToClassList("ze-fav-row");
                if (isCozy) row.AddToClassList("ze-fav-row--cozy");
                if (!resolved.IsAvailable) row.AddToClassList("ze-fav-row--missing");
                row.tooltip = resolved.IsAvailable ? resolved.CurrentPath : $"暂不可用：{hist.lastKnownPath}";

                var thumb = new Image
                {
                    image = FavoritesUiResources.GetThumbnail(resolved.Asset, resolved.CurrentPath, isCozy, out bool pending),
                    scaleMode = ScaleMode.ScaleToFit
                };
                if (pending && resolved.IsAvailable)
                    _pendingThumbs.Add((thumb, resolved.Asset, resolved.CurrentPath));
                thumb.AddToClassList("ze-fav-row__thumb");
                row.Add(thumb);

                var copy = new VisualElement();
                copy.AddToClassList("ze-fav-row__copy");
                var nameLabel = new Label(resolved.OriginalName) { enableRichText = false };
                nameLabel.AddToClassList("ze-fav-row__title");
                copy.Add(nameLabel);

                if (isCozy || !resolved.IsAvailable)
                {
                    var sub = new Label(resolved.IsAvailable ? resolved.CurrentPath : $"暂不可用 · {hist.lastKnownPath}") { enableRichText = false };
                    sub.AddToClassList("ze-fav-row__sub");
                    if (!resolved.IsAvailable) sub.AddToClassList("ze-fav-row__sub--missing");
                    copy.Add(sub);
                }
                row.Add(copy);

                var meta = new VisualElement();
                meta.AddToClassList("ze-fav-row__meta");

                var timeLabel = new Label(AssetIdentityUtility.FormatRelativeTime(hist.lastOpenedUtcTicks)) { enableRichText = false };
                timeLabel.AddToClassList("ze-fav-row__time");
                meta.Add(timeLabel);

                string capturedGuid = hist.guid;
                bool isFav = store.FindMainEntryByGuid(capturedGuid) != null;
                var starBtn = new Button(() =>
                {
                    var currentFav = store.FindMainEntryByGuid(capturedGuid);
                    if (currentFav == null && resolved.IsAvailable)
                    {
                        if (store.AddObject(resolved.Asset) != null)
                            ShowToast($"已收藏：{resolved.OriginalName}");
                        else if (store.Health.HasWarning)
                            ShowToast(store.Health.WarningMessage);
                    }
                    else if (currentFav != null)
                    {
                        if (store.RemoveEntry(currentFav.id))
                            ShowToast($"已取消收藏：{resolved.OriginalName}");
                        else if (store.Health.HasWarning)
                            ShowToast(store.Health.WarningMessage);
                    }
                })
                {
                    text = isFav ? "★" : "☆",
                    tooltip = isFav ? "已在收藏夹中（点击移除）" : "一键加入收藏夹",
                    enableRichText = false
                };
                starBtn.AddToClassList("ze-fav-row__star");
                if (isFav) starBtn.AddToClassList("ze-fav-row__star--active");
                meta.Add(starBtn);

                row.Add(meta);

                FavoritesDragManipulator dragManipulator = null;
                if (resolved.IsAvailable)
                {
                    dragManipulator = new FavoritesDragManipulator(() =>
                        (resolved.Asset, resolved.CurrentPath, resolved.OriginalName, null, null));
                    row.AddManipulator(dragManipulator);
                }

                row.RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.button != 0 || IsInsideButton(evt.target as VisualElement)) return;
                    if (!resolved.IsAvailable) return;
                    if (dragManipulator != null && dragManipulator.ConsumeDragOccurred()) return;

                    if (evt.clickCount == 2)
                        AssetIdentityUtility.ExecutePrimaryAction(resolved);
                    else if (evt.clickCount == 1)
                        AssetIdentityUtility.PingAsset(resolved);
                });

                _scroll.Add(row);
            }

            if (!string.IsNullOrWhiteSpace(_query) && matchedCount == 0)
            {
                _scroll.Add(new ZeEmptyState(
                    "没有匹配的最近 Prefab",
                    "请检查搜索关键词。",
                    ZeIconType.Search,
                    actionLabel: "清除搜索",
                    onAction: ClearFiltersAndRebuild));
            }
        }

        private void ShowGroupContextMenu(FavoritesStore store, FavoriteGroup group, int groupIndex)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("重命名 / 换色…"), false, () => PromptEditGroup(store, group));
            menu.AddItem(new GUIContent("导出分组 JSON…"), false, () => ExportGroupToFile(group));
            menu.AddSeparator(string.Empty);

            if (groupIndex > 0)
                menu.AddItem(new GUIContent("上移分组"), false, () => store.MoveGroup(group.id, groupIndex - 1));
            else
                menu.AddDisabledItem(new GUIContent("上移分组"));

            if (groupIndex < store.Groups.Count - 1)
                menu.AddItem(new GUIContent("下移分组"), false, () => store.MoveGroup(group.id, groupIndex + 1));
            else
                menu.AddDisabledItem(new GUIContent("下移分组"));

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("删除分组（保留组内资产）"), false, () =>
            {
                if (EditorUtility.DisplayDialog("删除分组", $"删除分组「{group.name}」？组内资产将移至未分组或保留在其他分组中。", "删除", "取消"))
                {
                    if (store.DeleteGroup(group.id, deleteExclusiveEntries: false))
                        ShowToast($"已删除分组「{group.name}」");
                    else
                        ShowToast(string.IsNullOrEmpty(store.Health.WarningMessage) ? "删除分组失败" : store.Health.WarningMessage);
                }
            });
            menu.ShowAsContext();
        }

        private void PromptEditGroup(FavoritesStore store, FavoriteGroup group)
        {
            string capturedGroupId = group.id;
            string originalName = group.name;
            var originalColor = group.color;
            FavoritesPromptWindow.OpenGroupEditor("编辑分组", originalName, originalColor, (newName, newColor) =>
            {
                if (string.IsNullOrWhiteSpace(newName)) return;
                string trimmed = newName.Trim();
                if (trimmed == originalName && newColor == originalColor) return;

                if (!store.TryPatchGroup(capturedGroupId, originalName, originalColor, trimmed, newColor))
                {
                    ShowToast(string.IsNullOrEmpty(store.Health.WarningMessage)
                        ? "分组已被其他操作更新或保存失败，请重试"
                        : store.Health.WarningMessage);
                }
            });
        }

        private void ExecutePrimaryActionWithFeedback(ResolvedFavoriteAsset resolved)
        {
            if (resolved.IsAvailable && DataToolkitBridge.CanOpenInDataToolkit(resolved.Asset))
            {
                if (DataToolkitBridge.TryOpenInDataToolkit(resolved.Asset))
                    return;
                Selection.activeObject = resolved.Asset;
                AssetIdentityUtility.PingAsset(resolved);
                ShowToast("无法在 Data Manager 中打开，已在 Inspector 中选中");
                return;
            }

            AssetIdentityUtility.ExecutePrimaryAction(resolved);
        }

        private void ShowEntryContextMenu(FavoritesStore store, string currentGroupId, FavoriteEntry entry, ResolvedFavoriteAsset resolved)
        {
            var menu = new GenericMenu();
            if (resolved.IsAvailable)
            {
                if (DataToolkitBridge.CanOpenInDataToolkit(resolved.Asset))
                {
                    menu.AddItem(new GUIContent("在 Data Manager 中打开"), false, () =>
                    {
                        if (!DataToolkitBridge.TryOpenInDataToolkit(resolved.Asset))
                            ShowToast("无法在 Data Manager 中打开该资产，请改用 Inspector 查看");
                    });
                }
                else
                {
                    menu.AddItem(new GUIContent(AssetIdentityUtility.GetPrimaryActionLabel(resolved)), false,
                        () => AssetIdentityUtility.ExecutePrimaryAction(resolved));
                }

                menu.AddItem(new GUIContent("在 Project 窗口定位 (Ping)"), false,
                    () => AssetIdentityUtility.PingAsset(resolved));
                menu.AddItem(new GUIContent("选中并打开 Inspector"), false, () =>
                {
                    Selection.activeObject = resolved.Asset;
                    EditorGUIUtility.PingObject(resolved.Asset);
                });
                menu.AddItem(new GUIContent("复制资产路径"), false, () =>
                {
                    EditorGUIUtility.systemCopyBuffer = resolved.CurrentPath;
                    ShowToast("已复制路径");
                });
            }
            else
            {
                menu.AddItem(new GUIContent("重新绑定缺失资产…"), false, () => StartRebindPicker(entry));
                if (!string.IsNullOrEmpty(entry.lastKnownPath))
                {
                    menu.AddItem(new GUIContent("复制最后已知路径"), false, () =>
                    {
                        EditorGUIUtility.systemCopyBuffer = entry.lastKnownPath;
                        ShowToast("已复制原路径");
                    });
                }
            }

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("设置个人别名 / 备注 / 色标…"), false, () =>
            {
                string capturedEntryId = entry.id;
                string originalAlias = entry.alias ?? string.Empty;
                string originalNote = entry.note ?? string.Empty;
                var originalColor = entry.color;
                FavoritesPromptWindow.OpenAliasEditor(resolved.OriginalName, originalAlias, originalNote, originalColor, (alias, note, color) =>
                {
                    string normalizedAlias = alias?.Trim() ?? string.Empty;
                    string normalizedNote = note ?? string.Empty;
                    if (normalizedAlias == originalAlias && normalizedNote == originalNote && color == originalColor)
                        return;

                    if (!store.TryPatchEntryMetadata(capturedEntryId, originalAlias, originalNote, originalColor, normalizedAlias, normalizedNote, color))
                    {
                        ShowToast(string.IsNullOrEmpty(store.Health.WarningMessage)
                            ? "收藏信息已被其他操作更新或保存失败，请重试"
                            : store.Health.WarningMessage);
                    }
                });
            });

            if (store.Groups.Count > 0)
            {
                foreach (var g in store.Groups)
                {
                    string gid = g.id;
                    bool member = entry.groupIds != null && entry.groupIds.Contains(gid);
                    menu.AddItem(new GUIContent($"所属分组/{g.name}"), member, () =>
                    {
                        if (member) store.RemoveEntryFromGroup(entry.id, gid);
                        else store.AddEntryToGroup(entry.id, gid);
                    });
                }
            }

            menu.AddSeparator(string.Empty);
            if (!string.IsNullOrEmpty(currentGroupId))
            {
                menu.AddItem(new GUIContent("从本组移出"), false, () => store.RemoveEntryFromGroup(entry.id, currentGroupId));
            }
            menu.AddItem(new GUIContent("永久移出收藏"), false, () => store.RemoveEntry(entry.id));

            menu.ShowAsContext();
        }

        private void StartRebindPicker(FavoriteEntry entry)
        {
            _pendingRebindEntryId = entry.id;
            EditorGUIUtility.ShowObjectPicker<UnityEngine.Object>(null, false, string.Empty, RebindPickerControlId);
        }

        private void RegisterRootDropZone(VisualElement target)
        {
            target.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (!CanAcceptDrag()) return;
                DragAndDrop.visualMode = IsInternalEntryDrag() ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Copy;
                target.AddToClassList("ze-fav-scroll--drag-over");
            });

            target.RegisterCallback<DragPerformEvent>(evt =>
            {
                target.RemoveFromClassList("ze-fav-scroll--drag-over");
                if (!CanAcceptDrag()) return;
                DragAndDrop.AcceptDrag();
                ApplyDrop(targetGroupId: null);
            });

            target.RegisterCallback<DragLeaveEvent>(_ => target.RemoveFromClassList("ze-fav-scroll--drag-over"));
            target.RegisterCallback<DragExitedEvent>(_ => target.RemoveFromClassList("ze-fav-scroll--drag-over"));
        }

        private void RegisterGroupDropZone(VisualElement groupCard, string groupId)
        {
            groupCard.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (!CanAcceptDrag()) return;
                DragAndDrop.visualMode = IsInternalEntryDrag() ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Copy;
                groupCard.AddToClassList("ze-fav-group--drag-over");
                evt.StopPropagation();
            });

            groupCard.RegisterCallback<DragPerformEvent>(evt =>
            {
                groupCard.RemoveFromClassList("ze-fav-group--drag-over");
                if (!CanAcceptDrag()) return;
                DragAndDrop.AcceptDrag();
                ApplyDrop(groupId);
                evt.StopPropagation();
            });

            groupCard.RegisterCallback<DragLeaveEvent>(_ => groupCard.RemoveFromClassList("ze-fav-group--drag-over"));
            groupCard.RegisterCallback<DragExitedEvent>(_ => groupCard.RemoveFromClassList("ze-fav-group--drag-over"));
        }

        private bool IsInternalEntryDrag()
        {
            return DragAndDrop.GetGenericData(FavoritesDragManipulator.InternalEntryIdKey) is string id &&
                   !string.IsNullOrEmpty(id);
        }

        private static bool IsInsideButton(VisualElement element)
        {
            return element is Button || element?.GetFirstAncestorOfType<Button>() != null;
        }

        private bool CanAcceptDrag()
        {
            if (_activeTab != 0) return false;
            if (IsInternalEntryDrag()) return true;
            return TryExtractExternalDropPayload(out _, out _);
        }

        internal static bool TryExtractExternalDropPayload(
            UnityEngine.Object[] refs,
            string[] paths,
            out List<UnityEngine.Object> validObjects,
            out List<string> validPaths)
        {
            validObjects = null;
            validPaths = null;

            if (refs != null)
            {
                for (int i = 0; i < refs.Length; i++)
                {
                    var obj = refs[i];
                    if (AssetIdentityUtility.TryCaptureFromObject(obj, out _, out _, out _, out _, out _, out _))
                    {
                        validObjects ??= new List<UnityEngine.Object>();
                        validObjects.Add(obj);
                    }
                }
            }

            if (validObjects != null && validObjects.Count > 0)
                return true;

            if (paths != null)
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    string path = paths[i];
                    if (AssetIdentityUtility.TryCaptureFromPath(path, out _, out _, out _, out _, out _, out _))
                    {
                        validPaths ??= new List<string>();
                        validPaths.Add(path);
                    }
                }
            }

            return validPaths != null && validPaths.Count > 0;
        }

        private static bool TryExtractExternalDropPayload(
            out List<UnityEngine.Object> validObjects,
            out List<string> validPaths)
        {
            return TryExtractExternalDropPayload(
                DragAndDrop.objectReferences,
                DragAndDrop.paths,
                out validObjects,
                out validPaths);
        }

        private void ApplyDrop(string targetGroupId)
        {
            var store = FavoritesStore.Shared;
            if (IsInternalEntryDrag())
            {
                string entryId = DragAndDrop.GetGenericData(FavoritesDragManipulator.InternalEntryIdKey) as string;
                string fromGroupId = DragAndDrop.GetGenericData(FavoritesDragManipulator.InternalSourceGroupKey) as string;
                string fromGroupName = store.GetGroup(fromGroupId)?.name;
                DragAndDrop.SetGenericData(FavoritesDragManipulator.InternalEntryIdKey, null);
                DragAndDrop.SetGenericData(FavoritesDragManipulator.InternalSourceGroupKey, null);

                if (store.MoveEntryToGroup(entryId, fromGroupId, targetGroupId))
                {
                    var targetGroup = store.GetGroup(targetGroupId);
                    if (targetGroup != null)
                    {
                        ShowToast($"已移入「{targetGroup.name}」");
                    }
                    else
                    {
                        var moved = store.GetEntry(entryId);
                        var remainingGroups = store.GetGroupNamesForEntry(moved);
                        if (remainingGroups.Count == 0)
                            ShowToast("已移至未分组");
                        else if (!string.IsNullOrEmpty(fromGroupName))
                            ShowToast($"已从「{fromGroupName}」移出（仍保留于 {remainingGroups.Count} 个分组）");
                        else
                            ShowToast("已更新分组归属");
                    }
                }
                return;
            }

            if (!TryExtractExternalDropPayload(out var validObjects, out var validPaths))
            {
                ShowToast("拖入的内容不包含可收藏的项目资产");
                return;
            }

            var targetName = store.GetGroup(targetGroupId)?.name;
            var result = validObjects != null && validObjects.Count > 0
                ? store.AddObjects(validObjects, targetGroupId)
                : store.AddPaths(validPaths, targetGroupId);
            ShowBatchAddToast(store, result, targetName);
        }

        private void SchedulePreviewRetry(int generation)
        {
            if (generation != _previewGeneration || _pendingThumbs.Count == 0 ||
                _previewRetryCount >= MaxPreviewRetries || rootVisualElement == null)
                return;

            _previewRetryCount++;
            _previewRetrySchedule?.Pause();
            _previewRetrySchedule = rootVisualElement.schedule
                .Execute(() => RetryPendingPreviews(generation))
                .StartingIn(160);
        }

        private void RetryPendingPreviews(int generation)
        {
            if (generation != _previewGeneration || _pendingThumbs.Count == 0)
                return;

            bool isCozy = _density == FavoriteDensity.Cozy;
            for (int i = _pendingThumbs.Count - 1; i >= 0; i--)
            {
                var item = _pendingThumbs[i];
                if (item.Thumb == null || item.Thumb.panel == null || item.Asset == null)
                {
                    _pendingThumbs.RemoveAt(i);
                    continue;
                }

                var tex = FavoritesUiResources.GetThumbnail(item.Asset, item.Path, isCozy, out bool stillPending);
                if (tex != null)
                    item.Thumb.image = tex;

                if (!stillPending)
                    _pendingThumbs.RemoveAt(i);
            }

            if (_pendingThumbs.Count > 0)
                SchedulePreviewRetry(generation);
        }

        private void ShowToast(string message)
        {
            _toastText = message ?? string.Empty;
            _toastExpiresAt = EditorApplication.timeSinceStartup + 2.8;
            UpdateFooterStatus(FavoritesStore.Shared);
            _toastClearSchedule?.Pause();
            _toastClearSchedule = rootVisualElement?.schedule.Execute(() =>
            {
                _toastText = string.Empty;
                UpdateFooterStatus(FavoritesStore.Shared);
            }).StartingIn(2900);
        }

        private void UpdateFooterStatus(FavoritesStore store)
        {
            if (_footerStatus == null) return;
            if (!string.IsNullOrEmpty(_toastText) && EditorApplication.timeSinceStartup < _toastExpiresAt)
            {
                _footerStatus.text = _toastText;
                return;
            }

            if (_activeTab == 0)
            {
                _footerStatus.text = $"{store.Groups.Count} 个分组 · {store.Entries.Count} 项收藏 · 本地隔离";
            }
            else
            {
                var history = PrefabHistoryStore.Shared;
                _footerStatus.text = history.Health.CanWrite
                    ? $"{history.Entries.Count} 条 Prefab 记录 · 自动追踪"
                    : $"{history.Entries.Count} 条 Prefab 记录 · 只读保护";
            }
        }

        private static string BuildEntryTooltip(FavoritesStore store, FavoriteEntry entry, ResolvedFavoriteAsset resolved)
        {
            var lines = new List<string> { resolved.DisplayName };
            if (resolved.HasAlias) lines.Add($"原名：{resolved.OriginalName}");
            lines.Add(resolved.IsAvailable ? $"路径：{resolved.CurrentPath}" : $"原路径（当前不可用）：{entry.lastKnownPath}");
            if (!string.IsNullOrEmpty(entry.note)) lines.Add($"备注：{entry.note}");
            var groups = store.GetGroupNamesForEntry(entry);
            if (groups.Count > 0) lines.Add($"分组：{string.Join("、", groups)}");
            lines.Add("左键拖出可复用至 Scene / Hierarchy / Inspector；双击执行默认打开。");
            return string.Join("\n", lines);
        }
    }
}
