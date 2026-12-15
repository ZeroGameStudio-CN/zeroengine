using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.InputHints
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    public sealed class InputHintView : MonoBehaviour
    {
        private Image image;
        private TextMeshProUGUI caption;
        private InputHintStyle style;

        /// <summary>Displays the themed glyph or the control name on the style's keycap.</summary>
        public static void SetBinding(
            Image image, InputHintBinding binding, InputHintStyle style, string variant = null,
            Sprite existingGlyph = null, Sprite empty = null)
        {
            if (!image) return;

            var glyph = style ? style.FindGlyph(binding, variant) : null;
            if (!glyph && (!style || !style.UseOnlyThemeGlyphs))
                glyph = existingGlyph;
            if (glyph)
            {
                SetSprite(image, glyph);
                return;
            }

            SetLabel(image, binding.Label, style, empty);
        }

        public static void SetLabel(Image image, string label, InputHintStyle style, Sprite empty = null)
        {
            if (!image) return;
            if (!style || !style.Keycap || !style.Font || string.IsNullOrEmpty(label))
            {
                SetSprite(image, empty);
                return;
            }

            image.sprite = style.Keycap;
            if (!image.TryGetComponent<InputHintView>(out var view))
                view = image.gameObject.AddComponent<InputHintView>();
            view.image = image;
            view.SetCaption(label, style);
        }

        public static void SetSprite(Image image, Sprite sprite)
        {
            if (!image) return;
            image.sprite = sprite;
            if (image.TryGetComponent<InputHintView>(out var view))
                view.ClearCaption();
        }

        public static void SetVisible(Image image, bool visible)
        {
            if (!image) return;
            image.enabled = visible;
            if (image.TryGetComponent<InputHintView>(out var view))
                view.RefreshCaption();
        }

        private void Awake()
        {
            image = GetComponent<Image>();
        }

        private void OnEnable()
        {
            image.RegisterDirtyVerticesCallback(RefreshCaption);
            RefreshCaption();
        }

        private void OnDisable()
        {
            if (image) image.UnregisterDirtyVerticesCallback(RefreshCaption);
            if (caption) caption.enabled = false;
        }

        private void OnRectTransformDimensionsChange()
        {
            if (caption && image && style)
                FitCaption();
        }

        private void SetCaption(string label, InputHintStyle hintStyle)
        {
            if (!caption)
            {
                var child = new GameObject("Key Label", typeof(RectTransform));
                child.transform.SetParent(image.transform, false);
                caption = child.AddComponent<TextMeshProUGUI>();
                caption.alignment = TextAlignmentOptions.Center;
                caption.raycastTarget = false;
                caption.richText = false;
                caption.overflowMode = TextOverflowModes.Truncate;
            }

            style = hintStyle;
            caption.font = style.Font;
            caption.text = label;
            FitCaption();
            RefreshCaption();
        }

        private void ClearCaption()
        {
            style = null;
            if (caption) caption.enabled = false;
        }

        private void RefreshCaption()
        {
            if (!caption) return;
            caption.enabled = isActiveAndEnabled && image.isActiveAndEnabled && style;
            if (caption.enabled)
                caption.color = style.ResolveInk(image.color);
        }

        private void FitCaption()
        {
            var rect = image.rectTransform.rect;
            var cap = style.Keycap.rect;
            float width = rect.width;
            float height = rect.height;

            if (image.preserveAspect && width > 0f && height > 0f)
            {
                var scale = Mathf.Min(width / cap.width, height / cap.height);
                width = cap.width * scale;
                height = cap.height * scale;
            }

            var textRect = caption.rectTransform;
            textRect.anchorMin = textRect.anchorMax = new Vector2(0.5f, 0.5f);
            var pivot = image.rectTransform.pivot;
            textRect.anchoredPosition = new Vector2(
                (rect.width - width) * (pivot.x - 0.5f),
                (rect.height - height) * (pivot.y - 0.5f));
            var labelArea = style.LabelArea;
            textRect.sizeDelta = new Vector2(width * labelArea.x, height * labelArea.y);
            if (textRect.sizeDelta.x <= 0f || textRect.sizeDelta.y <= 0f)
                return;

            const float sampleSize = 24f;
            caption.fontSize = sampleSize;
            var preferred = caption.GetPreferredValues(caption.text, 4096f, 4096f);
            var fit = Mathf.Min(textRect.sizeDelta.x / Mathf.Max(1f, preferred.x),
                                textRect.sizeDelta.y / Mathf.Max(1f, preferred.y));
            caption.fontSize = Mathf.Clamp(sampleSize * fit * 0.94f, 1f, 72f);
        }
    }
}
