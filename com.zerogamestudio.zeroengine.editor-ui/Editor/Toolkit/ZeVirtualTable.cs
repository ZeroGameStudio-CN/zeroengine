using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>Declarative column definition for <see cref="ZeVirtualTable{T}"/>.</summary>
    public sealed class ZeTableColumn<T>
    {
        public string Key { get; }
        public string Title { get; }
        public float Width { get; }
        public float FlexGrow { get; }
        public bool RightAlign { get; }
        public bool Muted { get; }
        public Func<T, string> TextSelector { get; }
        public Comparison<T> Comparer { get; }
        public Func<VisualElement> MakeCell { get; }
        public Action<VisualElement, T> BindCell { get; }

        public ZeTableColumn(
            string key,
            string title,
            Func<T, string> textSelector,
            float width = 0f,
            float flexGrow = 1f,
            bool rightAlign = false,
            bool muted = false,
            Comparison<T> comparer = null,
            Func<VisualElement> makeCell = null,
            Action<VisualElement, T> bindCell = null)
        {
            Key = key ?? title ?? string.Empty;
            Title = title ?? string.Empty;
            TextSelector = textSelector ?? (_ => string.Empty);
            Width = width;
            FlexGrow = width > 0f ? 0f : (flexGrow <= 0f ? 1f : flexGrow);
            RightAlign = rightAlign;
            Muted = muted;
            Comparer = comparer;
            MakeCell = makeCell;
            BindCell = bindCell;
        }
    }

    /// <summary>
    /// High-performance virtualized multi-column table built on Unity's <see cref="ListView"/>.
    /// Supports deterministic column sorting, custom cell factories, zebra rows, selection, and empty states.
    /// </summary>
    public sealed class ZeVirtualTable<T> : VisualElement
    {
        private readonly List<ZeTableColumn<T>> _columns;
        private readonly List<T> _sourceItems = new();
        private readonly List<T> _viewItems = new();
        private readonly List<Button> _headerButtons = new();
        private readonly VisualElement _headerBar;
        private readonly ListView _listView;
        private readonly ZeEmptyState _emptyState;

        private int _sortColumnIndex = -1;
        private bool _sortDescending;

        public event Action<T> SelectionChanged;
        public event Action<T> ItemActivated;
        public event Action<string, bool> SortChanged;

        public IReadOnlyList<T> DisplayedItems => _viewItems;
        public int SortColumnIndex => _sortColumnIndex;
        public bool SortDescending => _sortDescending;
        public int SelectedIndex => _listView.selectedIndex;

        public ZeVirtualTable(
            IReadOnlyList<ZeTableColumn<T>> columns,
            float rowHeight = 28f,
            string emptyTitle = "暂无数据",
            string emptyMessage = "当前筛选条件下没有可显示的条目。")
        {
            if (columns == null || columns.Count == 0)
                throw new ArgumentException("At least one table column is required.", nameof(columns));

            _columns = new List<ZeTableColumn<T>>(columns);
            AddToClassList("ze-table");

            _headerBar = new VisualElement();
            _headerBar.AddToClassList("ze-table__header");
            BuildHeader();
            Add(_headerBar);

            _listView = new ListView
            {
                itemsSource = _viewItems,
                fixedItemHeight = rowHeight,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
                makeItem = MakeRow,
                bindItem = BindRow
            };
            _listView.AddToClassList("ze-table__list");
            _listView.selectionChanged += OnListSelectionChanged;
            _listView.itemsChosen += OnListItemsChosen;
            _listView.RegisterCallback<GeometryChangedEvent>(_ => SyncHeaderScrollbarGutter());
            Add(_listView);

            var innerScroll = _listView.Q<ScrollView>();
            if (innerScroll != null)
            {
                innerScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
                innerScroll.verticalScroller?.RegisterCallback<GeometryChangedEvent>(_ => SyncHeaderScrollbarGutter());
            }

            _emptyState = new ZeEmptyState(emptyTitle, emptyMessage, ZeIconType.Filter);
            _emptyState.style.borderTopWidth = 0;
            _emptyState.style.borderBottomWidth = 0;
            _emptyState.style.borderLeftWidth = 0;
            _emptyState.style.borderRightWidth = 0;
            _emptyState.style.borderTopLeftRadius = 0;
            _emptyState.style.borderTopRightRadius = 0;
            _emptyState.style.display = DisplayStyle.None;
            Add(_emptyState);
        }

        public void SetItems(IEnumerable<T> items)
        {
            _sourceItems.Clear();
            if (items != null) _sourceItems.AddRange(items);
            RebuildView();
        }

        public void SortBy(int columnIndex, bool descending = false, bool notify = true)
        {
            if (columnIndex < 0 || columnIndex >= _columns.Count) return;
            _sortColumnIndex = columnIndex;
            _sortDescending = descending;
            RebuildView();
            UpdateHeaderLabels();
            if (notify) SortChanged?.Invoke(_columns[columnIndex].Key, _sortDescending);
        }

        public void ClearSelection() => _listView.ClearSelection();

        private void BuildHeader()
        {
            _headerBar.Clear();
            _headerButtons.Clear();

            for (int i = 0; i < _columns.Count; i++)
            {
                int colIdx = i;
                var col = _columns[i];
                var btn = new Button(() => OnHeaderClicked(colIdx))
                {
                    text = col.Title,
                    enableRichText = false
                };
                btn.AddToClassList("ze-table__col-btn");
                ApplyColumnSizing(btn, col);
                if (col.RightAlign) btn.style.unityTextAlign = UnityEngine.TextAnchor.MiddleRight;
                _headerButtons.Add(btn);
                _headerBar.Add(btn);
            }
        }

        private void OnHeaderClicked(int colIdx)
        {
            var col = _columns[colIdx];
            if (col.Comparer == null && col.TextSelector == null) return;

            bool nextDesc = _sortColumnIndex == colIdx ? !_sortDescending : false;
            SortBy(colIdx, nextDesc, notify: true);
        }

        private void UpdateHeaderLabels()
        {
            for (int i = 0; i < _columns.Count; i++)
            {
                bool active = i == _sortColumnIndex;
                string suffix = active ? (_sortDescending ? " ▼" : " ▲") : string.Empty;
                _headerButtons[i].text = _columns[i].Title + suffix;
                _headerButtons[i].EnableInClassList("ze-table__col-btn--sorted", active);
            }
        }

        private void RebuildView()
        {
            _viewItems.Clear();
            _viewItems.AddRange(_sourceItems);

            if (_sortColumnIndex >= 0 && _sortColumnIndex < _columns.Count)
            {
                var col = _columns[_sortColumnIndex];
                _viewItems.Sort((a, b) =>
                {
                    int cmp = col.Comparer != null
                        ? col.Comparer(a, b)
                        : StringComparer.OrdinalIgnoreCase.Compare(col.TextSelector(a), col.TextSelector(b));
                    return _sortDescending ? -cmp : cmp;
                });
            }

            _listView.Rebuild();
            bool hasItems = _viewItems.Count > 0;
            _listView.style.display = hasItems ? DisplayStyle.Flex : DisplayStyle.None;
            _emptyState.style.display = hasItems ? DisplayStyle.None : DisplayStyle.Flex;
            SyncHeaderScrollbarGutter();
        }

        private void SyncHeaderScrollbarGutter()
        {
            var scroll = _listView.Q<ScrollView>();
            float gutter = 0f;
            if (scroll != null && scroll.verticalScroller != null &&
                scroll.verticalScroller.resolvedStyle.display != DisplayStyle.None &&
                scroll.verticalScroller.layout.width > 0.5f)
            {
                gutter = scroll.verticalScroller.layout.width;
            }
            _headerBar.style.paddingRight = 6f + gutter;
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("ze-table__row");

            for (int i = 0; i < _columns.Count; i++)
            {
                var col = _columns[i];
                VisualElement cell;
                if (col.MakeCell != null)
                {
                    cell = col.MakeCell();
                }
                else
                {
                    var label = new Label { enableRichText = false };
                    label.AddToClassList("ze-table__cell");
                    if (col.RightAlign) label.AddToClassList("ze-table__cell--right");
                    if (col.Muted) label.AddToClassList("ze-table__cell--muted");
                    cell = label;
                }
                ApplyColumnSizing(cell, col);
                row.Add(cell);
            }
            return row;
        }

        private void BindRow(VisualElement row, int index)
        {
            if (index < 0 || index >= _viewItems.Count) return;
            T item = _viewItems[index];
            row.EnableInClassList("ze-table__row--alt", (index & 1) == 1);

            for (int i = 0; i < _columns.Count; i++)
            {
                var col = _columns[i];
                var cell = row[i];
                if (col.BindCell != null)
                {
                    col.BindCell(cell, item);
                }
                else if (cell is Label label)
                {
                    string text = col.TextSelector(item) ?? string.Empty;
                    label.text = text;
                    label.tooltip = text;
                }
            }
        }

        private void OnListSelectionChanged(IEnumerable<object> selected)
        {
            foreach (var obj in selected)
            {
                if (obj is T item)
                {
                    SelectionChanged?.Invoke(item);
                    return;
                }
            }
        }

        private void OnListItemsChosen(IEnumerable<object> chosen)
        {
            foreach (var obj in chosen)
            {
                if (obj is T item)
                {
                    ItemActivated?.Invoke(item);
                    return;
                }
            }
        }

        private static void ApplyColumnSizing(VisualElement element, ZeTableColumn<T> col)
        {
            if (col.Width > 0f)
            {
                element.style.width = col.Width;
                element.style.flexGrow = 0f;
                element.style.flexShrink = 0f;
            }
            else
            {
                element.style.flexGrow = col.FlexGrow;
                element.style.flexBasis = 0f;
                element.style.minWidth = 48f;
            }
        }
    }
}
