using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Sprites;
using UnityEngine.UI;

namespace ZeroEngine.InputHints
{
    /// <summary>
    /// Full-size interactive desktop keyboard and mouse diagram that renders physical controls via
    /// caller-supplied hint renderers and highlights pressed keys/mouse buttons in real time.
    /// </summary>
    public sealed class KeyboardMouseDiagram : MonoBehaviour
    {
        private const float BoardWidth = 22.9f;
        private const float NumberRow = 1.35f;
        private const string MouseIdle = "<Mouse>/position";
        private const string MouseLeft = "<Mouse>/leftButton";
        private const string MouseRight = "<Mouse>/rightButton";
        private const string MouseMiddle = "<Mouse>/middleButton";
        private const string MouseBack = "<Mouse>/backButton";
        private const string MouseForward = "<Mouse>/forwardButton";

        private sealed class KeyCap
        {
            public string path;
            public string legend;
            public Rect units;
            public Image image;
            public ButtonControl control;
        }

        private readonly List<KeyCap> keys = new();
        private readonly List<(MouseButton Button, KeyCap Cap)> mouseButtons = new();
        private readonly List<GameObject> hiddenHostChildren = new();
        private RectTransform diagram;
        private Image mouseBody;
        private Keyboard keyboard;
        private bool mouseBesideKeys;
        private Vector2 lastDiagramSize;

        private Action<Image, string> renderBinding;
        private Action<Image, string, string> renderLabel;
        private Func<Sprite> keycapSpriteProvider;
        private Func<(Color idle, Color pressed)> paletteProvider;
        private Func<Mouse> mouseProvider;
        private Func<Keyboard> keyboardProvider;
        private Func<object> hintSourceVersionProvider;
        private object lastHintSourceVersion;

        public RectTransform DiagramRoot => diagram;

        public void Initialize(
            Action<Image, string> renderBinding,
            Action<Image, string, string> renderLabel,
            Func<Sprite> keycapSpriteProvider = null,
            Func<(Color idle, Color pressed)> paletteProvider = null,
            Func<Mouse> mouseProvider = null,
            Func<object> hintSourceVersionProvider = null,
            bool mouseBesideKeys = false,
            Func<Keyboard> keyboardProvider = null)
        {
            this.renderBinding = renderBinding ?? throw new ArgumentNullException(nameof(renderBinding));
            this.renderLabel = renderLabel ?? throw new ArgumentNullException(nameof(renderLabel));
            this.keycapSpriteProvider = keycapSpriteProvider;
            this.paletteProvider = paletteProvider;
            this.mouseProvider = mouseProvider;
            this.keyboardProvider = keyboardProvider;
            this.hintSourceVersionProvider = hintSourceVersionProvider;

            if (diagram)
            {
                if (isActiveAndEnabled) HideHostChildren();
                RefreshHints();
                return;
            }

            this.mouseBesideKeys = mouseBesideKeys;
            CaptureAndHideHostChildren();

            var root = new GameObject("Keyboard and Mouse Guide", typeof(RectTransform), typeof(LayoutElement));
            diagram = root.GetComponent<RectTransform>();
            diagram.SetParent(transform, false);
            diagram.anchorMin = Vector2.zero;
            diagram.anchorMax = Vector2.one;
            diagram.offsetMin = diagram.offsetMax = Vector2.zero;
            root.GetComponent<LayoutElement>().ignoreLayout = true;

            BuildKeyboard();
            mouseBody = CreateImage("Mouse Body");
            mouseBody.preserveAspect = true;
            AddMouseButton(MouseButton.Left, MouseLeft, "M1", -.76f, .49f);
            AddMouseButton(MouseButton.Right, MouseRight, "M2", .76f, .49f);
            AddMouseButton(MouseButton.Middle, MouseMiddle, "M3", 0f, -.67f);
            AddMouseButton(MouseButton.Back, MouseBack, "M4", 2.13f, .58f);
            AddMouseButton(MouseButton.Forward, MouseForward, "M5", 2.13f, -.58f);
            RefreshHints();
        }

        private void CaptureAndHideHostChildren()
        {
            hiddenHostChildren.Clear();
            foreach (Transform child in transform)
            {
                if (!child || (diagram && child == diagram)) continue;
                if (child.gameObject.activeSelf)
                {
                    hiddenHostChildren.Add(child.gameObject);
                    child.gameObject.SetActive(false);
                }
            }
        }

        private void HideHostChildren()
        {
            for (int i = 0; i < hiddenHostChildren.Count; ++i)
            {
                if (hiddenHostChildren[i]) hiddenHostChildren[i].SetActive(false);
            }
            if (diagram) diagram.gameObject.SetActive(true);
        }

        private void RestoreHostChildren()
        {
            if (diagram) diagram.gameObject.SetActive(false);
            for (int i = 0; i < hiddenHostChildren.Count; ++i)
            {
                if (hiddenHostChildren[i]) hiddenHostChildren[i].SetActive(true);
            }
        }

        private void OnEnable()
        {
            if (diagram)
            {
                HideHostChildren();
                RefreshHints();
            }
        }

        private void OnDisable()
        {
            keyboard = null;
            foreach (var key in keys) key.control = null;
            if (diagram) RestoreHostChildren();
        }

        private void OnDestroy()
        {
            RestoreHostChildren();
            hiddenHostChildren.Clear();
        }

        private void OnRectTransformDimensionsChange()
        {
            if (diagram) Layout();
        }

        public void RefreshHints()
        {
            if (!diagram || renderBinding == null || renderLabel == null) return;
            lastHintSourceVersion = hintSourceVersionProvider?.Invoke();
            var keycapSprite = keycapSpriteProvider?.Invoke();
            foreach (var key in keys)
            {
                if (key.legend == null)
                    renderBinding(key.image, key.path);
                else
                    renderLabel(key.image, key.path, key.legend);
                key.image.preserveAspect = key.legend == null && (!keycapSprite || key.image.sprite != keycapSprite);
            }

            renderBinding(mouseBody, MouseIdle);
            foreach (var (_, cap) in mouseButtons)
                renderLabel(cap.image, cap.path, cap.legend);
            Layout();
        }

        private void BuildKeyboard()
        {
            AddKey("escape", 0, 0);
            AddRow("f1 f2 f3 f4", 2, 0);
            AddRow("f5 f6 f7 f8", 6.5f, 0);
            AddRow("f9 f10 f11 f12", 11, 0);
            AddRow("printScreen scrollLock pause", 15.5f, 0);

            AddRow("backquote 1 2 3 4 5 6 7 8 9 0 minus equals", 0, NumberRow);
            AddKey("backspace", 13, NumberRow, 2, legend: "Backspace");
            AddKey("tab", 0, NumberRow + 1, 1.5f, legend: "Tab");
            AddRow("q w e r t y u i o p leftBracket rightBracket", 1.5f, NumberRow + 1);
            AddKey("backslash", 13.5f, NumberRow + 1, 1.5f, legend: "\\");
            AddKey("capsLock", 0, NumberRow + 2, 1.75f, legend: "Caps");
            AddRow("a s d f g h j k l semicolon quote", 1.75f, NumberRow + 2);
            AddKey("enter", 12.75f, NumberRow + 2, 2.25f, legend: "Enter");
            AddKey("leftShift", 0, NumberRow + 3, 2.25f, legend: "Shift");
            AddRow("z x c v b n m comma period slash", 2.25f, NumberRow + 3);
            AddKey("rightShift", 12.25f, NumberRow + 3, 2.75f, legend: "Shift");

            AddKey("leftCtrl", 0, NumberRow + 4, 1.25f, legend: "Ctrl");
            AddKey("leftMeta", 1.25f, NumberRow + 4, 1.25f, legend: "Meta");
            AddKey("leftAlt", 2.5f, NumberRow + 4, 1.25f, legend: "Alt");
            AddKey("space", 3.75f, NumberRow + 4, 6.25f, legend: "Space");
            AddKey("rightAlt", 10, NumberRow + 4, 1.25f, legend: "Alt");
            AddKey("rightMeta", 11.25f, NumberRow + 4, 1.25f, legend: "Meta");
            AddKey("contextMenu", 12.5f, NumberRow + 4, 1.25f, legend: "Menu");
            AddKey("rightCtrl", 13.75f, NumberRow + 4, 1.25f, legend: "Ctrl");

            AddRow("insert home pageUp", 15.5f, NumberRow);
            AddRow("delete end pageDown", 15.5f, NumberRow + 1);
            AddKey("upArrow", 16.5f, NumberRow + 3);
            AddRow("leftArrow downArrow rightArrow", 15.5f, NumberRow + 4);

            const float pad = 18.9f;
            AddKey("numLock", pad, NumberRow, legend: "Num");
            AddKey("numpadDivide", pad + 1, NumberRow, legend: "/");
            AddKey("numpadMultiply", pad + 2, NumberRow, legend: "*");
            AddKey("numpadMinus", pad + 3, NumberRow, legend: "-");
            AddPadDigits("789", pad, NumberRow + 1);
            AddKey("numpadPlus", pad + 3, NumberRow + 1, height: 2, legend: "+");
            AddPadDigits("456", pad, NumberRow + 2);
            AddPadDigits("123", pad, NumberRow + 3);
            AddKey("numpadEnter", pad + 3, NumberRow + 3, height: 2, legend: "Enter");
            AddKey("numpad0", pad, NumberRow + 4, 2, legend: "0");
            AddKey("numpadPeriod", pad + 2, NumberRow + 4, legend: ".");
        }

        private void AddRow(string controls, float x, float y)
        {
            foreach (var control in controls.Split(' ')) AddKey(control, x++, y);
        }

        private void AddPadDigits(string digits, float x, float y)
        {
            foreach (var digit in digits) AddKey("numpad" + digit, x++, y, legend: digit.ToString());
        }

        private void AddKey(string control, float x, float y, float width = 1, float height = 1, string legend = null)
        {
            var image = CreateImage(control);
            keys.Add(new KeyCap
            {
                path = "<Keyboard>/" + control,
                legend = legend,
                units = new Rect(x, y, width, height),
                image = image
            });
        }

        private void AddMouseButton(MouseButton button, string path, string legend, float x, float y)
        {
            var cap = new KeyCap
            {
                path = path,
                legend = legend,
                units = new Rect(x - .65f, y - .5f, 1.3f, 1f),
                image = CreateImage("Mouse " + legend)
            };
            mouseButtons.Add((button, cap));
        }

        private Image CreateImage(string objectName)
        {
            var element = new GameObject(objectName, typeof(RectTransform), typeof(Image));
            element.transform.SetParent(diagram, false);
            var image = element.GetComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        private void Layout()
        {
            if (!mouseBody || !diagram) return;
            var bounds = diagram.rect;
            if (bounds.width <= 0f || bounds.height <= 0f)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(diagram);
                bounds = diagram.rect;
            }
            float width = mouseBesideKeys ? BoardWidth + 5.8f : BoardWidth;
            float height = mouseBesideKeys ? NumberRow + 5f : 10f;
            float unit = Mathf.Min(bounds.width * .95f / width, bounds.height * (mouseBesideKeys ? .90f : .75f) / height);
            if (unit <= 0f) return;
            lastDiagramSize = bounds.size;
            float left = -width * unit / 2f;
            float top = mouseBesideKeys ? height * unit / 2f : bounds.height * .48f;
            foreach (var key in keys)
            {
                var r = key.units;
                var center = new Vector2(left + r.center.x * unit, top - r.center.y * unit);
                var size = new Vector2((r.width - 0.12f) * unit, (r.height - 0.12f) * unit);
                if (key.image.sprite)
                {
                    var cap = key.image.sprite.rect;
                    var pad = DataUtility.GetPadding(key.image.sprite);
                    var visibleWidth = Mathf.Max(1f, cap.width - pad.x - pad.z);
                    var visibleHeight = Mathf.Max(1f, cap.height - pad.y - pad.w);
                    if (key.image.preserveAspect)
                    {
                        var scale = Mathf.Min(size.x / visibleWidth, size.y / visibleHeight);
                        size = cap.size * scale;
                    }
                    else
                    {
                        size.x *= cap.width / visibleWidth;
                        size.y *= cap.height / visibleHeight;
                    }
                }
                Place(key.image, center, size);
            }

            var mouseCenter = mouseBesideKeys
                ? new Vector2(left + (BoardWidth + 2.55f) * unit, top - (height - 1.7f) * unit)
                : new Vector2(0f, top - 8.1f * unit);
            Place(mouseBody, mouseCenter, Vector2.one * (3.1f * unit));
            foreach (var (_, cap) in mouseButtons)
                Place(cap.image, mouseCenter + cap.units.center * unit, cap.units.size * unit);
        }

        private static void Place(Image img, Vector2 center, Vector2 size)
        {
            var rect = img.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = center;
            rect.sizeDelta = size;
        }

        private void Update()
        {
            if (hintSourceVersionProvider != null)
            {
                var currentVersion = hintSourceVersionProvider();
                if (!Equals(currentVersion, lastHintSourceVersion))
                    RefreshHints();
            }

            if (!diagram) return;
            if (diagram.rect.size != lastDiagramSize)
                Layout();
            var activeKeyboard = keyboardProvider?.Invoke() ?? Keyboard.current;
            if (activeKeyboard != null && (!activeKeyboard.added || !activeKeyboard.enabled))
                activeKeyboard = null;
            if (keyboard != activeKeyboard)
            {
                keyboard = activeKeyboard;
                foreach (var key in keys)
                    key.control = keyboard == null ? null : InputControlPath.TryFindControl<ButtonControl>(keyboard, key.path);
            }

            var (idle, pressed) = paletteProvider != null ? paletteProvider() : (Color.black, Color.white);
            foreach (var key in keys)
            {
                var tint = keyboard != null && key.control?.isPressed == true ? pressed : idle;
                if (key.image.color != tint) key.image.color = tint;
            }

            mouseBody.color = idle;
            var mouse = mouseProvider?.Invoke() ?? Mouse.current;
            if (mouse != null && (!mouse.added || !mouse.enabled))
                mouse = null;
            bool scrolling = mouse != null && mouse.scroll.ReadValue() != Vector2.zero;
            var state = new MouseState()
                .WithButton(MouseButton.Left, mouse?.leftButton.isPressed == true)
                .WithButton(MouseButton.Right, mouse?.rightButton.isPressed == true)
                .WithButton(MouseButton.Middle, mouse?.middleButton.isPressed == true || scrolling)
                .WithButton(MouseButton.Back, mouse?.backButton.isPressed == true)
                .WithButton(MouseButton.Forward, mouse?.forwardButton.isPressed == true);
            ApplyMouseHighlights(state, idle, pressed);
        }

        private void ApplyMouseHighlights(MouseState state, Color idle, Color pressed)
        {
            foreach (var (button, cap) in mouseButtons)
            {
                bool active = (state.buttons & (1 << (int)button)) != 0;
                var tint = active ? pressed : idle;
                if (cap.image.color != tint) cap.image.color = tint;
            }
        }
    }
}
