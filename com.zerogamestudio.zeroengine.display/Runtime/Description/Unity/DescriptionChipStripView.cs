using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Auto-wrapping uGUI chip strip that lays out structured DescriptionChip badges across
    /// one or more rows based on actual rendered localized label width.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DescriptionChipStripView : MonoBehaviour
    {
        private sealed class ChipVisual
        {
            public RectTransform Root;
            public Image BorderImage;
            public Image FillImage;
            public Image IconImage;
            public TextMeshProUGUI Label;
            public float PreferredWidth;
            public float PreferredHeight;
        }

        private readonly List<ChipVisual> _pool = new List<ChipVisual>();
        private readonly List<DescriptionChip> _sorted = new List<DescriptionChip>();
        private RectTransform _rect;
        private LayoutElement _layoutElement;

        public RectTransform RectTransform => _rect != null ? _rect : (_rect = (RectTransform)transform);
        public int VisibleChipCount { get; private set; }
        public float RenderedHeight { get; private set; }

        public float Bind(
            IReadOnlyList<DescriptionChip> chips,
            float maxWidth,
            TMP_FontAsset font,
            Material fontSharedMaterial,
            DescriptionThemeAsset theme,
            DescriptionLayoutAsset layout)
        {
            _rect = (RectTransform)transform;
            if (_layoutElement == null)
            {
                _layoutElement = GetComponent<LayoutElement>();
                if (_layoutElement == null) _layoutElement = gameObject.AddComponent<LayoutElement>();
            }

            _sorted.Clear();
            if (chips != null)
            {
                for (int i = 0; i < chips.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(chips[i].Label))
                        _sorted.Add(chips[i]);
                }
            }

            if (_sorted.Count == 0)
            {
                HideUnused(0);
                VisibleChipCount = 0;
                RenderedHeight = 0f;
                _layoutElement.preferredHeight = 0f;
                _layoutElement.minHeight = 0f;
                gameObject.SetActive(false);
                return 0f;
            }

            gameObject.SetActive(true);
            _sorted.Sort((a, b) =>
            {
                int ga = layout != null ? layout.GetChipGroupOrder(a.GroupId) : 0;
                int gb = layout != null ? layout.GetChipGroupOrder(b.GroupId) : 0;
                if (ga != gb) return ga.CompareTo(gb);
                if (a.Priority != b.Priority) return a.Priority.CompareTo(b.Priority);
                return StringComparer.Ordinal.Compare(a.Id, b.Id);
            });

            float padX = layout != null ? layout.ChipPaddingHorizontal : 9f;
            float padY = layout != null ? layout.ChipPaddingVertical : 4f;
            float gapX = layout != null ? layout.ChipHorizontalGap : 6f;
            float gapY = layout != null ? layout.ChipVerticalGap : 6f;
            float minH = layout != null ? layout.ChipMinHeight : 26f;
            float iconSize = layout != null ? layout.ChipIconSize : 15f;
            float iconGap = layout != null ? layout.ChipIconGap : 5f;
            float fontSize = theme != null ? theme.ChipFontSize : 16f;
            float usableWidth = Mathf.Max(80f, maxWidth);

            EnsurePool(_sorted.Count);
            float cursorX = 0f;
            float cursorY = 0f;
            float rowHeight = 0f;

            for (int i = 0; i < _sorted.Count; i++)
            {
                var chip = _sorted[i];
                var vis = _pool[i];
                vis.Root.gameObject.SetActive(true);

                ApplyChipStyle(vis, chip, theme, font, fontSharedMaterial, fontSize, iconSize);
                bool hasIcon = vis.IconImage.gameObject.activeSelf;

                float maxLabelW = Mathf.Max(24f, usableWidth - padX * 2f - (hasIcon ? iconSize + iconGap : 0f));
                Vector2 pref = vis.Label.GetPreferredValues(vis.Label.text, maxLabelW, 0f);
                float labelW = Mathf.Min(maxLabelW, Mathf.Ceil(pref.x) + 2f);
                float labelH = Mathf.Ceil(pref.y);

                float chipW = Mathf.Min(usableWidth, padX * 2f + labelW + (hasIcon ? iconSize + iconGap : 0f));
                float chipH = Mathf.Max(minH, labelH + padY * 2f);

                if (cursorX > 0f && cursorX + chipW > usableWidth + 0.5f)
                {
                    cursorX = 0f;
                    cursorY += rowHeight + gapY;
                    rowHeight = 0f;
                }

                vis.PreferredWidth = chipW;
                vis.PreferredHeight = chipH;
                vis.Root.anchorMin = new Vector2(0f, 1f);
                vis.Root.anchorMax = new Vector2(0f, 1f);
                vis.Root.pivot = new Vector2(0f, 1f);
                vis.Root.anchoredPosition = new Vector2(cursorX, -cursorY);
                vis.Root.sizeDelta = new Vector2(chipW, chipH);

                if (hasIcon)
                {
                    var ir = vis.IconImage.rectTransform;
                    ir.anchorMin = ir.anchorMax = ir.pivot = new Vector2(0f, 0.5f);
                    ir.anchoredPosition = new Vector2(padX, 0f);
                    ir.sizeDelta = new Vector2(iconSize, iconSize);
                }

                var lr = vis.Label.rectTransform;
                lr.anchorMin = Vector2.zero;
                lr.anchorMax = Vector2.one;
                lr.offsetMin = new Vector2(padX + (hasIcon ? iconSize + iconGap : 0f), padY * 0.5f);
                lr.offsetMax = new Vector2(-padX, -padY * 0.5f);

                cursorX += chipW + gapX;
                if (chipH > rowHeight) rowHeight = chipH;
            }

            HideUnused(_sorted.Count);
            VisibleChipCount = _sorted.Count;
            RenderedHeight = cursorY + rowHeight;
            _rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, usableWidth);
            _rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, RenderedHeight);
            _layoutElement.preferredWidth = usableWidth;
            _layoutElement.preferredHeight = RenderedHeight;
            _layoutElement.minHeight = RenderedHeight;
            return RenderedHeight;
        }

        private void ApplyChipStyle(
            ChipVisual vis,
            DescriptionChip chip,
            DescriptionThemeAsset theme,
            TMP_FontAsset font,
            Material fontSharedMaterial,
            float fontSize,
            float iconSize)
        {
            if (font != null) vis.Label.font = font;
            if (fontSharedMaterial != null) vis.Label.fontSharedMaterial = fontSharedMaterial;
            vis.Label.fontSize = fontSize;

            Color cardBg = theme != null ? theme.CardBackground : new Color(0.067f, 0.075f, 0.098f, 1f);
            cardBg.a = 1f;
            Color textCol = theme != null ? theme.DefaultTitleColor : Color.white;
            Color accentCol = new Color(0.45f, 0.50f, 0.62f, 1f);
            Color borderCol = new Color(0.45f, 0.50f, 0.62f, 1f);
            bool bold = false;

            if (theme != null && theme.TryGetRoleStyle(chip.SemanticRole, out var style))
            {
                textCol = style.TextColor;
                accentCol = style.TextColor;
                borderCol = style.BorderColor;
                bold = style.Bold;
            }

            // Opaque dark-tinted fill cleanly masks BorderImage's center so BorderImage renders
            // strictly as a razor-sharp 1.5px outline rather than bleeding bright fill behind text.
            Color fillCol = Color.Lerp(cardBg, new Color(accentCol.r, accentCol.g, accentCol.b, 1f), 0.16f);
            fillCol.a = 1f;
            borderCol = Color.Lerp(cardBg, new Color(borderCol.r, borderCol.g, borderCol.b, 1f), 0.72f);
            borderCol.a = 1f;

            if (chip.State == ChipVisualState.Highlighted && theme != null)
            {
                Color gold = theme.HighlightedChipBorder;
                borderCol = new Color(gold.r, gold.g, gold.b, 1f);
                fillCol = Color.Lerp(cardBg, new Color(gold.r, gold.g, gold.b, 1f), 0.24f);
                fillCol.a = 1f;
                textCol = new Color(1f, 0.93f, 0.62f, 1f);
                bold = true;
            }
            else if (chip.State == ChipVisualState.Warning && theme != null)
            {
                Color warn = theme.WarningChipBorder;
                borderCol = new Color(warn.r, warn.g, warn.b, 1f);
                fillCol = Color.Lerp(cardBg, new Color(warn.r, warn.g, warn.b, 1f), 0.25f);
                fillCol.a = 1f;
                textCol = new Color(1f, 0.84f, 0.86f, 1f);
                bold = true;
            }
            else if (chip.State == ChipVisualState.Muted)
            {
                textCol = Color.Lerp(cardBg, textCol, 0.62f);
                borderCol = Color.Lerp(cardBg, borderCol, 0.45f);
                fillCol = Color.Lerp(cardBg, fillCol, 0.50f);
                textCol.a = borderCol.a = fillCol.a = 1f;
            }

            vis.BorderImage.color = borderCol;
            vis.FillImage.color = fillCol;
            vis.Label.color = textCol;
            vis.Label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;

            string highlightPrefix = font == null || font.HasCharacter('★', searchFallbacks: true) ? "★ " : "+ ";
            string displayLabel = chip.State == ChipVisualState.Highlighted
                ? highlightPrefix + chip.Label
                : chip.Label;
            vis.Label.text = displayLabel;

            Sprite icon = theme != null ? theme.GetIcon(chip.IconId) : null;
            vis.IconImage.sprite = icon;
            vis.IconImage.color = textCol;
            vis.IconImage.gameObject.SetActive(icon != null && iconSize > 0f);
        }

        private void EnsurePool(int count)
        {
            while (_pool.Count < count)
                _pool.Add(CreateChipVisual(_pool.Count));
        }

        private void HideUnused(int startIndex)
        {
            for (int i = startIndex; i < _pool.Count; i++)
                _pool[i].Root.gameObject.SetActive(false);
        }

        private ChipVisual CreateChipVisual(int index)
        {
            var rootGo = new GameObject($"Chip_{index}", typeof(RectTransform), typeof(Image));
            var root = (RectTransform)rootGo.transform;
            root.SetParent(transform, false);
            var border = rootGo.GetComponent<Image>();
            border.raycastTarget = false;

            var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            var fillRect = (RectTransform)fillGo.transform;
            fillRect.SetParent(root, false);
            fillRect.anchorMin = Vector2.zero;
            fillRect.anchorMax = Vector2.one;
            fillRect.offsetMin = new Vector2(1.5f, 1.5f);
            fillRect.offsetMax = new Vector2(-1.5f, -1.5f);
            var fill = fillGo.GetComponent<Image>();
            fill.raycastTarget = false;

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            var iconRect = (RectTransform)iconGo.transform;
            iconRect.SetParent(root, false);
            var icon = iconGo.GetComponent<Image>();
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            iconGo.SetActive(false);

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            var labelRect = (RectTransform)labelGo.transform;
            labelRect.SetParent(root, false);
            var label = labelGo.GetComponent<TextMeshProUGUI>();
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            label.richText = false;

            return new ChipVisual
            {
                Root = root,
                BorderImage = border,
                FillImage = fill,
                IconImage = icon,
                Label = label
            };
        }
    }
}
