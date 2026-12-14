using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Search input bar with embedded vector search icon, live match count,
    /// clear button, Ctrl+F focus shortcut helper, and toggleable filter chips.
    /// </summary>
    public sealed class ZeSearchBar : VisualElement
    {
        private readonly VisualElement _bar;
        private readonly TextField _input;
        private readonly Label _placeholder;
        private readonly Label _countLabel;
        private readonly Button _clearButton;
        private readonly VisualElement _chipContainer;
        private readonly Dictionary<string, Button> _chips = new(StringComparer.Ordinal);
        private readonly HashSet<string> _activeChips = new(StringComparer.Ordinal);

        public event Action<string> QueryChanged;
        public event Action<string, bool> FilterChipToggled;

        public string Value
        {
            get => _input.value ?? string.Empty;
            set
            {
                string next = value ?? string.Empty;
                if ((_input.value ?? string.Empty) == next) return;
                _input.SetValueWithoutNotify(next);
                UpdateInputDecorations(next);
                QueryChanged?.Invoke(next);
            }
        }

        public string Placeholder
        {
            get => _placeholder.text;
            set => _placeholder.text = value ?? string.Empty;
        }

        public ZeSearchBar(string placeholder = "搜索…")
        {
            AddToClassList("ze-search");

            _bar = new VisualElement();
            _bar.AddToClassList("ze-search__bar");

            var searchIcon = new ZeIcon(ZeIconType.Search, 14f);
            searchIcon.AddToClassList("ze-search__icon");
            _bar.Add(searchIcon);

            _input = new TextField { value = string.Empty };
            _input.AddToClassList("ze-search__input");
            _bar.Add(_input);

            _placeholder = new Label(placeholder ?? string.Empty)
            {
                pickingMode = PickingMode.Ignore,
                enableRichText = false
            };
            _placeholder.AddToClassList("ze-search__placeholder");
            _bar.Add(_placeholder);

            _countLabel = new Label { enableRichText = false };
            _countLabel.AddToClassList("ze-search__count");
            _countLabel.style.display = DisplayStyle.None;
            _bar.Add(_countLabel);

            _clearButton = new Button(ClearQuery) { tooltip = "清除搜索 (Esc)" };
            _clearButton.AddToClassList("ze-search__clear");
            _clearButton.Add(new ZeIcon(ZeIconType.Close, 12f));
            _clearButton.style.display = DisplayStyle.None;
            _bar.Add(_clearButton);

            Add(_bar);

            _chipContainer = new VisualElement();
            _chipContainer.AddToClassList("ze-search__chips");
            _chipContainer.style.display = DisplayStyle.None;
            Add(_chipContainer);

            _input.RegisterValueChangedCallback(evt =>
            {
                UpdateInputDecorations(evt.newValue);
                QueryChanged?.Invoke(evt.newValue ?? string.Empty);
            });

            _input.RegisterCallback<FocusInEvent>(_ => _bar.AddToClassList("ze-search__bar--focused"));
            _input.RegisterCallback<FocusOutEvent>(_ => _bar.RemoveFromClassList("ze-search__bar--focused"));
            _input.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape && !string.IsNullOrEmpty(Value))
                {
                    ClearQuery();
                    evt.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
        }

        public void SetValueWithoutNotify(string value)
        {
            string next = value ?? string.Empty;
            _input.SetValueWithoutNotify(next);
            UpdateInputDecorations(next);
        }

        public void SetMatchCount(int matched, int total)
        {
            if (total < 0)
            {
                _countLabel.style.display = DisplayStyle.None;
                return;
            }
            _countLabel.text = $"{matched} / {total}";
            _countLabel.style.display = DisplayStyle.Flex;
        }

        public void ClearMatchCount()
        {
            _countLabel.style.display = DisplayStyle.None;
        }

        public void ClearQuery()
        {
            Value = string.Empty;
            FocusInput();
        }

        public void FocusInput()
        {
            _input.Focus();
            _input.SelectAll();
        }

        /// <summary>Binds Ctrl+F / Cmd+F on <paramref name="scope"/> to focus this search bar.</summary>
        public void BindShortcut(VisualElement scope)
        {
            if (scope == null) return;
            scope.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.F && evt.actionKey)
                {
                    FocusInput();
                    evt.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
        }

        /// <summary>Adds a toggleable filter chip underneath the search bar.</summary>
        public Button AddFilterChip(string key, string label, bool initialActive = false, string tooltip = null)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Chip key is required.", nameof(key));

            var chip = new Button(() => SetFilterChipActive(key, !_activeChips.Contains(key), notify: true))
            {
                text = label ?? key,
                tooltip = tooltip ?? string.Empty,
                enableRichText = false
            };
            chip.AddToClassList("ze-chip");
            _chips[key] = chip;
            _chipContainer.Add(chip);
            _chipContainer.style.display = DisplayStyle.Flex;
            SetFilterChipActive(key, initialActive, notify: false);
            return chip;
        }

        public bool IsFilterChipActive(string key) => !string.IsNullOrEmpty(key) && _activeChips.Contains(key);

        public void SetFilterChipActive(string key, bool active, bool notify = true)
        {
            if (string.IsNullOrEmpty(key) || !_chips.TryGetValue(key, out var chip)) return;
            bool changed = active ? _activeChips.Add(key) : _activeChips.Remove(key);
            chip.EnableInClassList("ze-chip--active", active);
            if (changed && notify)
                FilterChipToggled?.Invoke(key, active);
        }

        private void UpdateInputDecorations(string current)
        {
            bool empty = string.IsNullOrEmpty(current);
            _placeholder.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
            _clearButton.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
