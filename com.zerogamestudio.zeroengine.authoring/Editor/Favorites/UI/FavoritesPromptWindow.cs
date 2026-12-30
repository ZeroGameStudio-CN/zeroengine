using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Favorites.Editor
{
    internal sealed class FavoritesPromptWindow : EditorWindow
    {
        private string _primaryLabel, _primaryValue, _primaryPlaceholder, _secondaryLabel, _secondaryValue;
        private FavoriteColorTag _selectedColor;
        private Action<string, string, FavoriteColorTag> _onConfirm;
        private TextField _primaryField, _secondaryField;
        private Button[] _swatchButtons;

        public static void OpenGroupEditor(string windowTitle, string initialName, FavoriteColorTag initialColor, Action<string, FavoriteColorTag> onConfirm) =>
            OpenInternal(windowTitle, "分组名称", initialName, "例如：Boss · 天照 / UI 常用组件", null, null, initialColor, (n, _, c) => onConfirm?.Invoke(n, c));

        public static void OpenAliasEditor(string originalName, string initialAlias, string initialNote, FavoriteColorTag initialColor, Action<string, string, FavoriteColorTag> onConfirm) =>
            OpenInternal("编辑收藏信息", $"个人别名（留空恢复原名：{originalName}）", initialAlias, originalName, "备注（可选）", initialNote, initialColor, onConfirm);

        private static void OpenInternal(string title, string pLabel, string pVal, string pHint, string sLabel, string sVal, FavoriteColorTag color, Action<string, string, FavoriteColorTag> onConfirm)
        {
            var win = CreateInstance<FavoritesPromptWindow>();
            win.titleContent = new GUIContent(title);
            win._primaryLabel = pLabel; win._primaryValue = pVal ?? string.Empty; win._primaryPlaceholder = pHint ?? string.Empty;
            win._secondaryLabel = sLabel; win._secondaryValue = sVal ?? string.Empty;
            win._selectedColor = color; win._onConfirm = onConfirm;
            float h = 178f + (!string.IsNullOrEmpty(sLabel) ? 54f : 0f);
            win.minSize = new Vector2(340f, h); win.maxSize = new Vector2(460f, h + 20f);
            win.ShowModalUtility();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            FavoritesUiResources.AttachStyles(root);

            var dialog = new VisualElement();
            dialog.AddToClassList("ze-fav-dialog");
            dialog.Add(MakeLabel(_primaryLabel));
            _primaryField = new TextField { value = _primaryValue ?? string.Empty, tooltip = _primaryPlaceholder ?? string.Empty };
            _primaryField.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            dialog.Add(_primaryField);

            if (!string.IsNullOrEmpty(_secondaryLabel))
            {
                var l2 = MakeLabel(_secondaryLabel); l2.style.marginTop = 8;
                dialog.Add(l2);
                _secondaryField = new TextField { value = _secondaryValue ?? string.Empty };
                _secondaryField.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
                dialog.Add(_secondaryField);
            }

            var cl = MakeLabel("分组 / 条目色标"); cl.style.marginTop = 8;
            dialog.Add(cl);
            var row = new VisualElement();
            row.AddToClassList("ze-fav-dialog__swatches");
            var values = (FavoriteColorTag[])Enum.GetValues(typeof(FavoriteColorTag));
            _swatchButtons = new Button[values.Length];
            bool isDark = !ZeTheme.IsLight(root);
            for (int i = 0; i < values.Length; i++)
            {
                var tag = values[i];
                var btn = new Button(() => SelectColor(tag)) { tooltip = FavoritesUiResources.GetColorDisplayName(tag) };
                btn.AddToClassList("ze-fav-swatch");
                btn.style.backgroundColor = FavoritesUiResources.GetMorandiColor(tag, isDark);
                btn.EnableInClassList("ze-fav-swatch--active", tag == _selectedColor);
                _swatchButtons[i] = btn;
                row.Add(btn);
            }
            dialog.Add(row);

            var actions = new VisualElement();
            actions.AddToClassList("ze-fav-dialog__actions");
            actions.Add(ZeTheme.CreateButton("取消", Close, ZeButtonVariant.Secondary, small: true));
            actions.Add(ZeTheme.CreateButton("确定", Confirm, ZeButtonVariant.Primary, small: true));
            dialog.Add(actions);

            root.Add(dialog);
            root.schedule.Execute(() => { _primaryField.Focus(); _primaryField.SelectAll(); });
        }

        private static Label MakeLabel(string text)
        {
            var l = new Label(text ?? string.Empty) { enableRichText = false };
            l.AddToClassList("ze-fav-dialog__label");
            return l;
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
            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) { Confirm(); evt.StopPropagation(); }
            else if (evt.keyCode == KeyCode.Escape) { Close(); evt.StopPropagation(); }
        }

        private void Confirm()
        {
            var cb = _onConfirm; _onConfirm = null;
            string p = _primaryField?.value?.Trim() ?? string.Empty, s = _secondaryField?.value?.Trim() ?? string.Empty;
            var c = _selectedColor;
            Close();
            cb?.Invoke(p, s, c);
        }
    }
}
