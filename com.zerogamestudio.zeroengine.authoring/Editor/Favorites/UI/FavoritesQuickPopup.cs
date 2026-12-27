using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Favorites.Editor
{
    /// <summary>
    /// Instant hotkey quick-switcher popup (Alt+Shift+F) inspired by vFavorites / Spotlight.
    /// Supports keyboard navigation (Up/Down/Enter/Ctrl+Enter/Esc) and native drag-out
    /// without closing mid-drag when losing focus to SceneView, Hierarchy or Inspector.
    /// </summary>
    public sealed class FavoritesQuickPopup : EditorWindow
    {
        private readonly struct QuickRowItem
        {
            public QuickRowItem(
                FavoriteEntry entry,
                ResolvedFavoriteAsset resolved,
                string subtitle,
                string badgeText,
                bool isHistory,
                string historyPath)
            {
                Entry = entry;
                Resolved = resolved;
                Subtitle = subtitle;
                BadgeText = badgeText;
                IsHistory = isHistory;
                HistoryPath = historyPath;
            }

            public FavoriteEntry Entry { get; }
            public ResolvedFavoriteAsset Resolved { get; }
            public string Subtitle { get; }
            public string BadgeText { get; }
            public bool IsHistory { get; }
            public string HistoryPath { get; }
        }

        private const double DragStartupGraceSeconds = 0.05;
        private const double MaxDragWatchSeconds = 30.0;

        private ZeSearchBar _searchBar;
        private ScrollView _list;
        private Label _footerInfo;
        private readonly List<QuickRowItem> _items = new();
        private readonly List<VisualElement> _rowElements = new();
        private string _query = string.Empty;
        private int _selectedIndex;
        private volatile bool _isEnabled;
        private int _pendingMainThreadRebuild;
        private bool _draggingOut;
        private bool _pendingCloseAfterDrag;
        private bool _watchingDrag;
        private double _dragStartedAt;
        private UnityEngine.Object _draggedAsset;

        internal bool IsWatchingDrag => _watchingDrag;
        internal bool IsDraggingOut => _draggingOut;
        internal bool HasPendingCloseAfterDrag => _pendingCloseAfterDrag;
        internal Action CloseOverrideForTest { get; set; }

        [Shortcut("ZeroEngine/Favorites/Quick Switcher", KeyCode.F, ShortcutModifiers.Alt | ShortcutModifiers.Shift)]
#if ZEROENGINE_FAVORITES_ZGS_MENU_ALIASES
        [MenuItem("ZGS/快捷收藏浮窗 _#&f", false, 241)]
#endif
        public static void Open()
        {
            var existing = Resources.FindObjectsOfTypeAll<FavoritesQuickPopup>().FirstOrDefault();
            if (existing != null)
            {
                existing.Focus();
                existing._searchBar?.FocusInput();
                return;
            }

            var popup = CreateInstance<FavoritesQuickPopup>();
            popup.titleContent = new GUIContent("快捷收藏");
            const float width = 440f;
            const float height = 460f;
            var main = EditorGUIUtility.GetMainWindowPosition();
            float x = main.x + (main.width - width) * 0.5f;
            float y = main.y + Mathf.Min(140f, (main.height - height) * 0.28f);
            popup.position = new Rect(x, y, width, height);
            popup.minSize = new Vector2(320f, 240f);
            popup.ShowUtility();
            popup.Focus();
        }

        private void OnEnable()
        {
            _isEnabled = true;
            FavoritesStore.Shared.Changed += OnStoreChanged;
            FavoritesStore.Shared.StateRefreshed += OnStoreChanged;
            PrefabHistoryStore.Shared.Changed += OnStoreChanged;
            PrefabHistoryStore.Shared.StateRefreshed += OnStoreChanged;
            EditorApplication.update -= PumpMainThreadRebuild;
            EditorApplication.update += PumpMainThreadRebuild;
        }

        private void OnDisable()
        {
            _isEnabled = false;
            Interlocked.Exchange(ref _pendingMainThreadRebuild, 0);
            EditorApplication.update -= PumpMainThreadRebuild;
            FavoritesStore.Shared.Changed -= OnStoreChanged;
            FavoritesStore.Shared.StateRefreshed -= OnStoreChanged;
            PrefabHistoryStore.Shared.Changed -= OnStoreChanged;
            PrefabHistoryStore.Shared.StateRefreshed -= OnStoreChanged;
            EditorApplication.delayCall -= TryCloseIfUnfocused;
            StopDragWatch();
            _draggingOut = false;
            _pendingCloseAfterDrag = false;
            _draggedAsset = null;
        }

        private void OnStoreChanged()
        {
            if (!_isEnabled)
                return;

            // Worker-thread safe: set atomic flag only; main-thread EditorApplication.update drains it.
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
                Rebuild();
        }

        internal void SimulateFocusForTest() => OnFocus();
        internal void SimulateLostFocusForTest() => OnLostFocus();
        internal void SimulateDisableForTest() => OnDisable();
        internal void RunDeferredCloseCheckForTest() => TryCloseIfUnfocused();
        internal void PollDragCompletionForTest(double nowOverride) => PollDragCompletionCore(nowOverride);

        private void OnFocus()
        {
            _pendingCloseAfterDrag = false;
        }

        private void OnLostFocus()
        {
            if (!_isEnabled)
                return;

            // Preserve the popup only for a drag session initiated by THIS popup,
            // then close once that drag finishes if focus never returned.
            if (_draggingOut)
            {
                _pendingCloseAfterDrag = true;
                return;
            }

            EditorApplication.delayCall -= TryCloseIfUnfocused;
            EditorApplication.delayCall += TryCloseIfUnfocused;
        }

        internal void BeginDragWatch(UnityEngine.Object asset)
        {
            if (!_isEnabled || asset == null)
                return;
            _draggingOut = true;
            _pendingCloseAfterDrag = false;
            _draggedAsset = asset;
            _dragStartedAt = EditorApplication.timeSinceStartup;
            StartDragWatch();
        }

        private void StartDragWatch()
        {
            if (_watchingDrag || !_isEnabled)
                return;
            _watchingDrag = true;
            EditorApplication.update += PollDragCompletion;
        }

        private void StopDragWatch()
        {
            if (!_watchingDrag)
                return;
            _watchingDrag = false;
            EditorApplication.update -= PollDragCompletion;
        }

        private void PollDragCompletion()
        {
            PollDragCompletionCore(EditorApplication.timeSinceStartup);
        }

        private void PollDragCompletionCore(double now)
        {
            if (!_isEnabled || this == null || !_draggingOut)
            {
                StopDragWatch();
                return;
            }

            double elapsed = now - _dragStartedAt;
            if (elapsed < DragStartupGraceSeconds)
                return;

            // Only keep watching while THIS popup's exact drag reference is still active,
            // and enforce a hard upper bound so update polling can never leak indefinitely.
            if (elapsed < MaxDragWatchSeconds && IsOwnedDragStillActive())
                return;

            FinishDragSession();
        }

        private void FinishDragSession()
        {
            bool shouldCheckClose = _pendingCloseAfterDrag && _isEnabled;
            _draggingOut = false;
            _pendingCloseAfterDrag = false;
            _draggedAsset = null;
            StopDragWatch();

            if (shouldCheckClose)
            {
                EditorApplication.delayCall -= TryCloseIfUnfocused;
                EditorApplication.delayCall += TryCloseIfUnfocused;
            }
        }

        private void TryCloseIfUnfocused()
        {
            if (!_isEnabled || this == null || _draggingOut || hasFocus)
                return;

            if (CloseOverrideForTest != null)
                CloseOverrideForTest();
            else
                Close();
        }

        private bool IsOwnedDragStillActive()
        {
            if (_draggedAsset == null)
                return false;
            var refs = DragAndDrop.objectReferences;
            return refs != null && refs.Length == 1 && refs[0] == _draggedAsset;
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            FavoritesUiResources.AttachStyles(root);

            var shell = new VisualElement();
            shell.AddToClassList("ze-fav-popup");

            var top = new VisualElement();
            top.AddToClassList("ze-fav-popup__top");
            _searchBar = new ZeSearchBar("搜索收藏、别名、分组或最近 Prefab…");
            _searchBar.QueryChanged += q =>
            {
                _query = q ?? string.Empty;
                _selectedIndex = 0;
                Rebuild();
            };
            top.Add(_searchBar);
            shell.Add(top);

            _list = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden
            };
            _list.AddToClassList("ze-fav-popup__list");
            shell.Add(_list);

            var footer = new VisualElement();
            footer.AddToClassList("ze-fav-popup__footer");
            _footerInfo = new Label("↑↓ 选择 · Enter 打开 · Ctrl+Enter 定位 · 拖拽复用 · Esc 关闭") { enableRichText = false };
            _footerInfo.AddToClassList("ze-fav-footer__status");
            footer.Add(_footerInfo);
            shell.Add(footer);

            root.Add(shell);
            root.UnregisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            root.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            shell.RegisterCallback<PointerDownEvent>(_ =>
            {
                if (_draggingOut)
                    FinishDragSession();
            }, TrickleDown.TrickleDown);
            shell.RegisterCallback<PointerUpEvent>(_ =>
            {
                if (_draggingOut && EditorApplication.timeSinceStartup - _dragStartedAt >= 0.05)
                    FinishDragSession();
            }, TrickleDown.TrickleDown);

            _searchBar.SetValueWithoutNotify(_query);
            Rebuild();
            root.schedule.Execute(() => _searchBar.FocusInput());
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
            {
                if (_draggingOut)
                    FinishDragSession();
                Close();
                evt.StopPropagation();
                return;
            }

            if (_items.Count == 0) return;

            if (evt.keyCode == KeyCode.DownArrow)
            {
                _selectedIndex = (_selectedIndex + 1) % _items.Count;
                SyncSelectionVisual();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.UpArrow)
            {
                _selectedIndex = (_selectedIndex - 1 + _items.Count) % _items.Count;
                SyncSelectionVisual();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                var item = _items[Mathf.Clamp(_selectedIndex, 0, _items.Count - 1)];
                if (evt.ctrlKey || evt.commandKey)
                {
                    AssetIdentityUtility.PingAsset(item.Resolved);
                }
                else
                {
                    AssetIdentityUtility.ExecutePrimaryAction(item.Resolved);
                    Close();
                }
                evt.StopPropagation();
            }
        }

        private void Rebuild()
        {
            if (_list == null) return;
            _list.Clear();
            _items.Clear();
            _rowElements.Clear();

            var store = FavoritesStore.Shared;
            var displayedEntryIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var entry in store.Entries)
            {
                var resolved = AssetIdentityUtility.Resolve(entry);
                var groupNames = store.GetGroupNamesForEntry(entry);
                if (!AssetIdentityUtility.MatchesQuery(entry, resolved, _query, null, groupNames))
                    continue;

                displayedEntryIds.Add(entry.id);

                string groupTag = groupNames.Count > 0 ? string.Join(" · ", groupNames) : "未分组";
                string sub = resolved.IsAvailable
                    ? $"{groupTag}  ·  {resolved.CurrentPath}"
                    : $"暂不可用  ·  {entry.lastKnownPath}";
                string badge = resolved.IsAvailable
                    ? AssetIdentityUtility.GetKindDisplayLabel(resolved.Kind)
                    : "缺失";
                _items.Add(new QuickRowItem(entry, resolved, sub, badge, isHistory: false, historyPath: null));
            }

            foreach (var hist in PrefabHistoryStore.Shared.Entries)
            {
                if (string.IsNullOrEmpty(hist.guid))
                    continue;

                var existingMain = store.FindMainEntryByGuid(hist.guid);
                if (existingMain != null && displayedEntryIds.Contains(existingMain.id))
                    continue;

                var tempEntry = new FavoriteEntry
                {
                    guid = hist.guid,
                    lastKnownPath = hist.lastKnownPath,
                    lastKnownName = hist.lastKnownName,
                    assetTypeName = "GameObject",
                    kind = FavoriteAssetKind.Prefab
                };
                var resolved = AssetIdentityUtility.Resolve(tempEntry);
                if (!AssetIdentityUtility.MatchesQuery(tempEntry, resolved, _query, null, new[] { "最近 Prefab" }))
                    continue;

                string rel = AssetIdentityUtility.FormatRelativeTime(hist.lastOpenedUtcTicks);
                string sub = resolved.IsAvailable
                    ? $"最近 Prefab · {rel}  ·  {resolved.CurrentPath}"
                    : $"最近 Prefab · 暂不可用  ·  {hist.lastKnownPath}";
                _items.Add(new QuickRowItem(null, resolved, sub, "最近", isHistory: true, historyPath: resolved.CurrentPath));
            }

            _searchBar?.SetMatchCount(_items.Count, store.Entries.Count + PrefabHistoryStore.Shared.Entries.Count);

            if (_items.Count == 0)
            {
                _list.Add(new ZeEmptyState("无匹配收藏", "尝试调整关键词，或在常用收藏窗口添加分组资产。", ZeIconType.Search));
                return;
            }

            _selectedIndex = Mathf.Clamp(_selectedIndex, 0, _items.Count - 1);

            for (int i = 0; i < _items.Count; i++)
            {
                int captured = i;
                var item = _items[i];
                var row = BuildQuickRow(item, captured);
                _rowElements.Add(row);
                _list.Add(row);
            }

            SyncSelectionVisual();
        }

        private VisualElement BuildQuickRow(QuickRowItem item, int index)
        {
            var row = new VisualElement();
            row.AddToClassList("ze-fav-row");
            row.AddToClassList("ze-fav-row--cozy");
            if (!item.Resolved.IsAvailable) row.AddToClassList("ze-fav-row--missing");
            if (item.Resolved.HasAlias) row.AddToClassList("ze-fav-row--aliased");
            if (item.Entry != null)
                row.AddToClassList(FavoritesUiResources.GetRowAccentClass(item.Entry.color));

            var thumb = new Image
            {
                image = FavoritesUiResources.GetThumbnail(item.Resolved.Asset, item.Resolved.CurrentPath, false, out _),
                scaleMode = ScaleMode.ScaleToFit
            };
            thumb.AddToClassList("ze-fav-row__thumb");
            row.Add(thumb);

            var copy = new VisualElement();
            copy.AddToClassList("ze-fav-row__copy");

            var titleLine = new VisualElement();
            titleLine.AddToClassList("ze-fav-row__title-line");
            var title = new Label(item.Resolved.DisplayName) { enableRichText = false };
            title.AddToClassList("ze-fav-row__title");
            titleLine.Add(title);

            if (item.Resolved.HasAlias)
            {
                var origin = new Label(item.Resolved.OriginalName) { enableRichText = false };
                origin.AddToClassList("ze-fav-row__origin");
                titleLine.Add(origin);
            }
            copy.Add(titleLine);

            var sub = new Label(item.Subtitle) { enableRichText = false };
            sub.AddToClassList("ze-fav-row__sub");
            if (!item.Resolved.IsAvailable) sub.AddToClassList("ze-fav-row__sub--missing");
            copy.Add(sub);
            row.Add(copy);

            var meta = new VisualElement();
            meta.AddToClassList("ze-fav-row__meta");
            var kind = new Label(item.BadgeText) { enableRichText = false };
            kind.AddToClassList("ze-fav-row__kind");
            if (!item.Resolved.IsAvailable) kind.AddToClassList("ze-fav-row__kind--missing");
            else if (item.Resolved.Kind == FavoriteAssetKind.Prefab) kind.AddToClassList("ze-fav-row__kind--prefab");
            else if (item.Resolved.Kind == FavoriteAssetKind.Scene) kind.AddToClassList("ze-fav-row__kind--scene");
            else if (DataToolkitBridge.CanOpenInDataToolkit(item.Resolved.Asset)) kind.AddToClassList("ze-fav-row__kind--data");
            meta.Add(kind);
            row.Add(meta);

            FavoritesDragManipulator dragManipulator = null;
            if (item.Resolved.IsAvailable)
            {
                var dragAsset = item.Resolved.Asset;
                dragManipulator = new FavoritesDragManipulator(
                    () => (dragAsset, item.Resolved.CurrentPath, item.Resolved.DisplayName, null, null),
                    onDragStarted: () => BeginDragWatch(dragAsset));
                row.AddManipulator(dragManipulator);
            }

            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                _selectedIndex = index;
                SyncSelectionVisual();
            });

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (dragManipulator != null && dragManipulator.ConsumeDragOccurred())
                    return;

                _selectedIndex = index;
                SyncSelectionVisual();
                if (evt.clickCount == 2)
                {
                    AssetIdentityUtility.ExecutePrimaryAction(item.Resolved);
                    Close();
                }
            });

            return row;
        }

        private void SyncSelectionVisual()
        {
            for (int i = 0; i < _rowElements.Count; i++)
                _rowElements[i].EnableInClassList("ze-fav-row--selected", i == _selectedIndex);

            if (_selectedIndex >= 0 && _selectedIndex < _rowElements.Count)
                _list.ScrollTo(_rowElements[_selectedIndex]);
        }
    }
}
