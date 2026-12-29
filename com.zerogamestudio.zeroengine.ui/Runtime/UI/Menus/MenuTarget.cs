using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    [DisallowMultipleComponent]
    internal sealed class MenuTarget : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler
    {
        private MenuPage _page;
        private Selectable _control;
        private TMP_Text[] _words;
        private Color[] _normal;
        private RawImage _mark;
        private Graphic _range;
        private Graphic _handle;
        private int _state = -1;
        private int _tab;
        private bool _tabButton;

        public void OnPointerEnter(PointerEventData e)
        {
            if (_control && _control.IsInteractable()) _page.Hover = this;
        }

        public void OnPointerExit(PointerEventData e)
        {
            if (_page && _page.Hover == this) _page.Hover = null;
        }

        public void OnSelect(BaseEventData e)
        {
            if (_page && _tab >= 0 && !_tabButton) _page.ActivateTab(_tab, false);
        }

        internal void Bind(MenuPage page, Selectable control, RawImage mark, int tab, bool tabButton, TMP_Text[] words)
        {
            _page = page;
            _control = control;
            _mark = mark;
            _tab = tab;
            _tabButton = tabButton;
            _words = words;
            if (control is Slider slider)
            {
                _range = slider.fillRect.GetComponent<Graphic>();
                _handle = slider.handleRect.GetComponent<Graphic>();
            }
            _normal = new Color[words.Length];
            for (int i = 0; i < words.Length; i++) _normal[i] = words[i].color;
            control.transition = Selectable.Transition.None;
        }

        private void OnDisable()
        {
            if (_page && _page.Hover == this) _page.Hover = null;
            _state = -1;
        }

        internal void Draw(GameObject selected)
        {
            if (!_control || !isActiveAndEnabled) return;
            bool enabledControl = _control.IsInteractable();
            var over = _page.Hover == this && _page.PointerActive;
            var focus = enabledControl && (over || (selected == gameObject && (!_page.PointerActive || !_page.Hover)));
            var state = !enabledControl ? 0 : focus ? 1 : _tabButton && _tab == _page.ActiveTab ? 2 : 3;
            if (_state == state) return;
            _state = state;
            if (_mark) _mark.enabled = focus;
            if (_range) _range.color = focus ? _page.Ink : _page.Accent;
            if (_handle) _handle.color = focus ? _page.Ink : _page.Accent;
            for (var i = 0; i < _words.Length; i++)
            {
                if (!_words[i]) continue;
                var c = focus ? _page.Ink : state == 2 ? _page.Accent : _normal[i];
                if (!enabledControl) c.a *= .54f;
                _words[i].color = c;
            }
        }
    }
}
