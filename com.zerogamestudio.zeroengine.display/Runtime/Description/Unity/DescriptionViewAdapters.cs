using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Binder-first view adapter contract. Allows games to bind structured DescriptionViewProjection
    /// directly onto existing tooltips, HUD labels, or side glossary panels without replacing UI prefabs.
    /// </summary>
    public interface IDescriptionViewAdapter
    {
        void Bind(DescriptionViewProjection projection, DescriptionThemeAsset theme);
        void Clear();
    }

    /// <summary>
    /// Composable headless TMP markup formatters for binding a DescriptionViewProjection into
    /// existing game UI controls (e.g. a single main TMP_Text + a pooled side glossary list).
    /// </summary>
    public static class DescriptionTextBinders
    {
        public static string FormatMainTooltipText(
            DescriptionViewProjection projection,
            DescriptionThemeAsset theme,
            bool includeSections = true,
            string footerPrompt = null)
        {
            if (projection == null) return string.Empty;
            theme = theme != null ? theme : DescriptionThemeAsset.CreateRuntimeDefault();

            var sb = new StringBuilder(256);
            var h = projection.Header;
            if (!string.IsNullOrEmpty(h.Title))
            {
                Color titleCol = DescriptionMarkupRenderer.ResolveTextColor(theme, h.TitleRole, theme.DefaultTitleColor);
                sb.Append("<size=118%><color=#").Append(ColorUtility.ToHtmlStringRGBA(titleCol))
                  .Append("><b>").Append(h.Title).Append("</b></color></size>");
                if (!string.IsNullOrEmpty(h.BadgeText))
                {
                    Color badgeCol = DescriptionMarkupRenderer.ResolveTextColor(theme, h.BadgeRole, theme.DefaultMutedColor);
                    sb.Append("  <size=86%><color=#").Append(ColorUtility.ToHtmlStringRGBA(badgeCol))
                      .Append('>').Append(h.BadgeText).Append("</color></size>");
                }
            }

            if (!string.IsNullOrEmpty(projection.InlineMetaLine))
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("<size=84%><color=#").Append(ColorUtility.ToHtmlStringRGBA(theme.DefaultMutedColor))
                  .Append('>').Append(projection.InlineMetaLine).Append("</color></size>");
            }

            if (projection.MandatoryWarningChips.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                Color warnCol = theme.WarningChipText;
                for (int i = 0; i < projection.MandatoryWarningChips.Count; i++)
                {
                    if (i > 0) sb.Append("  ");
                    sb.Append("<size=84%><color=#").Append(ColorUtility.ToHtmlStringRGBA(warnCol))
                      .Append("><b>[").Append(projection.MandatoryWarningChips[i].Label).Append("]</b></color></size>");
                }
            }

            string summary = DescriptionMarkupRenderer.RenderSpans(projection.Summary, theme, theme.DefaultSummaryColor);
            if (!string.IsNullOrWhiteSpace(summary))
            {
                if (sb.Length > 0) sb.Append("\n<size=38%> \n</size>");
                sb.Append(summary);
            }

            if (includeSections && projection.Sections.Count > 0)
            {
                for (int i = 0; i < projection.Sections.Count; i++)
                {
                    string sec = DescriptionMarkupRenderer.RenderSection(projection.Sections[i], theme);
                    if (string.IsNullOrWhiteSpace(sec)) continue;
                    if (sb.Length > 0) sb.Append("\n<size=46%> \n</size>");
                    sb.Append(sec);
                }
            }

            if (!string.IsNullOrWhiteSpace(footerPrompt))
            {
                if (sb.Length > 0) sb.Append("\n<size=42%> \n</size>");
                sb.Append("<align=right><size=80%><color=#").Append(ColorUtility.ToHtmlStringRGBA(theme.DefaultMutedColor))
                  .Append('>').Append(footerPrompt).Append("</color></size></align>");
            }

            return sb.ToString();
        }

        public static List<string> FormatGlossaryItems(DescriptionViewProjection projection, DescriptionThemeAsset theme)
        {
            var result = new List<string>();
            if (projection == null || projection.Glossary.Count == 0)
                return result;

            theme = theme != null ? theme : DescriptionThemeAsset.CreateRuntimeDefault();
            bool showBadges = projection.Policy.ShowGlossaryTypeBadges;
            for (int i = 0; i < projection.Glossary.Count; i++)
            {
                string item = DescriptionMarkupRenderer.RenderGlossaryEntry(projection.Glossary[i], theme, showBadges);
                if (!string.IsNullOrWhiteSpace(item))
                    result.Add(item);
            }
            return result;
        }
    }

    /// <summary>
    /// Lightweight docked side glossary panel (mirroring existing game side-panel tooltip patterns
    /// such as a vertical stack of compact term cards beside a main description tooltip).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DescriptionSideGlossaryPanelView : MonoBehaviour, IDescriptionViewAdapter
    {
        private sealed class TermCard
        {
            public RectTransform Root;
            public Image Border;
            public Image Bg;
            public Image Accent;
            public TextMeshProUGUI Label;
        }

        private readonly List<TermCard> _pool = new List<TermCard>();
        private RectTransform _root;
        private TMP_FontAsset _font;
        private Material _fontSharedMaterial;
        private DescriptionThemeAsset _theme;
        private float _width = 330f;

        public RectTransform RectTransform => _root != null ? _root : (_root = (RectTransform)transform);
        public float RenderedHeight { get; private set; }
        public int VisibleEntryCount { get; private set; }

        public static DescriptionSideGlossaryPanelView Create(
            Transform parent,
            TMP_FontAsset font,
            DescriptionThemeAsset theme = null,
            float width = 330f,
            Material fontSharedMaterial = null)
        {
            var go = new GameObject("SideGlossaryPanel", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            var view = go.AddComponent<DescriptionSideGlossaryPanelView>();
            view._root = rect;
            view._font = font;
            view._fontSharedMaterial = fontSharedMaterial;
            view._theme = theme != null ? theme : DescriptionThemeAsset.CreateRuntimeDefault();
            view._width = Mathf.Max(160f, width);
            return view;
        }

        public void Bind(DescriptionViewProjection projection, DescriptionThemeAsset theme)
        {
            if (theme != null) _theme = theme;
            Bind(projection, _width);
        }

        public void Bind(DescriptionViewProjection projection, float widthOverride)
        {
            _root = (RectTransform)transform;
            if (_theme == null) _theme = DescriptionThemeAsset.CreateRuntimeDefault();
            _width = Mathf.Max(160f, widthOverride);

            var items = DescriptionTextBinders.FormatGlossaryItems(projection, _theme);
            if (items.Count == 0)
            {
                Clear();
                return;
            }

            gameObject.SetActive(true);
            while (_pool.Count < items.Count)
                _pool.Add(CreateCard(_pool.Count));

            float padX = 12f;
            float padY = 9f;
            float gap = 8f;
            float textW = Mathf.Max(80f, _width - padX * 2f - 4f);
            float y = 0f;

            for (int i = 0; i < items.Count; i++)
            {
                var card = _pool[i];
                var entry = projection.Glossary[i];
                card.Root.gameObject.SetActive(true);
                card.Border.color = _theme.CardBorder;
                card.Bg.color = _theme.CardBackground;
                card.Accent.color = DescriptionMarkupRenderer.ResolveTextColor(_theme, entry.SemanticRole, _theme.ExpandedAccentBar);

                if (_font != null) card.Label.font = _font;
                if (_fontSharedMaterial != null) card.Label.fontSharedMaterial = _fontSharedMaterial;
                card.Label.fontSize = _theme.GlossaryFontSize;
                card.Label.text = items[i];

                float textH = Mathf.Ceil(card.Label.GetPreferredValues(items[i], textW, 0f).y) + 3f;
                float cardH = textH + padY * 2f;

                card.Root.anchorMin = card.Root.anchorMax = card.Root.pivot = new Vector2(0f, 1f);
                card.Root.anchoredPosition = new Vector2(0f, -y);
                card.Root.sizeDelta = new Vector2(_width, cardH);

                var lr = card.Label.rectTransform;
                lr.anchorMin = lr.anchorMax = lr.pivot = new Vector2(0f, 1f);
                lr.anchoredPosition = new Vector2(padX + 4f, -padY);
                lr.sizeDelta = new Vector2(textW, textH);

                y += cardH + gap;
            }

            for (int i = items.Count; i < _pool.Count; i++)
                _pool[i].Root.gameObject.SetActive(false);

            VisibleEntryCount = items.Count;
            RenderedHeight = Mathf.Max(0f, y - gap);
            _root.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, _width);
            _root.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, RenderedHeight);
        }

        public void Clear()
        {
            for (int i = 0; i < _pool.Count; i++)
                _pool[i].Root.gameObject.SetActive(false);
            VisibleEntryCount = 0;
            RenderedHeight = 0f;
            gameObject.SetActive(false);
        }

        private TermCard CreateCard(int index)
        {
            var go = new GameObject($"GlossaryTerm_{index}", typeof(RectTransform), typeof(Image));
            var root = (RectTransform)go.transform;
            root.SetParent(transform, false);
            var border = go.GetComponent<Image>();
            border.raycastTarget = false;

            var bgGo = new GameObject("Bg", typeof(RectTransform), typeof(Image));
            var bgRect = (RectTransform)bgGo.transform;
            bgRect.SetParent(root, false);
            bgRect.anchorMin = Vector2.zero;
            bgRect.anchorMax = Vector2.one;
            bgRect.offsetMin = new Vector2(1.2f, 1.2f);
            bgRect.offsetMax = new Vector2(-1.2f, -1.2f);
            var bg = bgGo.GetComponent<Image>();
            bg.raycastTarget = false;

            var accGo = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            var accRect = (RectTransform)accGo.transform;
            accRect.SetParent(root, false);
            accRect.anchorMin = new Vector2(0f, 0f);
            accRect.anchorMax = new Vector2(0f, 1f);
            accRect.pivot = new Vector2(0f, 0.5f);
            accRect.offsetMin = new Vector2(1.2f, 1.2f);
            accRect.offsetMax = new Vector2(4.2f, -1.2f);
            var acc = accGo.GetComponent<Image>();
            acc.raycastTarget = false;

            var lblGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            var lblRect = (RectTransform)lblGo.transform;
            lblRect.SetParent(root, false);
            var lbl = lblGo.GetComponent<TextMeshProUGUI>();
            lbl.alignment = TextAlignmentOptions.TopLeft;
            lbl.textWrappingMode = TextWrappingModes.Normal;
            lbl.overflowMode = TextOverflowModes.Overflow;
            lbl.richText = true;
            lbl.raycastTarget = false;

            return new TermCard { Root = root, Border = border, Bg = bg, Accent = acc, Label = lbl };
        }
    }
}
