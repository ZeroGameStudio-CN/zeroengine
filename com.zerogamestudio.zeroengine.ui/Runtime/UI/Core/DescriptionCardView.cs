using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>A passive, pinned prompt and a scrollable description, hosted in a panel or a fitted tooltip.</summary>
    [DisallowMultipleComponent]
    public sealed class DescriptionCardView : MonoBehaviour
    {
        const float Gap = 10f;
        public RectTransform Surface => (RectTransform)transform;
        public TextMeshProUGUI Heading => heading;
        public RectTransform Prompt { get; private set; }
        public Image Glyph { get; private set; }
        public TextMeshProUGUI Body { get; private set; }
        public ScrollRect Scroll { get; private set; }
        public RectTransform AccentBar => accentBar;
        public bool Expanded => state.HasDetails && (!hasInput || state.DetailsVisible);
        public bool Overflows { get; private set; }
        public event Action Rendered;

        DescriptionDisclosureView state;
        TextMeshProUGUI source, heading, caption;
        DescriptionContent content;
        CardAppearance appearance;
        bool hasAppearance;
        InlineChromeBinding headingChrome, bodyChrome;
        OverflowChrome overflowChrome;
        RectTransform accentBar;
        Image accentBarImage;
        string expandCaption, collapseCaption;
        bool embedded, bound, binding, hasInput, showGlyph, reservedTop;
        bool layoutPending, resetScrollPending, ownsEmbeddedText;
        string previousEmbeddedText;
        float originalTop, preferredWidth, edgePadding;
        Vector2 lastAvailable;
        Rect lastSafeArea;

        public static DescriptionCardView Create(TextMeshProUGUI style, ScrollRect panelScroll = null)
        {
            if (!style) throw new ArgumentNullException(nameof(style));
            if (panelScroll && (!panelScroll.content || !panelScroll.viewport ||
                !style.transform.IsChildOf(panelScroll.content)))
                throw new ArgumentException("The body must belong to the supplied scroll content.", nameof(panelScroll));
            var surface = RectChild("Description Card", panelScroll ? panelScroll.transform.parent : style.transform);
            surface.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var view = surface.gameObject.AddComponent<DescriptionCardView>();
            view.source = style;
            view.embedded = panelScroll;
            if (panelScroll)
            {
                view.Scroll = panelScroll;
                view.Body = style;
            }
            else view.CreateFloatingBody();
            view.CreateHeader();
            view.state = surface.gameObject.AddComponent<DescriptionDisclosureView>();
            view.state.RenderRequested += view.OnModeChanged;
            surface.gameObject.SetActive(false);
            return view;
        }

        /// <summary>The host supplies localized captions and draws the current input binding in Glyph.</summary>
        public void SetPrompt(string expand, string collapse, bool inputAvailable, bool glyphVisible)
        {
            if (expand == expandCaption && collapse == collapseCaption && inputAvailable == hasInput && glyphVisible == showGlyph)
                return;
            expandCaption = expand;
            collapseCaption = collapse;
            hasInput = inputAvailable;
            showGlyph = glyphVisible;
            if (bound) RequestLayout(false);
        }

        public void Bind(DescriptionDisclosure page, string title, string summaryText, string detailText,
            float width = 400f, float screenPadding = 10f, bool resetScroll = true) =>
            Bind(page, new DescriptionContent(title, summaryText, detailText), width, screenPadding, resetScroll);

        public void Bind(DescriptionDisclosure page, DescriptionContent description,
            float width = 400f, float screenPadding = 10f, bool resetScroll = true) =>
            BindInternal(page, description, width, screenPadding, resetScroll, default, hasCustomAppearance: false);

        public void Bind(DescriptionDisclosure page, DescriptionContent description,
            float width, float screenPadding, bool resetScroll, CardAppearance cardAppearance) =>
            BindInternal(page, description, width, screenPadding, resetScroll, cardAppearance, hasCustomAppearance: true);

        public void SetOverflowFocused(bool focused) => overflowChrome?.SetFocused(focused);

        void BindInternal(DescriptionDisclosure page, DescriptionContent description,
            float width, float screenPadding, bool resetScroll, CardAppearance cardAppearance, bool hasCustomAppearance)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            content = description;
            appearance = cardAppearance;
            hasAppearance = hasCustomAppearance;
            SyncInlineChromeBindings();
            headingChrome?.Prepare(content.Title);
            heading.text = content.Title;
            preferredWidth = Mathf.Max(1f, width);
            edgePadding = Mathf.Max(0f, screenPadding);
            binding = true;
            try
            {
                gameObject.SetActive(true);
                state.Bind(page, content.HasDetails);
                bound = true;
            }
            finally { binding = false; }
            RequestLayout(resetScroll);
        }

        public bool TryToggle() => bound && hasInput && isActiveAndEnabled && state.TryToggle();

        public void Hide()
        {
            bound = false;
            Overflows = false;
            layoutPending = resetScrollPending = false;
            HideChrome();
            RestorePanelContent();
            gameObject.SetActive(false);
        }

        void RestorePanelContent()
        {
            if (ownsEmbeddedText && Body) Body.text = previousEmbeddedText;
            ownsEmbeddedText = false;
            previousEmbeddedText = null;
            if (reservedTop && Scroll)
            {
                var rect = (RectTransform)Scroll.transform;
                rect.offsetMax = new Vector2(rect.offsetMax.x, originalTop);
            }
            reservedTop = false;
        }

        void OnDestroy()
        {
            if (state) state.RenderRequested -= OnModeChanged;
            DisposeChrome();
            RestorePanelContent();
        }

        void OnDisable()
        {
            HideChrome();
            RestorePanelContent();
            layoutPending = bound;
        }

        void OnModeChanged(bool expanded)
        {
            if (bound && !binding) RequestLayout(false);
        }

        void LateUpdate()
        {
            if (!bound || !TryGetAvailableSize(out var size)) return;
            if (layoutPending || lastAvailable != size || lastSafeArea != Screen.safeArea)
                ApplyLayout(size);
        }

        void RequestLayout(bool resetScroll)
        {
            layoutPending = true;
            resetScrollPending |= resetScroll;
            if (isActiveAndEnabled && TryGetAvailableSize(out var size)) ApplyLayout(size);
        }

        bool TryGetAvailableSize(out Vector2 available)
        {
            available = default;
            if (!source || !Scroll || !Scroll.content || !Scroll.viewport || !source.canvas) return false;
            if (embedded)
            {
                available = ((RectTransform)Scroll.transform).rect.size;
                return true;
            }
            var canvas = source.canvas.rootCanvas;
            var size = ((RectTransform)canvas.transform).rect.size;
            var pixels = canvas.pixelRect;
            var safe = Screen.safeArea;
            float w = Mathf.Max(0, Mathf.Min(safe.xMax, pixels.xMax) - Mathf.Max(safe.xMin, pixels.xMin));
            float h = Mathf.Max(0, Mathf.Min(safe.yMax, pixels.yMax) - Mathf.Max(safe.yMin, pixels.yMin));
            available = new Vector2(Mathf.Max(1f, size.x * w / Mathf.Max(1f, pixels.width) - 2f * edgePadding),
                Mathf.Max(1f, size.y * h / Mathf.Max(1f, pixels.height) - 2f * edgePadding));
            return true;
        }

        void ApplyLayout(Vector2 available)
        {
            bool resetScroll = resetScrollPending;
            layoutPending = resetScrollPending = false;
            Vector2 velocity = Scroll.velocity;
            float overflow = Mathf.Max(0, Scroll.content.rect.height - Scroll.viewport.rect.height);
            float readOffset = resetScroll ? 0f : (1f - Mathf.Clamp01(Scroll.verticalNormalizedPosition)) * overflow;
            lastSafeArea = Screen.safeArea;
            if (embedded && !ownsEmbeddedText)
            {
                previousEmbeddedText = Body.text;
                ownsEmbeddedText = true;
            }
            SyncInlineChromeBindings();
            bool showPrompt = state.HasDetails && hasInput;
            Prompt.gameObject.SetActive(showPrompt);
            Glyph.gameObject.SetActive(showGlyph);
            caption.text = state.DetailsVisible ? collapseCaption : expandCaption;
            string nextBody = content.Body(Expanded);
            headingChrome?.Prepare(content.Title);
            bodyChrome?.Prepare(nextBody);
            heading.text = content.Title;
            Body.text = nextBody;

            var margin = embedded ? Vector4.zero : source.margin;
            float width = embedded ? available.x : Mathf.Min(preferredWidth, available.x);
            float right = embedded ? 12f : margin.z;
            float inner = Mathf.Max(1f, width - margin.x - right);
            float glyphSize = Prompt.rect.height * .85f;
            float legendStart = showGlyph ? glyphSize + 6f : 0f;
            float promptWidth = showPrompt ? Mathf.Min(inner,
                Mathf.Ceil(caption.GetPreferredValues(caption.text).x) + legendStart + 4f) : 0f;
            bool twoRows = showPrompt && heading.GetPreferredValues(heading.text).x + Gap + promptWidth > inner;
            float rowHeight = Mathf.Max(32f, Mathf.Ceil(heading.GetPreferredValues(heading.text, inner, 0f).y));
            float promptHeight = Prompt.rect.height;
            float headerHeight = rowHeight + (twoRows ? promptHeight : 0f) + Gap;

            if (embedded) ReserveHeader(headerHeight);
            else
            {
                float textWidth = Mathf.Max(1f, inner - 4f);
                float bodyHeight = Mathf.Ceil(Body.GetPreferredValues(Body.text, textWidth, 0f).y) + 3f;
                float height = Mathf.Min(available.y, margin.y + headerHeight + bodyHeight + margin.w);
                source.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                source.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
                Stretch((RectTransform)Scroll.transform, margin.x, margin.w, right, margin.y + headerHeight);
                Body.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, bodyHeight);
            }

            var titleRect = heading.rectTransform;
            titleRect.anchoredPosition = new Vector2(margin.x, -margin.y);
            titleRect.sizeDelta = new Vector2(inner - (showPrompt && !twoRows ? promptWidth + Gap : 0f), rowHeight);
            Prompt.anchoredPosition = new Vector2(-right, -(margin.y + (twoRows ? rowHeight : Mathf.Max(0f, (rowHeight - promptHeight) * .5f))));
            Prompt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, promptWidth);
            Glyph.rectTransform.sizeDelta = new Vector2(glyphSize, glyphSize);
            Stretch(caption.rectTransform, legendStart, 0f, 0f, 0f);
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(Body.rectTransform);
            overflow = Mathf.Max(0f, Scroll.content.rect.height - Scroll.viewport.rect.height);
            Overflows = overflow > 1f;
            if (!embedded) Scroll.enabled = Overflows;
            Scroll.verticalNormalizedPosition = Overflows ? 1f - Mathf.Clamp01(readOffset / overflow) : 1f;
            if (resetScroll || !Overflows) Scroll.StopMovement();
            else Scroll.velocity = velocity;
            SyncAccentBar();
            SyncOverflowChrome();
            headingChrome?.Refresh(forceMeshUpdate: true);
            bodyChrome?.Refresh(forceMeshUpdate: true);
            if (bodyChrome != null && (InlineMarkup.ContainsDividers(nextBody) || InlineMarkup.ContainsPills(nextBody)))
                bodyChrome.ScheduleRefresh();
            if (!TryGetAvailableSize(out lastAvailable)) layoutPending = true;
            Rendered?.Invoke();
        }

        void SyncInlineChromeBindings()
        {
            var theme = hasAppearance ? appearance.Theme : null;
            if (theme == null)
            {
                headingChrome?.Dispose();
                headingChrome = null;
                bodyChrome?.Dispose();
                bodyChrome = null;
                return;
            }
            if (heading)
            {
                if (headingChrome == null || headingChrome.IsDisposed || headingChrome.Target != heading)
                    headingChrome = InlineChrome.Attach(heading, theme);
                else
                    headingChrome.SetTheme(theme);
            }
            if (Body)
            {
                if (bodyChrome == null || bodyChrome.IsDisposed || bodyChrome.Target != Body)
                    bodyChrome = InlineChrome.Attach(Body, theme);
                else
                    bodyChrome.SetTheme(theme);
            }
        }

        void SyncAccentBar()
        {
            if (!hasAppearance || !appearance.AccentColor.HasValue || !Surface)
            {
                if (accentBar && accentBar.gameObject.activeSelf)
                    accentBar.gameObject.SetActive(false);
                return;
            }
            if (!accentBar)
            {
                var go = new GameObject("Card Accent", typeof(RectTransform), typeof(Image), typeof(LayoutElement))
                {
                    layer = Surface.gameObject.layer,
                    hideFlags = HideFlags.DontSave
                };
                accentBar = (RectTransform)go.transform;
                accentBar.SetParent(Surface, false);
                accentBar.anchorMin = new Vector2(0f, 0f);
                accentBar.anchorMax = new Vector2(0f, 1f);
                accentBar.pivot = new Vector2(0f, 0.5f);
                go.GetComponent<LayoutElement>().ignoreLayout = true;
                accentBarImage = go.GetComponent<Image>();
                accentBarImage.raycastTarget = false;
            }
            int surfaceLayer = Surface.gameObject.layer;
            if (accentBar.gameObject.layer != surfaceLayer)
                accentBar.gameObject.layer = surfaceLayer;
            float inset = appearance.AccentVerticalInset;
            accentBar.offsetMin = new Vector2(0f, inset);
            accentBar.offsetMax = new Vector2(appearance.AccentWidth, -inset);
            accentBarImage.color = appearance.AccentColor.Value;
            accentBar.SetAsLastSibling();
            if (!accentBar.gameObject.activeSelf)
                accentBar.gameObject.SetActive(true);
        }

        void SyncOverflowChrome()
        {
            if (!hasAppearance || !appearance.ShowOverflowChrome || !Scroll)
            {
                overflowChrome?.Hide();
                return;
            }
            var style = appearance.OverflowStyle ?? appearance.Theme?.OverflowStyle ?? OverflowChromeStyle.Default;
            if (overflowChrome == null || overflowChrome.IsDisposed)
                overflowChrome = OverflowChrome.Attach(Scroll, style);
            else
                overflowChrome.SetStyle(style);
            overflowChrome?.Sync(Overflows);
        }

        void HideChrome()
        {
            headingChrome?.Hide();
            bodyChrome?.Hide();
            overflowChrome?.Hide();
            if (accentBar && accentBar.gameObject.activeSelf)
                accentBar.gameObject.SetActive(false);
        }

        void DisposeChrome()
        {
            headingChrome?.Dispose();
            headingChrome = null;
            bodyChrome?.Dispose();
            bodyChrome = null;
            overflowChrome?.Dispose();
            overflowChrome = null;
        }

        void ReserveHeader(float height)
        {
            var scroller = (RectTransform)Scroll.transform;
            if (!reservedTop) originalTop = scroller.offsetMax.y;
            reservedTop = true;
            Surface.anchorMin = new Vector2(scroller.anchorMin.x, scroller.anchorMax.y);
            Surface.anchorMax = scroller.anchorMax;
            Surface.pivot = new Vector2(.5f, 1f);
            Surface.offsetMin = new Vector2(scroller.offsetMin.x, originalTop - height);
            Surface.offsetMax = new Vector2(scroller.offsetMax.x, originalTop);
            scroller.offsetMax = new Vector2(scroller.offsetMax.x, originalTop - height);
        }

        void CreateFloatingBody()
        {
            Stretch(Surface, 0, 0, 0, 0);
            var viewport = RectChild("Description Body", Surface);
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            viewport.gameObject.AddComponent<RectMask2D>();
            Scroll = viewport.gameObject.AddComponent<ScrollRect>();
            Scroll.viewport = viewport;
            Scroll.horizontal = false;
            Scroll.vertical = true;
            Scroll.movementType = ScrollRect.MovementType.Clamped;
            Scroll.scrollSensitivity = 34f;
            Body = Label("Text", viewport);
            Body.rectTransform.anchorMin = new Vector2(0f, 1f);
            Body.rectTransform.anchorMax = Body.rectTransform.pivot = Vector2.one;
            Body.rectTransform.offsetMin = Vector2.zero;
            Body.rectTransform.offsetMax = new Vector2(-4f, 0f);
            Scroll.content = Body.rectTransform;
        }

        void CreateHeader()
        {
            heading = Label("Description Title", Surface);
            var rect = heading.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            Prompt = RectChild("Description Details", Surface);
            Prompt.anchorMin = Prompt.anchorMax = Prompt.pivot = Vector2.one;
            float height = Mathf.Max(32f, source.fontSize * 1.4f);
            Prompt.sizeDelta = new Vector2(0f, height);
            var passive = Prompt.gameObject.AddComponent<CanvasGroup>();
            passive.blocksRaycasts = false;
            passive.interactable = false;
            var icon = RectChild("Binding", Prompt);
            icon.anchorMin = icon.anchorMax = icon.pivot = new Vector2(0f, .5f);
            icon.anchoredPosition = Vector2.zero;
            Glyph = icon.gameObject.AddComponent<Image>();
            Glyph.raycastTarget = false;
            Glyph.preserveAspect = true;
            caption = Label("Label", Prompt);
            caption.textWrappingMode = TextWrappingModes.NoWrap;
            caption.overflowMode = TextOverflowModes.Ellipsis;
            caption.alignment = TextAlignmentOptions.MidlineLeft;
            caption.fontSize = Mathf.Max(18f, source.fontSize * .84f);
        }

        TextMeshProUGUI Label(string name, Transform parent)
        {
            var text = RectChild(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
            if (source.font) text.font = source.font;
            if (source.fontSharedMaterial) text.fontSharedMaterial = source.fontSharedMaterial;
            text.fontSize = source.fontSize;
            text.color = source.color;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.richText = true;
            text.raycastTarget = false;
            text.alignment = TextAlignmentOptions.TopLeft;
            text.overflowMode = TextOverflowModes.Overflow;
            return text;
        }

        static RectTransform RectChild(string name, Transform parent)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            return rect;
        }

        static void Stretch(RectTransform rect, float left, float bottom, float right, float top)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }
    }
}

