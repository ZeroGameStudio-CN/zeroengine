using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    public sealed partial class MenuPage
    {
        private readonly List<Button> _tabs = new();
        private readonly List<CanvasGroup> _sections = new();
        private readonly List<List<Selectable>> _lines = new();
        private readonly List<Selectable> _footer = new();
        private readonly List<Selectable> _overlay = new();
        private readonly List<(Toggle toggle, TMP_Text word)> _switches = new();

        private void BuildForm()
        {
            float l = _style.left, r = l + _style.columnWidth;
            var heading = Text(_body, "Heading", _spec.heading, true, _style.headingSize);
            Place(heading.rectTransform, l, r, .817f, .903f);
            Rule(_body, l, r, .811f);
            Rule(_body, l, r, .739f);
            var tabWidth = (r - l) / _spec.tabs.Length;
            for (int i = 0; i < _spec.tabs.Length; i++)
            {
                int index = i;
                var tab = Action(_body, "Tab" + index, _spec.tabs[i], _style.bodySize, true, i, true);
                Place((RectTransform)tab.transform,l + tabWidth * i,l + tabWidth * (i+1),.748f,.802f);
                tab.onClick.AddListener(() => ActivateTab(index, true));
                _tabs.Add(tab);
                var group = Frame("Section" + i, _body);
                _sections.Add(group.gameObject.AddComponent<CanvasGroup>());
                _lines.Add(new List<Selectable>());
            }
            var popup = Frame("Overlay", _body);
            _fields.Add("Overlay",popup);
            Paint(popup, new Color(0,0,0,.68f),true);
            var fill = Frame("Surface",popup);
            Place(fill,l-.022f,r+.022f,.175f,.838f);
            Paint(fill,_style.Parse(_style.shadow),true);
            var counters = new int[_tabs.Count];
            int overlayIndex = 0, footerCount = Array.FindAll(_spec.rows, row=> row.tab == -1).Length;
            foreach (var row in _spec.rows)
            {
                if (row.tab == -1)
                {
                    float w = (r - l) / footerCount;
                    var b = Action(_body,row.id,row.key,_style.bodySize);
                    Place((RectTransform)b.transform, l+w*_footer.Count, l+w*(_footer.Count+1), .139f, .204f);
                    _footer.Add(b);
                    continue;
                }
                bool overlay = row.tab == -2;
                var parent = overlay ? popup : (RectTransform)_sections[row.tab].transform;
                var index = overlay ? overlayIndex++ : counters[row.tab]++;
                var height = _style.fieldHeight / 1080;
                var y = (overlay ? .786f : .711f) - index * height;
                var control = BuildField(row,parent,l,r,y,height,overlay);
                if (control != null) (overlay ? _overlay : _lines[row.tab]).Add(control);
            }
            popup.SetAsLastSibling();
            popup.gameObject.SetActive(false);
            Rule(_body,l,r,.224f);
            for (int i = 0; i < _overlay.Count; ++i)
                Link(_overlay[i],_overlay[(i+_overlay.Count-1)%_overlay.Count],_overlay[(i+1)%_overlay.Count]);
            ActivateTab(0,false);
        }

        public void ActivateTab(int index, bool selectFirst = true)
        {
            if (index < 0 || index >= _tabs.Count) return;
            ActiveTab = index;
            var active = _lines[index];
            var first = active.Count > 0 ? active[0] : _tabs[index];
            var last = active.Count > 0 ? active[active.Count-1] : _tabs[index];
            for (int i = 0; i < _tabs.Count; i++)
            {
                // Keep controls alive so an accessibility or restore request can select a different tab.
                _sections[i].alpha = index == i ? 1 : 0;
                _sections[i].blocksRaycasts = index == i;
                var targets = _lines[i];
                var entry = targets.Count > 0 ? targets[0] : _tabs[i];
                Link(_tabs[i], _footer.Count > 0 ? _footer[0] : last, entry,
                    _tabs[(i+_tabs.Count-1)%_tabs.Count], _tabs[(i+1)%_tabs.Count]);
                for (int j = 0; j < targets.Count; j++)
                    Link(targets[j],j == 0 ? _tabs[i] : targets[j-1],
                        j+1<targets.Count ? targets[j+1] : _footer.Count > 0 ? _footer[0] : _tabs[i]);
            }
            for (int i = 0; i < _footer.Count; ++i)
                Link(_footer[i],last,_tabs[index],_footer[(i+_footer.Count-1)%_footer.Count],_footer[(i+1)%_footer.Count]);
            if (selectFirst && EventSystem.current && !EventSystem.current.alreadySelecting)
                EventSystem.current.SetSelectedGameObject(first.gameObject);
        }

        private Selectable BuildField(MenuRow row, RectTransform parent, float l, float r, float y, float h, bool overlay)
        {
            if (row.kind == "action")
            {
                var button = Action(parent,row.id,row.key,_style.bodySize,overlay,row.tab);
                Place((RectTransform)button.transform,l,r,y-h,y);
                return button;
            }
            if (row.kind == "label")
            {
                var line = Text(parent, row.id, row.key, false, _style.noteSize, TextAlignmentOptions.Center);
                _labels.Add(row.id, line);
                Place(line.rectTransform,l,r,y-h,y);
                return null;
            }
            var box = Frame(row.id,parent);
            Place(box,l-.038f,r+.038f,y-h,y);
            var name = Text(box,"Name",row.key,false,_style.bodySize);
            Place(name.rectTransform,.09f,overlay ? .33f:.474f,.04f,.96f);
            Selectable control;
            if (row.kind == "dropdown")
            {
                var drop = BuildDropdown(box,overlay);
                control = drop;
                Target(drop,row.tab,false,name,drop.captionText);
            }
            else
            {
                var value = Text(box, "Value", null, false, _style.bodySize, TextAlignmentOptions.MidlineRight);
                Place(value.rectTransform, row.kind=="slider" ? .804f:.61f,.91f,.05f,.95f);
                _labels.Add(row.id,value);
                if (row.kind == "slider")
                {
                    var slider = Widget<Slider>(box);
                    slider.minValue = row.min;
                    slider.maxValue = row.max;
                    var track = Frame("Track",box);
                    Place(track,.48f,.774f,.472f,.528f);
                    Paint(track,new Color(.45f,.45f,.45f,.72f));
                    var range = Frame("Range",track);
                    var fill = Frame("Fill",range);
                    Paint(fill,Accent);
                    var thumb = Frame("Handle",track);
                    thumb.sizeDelta = new Vector2(12,12);
                    thumb.localRotation = Quaternion.Euler(0,0,45);
                    Paint(thumb,new Color(.6f,.53f,.43f));
                    slider.fillRect = fill;
                    slider.handleRect = thumb;
                    slider.direction = Slider.Direction.LeftToRight;
                    control = slider;
                }
                else
                {
                    var toggle = Widget<Toggle>(box);
                    toggle.toggleTransition = Toggle.ToggleTransition.None;
                    toggle.onValueChanged.AddListener(v=>value.text = v ? _onText : _offText);
                    _switches.Add((toggle,value));
                    control = toggle;
                }
                Target(control,row.tab,false,name,value);
            }
            _fields.Add(row.id,control);
            return control;
        }

        private string SwitchValue(bool value) =>
            _resources.Text(value ? _spec.onKey : _spec.offKey);

        private void UpdateSwitches()
        {
            // Value changes may have been applied without notification by a settings transaction.
            foreach (var entry in _switches)
            {
                if (!entry.toggle || !entry.word) continue;
                var desired = entry.toggle.isOn ? _onText : _offText;
                if (entry.word.text != desired) entry.word.text = desired;
            }
        }
        private string _onText, _offText;

        private TMP_Dropdown BuildDropdown(RectTransform parent, bool wide)
        {
            var drop = Widget<TMP_Dropdown>(parent);
            var caption = Text(parent,"Value",null,false,_style.bodySize,TextAlignmentOptions.MidlineRight);
            Place(caption.rectTransform,wide ? .34f:.475f,.907f,.04f,.96f);
            drop.captionText = caption;
            var panel = Frame("Template",parent);
            Place(panel,wide ? .12f:.28f,.938f,.04f,.04f);
            panel.pivot = new Vector2(.5f,1);
            panel.sizeDelta = new Vector2(0,303);
            Paint(panel,_style.Parse(_style.shadow),true);
            var scroll = panel.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            var viewport = Frame("Viewport",panel);
            viewport.gameObject.AddComponent<RectMask2D>();
            var content = Frame("Content",viewport);
            Place(content,0,1,1,1);
            content.pivot = new Vector2(.5f,1);
            content.sizeDelta = new Vector2(0,57);
            var item = Frame("Item",content);
            Place(item,0,1,0,0);
            item.sizeDelta = new Vector2(0,55);
            item.anchoredPosition = new Vector2(0,28);
            var tile = Widget<Toggle>(item);
            tile.targetGraphic.color = Color.white;
            tile.transition = Selectable.Transition.ColorTint;
            var color = ColorBlock.defaultColorBlock;
            color.normalColor = _style.Parse(_style.shadow);
            color.selectedColor = color.highlightedColor = Color.Lerp(Ink, Accent, .38f);
            color.pressedColor = Color.Lerp(Ink, Accent, .47f);
            tile.colors = color;
            var indexMark = Frame("Selected",item);
            Place(indexMark,0,.013f,.12f,.88f);
            tile.graphic = Paint(indexMark,Accent);
            var itemLabel = Text(item, "ItemLabel",null,false,_style.bodySize);
            Place(itemLabel.rectTransform,.044f,.96f,.025f,.975f);
            scroll.content = content;
            scroll.viewport = viewport;
            drop.template = panel;
            drop.itemText = itemLabel;
            drop.ClearOptions();
            panel.gameObject.SetActive(false);
            return drop;
        }
    }
}
