using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Item descriptor for <see cref="ZeTypePickerPopup"/>.
    /// Designed for polymorphic component/type pickers (e.g. Ability Triggers/Effects, Weapon Components)
    /// with localized display aliases, category tags, and fuzzy keywords.
    /// </summary>
    public sealed class ZePickerOption
    {
        public string Id { get; }
        public string DisplayName { get; }
        public string SecondaryText { get; }
        public string Category { get; }
        public string Keywords { get; }
        public ZeTone CategoryTone { get; }
        public object Payload { get; }

        public ZePickerOption(
            string id,
            string displayName,
            string secondaryText = null,
            string category = null,
            string keywords = null,
            ZeTone categoryTone = ZeTone.Neutral,
            object payload = null)
        {
            Id = id ?? displayName ?? string.Empty;
            DisplayName = string.IsNullOrEmpty(displayName) ? Id : displayName;
            SecondaryText = secondaryText ?? string.Empty;
            Category = category ?? string.Empty;
            Keywords = keywords ?? string.Empty;
            CategoryTone = categoryTone;
            Payload = payload;
        }
    }

    /// <summary>
    /// Pure UI Toolkit fuzzy-searchable command/type picker dropdown with category tabs,
    /// virtualized list, and full keyboard navigation (↑↓, Enter, Esc).
    /// </summary>
    public sealed class ZeTypePickerPopup : EditorWindow
    {
        private const string AllCategory = "__ALL__";

        private List<ZePickerOption> _allOptions = new();
        private readonly List<ZePickerOption> _filtered = new();
        private Action<ZePickerOption> _onSelected;
        private string _placeholder = "搜索类型、中文别名或缩写…";
        private string _activeCategory = AllCategory;
        private string _query = string.Empty;
        private int _highlightedIndex = -1;

        private ZeSearchBar _searchBar;
        private ListView _listView;
        private Label _footerCount;

        /// <summary>Opens the picker dropdown anchored directly beneath a UI Toolkit element.</summary>
        public static ZeTypePickerPopup OpenBelow(
            VisualElement anchor,
            IReadOnlyList<ZePickerOption> options,
            Action<ZePickerOption> onSelected,
            string placeholder = "搜索类型、中文别名或缩写…",
            float width = 340f,
            float height = 380f)
        {
            Rect screenRect = anchor != null
                ? new Rect(GUIUtility.GUIToScreenPoint(anchor.worldBound.position), anchor.worldBound.size)
                : new Rect(GUIUtility.GUIToScreenPoint(Event.current?.mousePosition ?? Vector2.zero), new Vector2(1f, 1f));
            return OpenDropdown(screenRect, options, onSelected, placeholder, width, height);
        }

        /// <summary>Opens the picker dropdown at a screen-space activator rect.</summary>
        public static ZeTypePickerPopup OpenDropdown(
            Rect screenActivatorRect,
            IReadOnlyList<ZePickerOption> options,
            Action<ZePickerOption> onSelected,
            string placeholder = "搜索类型、中文别名或缩写…",
            float width = 340f,
            float height = 380f)
        {
            var window = CreateInstance<ZeTypePickerPopup>();
            window._allOptions = options != null ? new List<ZePickerOption>(options) : new List<ZePickerOption>();
            window._onSelected = onSelected;
            window._placeholder = string.IsNullOrEmpty(placeholder) ? "搜索…" : placeholder;
            window.BuildContent();
            window.ShowAsDropDown(screenActivatorRect, new Vector2(Mathf.Max(260f, width), Mathf.Max(220f, height)));
            return window;
        }

        /// <summary>
        /// Deterministic fuzzy filter & scorer used by the picker (publicly testable without opening a window).
        /// Ranks exact match > prefix > substring > acronym/subsequence.
        /// </summary>
        public static List<ZePickerOption> FilterOptions(
            IReadOnlyList<ZePickerOption> options,
            string query,
            string category = null)
        {
            var results = new List<(ZePickerOption Option, int Score, int OriginalIndex)>();
            if (options == null || options.Count == 0) return new List<ZePickerOption>();

            string trimmed = (query ?? string.Empty).Trim();
            string[] terms = trimmed.Length == 0
                ? Array.Empty<string>()
                : trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            bool filterCategory = !string.IsNullOrEmpty(category) && category != AllCategory;

            for (int i = 0; i < options.Count; i++)
            {
                var opt = options[i];
                if (opt == null) continue;
                if (filterCategory && !string.Equals(opt.Category, category, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (terms.Length == 0)
                {
                    results.Add((opt, 0, i));
                    continue;
                }

                int totalScore = 0;
                bool matchedAll = true;
                for (int t = 0; t < terms.Length; t++)
                {
                    int score = ScoreTerm(opt, terms[t]);
                    if (score <= 0)
                    {
                        matchedAll = false;
                        break;
                    }
                    totalScore += score;
                }

                if (matchedAll)
                    results.Add((opt, totalScore, i));
            }

            results.Sort((a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0) return cmp;
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Option.DisplayName, b.Option.DisplayName);
                return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            var output = new List<ZePickerOption>(results.Count);
            for (int i = 0; i < results.Count; i++) output.Add(results[i].Option);
            return output;
        }

        private static int ScoreTerm(ZePickerOption opt, string term)
        {
            int best = 0;
            best = Math.Max(best, ScoreText(opt.DisplayName, term, 120));
            best = Math.Max(best, ScoreText(opt.SecondaryText, term, 90));
            best = Math.Max(best, ScoreText(opt.Keywords, term, 80));
            best = Math.Max(best, ScoreText(opt.Category, term, 60));
            best = Math.Max(best, ScoreText(opt.Id, term, 70));
            return best;
        }

        private static int ScoreText(string text, string term, int weight)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(term)) return 0;
            if (string.Equals(text, term, StringComparison.OrdinalIgnoreCase)) return weight + 60;
            if (text.StartsWith(term, StringComparison.OrdinalIgnoreCase)) return weight + 40;
            int idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return weight + 20 - Math.Min(idx, 15);
            return IsSubsequence(text, term) ? Math.Max(10, weight / 2) : 0;
        }

        private static bool IsSubsequence(string text, string term)
        {
            int ti = 0;
            for (int i = 0; i < text.Length && ti < term.Length; i++)
            {
                if (char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(term[ti]))
                    ti++;
            }
            return ti == term.Length;
        }

        private void BuildContent()
        {
            var root = rootVisualElement;
            root.Clear();
            ZeTheme.Attach(root);

            var picker = new VisualElement();
            picker.AddToClassList("ze-picker");

            var top = new VisualElement();
            top.AddToClassList("ze-picker__top");
            top.style.flexGrow = 0f;
            top.style.flexShrink = 0f;

            _searchBar = new ZeSearchBar(_placeholder);
            _searchBar.QueryChanged += q =>
            {
                _query = q;
                ApplyFilter();
            };

            var categories = _allOptions
                .Select(o => o?.Category)
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (categories.Count > 1)
            {
                _searchBar.AddFilterChip(AllCategory, "全部", initialActive: true);
                foreach (var cat in categories)
                    _searchBar.AddFilterChip(cat, cat, initialActive: false);

                _searchBar.FilterChipToggled += (key, active) =>
                {
                    if (!active && _activeCategory == key)
                    {
                        _searchBar.SetFilterChipActive(key, true, notify: false);
                        return;
                    }
                    if (!active) return;

                    _activeCategory = key;
                    _searchBar.SetFilterChipActive(AllCategory, key == AllCategory, notify: false);
                    foreach (var cat in categories)
                        _searchBar.SetFilterChipActive(cat, key == cat, notify: false);
                    ApplyFilter();
                };
            }

            top.Add(_searchBar);
            picker.Add(top);

            _listView = new ListView
            {
                itemsSource = _filtered,
                fixedItemHeight = 42f,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
                makeItem = MakeRow,
                bindItem = BindRow
            };
            _listView.AddToClassList("ze-picker__list");
            _listView.style.flexGrow = 1f;
            _listView.style.flexShrink = 1f;
            _listView.style.flexBasis = 0f;
            _listView.style.minHeight = 0f;
            _listView.itemsChosen += chosen =>
            {
                foreach (var obj in chosen)
                {
                    if (obj is ZePickerOption opt)
                    {
                        CommitSelection(opt);
                        return;
                    }
                }
            };
            picker.Add(_listView);

            var footer = new VisualElement();
            footer.AddToClassList("ze-picker__footer");
            footer.style.flexGrow = 0f;
            footer.style.flexShrink = 0f;
            _footerCount = new Label { enableRichText = false };
            footer.Add(_footerCount);
            footer.Add(new Label("↑↓ 选择 · Enter 确认 · Esc 关闭") { enableRichText = false });
            picker.Add(footer);

            root.Add(picker);

            root.RegisterCallback<KeyDownEvent>(OnRootKeyDown, TrickleDown.TrickleDown);

            ApplyFilter();
            root.schedule.Execute(() => _searchBar.FocusInput());
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("ze-picker__row");

            var copy = new VisualElement();
            copy.AddToClassList("ze-picker__copy");

            var primary = new Label { name = "primary", enableRichText = false };
            primary.AddToClassList("ze-picker__primary");
            copy.Add(primary);

            var secondary = new Label { name = "secondary", enableRichText = false };
            secondary.AddToClassList("ze-picker__secondary");
            copy.Add(secondary);

            row.Add(copy);

            var badge = ZeTheme.CreateBadge(string.Empty, ZeTone.Neutral);
            badge.name = "category";
            badge.style.marginLeft = 8;
            row.Add(badge);

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (row.userData is ZePickerOption opt)
                    CommitSelection(opt);
            });

            return row;
        }

        private void BindRow(VisualElement row, int index)
        {
            if (index < 0 || index >= _filtered.Count) return;
            var opt = _filtered[index];
            row.userData = opt;
            row.EnableInClassList("ze-picker__row--selected", index == _highlightedIndex);

            var primary = row.Q<Label>("primary");
            var secondary = row.Q<Label>("secondary");
            var badge = row.Q<Label>("category");

            primary.text = opt.DisplayName;
            secondary.text = opt.SecondaryText;
            secondary.style.display = string.IsNullOrEmpty(opt.SecondaryText) ? DisplayStyle.None : DisplayStyle.Flex;

            badge.text = opt.Category;
            ZeTheme.ApplyToneModifier(badge, "ze-badge", opt.CategoryTone);
            badge.style.display = string.IsNullOrEmpty(opt.Category) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void ApplyFilter()
        {
            _filtered.Clear();
            _filtered.AddRange(FilterOptions(_allOptions, _query, _activeCategory));
            _highlightedIndex = _filtered.Count > 0 ? 0 : -1;
            _listView.Rebuild();
            if (_highlightedIndex >= 0) _listView.ScrollToItem(_highlightedIndex);
            _searchBar.SetMatchCount(_filtered.Count, _allOptions.Count);
            _footerCount.text = $"{_filtered.Count} 项可选";
        }

        private void OnRootKeyDown(KeyDownEvent evt)
        {
            switch (evt.keyCode)
            {
                case KeyCode.Escape:
                    Close();
                    evt.StopPropagation();
                    break;
                case KeyCode.DownArrow:
                    MoveHighlight(1);
                    evt.StopPropagation();
                    break;
                case KeyCode.UpArrow:
                    MoveHighlight(-1);
                    evt.StopPropagation();
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (_highlightedIndex >= 0 && _highlightedIndex < _filtered.Count)
                    {
                        CommitSelection(_filtered[_highlightedIndex]);
                        evt.StopPropagation();
                    }
                    break;
            }
        }

        private void MoveHighlight(int delta)
        {
            if (_filtered.Count == 0) return;
            _highlightedIndex = (_highlightedIndex + delta + _filtered.Count) % _filtered.Count;
            _listView.RefreshItems();
            _listView.ScrollToItem(_highlightedIndex);
        }

        private void CommitSelection(ZePickerOption option)
        {
            var cb = _onSelected;
            Close();
            cb?.Invoke(option);
        }
    }
}
