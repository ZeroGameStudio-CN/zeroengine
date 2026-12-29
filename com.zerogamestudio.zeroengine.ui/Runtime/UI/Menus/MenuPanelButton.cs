using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    /// <summary>Works on pooled and cloned rows. The owning page is resolved from the current parent.</summary>
    [DisallowMultipleComponent]
    internal sealed class MenuPanelButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler
    {
        [SerializeField] private RawImage _brush;
        private MenuPage _page;
        private Button _button;
        private TMP_Text _caption;
        private bool _hover, _current, _selected;
        private int _mode = -1;

        internal void SetTheme(MenuPage page)
        {
            _page = page;
            _button = GetComponent<Button>();
            var labels = GetComponentsInChildren<TMP_Text>(true);
            _caption = labels.Length == 1 ? labels[0] : null;
            if (!_caption) return; // Composite/tinted icons keep authored controls.
            if (!_brush)
            {
                var rect = UIRuntimeObjectFactory.CreateFallbackRectChild("FocusBrush",transform);
                rect.SetAsFirstSibling();
                rect.gameObject.layer = gameObject.layer;
                rect.anchorMin = new Vector2(-.018f,.025f);
                rect.anchorMax = new Vector2(1.018f,.975f);
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                _brush = rect.gameObject.AddComponent<RawImage>();
                _brush.raycastTarget = false;
            }
            _brush.texture = page.SelectionTexture;
            _button.transition = Selectable.Transition.None;
            if (_button.targetGraphic && _button.targetGraphic.gameObject == gameObject)
                _button.targetGraphic.color = Color.clear;
            Refresh();
        }

        public void OnPointerEnter(PointerEventData _) { _hover = true; Refresh(); }
        public void OnPointerExit(PointerEventData _) { _hover = false; Refresh(); }
        public void OnSelect(BaseEventData _) { _selected = true; Refresh(); }
        public void OnDeselect(BaseEventData _) { _selected = false; Refresh(); }

        internal void SetCurrent(bool value)
        {
            if (_current == value) return;
            _current = value;
            Refresh();
        }

        private void OnEnable()
        {
            if (!_button && GetComponentInParent<MenuPage>(true) is { } page) SetTheme(page);
            Refresh();
        }

        private void OnDisable() { _hover = _selected = false; _mode = -1; }
        internal void Refresh() { _mode = -1; LateUpdate(); }

        private void LateUpdate()
        {
            if (!_page || !_button || !_caption) return;
            bool enabledButton = _button.IsInteractable();
            bool focus = enabledButton && (_page.PointerActive ? _hover : _selected);
            int mode = !enabledButton ? 0 : focus ? 1 : _current ? 2 : 3;
            if (_mode == mode) return;
            _mode = mode;
            _page.StyleButton(_button, _brush, _caption, focus, _current);
        }
    }
}
