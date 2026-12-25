using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Favorites.Editor
{
    /// <summary>
    /// Lightweight Precision Studio modal utility window for creating/renaming groups,
    /// setting personal aliases/notes, and choosing Morandi color tags.
    /// </summary>
    internal sealed class FavoritesPromptWindow : EditorWindow
    {
        private string _heading;
        private string _primaryLabel;
        private string _primaryValue;
        private string _primaryPlaceholder;
        private string _secondaryLabel;
        private string _secondaryValue;
        private bool _showColorSwatches;
        private FavoriteColorTag _selectedColor;
        private Action<string, string, FavoriteColorTag> _onConfirm;

        private TextField _primaryField;
        private TextField _secondaryField;
        private Button[] _swatchButtons;

        public static void OpenGroupEditor(
            string windowTitle,
            string initialName,
            FavoriteColorTag initialColor,
            Action<string, FavoriteColorTag> onConfirm)
        {
            OpenInternal(
                windowTitle,
                primaryLabel: "分组名称",
                primaryValue: initialName ?? string.Empty,
                primaryPlaceholder: "例如：Boss · 天照 / UI 常用组件",
                secondaryLabel: null,
                secondaryValue: null,
                showColors: true,
                initialColor: initialColor,
                onConfirm: (name, _, color) => onConfirm?.Invoke(name, color));
        }

        public static void OpenAliasEditor(
            string originalName,
            string initialAlias,
            string initialNote,
            FavoriteColorTag initialColor,
            Action<string, string, FavoriteColorTag> onConfirm)
        {
            OpenInternal(
                "编辑收藏信息",
                primaryLabel: $"个人别名（留空恢复原名：{originalName}）",
                primaryValue: initialAlias ?? string.Empty,
                primaryPlaceholder: originalName,
                secondaryLabel: "备注（可选）",
                secondaryValue: initialNote ?? string.Empty,
                showColors: true,
                initialColor: initialColor,
                onConfirm: onConfirm);
        }

        private static void OpenInternal(
            string title,
            string primaryLabel,
            string primaryValue,
            string primaryPlaceholder,
            string secondaryLabel,
            string secondaryValue,
            bool showColors,
            FavoriteColorTag initialColor,
            Action<string, string, FavoriteColorTag> onConfirm)
        {
            var win = CreateInstance<FavoritesPromptWindow>();
            win.titleContent = new GUIContent(title);
            win._heading = title;
            win._primaryLabel = primaryLabel;
            win._primaryValue = primaryValue;
            win._primaryPlaceholder = primaryPlaceholder;
            win._secondaryLabel = secondaryLabel;
            win._secondaryValue = secondaryValue;
            win._showColorSwatches = showColors;
            win._selectedColor = initialColor;
            win._onConfirm = onConfirm;

            float height = 130f;
            if (!string.IsNullOrEmpty(secondaryLabel)) height += 54f;
            if (showColors) height += 48f;
            win.minSize = new Vector2(340f, height);
            win.maxSize = new Vector2(460f, height + 20f);
            win.ShowModalUtility();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            FavoritesUiResources.AttachStyles(root);

            var dialog = new VisualElement();
            dialog.AddToClassList("ze-fav-dialog");

            var label1 = new Label(_primaryLabel ?? string.Empty) { enableRichText = false };
            label1.AddToClassList("ze-fav-dialog__label");
            dialog.Add(label1);

            _primaryField = new TextField { value = _primaryValue ?? string.Empty };
            _primaryField.tooltip = _primaryPlaceholder ?? string.Empty;
            _primaryField.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            dialog.Add(_primaryField);

            if (!string.IsNullOrEmpty(_secondaryLabel))
            {
                var label2 = new Label(_secondaryLabel) { enableRichText = false };
                label2.AddToClassList("ze-fav-dialog__label");
                label2.style.marginTop = 8;
                dialog.Add(label2);

                _secondaryField = new TextField { value = _secondaryValue ?? string.Empty };
                _secondaryField.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
                dialog.Add(_secondaryField);
            }

            if (_showColorSwatches)
            {
                var colorLabel = new Label("分组 / 条目色标") { enableRichText = false };
                colorLabel.AddToClassList("ze-fav-dialog__label");
                colorLabel.style.marginTop = 8;
                dialog.Add(colorLabel);

                var row = new VisualElement();
                row.AddToClassList("ze-fav-dialog__swatches");
                var values = (FavoriteColorTag[])Enum.GetValues(typeof(FavoriteColorTag));
                _swatchButtons = new Button[values.Length];
                bool isDark = !ZeTheme.IsLight(root);

                for (int i = 0; i < values.Length; i++)
                {
                    var tag = values[i];
                    var btn = new Button(() => SelectColor(tag))
                    {
                        tooltip = FavoritesUiResources.GetColorDisplayName(tag)
                    };
                    btn.AddToClassList("ze-fav-swatch");
                    btn.style.backgroundColor = FavoritesUiResources.GetMorandiColor(tag, isDark);
                    btn.EnableInClassList("ze-fav-swatch--active", tag == _selectedColor);
                    _swatchButtons[i] = btn;
                    row.Add(btn);
                }

                dialog.Add(row);
            }

            var actions = new VisualElement();
            actions.AddToClassList("ze-fav-dialog__actions");
            actions.Add(ZeTheme.CreateButton("取消", Close, ZeButtonVariant.Secondary, small: true));
            actions.Add(ZeTheme.CreateButton("确定", Confirm, ZeButtonVariant.Primary, small: true));
            dialog.Add(actions);

            root.Add(dialog);
            root.schedule.Execute(() =>
            {
                _primaryField.Focus();
                _primaryField.SelectAll();
            });
        }

        private void SelectColor(FavoriteColorTag tag)
        {
            _selectedColor = tag;
            if (_swatchButtons == null) return;
            var values = (FavoriteColorTag[])Enum.GetValues(typeof(FavoriteColorTag));
            for (int i = 0; i < values.Length && i < _swatchButtons.Length; i++)
                _swatchButtons[i].EnableInClassList("ze-fav-swatch--active", values[i] == tag);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                Confirm();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.Escape)
            {
                Close();
                evt.StopPropagation();
            }
        }

        private void Confirm()
        {
            var cb = _onConfirm;
            _onConfirm = null;
            string p = _primaryField?.value?.Trim() ?? string.Empty;
            string s = _secondaryField?.value?.Trim() ?? string.Empty;
            var c = _selectedColor;
            Close();
            cb?.Invoke(p, s, c);
        }
    }
}
