using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>Layout parameters controlling width expansion, viewport padding, and docking chrome for <see cref="DescriptionCompanionView"/>.</summary>
    public readonly struct DescriptionCompanionLayoutSettings
    {
        public static readonly DescriptionCompanionLayoutSettings Default = new DescriptionCompanionLayoutSettings(
            minWidth: 320f,
            defaultWidth: 448f,
            maxWidth: 540f,
            maxSafeWidthRatio: 0.44f,
            expandWidthHeightThreshold: 460f,
            widthStep: 30f,
            padLeft: 18f,
            padRight: 14f,
            padVertical: 14f,
            lineSpacing: 2.0f,
            paragraphSpacing: 0f,
            scrollSensitivity: 34f,
            overflowRightTextPadding: 12f,
            nonOverflowRightTextPadding: 4f,
            accentWidth: 3f,
            accentVerticalInset: 8f);

        public float MinWidth { get; }
        public float DefaultWidth { get; }
        public float MaxWidth { get; }
        public float MaxSafeWidthRatio { get; }
        public float ExpandWidthHeightThreshold { get; }
        public float WidthStep { get; }
        public float PadLeft { get; }
        public float PadRight { get; }
        public float PadVertical { get; }
        public float LineSpacing { get; }
        public float ParagraphSpacing { get; }
        public float ScrollSensitivity { get; }
        public float OverflowRightTextPadding { get; }
        public float NonOverflowRightTextPadding { get; }
        public float AccentWidth { get; }
        public float AccentVerticalInset { get; }

        public DescriptionCompanionLayoutSettings(
            float minWidth = 320f,
            float defaultWidth = 448f,
            float maxWidth = 540f,
            float maxSafeWidthRatio = 0.44f,
            float expandWidthHeightThreshold = 460f,
            float widthStep = 30f,
            float padLeft = 18f,
            float padRight = 14f,
            float padVertical = 14f,
            float lineSpacing = 2.0f,
            float paragraphSpacing = 0f,
            float scrollSensitivity = 34f,
            float overflowRightTextPadding = 12f,
            float nonOverflowRightTextPadding = 4f,
            float accentWidth = 3f,
            float accentVerticalInset = 8f)
        {
            MinWidth = Mathf.Max(140f, minWidth);
            DefaultWidth = Mathf.Max(MinWidth, defaultWidth);
            MaxWidth = Mathf.Max(DefaultWidth, maxWidth);
            MaxSafeWidthRatio = Mathf.Clamp(maxSafeWidthRatio, 0.2f, 0.95f);
            ExpandWidthHeightThreshold = Mathf.Max(120f, expandWidthHeightThreshold);
            WidthStep = Mathf.Max(8f, widthStep);
            PadLeft = Mathf.Max(0f, padLeft);
            PadRight = Mathf.Max(0f, padRight);
            PadVertical = Mathf.Max(0f, padVertical);
            LineSpacing = lineSpacing;
            ParagraphSpacing = paragraphSpacing;
            ScrollSensitivity = Mathf.Max(1f, scrollSensitivity);
            OverflowRightTextPadding = Mathf.Max(0f, overflowRightTextPadding);
            NonOverflowRightTextPadding = Mathf.Max(0f, nonOverflowRightTextPadding);
            AccentWidth = Mathf.Max(1f, accentWidth);
            AccentVerticalInset = Mathf.Max(0f, accentVerticalInset);
        }
    }

    /// <summary>
    /// Reusable titleless companion card that pairs with <see cref="DescriptionCardView"/> to display
    /// expanded breakdowns, structured sections, and glossary terms with host card skin cloning,
    /// left/right dock mirroring, safe-area clamping, <see cref="InlineChrome"/>, and <see cref="OverflowChrome"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DescriptionCompanionView : MonoBehaviour
    {
        public RectTransform Surface => (RectTransform)transform;
        public RectTransform Viewport { get; private set; }
        public TextMeshProUGUI Body { get; private set; }
        public ScrollRect Scroll { get; private set; }
        public RectTransform AccentBar { get; private set; }
        public CanvasGroup CanvasGroup { get; private set; }
        public bool Overflows { get; private set; }
        public bool DockedOnRight { get; private set; } = true;
        public event Action Rendered;

        Image accentImage;
        RectMask2D viewportMask;
        CardAppearance appearance;
        bool hasAppearance;
        DescriptionCompanionLayoutSettings currentLayout = DescriptionCompanionLayoutSettings.Default;
        InlineChromeBinding bodyChrome;
        OverflowChrome overflowChrome;

        /// <summary>
        /// Creates a companion card. When <paramref name="hostCardToClone"/> is provided, the visual surface
        /// (background sprite, rounded frame, shadow) is cloned from the host while stripping child objects and layout groups.
        /// </summary>
        public static DescriptionCompanionView Create(
            RectTransform hostCardToClone,
            TextMeshProUGUI textStyle,
            RectTransform container = null,
            string objectName = "Description Companion Panel")
        {
            if (!textStyle) throw new ArgumentNullException(nameof(textStyle));
            var parent = container ? container : (hostCardToClone ? hostCardToClone.parent as RectTransform : textStyle.transform.parent as RectTransform);

            GameObject rootGo;
            if (hostCardToClone)
            {
                rootGo = Instantiate(hostCardToClone.gameObject, parent, false);
                rootGo.SetActive(false);
                rootGo.name = string.IsNullOrEmpty(objectName) ? "Description Companion Panel" : objectName;
                for (int i = rootGo.transform.childCount - 1; i >= 0; i--)
                    DestroyImmediate(rootGo.transform.GetChild(i).gameObject);
                foreach (var lg in rootGo.GetComponents<LayoutGroup>()) DestroyImmediate(lg);
                foreach (var csf in rootGo.GetComponents<ContentSizeFitter>()) DestroyImmediate(csf);
                foreach (var existing in rootGo.GetComponents<DescriptionCompanionView>()) DestroyImmediate(existing);
            }
            else
            {
                rootGo = new GameObject(
                    string.IsNullOrEmpty(objectName) ? "Description Companion Panel" : objectName,
                    typeof(RectTransform),
                    typeof(Image));
                rootGo.SetActive(false);
                if (parent) rootGo.transform.SetParent(parent, false);
                var bg = rootGo.GetComponent<Image>();
                bg.color = new Color32(18, 20, 26, 242);
                bg.raycastTarget = false;
            }

            if (!rootGo.TryGetComponent<CanvasGroup>(out var group))
                group = rootGo.AddComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            group.interactable = false;

            var surface = (RectTransform)rootGo.transform;
            surface.anchorMin = surface.anchorMax = new Vector2(0.5f, 0.5f);
            surface.pivot = new Vector2(0f, 1f);
            surface.localScale = Vector3.one;

            var view = rootGo.AddComponent<DescriptionCompanionView>();
            view.CanvasGroup = group;
            view.BuildHierarchy(textStyle);
            return view;
        }

        public void SetAppearance(CardAppearance cardAppearance)
        {
            appearance = cardAppearance;
            hasAppearance = true;
            SyncInlineChromeBinding();
            SyncAccentBar();
            SyncOverflowChrome(Overflows);
        }

        public void SetInteractive(bool interactive)
        {
            if (CanvasGroup)
            {
                CanvasGroup.blocksRaycasts = interactive;
                CanvasGroup.interactable = interactive;
            }
            if (Body) Body.raycastTarget = interactive;
        }

        public void SetOverflowFocused(bool focused) => overflowChrome?.SetFocused(focused);

        public void SetDockSide(bool onRight)
        {
            DockedOnRight = onRight;
            ApplyDockGeometry(onRight);
        }

        public void ApplyTextStyle(TMP_FontAsset font, Material sharedMaterial, float fontSize, Color color)
        {
            if (!Body) return;
            if (font) Body.font = font;
            if (sharedMaterial) Body.fontSharedMaterial = sharedMaterial;
            if (fontSize > 0.5f) Body.fontSize = fontSize;
            Body.color = color;
        }

        /// <summary>
        /// Measures, sizes, clamps to <paramref name="availableSafeSize"/>, renders inline chrome,
        /// and syncs scroll/overflow state for the companion markup.
        /// </summary>
        public void Bind(
            string formattedMarkup,
            Vector2 availableSafeSize,
            DescriptionCompanionLayoutSettings? layout = null,
            bool resetScroll = true,
            bool show = true)
        {
            if (!Body || !Scroll || !Viewport) return;

            currentLayout = layout ?? DescriptionCompanionLayoutSettings.Default;
            if (string.IsNullOrWhiteSpace(formattedMarkup))
            {
                Hide();
                return;
            }

            ApplyDockGeometry(DockedOnRight);
            Scroll.scrollSensitivity = currentLayout.ScrollSensitivity;
            Body.lineSpacing = currentLayout.LineSpacing;
            Body.paragraphSpacing = currentLayout.ParagraphSpacing;

            SyncInlineChromeBinding();
            bodyChrome?.Prepare(formattedMarkup);
            Body.text = formattedMarkup;

            float safeX = Mathf.Max(currentLayout.MinWidth, availableSafeSize.x);
            float safeY = Mathf.Max(120f, availableSafeSize.y);
            float maxDetailW = Mathf.Clamp(
                Mathf.Min(currentLayout.MaxWidth, safeX * currentLayout.MaxSafeWidthRatio),
                currentLayout.MinWidth,
                currentLayout.MaxWidth);

            float padX = currentLayout.PadLeft + currentLayout.PadRight + currentLayout.NonOverflowRightTextPadding;
            float naturalW = Mathf.Ceil(Body.GetPreferredValues(formattedMarkup).x) + padX + 6f;
            float width = Mathf.Clamp(naturalW, currentLayout.MinWidth, Mathf.Min(currentLayout.DefaultWidth, maxDetailW));
            float contentH = Mathf.Ceil(Body.GetPreferredValues(formattedMarkup, Mathf.Max(120f, width - padX), 0f).y) + 8f;

            while (contentH > currentLayout.ExpandWidthHeightThreshold && width < maxDetailW)
            {
                width = Mathf.Min(maxDetailW, width + currentLayout.WidthStep);
                contentH = Mathf.Ceil(Body.GetPreferredValues(formattedMarkup, Mathf.Max(120f, width - padX), 0f).y) + 8f;
            }

            float rawCardH = contentH + currentLayout.PadVertical * 2f;
            Overflows = rawCardH > safeY + 1f;

            float finalRightPad = Overflows ? currentLayout.OverflowRightTextPadding : currentLayout.NonOverflowRightTextPadding;
            float finalTextW = Mathf.Max(120f, width - currentLayout.PadLeft - currentLayout.PadRight - finalRightPad);
            if (Overflows)
                contentH = Mathf.Ceil(Body.GetPreferredValues(formattedMarkup, finalTextW, 0f).y) + 8f;

            float cardH = Mathf.Min(safeY, contentH + currentLayout.PadVertical * 2f);
            Surface.sizeDelta = new Vector2(width, cardH);
            Body.rectTransform.offsetMax = new Vector2(-finalRightPad, 0f);
            Body.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, contentH);

            if (show && !gameObject.activeSelf)
                gameObject.SetActive(true);

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(Body.rectTransform);
            if (gameObject.activeInHierarchy)
                Body.ForceMeshUpdate();

            float actualOverflow = Mathf.Max(0f, Scroll.content.rect.height - Scroll.viewport.rect.height);
            Overflows = Overflows || actualOverflow > 1f;
            Scroll.enabled = Overflows;
            if (resetScroll || !Overflows)
            {
                Scroll.verticalNormalizedPosition = 1f;
                Scroll.StopMovement();
            }

            if (viewportMask)
                viewportMask.padding = Overflows ? new Vector4(-2f, 0f, -2f, 0f) : new Vector4(-2f, -4f, -2f, -4f);

            SyncAccentBar();
            SyncOverflowChrome(Overflows);
            bodyChrome?.Refresh(forceMeshUpdate: false);
            if (bodyChrome != null && (InlineMarkup.ContainsDividers(formattedMarkup) || InlineMarkup.ContainsPills(formattedMarkup)))
                bodyChrome.ScheduleRefresh();

            Rendered?.Invoke();
        }

        public void Hide()
        {
            Overflows = false;
            bodyChrome?.Hide();
            overflowChrome?.Hide();
            if (gameObject.activeSelf)
                gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            bodyChrome?.Dispose();
            bodyChrome = null;
            overflowChrome?.Dispose();
            overflowChrome = null;
        }

        void BuildHierarchy(TextMeshProUGUI textStyle)
        {
            int layer = gameObject.layer;

            var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image), typeof(LayoutElement))
            {
                layer = layer,
                hideFlags = HideFlags.DontSave
            };
            AccentBar = (RectTransform)accentGo.transform;
            AccentBar.SetParent(Surface, false);
            accentGo.GetComponent<LayoutElement>().ignoreLayout = true;
            accentImage = accentGo.GetComponent<Image>();
            accentImage.color = new Color32(218, 56, 66, 225);
            accentImage.raycastTarget = false;

            var vpGo = new GameObject("Detail Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D), typeof(ScrollRect))
            {
                layer = layer
            };
            Viewport = (RectTransform)vpGo.transform;
            Viewport.SetParent(Surface, false);
            Viewport.anchorMin = Vector2.zero;
            Viewport.anchorMax = Vector2.one;
            var vpImg = vpGo.GetComponent<Image>();
            vpImg.color = Color.clear;
            vpImg.raycastTarget = false;
            viewportMask = vpGo.GetComponent<RectMask2D>();

            Scroll = vpGo.GetComponent<ScrollRect>();
            Scroll.viewport = Viewport;
            Scroll.horizontal = false;
            Scroll.vertical = true;
            Scroll.movementType = ScrollRect.MovementType.Clamped;
            Scroll.scrollSensitivity = currentLayout.ScrollSensitivity;

            var textGo = new GameObject("Detail Text", typeof(RectTransform), typeof(TextMeshProUGUI))
            {
                layer = layer
            };
            var textRect = (RectTransform)textGo.transform;
            textRect.SetParent(Viewport, false);
            textRect.anchorMin = new Vector2(0f, 1f);
            textRect.anchorMax = new Vector2(1f, 1f);
            textRect.pivot = new Vector2(0.5f, 1f);
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = new Vector2(-currentLayout.NonOverflowRightTextPadding, 0f);

            Body = textGo.GetComponent<TextMeshProUGUI>();
            if (textStyle.font) Body.font = textStyle.font;
            if (textStyle.fontSharedMaterial) Body.fontSharedMaterial = textStyle.fontSharedMaterial;
            Body.fontSize = textStyle.fontSize;
            Body.color = textStyle.color;
            Body.lineSpacing = currentLayout.LineSpacing;
            Body.paragraphSpacing = currentLayout.ParagraphSpacing;
            Body.textWrappingMode = TextWrappingModes.Normal;
            Body.richText = true;
            Body.raycastTarget = false;
            Body.alignment = TextAlignmentOptions.TopLeft;
            Body.overflowMode = TextOverflowModes.Overflow;

            Scroll.content = textRect;
            ApplyDockGeometry(DockedOnRight);
        }

        void ApplyDockGeometry(bool onRight)
        {
            if (AccentBar)
            {
                float width = hasAppearance ? appearance.AccentWidth : currentLayout.AccentWidth;
                float inset = hasAppearance ? appearance.AccentVerticalInset : currentLayout.AccentVerticalInset;
                if (onRight)
                {
                    AccentBar.anchorMin = new Vector2(0f, 0f);
                    AccentBar.anchorMax = new Vector2(0f, 1f);
                    AccentBar.pivot = new Vector2(0f, 0.5f);
                    AccentBar.offsetMin = new Vector2(0f, inset);
                    AccentBar.offsetMax = new Vector2(width, -inset);
                }
                else
                {
                    AccentBar.anchorMin = new Vector2(1f, 0f);
                    AccentBar.anchorMax = new Vector2(1f, 1f);
                    AccentBar.pivot = new Vector2(1f, 0.5f);
                    AccentBar.offsetMin = new Vector2(-width, inset);
                    AccentBar.offsetMax = new Vector2(0f, -inset);
                }
            }

            if (Viewport)
            {
                Viewport.offsetMin = new Vector2(onRight ? currentLayout.PadLeft : currentLayout.PadRight, currentLayout.PadVertical);
                Viewport.offsetMax = new Vector2(-(onRight ? currentLayout.PadRight : currentLayout.PadLeft), -currentLayout.PadVertical);
            }
        }

        void SyncInlineChromeBinding()
        {
            var theme = hasAppearance ? appearance.Theme : null;
            if (theme == null)
            {
                bodyChrome?.Dispose();
                bodyChrome = null;
                return;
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
            if (!AccentBar || !accentImage) return;
            if (hasAppearance && !appearance.AccentColor.HasValue)
            {
                if (AccentBar.gameObject.activeSelf)
                    AccentBar.gameObject.SetActive(false);
                return;
            }
            if (hasAppearance && appearance.AccentColor.HasValue)
                accentImage.color = appearance.AccentColor.Value;
            ApplyDockGeometry(DockedOnRight);
            if (AccentBar.gameObject.layer != gameObject.layer)
                AccentBar.gameObject.layer = gameObject.layer;
            AccentBar.SetAsLastSibling();
            if (!AccentBar.gameObject.activeSelf)
                AccentBar.gameObject.SetActive(true);
        }

        void SyncOverflowChrome(bool overflows)
        {
            if (!Scroll) return;
            bool allowOverflowChrome = !hasAppearance || appearance.ShowOverflowChrome;
            if (!allowOverflowChrome)
            {
                overflowChrome?.Hide();
                return;
            }
            var style = hasAppearance
                ? (appearance.OverflowStyle ?? appearance.Theme?.OverflowStyle ?? OverflowChromeStyle.Default)
                : OverflowChromeStyle.Default;
            if (overflowChrome == null || overflowChrome.IsDisposed)
                overflowChrome = OverflowChrome.Attach(Scroll, style);
            else
                overflowChrome.SetStyle(style);
            overflowChrome?.Sync(overflows);
        }
    }
}
