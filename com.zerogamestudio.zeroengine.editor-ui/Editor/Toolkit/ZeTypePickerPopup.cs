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
    /// with localized display aliases, class subtitles, full context descriptions, category tags, and fuzzy keywords.
    /// </summary>
    public sealed class ZePickerOption
    {
        public string Id { get; }
        public string DisplayName { get; }
        public string SecondaryText { get; }
        public string Description { get; }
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
            object payload = null,
            string description = null)
        {
            Id = id ?? displayName ?? string.Empty;
            DisplayName = string.IsNullOrEmpty(displayName) ? Id : displayName;
            SecondaryText = secondaryText ?? string.Empty;
            Description = description ?? string.Empty;
            Category = category ?? string.Empty;
            Keywords = keywords ?? string.Empty;
            CategoryTone = categoryTone;
            Payload = payload;
        }
    }

    /// <summary>
    /// Pure UI Toolkit fuzzy-searchable command/type picker dropdown with underline category tabs,
    /// minimalist geometric type glyphs, virtualized list, context description strip, and keyboard navigation.
    /// </summary>
    public sealed class ZeTypePickerPopup : EditorWindow
    {
        private const string AllCategory = "__ALL__";

        private List<ZePickerOption> _allOptions = new();
        private readonly List<ZePickerOption> _filtered = new();
        private readonly List<string> _tabKeys = new();
        private readonly Dictionary<string, Button> _tabButtons = new(StringComparer.Ordinal);
        private Action<ZePickerOption> _onSelected;
        private string _placeholder = "搜索组件、类名或缩写…";
        private string _activeCategory = AllCategory;
        private string _query = string.Empty;
        private int _highlightedIndex = -1;

        private ZeSearchBar _searchBar;
        private ListView _listView;
        private VisualElement _detailBar;
        private Label _detailLabel;

        /// <summary>Opens the picker dropdown anchored directly beneath a UI Toolkit element.</summary>
        public static ZeTypePickerPopup OpenBelow(
            VisualElement anchor,
            IReadOnlyList<ZePickerOption> options,
            Action<ZePickerOption> onSelected,
            string placeholder = "搜索组件、类名或缩写…",
            float width = 440f,
            float height = 460f)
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
            string placeholder = "搜索组件、类名或缩写…",
            float width = 440f,
            float height = 460f)
        {
            var window = CreateInstance<ZeTypePickerPopup>();
            window._allOptions = options != null ? new List<ZePickerOption>(options) : new List<ZePickerOption>();
            window._onSelected = onSelected;
            window._placeholder = string.IsNullOrEmpty(placeholder) ? "搜索…" : placeholder;
            window.BuildContent();
            window.ShowAsDropDown(screenActivatorRect, new Vector2(Mathf.Max(300f, width), Mathf.Max(260f, height)));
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

        /// <summary>
        /// Splits an option into non-redundant primary title, secondary class name, and context detail text.
        /// Eliminates duplicate names (e.g., identical primary and secondary) and separates legacy "Name · Description" strings.
        /// </summary>
        public static void ResolveCopy(ZePickerOption opt, out string primary, out string subtitle, out string detail)
        {
            if (opt == null)
            {
                primary = string.Empty;
                subtitle = string.Empty;
                detail = string.Empty;
                return;
            }

            primary = (opt.DisplayName ?? string.Empty).Trim();
            string rawSecondary = (opt.SecondaryText ?? string.Empty).Trim();
            string rawDesc = (opt.Description ?? string.Empty).Trim();

            if (!string.IsNullOrEmpty(rawDesc))
            {
                subtitle = rawSecondary;
                detail = rawDesc;
            }
            else
            {
                int sep = rawSecondary.IndexOf(" · ", StringComparison.Ordinal);
                if (sep >= 0)
                {
                    subtitle = rawSecondary.Substring(0, sep).Trim();
                    detail = rawSecondary.Substring(sep + 3).Trim();
                }
                else
                {
                    subtitle = rawSecondary;
                    detail = string.Empty;
                }
            }

            // Never show redundant identical subtitle beneath the primary title (ignoring case & spaces).
            if (!string.IsNullOrEmpty(subtitle) && NormalizeForCompare(primary) == NormalizeForCompare(subtitle))
                subtitle = string.Empty;

            if (!string.IsNullOrEmpty(detail))
            {
                string anchor = !string.IsNullOrEmpty(subtitle) ? subtitle : primary;
                if (!string.IsNullOrEmpty(anchor) && !detail.StartsWith(anchor, StringComparison.OrdinalIgnoreCase))
                    detail = $"{anchor} · {detail}";
            }
            else
            {
                string anchor = !string.IsNullOrEmpty(subtitle) ? subtitle : primary;
                detail = !string.IsNullOrEmpty(opt.Category) && !string.IsNullOrEmpty(anchor)
                    ? $"{anchor} · {opt.Category}"
                    : anchor;
            }
        }

        private static string NormalizeForCompare(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var chars = new char[text.Length];
            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (!char.IsWhiteSpace(c) && c != '_' && c != '-')
                    chars[count++] = char.ToLowerInvariant(c);
            }
            return new string(chars, 0, count);
        }

        private static int ScoreTerm(ZePickerOption opt, string term)
        {
            int best = 0;
            best = Math.Max(best, ScoreText(opt.DisplayName, term, 120));
            best = Math.Max(best, ScoreText(opt.SecondaryText, term, 95));
            best = Math.Max(best, ScoreText(opt.Keywords, term, 85));
            best = Math.Max(best, ScoreText(opt.Description, term, 75));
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

            _tabKeys.Clear();
            _tabButtons.Clear();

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
            top.Add(_searchBar);

            var categories = _allOptions
                .Select(o => o?.Category)
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (categories.Count > 1)
            {
                var tabs = new VisualElement();
                tabs.AddToClassList("ze-picker__tabs");
                tabs.style.flexGrow = 0f;
                tabs.style.flexShrink = 0f;

                AddCategoryTab(tabs, AllCategory, "全部");
                for (int i = 0; i < categories.Count; i++)
                    AddCategoryTab(tabs, categories[i], categories[i]);

                UpdateTabStates();
                top.Add(tabs);
            }

            picker.Add(top);

            _listView = new ListView
            {
                itemsSource = _filtered,
                fixedItemHeight = 44f,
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

            _detailBar = new VisualElement();
            _detailBar.AddToClassList("ze-picker__detail");
            _detailBar.style.flexGrow = 0f;
            _detailBar.style.flexShrink = 0f;
            _detailLabel = new Label { name = "picker-detail", enableRichText = false };
            _detailLabel.AddToClassList("ze-picker__detail-text");
            _detailBar.Add(_detailLabel);
            picker.Add(_detailBar);

            var footer = new VisualElement();
            footer.AddToClassList("ze-picker__footer");
            footer.style.flexGrow = 0f;
            footer.style.flexShrink = 0f;
            var hint = new Label(_tabKeys.Count > 1
                ? "↑↓ 选择   ·   Tab 切换分类   ·   Enter 确认   ·   Esc 关闭"
                : "↑↓ 选择   ·   Enter 确认   ·   Esc 关闭")
            {
                enableRichText = false
            };
            hint.AddToClassList("ze-picker__hint");
            footer.Add(hint);
            picker.Add(footer);

            root.Add(picker);

            root.RegisterCallback<KeyDownEvent>(OnRootKeyDown, TrickleDown.TrickleDown);

            ApplyFilter();
            root.schedule.Execute(() => _searchBar.FocusInput());
        }

        private void AddCategoryTab(VisualElement container, string key, string label)
        {
            _tabKeys.Add(key);
            var btn = new Button(() => SelectCategory(key))
            {
                text = label,
                enableRichText = false,
                focusable = false
            };
            btn.AddToClassList("ze-picker__tab");
            _tabButtons[key] = btn;
            container.Add(btn);
        }

        private void SelectCategory(string key)
        {
            if (string.Equals(_activeCategory, key, StringComparison.Ordinal)) return;
            _activeCategory = key;
            UpdateTabStates();
            ApplyFilter();
        }

        private void UpdateTabStates()
        {
            foreach (var kv in _tabButtons)
                kv.Value.EnableInClassList("ze-picker__tab--active", string.Equals(kv.Key, _activeCategory, StringComparison.Ordinal));
        }

        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.AddToClassList("ze-picker__row");

            var glyph = new ZeIcon(ZeIconType.ShapeSquare, 12f) { name = "glyph" };
            glyph.AddToClassList("ze-picker__glyph");
            row.Add(glyph);

            var copy = new VisualElement();
            copy.AddToClassList("ze-picker__copy");

            var primary = new Label { name = "primary", enableRichText = false };
            primary.AddToClassList("ze-picker__primary");
            copy.Add(primary);

            var secondary = new Label { name = "secondary", enableRichText = false };
            secondary.AddToClassList("ze-picker__secondary");
            copy.Add(secondary);

            row.Add(copy);

            var category = new Label { name = "category", enableRichText = false };
            category.AddToClassList("ze-picker__category");
            row.Add(category);

            row.RegisterCallback<ClickEvent>(_ =>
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

            ResolveCopy(opt, out string primaryText, out string subtitleText, out _);

            var glyph = row.Q<ZeIcon>("glyph");
            if (glyph != null)
            {
                glyph.Icon = ResolveGlyphType(opt.CategoryTone);
                ZeTheme.ApplyToneModifier(glyph, "ze-picker__glyph", opt.CategoryTone);
            }

            var primary = row.Q<Label>("primary");
            var secondary = row.Q<Label>("secondary");
            var category = row.Q<Label>("category");

            primary.text = primaryText;
            secondary.text = subtitleText;
            secondary.style.display = string.IsNullOrEmpty(subtitleText) ? DisplayStyle.None : DisplayStyle.Flex;

            category.text = opt.Category;
            category.style.display = string.IsNullOrEmpty(opt.Category) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private static ZeIconType ResolveGlyphType(ZeTone tone) => tone switch
        {
            ZeTone.Info => ZeIconType.ShapeDiamond,
            ZeTone.Warning => ZeIconType.ShapeTriangle,
            ZeTone.Success => ZeIconType.ShapeCircle,
            ZeTone.Danger => ZeIconType.ShapeDiamond,
            _ => ZeIconType.ShapeSquare
        };

        private void ApplyFilter()
        {
            _filtered.Clear();
            _filtered.AddRange(FilterOptions(_allOptions, _query, _activeCategory));
            _highlightedIndex = _filtered.Count > 0 ? 0 : -1;
            _listView.Rebuild();
            if (_highlightedIndex >= 0) _listView.ScrollToItem(_highlightedIndex);
            _searchBar.SetMatchCount(_filtered.Count, _allOptions.Count);
            UpdateContextDetail();
        }

        private void UpdateContextDetail()
        {
            if (_detailLabel == null) return;
            if (_highlightedIndex < 0 || _highlightedIndex >= _filtered.Count)
            {
                _detailLabel.text = "没有匹配的组件项，可尝试更换关键词或切换分类。";
                return;
            }

            ResolveCopy(_filtered[_highlightedIndex], out _, out _, out string detail);
            _detailLabel.text = detail;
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
                case KeyCode.Tab:
                    if (_tabKeys.Count > 1)
                    {
                        int cur = _tabKeys.IndexOf(_activeCategory);
                        int step = evt.shiftKey ? -1 : 1;
                        int next = (cur < 0 ? 0 : (cur + step + _tabKeys.Count) % _tabKeys.Count);
                        SelectCategory(_tabKeys[next]);
                        evt.StopPropagation();
                    }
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
            UpdateContextDetail();
        }

        private void CommitSelection(ZePickerOption option)
        {
            var cb = _onSelected;
            Close();
            cb?.Invoke(option);
        }
    }
}
