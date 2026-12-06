using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Tutorial
{
    public enum TutorialObjectivePreset
    {
        Compact,
        Bar,
        Segmented
    }

    /// <summary>A passive objective card. The caller supplies the actual quest or gameplay progress.</summary>
    [DisallowMultipleComponent]
    public sealed class TutorialObjectiveView : MonoBehaviour
    {
        private const int SegmentLimit = 8;
        private const float PulseDuration = .18f;

        private sealed class Style
        {
            public float Width = 332;
            public float Padding = 14;
            public float TitleSize = 26;
            public float CountSize = 30;
            public float MeterHeight = 5;
            public Color Surface = new Color32(20, 25, 34, 246);
            public Color Edge = new Color32(58, 73, 94, 255);
            public Color Accent = new Color32(148, 192, 250, 255);
        }

        private static readonly Style Compact = new Style
        {
            Width = 296, Padding = 12, TitleSize = 24, CountSize = 27, MeterHeight = 0,
            Surface = new Color32(28, 31, 37, 245), Edge = new Color32(72, 77, 87, 255),
            Accent = new Color32(208, 223, 237, 255)
        };

        private static readonly Style Bar = new Style
        {
            Width = 346, Padding = 15, MeterHeight = 5,
            Surface = new Color32(29, 27, 25, 248), Edge = new Color32(86, 73, 56, 255),
            Accent = new Color32(240, 192, 126, 255)
        };

        private static readonly Style Segmented = new Style
        {
            Width = 368, Padding = 16, TitleSize = 27, CountSize = 33, MeterHeight = 6,
            Surface = new Color32(20, 28, 40, 250), Edge = new Color32(62, 83, 112, 255),
            Accent = new Color32(147, 195, 255, 255)
        };

        private static readonly Color Primary = new Color32(241, 246, 252, 255);
        private static readonly Color Secondary = new Color32(205, 215, 231, 255);
        private static readonly Color Completed = new Color32(151, 235, 204, 255);

        private RectTransform root;
        private Image border, surface, accent, upperTick, lowerTick, counterSurface, meterTrack, meterFill;
        private TextMeshProUGUI title, instruction, counter;
        private readonly Image[] segments = new Image[SegmentLimit];
        private TutorialObjectivePreset preset;
        private Style style;
        private float maximumWidth = float.PositiveInfinity;
        private int current, target;
        private bool completed;
        private float pulseUntil;

        public static TutorialObjectiveView Create(RectTransform parent, TutorialObjectivePreset preset, TMP_FontAsset font = null)
        {
            var view = new GameObject(nameof(TutorialObjectiveView), typeof(RectTransform), typeof(TutorialObjectiveView))
                .GetComponent<TutorialObjectiveView>();
            view.root = (RectTransform)view.transform;
            view.root.SetParent(parent, false);
            TopLeft(view.root);
            view.root.anchoredPosition = Vector2.zero;
            view.Build(font);
            view.SetPreset(preset);
            return view;
        }

        public void SetPreset(TutorialObjectivePreset value)
        {
            if (style != null && preset == value) return;
            preset = value;
            style = value switch
            {
                TutorialObjectivePreset.Compact => Compact,
                TutorialObjectivePreset.Bar => Bar,
                _ => Segmented
            };
            title.fontSize = style.TitleSize;
            counter.fontSize = style.CountSize;
            counter.fontSizeMax = style.CountSize;
            border.color = style.Edge;
            surface.color = style.Surface;
            counterSurface.color = Color.Lerp(style.Surface, style.Edge, .32f);
            meterTrack.color = Color.Lerp(style.Surface, style.Edge, .55f);
            bool showTicks = value == TutorialObjectivePreset.Segmented;
            upperTick.gameObject.SetActive(showTicks);
            lowerTick.gameObject.SetActive(showTicks);
            upperTick.color = lowerTick.color = Color.Lerp(style.Edge, style.Accent, .5f);
            Layout();
            ApplyCountColor();
        }

        public void SetMaximumWidth(float width)
        {
            width = Mathf.Max(1, width);
            if (maximumWidth == width) return;
            maximumWidth = width;
            Layout();
        }

        public void SetObjective(string heading, string detail)
        {
            heading ??= string.Empty;
            detail ??= string.Empty;
            if (title.text == heading && instruction.text == detail) return;
            title.text = heading;
            instruction.text = detail;
            Layout();
        }

        public void SetProgress(int value, int total, bool finished = false)
        {
            total = Mathf.Max(0, total);
            value = Mathf.Clamp(value, 0, total);
            finished = total > 0 && finished && value == total;
            if (current == value && target == total && completed == finished) return;
            if (Application.isPlaying && isActiveAndEnabled && target == total && value > current)
                pulseUntil = Time.unscaledTime + PulseDuration;
            else if (target != total || value < current)
                pulseUntil = 0;
            bool resize = target == 0 || total == 0;
            current = value;
            target = total;
            completed = finished;
            counter.text = total > 0 ? $"{value} / {total}" : string.Empty;
            if (resize) Layout();
            else UpdateMeter();
            ApplyCountColor();
        }

        private void Build(TMP_FontAsset font)
        {
            border = Block("Frame", root);
            surface = Block("Surface", root);
            accent = Block("Accent", root);
            upperTick = Block("UpperFrameTick", root);
            lowerTick = Block("LowerFrameTick", root);
            counterSurface = Block("CountBackground", root);
            title = Text("Title", font, Primary, FontStyles.Bold);
            instruction = Text("Instruction", font, Secondary, FontStyles.Normal);
            instruction.fontSize = 19;
            counter = Text("Count", font, Primary, FontStyles.Bold);
            counter.alignment = TextAlignmentOptions.Center;
            counter.textWrappingMode = TextWrappingModes.NoWrap;
            counter.enableAutoSizing = true;
            counter.fontSizeMin = 14;
            meterTrack = Block("MeterTrack", root);
            meterFill = Block("MeterFill", meterTrack.rectTransform);
            for (int i = 0; i < segments.Length; i++)
                segments[i] = Block($"Segment{i + 1}", meterTrack.rectTransform);
        }

        private TextMeshProUGUI Text(string name, TMP_FontAsset font, Color color, FontStyles weight)
        {
            var label = Child(name, root).gameObject.AddComponent<TextMeshProUGUI>();
            if (font) label.font = font;
            label.raycastTarget = false;
            label.richText = false;
            label.text = string.Empty;
            label.color = color;
            label.fontStyle = weight;
            label.alignment = TextAlignmentOptions.TopLeft;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return label;
        }

        private void Layout()
        {
            float width = Mathf.Min(maximumWidth, style.Width);
            float pad = Mathf.Min(style.Padding, width * .1f);
            float inner = Mathf.Max(1, width - 2 * pad);
            bool showCount = target > 0;
            float countWidth = showCount ? Mathf.Min(100, inner * .46f) : 0;
            float titleWidth = Mathf.Max(1, inner - countWidth - (showCount ? Mathf.Min(12, inner * .1f) : 0));
            float titleHeight = title.text.Length == 0 ? 0 : Measure(title, titleWidth, style.TitleSize + 6, 2);
            float headerHeight = Mathf.Max(titleHeight, showCount ? style.CountSize + 7 : 0);
            float detailHeight = instruction.text.Length == 0 ? 0 : Measure(instruction, inner, 24, 3);
            float detailTop = pad + headerHeight + (titleHeight > 0 && detailHeight > 0 ? 4 : 0);
            bool showMeter = showCount && style.MeterHeight > 0;
            float meterTop = detailTop + detailHeight + (showMeter ? 12 : 0);
            float height = meterTop + (showMeter ? style.MeterHeight : 0) + pad;
            root.sizeDelta = new Vector2(width, height);
            Place(border.rectTransform, 0, 0, width, height);
            Place(surface.rectTransform, 1, 1, width - 2, height - 2);
            Place(accent.rectTransform, 0, 0, 3, preset == TutorialObjectivePreset.Compact ? height : headerHeight + pad);
            float tickLength = Mathf.Min(18, inner * .18f);
            Place(upperTick.rectTransform, width - tickLength, 0, tickLength, 2);
            Place(lowerTick.rectTransform, 0, height - 2, tickLength, 2);
            Place(title.rectTransform, pad, pad + (headerHeight - titleHeight) * .5f, titleWidth, titleHeight);
            Place(instruction.rectTransform, pad, detailTop, inner, detailHeight);
            counterSurface.gameObject.SetActive(showCount);
            counter.gameObject.SetActive(showCount);
            Place(counterSurface.rectTransform, width - pad - countWidth, pad, countWidth, style.CountSize + 7);
            Place(counter.rectTransform, width - pad - countWidth, pad, countWidth, style.CountSize + 7);
            meterTrack.gameObject.SetActive(showMeter);
            Place(meterTrack.rectTransform, pad, meterTop, inner, style.MeterHeight);
            UpdateMeter();
        }

        private void UpdateMeter()
        {
            Color color = completed ? Completed : style.Accent;
            accent.color = color;
            if (!meterTrack.gameObject.activeSelf) return;
            bool segmented = preset == TutorialObjectivePreset.Segmented && target > 1 && target <= SegmentLimit;
            meterTrack.enabled = !segmented;
            float inset = segmented ? Mathf.Min(2, meterTrack.rectTransform.rect.width / (4 * target)) : 0;
            for (int i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                bool show = segmented && i < target;
                segment.gameObject.SetActive(show);
                if (!show) continue;
                segment.color = i < current ? color : meterTrack.color;
                var rect = segment.rectTransform;
                rect.anchorMin = new Vector2((float)i / target, 0);
                rect.anchorMax = new Vector2((float)(i + 1) / target, 1);
                rect.offsetMin = new Vector2(i == 0 ? 0 : inset, 0);
                rect.offsetMax = new Vector2(i == target - 1 ? 0 : -inset, 0);
            }
            meterFill.gameObject.SetActive(!segmented && current > 0);
            if (!meterFill.gameObject.activeSelf) return;
            meterFill.color = color;
            var fill = meterFill.rectTransform;
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2((float)current / target, 1);
            fill.offsetMin = fill.offsetMax = Vector2.zero;
        }

        private void Update()
        {
            if (pulseUntil > 0) ApplyCountColor();
        }

        private void ApplyCountColor()
        {
            Color rest = completed ? Completed : Primary;
            float amount = Mathf.Clamp01((pulseUntil - Time.unscaledTime) / PulseDuration);
            counter.color = Color.Lerp(rest, style.Accent, amount);
            if (amount == 0) pulseUntil = 0;
        }

        private static float Measure(TextMeshProUGUI text, float width, float lineHeight, int lines)
        {
            return Mathf.Clamp(Mathf.Ceil(text.GetPreferredValues(text.text, width, Mathf.Infinity).y), lineHeight, lineHeight * lines);
        }

        private static RectTransform Child(string name, RectTransform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static Image Block(string name, RectTransform parent)
        {
            var image = Child(name, parent).gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        private static void TopLeft(RectTransform rect)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            TopLeft(rect);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(Mathf.Max(0, width), Mathf.Max(0, height));
        }
    }
}
