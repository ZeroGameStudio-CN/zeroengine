using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.InputHints
{
    /// <summary>
    /// Right-aligned wrapping layout group that keeps each key-and-label shortcut entry intact across lines.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(RectTransform))]
    public sealed class NavigationHintWrapLayout : UIBehaviour, ILayoutGroup, ILayoutElement
    {
        public const float DefaultKeyLabelGap = 6f;
        public const float DefaultLineGap = 4f;
        public const float UnifiedIconSize = 48f;
        public const float UnifiedLabelFontSize = 25f;
        public const float DefaultItemGap = 20f;
        public const int DefaultTopInset = 8;

        private readonly List<RectTransform> items = new();
        private readonly List<Line> lines = new();
        private DrivenRectTransformTracker tracker;
        private RectOffset insets;
        private float itemGap = DefaultItemGap;
        private float lineGap = DefaultLineGap;
        private bool configured;
        private float measuredWidth;
        private float totalHeight;

        private struct Line
        {
            public int start, end;
            public float height;
        }

        private RectTransform Rect => (RectTransform)transform;

        public static LayoutElement TryConfigure(
            Image key,
            TMP_Text label,
            float unifiedIconSize = UnifiedIconSize,
            float unifiedLabelFontSize = UnifiedLabelFontSize,
            float keyLabelGap = DefaultKeyLabelGap,
            float unifiedItemGap = DefaultItemGap,
            int unifiedTopInset = DefaultTopInset)
        {
            if (!key || !label ||
                key.transform.parent is not RectTransform item ||
                label.transform.parent != item ||
                item.parent is not RectTransform layout ||
                !item.TryGetComponent<HorizontalLayoutGroup>(out var inline))
                return null;

            bool hadWrapping = layout.TryGetComponent<NavigationHintWrapLayout>(out var wrapping);
            if (!hadWrapping || !wrapping.configured)
            {
                HorizontalLayoutGroup previous = null;
                ContentSizeFitter fitter = null;
                if (!hadWrapping)
                {
                    if (!layout.TryGetComponent(out previous) || !layout.TryGetComponent(out fitter))
                        return null;
                }
                else
                {
                    layout.TryGetComponent(out previous);
                    layout.TryGetComponent(out fitter);
                }

                if (previous) previous.enabled = false;
                if (fitter)
                {
                    fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                    fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                }
                layout.anchorMin = Vector2.up;
                layout.anchorMax = Vector2.one;
                layout.sizeDelta = new Vector2(0f, layout.sizeDelta.y);
                layout.anchoredPosition = Vector2.zero;

                if (!hadWrapping)
                    wrapping = layout.gameObject.AddComponent<NavigationHintWrapLayout>();

                var oldPadding = previous ? previous.padding : new RectOffset();
                wrapping.insets = new RectOffset(
                    Mathf.Max(oldPadding.left, oldPadding.right),
                    oldPadding.right,
                    Mathf.Max(oldPadding.top, unifiedTopInset),
                    oldPadding.bottom);
                wrapping.itemGap = Mathf.Max(previous ? previous.spacing : 0f, unifiedItemGap);
                wrapping.configured = true;
            }

            if (label.TryGetComponent<ContentSizeFitter>(out var labelFitter))
                labelFitter.enabled = false;
            if (label.fontSize < unifiedLabelFontSize)
                label.fontSize = unifiedLabelFontSize;
            inline.childControlWidth = true;
            inline.childControlHeight = true;
            inline.childForceExpandWidth = false;
            inline.childForceExpandHeight = false;
            inline.spacing = keyLabelGap;

            Vector2 iconSize = key.rectTransform.rect.size;
            float targetWidth = Mathf.Max(iconSize.x, unifiedIconSize);
            float targetHeight = Mathf.Max(iconSize.y, unifiedIconSize);
            var icon = GetOrAddLayoutElement(key.gameObject);
            icon.minWidth = icon.preferredWidth = targetWidth;
            icon.minHeight = icon.preferredHeight = targetHeight;

            var entry = GetOrAddLayoutElement(item.gameObject);
            LayoutRebuilder.MarkLayoutForRebuild(layout);
            return entry;
        }

        private static LayoutElement GetOrAddLayoutElement(GameObject target) =>
            target.TryGetComponent<LayoutElement>(out var item) ? item : target.AddComponent<LayoutElement>();

        protected override void Awake()
        {
            base.Awake();
            insets ??= new RectOffset(0, 0, DefaultTopInset, 0);
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            insets ??= new RectOffset(0, 0, DefaultTopInset, 0);
            LayoutRebuilder.MarkLayoutForRebuild(Rect);
        }

        protected override void OnDisable()
        {
            tracker.Clear();
            base.OnDisable();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (isActiveAndEnabled && !Mathf.Approximately(measuredWidth, Rect.rect.width))
                LayoutRebuilder.MarkLayoutForRebuild(Rect);
        }

        public void CalculateLayoutInputHorizontal()
        {
            items.Clear();
            tracker.Clear();
            for (int i = 0; i < Rect.childCount; i++)
            {
                if (Rect.GetChild(i) is RectTransform item && item.gameObject.activeInHierarchy &&
                    (!item.TryGetComponent<LayoutElement>(out var element) || !element.ignoreLayout))
                    items.Add(item);
            }
        }

        public void SetLayoutHorizontal()
        {
            lines.Clear();
            measuredWidth = Rect.rect.width;
            insets ??= new RectOffset(0, 0, DefaultTopInset, 0);
            if (items.Count == 0)
                return;

            float available = Mathf.Max(1f, measuredWidth - insets.horizontal);
            int start = 0;
            float used = 0f;
            for (int i = 0; i < items.Count; i++)
            {
                float width = Mathf.Min(available, LayoutUtility.GetPreferredWidth(items[i]));
                if (i > start && used + itemGap + width > available)
                {
                    AddLine(start, i, available);
                    start = i;
                    used = 0f;
                }
                used += width + (i == start ? 0f : itemGap);
            }
            AddLine(start, items.Count, available);
        }

        private void AddLine(int start, int end, float available)
        {
            lines.Add(new Line { start = start, end = end });
            float offset = insets.right;
            for (int i = end - 1; i >= start; i--)
            {
                RectTransform item = items[i];
                float width = Mathf.Min(available, LayoutUtility.GetPreferredWidth(item));
                tracker.Add(this, item, DrivenTransformProperties.Anchors |
                    DrivenTransformProperties.AnchoredPosition | DrivenTransformProperties.SizeDelta);
                item.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Right, offset, width);
                offset += width + itemGap;
            }
        }

        public void CalculateLayoutInputVertical()
        {
            totalHeight = insets?.vertical ?? 0f;
            for (int index = 0; index < lines.Count; index++)
            {
                var line = lines[index];
                for (int i = line.start; i < line.end; i++)
                    line.height = Mathf.Max(line.height, LayoutUtility.GetPreferredHeight(items[i]));
                lines[index] = line;
                totalHeight += line.height + (index == 0 ? 0f : lineGap);
            }
        }

        public void SetLayoutVertical()
        {
            insets ??= new RectOffset(0, 0, DefaultTopInset, 0);

            float offset = insets.top;
            foreach (var line in lines)
            {
                for (int i = line.start; i < line.end; i++)
                    items[i].SetInsetAndSizeFromParentEdge(RectTransform.Edge.Top, offset, line.height);
                offset += line.height + lineGap;
            }
        }

        public float minWidth => -1f;
        public float maxWidth => -1f;
        public float preferredWidth => -1f;
        public float flexibleWidth => -1f;
        public float minHeight => totalHeight;
        public float maxHeight => -1f;
        public float preferredHeight => totalHeight;
        public float flexibleHeight => -1f;
        public int layoutPriority => 0;
    }
}
