using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.PlayerSettings.UI
{
    internal static class SettingsUiElements
    {
        internal static Button CreateButton(
            SettingsUiStyle style, float labelInset, string name, Transform parent, string label, bool primary)
        {
            RectTransform root = CreateAnchoredRect(
                name,
                parent,
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f),
                Vector2.zero,
                new Vector2(160f, 44f));
            Image image = root.gameObject.AddComponent<Image>();
            ApplyImage(
                image,
                style.ButtonSprite,
                primary ? style.PrimaryButtonColor : style.ButtonColor,
                true);
            Button button = root.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.colors = CreateSelectableColors();
            CreateText(
                style.Font,
                "Label",
                root,
                label,
                16,
                style.TextColor,
                TextAnchor.MiddleCenter,
                Vector2.zero,
                Vector2.one,
                new Vector2(labelInset, 4f),
                new Vector2(-labelInset, -4f),
                FontStyle.Bold);
            return button;
        }

        internal static Text CreateText(
            Font font,
            string name,
            Transform parent,
            string value,
            int fontSize,
            Color color,
            TextAnchor alignment,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax,
            FontStyle fontStyle = FontStyle.Normal)
        {
            RectTransform rect = CreateStretchRect(name, parent, anchorMin, anchorMax, offsetMin, offsetMax);
            Text text = rect.gameObject.AddComponent<Text>();
            text.text = value ?? string.Empty;
            text.font = font;
            text.fontSize = fontSize;
            text.fontStyle = fontStyle;
            text.color = color;
            text.alignment = alignment;
            text.raycastTarget = false;
            text.supportRichText = false;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = Mathf.Max(10, fontSize - 6);
            text.resizeTextMaxSize = fontSize;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return text;
        }

        internal static void ConfigureHorizontalLayout(HorizontalLayoutGroup layout, float spacing)
        {
            layout.padding = new RectOffset(0, 0, 0, 0);
            layout.spacing = spacing;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = true;
        }

        internal static ColorBlock CreateSelectableColors()
        {
            ColorBlock colors = ColorBlock.defaultColorBlock;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.12f, 1.06f, 0.90f, 1f);
            colors.selectedColor = colors.highlightedColor;
            colors.pressedColor = new Color(0.78f, 0.70f, 0.58f, 1f);
            colors.disabledColor = new Color(0.38f, 0.35f, 0.32f, 0.62f);
            colors.colorMultiplier = 1f;
            return colors;
        }

        internal static void ApplyImage(Image image, Sprite sprite, Color color, bool raycastTarget)
        {
            image.sprite = sprite;
            image.type = sprite != null && sprite.border.sqrMagnitude > 0f
                ? Image.Type.Sliced
                : Image.Type.Simple;
            image.color = color;
            image.raycastTarget = raycastTarget;
        }

        internal static RectTransform CreateAnchoredRect(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPosition,
            Vector2 sizeDelta)
        {
            GameObject gameObject = new(name, typeof(RectTransform));
            RectTransform rect = gameObject.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.pivot = pivot;
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = sizeDelta;
            return rect;
        }

        internal static RectTransform CreateStretchRect(
            string name,
            Transform parent,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            return CreateStretchRect(name, parent, Vector2.zero, Vector2.one, offsetMin, offsetMax);
        }

        internal static RectTransform CreateStretchRect(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            RectTransform rect = CreateAnchoredRect(
                name,
                parent,
                anchorMin,
                anchorMax,
                new Vector2(0.5f, 0.5f),
                Vector2.zero,
                Vector2.zero);
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
            return rect;
        }
    }
}
