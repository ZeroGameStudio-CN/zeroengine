using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Mutually exclusive segmented control that automatically degrades into a compact
    /// <see cref="DropdownField"/> when available width is too narrow for inline pills.
    /// </summary>
    public sealed class ZeSegmentedControl : VisualElement
    {
        private readonly VisualElement _pillHost;
        private readonly DropdownField _dropdown;
        private readonly List<Button> _buttons = new();
        private readonly List<string> _options = new();
        private readonly Label _fieldLabel;
        private int _selectedIndex;
        private float _minWidthPerOption = 54f;
        private bool _usingDropdown;

        public event Action<int> SelectionChanged;

        public int SelectedIndex
        {
            get => _selectedIndex;
            set => SetSelectedIndex(value, notify: true);
        }

        public string SelectedOption =>
            _selectedIndex >= 0 && _selectedIndex < _options.Count ? _options[_selectedIndex] : string.Empty;

        public bool IsUsingDropdownFallback => _usingDropdown;

        public ZeSegmentedControl(IReadOnlyList<string> options, int initialIndex = 0, string label = null, float minWidthPerOption = 54f)
        {
            _minWidthPerOption = Mathf.Max(28f, minWidthPerOption);

            VisualElement controlParent;
            if (!string.IsNullOrEmpty(label))
            {
                AddToClassList("ze-field");
                ZeTheme.AttachContainerScope(this, 310f, "ze-field--stacked");
                _fieldLabel = new Label(label) { enableRichText = false };
                _fieldLabel.AddToClassList("ze-field__label");
                Add(_fieldLabel);

                controlParent = new VisualElement();
                controlParent.AddToClassList("ze-field__control");
                Add(controlParent);
            }
            else
            {
                style.flexDirection = FlexDirection.Row;
                style.alignItems = Align.Center;
                style.flexGrow = 1;
                style.minWidth = 0;
                controlParent = this;
            }

            _pillHost = new VisualElement();
            _pillHost.AddToClassList("ze-segmented");
            controlParent.Add(_pillHost);

            _dropdown = new DropdownField();
            _dropdown.AddToClassList("ze-segmented__dropdown");
            _dropdown.style.display = DisplayStyle.None;
            _dropdown.RegisterValueChangedCallback(evt =>
            {
                int idx = _options.IndexOf(evt.newValue);
                if (idx >= 0) SetSelectedIndex(idx, notify: true);
            });
            controlParent.Add(_dropdown);

            SetOptions(options, initialIndex);

            controlParent.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (evt.target == evt.currentTarget)
                    UpdateResponsiveMode(evt.newRect.width);
            });
        }

        public void SetOptions(IReadOnlyList<string> options, int initialIndex = 0)
        {
            _options.Clear();
            _buttons.Clear();
            _pillHost.Clear();

            if (options != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    int captured = i;
                    string text = options[i] ?? string.Empty;
                    _options.Add(text);

                    var btn = new Button(() => SetSelectedIndex(captured, notify: true))
                    {
                        text = text,
                        tooltip = text,
                        enableRichText = false
                    };
                    btn.AddToClassList("ze-segmented__item");
                    _buttons.Add(btn);
                    _pillHost.Add(btn);
                }
            }

            _dropdown.choices = new List<string>(_options);
            _selectedIndex = _options.Count == 0 ? -1 : Mathf.Clamp(initialIndex, 0, _options.Count - 1);
            SyncVisualState();
        }

        public void SetSelectedIndex(int index, bool notify = true)
        {
            if (_options.Count == 0)
            {
                _selectedIndex = -1;
                return;
            }

            int clamped = Mathf.Clamp(index, 0, _options.Count - 1);
            if (_selectedIndex == clamped)
            {
                SyncVisualState();
                return;
            }

            _selectedIndex = clamped;
            SyncVisualState();
            if (notify) SelectionChanged?.Invoke(_selectedIndex);
        }

        /// <summary>Updates pill vs dropdown display mode for a known container width.</summary>
        public bool UpdateResponsiveMode(float availableWidth)
        {
            if (float.IsNaN(availableWidth) || availableWidth <= 0f) return _usingDropdown;
            bool needDropdown = _options.Count > 2 && availableWidth < _options.Count * _minWidthPerOption;
            if (_usingDropdown == needDropdown) return _usingDropdown;

            _usingDropdown = needDropdown;
            _pillHost.style.display = _usingDropdown ? DisplayStyle.None : DisplayStyle.Flex;
            _dropdown.style.display = _usingDropdown ? DisplayStyle.Flex : DisplayStyle.None;
            return _usingDropdown;
        }

        private void SyncVisualState()
        {
            for (int i = 0; i < _buttons.Count; i++)
                _buttons[i].EnableInClassList("ze-segmented__item--active", i == _selectedIndex);

            if (_selectedIndex >= 0 && _selectedIndex < _options.Count)
                _dropdown.SetValueWithoutNotify(_options[_selectedIndex]);
        }
    }
}
