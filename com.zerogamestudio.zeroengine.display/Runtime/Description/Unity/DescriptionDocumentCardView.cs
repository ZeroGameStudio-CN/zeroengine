using System;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Description.Unity
{
    /// <summary>
    /// Structured 3-row uGUI card view driven purely by DescriptionDocument + Theme + Layout assets:
    /// Row 1: Header (Title + right-aligned Meta/Badge)
    /// Row 2: Auto-wrapping uGUI Chip Strip (Scaling -> Damage/Synergy -> BuildTag -> Risk)
    /// Row 3: 1px Divider -> Folded Summary -> Expandable Details &amp; Glossary -> Footer Prompt
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DescriptionDocumentCardView : MonoBehaviour, IDescriptionViewAdapter
    {
        private RectTransform _root;
        private Image _borderImage;
        private Image _bgImage;
        private Image _accentBar;
        private TextMeshProUGUI _titleText;
        private TextMeshProUGUI _badgeText;
        private TextMeshProUGUI _subtitleText;
        private DescriptionChipStripView _chipStrip;
        private Image _divider;
        private TextMeshProUGUI _summaryText;
        private RectTransform _expandedBox;
        private Image _expandedBg;
        private Image _expandedAccent;
        private TextMeshProUGUI _expandedText;
        private RectTransform _footerBar;
        private Image _footerBg;
        private TextMeshProUGUI _footerText;

        private DescriptionThemeAsset _theme;
        private DescriptionLayoutAsset _layout;
        private TMP_FontAsset _font;
        private Material _fontSharedMaterial;
        private DescriptionDocument _document = DescriptionDocument.Empty;
        private DescriptionViewProjection _projection;
        private bool _expanded;
        private bool _externalSideGlossary;
        private string _expandPrompt = string.Empty;
        private string _collapsePrompt = string.Empty;
        private float _cardWidth = 460f;
        private bool _built;

        public RectTransform RectTransform => _root != null ? _root : (_root = (RectTransform)transform);
        public DescriptionDocument Document => _document;
        public DescriptionViewProjection Projection => _projection;
        public bool Expanded => _expanded;
        public float RenderedHeight { get; private set; }
        public DescriptionChipStripView ChipStrip => _chipStrip;
        public TextMeshProUGUI TitleText => _titleText;
        public TextMeshProUGUI SummaryText => _summaryText;
        public TextMeshProUGUI ExpandedText => _expandedText;

        public static DescriptionDocumentCardView Create(
            Transform parent,
            TMP_FontAsset font,
            DescriptionThemeAsset theme = null,
            DescriptionLayoutAsset layout = null,
            Material fontSharedMaterial = null)
        {
            var go = new GameObject("DescriptionDocumentCard", typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            var view = go.AddComponent<DescriptionDocumentCardView>();
            view.Configure(font, theme, layout, fontSharedMaterial);
            return view;
        }

        public void Configure(
            TMP_FontAsset font,
            DescriptionThemeAsset theme = null,
            DescriptionLayoutAsset layout = null,
            Material fontSharedMaterial = null)
        {
            _font = font;
            _fontSharedMaterial = fontSharedMaterial;
            _theme = theme != null ? theme : DescriptionThemeAsset.CreateRuntimeDefault();
            _layout = layout != null ? layout : DescriptionLayoutAsset.CreateRuntimeDefault();
            _cardWidth = _layout.DefaultCardWidth;
            EnsureHierarchy();
            ApplyThemeChrome();
        }

        public void SetPrompts(string expandPrompt, string collapsePrompt)
        {
            _expandPrompt = expandPrompt ?? string.Empty;
            _collapsePrompt = collapsePrompt ?? string.Empty;
            if (_built) LayoutDocument();
        }

        public void SetExpanded(bool expanded)
        {
            if (_expanded == expanded) return;
            _expanded = expanded;
            if (_built) LayoutDocument();
        }

        public void Bind(DescriptionDocument document, bool expanded, float? widthOverride = null)
        {
            EnsureHierarchy();
            _document = document ?? DescriptionDocument.Empty;
            _projection = null;
            _externalSideGlossary = false;
            _expanded = expanded;
            if (widthOverride.HasValue && widthOverride.Value > 120f)
                _cardWidth = widthOverride.Value;
            LayoutDocument();
        }

        public void Bind(DescriptionViewProjection projection, DescriptionThemeAsset theme)
        {
            if (theme != null) _theme = theme;
            BindProjection(projection, projection != null && projection.Policy.Tier >= DescriptionTier.Detail);
        }

        public void BindProjection(
            DescriptionViewProjection projection,
            bool showDetails,
            float? widthOverride = null,
            bool externalSideGlossary = false)
        {
            EnsureHierarchy();
            _projection = projection ?? DescriptionViewProjection.Empty;
            _document = DescriptionDocument.Empty;
            _expanded = showDetails;
            _externalSideGlossary = externalSideGlossary;
            if (widthOverride.HasValue && widthOverride.Value > 120f)
                _cardWidth = widthOverride.Value;
            gameObject.SetActive(true);
            LayoutDocument();
        }

        public void Clear()
        {
            _projection = null;
            _document = DescriptionDocument.Empty;
            RenderedHeight = 0f;
            gameObject.SetActive(false);
        }

        private void EnsureHierarchy()
        {
            if (_built) return;
            _built = true;
            _root = (RectTransform)transform;
            if (_theme == null) _theme = DescriptionThemeAsset.CreateRuntimeDefault();
            if (_layout == null) _layout = DescriptionLayoutAsset.CreateRuntimeDefault();

            _borderImage = gameObject.GetComponent<Image>() ?? gameObject.AddComponent<Image>();
            _borderImage.raycastTarget = false;

            var bgGo = CreateChild("Background", _root, typeof(Image));
            Stretch(bgGo, 1.5f, 1.5f, 1.5f, 1.5f);
            _bgImage = bgGo.GetComponent<Image>();
            _bgImage.raycastTarget = false;

            var accentGo = CreateChild("TopAccent", _root, typeof(Image));
            accentGo.anchorMin = new Vector2(0f, 1f);
            accentGo.anchorMax = new Vector2(1f, 1f);
            accentGo.pivot = new Vector2(0.5f, 1f);
            accentGo.offsetMin = new Vector2(1.5f, -4.5f);
            accentGo.offsetMax = new Vector2(-1.5f, -1.5f);
            _accentBar = accentGo.GetComponent<Image>();
            _accentBar.raycastTarget = false;

            _titleText = CreateLabel("Title", _root, TextAlignmentOptions.TopLeft);
            _badgeText = CreateLabel("Badge", _root, TextAlignmentOptions.TopRight);
            _badgeText.textWrappingMode = TextWrappingModes.NoWrap;
            _subtitleText = CreateLabel("Subtitle", _root, TextAlignmentOptions.TopLeft);

            var chipGo = CreateChild("ChipStrip", _root, typeof(DescriptionChipStripView));
            _chipStrip = chipGo.GetComponent<DescriptionChipStripView>();

            var divGo = CreateChild("Divider", _root, typeof(Image));
            _divider = divGo.GetComponent<Image>();
            _divider.raycastTarget = false;

            _summaryText = CreateLabel("Summary", _root, TextAlignmentOptions.TopLeft);

            _expandedBox = CreateChild("ExpandedBox", _root, typeof(Image));
            _expandedBg = _expandedBox.GetComponent<Image>();
            _expandedBg.raycastTarget = false;

            var expAccent = CreateChild("Accent", _expandedBox, typeof(Image));
            expAccent.anchorMin = new Vector2(0f, 0f);
            expAccent.anchorMax = new Vector2(0f, 1f);
            expAccent.pivot = new Vector2(0f, 0.5f);
            expAccent.offsetMin = Vector2.zero;
            expAccent.offsetMax = new Vector2(3f, 0f);
            _expandedAccent = expAccent.GetComponent<Image>();
            _expandedAccent.raycastTarget = false;

            _expandedText = CreateLabel("ExpandedText", _expandedBox, TextAlignmentOptions.TopLeft);

            _footerBar = CreateChild("Footer", _root, typeof(Image));
            _footerBg = _footerBar.GetComponent<Image>();
            _footerBg.raycastTarget = false;
            _footerText = CreateLabel("FooterText", _footerBar, TextAlignmentOptions.MidlineRight);
            _footerText.textWrappingMode = TextWrappingModes.NoWrap;
        }

        private void ApplyThemeChrome()
        {
            if (!_built || _theme == null) return;
            _borderImage.color = _theme.CardBorder;
            _bgImage.color = _theme.CardBackground;
            _accentBar.color = _theme.CardAccentBar;
            _divider.color = _theme.DividerColor;
            _expandedBg.color = _theme.ExpandedSectionBackground;
            _expandedAccent.color = _theme.ExpandedAccentBar;
            _footerBg.color = _theme.FooterBackground;
            _footerText.color = _theme.FooterTextColor;

            ApplyFont(_titleText, _theme.TitleFontSize);
            ApplyFont(_badgeText, _theme.BadgeFontSize);
            ApplyFont(_subtitleText, _theme.SubtitleFontSize);
            ApplyFont(_summaryText, _theme.SummaryFontSize);
            ApplyFont(_expandedText, _theme.DetailFontSize);
            ApplyFont(_footerText, _theme.FooterFontSize);
        }

        private void LayoutDocument()
        {
            ApplyThemeChrome();

            float padX = _layout.CardPaddingHorizontal;
            float padY = _layout.CardPaddingVertical;
            float gap = _layout.BlockSpacing;
            float innerW = Mathf.Max(120f, _cardWidth - padX * 2f);
            float y = padY + 3f;

            // Row 1: Header (Title + optional right Badge + optional Subtitle / InlineMetaLine)
            var header = _projection != null ? _projection.Header : _document.Header;
            var policy = _projection?.Policy;
            bool isInlineChips = policy != null &&
                StringComparer.OrdinalIgnoreCase.Equals(policy.ChipDisplayMode, ChipDisplayModeIds.InlineText);

            Color titleColor = DescriptionMarkupRenderer.ResolveTextColor(_theme, header.TitleRole, _theme.DefaultTitleColor);
            _accentBar.color = DescriptionMarkupRenderer.ResolveTextColor(_theme, header.TitleRole, _theme.CardAccentBar);
            _titleText.color = titleColor;
            _titleText.fontStyle = FontStyles.Bold;
            _titleText.text = header.Title;

            bool hasBadge = !string.IsNullOrWhiteSpace(header.BadgeText);
            _badgeText.gameObject.SetActive(hasBadge);
            float badgeW = 0f;
            float badgeH = 0f;
            if (hasBadge)
            {
                _badgeText.color = DescriptionMarkupRenderer.ResolveTextColor(_theme, header.BadgeRole, _theme.DefaultMutedColor);
                _badgeText.text = header.BadgeText;
                Vector2 bPref = _badgeText.GetPreferredValues(header.BadgeText);
                badgeW = Mathf.Min(innerW * 0.42f, Mathf.Ceil(bPref.x) + 4f);
                badgeH = Mathf.Ceil(bPref.y);
            }

            float titleMaxW = hasBadge ? Mathf.Max(80f, innerW - badgeW - 10f) : innerW;
            float titleH = Mathf.Max(badgeH, Mathf.Ceil(_titleText.GetPreferredValues(header.Title, titleMaxW, 0f).y));
            PlaceTopLeft(_titleText.rectTransform, padX, y, titleMaxW, titleH);
            if (hasBadge)
                PlaceTopLeft(_badgeText.rectTransform, padX + innerW - badgeW, y + Mathf.Max(0f, (titleH - badgeH) * 0.5f), badgeW, badgeH);
            y += titleH;

            string effectiveSubtitle = header.Subtitle;
            if (isInlineChips && !string.IsNullOrWhiteSpace(_projection.InlineMetaLine))
            {
                effectiveSubtitle = string.IsNullOrWhiteSpace(effectiveSubtitle)
                    ? _projection.InlineMetaLine
                    : effectiveSubtitle + " · " + _projection.InlineMetaLine;
            }

            bool hasSubtitle = !string.IsNullOrWhiteSpace(effectiveSubtitle);
            _subtitleText.gameObject.SetActive(hasSubtitle);
            if (hasSubtitle)
            {
                y += 4f;
                _subtitleText.color = DescriptionMarkupRenderer.ResolveTextColor(_theme, header.SubtitleRole, _theme.DefaultMutedColor);
                _subtitleText.text = effectiveSubtitle;
                float subH = Mathf.Ceil(_subtitleText.GetPreferredValues(effectiveSubtitle, innerW, 0f).y);
                PlaceTopLeft(_subtitleText.rectTransform, padX, y, innerW, subH);
                y += subH;
            }

            // Row 2: Auto-wrapping uGUI Chip Strip (or mandatory warning chips only in InlineText mode!)
            var chipsToBind = _projection != null
                ? (isInlineChips ? _projection.MandatoryWarningChips : _projection.Chips)
                : _document.Chips;
            float chipH = _chipStrip.Bind(chipsToBind, innerW, _font, _fontSharedMaterial, _theme, _layout);
            if (chipH > 0f)
            {
                y += gap * 0.75f;
                PlaceTopLeft(_chipStrip.RectTransform, padX, y, innerW, chipH);
                y += chipH;
            }

            // Folded Summary + Folded/Both sections
            string summaryMarkup = BuildSummaryMarkup();
            bool hasSummary = !string.IsNullOrWhiteSpace(summaryMarkup);
            bool canExpand = _projection != null ? _projection.CanExpand : _document.CanExpand;
            bool hasDetailContent = _projection != null
                ? (_projection.Sections.Count > 0 || (!_externalSideGlossary && _projection.Glossary.Count > 0))
                : _document.HasDetails;

            bool showDivider = (hasSummary || (_expanded && hasDetailContent)) &&
                (policy == null || policy.ShowDividerWhenNoDetails || chipH > 0f || (_expanded && hasDetailContent));
            _divider.gameObject.SetActive(showDivider);
            if (showDivider)
            {
                y += gap * 0.85f;
                PlaceTopLeft(_divider.rectTransform, padX, y, innerW, _layout.DividerHeight);
                y += _layout.DividerHeight;
            }

            _summaryText.gameObject.SetActive(hasSummary);
            if (hasSummary)
            {
                y += gap * 0.85f;
                _summaryText.text = summaryMarkup;
                float sumH = Mathf.Ceil(_summaryText.GetPreferredValues(summaryMarkup, innerW, 0f).y) + 2f;
                PlaceTopLeft(_summaryText.rectTransform, padX, y, innerW, sumH);
                y += sumH;
            }

            // Expanded Details & Glossary (lazy-built only when expanded!)
            bool showExpanded = _expanded && hasDetailContent;
            _expandedBox.gameObject.SetActive(showExpanded);
            if (showExpanded)
            {
                string detailMarkup = BuildExpandedMarkup();
                if (!string.IsNullOrWhiteSpace(detailMarkup))
                {
                    y += gap;
                    float expPadX = _layout.ExpandedPaddingHorizontal;
                    float expPadY = _layout.ExpandedPaddingVertical;
                    float expTextW = Mathf.Max(80f, innerW - expPadX * 2f - 4f);
                    _expandedText.text = detailMarkup;
                    float expTextH = Mathf.Ceil(_expandedText.GetPreferredValues(detailMarkup, expTextW, 0f).y) + 2f;
                    float boxH = expTextH + expPadY * 2f;
                    PlaceTopLeft(_expandedBox, padX, y, innerW, boxH);
                    PlaceTopLeft(_expandedText.rectTransform, expPadX + 4f, expPadY, expTextW, expTextH);
                    y += boxH;
                }
                else
                {
                    _expandedBox.gameObject.SetActive(false);
                }
            }

            // Footer Disclosure Prompt driven by CanExpand (survives lazy skip!)
            bool showFooter = canExpand && (!string.IsNullOrEmpty(_expandPrompt) || !string.IsNullOrEmpty(_collapsePrompt));
            _footerBar.gameObject.SetActive(showFooter);
            if (showFooter)
            {
                y += gap;
                string prompt = _expanded ? _collapsePrompt : _expandPrompt;
                _footerText.text = prompt;
                float footerH = 28f;
                PlaceTopLeft(_footerBar, 1.5f, y, _cardWidth - 3f, footerH);
                Stretch(_footerText.rectTransform, padX, 2f, padX, 2f);
                y += footerH + 1.5f;
            }
            else
            {
                y += padY;
            }

            RenderedHeight = y;
            _root.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, _cardWidth);
            _root.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, RenderedHeight);
        }

        private string BuildSummaryMarkup()
        {
            var sb = new StringBuilder(256);
            var summarySpans = _projection != null ? _projection.Summary : _document.Summary;
            var sections = _projection != null ? _projection.Sections : _document.Sections;
            string main = DescriptionMarkupRenderer.RenderSpans(summarySpans, _theme, _theme.DefaultSummaryColor);
            if (!string.IsNullOrWhiteSpace(main))
                sb.Append(main);

            for (int i = 0; i < sections.Count; i++)
            {
                var sec = sections[i];
                if (sec.Visibility == SectionVisibility.Expanded || !sec.HasContent)
                    continue;
                string rendered = DescriptionMarkupRenderer.RenderSection(sec, _theme);
                if (string.IsNullOrWhiteSpace(rendered)) continue;
                if (sb.Length > 0) sb.Append("\n<size=42%> \n</size>");
                sb.Append(rendered);
            }
            return sb.ToString();
        }

        private string BuildExpandedMarkup()
        {
            var sb = new StringBuilder(384);
            var sections = _projection != null ? _projection.Sections : _document.Sections;
            var glossaryList = _projection != null ? _projection.Glossary : _document.Glossary;
            bool showGlossaryBadges = _projection == null || _projection.Policy.ShowGlossaryTypeBadges;

            for (int i = 0; i < sections.Count; i++)
            {
                var sec = sections[i];
                if (sec.Visibility != SectionVisibility.Expanded || !sec.HasContent)
                    continue;
                string rendered = DescriptionMarkupRenderer.RenderSection(sec, _theme);
                if (string.IsNullOrWhiteSpace(rendered)) continue;
                if (sb.Length > 0) sb.Append("\n<size=48%> \n</size>");
                sb.Append(rendered);
            }

            if (!_externalSideGlossary)
            {
                string glossary = DescriptionMarkupRenderer.RenderGlossary(glossaryList, _theme, showGlossaryBadges);
                if (!string.IsNullOrWhiteSpace(glossary))
                {
                    if (sb.Length > 0) sb.Append("\n<size=54%> \n</size>");
                    sb.Append(glossary);
                }
            }
            return sb.ToString();
        }

        private void ApplyFont(TextMeshProUGUI label, float fontSize)
        {
            if (label == null) return;
            if (_font != null) label.font = _font;
            if (_fontSharedMaterial != null) label.fontSharedMaterial = _fontSharedMaterial;
            label.fontSize = fontSize;
        }

        private static TextMeshProUGUI CreateLabel(string name, RectTransform parent, TextAlignmentOptions align)
        {
            var rect = CreateChild(name, parent, typeof(TextMeshProUGUI));
            var tmp = rect.GetComponent<TextMeshProUGUI>();
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.richText = true;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static RectTransform CreateChild(string name, RectTransform parent, params Type[] components)
        {
            var all = new Type[components.Length + 1];
            all[0] = typeof(RectTransform);
            Array.Copy(components, 0, all, 1, components.Length);
            var go = new GameObject(name, all);
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static void PlaceTopLeft(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private static void Stretch(RectTransform rect, float left, float bottom, float right, float top)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }
    }
}
