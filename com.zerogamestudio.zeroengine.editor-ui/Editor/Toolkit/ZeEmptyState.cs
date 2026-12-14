using System;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Clean empty-state and first-run onboarding card with vector icon badge,
    /// headline, hint text, and optional primary call-to-action button.
    /// </summary>
    public sealed class ZeEmptyState : VisualElement
    {
        private readonly ZeIcon _icon;
        private readonly Label _titleLabel;
        private readonly Label _messageLabel;
        private Button _ctaButton;

        public ZeEmptyState(
            string title,
            string message = null,
            ZeIconType icon = ZeIconType.Sparkles,
            string actionLabel = null,
            Action onAction = null)
        {
            AddToClassList("ze-empty");

            var iconWrap = new VisualElement();
            iconWrap.AddToClassList("ze-empty__icon-wrap");
            _icon = new ZeIcon(icon, 20f);
            iconWrap.Add(_icon);
            Add(iconWrap);

            _titleLabel = new Label(title ?? string.Empty) { enableRichText = false };
            _titleLabel.AddToClassList("ze-empty__title");
            Add(_titleLabel);

            _messageLabel = new Label(message ?? string.Empty) { enableRichText = false };
            _messageLabel.AddToClassList("ze-empty__message");
            _messageLabel.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
            Add(_messageLabel);

            if (!string.IsNullOrEmpty(actionLabel) && onAction != null)
            {
                _ctaButton = ZeTheme.CreateButton(actionLabel, onAction, ZeButtonVariant.Primary);
                _ctaButton.AddToClassList("ze-empty__action");
                Add(_ctaButton);
            }
        }

        public void SetContent(string title, string message = null)
        {
            _titleLabel.text = title ?? string.Empty;
            _messageLabel.text = message ?? string.Empty;
            _messageLabel.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
