using System;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Semantic inline banner (Info / Success / Warning / Danger) with vector icon,
    /// optional inline action button, and optional dismiss button.
    /// </summary>
    public sealed class ZeNoticeBanner : VisualElement
    {
        private readonly ZeIcon _icon;
        private readonly Label _titleLabel;
        private readonly Label _messageLabel;
        private readonly VisualElement _actions;

        public const float StackedThresholdWidth = 440f;

        public ZeNoticeBanner(
            string title,
            string message = null,
            ZeTone tone = ZeTone.Info,
            string actionLabel = null,
            Action onAction = null,
            bool dismissible = false)
        {
            AddToClassList("ze-banner");
            ZeTheme.AttachContainerScope(this, StackedThresholdWidth, "ze-banner--stacked");

            _icon = new ZeIcon(ResolveIcon(tone), 16f);
            _icon.AddToClassList("ze-banner__icon");
            Add(_icon);

            var body = new VisualElement();
            body.AddToClassList("ze-banner__body");

            _titleLabel = new Label(title ?? string.Empty) { enableRichText = false };
            _titleLabel.AddToClassList("ze-banner__title");
            body.Add(_titleLabel);

            _messageLabel = new Label(message ?? string.Empty) { enableRichText = false };
            _messageLabel.AddToClassList("ze-banner__message");
            _messageLabel.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
            body.Add(_messageLabel);

            Add(body);

            _actions = new VisualElement();
            _actions.AddToClassList("ze-banner__actions");
            if (!string.IsNullOrEmpty(actionLabel) && onAction != null)
                _actions.Add(ZeTheme.CreateButton(actionLabel, onAction, ZeButtonVariant.Secondary, small: true));

            if (dismissible)
            {
                var close = new Button(() => style.display = DisplayStyle.None) { tooltip = "关闭提示" };
                close.AddToClassList("ze-search__clear");
                close.Add(new ZeIcon(ZeIconType.Close, 12f));
                _actions.Add(close);
            }

            if (_actions.childCount > 0) Add(_actions);

            SetTone(tone);
        }

        public void SetTone(ZeTone tone)
        {
            ZeTheme.ApplyToneModifier(this, "ze-banner", tone);
            _icon.Icon = ResolveIcon(tone);
        }

        public void SetContent(string title, string message = null)
        {
            _titleLabel.text = title ?? string.Empty;
            _messageLabel.text = message ?? string.Empty;
            _messageLabel.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private static ZeIconType ResolveIcon(ZeTone tone) => tone switch
        {
            ZeTone.Success => ZeIconType.Success,
            ZeTone.Warning => ZeIconType.Warning,
            ZeTone.Danger => ZeIconType.Error,
            _ => ZeIconType.Info
        };
    }
}
