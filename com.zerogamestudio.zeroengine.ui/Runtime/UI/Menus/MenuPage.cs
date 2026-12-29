using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    /// <summary>Single owner of a catalog-built page, view-local navigation and presentation.</summary>
    [DisallowMultipleComponent]
    public sealed partial class MenuPage : MonoBehaviour
    {
        private readonly Dictionary<string, Component> _fields = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TextMeshProUGUI> _labels = new(StringComparer.Ordinal);
        private readonly List<MenuTarget> _targets = new();
        private readonly List<(TextMeshProUGUI label, string key, bool display)> _copy = new();
        private readonly List<Selectable> _commands = new();
        private UIViewBase _view;
        private UIManager _manager;
        private IMenuResources _resources;
        private MenuScreen _spec;
        private MenuStyle _style;
        private RectTransform _body;
        private CanvasGroup _visibility;
        private TextMeshProUGUI _hints;
        private Color _foreground, _secondary, _paper;
        private int _activeMask = -1;
        private bool _constructed;
        private RawImage _background;
        private RectTransform _pulse;
        private Dictionary<string, TextMeshProUGUI> _sources;
        private Dictionary<string, Button> _authoredButtons;

        internal Color Ink { get; private set; }
        internal Color Accent { get; private set; }
        internal MenuTarget Hover { get; set; }
        internal bool PointerActive { get; private set; }
        public string Id => _spec.id;
        public int ActiveTab { get; private set; }
        public T Control<T>(string id) where T : Component => _fields.TryGetValue(id, out var field) && field is T typed
            ? typed : throw new ArgumentException($"Missing {typeof(T).Name} menu field '{id}' on {Id}.");
        public TextMeshProUGUI Label(string id) => _labels.TryGetValue(id, out var label)
            ? label : throw new ArgumentException($"Missing text '{id}' on {Id}.");

        public void BindText(string id, string key)
        {
            var target = Label(id);
            for (int i = 0; i < _copy.Count; i++)
            {
                if (_copy[i].label != target) continue;
                _copy[i] = (target,key,_copy[i].display);
                target.text = _resources.Text(key);
                return;
            }
            throw new InvalidOperationException($"No menu text for '{id}'.");
        }

        internal void Construct(UIManager manager, UIViewBase view, MenuScreen spec, MenuStyle style, IMenuResources res)
        {
            _manager = manager;
            _view = view;
            _resources = res;
            _style = style;
            _spec = spec;
            Ink = style.Parse(style.ink);
            _foreground = style.Parse(style.foreground);
            _secondary = style.Parse(style.secondary);
            Accent = style.Parse(style.accent);
            _paper = style.Parse(style.paper);

            if (spec.labels?.Length > 0)
            {
                _sources = new Dictionary<string, TextMeshProUGUI>(StringComparer.Ordinal);
                foreach (var source in spec.labels)
                {
                    var node = transform.Find(source.path);
                    if (!node || !node.TryGetComponent<TextMeshProUGUI>(out var label))
                        throw new InvalidOperationException($"Missing authored menu label '{spec.id}/{source.path}'.");
                    _sources.Add(source.id, label);
                    if (source.reuseButton)
                    {
                        var owner = node.parent;
                        if (!owner || owner == transform || !owner.TryGetComponent<Button>(out var button)
                            || !(owner is RectTransform) || owner.name != source.id)
                            throw new InvalidOperationException($"Invalid authored button for '{spec.id}/{source.id}'.");
                        (_authoredButtons ??= new Dictionary<string, Button>(StringComparer.Ordinal)).Add(source.id,button);
                    }
                }
            }
            if ((spec.kind == "title" || spec.kind == "splash" || spec.kind == "loading" || spec.kind == "summary") && res.Backdrop)
            {
                var frame = Frame("Backdrop", transform);
                _background = frame.gameObject.AddComponent<RawImage>();
                _background.texture = res.Backdrop;
                _background.raycastTarget = false;
                var fit = frame.gameObject.AddComponent<AspectRatioFitter>();
                fit.aspectRatio = res.Backdrop.width / (float)Mathf.Max(1, res.Backdrop.height);
                fit.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            }
            _body = Frame("MenuSurface", transform);
            _visibility = _body.gameObject.AddComponent<CanvasGroup>();
            if (spec.kind != "notice")
                Frame("Scrim", _body).gameObject.AddComponent<MenuVeil>().Set(spec.kind, style);
            switch (spec.kind)
            {
                case "title": case "list": BuildCommands(); break;
                case "splash": BuildSplash(); break;
                case "summary": BuildSummary(); break;
                case "notice": BuildNotice(); break;
                case "panel": BuildPanel(); break;
                case "dialog": BuildDialog(); break;
                case "form": BuildForm(); break;
                case "records": BuildRecords(); break;
                case "loading": BuildLoading(); break;
                default: throw new ArgumentOutOfRangeException(nameof(spec));
            }
            if (_sources?.Count > 0 || _authoredButtons?.Count > 0)
                throw new InvalidOperationException($"Unused authored menu label on '{spec.id}'.");
            _sources = null;
            _authoredButtons = null;
            if (spec.kind != "loading" && spec.kind != "notice" && spec.kind != "splash")
            {
                _hints = Text(_body, "ActionHints", null, false, style.noteSize, TextAlignmentOptions.MidlineRight);
                if (spec.kind == "panel") Place(_hints.rectTransform,.45f,.961f,.01f,.064f);
                else Place(_hints.rectTransform, .52f, .963f, .03f, .085f);
            }
            _constructed = true;
            RefreshContent();
            if (isActiveAndEnabled) Subscribe();
        }

        private void Subscribe()
        {
            _resources.Changed -= RefreshContent;
            _resources.Changed += RefreshContent;
        }

        private void OnEnable()
        {
            if (!_constructed) return;
            Subscribe();
            RefreshContent();
            Hover = null;
            if (_spec.kind == "form") ActivateTab(0, false);
        }

        private void OnDisable()
        {
            if (_resources != null) _resources.Changed -= RefreshContent;
            Hover = null;
        }

        public void RefreshContent()
        {
            if (!_constructed) return;
            var display = _resources.Font(true);
            var body = _resources.Font(false);
            foreach (var point in _copy)
            {
                if (!point.label) continue;
                var font = point.display ? display : body;
                if (font && point.label.font != font) point.label.font = font;
                if (!string.IsNullOrEmpty(point.key)) point.label.text = _resources.Text(point.key);
            }
            if (_hints) _hints.text = _resources.Hints(_spec.kind is "title" or "summary") ?? string.Empty;
            if (_spec.kind == "summary")
            {
                ArrangeSummary();
                UpdateCommands();
            }
            if (_spec.kind == "panel") RefreshPanel();
            if (_switches.Count > 0)
            {
                _onText = SwitchValue(true);
                _offText = SwitchValue(false);
                UpdateSwitches();
            }
        }

        private void LateUpdate()
        {
            if (!_constructed) return;
            var top = _manager ? _manager.GetTopView() : null;
            var hidden = _view && top && top != _view && top.TryGetComponent<MenuPage>(out _) &&
                _spec.kind != "loading" && _spec.kind != "notice" && _view.State != UIViewState.Closing;
            if (hidden != (_visibility.alpha == 0))
            {
                _visibility.alpha = hidden ? 0 : 1;
                _visibility.blocksRaycasts = !hidden;
            }
            if (hidden) return;
            if (_switches.Count > 0) UpdateSwitches();
            if (_pulse)
            {
                float wave = Mathf.Sin(Time.unscaledTime * (2f * Mathf.PI / _style.busySeconds));
                _pulse.anchoredPosition = new Vector2(wave * 105, 0);
            }
            if (!_view) return;
            if (_spec.kind == "summary") ArrangeSummary();
            if (_commands.Count > 0) UpdateCommands();
            PointerActive = !_view.Focus.NavigationVisible;
            var current = EventSystem.current;
            var selected = current ? current.currentSelectedGameObject : null;
            for (int i = 0; i < _targets.Count; ++i)
                if (_targets[i]) _targets[i].Draw(selected);
            FollowRecord(selected);
        }

        private static RectTransform Frame(string name, Transform parent)
        {
            var rect = UIRuntimeObjectFactory.CreateFallbackRectChild(name, parent);
            rect.gameObject.layer = parent.gameObject.layer;
            Place(rect, 0, 1, 0, 1);
            return rect;
        }

        private static void Place(RectTransform rect, float left, float right, float bottom, float top)
        {
            rect.anchorMin = new Vector2(left, bottom);
            rect.anchorMax = new Vector2(right, top);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.zero;
        }

        private static void Fixed(RectTransform r, float x, float y, float width, float height, float dx = 0, float dy = 0)
        {
            r.anchorMin = r.anchorMax = new Vector2(x,y);
            r.sizeDelta = new Vector2(width,height);
            r.anchoredPosition = new Vector2(dx,dy);
        }

        private static Image Paint(RectTransform rect, Color color, bool hit = false)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = hit;
            return image;
        }

        private static T Widget<T>(RectTransform rect) where T : Selectable
        {
            var image = Paint(rect, Color.clear, true);
            var widget = rect.gameObject.AddComponent<T>();
            widget.targetGraphic = image;
            widget.transition = Selectable.Transition.None;
            return widget;
        }

        private TextMeshProUGUI Text(Transform parent, string id, string key, bool display, float size,
            TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var keyId = id is "Caption" or "Name" ? parent.name : id;
            if (_sources == null || !_sources.Remove(keyId, out var t))
                t = Frame(id, parent).gameObject.AddComponent<TextMeshProUGUI>();
            else
            {
                var rect = t.rectTransform;
                rect.SetParent(parent, false);
                rect.name = id;
                rect.localScale = Vector3.one;
                rect.localRotation = Quaternion.identity;
                rect.pivot = new Vector2(.5f, .5f);
                rect.gameObject.layer = parent.gameObject.layer;
                Place(rect, 0, 1, 0, 1);
                t.gameObject.SetActive(true);
            }
            var font = _resources.Font(display);
            if (font) t.font = font;
            t.color = display ? _foreground : _secondary;
            t.richText = false;
            t.fontSize = size;
            t.enableAutoSizing = true;
            t.fontSizeMax = size;
            t.fontSizeMin = size * .62f;
            t.characterSpacing = display ? _style.spacing : 0;
            t.alignment = alignment;
            t.raycastTarget = false;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.text = !string.IsNullOrEmpty(key) ? _resources.Text(key) : string.Empty;
            _copy.Add((t, key, display));
            return t;
        }

        private RawImage Target(Selectable control, int tab, bool tabButton, params TMP_Text[] words)
        {
            var mark = Frame("Selection", control.transform);
            mark.SetAsFirstSibling();
            Place(mark, 0, 1, .06f, .94f);
            var fill = mark.gameObject.AddComponent<RawImage>();
            fill.texture = _resources.Selection;
            fill.raycastTarget = false;
            fill.color = _paper;
            fill.enabled = false;
            var target = control.gameObject.AddComponent<MenuTarget>();
            target.Bind(this, control, fill, tab, tabButton, words);
            _targets.Add(target);
            return fill;
        }

        private Button Action(Transform parent, string id, string key, float size, bool center = true,
            int tab = -1, bool tabButton = false)
        {
            RectTransform r;
            if (_authoredButtons != null && _authoredButtons.Remove(id, out var button))
            {
                r = (RectTransform)button.transform;
                r.SetParent(parent, false);
                r.localScale = Vector3.one;
                r.localRotation = Quaternion.identity;
                r.pivot = new Vector2(.5f,.5f);
                r.gameObject.layer = parent.gameObject.layer;
                r.gameObject.SetActive(true);
                if (!button.targetGraphic) button.targetGraphic = Paint(r,Color.clear,true);
                else if (button.targetGraphic.transform == r)
                {
                    button.targetGraphic.color = Color.clear;
                    button.targetGraphic.raycastTarget = true;
                }
            }
            else
            {
                r = Frame(id, parent);
                button = Widget<Button>(r);
            }
            var label = Text(r, "Caption", key, true, size,
                center ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft);
            Place(label.rectTransform, .13f, .87f, .04f, .96f);
            Target(button, tab, tabButton, label);
            _fields.Add(id,button);
            _labels.Add(id,label);
            return button;
        }

        private static void Link(Selectable s, Selectable up, Selectable down, Selectable left = null, Selectable right = null)
        {
            if (!s) return;
            s.navigation = new Navigation { mode = Navigation.Mode.Explicit,
                selectOnUp = up, selectOnDown = down, selectOnLeft = left, selectOnRight = right };
        }

        private void Rule(Transform parent, float left, float right, float y)
        {
            var r = Frame("Divider", parent);
            Place(r, left, right, y, y);
            r.sizeDelta = new Vector2(0,1.25f);
            var c = Accent;
            c.a *= .57f;
            Paint(r,c);
        }

        private void BuildCommands()
        {
            bool title = _spec.kind == "title";
            if (title)
            {
                var heading = Text(_body,"Title",_spec.heading,true,86,TextAlignmentOptions.Center);
                if (string.IsNullOrEmpty(_spec.heading)) heading.text = _spec.caption ?? string.Empty;
                heading.color = Ink;
                Place(heading.rectTransform,.16f,.84f,.77f,.936f);
                _labels["Title"] = heading;
            }
            float pos = title ? .35f : 1 - _style.start;
            float left = title ? .405f : _style.left - .022f;
            float width = title ? .19f : .174f;
            foreach (var row in _spec.rows)
            {
                if (row.separate)
                {
                    pos -= _style.groupGap / 2160;
                    Rule(_body, left + .022f, left + .079f, pos);
                    pos -= _style.groupGap / 2160;
                }
                var button = Action(_body, row.id, row.key, title ? _style.titleItemSize : _style.itemSize, title);
                Place((RectTransform)button.transform, left, left + width, pos - _style.row / 1080, pos);
                _commands.Add(button);
                pos -= _style.row / 1080;
            }
            UpdateCommands();
        }

        private void UpdateCommands()
        {
            int mask = 17;
            foreach (var item in _commands)
                mask = unchecked(mask * 31 + (item && item.gameObject.activeSelf && item.interactable ? 1 : 0));
            if (_activeMask == mask) return;
            _activeMask = mask;
            for (int i = 0; i < _commands.Count; ++i)
            {
                var prev = Next(i, -1);
                var next = Next(i, 1);
                bool horizontal = _spec.kind == "summary";
                Link(_commands[i],prev,next,horizontal ? prev : null,horizontal ? next : null);
            }

            Selectable Next(int index,int step)
            {
                int count = _commands.Count;
                for (int j = 1; j < count; ++j)
                {
                    var s = _commands[(index + step * j + count) % count];
                    if (s && s.gameObject.activeSelf && s.interactable) return s;
                }
                return null;
            }
        }

        private void BuildDialog()
        {
            var title = Text(_body,"Heading",null,true,_style.headingSize,TextAlignmentOptions.Center);
            var message = Text(_body,"Message",null,false,_style.bodySize,TextAlignmentOptions.Center);
            message.textWrappingMode = TextWrappingModes.Normal;
            Place(title.rectTransform,.19f,.81f,.568f,.65f);
            Place(message.rectTransform,.24f,.76f,.443f,.554f);
            Rule(_body,.43f,.57f,.564f);
            _labels.Add("Heading",title);
            _labels.Add("Message",message);
            Action(_body,"CancelButton",null,_style.itemSize);
            Action(_body,"ConfirmButton",null,_style.itemSize);
            Action(_body,"AlternateButton",null,_style.itemSize);
            ArrangeDialog(true,false);
        }

        public void ArrangeDialog(bool cancel, bool alternate)
        {
            var first = Control<Button>("CancelButton");
            var accept = Control<Button>("ConfirmButton");
            var last = Control<Button>("AlternateButton");
            first.gameObject.SetActive(cancel);
            last.gameObject.SetActive(alternate);
            int count = 1 + (cancel ? 1 : 0) + (alternate ? 1 : 0);
            float start = .5f - count * .089f;
            Button previous = null;
            foreach (var b in new[] { first, accept, last })
            {
                if (!b.gameObject.activeSelf) continue;
                Place((RectTransform)b.transform,start+.007f,start+.171f,.339f,.407f);
                start += .178f;
                Link(b,null,null,previous);
                if (previous)
                {
                    var nav = previous.navigation;
                    nav.selectOnRight = b;
                    previous.navigation = nav;
                }
                previous = b;
            }
        }

        private void BuildLoading()
        {
            var message = Text(_body,"Message",null,true,_style.itemSize,TextAlignmentOptions.MidlineRight);
            Place(message.rectTransform,.53f,.933f,.097f,.17f);
            _labels.Add("Message",message);
            var rail = Frame("Busy",_body);
            Fixed(rail,.933f,.084f,232,2,-116);
            Paint(rail,_secondary);
            _pulse = Frame("Pulse",rail);
            Fixed(_pulse,.5f,.5f,9,9);
            _pulse.localRotation = Quaternion.Euler(0,0,45);
            Paint(_pulse,_foreground);
        }

        /// <summary>Release only a standalone cover created by MenuCatalog.CreateCover.</summary>
        public void ReleaseCover()
        {
            if (!_constructed || _manager || _view || _spec.kind != "loading")
                throw new InvalidOperationException("The view manager owns this menu.");
            gameObject.SetActive(false);
            Destroy(gameObject);
        }
    }
}
