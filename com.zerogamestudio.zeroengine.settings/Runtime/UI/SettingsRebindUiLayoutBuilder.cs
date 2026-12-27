using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using static ZeroEngine.PlayerSettings.UI.SettingsUiElements;

namespace ZeroEngine.PlayerSettings.UI
{
    public sealed class SettingsRebindUiShell
    {
        internal SettingsRebindUiShell(
            RectTransform root,
            RectTransform deviceTabs,
            RectTransform viewport,
            RectTransform rows,
            RectTransform footer,
            ScrollRect scrollRect,
            Text statusText)
        {
            Root = root;
            DeviceTabs = deviceTabs;
            Viewport = viewport;
            Rows = rows;
            Footer = footer;
            ScrollRect = scrollRect;
            StatusText = statusText;
        }

        public RectTransform Root { get; }
        public RectTransform DeviceTabs { get; }
        public RectTransform Viewport { get; }
        public RectTransform Rows { get; }
        public RectTransform Footer { get; }
        public ScrollRect ScrollRect { get; }
        public Text StatusText { get; }
    }

    public sealed class SettingsRebindUiRow
    {
        internal SettingsRebindUiRow(
            RectTransform root,
            Button bindingButton,
            Text bindingText,
            Button resetButton)
        {
            Root = root;
            BindingButton = bindingButton;
            BindingText = bindingText;
            ResetButton = resetButton;
        }

        public RectTransform Root { get; }
        public Button BindingButton { get; }
        public Text BindingText { get; }
        public Button ResetButton { get; }
    }

    public sealed class SettingsRebindUiLayoutBuilder
    {
        private const float RowHeight = 56f;
        private const float LabelInset = 8f;
        private readonly RectTransform _host;
        private readonly SettingsUiStyle _style;

        public SettingsRebindUiLayoutBuilder(
            RectTransform host,
            Font fallbackFont = null,
            SettingsUiTheme theme = null)
            : this(
                host,
                theme != null
                    ? theme.Resolve(fallbackFont)
                    : SettingsUiStyle.CreateFallback(fallbackFont))
        {
        }

        public SettingsRebindUiLayoutBuilder(RectTransform host, SettingsUiStyle style)
        {
            _host = host != null ? host : throw new ArgumentNullException(nameof(host));
            _style = style ?? throw new ArgumentNullException(nameof(style));
            _style.Font = SettingsUiStyle.ResolveFont(_style.Font);
        }

        public SettingsRebindUiShell BuildShell(
            string title,
            string status)
        {
            RectTransform root = CreateStretchRect(
                "Rebind UI",
                _host,
                Vector2.zero,
                Vector2.zero);
            Image panel = root.gameObject.AddComponent<Image>();
            ApplyImage(panel, _style.PanelSprite, _style.PanelColor, false);

            CreateText(
                _style.Font,
                "Rebind Title",
                root,
                title,
                28,
                _style.TextColor,
                TextAnchor.MiddleCenter,
                new Vector2(0f, 1f),
                Vector2.one,
                new Vector2(12f, -62f),
                new Vector2(-12f, -12f),
                FontStyle.Bold);
            Text statusText = CreateText(
                _style.Font,
                "Rebind Status",
                root,
                status,
                14,
                _style.MutedTextColor,
                TextAnchor.MiddleCenter,
                new Vector2(0f, 1f),
                Vector2.one,
                new Vector2(12f, -94f),
                new Vector2(-12f, -64f));

            RectTransform deviceTabs = CreateAnchoredRect(
                "Rebind Device Tabs",
                root,
                new Vector2(0f, 1f),
                Vector2.one,
                new Vector2(0.5f, 1f),
                new Vector2(0f, -102f),
                new Vector2(-24f, 40f));
            HorizontalLayoutGroup tabsLayout =
                deviceTabs.gameObject.AddComponent<HorizontalLayoutGroup>();
            ConfigureHorizontalLayout(tabsLayout, 8f);

            RectTransform viewport = CreateStretchRect(
                "Binding Rows Viewport",
                root,
                new Vector2(12f, 72f),
                new Vector2(-12f, -150f));
            Image viewportImage = viewport.gameObject.AddComponent<Image>();
            viewportImage.color = Color.clear;
            viewportImage.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();

            RectTransform rows = CreateAnchoredRect(
                "Binding Rows",
                viewport,
                new Vector2(0f, 1f),
                Vector2.one,
                new Vector2(0.5f, 1f),
                Vector2.zero,
                Vector2.zero);
            VerticalLayoutGroup rowsLayout =
                rows.gameObject.AddComponent<VerticalLayoutGroup>();
            rowsLayout.padding = new RectOffset(8, 8, 8, 8);
            rowsLayout.spacing = 8f;
            rowsLayout.childAlignment = TextAnchor.UpperCenter;
            rowsLayout.childControlWidth = true;
            rowsLayout.childControlHeight = true;
            rowsLayout.childForceExpandWidth = true;
            rowsLayout.childForceExpandHeight = false;
            ContentSizeFitter rowsFitter = rows.gameObject.AddComponent<ContentSizeFitter>();
            rowsFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            rowsFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ScrollRect scrollRect = viewport.gameObject.AddComponent<ScrollRect>();
            scrollRect.content = rows;
            scrollRect.viewport = viewport;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 32f;
            viewport.gameObject.AddComponent<SettingsUiSelectionScroller>()
                .Initialize(scrollRect);

            RectTransform footer = CreateAnchoredRect(
                "Rebind Footer",
                root,
                Vector2.zero,
                new Vector2(1f, 0f),
                new Vector2(0.5f, 0f),
                new Vector2(0f, 10f),
                new Vector2(-24f, 50f));
            HorizontalLayoutGroup footerLayout =
                footer.gameObject.AddComponent<HorizontalLayoutGroup>();
            ConfigureHorizontalLayout(footerLayout, 12f);

            return new SettingsRebindUiShell(
                root,
                deviceTabs,
                viewport,
                rows,
                footer,
                scrollRect,
                statusText);
        }

        public Button CreateDeviceTab(
            SettingsRebindUiShell shell,
            string name,
            string label)
        {
            if (shell == null)
            {
                throw new ArgumentNullException(nameof(shell));
            }

            Button button = CreateButton(_style, LabelInset, name, shell.DeviceTabs, label, false);
            LayoutElement layout = button.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = 96f;
            layout.flexibleWidth = 1f;
            return button;
        }

        public SettingsRebindUiRow CreateBindingRow(
            SettingsRebindUiShell shell,
            string name,
            string actionLabel,
            string resetLabel)
        {
            if (shell == null)
            {
                throw new ArgumentNullException(nameof(shell));
            }

            RectTransform row = CreateAnchoredRect(
                $"{name} Rebind Row",
                shell.Rows,
                new Vector2(0f, 1f),
                Vector2.one,
                new Vector2(0.5f, 1f),
                Vector2.zero,
                new Vector2(0f, RowHeight));
            Image rowImage = row.gameObject.AddComponent<Image>();
            ApplyImage(rowImage, _style.RowSprite, _style.RowColor, false);
            LayoutElement rowElement = row.gameObject.AddComponent<LayoutElement>();
            rowElement.minHeight = 48f;
            rowElement.preferredHeight = RowHeight;
            rowElement.flexibleWidth = 1f;

            HorizontalLayoutGroup rowLayout =
                row.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(10, 10, 6, 6);
            rowLayout.spacing = 8f;
            rowLayout.childAlignment = TextAnchor.MiddleCenter;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            Text action = CreateText(
                _style.Font,
                $"{name} Action Label",
                row,
                actionLabel,
                16,
                _style.TextColor,
                TextAnchor.MiddleLeft,
                Vector2.zero,
                Vector2.one,
                new Vector2(8f, 0f),
                new Vector2(-8f, 0f));
            LayoutElement actionLayout = action.gameObject.AddComponent<LayoutElement>();
            actionLayout.minWidth = 120f;
            actionLayout.flexibleWidth = 1.2f;

            Button bindingButton = CreateButton(
                _style, LabelInset,
                $"{name} Binding",
                row,
                string.Empty,
                false);
            LayoutElement bindingLayout =
                bindingButton.gameObject.AddComponent<LayoutElement>();
            bindingLayout.minWidth = 140f;
            bindingLayout.flexibleWidth = 1f;

            Button resetButton = CreateButton(
                _style, LabelInset,
                $"{name} Reset Binding",
                row,
                resetLabel,
                false);
            LayoutElement resetLayout =
                resetButton.gameObject.AddComponent<LayoutElement>();
            resetLayout.minWidth = 72f;
            resetLayout.preferredWidth = 80f;
            resetLayout.flexibleWidth = 0f;

            return new SettingsRebindUiRow(
                row,
                bindingButton,
                bindingButton.GetComponentInChildren<Text>(),
                resetButton);
        }

        public Button CreateFooterButton(
            SettingsRebindUiShell shell,
            string name,
            string label,
            bool primary)
        {
            if (shell == null)
            {
                throw new ArgumentNullException(nameof(shell));
            }

            Button button = CreateButton(_style, LabelInset, name, shell.Footer, label, primary);
            LayoutElement layout = button.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = 120f;
            layout.flexibleWidth = 1f;
            return button;
        }

        public static void Rebuild(
            SettingsRebindUiShell shell,
            IReadOnlyList<SettingsRebindUiRow> rows = null)
        {
            if (shell == null)
            {
                return;
            }

            Canvas.ForceUpdateCanvases();
            if (rows != null)
            {
                foreach (SettingsRebindUiRow row in rows)
                {
                    if (row != null)
                    {
                        LayoutRebuilder.ForceRebuildLayoutImmediate(row.Root);
                    }
                }
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(shell.Rows);
            LayoutRebuilder.ForceRebuildLayoutImmediate(shell.DeviceTabs);
            LayoutRebuilder.ForceRebuildLayoutImmediate(shell.Footer);
            LayoutRebuilder.ForceRebuildLayoutImmediate(shell.Root);
            Canvas.ForceUpdateCanvases();
        }
    }
}
