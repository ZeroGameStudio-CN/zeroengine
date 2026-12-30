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
    /// Instant hotkey quick-switcher popup (Alt+Shift+F).
    /// Supports keyboard navigation and drag-out without closing mid-drag.
    /// </summary>
    public sealed class FavoritesQuickPopup : EditorWindow
    {
        private readonly struct QuickRowItem
        {
            public readonly FavoriteEntry Entry;
            public readonly ResolvedFavoriteAsset Resolved;
            public readonly string Subtitle, BadgeText;
            public QuickRowItem(FavoriteEntry entry, ResolvedFavoriteAsset resolved, string subtitle, string badge)
            { Entry = entry; Resolved = resolved; Subtitle = subtitle; BadgeText = badge; }
        }

        private const double DragStartupGraceSeconds = 0.05;
        private const double MaxDragWatchSeconds = 30.0;

        private ZeSearchBar _searchBar;
        private ScrollView _list;
        private readonly List<QuickRowItem> _items = new();
        private readonly List<VisualElement> _rowElements = new();
        private string _query = string.Empty;
        private int _selectedIndex, _pendingMainThreadRebuild;
        private volatile bool _isEnabled;
        private bool _draggingOut, _pendingCloseAfterDrag, _watchingDrag;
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
            if (existing != null) { existing.Focus(); existing._searchBar?.FocusInput(); return; }

            var popup = CreateInstance<FavoritesQuickPopup>();
            popup.titleContent = new GUIContent("快捷收藏");
            var main = EditorGUIUtility.GetMainWindowPosition();
            popup.position = new Rect(main.x + (main.width - 440f) * 0.5f, main.y + Mathf.Min(140f, (main.height - 460f) * 0.28f), 440f, 460f);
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
            _draggingOut = _pendingCloseAfterDrag = false;
            _draggedAsset = null;
        }

        private void OnStoreChanged() { if (_isEnabled) Interlocked.Exchange(ref _pendingMainThreadRebuild, 1); }

        private void PumpMainThreadRebuild()
        {
            if (Volatile.Read(ref _pendingMainThreadRebuild) == 0) return;
            if (!_isEnabled || this == null) { Interlocked.Exchange(ref _pendingMainThreadRebuild, 0); return; }
            if (Interlocked.Exchange(ref _pendingMainThreadRebuild, 0) != 0) Rebuild();
        }

        internal void SimulateFocusForTest() => OnFocus();
        internal void SimulateLostFocusForTest() => OnLostFocus();
        internal void SimulateDisableForTest() => OnDisable();
        internal void RunDeferredCloseCheckForTest() => TryCloseIfUnfocused();
        internal void PollDragCompletionForTest(double nowOverride) => PollDragCompletionCore(nowOverride);

        private void OnFocus() => _pendingCloseAfterDrag = false;

        private void OnLostFocus()
        {
            if (!_isEnabled) return;
            if (_draggingOut) { _pendingCloseAfterDrag = true; return; }
            EditorApplication.delayCall -= TryCloseIfUnfocused;
            EditorApplication.delayCall += TryCloseIfUnfocused;
        }

        internal void BeginDragWatch(UnityEngine.Object asset)
        {
            if (!_isEnabled || asset == null) return;
            _draggingOut = true;
            _pendingCloseAfterDrag = false;
            _draggedAsset = asset;
            _dragStartedAt = EditorApplication.timeSinceStartup;
            if (_watchingDrag) return;
            _watchingDrag = true;
            EditorApplication.update += PollDragCompletion;
        }

        private void StopDragWatch()
        {
            if (!_watchingDrag) return;
            _watchingDrag = false;
            EditorApplication.update -= PollDragCompletion;
        }

        private void PollDragCompletion() => PollDragCompletionCore(EditorApplication.timeSinceStartup);

        private void PollDragCompletionCore(double now)
        {
            if (!_isEnabled || this == null || !_draggingOut) { StopDragWatch(); return; }
            double elapsed = now - _dragStartedAt;
            if (elapsed < DragStartupGraceSeconds) return;
            if (elapsed < MaxDragWatchSeconds && IsOwnedDragStillActive()) return;
            FinishDragSession();
        }

        private void FinishDragSession()
        {
            bool shouldClose = _pendingCloseAfterDrag && _isEnabled;
            _draggingOut = _pendingCloseAfterDrag = false;
            _draggedAsset = null;
            StopDragWatch();
            if (shouldClose) { EditorApplication.delayCall -= TryCloseIfUnfocused; EditorApplication.delayCall += TryCloseIfUnfocused; }
        }

        private void TryCloseIfUnfocused()
        {
            if (!_isEnabled || this == null || _draggingOut || hasFocus) return;
            if (CloseOverrideForTest != null) CloseOverrideForTest(); else Close();
        }

        private bool IsOwnedDragStillActive() =>
            _draggedAsset != null && DragAndDrop.objectReferences is { Length: 1 } refs && refs[0] == _draggedAsset;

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
            _searchBar.QueryChanged += q => { _query = q ?? string.Empty; _selectedIndex = 0; Rebuild(); };
            top.Add(_searchBar);
            shell.Add(top);

            _list = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            _list.AddToClassList("ze-fav-popup__list");
            shell.Add(_list);

            var footer = new VisualElement();
            footer.AddToClassList("ze-fav-popup__footer");
            var info = new Label("↑↓ 选择 · Enter 打开 · Ctrl+Enter 定位 · 拖拽复用 · Esc 关闭") { enableRichText = false };
            info.AddToClassList("ze-fav-footer__status");
            footer.Add(info);
            shell.Add(footer);

            root.Add(shell);
            root.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            shell.RegisterCallback<PointerDownEvent>(_ => { if (_draggingOut) FinishDragSession(); }, TrickleDown.TrickleDown);
            shell.RegisterCallback<PointerUpEvent>(_ => { if (_draggingOut && EditorApplication.timeSinceStartup - _dragStartedAt >= DragStartupGraceSeconds) FinishDragSession(); }, TrickleDown.TrickleDown);

            _searchBar.SetValueWithoutNotify(_query);
            Rebuild();
            root.schedule.Execute(() => _searchBar.FocusInput());
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape) { if (_draggingOut) FinishDragSession(); Close(); evt.StopPropagation(); return; }
            if (_items.Count == 0) return;
            if (evt.keyCode == KeyCode.DownArrow) { _selectedIndex = (_selectedIndex + 1) % _items.Count; SyncSelectionVisual(); evt.StopPropagation(); }
            else if (evt.keyCode == KeyCode.UpArrow) { _selectedIndex = (_selectedIndex - 1 + _items.Count) % _items.Count; SyncSelectionVisual(); evt.StopPropagation(); }
            else if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                var item = _items[Mathf.Clamp(_selectedIndex, 0, _items.Count - 1)];
                if (evt.ctrlKey || evt.commandKey) AssetIdentityUtility.PingAsset(item.Resolved);
                else { AssetIdentityUtility.ExecutePrimaryAction(item.Resolved); Close(); }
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
            var displayed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in store.Entries)
            {
                var resolved = FavoritesUiResources.ResolveCached(entry);
                var groups = store.GetGroupNamesForEntry(entry);
                if (!AssetIdentityUtility.MatchesQuery(entry, resolved, _query, null, groups)) continue;
                displayed.Add(entry.id);
                string tag = groups.Count > 0 ? string.Join(" · ", groups) : "未分组";
                string sub = resolved.IsAvailable ? $"{tag}  ·  {resolved.CurrentPath}" : $"暂不可用  ·  {entry.lastKnownPath}";
                _items.Add(new QuickRowItem(entry, resolved, sub, resolved.IsAvailable ? AssetIdentityUtility.GetKindDisplayLabel(resolved.Kind) : "缺失"));
            }

            foreach (var hist in PrefabHistoryStore.Shared.Entries)
            {
                if (string.IsNullOrEmpty(hist.guid)) continue;
                var existing = store.FindMainEntryByGuid(hist.guid);
                if (existing != null && displayed.Contains(existing.id)) continue;
                var temp = new FavoriteEntry { guid = hist.guid, lastKnownPath = hist.lastKnownPath, lastKnownName = hist.lastKnownName, assetTypeName = "GameObject", kind = FavoriteAssetKind.Prefab };
                var resolved = FavoritesUiResources.ResolveCached(temp);
                if (!AssetIdentityUtility.MatchesQuery(temp, resolved, _query, null, new[] { "最近 Prefab" })) continue;
                string rel = AssetIdentityUtility.FormatRelativeTime(hist.lastOpenedUtcTicks);
                _items.Add(new QuickRowItem(null, resolved, resolved.IsAvailable ? $"最近 Prefab · {rel}  ·  {resolved.CurrentPath}" : $"最近 Prefab · 暂不可用  ·  {hist.lastKnownPath}", "最近"));
            }

            _searchBar?.SetMatchCount(_items.Count, store.Entries.Count + PrefabHistoryStore.Shared.Entries.Count);
            if (_items.Count == 0) { _list.Add(new ZeEmptyState("无匹配收藏", "尝试调整关键词，或在常用收藏窗口添加分组资产。", ZeIconType.Search)); return; }

            _selectedIndex = Mathf.Clamp(_selectedIndex, 0, _items.Count - 1);
            for (int i = 0; i < _items.Count; i++)
            {
                int idx = i;
                var item = _items[i];
                bool isData = item.Resolved.IsAvailable && FavoritesUiResources.CanOpenInDataToolkitCached(item.Resolved.Asset);
                var row = FavoritesUiResources.CreateRowShell(item.Resolved, isCozy: true, item.Entry?.color ?? FavoriteColorTag.Slate, item.Subtitle, item.BadgeText, isData, out _, out _, out _);
                FavoritesDragManipulator drag = null;
                if (item.Resolved.IsAvailable)
                {
                    var dragAsset = item.Resolved.Asset;
                    drag = new FavoritesDragManipulator(() => (dragAsset, item.Resolved.CurrentPath, item.Resolved.DisplayName, null, null), onDragStarted: () => BeginDragWatch(dragAsset));
                    row.AddManipulator(drag);
                }
                row.RegisterCallback<PointerDownEvent>(evt => { if (evt.button == 0) { _selectedIndex = idx; SyncSelectionVisual(); } });
                row.RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.button != 0 || (drag != null && drag.ConsumeDragOccurred())) return;
                    _selectedIndex = idx;
                    SyncSelectionVisual();
                    if (evt.clickCount == 2) { AssetIdentityUtility.ExecutePrimaryAction(item.Resolved); Close(); }
                });
                _rowElements.Add(row);
                _list.Add(row);
            }
            SyncSelectionVisual();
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
