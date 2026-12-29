using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    public sealed partial class MenuPage
    {
        private int _summaryMask = -1;
        private RectTransform _panel;
        private readonly List<TMP_Text> _panelLabels = new();
        private readonly List<MenuPanelButton> _panelButtons = new();

        private void BuildSplash()
        {
            var heading = Text(_body, "Title", _spec.heading, true, _style.headingSize * 1.8f, TextAlignmentOptions.Center);
            heading.color = Ink;
            Place(heading.rectTransform, .16f, .84f, .75f, .94f);
            _labels.Add("Title", heading);
            var message = Text(_body, "Message", _spec.message, false, _style.bodySize, TextAlignmentOptions.Center);
            Place(message.rectTransform, .18f, .82f, .115f, .20f);
            _labels.Add("Message", message);
            Rule(_body, .44f, .56f, .108f);
        }

        private void BuildSummary()
        {
            var heading = Text(_body, "Heading", _spec.heading, true, _style.headingSize * 1.23f, TextAlignmentOptions.Center);
            Place(heading.rectTransform, .12f, .88f, .62f, .73f);
            _labels.Add("Heading", heading);
            Rule(_body, .399f, .601f, .59f);
            var message = Text(_body, "Message", _spec.message, false, _style.bodySize, TextAlignmentOptions.Center);
            message.textWrappingMode = TextWrappingModes.Normal;
            Place(message.rectTransform, .226f, .774f, .421f, .562f);
            _labels.Add("Message", message);
            foreach (var row in _spec.rows)
                _commands.Add(Action(_body, row.id, row.key, _style.itemSize));
            ArrangeSummary();
            UpdateCommands();
        }

        private void ArrangeSummary()
        {
            int count = 0, mask = 0;
            foreach (var b in _commands)
            {
                bool visible = b && b.gameObject.activeSelf;
                if (visible) ++count;
                mask = unchecked(mask * 31 + (visible ? 1 : 0));
            }
            if (_summaryMask == mask) return;
            _summaryMask = mask;
            if (count == 0) return;
            float width = Mathf.Min(.206f, .86f / count);
            float left = .5f - count * width * .5f;
            foreach (var b in _commands)
            {
                if (!b || !b.gameObject.activeSelf) continue;
                Place((RectTransform)b.transform, left + .008f, left + width - .008f, .296f, .373f);
                left += width;
            }
        }

        private void BuildNotice()
        {
            var box = Frame("Notice", _body);
            _fields.Add("Content", box.gameObject.AddComponent<CanvasGroup>());
            Place(box,.315f,.685f,.811f,.9f);
            var shadow = _style.Parse(_style.shadow);
            shadow.a = .95f;
            Paint(box, shadow);
            Rule(box,.045f,.955f,.98f);
            Rule(box,.045f,.955f,.02f);
            var message = Text(box, "Message", null, false, _style.bodySize, TextAlignmentOptions.Center);
            Place(message.rectTransform, .12f, .88f, .08f, .92f);
            message.textWrappingMode = TextWrappingModes.Normal;
            _labels.Add("Message", message);
            var icon = Frame("Icon",box);
            Place(icon,.026f,.108f,.19f,.81f);
            var image = Paint(icon, Color.white);
            image.preserveAspect = true;
            image.gameObject.SetActive(false);
            _fields.Add("Icon", image);
        }

        // An authored business layout keeps its controls, anchors and serialized callbacks.
        // One parent is responsible for stack visibility and the sibling order of the original content.
        private void BuildPanel()
        {
            _panel = transform.Find(_spec.panelPath) as RectTransform;
            if (!_panel || _panel == _body) throw new InvalidOperationException($"Missing menu panel '{_spec.panelPath}'.");
            while (transform.childCount > 1)
            {
                var t = transform.GetChild(0);
                if (t == _body) throw new InvalidOperationException("Unexpected prefab content after the menu surface.");
                t.SetParent(_body, false);
            }
            if (_panel.TryGetComponent<Image>(out var surface))
            {
                surface.sprite = null;
                surface.color = Color.clear;
                surface.raycastTarget = true;
            }
            var plate = Frame("PanelArt",_panel);
            plate.SetAsFirstSibling();
            plate.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var art = plate.gameObject.AddComponent<MenuPanelArt>();
            art.raycastTarget = false;
            art.Set(_style);
            foreach (var image in _panel.GetComponentsInChildren<Image>(true))
            {
                if (!image || image.transform == _panel || image.TryGetComponent<Selectable>(out _)
                    || image.TryGetComponent<Mask>(out _) || image.sprite || image.color.a < .01f) continue;
                // Preserve illustrations, masks, icon tints, and runtime status fills.
                if (image.type != Image.Type.Simple || image.rectTransform.sizeDelta.x > 0 && image.rectTransform.sizeDelta.y > 0) continue;
                if (image.transform.parent != _panel && !image.TryGetComponent<ScrollRect>(out _)) continue;
                image.color = new Color(Ink.r, Ink.g, Ink.b, .72f);
            }
            foreach (var button in _panel.GetComponentsInChildren<Button>(true))
            {
                if (!button.TryGetComponent<MenuPanelButton>(out var control))
                    control = button.gameObject.AddComponent<MenuPanelButton>();
                control.SetTheme(this);
            }
        }

        internal void StyleButton(Button button, Graphic fill, TMP_Text label, bool focused, bool current)
        {
            if (!button) return;
            if (fill)
            {
                var color = focused ? _paper : current ? Accent : _style.Parse(_style.shadow);
                color.a = focused ? 1 : current ? .16f : .24f;
                fill.color = color;
            }
            if (label) label.color = !button.IsInteractable()
                ? _secondary * new Color(1,1,1,.5f) : focused ? Ink : current ? Accent : _foreground;
        }

        internal Texture SelectionTexture => _resources.Selection;

        private void RefreshPanel()
        {
            if (!_panel) return;
            _panel.GetComponentsInChildren(true, _panelLabels);
            foreach (var word in _panelLabels)
            {
                if (!word) continue;
                bool heading = word.fontSizeMax >= _style.itemSize && word.rectTransform.parent == _panel;
                var face = _resources.Font(heading);
                if (face && word.font != face) word.font = face;
                if (heading) word.color = Accent;
            }
            _panel.GetComponentsInChildren(true, _panelButtons);
            foreach (var button in _panelButtons) if (button) button.Refresh();
        }

        /// <summary>Marks a logical selection, independent of the current pointer or navigation focus.</summary>
        public static void SetCurrent(Selectable control, bool current)
        {
            if (control && control.TryGetComponent<MenuPanelButton>(out var marker)) marker.SetCurrent(current);
        }
    }
}
