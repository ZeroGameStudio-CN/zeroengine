using System;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Collapsible commercial section card with category accent rail, crisp chevron,
    /// optional icon, item count badge, and header action slot.
    /// </summary>
    public sealed class ZeSectionCard : VisualElement
    {
        private readonly VisualElement _header;
        private readonly ZeIcon _chevron;
        private readonly ZeIcon _icon;
        private readonly Label _titleLabel;
        private readonly Label _countBadge;
        private readonly VisualElement _actions;
        private readonly VisualElement _body;
        private bool _expanded;
        private bool _collapsible;

        public event Action<bool> ExpandedChanged;

        public override VisualElement contentContainer => _body;
        public VisualElement HeaderActions => _actions;

        public string Title
        {
            get => _titleLabel.text;
            set => _titleLabel.text = value ?? string.Empty;
        }

        public bool Expanded
        {
            get => _expanded;
            set => SetExpanded(value, notify: true);
        }

        public ZeSectionCard(
            string title,
            ZeCategory category = ZeCategory.General,
            ZeIconType icon = ZeIconType.None,
            bool expanded = true,
            bool collapsible = true)
        {
            _expanded = expanded;
            _collapsible = collapsible;

            AddToClassList("ze-section");
            SetCategory(category);

            _header = new VisualElement();
            _header.AddToClassList("ze-section__header");

            _chevron = new ZeIcon(expanded ? ZeIconType.ChevronDown : ZeIconType.ChevronRight, 14f);
            _chevron.AddToClassList("ze-section__chevron");
            _chevron.style.display = collapsible ? DisplayStyle.Flex : DisplayStyle.None;
            _header.Add(_chevron);

            _icon = new ZeIcon(icon, 15f);
            _icon.AddToClassList("ze-section__icon");
            _icon.style.display = icon == ZeIconType.None ? DisplayStyle.None : DisplayStyle.Flex;
            _header.Add(_icon);

            _titleLabel = new Label(title ?? string.Empty) { enableRichText = false };
            _titleLabel.AddToClassList("ze-section__title");
            _header.Add(_titleLabel);

            _countBadge = ZeTheme.CreateBadge(string.Empty, ZeTone.Neutral);
            _countBadge.AddToClassList("ze-section__count");
            _countBadge.style.display = DisplayStyle.None;
            _header.Add(_countBadge);

            _actions = new VisualElement();
            _actions.AddToClassList("ze-section__actions");
            _header.Add(_actions);

            _body = new VisualElement();
            _body.AddToClassList("ze-section__body");

            hierarchy.Add(_header);
            hierarchy.Add(_body);

            _header.RegisterCallback<ClickEvent>(evt =>
            {
                if (!_collapsible) return;
                if (IsInsideActions(evt.target as VisualElement)) return;
                Expanded = !Expanded;
            });

            ApplyExpandedVisuals();
        }

        public void SetCategory(ZeCategory category)
        {
            EnableInClassList("ze-section--timing", category == ZeCategory.Timing);
            EnableInClassList("ze-section--motion", category == ZeCategory.Motion);
            EnableInClassList("ze-section--media", category == ZeCategory.Media);
            EnableInClassList("ze-section--resource", category == ZeCategory.Resource);
            EnableInClassList("ze-section--combat", category == ZeCategory.Combat);
        }

        public void SetCount(int? count, ZeTone tone = ZeTone.Neutral)
        {
            if (!count.HasValue)
            {
                _countBadge.style.display = DisplayStyle.None;
                return;
            }
            _countBadge.text = count.Value.ToString();
            ZeTheme.ApplyToneModifier(_countBadge, "ze-badge", tone);
            _countBadge.style.display = DisplayStyle.Flex;
        }

        public void SetBadgeText(string text, ZeTone tone = ZeTone.Neutral)
        {
            _countBadge.text = text ?? string.Empty;
            ZeTheme.ApplyToneModifier(_countBadge, "ze-badge", tone);
            _countBadge.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        public void SetExpanded(bool expanded, bool notify)
        {
            if (!_collapsible) expanded = true;
            if (_expanded == expanded) return;
            _expanded = expanded;
            ApplyExpandedVisuals();
            if (notify) ExpandedChanged?.Invoke(_expanded);
        }

        public void AddHeaderAction(VisualElement action)
        {
            if (action != null) _actions.Add(action);
        }

        private void ApplyExpandedVisuals()
        {
            EnableInClassList("ze-section--collapsed", !_expanded);
            _chevron.Icon = _expanded ? ZeIconType.ChevronDown : ZeIconType.ChevronRight;
        }

        private bool IsInsideActions(VisualElement target)
        {
            for (var cursor = target; cursor != null && cursor != _header; cursor = cursor.parent)
                if (cursor == _actions) return true;
            return false;
        }
    }
}
