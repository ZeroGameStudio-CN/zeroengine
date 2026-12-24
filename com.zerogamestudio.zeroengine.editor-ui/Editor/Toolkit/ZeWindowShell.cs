using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Standard commercial window shell providing a unified header, optional toolbar,
    /// scrollable or split-pane body, and status + action footer.
    /// </summary>
    public sealed class ZeWindowShell : VisualElement
    {
        private readonly VisualElement _header;
        private readonly VisualElement _headerIconWrap;
        private readonly ZeIcon _headerIcon;
        private readonly Label _titleLabel;
        private readonly Label _subtitleLabel;
        private readonly VisualElement _titleRow;
        private readonly Label _statusBadge;
        private readonly VisualElement _headerActions;
        private readonly VisualElement _toolbar;
        private readonly VisualElement _body;
        private readonly ScrollView _scroll;
        private readonly VisualElement _content;
        private readonly VisualElement _footer;
        private readonly Label _statusLabel;
        private readonly VisualElement _footerActions;

        private VisualElement _splitContainer;
        private VisualElement _sidebar;
        private VisualElement _mainPane;
        private VisualElement _viewportContainer;

        public VisualElement HeaderActions => _headerActions;
        public VisualElement Toolbar => _toolbar;
        public VisualElement Body => _body;
        public VisualElement Content => _content;
        public VisualElement FooterActions => _footerActions;

        public string Title
        {
            get => _titleLabel.text;
            set => _titleLabel.text = value ?? string.Empty;
        }

        public string Subtitle
        {
            get => _subtitleLabel.text;
            set
            {
                _subtitleLabel.text = value ?? string.Empty;
                _subtitleLabel.style.display = string.IsNullOrEmpty(value) ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        public string FooterStatus
        {
            get => _statusLabel.text;
            set
            {
                _statusLabel.text = value ?? string.Empty;
                UpdateFooterVisibility();
            }
        }

        public ZeWindowShell(string title, string subtitle = null, ZeIconType icon = ZeIconType.Sliders)
        {
            AddToClassList("ze-shell");

            _header = new VisualElement();
            _header.AddToClassList("ze-shell__header");

            var lead = new VisualElement();
            lead.AddToClassList("ze-shell__header-lead");

            _headerIconWrap = new VisualElement();
            _headerIconWrap.AddToClassList("ze-shell__header-icon");
            _headerIcon = new ZeIcon(icon, 16f);
            _headerIconWrap.Add(_headerIcon);
            _headerIconWrap.style.display = icon == ZeIconType.None ? DisplayStyle.None : DisplayStyle.Flex;
            lead.Add(_headerIconWrap);

            var copy = new VisualElement();
            copy.AddToClassList("ze-shell__header-copy");

            _titleRow = new VisualElement();
            _titleRow.AddToClassList("ze-shell__title-row");

            _titleLabel = new Label(title ?? string.Empty) { enableRichText = false };
            _titleLabel.AddToClassList("ze-text-title");
            _titleRow.Add(_titleLabel);

            _statusBadge = ZeTheme.CreateBadge(string.Empty, ZeTone.Accent);
            _statusBadge.style.marginLeft = 8;
            _statusBadge.style.display = DisplayStyle.None;
            _titleRow.Add(_statusBadge);

            copy.Add(_titleRow);

            _subtitleLabel = new Label(subtitle ?? string.Empty) { enableRichText = false };
            _subtitleLabel.AddToClassList("ze-shell__subtitle");
            _subtitleLabel.style.display = string.IsNullOrEmpty(subtitle) ? DisplayStyle.None : DisplayStyle.Flex;
            copy.Add(_subtitleLabel);

            lead.Add(copy);
            _header.Add(lead);

            _headerActions = new VisualElement();
            _headerActions.AddToClassList("ze-shell__header-actions");
            _header.Add(_headerActions);

            Add(_header);

            _toolbar = new VisualElement();
            _toolbar.AddToClassList("ze-shell__toolbar");
            _toolbar.style.display = DisplayStyle.None;
            Add(_toolbar);

            _body = new VisualElement();
            _body.AddToClassList("ze-shell__body");

            _scroll = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden
            };
            _scroll.AddToClassList("ze-shell__scroll");
            _content = new VisualElement();
            _content.AddToClassList("ze-shell__content");
            _scroll.Add(_content);
            _body.Add(_scroll);
            Add(_body);

            _footer = new VisualElement();
            _footer.AddToClassList("ze-shell__footer");
            _footer.style.display = DisplayStyle.None;

            _statusLabel = new Label { enableRichText = false };
            _statusLabel.AddToClassList("ze-shell__status");
            _footer.Add(_statusLabel);

            _footerActions = new VisualElement();
            _footerActions.AddToClassList("ze-shell__footer-actions");
            _footer.Add(_footerActions);

            Add(_footer);
        }

        public void SetHeaderIcon(ZeIconType icon)
        {
            _headerIcon.Icon = icon;
            _headerIconWrap.style.display = icon == ZeIconType.None ? DisplayStyle.None : DisplayStyle.Flex;
        }

        public void SetBadge(string text, ZeTone tone = ZeTone.Accent)
        {
            _statusBadge.text = text ?? string.Empty;
            ZeTheme.ApplyToneModifier(_statusBadge, "ze-badge", tone);
            _statusBadge.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        public void AddToolbarElement(VisualElement element)
        {
            if (element == null) return;
            _toolbar.Add(element);
            _toolbar.style.display = DisplayStyle.Flex;
        }

        public void AddHeaderAction(VisualElement element)
        {
            if (element == null) return;
            _headerActions.Add(element);
        }

        public void AddFooterAction(VisualElement element)
        {
            if (element == null) return;
            _footerActions.Add(element);
            UpdateFooterVisibility();
        }

        public const float SplitStackThresholdWidth = 600f;

        public void SetHeaderVisible(bool visible)
        {
            _header.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>
        /// Switches the body into a fixed-viewport container (<c>flex-grow: 1; min-height: 0; overflow: hidden</c>)
        /// without an outer ScrollView, allowing multi-pane virtualized views and hybrid IMGUI inspectors to manage
        /// their own single-layer scroll bounds.
        /// </summary>
        public VisualElement EnableViewportBody()
        {
            _scroll.style.display = DisplayStyle.None;
            if (_splitContainer != null)
                _splitContainer.style.display = DisplayStyle.None;

            if (_viewportContainer != null)
            {
                _viewportContainer.style.display = DisplayStyle.Flex;
                return _viewportContainer;
            }

            _viewportContainer = new VisualElement();
            _viewportContainer.AddToClassList("ze-shell__viewport");
            _body.Add(_viewportContainer);
            return _viewportContainer;
        }

        /// <summary>Exposes the viewport container element once <see cref="EnableViewportBody"/> has been called.</summary>
        public VisualElement ViewportContainer => _viewportContainer;

        /// <summary>
        /// Switches the body into a container-responsive two-pane split layout (sidebar + main pane).
        /// Stacks vertically automatically whenever the split container itself is narrower than 600px,
        /// ensuring the main pane always retains enough width for horizontal form fields.
        /// </summary>
        public (VisualElement Sidebar, VisualElement Main) EnableSplitBody()
        {
            if (_splitContainer != null)
            {
                _splitContainer.style.display = DisplayStyle.Flex;
                if (_viewportContainer != null)
                    _viewportContainer.style.display = DisplayStyle.None;
                return (_sidebar, _mainPane);
            }

            _scroll.style.display = DisplayStyle.None;
            if (_viewportContainer != null)
                _viewportContainer.style.display = DisplayStyle.None;

            _splitContainer = new VisualElement();
            _splitContainer.AddToClassList("ze-shell__split");
            ZeTheme.AttachContainerScope(_splitContainer, SplitStackThresholdWidth, "ze-split--stacked");

            _sidebar = new VisualElement();
            _sidebar.AddToClassList("ze-shell__sidebar");

            _mainPane = new VisualElement();
            _mainPane.AddToClassList("ze-shell__main");

            _splitContainer.Add(_sidebar);
            _splitContainer.Add(_mainPane);
            _body.Add(_splitContainer);

            return (_sidebar, _mainPane);
        }

        /// <summary>Exposes the split container element once <see cref="EnableSplitBody"/> has been called.</summary>
        public VisualElement SplitContainer => _splitContainer;

        private void UpdateFooterVisibility()
        {
            bool visible = !string.IsNullOrEmpty(_statusLabel.text) || _footerActions.childCount > 0;
            _footer.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }
    }
}
